"""Check new relative Markdown file links in the selected documents."""

import argparse
from collections import Counter
from pathlib import Path
import posixpath
import re
import subprocess
from urllib.parse import unquote, urlsplit


ROOT = Path(__file__).resolve().parents[1]
LINK = re.compile(r"\[[^\]\n]+\]\(\s*(?:<([^>\n]+)>|([^\s()]+))(?:\s+\"[^\n\"]*\")?\s*\)")
CODE_FENCE = re.compile(r"^\s*(?:```|~~~)")


def git(*args: str, missing_ok: bool = False) -> str:
    result = subprocess.run(["git", *args], cwd=ROOT, capture_output=True, encoding="utf-8")
    if result.returncode and not missing_ok:
        raise RuntimeError(result.stderr.strip())
    return result.stdout


def relative_targets(document: str, text: str) -> Counter[str]:
    targets: Counter[str] = Counter()
    fenced = False
    for line in text.splitlines():
        if CODE_FENCE.match(line):
            fenced = not fenced
        if fenced:
            continue
        for angle_path, bare_path in LINK.findall(line):
            url = urlsplit(angle_path or bare_path)
            path = unquote(url.path)
            if url.scheme or url.netloc or not path or path.startswith("/"):
                continue
            targets[posixpath.normpath(posixpath.join(posixpath.dirname(document), path))] += 1
    return targets


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    baseline = parser.add_mutually_exclusive_group()
    baseline.add_argument("--baseline", default="HEAD", help="Git revision with the previous documentation")
    baseline.add_argument("--baseline-directory", type=Path, help="directory with the previous file copies")
    parser.add_argument("--public-tree", help="require link targets to exist in this Git tree")
    parser.add_argument("documents", type=Path, nargs="+")
    args = parser.parse_args()
    if args.baseline_directory is None:
        git("rev-parse", "--verify", f"{args.baseline}^{{tree}}")
    public = None
    if args.public_tree:
        public = set(git("ls-tree", "-r", "-t", "--name-only", "-z", args.public_tree).rstrip("\0").split("\0"))
    failures = 0
    checked = 0
    for source in args.documents:
        document = source.resolve().relative_to(ROOT).as_posix()
        if args.baseline_directory is not None:
            previous = args.baseline_directory / document
            old = previous.read_text(encoding="utf-8-sig") if previous.is_file() else ""
        else:
            old = git("show", f"{args.baseline}:{document}", missing_ok=True)
        current = source.read_text(encoding="utf-8-sig")
        for target in relative_targets(document, current) - relative_targets(document, old):
            checked += 1
            inside = target not in {".", ".."} and not target.startswith("../")
            exists = target in public if public is not None else (ROOT / target).exists()
            if not inside or not exists:
                print(f"{document}: target not found: {target}")
                failures += 1
    print(f"Checked {checked} new relative link targets. Failed: {failures}.")
    return int(failures > 0)


if __name__ == "__main__":
    raise SystemExit(main())
