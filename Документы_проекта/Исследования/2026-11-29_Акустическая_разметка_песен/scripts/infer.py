"""Offline comparison on the published synthetic controls."""
from argparse import ArgumentParser
from hashlib import file_digest
from pathlib import Path
import json
import os
import sys
import time
import urllib.request
import wave

RATE = 16000
COMPONENTS = Path(__file__).resolve().parents[1] / "components.json"


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    part = path.with_suffix(".partial")
    part.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    part.replace(path)


def import_tools(repo, work, mode, components):
    runtimes = components / "Runtimes"
    dependencies = read(repo / "Исходники/AIHub/Tools/music-lyrics-components.json")
    pins = read(COMPONENTS)
    roots = []
    for item in dependencies:
        if not item["id"].startswith("runtime.gigaam"):
            continue
        if item["id"] == "runtime.gigaam.multilingual-v2":
            if item["version"] != pins["v2_revision"]:
                raise ValueError("This benchmark expects the pinned v2 source revision.")
            if mode == "ctc":
                continue
        folder = runtimes / item["id"] / item["version"] / item["importRoot"]
        if not folder.is_dir():
            raise FileNotFoundError(str(folder))
        roots.append(str(folder))
    legacy = work / "historical-ctc"
    if mode == "ctc":
        root = legacy / ("GigaAM-" + pins["historical_ctc_revision"])
        if not (root / "gigaam/__init__.py").is_file():
            raise FileNotFoundError("Run prepare_historical_ctc.py before the CTC benchmark.")
        roots.insert(0, str(root))
    roots.append(str(repo / "Исходники/AIHub/Tools"))
    sys.path[:0] = roots
    os.environ["HF_HUB_OFFLINE"] = "1"

    def offline(*_, **__):
        raise RuntimeError("The local benchmark requires preverified model files.")

    urllib.request.urlopen = offline
    import torch
    import numpy as np
    import gigaam
    torch.set_num_threads(4)
    if mode == "ctc":
        pin = next(item for item in pins["historical_ctc"] if item["name"] == "v3_ctc.ckpt")
        with (legacy / pin["name"]).open("rb") as stream:
            if file_digest(stream, "sha256").hexdigest() != pin["sha256"]:
                raise ValueError("Historical checkpoint hash mismatch.")
        cache, vad_path = legacy, None
    else:
        from music_lyrics_gigaam import approved_assets, local_upstream
        model = "model.gigaam.multilingual-v2"
        locations = {
            "multilingual_v2_rnnt.ckpt": model,
            "multilingual_v2_rnnt_raw_tokenizer.model": model + ".tokenizer-raw",
            "multilingual_v2_rnnt_e2e_tokenizer.model": model + ".tokenizer-e2e",
            "vad.ckpt": model + ".vad",
        }
        assets = approved_assets({"assets": {item["name"]: str(
            components / "Models" / locations[item["name"]] /
            ("multilingual-v2-" + item["sha256"][:12]) / item["name"])
            for item in pins["v2"] if item["name"] in locations}})
        local_upstream(gigaam, assets)
        cache = assets["multilingual_v2_rnnt.ckpt"].parent
        vad_path = assets["vad.ckpt"]
    return torch, np, gigaam, cache, vad_path


def decode_audio(path, np):
    with wave.open(str(path), "rb") as stream:
        if (stream.getnchannels(), stream.getsampwidth(), stream.getframerate()) != (1, 2, RATE):
            raise ValueError("Use the generated mono PCM16/16 kHz controls.")
        samples = stream.readframes(stream.getnframes())
    return np.frombuffer(samples, dtype="<i2").astype(np.float32) / 32768


