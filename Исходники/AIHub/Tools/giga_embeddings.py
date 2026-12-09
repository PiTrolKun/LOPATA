"""Offline embedding worker for one request or a private sequential session."""
import argparse
import json
import os
import sys
import time
import hashlib
import math

# Embedded Python uses an explicit _pth list, so sibling helpers need this path.
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from runtime_hardware import (select_torch_device, system_memory, cpu_model_budget,
    torch_device_api, torch_backend_name, torch_inference_dtype, require_supported_torch)


def emit(**data):
    print(json.dumps(data, ensure_ascii=False), flush=True)


def windows(offsets, capacity, overlap=48):
    """Token windows with exact source-character boundaries; no silent truncation."""
    if capacity <= overlap:
        raise ValueError("Invalid token window")
    start = 0
    while start < len(offsets):
        end = min(start + capacity, len(offsets))
        yield offsets[start][0], offsets[end - 1][1]
        if end == len(offsets):
            break
        start = end - overlap


def resume_checkpoint(path, signature, chunks):
    marker = path + ".identity"
    completed = 0
    if os.path.exists(path):
        with open(marker, encoding="ascii") as saved:
            if saved.read() != signature:
                raise ValueError("Embedding checkpoint identity changed")
        # A crash may interrupt only the last append. Retain complete, validated rows.
        with open(path, "rb+") as saved:
            valid_end = 0
            for line in saved:
                try:
                    point = json.loads(line)
                    if point["id"] != completed + 1 or point["payload"] != chunks[completed] or len(point["vector"]) != 1024 or not all(math.isfinite(v) for v in point["vector"]) or abs(sum(v*v for v in point["vector"]) - 1) > 0.02:
                        raise ValueError("Invalid checkpoint row")
                except (ValueError, KeyError, IndexError, TypeError):
                    if saved.read(1):
                        raise ValueError("Corrupt embedding checkpoint")
                    break
                completed += 1
                valid_end += len(line)
            saved.truncate(valid_end)
    else:
        with open(marker, "w", encoding="ascii") as saved:
            saved.write(signature)
    return completed


def load_model(model_path, requested_device, torch, transformers):
    AutoModel, AutoTokenizer = transformers.AutoModel, transformers.AutoTokenizer
    torch.set_num_threads(max(1, min(4, (os.cpu_count() or 2) // 2)))
    device, inventory, reason = select_torch_device(torch, requested_device)
    if device == "cpu":
        total, available = system_memory()
        required = cpu_model_budget(model_path, total)
        if available < required:
            raise RuntimeError(f"Insufficient physical RAM for CPU embeddings: required={required}, available={available}")
    emit(stage="Loading", device=device, backend=torch_backend_name(torch, device), hardware=inventory, reason=reason,
         pid=os.getpid())
    tokenizer = AutoTokenizer.from_pretrained(model_path, trust_remote_code=True, local_files_only=True)
    model = AutoModel.from_pretrained(model_path, trust_remote_code=True, local_files_only=True,
                                      dtype=torch_inference_dtype(torch, device), attn_implementation="sdpa").to(device).eval()
    if model.config.hidden_size != 1024 or model.config.is_causal:
        raise ValueError("Expected 1024-dimensional bidirectional Giga encoder")
    return tokenizer, model, device


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--serve", action="store_true")
    parser.add_argument("--model")
    parser.add_argument("--input")
    parser.add_argument("--output")
    parser.add_argument("--query", action="store_true")
    parser.add_argument("--device", default="auto")
    args = parser.parse_args()
    if args.serve:
        sys.stdin.reconfigure(encoding="utf-8")
        sys.stdout.reconfigure(encoding="utf-8")
    import torch
    import transformers
    require_supported_torch(torch)
    if transformers.__version__ != "5.3.0":
        raise RuntimeError("Unexpected runtime versions")
    # Resolve the classes during the existing installation probe, too.
    from transformers import AutoModel, AutoTokenizer
    if args.check:
        emit(ready=True, cuda=torch.cuda.is_available())
        return
    started = time.monotonic()
    loaded = load_model(args.model, args.device, torch, transformers)
    if args.serve:
        for line in sys.stdin:
            try:
                job = json.loads(line)
                embed(args.model, job["input"], job["output"], job["query"], loaded, torch, started)
                print('@resident {"ok":true}', flush=True)
                started = time.monotonic()
            except Exception as error:
                print("@resident " + json.dumps(dict(ok=False, error=str(error)), ensure_ascii=False), flush=True)
                raise
        return
    embed(args.model, args.input, args.output, args.query, loaded, torch, started)


def embed(model_path, input_path, output_path, query, loaded, torch, started):
    tokenizer, model, device = loaded
    device_api = torch_device_api(torch, device)
    with open(input_path, encoding="utf-8-sig") as stream:
        sections = json.load(stream)
    chunks = []
    for section in sections:
        text = section["text"]
        if query:
            text = "Instruct: Given a query, retrieve relevant passages\nQuery: " + text
            if len(tokenizer(text)["input_ids"]) > 512:
                raise ValueError("Query exceeds the embedding context")
            chunks.append(dict(source="query", section="query", offset=0, text=text, kind="reference"))
            continue
        tokens = tokenizer(text, add_special_tokens=False, return_offsets_mapping=True, truncation=False)
        capacity = 512 - tokenizer.num_special_tokens_to_add(pair=False)
        for begin, end in windows(tokens["offset_mapping"], capacity):
            chunk = text[begin:end]
            # Re-tokenization at a cut can change a boundary token. Preserve text and
            # split further rather than discard its tail with truncation=True.
            pending = [(begin, chunk)]
            while pending:
                offset, part = pending.pop(0)
                if len(tokenizer(part, add_special_tokens=True)["input_ids"]) > 512:
                    mid = len(part) // 2
                    if mid == 0:
                        raise ValueError("Cannot split oversized token span")
                    pending[0:0] = [(offset, part[:mid]), (offset + mid, part[mid:])]
                elif part.strip():
                    chunks.append(dict(source=section["source"], section=section["section"],
                                       offset=offset + section.get("offset", 0), text=part, kind=section.get("kind", "reference")))
    if not chunks:
        raise ValueError("No indexable text")
    signature = hashlib.sha256(json.dumps([model_path, query, chunks], ensure_ascii=False).encode()).hexdigest()
    completed = resume_checkpoint(output_path, signature, chunks)
    with open(output_path, "a", encoding="utf-8") as output, torch.inference_mode():
        for i in range(completed, len(chunks), 4):
            batch = chunks[i:i + 4]
            inputs = tokenizer([c["text"] for c in batch], padding=True, truncation=False, return_tensors="pt").to(device)
            hidden = model(**inputs).last_hidden_state
            mask = inputs["attention_mask"].unsqueeze(-1).to(hidden.dtype)
            vectors = torch.nn.functional.normalize((hidden * mask).sum(1).float() / mask.sum(1).float().clamp_min(1), p=2, dim=1)
            if not torch.isfinite(vectors).all():
                raise ValueError("Non-finite embedding")
            for j, (chunk, vector) in enumerate(zip(batch, vectors.cpu().tolist())):
                output.write(json.dumps(dict(id=i + j + 1, payload=chunk, vector=vector), ensure_ascii=False) + "\n")
            output.flush()
            os.fsync(output.fileno())
            emit(stage="Embedding", done=min(i + 4, len(chunks)), total=len(chunks), device=device)
    emit(stage="Complete", total=len(chunks), device=device, seconds=round(time.monotonic() - started, 3),
         peak_vram_bytes=device_api.max_memory_allocated(device) if device_api is not None else 0)


if __name__ == "__main__":
    main()
