"""Cross-check the anonymous tables without model servers, originals or a GPU."""
import json
from pathlib import Path
import unittest


BASE = Path(__file__).resolve().parents[1]


def read(name):
    return json.loads((BASE / "data" / (name + ".json")).read_text(encoding="utf-8"))


class EvidenceTables(unittest.TestCase):
    def test_selection_and_history(self):
        data = read("assignment")
        steps = data["plans"]
        self.assertTrue(data["run"]["undoExact"] and data["run"]["reloaded"])
        self.assertEqual(list(range(1, 27)), [x["scene"] for x in steps])
        self.assertTrue(all(x["trial"] == ([] if x["scene"] == 1 else [1]) for x in steps))
        self.assertEqual([x["scene"] for x in steps if not x["same_request"]], data["run"]["edits"])
        self.assertEqual([x["scene"] for x in steps if x["saved"] != x["trial"]], [5, 19])
        self.assertEqual(sum(bool(x["previous"]) for x in steps), 12)

    def test_memory_and_extraction(self):
        first = read("memory")
        extracted = read("extraction")
        impacts = read("impacts")
        isolated = read("isolation-audit")
        for model, runs in extracted.items():
            for kind, run in runs.items():
                with self.subTest(model=model, kind=kind):
                    total = run["totals"]
                    self.assertEqual(total["gold"], total["correct"] + total["missed"])
                    self.assertEqual(total["pred"], total["correct"] + total["added"])
                    self.assertEqual(49, total["new"] + total["repeat"] + total["change"])
                    self.assertEqual(228, total["known"] + total["unknown"])
                    for name, value in total.items():
                        parts = sum(run[c]["counts"].get(name, 0) for c in "SL")
                        self.assertAlmostEqual(value, parts, places=3, msg=name)
                    for code in "SL":
                        q = run[code]["counts"]
                        rows = impacts[model][kind][code]
                        bad = {(n, i["key"]) for i in rows for n in i["inputs"]}
                        self.assertEqual(len(bad), q["known"] - q["pair"] + q["wrong0"])
                        self.assertEqual(bad, {(j, k) for j, k, *_ in run[code]["conflicts"]})
                        self.assertEqual(q["ok"], first[code]["program"]["scenes"] - len({n for n, _ in bad}))
                        if kind == "extract":
                            prev = first[code]["program_" + model]
                            self.assertEqual(prev["right_value"], q["right"])
                            self.assertEqual(prev["right_pair"], q["pair"])
                        if kind == "single":
                            self.assertEqual(q["n"], len(isolated[model + "-" + code]))

    def test_plans(self):
        for run in ("w1", "d1"):
            data = read("scenes-" + run)
            counts = data["validation"]["counts"]
            n = 0
            for code, size, probes in (("S", 12, 10), ("L", 26, 16)):
                for name, arm in data["validation"][code].items():
                    self.assertTrue(arm["valid_plan"])
                    self.assertFalse(arm["errors"])
                    for key in ("returned", "match", "transcript"):
                        self.assertEqual(arm["stats"][key], size)
                    self.assertEqual(len(data["readings"][code][name]), probes)
                    n += size
            self.assertEqual(counts["possible"], n)
            self.assertEqual(counts["accepted"], counts["distinct_texts"])

    def test_history(self):
        audit, guard = read("history-audit"), read("history-guard")
        stats = read("scenes-d1")["windows"]
        for code in "SL":
            for name, arm in stats[code].items():
                probes = audit[code][name]["steps"]
                self.assertEqual(arm["input_tokens"], sum(x["sent_tokens"] for x in probes))
                self.assertEqual(arm["restarts"], [x["scene"] for x in probes if x["new_window"]])
                self.assertEqual(arm["messages"], [x["prior_messages"] + 2 for x in probes])
                self.assertTrue(all(x["sent_tokens"] + x["generated_tokens"] <= arm["allowance"] for x in probes))
        steps = guard["steps"]
        self.assertEqual(26, len(steps))
        self.assertEqual([10, 17, 24], [x["scene"] for x in steps if x["new_window"]])
        self.assertTrue(all(6144 - 520 - x["sent_tokens"] == x["actual_margin"] >= 256 for x in steps))
        self.assertEqual(16, sum(x["used_prior"] for x in steps))

    def test_reviewer(self):
        a, b = read("review"), read("review-format")
        for name in ("main", "helper"):
            original = {x["tag"]: x for x in a[name]["decisions"]}
            self.assertEqual(30, len(original))
            self.assertEqual(sum(x["correct"] for x in original.values()), a[name]["counts"]["correct"])
            trial = b[name]["rows"]
            self.assertTrue(all(original[x["tag"]]["decision"] == x["full"] for x in trial))
            for key, counts in b[name]["groups"].items():
                self.assertEqual(counts["exact"], sum(x[key] == x["gold"] for x in trial))
                self.assertEqual(counts["false"], sum(
                    x[key] not in ("keep", "review") and x["gold"] in ("keep", "review") for x in trial))

    def test_interventions(self):
        for run, size in (("t1", 39), ("h1", 60)):
            data = read("scenes-" + run)
            count = 0
            for code, case in data["review"].items():
                for x in case["rows"]:
                    original = data["readings"][code][x["mode"] + "-" + str(x["seed"])][code + str(x["n"])]
                    self.assertEqual(original["tag"], x["tag"])
                    self.assertTrue(x["text"] and x["pictures"] and not x["previous"])
                    self.assertEqual(len(x["sha256"]), 64)
                    count += 1
            self.assertEqual(size, count)
        groups = read("continuation")["L"]
        self.assertEqual([0, 0, 3], [groups[m]["aligned_17_18"] for m in ("base", "span", "phases")])
        self.assertEqual([1, 1, 3, 3], [groups[m]["clean_cutaway"] for m in ("base", "voice", "cast", "both")])
        transfer = read("transfer-check")
        self.assertEqual(3, transfer["S"]["mapped_8"]["no_shaft"])
        for method in ("mapped", "cue"):
            b = transfer["L"][method + "_25"]
            self.assertEqual(b["opens"], b["at8"] + b["at8_5"])


if __name__ == "__main__":
    unittest.main()
