"""Compare the production CTC path and word-first decoders on independently scripted controls."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from difflib import SequenceMatcher
from hashlib import file_digest
from pathlib import Path
from statistics import median
import math
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from infer import read, write


def tokens(text):
    return re.findall(r"[^\W\d_]+", text.casefold().replace("ё", "е"), flags=re.U)


def phrase_text(author):
    return [line.strip() for line in author.splitlines() if line.strip() and not line.strip().startswith("[")]


def word_items(result, head):
    w = result["heads"][head]["words"]
    return [{**w0, "key": key} for w0 in w for key in tokens(w0["text"])
            if math.isfinite(w0["start"]) and w0["end"] >= w0["start"]]


def middle(w):
    return (w["start"] + w["end"]) / 2


def confirm(word, stream, edge=.60):
    return any(other["key"] == word["key"] and abs(middle(word) - middle(other)) <= edge for other in stream)


def overlaps(word, other):
    return (min(word["end"], other["end"]) > max(word["start"], other["start"])
            or abs(middle(word) - middle(other)) < .12)


def fuse(mix, voice):
    e2e, raw = word_items(mix, "e2e"), word_items(mix, "raw")
    if voice is None:
        return {"mix-e2e": e2e, "mix-raw": raw,
                "mix-head-agreement": [w for w in e2e if confirm(w, raw)]}
    v_e2e, v_raw = word_items(voice, "e2e"), word_items(voice, "raw")
    cross = [w for w in e2e if confirm(w, v_e2e) or confirm(w, v_raw)]
    support = [w for w in e2e if confirm(w, raw) or confirm(w, v_e2e) or confirm(w, v_raw)]
    for probable in v_e2e:
        if not confirm(probable, v_raw):
            continue
        if any(overlaps(w, probable) for w in support):
            continue
        support.append(probable)
    support.sort(key=middle)
    gap_supported = list(raw)
    for stream, corroboration in [(e2e, v_raw + v_e2e), (v_raw, v_e2e)]:
        for probable in stream:
            if (confirm(probable, corroboration) and not confirm(probable, gap_supported)
                    and not any(overlaps(w, probable) for w in gap_supported)):
                gap_supported.append(probable)
    gap_supported.sort(key=middle)
    return {**fuse(mix, None), "voice-e2e": v_e2e, "voice-raw": v_raw,
            "cross-confirmed": cross, "supported-mix+voice": support,
            "mix-raw+gap-supported": gap_supported}


def by_family(directory):
    if not directory.exists():
        return {}
    result = {}
    for path in directory.glob("*.json"):
        if path.name == "errors.json":
            continue
        value = read(path)
        result[value.get("family_id", value["sha256"])] = value
    return result


def align_exact(expected, predicted):
    """Minimum edit cost with backtrace. Returned links connect only equal tokens."""
    n, m = len(expected), len(predicted)
    dp = [[0]*(m+1) for _ in range(n+1)]
    steps = [[0]*(m+1) for _ in range(n+1)]
    for i in range(1, n+1):
        dp[i][0] = i
        steps[i][0] = 1
    for j in range(1, m+1):
        dp[0][j] = j
        steps[0][j] = 2
    for i in range(1, n+1):
        for j in range(1, m+1):
            equal = expected[i-1] == predicted[j-1]
            # Prefer an exact diagonal and then a consistent, deterministic direction.
            options = (dp[i-1][j-1] + (not equal), dp[i-1][j]+1, dp[i][j-1]+1)
            steps[i][j] = min(range(3), key=options.__getitem__)
            dp[i][j] = options[steps[i][j]]
    i, j = n, m
    matched = {}
    while i or j:
        way = steps[i][j]
        if way == 0:
            if expected[i-1] == predicted[j-1]:
                matched[i-1] = j-1
            i -= 1
            j -= 1
        elif way == 1:
            i -= 1
        else:
            j -= 1
    return dp[n][m], matched


def score(expected, guess):
    target = [word for phrase in expected for word in tokens(phrase["text"])]
    observed = [w["key"] for w in guess]
    errors, index = align_exact(target, observed)
    start_error, end_error, matched = [], [], 0
    offset = 0
    for row in expected:
        count = len(tokens(row["text"]))
        start, end = offset, offset + count - 1
        offset += count
        matched_words = sum(i in index for i in range(start, end + 1))
        if start not in index or end not in index or matched_words < math.ceil(count * .8):
            continue
        first, last = guess[index[start]], guess[index[end]]
        # A repeated lyric can agree in text at a different time.
        # Report that as a wrong occurrence, rather than an implausibly large timing error.
        if abs(first["start"] - row["start"]) > 2 or abs(last["end"] - row["end"]) > 2:
            continue
        matched += 1
        start_error.append(abs(first["start"] - row["start"]))
        end_error.append(abs(last["end"] - row["end"]))
    return {"reference_words": len(target), "predicted_words": len(observed), "word_edits": errors,
            "instrumental_words": len(observed) if not expected else 0,
            "reference_lines": len(expected), "lines_at_right_occurrence": matched,
            "start_absolute_errors": start_error, "end_absolute_errors": end_error}


def ctc_output(record, directory, author, np, current):
    with np.load(directory / record["acoustics"], allow_pickle=False) as x:
        out, _ = current.search(x["log_probs"], x["vocabulary"].tolist(), int(x["blank"]),
                                int(x["stride"]) / int(x["rate"]),
                                [{"index": i, "text": line} for i, line in enumerate(author)], lambda _: 0)
    return [{"key": key, "text": key, "start": row["start"], "end": row["end"]}
            for row in out for key in tokens(author[row["index"]])]


def summarize(rows):
    fields = ("reference_words", "predicted_words", "word_edits", "instrumental_words",
              "reference_lines", "lines_at_right_occurrence")
    totals = {f: sum(x[f] for x in rows) for f in fields}
    numerator = sum(x["word_edits"] for x in rows if x["reference_words"])
    normal = totals["reference_words"] or 1
    totals["speech_word_error_rate"] = round(numerator / normal, 4)
    for kind in ("start", "end"):
        errors = [err for row in rows for err in row[kind+"_absolute_errors"]]
        totals[kind+"_median_absolute_error_seconds"] = round(median(errors), 3) if errors else None
    return totals


def main():
    p = ArgumentParser()
    p.add_argument("--repo", type=Path, required=True)
    p.add_argument("--work", type=Path, required=True)
    p.add_argument("--split", choices=("development","holdout"), required=True)
    args = p.parse_args()
    source = args.repo.resolve()/ "Исходники/AIHub/Tools"
    pins = read(Path(__file__).resolve().parents[1] / "components.json")
    with (source / "music_lyrics_ctc.py").open("rb") as baseline:
        if file_digest(baseline, "sha256").hexdigest() != pins["historical_lopata_filter_sha256"]:
            raise ValueError("The historical CTC scoring code does not match the published pin.")
    sys.path.insert(0, str(source))
    import numpy as np
    import torch
    import music_lyrics_ctc as current
    torch.set_num_threads(4)
    work = args.work.resolve()
    raw = work / "runs/controls"
    evaluated = work / "runs/controls-results" / args.split
    refs = read(raw / "reference.json")
    mix = by_family(evaluated / "mix-rnn-full")
    voice = by_family(evaluated / "voice-rnn-full")
    mix_ctc = by_family(evaluated / "mix-ctc")
    voice_ctc = by_family(evaluated / "voice-ctc")
    texts = {row["family_id"]: phrase_text(row["lyrics"]) for row in read(raw / "mix-index.json")}
    scores = defaultdict(dict)
    for family, summary in refs.items():
        if summary["split"] != args.split:
            continue
        if family not in mix or family not in mix_ctc:
            raise ValueError(f"Incomplete base control {family}")
        hyp = fuse(mix[family], voice.get(family))
        hyp["mix-v3-production"] = ctc_output(mix_ctc[family], evaluated/"mix-ctc", texts[family], np, current)
        if family in voice_ctc:
            hyp["voice-v3-production"] = ctc_output(voice_ctc[family], evaluated/"voice-ctc", texts[family], np, current)
        for engine, guess in hyp.items():
            scores[engine][family] = score(summary["reference"], guess)
    combined = {key: summarize(list(rows.values())) for key, rows in scores.items()}
    write(work / "reports" / ("control-" + args.split + ".json"), {"summary": combined, "per_family": scores})
    for name, result in combined.items():
        print(name, result, flush=True)


if __name__ == "__main__":
    main()
