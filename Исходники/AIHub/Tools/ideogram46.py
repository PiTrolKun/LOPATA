"""Private, stdin-only worker for Ideogram 4.6 Realism Engine."""
import json
import os
import sys
from contextlib import contextmanager


@contextmanager
def sampling_budget(cuda, device, large):
    # Windows can migrate active layers into shared memory before CUDA reports
    # an allocation failure. Give the native allocator room to recycle its cache.
    if not large or sys.platform != "win32" or cuda.get_allocator_backend() != "native":
        yield
        return
    previous = cuda.get_per_process_memory_fraction(device)
    free, total = cuda.mem_get_info(device)
    available = min(total, free + cuda.memory_reserved(device))
    limit = min(previous, 0.82, available / total - 0.06)
    if limit <= 0 or limit >= previous:
        yield
        return
    # A previous draw may already have cached blocks above the new ceiling.
    if cuda.memory_reserved(device) > limit * total:
        with cuda.device(device):
            cuda.empty_cache()
    cuda.set_per_process_memory_fraction(limit, device)
    try:
        yield
    finally:
        cuda.set_per_process_memory_fraction(previous, device)


def worker_path(path, *, import_root=False):
    # Imports append nested paths after warmup. Keep the saved paths unchanged.
    if os.name != "nt" or path.startswith(("\\\\?\\", "\\\\.\\")):
        return path
    full = os.path.abspath(path)
    if not import_root and len(full.encode("utf-16-le", "surrogatepass")) < 260 * 2:
        return path
    return "\\\\?\\UNC\\" + full[2:] if full.startswith("\\\\") else "\\\\?\\" + full


def adapter_targets(adapter, base):
    # Realism Engine uses LoKr factors and a scalar alpha for every target.
    modules = ("attention.o", "attention.qkv", "feed_forward.w1", "feed_forward.w2",
               "feed_forward.w3", "adaln_modulation")
    suffixes = (".lokr_w1", ".lokr_w2", ".alpha")
    names = {f"diffusion_model.layers.{layer}.{module}" for layer in range(34) for module in modules}
    if set(adapter) != {name + suffix for name in names for suffix in suffixes}:
        raise ValueError("Incomplete or unexpected Ideogram adapter")
    for name in names:
        a, b = (adapter[name + suffix].shape for suffix in suffixes[:2])
        if len(a) != 2 or len(b) != 2 or adapter[name + ".alpha"].shape:
            raise ValueError("Invalid Ideogram adapter dimensions at " + name)
        target = base[name + ".weight"].shape
        if (a[0] * b[0], a[1] * b[1]) != target:
            raise ValueError("Incompatible Ideogram adapter at " + name)
    return {name + ".weight" for name in names}


class ReferenceDecodeError(Exception):
    """This request failed before sampling. The worker remains usable."""


def reference_latents(paths, vae):
    import numpy as np
    import torch
    from PIL import Image, ImageOps

    latents = []
    for path in paths:
        try:
            with Image.open(worker_path(path)) as source:
                image = ImageOps.exif_transpose(source)
                image.thumbnail((1024, 1024), Image.Resampling.LANCZOS)
                if min(image.size) < 16:
                    raise ValueError("Ideogram reference too small for VAE")
                rgb = np.array(image.convert("RGB"))
        except (OSError, ValueError, Image.DecompressionBombError) as error:
            raise ReferenceDecodeError() from error
        pixels = torch.from_numpy(rgb).float().div_(255).unsqueeze(0)
        latents.append(vae.encode(pixels))
    return latents


def request_references(request, model_id):
    paths = request.get("references", [])
    pose = request.get("poseReferences", False)
    if (request.get("modelId", model_id) != model_id
            or not isinstance(paths, list) or not isinstance(pose, bool)
            or (pose and (model_id != "ideogram46-realism" or len(paths) != 3))
            or (not pose and len(paths) > 2)
            or any(not isinstance(path, str) or not path.strip() for path in paths)):
        raise ValueError("Unsupported Ideogram request")
    return paths


