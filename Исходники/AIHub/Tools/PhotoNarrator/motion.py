"""Motion timing carried over from the photo narrator stand."""

import math
import random
import subprocess

import numpy as np

from portrait import EYE_LEVELS, MOUTH_LEVELS

ANALYSIS_RATE = 16000


def capacities(ffmpeg, input_path, limit):
    command = [str(ffmpeg), "-nostdin", "-v", "error", "-threads", "1", "-protocol_whitelist", "file,pipe",
               "-i", str(input_path), "-map", "0:a:0"]
    if limit is not None:
        command += ["-t", str(limit)]
    decoder = subprocess.run(
        command + ["-ac", "1", "-ar", str(ANALYSIS_RATE), "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1"],
        capture_output=True, check=False,
    )
    if decoder.returncode or not decoder.stdout:
        raise ValueError(f"Cannot read the audio track: {decoder.stderr.decode('utf-8', 'replace').strip()}")
    return np.frombuffer(decoder.stdout, dtype="<i2")


def mouth_activity(samples, fps):
    count = math.ceil(samples.size * fps / ANALYSIS_RATE)
    edges = np.minimum(np.arange(count + 1, dtype=np.int64) * ANALYSIS_RATE // fps, samples.size)
    squared = (samples.astype(np.float64) / 32768) ** 2
    sums = np.r_[0., np.cumsum(squared)]
    rms2 = np.diff(sums[edges]) / np.maximum(1, np.diff(edges))
    levels = 10 * np.log10(np.maximum(rms2, 1e-10))
    audible = levels[levels > -54]
    reference = float(np.quantile(audible, .90)) if audible.size else -46.
    floor = min(-33., max(-47., reference - 24.))
    target = np.clip((levels - floor) / max(10., reference - floor), 0, 1) ** 1.25
    # Open promptly and close over a few frames. Small gaps between sounds
    # should not cause a visibly repeated snap back to the neutral pose.
    amounts = np.empty_like(target)
    current = 0.
    quiet = 0
    for index, value in enumerate(target):
        quiet = quiet + 1 if value == 0 else 0
        current += (value - current) * (.66 if value > current else .43)
        if quiet >= max(2, round(.125 * fps)):
            current = 0.
        amounts[index] = current
    return np.rint(amounts * MOUTH_LEVELS).astype(np.int32), levels


BLINK_INTERVALS = {
    "wide": (2.6, 5.0),
    "partly": (4.7, 8.5),
    "closed": (10.0, 18.0),
}


def source_eye_state(annotation):
    eye_specs = [mark for mark in annotation["features"][1:] if mark["enabled"]] if "features" in annotation else annotation.get("eyes", [])
    if not eye_specs:
        return "absent"
    if "eyeState" in annotation:
        state = annotation["eyeState"]
        if state not in BLINK_INTERVALS:
            raise ValueError("Choose wide, partly, or closed for the source eyes.")
        return state
    ratio = sum(sum(eye["depth"]) / (eye["points"][1][0] - eye["points"][0][0])
                for eye in eye_specs) / len(eye_specs)
    if ratio < .08:
        return "closed"
    return "wide" if ratio >= .34 else "partly"


def blink_activity(count, fps, seed, state):
    rng = random.Random(seed)
    frames = np.zeros(count, dtype=np.uint8)
    peaks = []
    if state == "absent":
        return frames, peaks
    interval = BLINK_INTERVALS[state]
    position = rng.uniform(*interval)
    while position + .14 < count / fps:
        peak = round(position * fps)
        closing = max(1, round(rng.uniform(.075, .105) * fps))
        opening = max(2, round(rng.uniform(.12, .17) * fps))
        for frame in range(max(0, peak - closing), min(count, peak + opening + 1)):
            phase = (frame - peak + closing) / closing if frame <= peak else 1 - (frame - peak) / opening
            frames[frame] = round(EYE_LEVELS * math.sin(math.pi / 2 * phase) ** 2)
        peaks.append(peak / fps)
        position += rng.uniform(*interval)
    return frames, peaks
