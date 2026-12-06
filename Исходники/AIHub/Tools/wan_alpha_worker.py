"""Local execution of the ComfyUI Wan-Alpha T2V graph with lossless RGBA frame output."""
import json
import os
import sys
from pathlib import Path


def emit(event, **fields):
    print(json.dumps({"event": event, **fields}, ensure_ascii=True), flush=True)


def generate(job):
    environment = job["Environment"]
    sys.path.insert(0, environment["Libraries"])
    sys.path.insert(0, environment["Comfy"])
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    os.environ["TOKENIZERS_PARALLELISM"] = "false"
    device = environment["Device"]
    sys.argv = ["lopata-wan-alpha", "--offline", "--disable-auto-launch", "--disable-dynamic-vram",
                "--reserve-vram", "2.5", "--use-pytorch-cross-attention"]
    if device == "cpu":
        sys.argv.append("--cpu")
    elif environment["FreeBytes"] < 20 * 1024 ** 3:
        sys.argv.append("--lowvram")

    import comfy.options
    comfy.options.enable_args_parsing()
    import torch
    if device.startswith("cuda:"):
        torch.cuda.set_device(int(device.split(":")[1]))
    elif device.startswith("xpu:"):
        torch.xpu.set_device(int(device.split(":")[1]))
    import comfy.model_management
    import comfy.utils
    import folder_paths
    import nodes
    import numpy as np
    from PIL import Image
    from comfy_extras.nodes_compositing import JoinImageWithAlpha
    from comfy_extras.nodes_hunyuan import EmptyHunyuanLatentVideo
    from comfy_extras.nodes_mask import ImageToMask, InvertMask
    from comfy_extras.nodes_model_advanced import ModelSamplingSD3

    output = Path(job["Output"])
    output.mkdir(parents=True, exist_ok=True)
    folder_paths.set_output_directory(str(output))
    for category, directory in job["Folders"].items():
        folder_paths.add_model_folder_path(category, directory, is_default=True)
    comfy.utils.set_progress_bar_global_hook(
        lambda value, total, preview=None, *args, **kwargs: emit("progress", step=int(value), total=int(total)))
    emit("hardware", device=device, torch=torch.__version__, free_bytes=environment["FreeBytes"])

    names = job["Models"]
    settings = job["Draft"]
    with torch.inference_mode():
        emit("stage", name="conditioning")
        encoder = nodes.CLIPLoader().load_clip(names["Encoder"], "wan", "default")[0]
        positive = nodes.CLIPTextEncode().encode(encoder,
            "The background of this video is transparent. " + settings["Prompt"])[0]
        negative = nodes.CLIPTextEncode().encode(encoder,
            "opaque background, static image, subtitles, text, blurred details, compression artefacts")[0]
        del encoder
        emit("stage", name="loading")
        model = nodes.UNETLoader().load_unet(names["Diffusion"], "default")[0]
        model = nodes.LoraLoaderModelOnly().load_lora_model_only(model, names["Lora"], 1.0)[0]
        model = ModelSamplingSD3().patch(model, 5.0)[0]
        latent = EmptyHunyuanLatentVideo.execute(settings["Width"], settings["Height"], settings["Frames"], 1)[0]
        emit("stage", name="sampling")
        take = nodes.KSampler().sample(model, settings["Seed"], 20, 6.0, "uni_pc", "simple",
                                      positive, negative, latent, denoise=1.0)[0]
        del model
        comfy.model_management.unload_all_models()
        comfy.model_management.soft_empty_cache()
        emit("stage", name="decoding")
        rgb_vae = nodes.VAELoader().load_vae(names["RgbVae"])[0]
        rgb = nodes.VAEDecode().decode(rgb_vae, take)[0].cpu()
        del rgb_vae
        alpha_vae = nodes.VAELoader().load_vae(names["AlphaVae"])[0]
        alpha_rgb = nodes.VAEDecode().decode(alpha_vae, take)[0].cpu()
        mask = ImageToMask.execute(alpha_rgb, "red")[0]
        alpha = InvertMask.execute(mask)[0]
        rgba = JoinImageWithAlpha.execute(rgb, alpha)[0]
        if rgba.shape != (settings["Frames"], settings["Height"], settings["Width"], 4) or not torch.isfinite(rgba).all():
            raise ValueError("Wan-Alpha returned an invalid RGBA sequence.")

        lo, hi, soft = 255, 0, 0
        for index, frame in enumerate(rgba):
            pixels = (frame.clamp(0, 1) * 255).round().to(torch.uint8).numpy()
            plane = pixels[:, :, 3]
            lo, hi = min(lo, int(plane.min())), max(hi, int(plane.max()))
            soft += int(np.count_nonzero((plane > 16) & (plane < 239)))
            Image.fromarray(pixels, "RGBA").save(output / f"frame-{index:03d}.png")
        if lo > 32 or hi < 96 or soft < 1:
            raise ValueError("Wan-Alpha did not produce visible material with a transparent background and soft alpha.")
        emit("result", frames=int(rgba.shape[0]), alpha_min=lo, alpha_max=hi, soft_pixels=soft)


if __name__ == "__main__":
    with open(sys.argv[1], encoding="utf-8-sig") as file:
        generate(json.load(file))
