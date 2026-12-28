"""Resume V1 independently. Input shots are immutable and remain the only continuation anchors."""

import gc
import json
from pathlib import Path
import subprocess
import sys
import tempfile

import song_clip_montage as montage
from song_clip_deno_ultra import _component_path


def accepted(request, scene):
    movie = Path(scene["output"])
    receipt = movie.with_suffix(".json")
    montage.reject_links(movie)
    montage.reject_links(receipt)
    if not (movie.is_file() and receipt.is_file()):
        return False
    try:
        if receipt.stat().st_size > 4096:
            return False
        saved = json.loads(receipt.read_text("utf-8"))
        if (
            not isinstance(saved, dict)
            or saved.get("identity") != scene["identity"]
            or saved.get("frames") != scene["frames"]
            or saved.get("sha256") != montage.file_hash(movie)
        ):
            return False
        montage.verify_media(request, movie, {"outputFrames": scene["frames"]})
        return True
    except (OSError, ValueError, TypeError, KeyError, IndexError, subprocess.CalledProcessError):
        return False


def restore(request, pending, total):
    management = sys.modules.get("comfy.model_management")
    if management is not None:
        management.unload_all_models()
        gc.collect()
        management.soft_empty_cache()
    montage.emit(
        "stage", stage="ultra-restore", index=pending[0]["index"], total=total, fraction=0.9, message="VOVR V1"
    )
    with tempfile.TemporaryDirectory(prefix="lopata-v1-") as temp:
        job = Path(temp) / "job.json"
        files = {
            k: dict(entry, path=_component_path(entry["path"])) for k, entry in request["ultraRestore"].items()
        }
        montage.atomic_json(
            job,
            dict(
                pending=pending,
                total=total,
                width=request["width"],
                height=request["height"],
                libraries=request["libraries"],
                ultraRestore=files,
            ),
        )
        worker = Path(__file__).with_name("song_clip_ultra3_restore.py")
        result = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", "-u", str(worker), str(job)])
        montage.emit("vovr", phase="exit", childExit=result.returncode)
        if result.returncode:
            raise RuntimeError(f"VOVR V1 failed ({result.returncode})")


def assemble_v1(original, request, state, receipts, duration):
    folder = montage.contained(state.root, "ultra-v1")
    folder.mkdir(exist_ok=True)
    pending = []
    paths = {}
    for i, item in enumerate(receipts, 1):
        output = montage.contained(folder, f"{i:06}.mp4")
        paths[id(item)] = output
        scene = dict(
            index=i,
            source=str(state.data_path(item)),
            output=str(output),
            frames=item["identity"]["outputFrames"],
            identity=montage.object_hash([state.input_hash, i, item["data"]["sha256"]]),
        )
        if not accepted(request, scene):
            pending.append(scene)
    if pending:
        restore(request, pending, len(receipts))
        for scene in pending:
            if not accepted(request, scene):
                raise ValueError(f"Invalid restored scene {scene['index']}")

    class Restored:
        root = state.root

        def data_path(self, item):
            return paths[id(item)]

    montage.emit("stage", stage="montage-assembly", fraction=0.97, message="Assembling VOVR V1 shots")
    return original(request, Restored(), receipts, duration)