def serve(config, channel):
    if config.get("modelId") != "ideogram46-realism" or not config.get("accelerator") or not config["strength"] > 0:
        raise ValueError("Missing or invalid Ideogram adapter")
    # -I excludes the worker directory. Import our sibling before loading Comfy.
    sys.path.insert(0, worker_path(os.path.dirname(os.path.abspath(__file__)), import_root=True))
    from ideogram46_memory import bounded_layers, decode, render_budget
    # Source and two wheels in a private directory. No web server or custom nodes.
    sys.path[:0] = [worker_path(path, import_root=True) for path in (config["comfy"], os.getcwd(), config["libraries"])]
    sys.argv = ["ideogram46", "--offline", "--disable-auto-launch", "--disable-dynamic-vram",
                "--use-pytorch-cross-attention"]
    import comfy.options
    comfy.options.enable_args_parsing()
    import torch
    from PIL import Image
    if not torch.cuda.is_available():
        raise RuntimeError("CUDA unavailable")
    torch.cuda.set_device(torch.device(config["device"]) if ":" in config["device"] else 0)
    import comfy.model_management as mm
    import comfy.sd as sd
    import comfy.sample as sample
    import comfy.samplers as samplers
    from comfy.utils import load_torch_file
    from comfy_extras.nodes_ideogram4 import ideogram4_sigmas

    if mm.get_torch_device().type != "cuda":
        raise RuntimeError("Ideogram requires CUDA")
    model = sd.load_diffusion_model(worker_path(config["model"]))
    if model is None:
        raise RuntimeError("Unsupported diffusion weights")
    adapter = load_torch_file(worker_path(config["accelerator"]), safe_load=True)
    targets = adapter_targets(adapter, model.model.state_dict())
    model, _ = sd.load_lora_for_models(model, None, adapter, config["strength"], 0)
    if not targets.issubset(model.patches):
        raise RuntimeError("Incomplete Ideogram adapter")
    del adapter
    clip = sd.load_clip(ckpt_paths=[worker_path(config["text"])], clip_type=sd.CLIPType.IDEOGRAM4)
    vae = sd.VAE(sd=load_torch_file(worker_path(config["vae"]), safe_load=True))
    vae.throw_exception_if_invalid()
    # Leave room for temporary INT8 buffers while warming the direct encoder.
    prompt_memory = min(4 * 1024**3, mm.get_total_memory(mm.get_torch_device()) // 5)
    mm.load_models_gpu([model, clip.patcher], memory_required=prompt_memory)
    print("ok", file=channel, flush=True)

    # Restoring quantized Parameters needs version counters even without gradients.
    @torch.no_grad()
    def draw(request):
        paths = request_references(request, config["modelId"])
        if paths and getattr(model.model.diffusion_model, "ref_latent_proj", None) is None:
            raise RuntimeError("The installed Ideogram model cannot use reference images")
        w, h, seed = request["width"], request["height"], request["seed"]
        conditioning = clip.encode_from_tokens_scheduled(clip.tokenize(request["prompt"]))
        # Comfy's ReferenceMultiLatent conditions the denoiser directly. Each
        # reference is local to this draw, including in a warmed session.
        work_pixels = w * h
        if paths:
            from node_helpers import conditioning_set_values
            references = reference_latents(paths, vae)
            conditioning = conditioning_set_values(conditioning, {"reference_latents": references}, append=True)
            # One reference token covers a 2x2 group of packed latent cells.
            work_pixels += 256 * sum(((ref.shape[-2] + 1) // 2) * ((ref.shape[-1] + 1) // 2)
                                     for ref in references)
        latent = torch.zeros((1, 128, h // 16, w // 16), device=mm.intermediate_device())
        sigmas = ideogram4_sigmas(config["steps"], w, h, 1.25, 2.25, 0.25)
        large = work_pixels > 2048**2

        def progress(step):
            print("step", step, file=channel, flush=True)

        def completed(index, denoised, x, total):
            progress(index + 1)

        report = request.get("progress", False)
        if report:
            progress(0)
        device = mm.get_torch_device()
        with sampling_budget(torch.cuda, device, large):
            with render_budget(torch.cuda, mm, device) as budget, bounded_layers(model, budget, work_pixels):
                samples = sample.sample_custom(model, sample.prepare_noise(latent, seed), 1.0,
                                               samplers.sampler_object("euler"), sigmas, conditioning, conditioning,
                                               latent, callback=completed if report else None, disable_pbar=True, seed=seed)
            partial = model.loaded_size() < model.model_size()
            decoded = decode(vae, samples, mm, device, budget, w * h, partial)
        image = decoded[0].float().cpu().mul(255).round().clamp(0, 255).byte()
        if image.shape != (h, w, 3):
            raise RuntimeError("Unexpected Ideogram output size")
        Image.fromarray(image.numpy()).save(worker_path(request["output"]), format="PNG")
        return "hybrid" if partial else "vram"

    for line in sys.stdin:
        try:
            request = json.loads(line)
            placement = draw(request)
        except ReferenceDecodeError:
            print("reference_error", file=channel, flush=True)
            continue
        except torch.cuda.OutOfMemoryError as error:
            # The host may retire this process immediately upon receiving oom.
            import traceback
            traceback.print_exception(error, limit=-6, file=sys.stderr)
            sys.stderr.flush()
            print("oom", file=channel, flush=True)
            raise
        print("ok " + placement if request.get("reportPlacement") else "ok", file=channel, flush=True)


if __name__ == "__main__":
    replies, sys.stdout = sys.stdout, sys.stderr
    serve(json.loads(sys.stdin.readline()), replies)
