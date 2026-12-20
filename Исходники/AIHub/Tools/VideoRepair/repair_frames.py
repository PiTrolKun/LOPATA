"""Media boundary for the H3 repair worker. User-facing assembly is a separate step."""
from fractions import Fraction
import json
import math
from pathlib import Path
import tempfile


FPS = 24
MAX_FRAMES = 243


def canvas(width, height):
    # Both orientations use the same local repair budget, rounded to the H3 grid.
    if min(width, height) <= 0 or max(width, height) > 16 * min(width, height):
        raise ValueError("Unsupported video aspect ratio")
    scale = math.sqrt((512 * 896) / (width * height))
    return tuple(max(32, round(d * scale / 32) * 32) for d in (width, height))


def read_batch(path, settings, as_mask=False, detail=False):
    """Read only the pre-selected 24 fps portion. Never truncate a long request silently."""
    import av
    import numpy as np
    from PIL import Image

    # Passing a file object keeps long Windows paths out of libavformat's URL handling.
    with Path(path).open("rb") as source, av.open(source) as container:
        if not container.streams.video:
            raise ValueError("No video stream")
        video = container.streams.video[0]
        if video.average_rate and abs(float(video.average_rate) - FPS) > .02:
            raise ValueError("The H3 working clip must be 24 fps")
        w, h = settings.get("Width"), settings.get("Height")
        if not w and not h:
            if detail:
                # The close-up crop gets its own H3-sized canvas later.
                scale = min(1., 1920 / max(video.width, video.height))
                w, h = [max(2, round(d * scale / 2) * 2) for d in (video.width, video.height)]
            else:
                w, h = canvas(video.width, video.height)
            settings.update(Width=w, Height=h)
        if not detail and (not w or not h or min(w, h) < 32 or w % 32 or h % 32 or w * h > 768 * 1344):
            raise ValueError("Invalid H3 canvas")
        frames = []
        mode = "gray" if as_mask else "rgb24"
        resample = Image.Resampling.NEAREST if as_mask else Image.Resampling.LANCZOS
        for frame in container.decode(video):
            if len(frames) >= MAX_FRAMES:
                raise ValueError("H3 repair window exceeds 243 frames")
            pixels = frame.to_ndarray(format=mode)
            if (frame.width, frame.height) != (w, h):
                pixels = np.asarray(Image.fromarray(pixels).resize((w, h), resample))
            frames.append(pixels)
    if not frames:
        raise ValueError("Empty video stream")
    count = len(frames)
    # The pinned Ref2VA is trained from 124 frames. Pad the context without
    # changing the timestamps of any real frame, then discard the extra tail.
    length = max(124, 5 + 17 * math.ceil((count - 5) / 17))
    frames.extend([frames[-1]] * (length - count))
    batch = np.stack(frames)
    if as_mask:
        batch = batch > 127
        if not batch.any():
            raise ValueError("Empty editable region")
    return batch, count


def write_output(path, images, count, provenance, closeup=None):
    import av
    import torch

    if len(images) < count or images.ndim != 4 or images.shape[3] != 3:
        raise ValueError("Unexpected H3 video output")
    target = Path(path).resolve()
    # Do not publish a truncated stream, even if a decoder accepts the first few frames.
    with tempfile.NamedTemporaryFile(dir=target.parent, suffix=".mp4", delete=False) as handle:
        temp = Path(handle.name)
    try:
        with temp.open("wb") as file, av.open(file, "w", format="mp4",
                                              options={"movflags": "+use_metadata_tags"}) as output:
            output.metadata["encoded_by"] = "LOPATA " + provenance["ProgramVersion"]
            output.metadata["LOPATA_VIDEO"] = json.dumps(provenance, ensure_ascii=False)
            stream = output.add_stream("libx264", rate=FPS)
            height, width = (closeup.base if closeup is not None else images).shape[1:3]
            stream.height, stream.width = height, width
            stream.pix_fmt = "yuv420p"
            stream.options = {"crf": "13", "preset": "veryfast"}
            for i, image in enumerate(images[:count]):
                if not torch.isfinite(image).all():
                    raise ValueError("Non-finite pixels in H3 output")
                pixels = image.clamp(0, 1).mul_(255).round_().byte().cpu().contiguous().numpy()
                if closeup is not None:
                    pixels = closeup.composite(pixels, i)
                frame = av.VideoFrame.from_ndarray(pixels, format="rgb24")
                frame.pts = i
                frame.time_base = Fraction(1, FPS)
                for packet in stream.encode(frame):
                    output.mux(packet)
            for packet in stream.encode():
                output.mux(packet)
        with temp.open("rb") as file, av.open(file) as check:
            stream = check.streams.video[0]
            if (stream.frames != count or stream.average_rate != FPS or
                    (stream.height, stream.width) != (height, width) or
                    "lopata_video" not in {key.lower() for key in check.metadata}):
                raise ValueError("Incomplete H3 repair output")
        # On Windows rename fails when another operation already owns this name.
        if target.exists():
            raise FileExistsError(target)
        temp.rename(target)
        return width, height
    finally:
        temp.unlink(missing_ok=True)
