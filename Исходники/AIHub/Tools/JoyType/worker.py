import os
from pathlib import Path
import sys

sys.dont_write_bytecode = True
folder = Path(sys.argv[1]).resolve()
model = Path(sys.argv[2]).resolve()
sys.path.insert(0, sys.argv[3])
device = sys.argv[4]
os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"
os.environ["HF_HOME"] = str(folder / "huggingface")

import json

import cv2
import numpy as np
import torch
from diffusers import StableDiffusionControlNetPipeline
from PIL import Image, PngImagePlugin


def main():
    with (folder / "input.json").open(encoding="utf-8") as source:
        request = json.load(source)
    with Image.open(folder / "mask.png") as source:
        alpha = source.convert("RGBA").getchannel("A")
    side = 512
    scale = (side - 48) / max(alpha.size)
    size = tuple(max(1, round(n * scale)) for n in alpha.size)
    origin = tuple((side - n) // 2 for n in size)
    frame = Image.new("L", (side, side))
    frame.paste(alpha.resize(size, Image.Resampling.LANCZOS), origin)
    edges = cv2.Canny(np.asarray(frame), 64, 100)
    if not np.any(edges):
        raise ValueError("No visible glyph outline")
    control = Image.fromarray(edges).convert("RGB")
    dtype = torch.float32 if device == "cpu" else torch.float16
    pipe = StableDiffusionControlNetPipeline.from_pretrained(
        model, torch_dtype=dtype, local_files_only=True, use_safetensors=True
    ).to(device)
    pipe.set_progress_bar_config(disable=True)
    prompt = f"Readable typography, {request['ModelStyle']}, single inscription, clear letter strokes"
    generated = pipe(
        prompt, negative_prompt="illegible letters, logo, decorative frame, extra letters, watermark, low quality",
        image=control, width=side, height=side, num_inference_steps=20, guidance_scale=7.5,
        controlnet_conditioning_scale=1.25, generator=torch.Generator(device="cpu").manual_seed(request["Seed"]),
    )
    if any(generated.nsfw_content_detected or ()):
        print("joytype-result-filtered", file=sys.stderr)
        return 23
    cropped = generated.images[0].crop((*origin, origin[0] + size[0], origin[1] + size[1]))
    result = cropped.resize(alpha.size, Image.Resampling.LANCZOS).convert("RGBA")
    result.putalpha(alpha)
    info = PngImagePlugin.PngInfo()
    info.add_itxt("Software", "LOPATA " + request["ProgramVersion"])
    info.add_itxt("LOPATA", json.dumps({"operation": "style-text", "model": request["ModelRevision"], "seed": request["Seed"]}))
    staged = folder / "styled.tmp"
    result.save(staged, format="PNG", pnginfo=info)
    staged.replace(folder / "styled.png")
    return 0


if __name__ == "__main__":
    sys.exit(main())