def ctc_frames(model, waveform, torch, np, device):
    chunks = []
    stride = model.preprocessor.hop_length * int(model.cfg.encoder.subsampling_factor)
    for core_start in range(0, len(waveform), 20 * RATE):
        core_end = min(core_start + 20 * RATE, len(waveform))
        left, right = max(0, core_start - 2 * RATE), min(len(waveform), core_end + 2 * RATE)
        signal = torch.from_numpy(waveform[left:right])[None].to(device)
        lengths = torch.tensor([signal.shape[-1]], device=device)
        encoded, _ = model(signal, lengths)
        probs = model.head(encoded)[0].float().cpu().numpy()
        a, b = (core_start - left) // stride, min((core_end - left) // stride, len(probs))
        chunks.append(probs[a:b])
    return np.concatenate(chunks), stride


def word_row(word, shift=0.0):
    return {"text": word.text, "start": round(word.start + shift, 4), "end": round(word.end + shift, 4)}


def rnn_windows(model, waveform, torch, device, batch_size, core, pad):
    sections = []
    for a in range(0, len(waveform), int(core * RATE)):
        b = min(a + int(core * RATE), len(waveform))
        lo, hi = max(0, a - int(pad * RATE)), min(len(waveform), b + int(pad * RATE))
        if b - a < int(.2 * RATE) and sections:
            continue
        sections.append((a, b, lo, hi))
    outputs = {}
    all_windows = []
    for i in range(0, len(sections), batch_size):
        frames = sections[i:i + batch_size]
        inputs = [torch.from_numpy(waveform[lo:hi]) for _, _, lo, hi in frames]
        batch = torch.nn.utils.rnn.pad_sequence(inputs, batch_first=True).to(device)
        lengths = torch.tensor([len(item) for item in inputs], device=device)
        encoded, enc_len = model(batch, lengths, language=None)
        results = model._decode(encoded, enc_len, lengths, True)
        for j, (a, b, lo, hi) in enumerate(frames):
            window = {"start": lo / RATE, "end": hi / RATE, "owned_start": a / RATE, "owned_end": b / RATE,
                      "heads": {}}
            for head, rows in results.items():
                txt, words = rows[j]
                windows = [word_row(word, lo / RATE) for word in (words or [])]
                chosen = [w for w in windows if a / RATE <= (w["start"] + w["end"]) / 2 < b / RATE]
                outputs.setdefault(head, []).extend(chosen)
                window["heads"][head] = {"text": txt, "words": windows}
            all_windows.append(window)
    for words in outputs.values():
        words.sort(key=lambda word: (word["start"], word["end"]))
    return {"heads": {key: {"words": words, "text": " ".join(w["text"] for w in words)}
                      for key, words in outputs.items()}, "windows": all_windows}


def rnn_vad(model, path, vad_path):
    decoded = model.transcribe_longform(str(path), word_timestamps=True,
                                        fr_batch_size=2, fr_num_workers=0, vad_model_path=str(vad_path))
    heads = {}
    for key, result in decoded.items():
        segments = [{"start": s.start, "end": s.end, "text": s.text,
                     "words": [word_row(w) for w in s.words or []]} for s in result.segments or []]
        heads[key] = {"words": [word for s in segments for word in s["words"]],
                      "text": " ".join(s["text"] for s in segments), "segments": segments}
    return {"heads": heads}


def input_rows(work, args):
    rows = read(args.index or (work / "runs/controls/mix-index.json"))
    return [row for row in rows if not row.get("internal") and row["split"] == args.split
            and (not args.select or any(query.casefold() in row["path"].casefold() for query in args.select)) and
            (not args.family or row.get("family_id") in args.family)]


