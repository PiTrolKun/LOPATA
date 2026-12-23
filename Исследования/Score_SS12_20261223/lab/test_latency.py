"""Audit timing, ordering, and the links between independent measurements."""
import json
from pathlib import Path
import unittest


BASE = Path(__file__).resolve().parents[1]
MODES = ("program", "main", "helper")


def table(name):
    return json.loads((BASE / "data" / (name + ".json")).read_text(encoding="utf-8"))


class LatencyChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.clean = table("latency-clean")
        cls.shared = table("latency-shared")
        cls.repeats = table("repeats")

    def test_isolated_launch_for_each_condition(self):
        self.assertEqual(set(self.clean), set(MODES))
        for mode, series in self.clean.items():
            loads = series["load_s"]
            self.assertEqual(set(loads), {"main", "helper"} if mode == "helper" else {"main"})
            self.assertTrue(all(x > 0 for x in loads.values()))
            self.assertEqual(list(series["cases"]), ["S", "L"])
            for c, group in series["cases"].items():
                self.assertEqual(list(group), [mode])
                self.assertEqual(group[mode]["writer"]["cached_tokens"],
                                 self.clean["program"]["cases"][c]["program"]["writer"]["cached_tokens"])

    def test_intervals_and_measurements(self):
        for c, n in (("S", 12), ("L", 26)):
            for mode in MODES:
                first = self.shared["cases"][c][mode]
                clean = self.clean[mode]["cases"][c][mode]
                for trial, rec in (("w1_p1", first), ("w1_p2", clean)):
                    with self.subTest(case=c, mode=mode, trial=trial):
                        w, a, cost = rec["writer"], rec["validation"], rec["cost"]
                        rep = self.repeats[c][mode][trial]
                        self.assertEqual((cost["n"], cost["valid"], w["measured"]), (n, n, n))
                        self.assertGreater(cost["samples"], n)
                        self.assertTrue(a["valid_plan"])
                        self.assertEqual(a["different"], [])
                        self.assertEqual(a["errors"], {})
                        self.assertEqual((a["stats"]["transcript"], a["stats"]["match"]), (n, n))
                        self.assertEqual((rep["same_request"], rep["same_previous"]), (n, n))
                        self.assertEqual(rec["repeat"]["same_answer"], rep["same_answer"])
                        self.assertEqual(len(rep["changed"]), n - rep["same_answer"])
                        self.assertLessEqual(cost["overlap"], min(cost["reading"], cost["writing"]))
                        self.assertLessEqual(cost["wait"] + cost["writing"], cost["wall"] + .01)
                        self.assertEqual(cost["overlap"] > 0, mode == "helper")
                        self.assertEqual(cost["max_helper"] > 0, mode == "helper")
                        self.assertEqual(rec["read"] is None, mode == "program")
                        if rec["read"] is not None:
                            self.assertEqual(rec["read"]["measured"], n)
                        self.assertGreaterEqual(cost["max_combined"], cost["max_writer"])
                        self.assertLessEqual(cost["max_combined"], cost["max_writer"] + cost["max_helper"] + 1)

    def test_selection_drift_on_an_identical_request(self):
        for mode in ("program", "main"):
            for trial in ("w1_p1", "w1_p2"):
                changes = self.repeats["L"][mode][trial]["affected_photos"]
                self.assertEqual([(r["scene"], r["left"], r["right"]) for r in changes], [(19, [1], [])])
                self.assertTrue(changes[0]["left_marker"])
                self.assertFalse(changes[0]["right_marker"])

    def test_evidence_and_reading_have_different_denominators(self):
        memory = table("memory")
        readings = table("scenes-w1")["readings"]
        for mode, wanted, action in zip(MODES, (149, 142, 121), (20, 19, 18)):
            self.assertEqual(sum(memory[c][mode]["right_pair"] for c in "SL"), wanted)
            self.assertEqual(sum(memory[c][mode]["known"] for c in "SL"), 149)
            self.assertEqual(sum(memory[c][mode]["unknown"] for c in "SL"), 79)
            answers = [v for c in "SL" for v in readings[c][mode].values()]
            self.assertEqual((len(answers), sum(v["ok"] for v in answers)), (26, action))


if __name__ == "__main__":
    unittest.main()
