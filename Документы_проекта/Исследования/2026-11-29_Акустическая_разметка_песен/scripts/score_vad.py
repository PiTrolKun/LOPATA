"""Evaluate the official speech detector as a separate diagnostic arm."""
from argparse import ArgumentParser
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from compare import by_family, score, summarize, word_items
from infer import read, write


def main():
    p = ArgumentParser()
    p.add_argument("--work", type=Path, required=True)
    d = p.parse_args().work.resolve()
    references = read(d/"runs/controls/reference.json")
    studies = {}
    for part in ("development","holdout"):
        arm = by_family(d/"runs/controls-results"/part/"mix-rnn-vad")
        samples = {key:score(data["reference"],word_items(arm[key],"raw"))
                   for key,data in references.items() if data["split"] == part}
        studies[part] = {"summary":summarize(list(samples.values())),"files":samples}
    write(d/"reports/official-vad.json", studies)
    print({part:out["summary"] for part,out in studies.items()})


if __name__ == "__main__":
    main()
