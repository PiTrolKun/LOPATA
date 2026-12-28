"""Private V1 process. Use only audited archives and local weights, once per montage."""

import json
import os
from argparse import Namespace
from contextlib import ExitStack
from pathlib import Path
import shutil
from fractions import Fraction
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from song_clip_motion_state import atomic_json, file_hash, reject_links


def unpack(archive, root, source):
    with zipfile.ZipFile(archive) as z:
        for member in z.infolist():
            if member.is_dir():
                continue
            name = member.filename
            if source:
                name = name.partition("/")[2]
                if not (name.endswith(".py") or name == "configs/release/dit_g02_2k.json"):
                    continue
            if not name or ":" in name or "\\" in name or name.startswith("/") or ".." in name.split("/"):
                raise ValueError("Unsafe V1 archive member")
            dest = root / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            with z.open(member) as src, dest.open("xb") as out:
                shutil.copyfileobj(src, out)


def prepare(job, temp):
    os.environ.update(
        MPLBACKEND="Agg",
        MPLCONFIGDIR=str(temp / "mpl"),
        HF_HUB_OFFLINE="1",
        TRANSFORMERS_OFFLINE="1",
        HF_HUB_DISABLE_TELEMETRY="1",
        TORCHDYNAMO_DISABLE="1",
        TORCH_FORCE_WEIGHTS_ONLY_LOAD="1",
        XFORMERS_DISABLED="1",
        TORCH_HOME=str(temp),
    )
    files = {}
    for key, entry in job["ultraRestore"].items():
        path = Path(entry["path"])
        reject_links(path)
        if not path.is_absolute() or not path.is_file():
            raise ValueError("Missing V1 component " + key)
        files[key] = str(path)
        # Recheck executable content even during a size-only component audit.
        if key in ("vovr", "dino") or path.suffix == ".whl":
            if file_hash(path) != entry["sha256"]:
                raise ValueError("V1 archive changed: " + key)
            unpack(path, temp / (key if key in ("dino", "vovr") else "deps"), key in ("dino", "vovr"))
    sys.path[1:1] = [str(temp / "deps"), job["libraries"], str(temp / "vovr"), str(temp / "dino")]
    import torch
    from dinov2.hub.backbones import dinov2_vitb14

    def resolve(repo, name, *args, **kwargs):
        if (repo, name) != ("facebookresearch/dinov2", "dinov2_vitb14") or args or kwargs:
            raise RuntimeError("Unexpected V1 dependency")
        model = dinov2_vitb14(pretrained=False)
        model.load_state_dict(torch.load(files["features"], map_location="cpu", weights_only=True), strict=True)
        return model

    torch.hub.load = resolve
    raw = torch.load

    def load(f, *args, **kwargs):
        if isinstance(f, (str, Path)) and str(f) not in files.values():
            raise RuntimeError("Unexpected V1 checkpoint")
        kwargs["weights_only"] = True
        return raw(f, *args, **kwargs)

    torch.load = load
    import test_vsr_dit as v
    import song_clip_ultra3_stream as stream
    import song_clip_ultra3_faces as faces

    stream.install(v)
    args = Namespace(**json.loads((temp / "vovr/configs/release/dit_g02_2k.json").read_text("utf-8")))
    opt = Namespace(
        resolution=-1,
        checkpoint=files["dit"],
        encoder="tae",
        decoder="lrdec",
        tae_checkpoint=files["encoder"],
        lrdec_checkpoint=files["decoder"],
        vae_mode="stream",
        tile_size=args.resolution,
        tile_overlap=args.resolution // 4,
        seed=42,
        dit_dtype="bf16",
        dino_tile_batch_size=4,
        cfg_scale=None,
        infer_steps=None,
    )
    torch.cuda.set_per_process_memory_fraction(stream.MEMORY_FRACTION)
    runner = v.Runner(args, opt, torch.device("cuda"))
    return runner, v.Timer, faces, files


