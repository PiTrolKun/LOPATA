"""Prepare synthetic and private training examples with pinned FTW encoders on CPU."""

from collections.abc import Callable, Iterable, Iterator
from hashlib import file_digest
from io import BytesIO
import json
import math
import os
from pathlib import Path
import re
import stat
import subprocess
import wave

import torch
from safetensors import safe_open
from torch.nn import functional as F
from transformers import Wav2Vec2FeatureExtractor

from audio_assets_smoke import (
    MERT_WEIGHTS,
    TOKENIZER_WEIGHTS,
    load_model_class,
    rebuild_rotary_buffers,
    verify_mert_files,
    verify_weights,
)
from prepare_inputs import PROBE_FORMATS, audio_from_entry, check_path_components, checked_absolute_path
from semantic import MERT_LAYER, MERT_SAMPLE_RATE, SemanticTokenizer, TokenizerHead
from vae import HOP, SAMPLE_RATE, YuE2VAE


MAX_TRACK_SECONDS = 15 * 60
VAE_CORE_FRAMES = 250
VAE_HALO_FRAMES = 12
MERT_WINDOW_SECONDS = 30


class FullTrackStopped(Exception):
    """The supervisor requested a stop during private audio preparation."""


class LocalSemanticTokenizer(SemanticTokenizer):
    """Use Ruach tokenization with verified local model code and weight-only loading."""

    def __init__(self, mert: Path, tokenizer: Path):
        torch.nn.Module.__init__(self)
        sources = verify_mert_files(mert)
        verify_weights(mert / "model.safetensors", MERT_WEIGHTS)
        verify_weights(tokenizer, TOKENIZER_WEIGHTS)
        if any((mert / name).exists() for name in ("model.safetensors.index.json", "adapter_config.json")):
            raise ValueError("The pinned MERT must be used without shards or adapters.")

        model_class = load_model_class(sources)
        self.processor = Wav2Vec2FeatureExtractor(**json.loads(sources["preprocessor_config.json"]))
        config = model_class.config_class.from_dict(json.loads(sources["config.json"]))
        self.mert, loading = model_class.from_pretrained(
            str(mert), config=config, local_files_only=True, use_safetensors=True,
            attn_implementation="sdpa", experts_implementation="eager", output_loading_info=True,
        )
        if any(loading.get(name) for name in ("missing_keys", "unexpected_keys", "mismatched_keys", "error_msgs")):
            raise ValueError("The pinned MERT state does not fully match its model class.")
        if next(self.mert.parameters()).device.type != "cpu":
            raise ValueError("The audio fixture requires CPU placement.")
        rebuild_rotary_buffers(torch, self.mert)

        self.head = TokenizerHead()
        checkpoint = torch.load(tokenizer, map_location="cpu", weights_only=True)
        self.head.load_state_dict(checkpoint["model"], strict=True)
        self.eval().requires_grad_(False)


def identify_source(info: os.stat_result) -> tuple[int, int, int, int]:
    return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns


def verify_local_recording(item: dict, music_root: Path) -> tuple[Path, os.stat_result]:
    relative_path = item.get("relativePath")
    supplied_path = item.get("path")
    if not isinstance(relative_path, str) or not isinstance(supplied_path, str):
        raise ValueError("Both audio paths are required in the excerpt manifest.")
    root = checked_absolute_path(music_root)
    path = audio_from_entry(root, relative_path)
    if Path(supplied_path) != path:
        raise ValueError("The manifest paths do not identify the same local audio file.")

    size, modified = item.get("sizeBytes"), item.get("modifiedTimeNs")
    before = path.lstat()
    if (type(size) is not int or type(modified) is not int or not stat.S_ISREG(before.st_mode) or
            before.st_size != size or before.st_mtime_ns != modified):
        raise ValueError("The selected recording has changed since inventory.")

    expected_hash = item.get("sha256")
    if expected_hash is not None:
        if not isinstance(expected_hash, str) or not re.fullmatch("[0-9a-fA-F]{64}", expected_hash):
            raise ValueError("The manifest has an invalid recording SHA-256.")
        with path.open("rb") as stream:
            if identify_source(os.fstat(stream.fileno())) != identify_source(before):
                raise ValueError("The selected recording changed before hashing.")
            if file_digest(stream, "sha256").hexdigest() != expected_hash.lower():
                raise ValueError("The selected recording does not match the manifest SHA-256.")

    return path, before


