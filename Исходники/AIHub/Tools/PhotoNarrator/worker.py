"""Local, request-file worker for the Simple Live Narrator utility."""

import argparse
import json
import math
import os
from pathlib import Path
import subprocess
import sys

import cv2
import numpy as np
from PIL import Image, ImageOps

# The managed embeddable Python excludes a script's directory from imports.
sys.path.insert(0, str(Path(__file__).resolve().parent))

from composition import Composition
from markings import MouthHintRequired, auto_marking
from motion import ANALYSIS_RATE, blink_activity, capacities, mouth_activity, source_eye_state
from portrait import prepare


FPS = 24
MAX_SIDE = 4096


def normalize(request):
    with Image.open(request["source"]) as original:
        if getattr(original, "is_animated", False):
            raise ValueError("A still image is required.")
        image = ImageOps.exif_transpose(original).convert("RGBA")
        image.thumbnail((MAX_SIDE, MAX_SIDE), Image.Resampling.LANCZOS)
        if min(image.size) < 3:
            raise ValueError("The image must be at least three pixels on each side.")
        image.save(request["image"], compress_level=1)
        return {"width": image.width, "height": image.height,
                "preferDrawing": original.format in ("PNG", "WEBP")}


def mark(request):
    try:
        profile, method = auto_marking(Path(request["image"]), Path(request["model"]), request["hint"],
                                       prefer_drawing=request["preferDrawing"])
        return {"annotation": profile, "method": method}
    except MouthHintRequired:
        return {"needsMouth": True}


def rgba(path):
    if path:
        with Image.open(path) as image:
            return np.array(image.convert("RGBA"))
    return None


def encode(request, composed, mouth, eyes, folder):
    still, destination = folder / "still.png", Path(request["output"])
    Image.fromarray(composed.still).save(still, compress_level=1)
    region = composed.region
    has_patch = min(region.size) > 0
    duration = len(mouth) / FPS
    args = [request["ffmpeg"], "-hide_banner", "-nostdin", "-v", "error", "-n",
            "-filter_complex_threads", "1",
            "-protocol_whitelist", "file,pipe", "-threads", "1", "-loop", "1",
            "-framerate", str(FPS), "-i", str(still)]
    if has_patch:
        args += ["-thread_queue_size", "8", "-f", "rawvideo", "-pixel_format", "rgb24",
                 "-video_size", f"{region.size[0]}x{region.size[1]}", "-framerate", str(FPS), "-i", "pipe:0"]
    args += ["-protocol_whitelist", "file,pipe", "-i", request["audio"]]
    if has_patch:
        args += ["-filter_complex", f"[0:v][1:v]overlay=x={region.left}:y={region.top}:format=yuv420:shortest=1,setsar=1[v]",
                 "-map", "[v]", "-map", "2:a:0"]
    else:
        args += ["-vf", "setsar=1", "-map", "0:v:0", "-map", "1:a:0"]
    args += ["-frames:v", str(len(mouth)), "-t", f"{duration:.9f}",
             "-c:v", "libopenh264", "-threads:v", "2", "-b:v", "4M", "-g", str(FPS * 2),
             "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-map_metadata", "-1",
             "-metadata", f"LOPATA_VIDEO={request['provenance']}", "-metadata", "encoded_by=LOPATA",
             "-metadata", f"LOPATA_NARRATOR_RUN={request['run']}",
             "-movflags", "+faststart+use_metadata_tags", str(destination)]
    with (folder / "ffmpeg.log").open("wb") as errors:
        with subprocess.Popen(args, stdin=subprocess.PIPE if has_patch else subprocess.DEVNULL,
                              stdout=subprocess.DEVNULL, stderr=errors) as child:
            try:
                if has_patch:
                    with child.stdin as pipe:
                        for index, (level, blink) in enumerate(zip(mouth, eyes, strict=True)):
                            pipe.write(memoryview(composed.patch(int(level), int(blink))))
                            if index % FPS == 0:
                                print(f"progress={index / len(mouth):.6f}", flush=True)
            except BrokenPipeError:
                child.wait()
            status = child.wait()
    if status or not destination.is_file() or destination.stat().st_size < 512:
        raise RuntimeError((folder / "ffmpeg.log").read_text("utf-8", errors="replace")[-3500:])


