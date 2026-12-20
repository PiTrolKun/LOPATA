"""JSON-lines entry point for one video repair generation. Run with -I -B -u -X utf8."""
import argparse
import contextlib
import faulthandler
import json
import logging
import os
from pathlib import Path
import sys
import traceback


def emit(kind, **fields):
    print(json.dumps({"event": kind, **fields}, ensure_ascii=False), file=sys.__stdout__, flush=True)


def run():
    parser = argparse.ArgumentParser()
    parser.add_argument("--request", type=Path, required=True)
    file = parser.parse_args().request
    request = json.loads(file.read_text(encoding="utf-8-sig"))
    edit = request["Edit"]
    dest = Path(edit["Destination"]).resolve()
    if dest.exists():
        raise FileExistsError(dest)
    tools = Path(__file__).resolve().parent
    sys.path[0:0] = [str(tools), str(tools.parent)]
    os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1",
                      TOKENIZERS_PARALLELISM="false", HF_HUB_DISABLE_TELEMETRY="1")
    from h3_native import NativeH3
    from repair_inference import configure, generate
    from repair_frames import read_batch

    configure(request)
    native = NativeH3(request, emit)
    if edit.get("Detail"):
        sys.path.append(request["Environment"]["Cv"])
    if edit.get("Expression"):
        if not edit.get("Detail"):
            raise ValueError("Expression matching requires a moving close-up")
        sys.path.append(request["Environment"]["Portrait"])
    emit("stage", text="preparing-video")
    size = {} if edit.get("Detail") else native.settings
    rgb = read_batch(edit["Video"], size, detail=bool(edit.get("Detail")))
    mask = None
    if edit.get("Mask"):
        mask, count = read_batch(edit["Mask"], size, as_mask=True, detail=bool(edit.get("Detail")))
        if count != rgb[1]:
            raise ValueError("The mask and video must cover the same frames")
    generate(native, rgb, mask)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr)
    faulthandler.enable()
    with contextlib.redirect_stdout(sys.stderr):
        try:
            run()
        except Exception as exc:
            traceback.print_exc(file=sys.stderr)
            emit("error", type=type(exc).__name__, text=str(exc))
            sys.exit(1)
