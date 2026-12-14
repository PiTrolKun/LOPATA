"""Select short representatives from reference recordings and contrasting examples."""

from dataclasses import dataclass
from hashlib import file_digest
from io import BytesIO
import json
from pathlib import Path
import re
import subprocess
import wave

import numpy as np

from prepare_inputs import AUDIO_SUFFIXES, PROBE_FORMATS, checked_absolute_path


CLIP_SECONDS = 8
ANALYSIS_RATE = 16000
MAX_WINDOWS = 5
FFT_SIZE = 512
EXCLUSIONS = (
    (r"distort|overdriv|clipp|перегруз|дистор|клипп", (0, 5)),
    (r"shout|scream|крик|ор[а-я]|крич", (1, 4)),
    (r"noise|hiss|buzz|шум|шипен|гул", (2, 5)),
    (r"instrumental|без\s+вокала|проигрыш|инструментал", (3,)),
)


@dataclass(frozen=True)
class Fragment:
    source: Path
    offset: float
    length: float
    features: np.ndarray


def command(args):
    return subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True, timeout=30, check=True,
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout


def locate(path):
    file = checked_absolute_path(Path(path))
    if not file.is_file() or file.suffix.lower() not in AUDIO_SUFFIXES:
        raise ValueError(f"Unsupported or missing audio: {file.name}")
    return file


def audio_input(path):
    return ["-protocol_whitelist", "file,pipe", "-format_whitelist", PROBE_FORMATS, "-i", str(path)]


def decode_window(ffmpeg, path, offset, length):
    wav = command([str(ffmpeg), "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", str(offset),
                   *audio_input(path), "-t", str(length), "-map", "0:a:0", "-ac", "1", "-ar", str(ANALYSIS_RATE),
                   "-c:a", "pcm_s16le", "-f", "wav", "pipe:1"])
    with wave.open(BytesIO(wav), "rb") as audio:
        if (audio.getnchannels(), audio.getsampwidth(), audio.getframerate()) != (1, 2, ANALYSIS_RATE):
            raise ValueError("The audio analysis input has an unexpected PCM format.")
        return audio.readframes(round(length * ANALYSIS_RATE) + 1)


def describe(pcm):
    signal = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768
    if len(signal) < ANALYSIS_RATE or np.sqrt(np.mean(signal ** 2)) < 0.002:
        return None
    frames = np.lib.stride_tricks.sliding_window_view(signal, FFT_SIZE)[::256]
    power = np.abs(np.fft.rfft(frames * np.hanning(FFT_SIZE))) ** 2
    frame_energy = np.sqrt(np.mean(frames ** 2, axis=1))
    active = frame_energy > max(0.003, float(np.quantile(frame_energy, 0.75)) / 5)
    power, frame_energy = power[active], frame_energy[active]
    if len(power) < 8:
        return None
    spectrum = np.mean(power, axis=0)
    bins = np.fft.rfftfreq(FFT_SIZE, 1 / ANALYSIS_RATE)
    total = max(float(spectrum.sum()), 1e-12)
    bands = [(spectrum[(bins >= low) & (bins < high)].sum() / total)
             for low, high in zip((50, 180, 400, 900, 2000, 4000), (180, 400, 900, 2000, 4000, 8001))]
    voice_band = max(0.0, 1 - bands[2] - bands[3] - bands[4])
    flatness = np.exp(np.mean(np.log(power[:, 3:] + 1e-12), axis=1)) / np.mean(power[:, 3:] + 1e-12, axis=1)
    rough = np.mean(np.abs(np.diff(signal))) / max(np.mean(np.abs(signal)), 1e-6)
    return np.array([np.mean(np.abs(signal) > .975), np.quantile(frame_energy, .90), np.median(flatness),
                     voice_band, np.quantile(frame_energy, .90) / max(np.median(frame_energy), .001), rough,
                     *np.sqrt(np.asarray(bands)), float(active.mean())], dtype=np.float64)


