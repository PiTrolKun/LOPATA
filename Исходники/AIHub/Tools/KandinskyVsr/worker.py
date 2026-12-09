"""Run the pinned Kandinsky video pipeline on bounded, resumable frame ranges."""

from fractions import Fraction
import hashlib
import json
import os
from pathlib import Path
import sys
import traceback
from uuid import uuid4


def event(message, fraction=0, **details):
    print(json.dumps({"message": message, "fraction": fraction, **details}), flush=True)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def stage(status, name, **details):
    status.update(stage=name, **details)
    event(name, kind="kandinsky-diagnostic", **status)


def prepare_vae_prefix(model_path):
    from kandinsky_sr.pipeline.diffusers_bundle import COMPONENT_WEIGHTS, VAE, kvae_architecture
    from yaml import safe_dump

    directory = Path(model_path) / VAE
    prefix = (directory / COMPONENT_WEIGHTS).with_suffix("")
    architecture = kvae_architecture(directory)
    description = safe_dump({
        "scaling_factor": architecture.scaling_factor,
        "model": {
            "encoder_params": architecture.encoder_params,
            "decoder_params": architecture.decoder_params,
        },
    }, sort_keys=False).encode("utf-8")
    # The native loader accepts a prefix naming the original weights and its YAML.
    # Bundle discovery would try to create a privileged symlink on Windows.
    sidecar = prefix.with_suffix(".yaml")
    if not sidecar.is_file() or sidecar.read_bytes() != description:
        temporary = sidecar.with_name(f".{sidecar.name}.{uuid4().hex}.tmp")
        try:
            temporary.write_bytes(description)
            try:
                temporary.replace(sidecar)
            except PermissionError:
                # Another worker may be reading the identical YAML it just published.
                if not sidecar.is_file() or sidecar.read_bytes() != description:
                    raise
        finally:
            temporary.unlink(missing_ok=True)
    return str(prefix)