def calculate_motion(request):
    audio = capacities(request["ffmpeg"], request["audio"], None)
    count = math.ceil(audio.size * FPS / ANALYSIS_RATE)
    if request["guide"] is None:
        mouth = np.zeros(count, dtype=np.int32)
    else:
        guide = audio if request["guide"] == request["audio"] else capacities(request["ffmpeg"], request["guide"], None)
        mismatch = abs(audio.size - guide.size)
        if mismatch > round(ANALYSIS_RATE * .02):
            raise ValueError("The guide track duration does not match the original.")
        guide = guide[:audio.size] if guide.size >= audio.size else np.pad(guide, (0, audio.size - guide.size))
        mouth, _ = mouth_activity(guide, FPS)
    state = source_eye_state(request["annotation"])
    eyes, _ = blink_activity(count, FPS, request["seed"], state)
    return mouth, eyes, state


def atlas(request):
    pixels = rgba(request["image"])
    portrait = prepare(pixels, request["annotation"])
    folder = Path(request["atlas"])
    features = []
    for index, feature in enumerate([portrait.mouth] + portrait.eyes):
        bounds = feature.box
        width, height = bounds.size
        ratio = min(1., 384 / max(width, height))
        frame_width, frame_height = max(1, round(width * ratio)), max(1, round(height * ratio))
        columns = 5
        rows = math.ceil(len(feature.frames) / columns)
        grid = Image.new("RGBA", (frame_width * columns, frame_height * rows))
        frame_pixels = np.empty((height, width, 4), dtype=np.uint8)
        frame_pixels[..., 3] = pixels[bounds.slices][..., 3]
        for i, frame in enumerate(feature.frames):
            frame_pixels[..., :3] = frame
            image = Image.fromarray(frame_pixels)
            if ratio < 1:
                image = image.resize((frame_width, frame_height), Image.Resampling.LANCZOS)
            grid.paste(image, ((i % columns) * frame_width, (i // columns) * frame_height))
        output = folder / f"feature-{index}.png"
        grid.save(output, compress_level=1)
        features.append({"path": str(output), "box": [bounds.left, bounds.top, width, height],
                         "size": [frame_width, frame_height], "columns": columns, "count": len(feature.frames)})
    return {"features": features}


def render(request, folder):
    cv2.setNumThreads(1)
    pixels = rgba(request["image"])
    annotation = request["annotation"]
    prepared = prepare(pixels, annotation)
    composed = Composition(tuple(request["size"]), prepared, pixels, request["transforms"],
                           rgba(request["background"]), rgba(request["frame"]))
    mouth, eyes, state = calculate_motion(request)
    encode(request, composed, mouth, eyes, folder)
    return {"frames": len(mouth), "fps": FPS, "eyeState": state}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--request", type=Path, required=True)
    args = parser.parse_args()
    request = json.loads(args.request.read_text("utf-8-sig"))
    mode = request["mode"]
    if mode == "normalize":
        result = normalize(request)
    elif mode == "mark":
        result = mark(request)
    elif mode == "render":
        result = render(request, args.request.parent)
    elif mode == "atlas":
        result = atlas(request)
    elif mode == "motion":
        mouth, eyes, _ = calculate_motion(request)
        result = {"mouth": mouth.tolist(), "eyes": eyes.tolist(), "fps": FPS}
    else:
        raise ValueError("Unknown request mode.")
    temporary = args.request.with_suffix(".result.tmp")
    temporary.write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
    os.replace(temporary, args.request.with_suffix(".result.json"))


if __name__ == "__main__":
    main()
