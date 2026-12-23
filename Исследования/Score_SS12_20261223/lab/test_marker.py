"""One deleted marker and one field edit can be a single correction."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from ledger import Evidence, Fix, Journal
from test_ledger import scene, validate


class Marker(unittest.TestCase):
    def setUp(self):
        cache = TemporaryDirectory()
        self.addCleanup(cache.cleanup)
        self.file = Path(cache.name) / "insert.experiment.json"
        self.original = [scene(1, "🎬 В кадре <Subject 1> пустой двор."), scene(2, "The singer walks.")]
        self.basis = "Only the empty yard. No performer and no photo."
        self.j = Journal.create(self.file, self.original, {"author": self.basis}, validate)

    def remove(self):
        evidence = Evidence("author", self.basis, "empty insert", "<Subject 1>", "empty")
        values = {"prompt": ("<Subject 1> ", ""), "referenceIndices": ([1], []), "performerVisible": (True, False)}
        def allowed(fix, scenes, sources):
            return (fix.scene == 1 and values[fix.field] == (fix.before, fix.after)
                    and sources["author"] == self.basis and "<Subject 1>" in scenes[1]["prompt"])
        fixes = [Fix(1, field, before, after, evidence) for field, (before, after) in values.items()]
        return self.j.correct(fixes, allowed, self.j.digest)

    def test_move_empty_mark_then_restore_together(self):
        token = self.remove()
        self.j.manual(1, "prompt", "В кадре", "Вдали виден")
        self.j.manual(2, "prompt", "walks", "runs")
        reopened = Journal(self.file, validate)
        mark, refs, visible = reopened.marks(token)
        self.assertEqual(mark["position"], len("🎬 Вдали виден ".encode("utf-16-le")) // 2)
        self.assertEqual(mark["length"], 0)
        self.assertEqual([refs["field"], visible["field"]], ["referenceIndices", "performerVisible"])
        reopened.undo(token)
        result = Journal(self.file, validate).data["current"]
        self.assertEqual(result[0]["prompt"], "🎬 Вдали виден <Subject 1> пустой двор.")
        self.assertEqual(result[0]["referenceIndices"], [1])
        self.assertTrue(result[0]["performerVisible"])
        self.assertEqual(result[1]["prompt"], "The singer runs.")

    def test_manual_replacement_over_empty_mark_blocks_whole_undo(self):
        token = self.remove()
        self.j.manual(1, "prompt", "кадре пустой", "темноте наш")
        with self.assertRaises(ValueError):
            self.j.undo(token)
        self.assertFalse(self.j.data["current"][0]["performerVisible"])
        self.assertIn("темноте наш", self.j.data["current"][0]["prompt"])


if __name__ == "__main__":
    unittest.main()