def run(request, status):
    stage(status, "runtime_import", device=request["device"])
    os.environ["TORCHINDUCTOR_VEC_ISA_OK"] = "0"
    runtime = Path(request["runtime"])
    packages = runtime / "Lib" / "site-packages"
    compiler = packages / "triton" / "runtime" / "tcc" / "tcc.exe"
    if not compiler.is_file():
        raise FileNotFoundError("The bundled Kandinsky TinyCC compiler is missing.")
    os.environ["CC"] = str(compiler)
    # Embedded Python's default package directory is separate from the verified Triton bundle.
    os.environ["CUDA_PATH"] = str(packages / "triton" / "backends" / "nvidia")
    sys.path[0:0] = [str(Path(__file__).parent), str(runtime / "src"), str(packages), request["torch"]]
    import av
    import numpy as np
    import torch
    from kandinsky_sr.core.algo.mux import mux_video_audio
    from kandinsky_sr.pipeline.config import SRConfig
    from kandinsky_sr.pipeline.factory import load_sr_pipeline
    from kandinsky_sr.pipeline.warmup import set_sparse_recompile_limit, strip_log_for_sparsity
    from module_offload import ModuleOffload

    device = torch.device(request["device"])
    stage(status, "cuda_probe")
    torch.cuda.set_device(device)
    work = Path(request["work"])
    output = Path(request["output"])
    rate = Fraction(request["rate"])
    target_width, target_height = request["width"], request["height"]
    total = request["frames"]
    parts = []
    pipeline = None

    stage(status, "source_open")
    with av.open(request["source"]) as source:
        video = source.streams.video[0]
        fit = min(1.0, 1920 / max(video.width, video.height),
                  max(target_width, target_height) / max(video.width, video.height))
        width, height = (max(2, round(value * fit / 2) * 2) for value in (video.width, video.height))
        high = width * height > 1024 * 576
        window = 9 if high else 25
        required = (22 if high else 15) * 1024**3
        free, capacity = torch.cuda.mem_get_info(device)
        card_name = torch.cuda.get_device_name(device).strip().lower()
        card = min(capacity, request.get("cardMemory", {}).get(card_name) or capacity)
        marker = Path(request.get("memoryMarker", work / "hybrid"))
        hybrid = request["hybrid"] or marker.exists() or min(card, free) < required
        window_file = work / "window"
        if window_file.exists():
            window = int(window_file.read_text(encoding="ascii"))
            if window not in (9, 25):
                raise ValueError("Invalid Kandinsky frame-window checkpoint.")
        else:
            if hybrid and min(card, free) < 10 * 1024**3:
                window = 9
            pending_window = window_file.with_suffix(".writing")
            pending_window.write_text(str(window), encoding="ascii")
            pending_window.replace(window_file)
        if hybrid:
            marker.touch()
        short_window_file = work / "short-window-from"
        short_from = int(short_window_file.read_text(encoding="ascii")) if short_window_file.exists() else None
        if short_from is not None and not 0 <= short_from < total:
            raise ValueError("Invalid Kandinsky short-window checkpoint.")
        stage(status, "frame_decode", mode="hybrid" if hybrid else "gpu", gpu=card_name,
              freeBytes=free, totalBytes=capacity, sourceSize=f"{width}x{height}",
              targetSize=f"{target_width}x{target_height}", window=window, shortFrom=short_from, frame=0, total=total)
        event("DenoQuality.MemoryHybrid" if hybrid else "DenoQuality.MemoryGpu")
        handle = ModuleOffload(device) if hybrid else None
        last = None
        clip = []
        finished = 0

        def part():
            nonlocal pipeline, finished
            count = len(clip)
            path = work / f"{finished:09d}-{count:02d}.mkv"
            receipt = path.with_suffix(".json")
            if not (path.is_file() and receipt.is_file() and receipt.read_text(encoding="ascii") == digest(path)):
                if pipeline is None:
                    stage(status, "weights", frame=finished, chunk=count)
                    config = SRConfig(enabled=True, checkpoint_path=request["weights"], device=str(device),
                                      vae_path=prepare_vae_prefix(request["weights"]),
                                      vae_backend="split_eager", nabla="flex", num_steps=2, lu_load_scales=("2x",))
                    pipeline = load_sr_pipeline(config, device, force=True, offload=handle)
                    strip_log_for_sparsity()
                    set_sparse_recompile_limit()
                stage(status, "inference", frame=finished, chunk=count)
                samples = torch.from_numpy(np.stack(clip)).permute(0, 3, 1, 2).contiguous()
                pad = max(9 - count, (1 - count) % 8)
                if pad:
                    samples = torch.cat((samples, samples[-1:].expand(pad, -1, -1, -1)))
                rendered = pipeline(video=samples, resolution_scale=2, overlap=.20, seed=42, show_progress=False).frames[0]
                if rendered.shape[1] != len(samples):
                    raise ValueError("Kandinsky returned an unexpected number of frames.")
                stage(status, "chunk_write")
                temporary = path.with_suffix(".writing.mkv")
                mux_video_audio(rendered[:, :count], None, temporary, fps=rate, lossless=True)
                temporary.replace(path)
                temp_receipt = receipt.with_suffix(".writing.json")
                temp_receipt.write_text(digest(path), encoding="ascii")
                temp_receipt.replace(receipt)
            parts.append(path)
            finished += count
            event("DenoQuality.Processing", finished / total, kind="kandinsky-progress", index=finished, total=total)
            status.update(stage="frame_decode", frame=finished)

        try:
            for frame in source.decode(video):
                signature = frame.reformat(width=48, height=28, format="rgb24").to_ndarray().astype(np.int16)
                limit = 9 if short_from is not None and finished >= short_from else window
                if clip and (len(clip) == limit or (last is not None and np.abs(signature - last).mean() > 37)):
                    part()
                    clip.clear()
                clip.append(frame.reformat(width=width, height=height, format="rgb24").to_ndarray())
                last = signature
            if clip:
                part()
        except RuntimeError as error:
            message = str(error).lower()
            cuda_oom = (isinstance(error, torch.cuda.OutOfMemoryError)
                        or ("cuda" in message and ("out of memory" in message or "memory allocation" in message))
                        or "cublas_status_alloc_failed" in message)
            if cuda_oom and not hybrid:
                marker.touch()
                stage(status, status["stage"], failure="cuda_memory")
                traceback.print_exc()
                return 73
            if cuda_oom and short_from is None and status["stage"] == "inference" and len(clip) > 9:
                pending = short_window_file.with_suffix(".writing")
                pending.write_text(str(finished), encoding="ascii")
                pending.replace(short_window_file)
                stage(status, "inference", failure="cuda_memory", shortFrom=finished)
                traceback.print_exc()
                return 74
            if cuda_oom:
                status["failure"] = "cuda_memory"
            raise

    if finished != total:
        raise ValueError(f"Expected {total} source frames, decoded {finished}.")
    stage(status, "assembly", frame=finished)
    event("DenoQuality.Assembling", 1)
    # Keep a common format for concat, including when a one-frame window crosses a cut.
    pending = output.with_suffix(".writing.mkv")
    with av.open(str(pending), "w") as result:
        stream = result.add_stream("ffv1", rate=rate)
        stream.width, stream.height = target_width, target_height
        stream.pix_fmt = "bgra"
        factor = min(target_width / (width * 2), target_height / (height * 2))
        out_w, out_h = min(target_width, round(width * 2 * factor)), min(target_height, round(height * 2 * factor))
        left, top = (target_width - out_w) // 2, (target_height - out_h) // 2
        index = 0
        for path in parts:
            with av.open(str(path)) as clip_file:
                for frame in clip_file.decode(video=0):
                    source_image = frame.reformat(width=out_w, height=out_h, format="rgb24", interpolation="LANCZOS")
                    if (out_w, out_h) != (target_width, target_height):
                        frame_pixels = np.zeros((target_height, target_width, 3), dtype=np.uint8)
                        frame_pixels[top:top + out_h, left:left + out_w] = source_image.to_ndarray()
                        source_image = av.VideoFrame.from_ndarray(frame_pixels, format="rgb24")
                    source_image.pts, source_image.time_base = index, 1 / rate
                    for packet in stream.encode(source_image):
                        result.mux(packet)
                    index += 1
        for packet in stream.encode():
            result.mux(packet)
    if index != total:
        raise ValueError("Kandinsky assembly dropped frames.")
    pending.replace(output)
    if not request.get("retainPartsUntilValidation", False):
        for path in parts:
            path.unlink(missing_ok=True)
            path.with_suffix(".json").unlink(missing_ok=True)
    return 0


if __name__ == "__main__":
    status = {"stage": "request"}
    try:
        sys.exit(run(json.loads(Path(sys.argv[-1]).read_text(encoding="utf-8-sig")), status))
    except Exception as error:
        stage(status, status["stage"], exception=type(error).__name__)
        traceback.print_exc()
        sys.exit(1)