def decode_pcm16(
    ffmpeg: Path, path: Path, before: os.stat_result,
    *, start: float | None, seconds: float, timeout: int,
) -> bytes:
    ffmpeg = checked_absolute_path(ffmpeg)
    if not ffmpeg.is_file():
        raise ValueError("The local FFmpeg executable was not found.")
    check_path_components(path)
    if identify_source(path.lstat()) != identify_source(before):
        raise ValueError("The selected recording changed before decoding.")
    input_seek = [] if start is None else ["-ss", f"{start:.6f}"]
    command = [
        str(ffmpeg), "-nostdin", "-hide_banner", "-loglevel", "error",
        "-protocol_whitelist", "file", "-format_whitelist", PROBE_FORMATS,
        "-threads", "2", *input_seek, "-i", str(path),
        "-map", "0:a:0", "-vn", "-sn", "-dn", "-t", f"{seconds:.6f}",
        "-ar", str(SAMPLE_RATE), "-ac", "2", "-c:a", "pcm_s16le", "-f", "wav", "pipe:1",
    ]
    try:
        decoded = subprocess.run(
            command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
            check=True, timeout=timeout, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        ).stdout
    except subprocess.TimeoutExpired:
        raise ValueError(f"FFmpeg exceeded {timeout} seconds while decoding the selected recording.") from None
    except subprocess.CalledProcessError as error:
        raise ValueError(f"FFmpeg rejected the chosen decoding settings (exit {error.returncode}).") from None
    except OSError:
        raise ValueError("The local FFmpeg process could not start.") from None
    check_path_components(path)
    if identify_source(path.lstat()) != identify_source(before):
        raise ValueError("The selected recording changed during decoding.")
    return decoded


def read_pcm16(decoded: bytes, max_samples: int) -> torch.Tensor:
    with wave.open(BytesIO(decoded), "rb") as audio:
        if (audio.getframerate(), audio.getnchannels(), audio.getsampwidth()) != (SAMPLE_RATE, 2, 2):
            raise ValueError("FFmpeg did not return 48 kHz stereo PCM16.")
        data = audio.readframes(max_samples + 1)
    if not data or len(data) % 4:
        raise ValueError("FFmpeg returned incomplete stereo samples.")
    return torch.frombuffer(bytearray(data), dtype=torch.int16).reshape(-1, 2)


def check_running(should_stop: Callable[[], bool]) -> None:
    if should_stop():
        raise FullTrackStopped()


def decode_full_recording(ffmpeg: Path, item: dict, music_root: Path) -> torch.Tensor:
    duration = item.get("durationSeconds")
    if type(duration) not in (int, float) or not math.isfinite(duration) or not 1 <= duration <= MAX_TRACK_SECONDS:
        raise ValueError(f"A full recording must be between 1 and {MAX_TRACK_SECONDS} seconds.")
    path, before = verify_local_recording(item, music_root)
    # One extra hop lets us reject overlong files instead of accepting a truncated prefix.
    decoded = decode_pcm16(
        ffmpeg, path, before, start=None, seconds=MAX_TRACK_SECONDS + HOP / SAMPLE_RATE, timeout=120,
    )
    pcm = read_pcm16(decoded, MAX_TRACK_SECONDS * SAMPLE_RATE)
    seconds = pcm.shape[0] / SAMPLE_RATE
    if not 1 <= seconds <= MAX_TRACK_SECONDS or abs(seconds - duration) > 2:
        raise ValueError("The complete decoded recording length does not match the bounded manifest.")
    return pcm


def encode_full_vae(vae: YuE2VAE, pcm: torch.Tensor, frames: int, should_stop: Callable[[], bool]) -> torch.Tensor:
    latents = torch.empty((frames, 64), dtype=torch.bfloat16)
    # The pinned encoder has 1920-sample stride and inclusive support
    # [-18991, 20846] relative to a frame's origin. Twelve hops cover both sides.
    for core_start in range(0, frames, VAE_CORE_FRAMES):
        check_running(should_stop)
        core_end = min(frames, core_start + VAE_CORE_FRAMES)
        start = max(0, core_start - VAE_HALO_FRAMES)
        end = min(frames, core_end + VAE_HALO_FRAMES)
        segment = pcm[start * HOP:end * HOP].T.contiguous().float() / 32768
        pad = (end - start) * HOP - segment.shape[-1]
        if pad:
            segment = F.pad(segment, (0, pad))
        encoded = vae.encode(segment[None])[0].T
        if encoded.shape != (end - start, 64):
            raise ValueError("The VAE frame count differs from the aligned tile.")
        latents[core_start:core_end] = encoded[core_start - start:core_end - start]
    return latents