def main():
    parser = ArgumentParser()
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--components", type=Path, help="Managed Runtime/Components directory")
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--mode", choices=("ctc", "rnn-full", "rnn-vad"), required=True)
    parser.add_argument("--split", choices=("development", "holdout"), default="development")
    parser.add_argument("--select", action="append")
    parser.add_argument("--family", action="append")
    parser.add_argument("--index", type=Path)
    parser.add_argument("--batch", type=int, default=3)
    parser.add_argument("--core", type=float, default=23)
    parser.add_argument("--pad", type=float, default=3)
    parser.add_argument("--limit", type=int, default=0)
    parser.add_argument("--device", default="cuda:0")
    args = parser.parse_args()
    if args.core + args.pad * 2 > 30 or args.batch < 1:
        raise ValueError("A GigaAM window must be no longer than 30 seconds.")
    root, out, work, repo = (p.resolve() for p in (args.root, args.out, args.work, args.repo))
    if out.is_relative_to(root):
        raise ValueError("Research output must stay outside the user's original data.")
    rows = input_rows(work, args)
    if args.limit:
        rows = rows[:args.limit]
    if not rows:
        raise ValueError("No input files match this batch.")
    planned = [(row, out / (row["sha256"][:24] + ".json")) for row in rows]
    pending = [(row, path) for row, path in planned if not path.is_file()]
    print(f"{args.mode} {args.split}: {len(pending)} pending of {len(rows)}", flush=True)
    if not pending:
        return
    model_name = "v3_ctc" if args.mode == "ctc" else "multilingual_v2_rnnt"
    components = args.components.resolve() if args.components else repo / "Runtime/Components"
    torch, np, gigaam, cache, vad_path = import_tools(repo, work, args.mode, components)
    device = args.device
    with torch.inference_mode():
        model = gigaam.load_model(model_name, device=device, fp16_encoder=device != "cpu", use_flash=False,
                                  download_root=str(cache))
        errors = []
        if args.mode == "rnn-vad":
            from gigaam import vad_utils
            vad_utils.load_audio = lambda path: torch.from_numpy(decode_audio(path, np))
        for i, (row, evidence) in enumerate(pending, 1):
            actual = (root / row["path"]).resolve(strict=True)
            if not actual.is_relative_to(root):
                raise ValueError("Input escaped source directory.")
            try:
                with actual.open("rb") as source:
                    if file_digest(source, "sha256").hexdigest() != row["sha256"]:
                        raise ValueError("Original changed after inventory.")
                started = time.perf_counter()
                if device.startswith("cuda"):
                    torch.cuda.reset_peak_memory_stats()
                if args.mode == "rnn-vad":
                    result = rnn_vad(model, actual, vad_path)
                else:
                    waveform = decode_audio(actual, np)
                    if args.mode == "ctc":
                        frames, stride = ctc_frames(model, waveform, torch, np, device)
                        out.mkdir(parents=True, exist_ok=True)
                        npz = evidence.with_suffix(".npz")
                        np.savez_compressed(npz, log_probs=frames, stride=stride, rate=RATE,
                                            vocabulary=np.asarray(list(model.decoding.tokenizer.vocab) + ["<blank>"]),
                                            blank=model.decoding.blank_id)
                        result = {"acoustics": npz.name, "frames": len(frames), "stride": stride}
                    else:
                        result = rnn_windows(model, waveform, torch, device, args.batch, args.core, args.pad)
                result.update(path=row["path"], sha256=row["sha256"], family_id=row["family_id"], split=row["split"],
                              model=model_name, mode=args.mode, core=args.core, pad=args.pad,
                              duration_seconds=row.get("duration_seconds"),
                              elapsed_seconds=round(time.perf_counter() - started, 3),
                              peak_device_bytes=int(torch.cuda.max_memory_allocated()) if device.startswith("cuda") else 0)
                write(evidence, result)
                print(f"{i}/{len(pending)} {row['sha256'][:10]} ok {result['elapsed_seconds']}s", flush=True)
            except (ValueError, OSError, RuntimeError, wave.Error) as error:
                errors.append({"path": row["path"], "error": str(error), "type": type(error).__name__})
                write(out / "errors.json", errors)
                print(f"{i}/{len(pending)} {row['sha256'][:10]} {type(error).__name__}", flush=True)
        if errors:
            raise SystemExit(2)


if __name__ == "__main__":
    main()