def decode(job, scene):
    import av

    frames = []
    with av.open(scene["source"]) as source:
        for image in source.decode(video=0):
            if (image.width, image.height) != (job["width"], job["height"]) or len(frames) >= scene["frames"]:
                raise ValueError("Malformed V1 input")
            frames.append(image.to_ndarray(format="rgb24"))
    if not frames or len(frames) != scene["frames"]:
        raise ValueError("Incomplete V1 input")
    return frames


def process(job, scene, runner, timer, faces, models):
    import cv2 as cv
    import numpy as np

    width, height = job["width"], job["height"]
    frames = decode(job, scene)
    W = min(width, 1152)
    H = round(height * W / width)
    masks = faces.track(
        [cv.resize(f, (W, H), interpolation=cv.INTER_LANCZOS4) for f in frames], models, width, height
    )
    video, _ = runner.run(frames, 1, timer(), str(scene["index"]))
    if len(video) != len(frames) or len(masks) != len(frames):
        raise ValueError("V1 changed the frame count")
    output = Path(scene["output"])
    partial = output.with_suffix(".partial.mp4")
    reject_links(partial)
    import av

    try:
        with av.open(str(partial), "w", format="mp4") as container:
            stream = container.add_stream("libx264", rate=24)
            stream.width, stream.height = width, height
            stream.pix_fmt = "yuv420p"
            stream.time_base = stream.codec_context.time_base = Fraction(1, 24)
            stream.options = {"preset": "fast", "crf": "15", "threads": "6"}
            for i, (a, b, m) in enumerate(zip(frames, video, masks, strict=True)):
                if a.shape != b.shape or b.dtype != np.uint8:
                    raise ValueError("Malformed V1 output")
                frame = av.VideoFrame.from_ndarray(faces.blend(a, b, m), format="rgb24")
                frame.pts, frame.time_base = i, Fraction(1, 24)
                for packet in stream.encode(frame):
                    container.mux(packet)
            for packet in stream.encode():
                container.mux(packet)
        with partial.open("rb+") as fh:
            os.fsync(fh.fileno())
        reject_links(output)
        os.replace(partial, output)
        atomic_json(
            output.with_suffix(".json"),
            dict(
                identity=scene["identity"],
                sha256=file_hash(output),
                frames=len(video),
                protected=sum(bool(m) for m in masks),
            ),
        )
    finally:
        partial.unlink(missing_ok=True)


def _event(phase, **data):
    print("@motion " + json.dumps(dict(kind="vovr", phase=phase, childPid=os.getpid(), **data)), flush=True)


def main(path):
    job = json.loads(path.read_text("utf-8"))
    runner, timer, faces, files = prepare(job, path.parent)
    with ExitStack() as stack:
        models = faces.detectors(stack, files)
        for scene in job["pending"]:
            i = scene["index"]
            print(
                "@motion "
                + json.dumps(
                    dict(
                        kind="stage",
                        stage="ultra-restore",
                        index=i,
                        total=job["total"],
                        fraction=0.90 + 0.07 * (i - 1) / job["total"],
                        message=f"VOVR V1 · {i}/{job['total']}",
                    )
                ),
                flush=True,
            )
            process(job, scene, runner, timer, faces, models)
            _event("saved", index=i, total=job["total"])


if __name__ == "__main__":
    try:
        _event("start")
        main(Path(sys.argv[1]).absolute())
    except Exception as error:
        import re

        detail = dict(type=type(error).__name__)
        # A failed CUDA context can reject even a memory query. Never mask the original exception.
        if detail["type"] == "OutOfMemoryError":
            size = re.search(r"Tried to allocate ([0-9.]+ [KMGT]iB)", str(error))
            if size:
                detail["requested"] = size.group(1)
            try:
                import torch
                import song_clip_ultra3_stream as stream
                detail.update(stream.budget(torch.cuda, torch.cuda.current_device()))
            except Exception:
                pass
        _event("failed", **detail)
        raise
