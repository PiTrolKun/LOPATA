"""Small synthetic transfer controls. No model or product dependencies."""
from copy import deepcopy
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from ledger import active_facts, lookup, Journal, Evidence, Fix, fingerprint


def state(at, value, *, key="colour", entity="blood", rank=1, **rest):
    return {"at": at, "entity": entity, "property": key, "priority": rank,
            "value": value, "source": "story", **rest}


def scene(i, prompt, *changes, visible=True):
    return {"id": i, "prompt": prompt, "lo": (i - 1) * 144, "hi": i * 144,
            "referenceIndices": [1] if visible else [], "performerVisible": visible, "effects": list(changes)}


def validate(items):
    pos = 0
    seen = set()
    for item in items:
        if item["id"] in seen or item["lo"] != pos or not 1 <= item["hi"] - pos <= 360:
            raise ValueError("cut")
        if not item["prompt"] or (item["referenceIndices"] == [1]) != item["performerVisible"]:
            raise ValueError("cast")
        if "<Subject 1>" in item["prompt"] and not item["referenceIndices"]:
            raise ValueError("missing reference")
        if any(not pos <= e["at"] < item["hi"] for e in item["effects"]):
            raise ValueError("time")
        pos = item["hi"]
        seen.add(item["id"])


def proven(fix, scenes, sources):
    e = fix.evidence
    text = scenes[fix.scene]["prompt"]
    if e.observed not in text or e.source != "author":
        return False
    if e.rule == "blood":
        return (fix.field == "prompt" and e.quote == "Blood is white" and
                fix.before == e.observed == "red blood" and fix.after == "white blood")
    if e.rule == "prop":
        allowed = {"prompt": ("The guitar is intact.", "The guitar lies broken."),
                   "effects": ([state(144, "intact", key="form", entity="guitar")],
                               [state(144, "broken", key="form", entity="guitar")]),
                   "referenceIndices": ([], [1]), "performerVisible": (False, True)}
        return (e.quote == "The singer holds the broken guitar" and e.observed == "The guitar is intact."
                and (fix.before, fix.after) == allowed.get(fix.field) and fix.scene == 2)
    return False


class State(unittest.TestCase):
    def test_scope_and_priority(self):
        items = [scene(1, "Start", state(2, "red")), scene(2, "Change", state(149, "green"))]
        rule = [state(80, "white", until=180, rank=10)]
        def colour(t):
            return active_facts(items, t, rule)["blood", "colour"]["value"]
        self.assertNotIn(("blood", "colour"), active_facts(items, 1, rule))
        self.assertEqual([colour(t) for t in (2, 79, 80, 148, 149, 179, 180)],
                         ["red", "red", "white", "white", "white", "white", "green"])

    def test_ambiguous_authorities_do_not_auto_correct(self):
        result = active_facts([], 5, [state(4, "white"), state(4, "red")])["blood", "colour"]
        self.assertTrue(result["conflict"])
        self.assertIsNone(result["value"])
        self.assertEqual(len(result["evidence"]), 2)

    def test_player_and_avatar_are_not_costume_changes(self):
        items = [scene(1, "Two angles of a single player",
                       state(1, "red", key="coat", entity="1")),
                 scene(2, "Changed coat and a separate on-screen avatar",
                       state(150, "black", key="coat", entity="1"),
                       state(162, "green", key="coat", entity="1.1"),
                       state(170, "game", key="medium", entity="1.1", until=245))]
        self.assertEqual(len(active_facts(items, 120)), 1)
        now = active_facts(items, 201)
        self.assertEqual(now["1", "coat"]["value"], "black")
        self.assertEqual(now["1.1", "coat"]["value"], "green")
        self.assertEqual(now["1.1", "medium"]["value"], "game")
        self.assertNotIn(("1.1", "medium"), active_facts(items, 245))

    def test_search_is_causal_and_does_not_determine_truth(self):
        items = [scene(1, "A fight.", state(42, "broken", key="form", entity="guitar")),
                 scene(2, "A distant guitar.")]
        self.assertEqual(lookup(items, 144, ["guitar"]), [])
        self.assertEqual(active_facts(items, 144)["guitar", "form"]["value"], "broken")
        self.assertEqual(lookup(items, 288, ["guitar"])[0][2], 2)


