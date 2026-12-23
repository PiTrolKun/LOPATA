"""Check the published diagnostics without opening user projects or starting model servers."""
from pathlib import Path
import json
import unittest


BASE = Path(__file__).resolve().parents[1]


def table(name):
    return json.loads((BASE / "data" / (name + ".json")).read_text(encoding="utf-8"))


def key(row):
    return row["seed"], row["mode"]


class PhaseEvidence(unittest.TestCase):
    def test_compare_same_cases_time_and_final_input(self):
        old = table("scenes-t1")["review"]
        new = table("scenes-g1")["review"]
        pairs = table("phases")
        for project, n, frames, count in (("S", 8, 172, 3), ("L", 25, 206, 6)):
            with self.subTest(project=project):
                self.assertEqual(len(pairs[project]), count)
                before = {key(x): x for x in old[project]["rows"] if x["n"] == n}
                after = {key(x): x for x in new[project]["rows"] if x["n"] == n}
                self.assertEqual(len(after), count)
                self.assertEqual(set(after), {key(v) for v in pairs[project]})
                for v in pairs[project]:
                    self.assertEqual(v["frame"], frames)
                    self.assertLessEqual(1000 * frames, 24 * v["ms"])
                    self.assertLess(24 * v["ms"], 1000 * frames + 24)
                    self.assertTrue(v["g1"]["exact_string"])
                    self.assertEqual(v["tag"], after[key(v)]["tag"])
                    for name, rows in (("t1", before), ("g1", after)):
                        x = rows[key(v)]
                        self.assertTrue(x["answered"] and x["text"] and x["pictures"])
                        self.assertEqual(x["sha256"], v[name]["sha256"])
                        self.assertGreater(v[name]["final_chars"], v[name]["raw_chars"])
                        self.assertGreaterEqual(v[name]["final_bytes"], v[name]["final_chars"])

    def test_prose_and_boundary_are_scored_separately(self):
        pairs = table("phases")
        self.assertEqual(sum(v["first_complete"] for v in pairs["S"]), 1)
        self.assertTrue(all("freed" in v["notes"] for v in pairs["S"]))
        self.assertTrue(all(v["first_complete"] and "drops" in v["notes"] for v in pairs["L"]))
        values = pairs["S"] + pairs["L"]
        for mode, expected in (("t1", [11451, 1024, 27472]), ("g1", [12711, 1523, 30229])):
            self.assertEqual([sum(v[mode][k] for v in values)
                              for k in ("tokens_in", "tokens_out", "final_chars")], expected)


class RepairEvidence(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path = BASE.parent / "VideoRepair_H3_20261223" / "measurements.json"
        cls.data = json.loads(path.read_text(encoding="utf-8"))

    def test_memory_controls_compare_every_decoded_frame(self):
        for name, baseline, count in (("trial1", "oldlong", 216), ("trialshort", "oldshort", 124),
                                      ("autoshort", "newshort", 124)):
            with self.subTest(run=name):
                a, b = self.data[baseline], self.data[name]
                pair = b["compare"]
                self.assertEqual(pair["pair"], [baseline, name])
                self.assertEqual((pair["frames"], pair["equal"]), (count, count))
                self.assertEqual(pair["sha256"][0], pair["sha256"][1])
                self.assertRegex(pair["sha256"][0], "^[a-f0-9]{64}$")
                self.assertEqual((pair["mae"], pair["max"]), (0, 0))
                for attr in ("tokens", "masked", "tracked", "rotated_pairs", "blocks"):
                    self.assertEqual(a[attr], b[attr])
        self.assertEqual(self.data["autoshort"]["tokens"], self.data["autoshort"]["ff_input"])
        self.assertLess(self.data["trial1"]["ff_input"][0], self.data["trial1"]["tokens"][0])

    def test_both_integrated_runs_preserved_the_mask_and_variant(self):
        a, b = self.data["full10"], self.data["full13"]
        self.assertEqual(a["media"]["video"], b["media"]["video"])
        for x in (a, b):
            self.assertEqual(x["media"]["mask"], x["media"]["source_mask"])
            for track in x["media"].values():
                self.assertEqual((track["count"], track["rate"]), (216, 24))
                self.assertRegex(track["sha256"], "^[a-f0-9]{64}$")
            self.assertEqual((x["masked"], x["tracked"], x["rotated_pairs"]), (216, 187, 186))
            self.assertTrue(x["old_variants_unchanged"])
            self.assertGreater(x["preview_bytes"], 0)
            self.assertEqual(len(x["reported_step_intervals_s"]), 8)
            self.assertLessEqual(sum(x["reported_step_intervals_s"]), x["sampling_s"])
            self.assertGreater(x["wall_s"], x["sampling_s"])
        self.assertNotEqual(b["build"], b["harness_inlined_build"])
        self.assertRegex(b["loaded_aihub_sha256"].lower(), "^[a-f0-9]{64}$")


if __name__ == "__main__":
    unittest.main()
