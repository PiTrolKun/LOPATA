"""Reference fidelity and pre-direction resume. No models or GPU required."""
import json
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_montage as worker


class Composer:
    @staticmethod
    def compose(data, *_args, **_kwargs):
        return ("detailed_description:\nThe directed wardrobe is directed plain logo-free wardrobe. "
                + json.loads(data)["scene_prompt"]
                + "\n\noverall_soundscape:\n",)


class TestDirectionReferences(unittest.TestCase):
    def test_explicit_fidelity_only_replaces_old_rules_for_opted_in_shots(self):
        plan = {"globalStyle": "Music video.", "referenceRoles": [
            {"index": 1, "kind": "performer", "description": "The soloist plays guitar."},
            {"index": 2, "kind": "object", "description": "A spectator uses the coat as a style cue only."}]}
        shot = {"prompt": "<Subject 1> plays while <Subject 2> listens.", "referenceIndices": [1, 2],
                "durationSeconds": 7, "performerVisible": True}
        route = {"referenceIndices": [1, 2], "previousFrame": False, "identityProfile": "", "strategy": ""}
        args = (Composer(), plan, shot, plan["referenceRoles"], route)
        legacy = worker.compose_prompt(*args)
        self.assertIn("is the object", legacy)
        self.assertIn("defining clothing", legacy)
        new = worker.compose_prompt(*args, strict_references=[1])
        self.assertIn("<Subject 1>: fully_preserved", new)
        self.assertIn("<Subject 2>: partially_preserved", new)
        self.assertNotIn("is the object", new)
        self.assertNotIn("defining clothing", new)
        self.assertIn("directed changes", new)
        self.assertNotIn("fully_preserved", worker.compose_prompt(*args, strict_references=[]))
        self.assertEqual(legacy, worker.compose_prompt(*args))

    def test_historical_request_must_match_except_for_the_verified_worker_pin(self):
        current = {"adapterSha256": "current", "montagePlan": {"shots": [{"prompt": "<Subject 1> and <Subject 1.1>"}]},
                   "referencePromptSha256": ["expected"]}
        old = {**current, "adapterSha256": worker.PRE_DIRECTION_ADAPTER}
        self.assertEqual(old, worker.compatible_identity(old, current))
        self.assertEqual(current, worker.compatible_identity({**old, "referencePromptSha256": ["different"]}, current))
        new = {**current, "newDirection": True, "strictReferenceIndices": []}
        self.assertEqual(new, worker.compatible_identity({**old, "newDirection": True}, new))
        self.assertEqual(new, worker.compatible_identity(old, new))


if __name__ == "__main__":
    unittest.main()
