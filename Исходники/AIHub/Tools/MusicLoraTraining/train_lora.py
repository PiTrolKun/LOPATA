"""Local Windows worker for LOPATA's music LoRA utility."""

import json
import os
from pathlib import Path
import sys
import time
from types import SimpleNamespace


sys.path.insert(0, str(Path(__file__).resolve().parent))


def update(stage, message, progress=None):
    print(json.dumps({"stage": stage, "message": message, "progress": progress}), flush=True)


def write_json(path, data):
    pending = path.with_suffix(".part")
    pending.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    pending.replace(path)


def run(request_path, attempt, seconds, budget_bytes):
    options = json.loads(request_path.read_text(encoding="utf-8-sig"))
    workspace = request_path.parent
    stop_file = workspace / "stop.request"
    cancel_file = workspace / "cancel.request"
    deadline = time.monotonic() + seconds

    def stopped():
        return stop_file.exists() or cancelled()

    def cancelled():
        return time.monotonic() >= deadline or cancel_file.exists()

    sys.path.insert(0, str(Path(options["torchAudioDirectory"])))
    import torch
    from gpu_budget import GpuBudget
    from native_hybrid_probe import SEED, train_selection, use_upstream
    from select_fragments import prepare

    torch.set_num_threads(min(12, max(1, (os.cpu_count() or 1) * options["cpuPercent"] // 100)))
    torch.set_num_interop_threads(1)
    torch.random.default_generator.manual_seed(SEED)
    device = torch.device(options["device"])
    if device.type != "cuda" or not torch.cuda.is_available():
        raise ValueError("The Windows FTW training profile requires a CUDA device supported by its Python runtime.")
    torch.cuda.set_device(device)

    manifest_path = workspace / "selection.json"
    fragments = workspace / "fragments"
    ffmpeg, ffprobe = Path(options["ffmpeg"]), Path(options["ffprobe"])
    if manifest_path.exists():
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    else:
        manifest = prepare(options, fragments, ffmpeg, ffprobe, stopped, update)
        write_json(manifest_path, manifest)
    if stopped():
        raise InterruptedError("Stopped before opening the training weights.")
    profile_file = workspace / "training-profile.json"
    free, _ = torch.cuda.mem_get_info(device)
    available = min(budget_bytes, max(0, free - 512 * 1024**2))
    allocator_bytes = available - 384 * 1024**2
    if allocator_bytes < 512 * 1024**2:
        raise ValueError("There is insufficient free video memory for the staged training profile.")
    if profile_file.exists():
        profile = json.loads(profile_file.read_text(encoding="utf-8"))
    else:
        layers = 36 if allocator_bytes >= 10 * 1024**3 else 0
        cpu_samples = 2 if layers and len(manifest["items"]) > 1 else 0
        groups = (len(manifest["items"]) + cpu_samples) // (cpu_samples + 1)
        profile = {"resident_ar_layers": layers, "cpu_per_gpu": cpu_samples, "rounds": max(1, min(8, 40 // groups))}
        write_json(profile_file, profile)
    args = SimpleNamespace(archive=Path(options["archive"]), weights=Path(options["weights"]),
                           mert=Path(options["mertDirectory"]), tokenizer=Path(options["tokenizer"]),
                           ffmpeg=ffmpeg, music_root=fragments, cpu_threads=torch.get_num_threads(),
                           cuda_index=device.index or 0, allocator_bytes=allocator_bytes, **profile)
    use_upstream(args.archive, attempt)
    os.environ["LOPATA_FTW_ADAPTER"] = str(workspace / "output.safetensors")
    report = {"kind": "lopata-excerpts", "completed_steps": 0}

    # An explicit pause is honoured between committed optimizer steps. Hard-stop
    # signals can still interrupt an operation and leave the preceding checkpoint intact.
    training = False
    previous_stage = None

    def stage_changed(stage):
        nonlocal training, previous_stage
        training = stage in {"ar", "nar_forward", "nar_backward", "optimizer", "training"}
        if stage != previous_stage and not training:
            update(stage, "")
        previous_stage = stage

    def in_worker_stop():
        return cancelled() or (stop_file.exists() and not training)

    def step_update(stage, message, progress=None):
        nonlocal training
        training = False
        update(stage, message, progress)

    budget = GpuBudget(target_fraction=.08, max_chunk_seconds=.415, should_stop=in_worker_stop)
    train_selection(args, manifest, budget, in_worker_stop, report, workspace, stage_changed, step_update)
    if cancelled():
        raise InterruptedError("Stopped after saving the final checkpoint.")
    write_json(attempt / "result.json", report)
    write_json(workspace / "candidate-ready.json", report)
    update("export", "Adapter saved", .99)


if __name__ == "__main__":
    try:
        run(Path(sys.argv[1]), Path(sys.argv[2]), float(sys.argv[3]), int(sys.argv[4]))
    except InterruptedError as error:
        update("paused", str(error))
        sys.exit(3)
    except Exception as error:
        update("logging", f"{type(error).__name__}: {error}")
        raise