def analyze(file, ffmpeg, ffprobe, stopped):
    info = json.loads(command([str(ffprobe), "-v", "error", "-select_streams", "a:0", "-show_entries",
                               "format=duration:stream=codec_type", "-of", "json", *audio_input(file)]))
    duration = float(info.get("format", {}).get("duration", 0))
    if not info.get("streams") or not np.isfinite(duration) or duration < 1:
        return []
    length = min(CLIP_SECONDS, duration)
    count = min(MAX_WINDOWS, max(1, int(duration // CLIP_SECONDS)))
    starts = [0.0] if count == 1 else np.linspace(0, duration - length, count).tolist()
    candidates = []
    for offset in starts:
        if stopped():
            raise InterruptedError("Audio selection interrupted.")
        features = describe(decode_window(ffmpeg, file, offset, length))
        if features is not None:
            candidates.append(Fragment(file, offset, length, features))
    return candidates


def select(positive, negative, exclusion):
    p = np.array([candidate.features for group in positive for candidate in group])
    n = np.array([candidate.features for group in negative for candidate in group])
    all_features = np.concatenate((p, n)) if len(n) else p
    scale = np.maximum(np.std(all_features, axis=0), np.array([.008, .015, .015, .05, .2, .06, *([.05] * 6), .08]))
    reference = np.median(p, axis=0)
    other = np.median(n, axis=0) if len(n) else None
    unwanted = sorted({i for pattern, indices in EXCLUSIONS if re.search(pattern, exclusion, re.IGNORECASE)
                       for i in indices})

    def score(candidate):
        normalized = (candidate.features - reference) / scale
        penalty = max(0.0, float(np.mean(normalized[unwanted]))) if unwanted else 0.0
        if other is None:
            contrast = 0.0
        else:
            contrast = min(float(np.linalg.norm((candidate.features - other) / scale)), 8.0) * .35
        return float(np.linalg.norm(normalized)) - contrast + penalty

    chosen = []
    for group in positive:
        eligible = [candidate for candidate in group if not len(n)
                    or float(np.linalg.norm((n - candidate.features) / scale, axis=1).min()) > .1]
        if eligible:
            chosen.append(min(eligible, key=score))
    return chosen


def prepare(options, folder, ffmpeg, ffprobe, stopped, update):
    refs = list(dict.fromkeys(locate(path) for path in options["references"]))
    negatives = list(dict.fromkeys(locate(path) for path in options["negatives"]))
    if not refs:
        raise ValueError("Choose at least one reference recording.")
    if set(refs) & set(negatives):
        raise ValueError("The same audio cannot be both a reference and an excluded example.")
    found = []
    for number, path in enumerate((*refs, *negatives), 1):
        try:
            found.append(analyze(path, ffmpeg, ffprobe, stopped))
        except (subprocess.SubprocessError, ValueError, OSError, wave.Error, EOFError):
            update("selection", "File could not be decoded: " + path.name, None)
            found.append([])
        update("selection", f"Analyzed audio {number}/{len(refs) + len(negatives)}", number / (len(refs) + len(negatives)) * .2)
    positive = found[:len(refs)]
    if not any(positive):
        raise ValueError("No non-silent audio was found in the references.")
    if negatives and not any(found[len(refs):]):
        raise ValueError("No negative example could be decoded.")
    exclusion = options["exclusion"].strip()
    if exclusion and not any(re.search(pattern, exclusion, re.IGNORECASE) for pattern, _ in EXCLUSIONS):
        update("selection", "The description is outside the acoustic filters. Negative audio examples can guide that choice.", None)
    winners = select(positive, found[len(refs):], exclusion)
    if not winners:
        raise ValueError("The reference excerpts match the negative examples too closely.")
    folder.mkdir(exist_ok=True)
    items = []
    for number, fragment in enumerate(winners, 1):
        if stopped():
            raise InterruptedError("Audio selection interrupted.")
        file = folder / f"fragment-{number:03d}.wav"
        command([str(ffmpeg), "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", str(fragment.offset),
                 *audio_input(fragment.source), "-t", str(fragment.length), "-map", "0:a:0", "-map_metadata", "-1",
                 "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", str(file)])
        info = file.stat()
        with file.open("rb") as stream:
            digest = file_digest(stream, "sha256").hexdigest()
        items.append({"path": str(file), "relativePath": file.name, "sizeBytes": info.st_size,
                      "modifiedTimeNs": info.st_mtime_ns, "sha256": digest, "durationSeconds": fragment.length,
                      "caption": options["style"]})
    update("selection", f"Selected {len(items)} excerpts from the reference recordings", .2)
    return {"items": items, "kind": "lopata-excerpts"}
