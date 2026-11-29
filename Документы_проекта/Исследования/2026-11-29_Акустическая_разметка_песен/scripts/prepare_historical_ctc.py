"""Fetch the two pinned v3 comparison inputs into a user-chosen work directory."""
from argparse import ArgumentParser
from hashlib import file_digest
from pathlib import Path
import json
import shutil
import tempfile
import urllib.request
import zipfile


def valid(path, entry):
    if not path.is_file() or path.stat().st_size != entry["bytes"]:
        return False
    with path.open("rb") as source:
        return file_digest(source, "sha256").hexdigest() == entry["sha256"]


def fetch(directory, entry):
    target = directory / entry["name"]
    if target.exists():
        if not valid(target, entry):
            raise ValueError(f"Existing input does not match the published pin: {target.name}")
        return target
    with tempfile.NamedTemporaryFile(dir=directory, delete=False) as output:
        stage = Path(output.name)
        try:
            with urllib.request.urlopen(entry["source"], timeout=90) as response:
                remaining = entry["bytes"]
                while remaining:
                    chunk = response.read(min(1024 * 1024, remaining))
                    if not chunk:
                        break
                    output.write(chunk)
                    remaining -= len(chunk)
                if remaining or response.read(1):
                    raise ValueError(f"Download size mismatch: {target.name}")
        except BaseException:
            output.close()
            stage.unlink(missing_ok=True)
            raise
    try:
        if not valid(stage, entry):
            raise ValueError(f"Download SHA-256 mismatch: {target.name}")
        stage.rename(target)
        return target
    finally:
        stage.unlink(missing_ok=True)


def main():
    parser = ArgumentParser()
    parser.add_argument("--work", required=True, type=Path)
    args = parser.parse_args()
    pins = json.loads((Path(__file__).resolve().parents[1] / "components.json").read_text("utf-8"))
    directory = (args.work / "historical-ctc").resolve()
    directory.mkdir(parents=True, exist_ok=True)
    files = {entry["name"]: fetch(directory, entry) for entry in pins["historical_ctc"]}
    name = "GigaAM-" + pins["historical_ctc_revision"]
    target = directory / name
    with zipfile.ZipFile(files[name + ".zip"]) as archive:
        with tempfile.TemporaryDirectory(dir=directory) as scratch:
            staged = Path(scratch)
            for item in archive.infolist():
                output = (staged / item.filename).resolve()
                if not output.is_relative_to(staged / name):
                    raise ValueError("Unexpected member in the historical source archive.")
                if item.is_dir():
                    output.mkdir(parents=True, exist_ok=True)
                else:
                    output.parent.mkdir(parents=True, exist_ok=True)
                    with archive.open(item) as source, output.open("xb") as destination:
                        shutil.copyfileobj(source, destination)
            if target.exists():
                for source in (staged / name).rglob("*"):
                    if source.is_file():
                        installed = target / source.relative_to(staged / name)
                        if not installed.is_file() or installed.read_bytes() != source.read_bytes():
                            raise ValueError("Existing historical source differs from the verified archive.")
            else:
                (staged / name).rename(target)
    print("Verified and prepared the historical GigaAM source and checkpoint.")


if __name__ == "__main__":
    main()
