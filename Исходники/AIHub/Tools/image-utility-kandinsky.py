"""Run the official ImageSR pipeline with locally verified files."""

import argparse
import gc
from pathlib import Path
import sys


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--dependencies", required=True)
    parser.add_argument("--torch", required=True)
    parser.add_argument("--wheel", required=True)
    parser.add_argument("--models", required=True)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--input")
    parser.add_argument("--output")
    parser.add_argument("--width", type=int)
    parser.add_argument("--height", type=int)
    parser.add_argument("--creativity", type=int, default=4, choices=range(9))
    args = parser.parse_args()
    sys.path[0:0] = [args.wheel, args.dependencies, args.torch]
    import torch
    from PIL import Image, ImageOps
    from kandinsky_image_sr import KandinskyImageSRPipeline

    candidates = [(torch.cuda.mem_get_info(i)[0], i) for i in range(torch.cuda.device_count())
                  if torch.cuda.get_device_capability(i)[0] >= 8]
    if not candidates:
        raise RuntimeError("ImageUtility.Ai.KandinskyGpuRequired")
    free, index = max(candidates)
    device = torch.device("cuda", index)
    if args.check:
        return

    with Image.open(args.input) as original:
        image = ImageOps.exif_transpose(original).convert("RGB")
    ratio = max(args.width, args.height) / max(image.size)
    factor = 4 if ratio >= 4 else 2 if ratio >= 2 else 1
    prepared = tuple(max(1, round(dimension / factor)) for dimension in (args.width, args.height))
    if image.size != prepared:
        image = image.resize(prepared, Image.Resampling.LANCZOS)

    def run(offload):
        pipe = KandinskyImageSRPipeline.from_pretrained(args.models, dtype=torch.bfloat16, local_files_only=True)
        if offload == "sequential":
            pipe.enable_sequential_cpu_offload(device=device)
        elif offload == "model":
            pipe.enable_model_cpu_offload(device=device)
        else:
            pipe.to(device)

        predict_tiles = pipe._tile_predictions

        def tracked(chunks, *rest, **kwargs):
            chunks = list(chunks)
            for done, prediction in enumerate(predict_tiles(iter(chunks), *rest, **kwargs), 1):
                yield prediction
                print(f"LOPATA_PROGRESS {0.05 + 0.9 * done / len(chunks):.6f}", flush=True)

        pipe._tile_predictions = tracked
        return pipe(image, upscale_factor=factor, creativity=args.creativity).images[0]

    mode = "sequential" if free < 11 * 1024**3 else "model" if free < 15 * 1024**3 else "gpu"
    try:
        result = run(mode)
    except torch.cuda.OutOfMemoryError:
        if mode == "sequential":
            raise
        result = None
    if result is None:
        gc.collect()
        torch.cuda.empty_cache()
        print("LOPATA_STAGE ImageUtility.Ai.KandinskyHybrid", flush=True)
        result = run("sequential")
    size = (args.width, args.height)
    if result.size != size:
        result = result.resize(size, Image.Resampling.LANCZOS)
    result.save(Path(args.output), format="PNG")
    print("LOPATA_PROGRESS 1", flush=True)


if __name__ == "__main__":
    main()