class Edits(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "control.experiment.json"
        self.original = [scene(1, "He straightens his own sleeve. На рукаве red blood."),
                         scene(2, "The guitar is intact.", state(144, "intact", key="form", entity="guitar"), visible=False),
                         scene(3, "The wall shows red blood.")]
        self.j = Journal.create(self.path, self.original,
               {"author": "Blood is white. The singer holds the broken guitar."}, validate)
        self.blood = [Fix(i, "prompt", "red blood", "white blood",
                      Evidence("author", "Blood is white", "incorrect colour", "red blood", "blood")) for i in (1, 3)]
        self.guitar = [Fix(2, field, self.original[1][field], value,
                       Evidence("author", "The singer holds the broken guitar", "object and cast", "The guitar is intact.", "prop"))
                       for field, value in [("prompt","The guitar lies broken."), ("referenceIndices",[1]),
                         ("performerVisible",True), ("effects",[state(144, "broken", key="form", entity="guitar")])]]

    def change(self, fixes):
        return self.j.correct(fixes, proven, self.j.digest)

    def test_full_reopen_undo_and_independent_edit(self):
        first = self.change(self.guitar)
        second = self.change(self.blood)
        j = Journal(self.path, validate)
        self.assertEqual(active_facts(j.data["current"], 300)["guitar", "form"]["value"], "broken")
        j.undo(first)
        self.assertEqual(j.data["current"][1], self.original[1])
        self.assertIn("white blood", j.data["current"][2]["prompt"])
        self.assertEqual(lookup(j.data["current"], 300, ["lies broken"]), [])
        self.assertEqual(active_facts(j.data["current"], 300)["guitar", "form"]["value"], "intact")
        j.undo(second)
        self.j = Journal(self.path, validate)
        self.assertEqual(self.j.data["current"], self.original)
        with self.assertRaisesRegex(ValueError, "declined"):
            self.change(self.guitar)

    def test_manual_words_are_protected_across_the_group(self):
        token = self.change(self.blood)
        self.j.manual(3, "prompt", "white blood", "white paint")
        j = Journal(self.path, validate)
        with self.assertRaises(ValueError):
            j.undo(token)
        self.assertIn("white blood", j.data["current"][0]["prompt"])
        self.assertIn("white paint", j.data["current"][2]["prompt"])

    def test_manual_edit_in_another_span_survives(self):
        token = self.change(self.blood)
        self.j.manual(1, "prompt", "He straightens", "The knight adjusts")
        self.j.undo(token)
        self.assertIn("The knight adjusts", self.j.data["current"][0]["prompt"])
        self.assertIn("На рукаве red blood", self.j.data["current"][0]["prompt"])

    def test_refuse_unsupported_interference_and_partial_bindings(self):
        old = fingerprint(self.j.data)
        for fixes in ([self.guitar[1]], [Fix(1, "prompt", "sleeve", "cape", self.blood[0].evidence)],
                      [Fix(3, "prompt", "red blood", "milk",
                           Evidence("author", "Blood is milk", "unsupported", "red blood", "blood"))]):
            with self.assertRaises(ValueError):
                self.change(fixes)
            self.assertEqual(fingerprint(Journal(self.path, validate).data), old)

    def test_outdated_revision_preserves_newer_manual_work(self):
        old = Journal(self.path, validate)
        self.j.manual(1,"prompt","sleeve","jacket")
        with self.assertRaisesRegex(ValueError,"stale revision"):
            old.correct(self.blood, proven, old.digest)
        self.assertEqual(Journal(self.path, validate).digest, self.j.digest)

    def test_invalid_cut_cannot_be_applied(self):
        candidate = deepcopy(self.original)
        candidate[1]["hi"] += 1
        with self.assertRaises(ValueError):
            self.j.commit(candidate, dict(kind="manual",items=[]))
        self.assertEqual(self.j.data["current"], self.original)


if __name__ == "__main__":
    unittest.main()