def tokenize_full_recording(
    semantic: LocalSemanticTokenizer, pcm: torch.Tensor, frames: int, should_stop: Callable[[], bool],
) -> tuple[torch.Tensor, int]:
    import torchaudio

    mono = pcm[:, 0].float().add_(pcm[:, 1]).mul_(1 / 65536)
    mono = F.pad(mono, (0, frames * HOP - pcm.shape[0]))
    mono24 = torchaudio.functional.resample(mono, SAMPLE_RATE, MERT_SAMPLE_RATE)
    del mono
    window = MERT_WINDOW_SECONDS * MERT_SAMPLE_RATE
    tail = mono24.shape[0] % window
    tail_padding = MERT_SAMPLE_RATE - tail if 0 < tail < MERT_SAMPLE_RATE else 0
    if tail_padding:
        # Upstream ignores MERT chunks below one second. Pad the tail for inference and trim after alignment.
        mono24 = F.pad(mono24, (0, tail_padding))

    # Match the pinned MERT pass and the global interpolation, with one upstream window per batch.
    features = []
    for start in range(0, mono24.shape[0], window):
        check_running(should_stop)
        chunk = mono24[start:start + window]
        inputs = semantic.processor([chunk.numpy()], sampling_rate=MERT_SAMPLE_RATE, return_tensors="pt")
        output = semantic.mert(**inputs, output_hidden_states=True)
        features.append(output.hidden_states[MERT_LAYER].reshape(-1, 1024).float())
        del output
    all_features = torch.cat(features)
    if not torch.isfinite(all_features).all().item():
        raise ValueError("MERT returned non-finite features.")
    target_frames = round(mono24.shape[0] / MERT_SAMPLE_RATE * (SAMPLE_RATE // HOP))
    aligned = F.interpolate(all_features.T[None], size=target_frames, mode="linear", align_corners=False)[0].T
    del all_features, features, mono24

    # Check the stop signal before each pinned tokenizer-head window as well.
    hook = semantic.head.register_forward_pre_hook(lambda *_: check_running(should_stop))
    try:
        tokens = semantic.tokens_from_features(aligned[:frames])
    finally:
        hook.remove()
    return tokens, tail_padding


def prepare_full_tracks(
    weights: Path, mert: Path, tokenizer: Path, ffmpeg: Path, items: Iterable[dict],
    *, should_stop: Callable[[], bool], music_root: Path,
) -> Iterator[tuple[torch.Tensor, torch.Tensor, dict]]:
    """Encode complete songs with bounded neural windows and report tail padding."""
    vae = semantic = None
    try:
        for item in items:
            check_running(should_stop)
            pcm = decode_full_recording(ffmpeg, item, music_root)
            check_running(should_stop)
            samples = pcm.shape[0]
            frames = (samples + HOP - 1) // HOP
            with torch.no_grad():
                if vae is None:
                    vae = load_local_vae(weights)
                latents = encode_full_vae(vae, pcm, frames, should_stop)
                check_running(should_stop)
                if semantic is None:
                    semantic = LocalSemanticTokenizer(mert, tokenizer)
                tokens, tail_padding = tokenize_full_recording(semantic, pcm, frames, should_stop)
                if latents.shape[0] != frames or tokens.shape != (frames,):
                    raise ValueError("The full recording lost a frame during alignment.")
                latents, tokens = align_frames(latents, tokens)
            del pcm
            check_running(should_stop)
            yield latents, tokens, {
                "mode": "full-recording",
                "frames": frames,
                "decodedSamples": samples,
                "sampleRate": SAMPLE_RATE,
                "vaePaddingSamples": frames * HOP - samples,
                "mertTailPaddingSamples": tail_padding,
                "mertSampleRate": MERT_SAMPLE_RATE,
                "vaeCoreFrames": VAE_CORE_FRAMES,
                "vaeHaloFrames": VAE_HALO_FRAMES,
                "mertWindowSeconds": MERT_WINDOW_SECONDS,
            }
    except FullTrackStopped:
        return


def load_local_vae(weights: Path) -> YuE2VAE:
    # Match Ruach cache.load_vae without importing the Studio's path helpers.
    with safe_open(str(weights), framework="pt", device="cpu") as source:
        vae_weights = {
            key.removeprefix("vae."): source.get_tensor(key)
            for key in source.keys()
            if key.startswith("vae.")
        }
        return YuE2VAE.load_from_state_dict(vae_weights, torch.float32).cpu().eval().requires_grad_(False)


def align_frames(latents: torch.Tensor, tokens: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
    frames = min(latents.shape[0], tokens.shape[0])
    latents = latents[:frames].to(dtype=torch.bfloat16).contiguous()
    tokens = tokens[:frames].to(dtype=torch.long).contiguous()
    if frames < 1 or latents.shape != (frames, 64) or tokens.shape != (frames,):
        raise ValueError("The synthetic audio did not produce aligned FTW frames.")
    if not torch.isfinite(latents).all().item() or tokens.min().item() < 0 or tokens.max().item() >= 32768:
        raise ValueError("The synthetic audio produced invalid VAE frames or codec IDs.")
    return latents, tokens
