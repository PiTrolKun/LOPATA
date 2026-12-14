"""Private full-track features and deterministic windows."""

import json
from pathlib import Path

import torch
from safetensors import safe_open
from safetensors.torch import save_file

from prepare_inputs import checked_absolute_path


def _validate_features(latents, tokens, info):
    frames = info.get("frames")
    if (type(frames) is not int or frames < 1 or latents.shape != (frames, 64) or
            tokens.shape != (frames,) or latents.dtype != torch.bfloat16 or tokens.dtype != torch.long):
        raise ValueError("Prepared track does not contain aligned BF16 latents and codec IDs.")
    if not torch.isfinite(latents).all().item() or int(tokens.min()) < 0 or int(tokens.max()) >= 32768:
        raise ValueError("Prepared track contains invalid audio features.")


class FullTrackInputs:
    def __init__(self, args, items, directory, contract_key, start, should_stop):
        from native_audio_fixture import prepare_full_tracks

        self.directory = directory
        self.contract_key = contract_key
        self.items = items
        self.should_stop = should_stop
        self.directory.mkdir(parents=True, exist_ok=True)
        missing = [item for index, item in enumerate(items[start:], start) if not self.path(index).is_file()]
        self.source = prepare_full_tracks(args.weights, args.mert, args.tokenizer, args.ffmpeg, missing,
                                          should_stop=should_stop, music_root=args.music_root)

    def path(self, index):
        return self.directory / f"track-{index + 1:02d}.safetensors"

    def read(self, index):
        path = self.path(index)
        if self.should_stop():
            raise InterruptedError("Stopped before preparing the next full track.")
        expected = {"contract": self.contract_key, "source_sha256": self.items[index]["sha256"], "track": str(index + 1)}
        if path.is_file():
            checked_absolute_path(path)
            with safe_open(str(path), framework="pt", device="cpu") as source:
                metadata = source.metadata() or {}
                if any(metadata.get(key) != value for key, value in expected.items()):
                    raise ValueError("Cached track identity differs from the selected input.")
                info = json.loads(metadata["info"])
                latents = source.get_tensor("latents")
                tokens = source.get_tensor("tokens")
            _validate_features(latents, tokens, info)
            return latents, tokens, info, True

        entry = next(self.source, None)
        if entry is None:
            raise InterruptedError("Stopped before the full track was prepared.")
        latents, tokens, info = entry
        _validate_features(latents, tokens, info)
        partial = path.with_suffix(".part")
        save_file({"latents": latents.contiguous(), "tokens": tokens.contiguous()}, str(partial),
                  metadata={**expected, "info": json.dumps(info, allow_nan=False)})
        partial.replace(path)
        return latents, tokens, info, False

    def close(self):
        self.source.close()
