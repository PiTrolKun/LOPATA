"""Stage the approved Lopatomet EXE and its portable authoring example for a build."""

import argparse
import hashlib
import io
import json
import mmap
from pathlib import Path, PurePosixPath
import shutil
import struct
import zipfile
import zlib

BUNDLE_SIGNATURE = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
DEMO_NAME = "LOPATA-Lopatomet-Demo.exe"


def read_bundle_string(bundle):
    size = 0
    for shift in range(0, 35, 7):
        byte = bundle.read_byte()
        size |= (byte & 127) << shift
        if byte < 128:
            return bundle.read(size).decode("utf-8")
    raise ValueError("Invalid single-file bundle string")


def game_archive(path):
    with path.open("rb") as source, mmap.mmap(source.fileno(), 0, access=mmap.ACCESS_READ) as bundle:
        marker = bundle.find(BUNDLE_SIGNATURE)
        if marker < 8:
            raise ValueError("Missing .NET single-file bundle")
        bundle.seek(struct.unpack_from("<Q", bundle, marker - 8)[0])
        major, minor, count = struct.unpack("<III", bundle.read(12))
        if (major, minor) != (6, 0) or not 1 <= count <= 1000:
            raise ValueError("Unsupported .NET single-file bundle")
        read_bundle_string(bundle)
        bundle.read(40)
        for _ in range(count):
            offset, length, compressed, _ = struct.unpack("<QQQB", bundle.read(25))
            if read_bundle_string(bundle) == "LopataGameData.zip":
                content = bundle[offset:offset + (compressed or length)]
                return zlib.decompress(content, -15) if compressed else content
    raise ValueError("Missing Lopatomet game data")


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def build_example(exe, project, destination):
    authored = json.loads(project.read_text(encoding="utf-8-sig"))
    prefix = f"ThrowingGames/Projects/{authored['id']}/"
    with zipfile.ZipFile(io.BytesIO(game_archive(exe))) as game:
        metadata = json.loads(game.read("game.json"))
        example = json.loads(game.read(prefix + "game.LOPATAGUN"))
        if example["id"] != authored["id"] or metadata["projectId"] != authored["id"]:
            raise ValueError("The EXE was exported from a different project")
        source_world = authored["scene"]["world"]
        world = example["scene"]["world"]
        if world["perspective"] != "side" or source_world["sourceImage"] != world["sourceImage"]:
            raise ValueError("Unexpected demo world")
        world["sourceImageName"] = PurePosixPath(source_world["sourceImageName"]).name
        example["title"] = authored["title"]
        example_camera = example["scene"]["sideThrowCamera"]
        source_camera = authored["scene"]["sideThrowCamera"]
        if all(example_camera[key] == source_camera.get(key) for key in ("release", "flight", "landing")):
            example_camera["thumbnails"] = source_camera.get("thumbnails")
        editor_step = {"name": "World", "view": "side", "hubUnlocked": True}

        with zipfile.ZipFile(destination, "x", compression=zipfile.ZIP_DEFLATED) as snapshot:
            for entry in game.infolist():
                if not entry.filename.startswith(prefix) or entry.is_dir():
                    continue
                relative = PurePosixPath(entry.filename.removeprefix(prefix))
                if not relative.parts or relative.is_absolute() or ".." in relative.parts or ":" in str(relative):
                    raise ValueError("Invalid game resource path")
                if relative.name != "game.LOPATAGUN":
                    snapshot.writestr(str(relative), game.read(entry))
            snapshot.writestr("game.LOPATAGUN", json.dumps(example, ensure_ascii=False))
            snapshot.writestr("editor-step.json", json.dumps(editor_step))
    return {"projectId": example["id"], "gameTitle": metadata.get("title", example["title"])}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", required=True, type=Path)
    parser.add_argument("--project", required=True, type=Path)
    parser.add_argument("--destination", required=True, type=Path)
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=False)
    archive = args.destination / "project.zip"
    receipt = build_example(args.exe, args.project, archive)
    executable = args.destination / DEMO_NAME
    shutil.copyfile(args.exe, executable)
    files = [executable, archive]
    receipt["files"] = {path.name: {"size": path.stat().st_size, "sha256": sha256(path)} for path in files}
    if sha256(args.exe) != receipt["files"][DEMO_NAME]["sha256"]:
        raise ValueError("The executable changed while it was being staged")
    (args.destination / "receipt.json").write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(receipt, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
