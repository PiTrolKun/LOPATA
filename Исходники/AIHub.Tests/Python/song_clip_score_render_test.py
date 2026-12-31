"""Check the complete prompt after ULTRA additions. No weights or user project needed."""
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_montage as worker
from song_clip_deno_ultra import hand_focus


class MontageFrameCount(unittest.TestCase):
    def setUp(self):
        self.parts = [{"startFrame": 0, "outputFrames": 139}, {"startFrame": 139, "outputFrames": 351}]
        self.report = {"generationMode": "montage", "frames": 490, "duration": 20.416667,
                       "shotReceipts": [{"identity": part} for part in self.parts]}

    def test_microsecond_rounding_cannot_add_a_frame_to_a_completed_montage(self):
        from song_clip_deno_finish import accepted_frames
        for duration in (20.416667, 490 / 24, 20.416666, 20.4):
            self.assertEqual(490, worker.output_frame_count(iter(self.parts), duration))
            self.assertEqual(490, accepted_frames({**self.report, "duration": duration}))
        # An archived rounded receipt must remain readable without rewriting it.
        old = {**self.report, "frames": 491}
        self.assertEqual(490, accepted_frames(old))
        self.assertEqual(491, old["frames"])
        # If the plan just crossed a boundary and the audio clock rounded down,
        # the already validated render grid still wins.
        self.assertEqual(490, accepted_frames({**self.report, "duration": 20.375}))
        self.assertEqual(491, accepted_frames({"frames": 491, "duration": 20.416667}))
        self.assertEqual(490, accepted_frames({"frames": 490}, lossless=True))

    def test_rtx_reads_each_decoder_frame_exactly_once(self):
        from song_clip_deno_finish import decode_command
        command = decode_command("ffmpeg", "staged.mp4")
        self.assertEqual("passthrough", command[command.index("-fps_mode") + 1])
        self.assertLess(command.index("-i"), command.index("-fps_mode"))
        self.assertEqual("pipe:1", command[-1])

    def test_missing_parts_and_changed_counts_are_rejected(self):
        from song_clip_deno_finish import accepted_frames
        for update in ({"frames": 489}, {"frames": 492}, {"frames": "490"}, {"frames": 490.0},
                       {"duration": 20.417}, {"duration": 20.374}, {"shotReceipts": []},
                       {"generationMode": "music"}):
            with self.assertRaises(ValueError):
                accepted_frames({**self.report, **update})
        for bad in ({"startFrame": 140}, {"startFrame": 138}, {"outputFrames": 350},
                    {"outputFrames": 0}, {"outputFrames": 351.0}):
            with self.assertRaises(ValueError):
                worker.output_frame_count([self.parts[0], {**self.parts[1], **bad}], self.report["duration"])

    def test_only_the_previous_unchanged_montage_identity_is_compatible(self):
        current = {"adapterSha256": "current", "scoreRender": {"shots": [{"groupParts": {"2": "right"}}]}}
        old = {**current, "adapterSha256": worker.PRE_FRAME_COUNT_ADAPTER}
        self.assertEqual(old, worker.compatible_identity(old, current))
        self.assertEqual(current, worker.compatible_identity({**old, "scoreRender": {}}, current))


class Composer:
    @staticmethod
    def compose(data, *_args, **_kwargs):
        row = json.loads(data)
        return ("detailed_description:\nA {shot_size} composition from {camera_angle} frames {scene_prompt}. "
                "The directed wardrobe is directed plain logo-free wardrobe. "
                "No visible character lip-syncs; any visible mouth stays naturally closed or remains outside clear view."
                "\n\noverall_soundscape:\n".format(**row),)


class ScoreRender(unittest.TestCase):
    def test_confirmed_pair_never_reuses_full_photo_checkpoint(self):
        request = {"newDirection": True, "scoreRender": {"version": 1, "shots": [self.score]}}
        current = {**request, "adapterSha256": "current"}
        old = {**request, "adapterSha256": worker.PRE_LABEL_ADAPTER}
        self.score["groupParts"] = {"2": "right"}
        self.assertEqual(current, worker.compatible_identity(old, current))
        self.assertEqual([self.score], worker.score_rows(request, [self.shot]))
        for invalid in ({"1": "left"}, {"2": "unknown"}, {"02": "right"}, None):
            self.score["groupParts"] = invalid
            with self.assertRaises(ValueError):
                worker.score_rows(request, [self.shot])
        self.score.update(groupParts={"2": "right"}, singleViews=[2])
        with self.assertRaises(ValueError):
            worker.score_rows(request, [self.shot])

    def test_left_and_right_portraits_do_not_change_source(self):
        try:
            from PIL import Image
        except ImportError:
            self.skipTest("Requires the installed imaging runtime")
        original = Image.new("RGB", (20, 12), "red")
        original.paste("blue", (10, 0, 20, 12))
        for side, color in [("left", (255, 0, 0)), ("right", (0, 0, 255))]:
            half = worker.portrait_half(original, side)
            self.assertEqual((10, 12), half.size)
            self.assertEqual([(120, color)], half.getcolors())
        self.assertEqual((20, 12), original.size)
        with self.assertRaises(ValueError):
            worker.portrait_half(original, "background")

    def test_only_three_separate_full_height_views_are_split(self):
        try:
            import numpy as np
            from PIL import Image
        except ImportError:
            self.skipTest("Requires the installed imaging runtime")
        sheet = Image.new("RGBA", (600, 350))
        for x in (10, 210, 410):
            sheet.paste((50, 25, 30, 255), (x, 20, x + 180, 328))
        self.assertEqual((200, 350), worker.single_view(sheet, np).size)
        opaque = sheet.convert("RGB")
        self.assertIs(opaque, worker.single_view(opaque, np))
        pair = sheet.crop((0, 0, 400, 350))
        self.assertIs(pair, worker.single_view(pair, np))
        sheet.paste((0, 0, 0, 0), (411, 0, 600, 320))
        self.assertIs(sheet, worker.single_view(sheet, np))

    def test_view_cannot_select_another_picture_or_reuse_an_old_full_sheet_checkpoint(self):
        request = {"newDirection": True, "scoreRender": {"version": 1, "shots": [self.score]}}
        current = {**request, "adapterSha256": "current"}
        old = {**request, "adapterSha256": worker.PRE_SINGLE_VIEW_ADAPTER}
        self.assertEqual(old, worker.compatible_identity(old, current))
        self.score["singleViews"] = [2]
        self.assertEqual(current, worker.compatible_identity(old, current))
        self.assertEqual([self.score], worker.score_rows(request, [self.shot]))
        for invalid in ([1], [True], [2, 2], None):
            self.score["singleViews"] = invalid
            with self.assertRaises(ValueError):
                worker.score_rows(request, [self.shot])

    def setUp(self):
        self.refs = [{"index": 1, "kind": "object", "description": "A table."},
                     {"index": 2, "kind": "performer", "description": "A singer wearing red shoes."}]
        self.plan = {"globalStyle": "Blue hour.", "referenceRoles": self.refs}
        self.shot = dict(index=2, durationSeconds=6, prompt="Seen from behind, <Subject 2> walks barefoot.",
                         transition="match", referenceIndices=[2], performerVisible=True, cameraAngle="profile")
        self.route = dict(index=2, identityProfile="", strategy="", transition="match", performerVisible=True,
                          referenceIndices=[2], previousFrame=True)
        self.score = dict(index=2, scoped=[2], directedView=True, voice="soundtrack", hints="<Subject 2>: Keep hair.")

    def compose(self):
        return worker.compose_prompt(Composer(), self.plan, self.shot, self.refs, self.route, strict_references=[2],
                                     score=self.score)

    def check(self, prompt):
        worker.verify_score_prompt(self.shot, self.refs, self.route, self.score, prompt)

    def test_incomplete_labels_are_not_invisible_next_to_good_ones(self):
        prompt = self.compose()
        self.check(prompt)
        for bad in ["<Subject 2's hands", "<Subject 2’s face", "<Subject 2", "< Picture 1>", "Subject 2>",
                    "<Picture 1", "<Subject 2.>", "<<Subject 2>", "<<Picture 1>"]:
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "malformed"):
                self.check(prompt + " " + bad)

    def test_final_labels_bind_to_route_with_or_without_score(self):
        for strict in (None, [2]):
            prompt = worker.compose_prompt(Composer(), self.plan, self.shot, self.refs, self.route,
                                           strict_references=strict)
            self.assertIn("<Picture 1>", prompt)
            self.assertIn("<Picture 2> is the previous shot", prompt)
            worker.verify_labels(self.shot, prompt, route=self.route)
            for bad in ("<picture 99>", "<PICTURE 99>", "<Picture 99>", "<Subject 77>", "<Subject 2.2>",
                        "<<Subject 2>", "<Subject 0>", "<Subject 1>"):
                with self.subTest(strict=strict, bad=bad), self.assertRaises(ValueError):
                    worker.verify_labels(self.shot, prompt + " " + bad, route=self.route)
            with self.assertRaises(ValueError):
                worker.verify_labels(self.shot, prompt.replace("<Picture 1>", "<Picture 2>", 1), route=self.route)
        for bad in ("<picture 99>", "<PICTURE 99>"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.check(self.compose() + " " + bad)

    def test_unscored_resolved_variants_and_empty_route(self):
        for text in ("<Subject 2.1> walks.", "<Subject 2> meets <Subject 2.1>."):
            self.shot.update(prompt=text)
            prompt = worker.compose_prompt(Composer(), self.plan, self.shot, self.refs, self.route)
            worker.verify_labels(self.shot, prompt, route=self.route)
            self.assertNotIn("<Subject 2.1>", prompt)
        self.shot.update(performerVisible=False, transition="fresh", referenceIndices=[], prompt="A field.")
        self.route.update(performerVisible=False, transition="fresh", referenceIndices=[], previousFrame=False)
        prompt = worker.compose_prompt(Composer(), self.plan, self.shot, self.refs, self.route)
        worker.verify_labels(self.shot, prompt, route=self.route)
        with self.assertRaises(ValueError):
            worker.verify_labels(self.shot, prompt + " <Picture 1>", route=self.route)

    def test_pre_label_checkpoint_requires_identical_prompts_even_with_single_views(self):
        current = dict(adapterSha256="now", scoreRender={"shots": [{"singleViews": [1]}]},
                       referencePromptSha256=["old"])
        old = {**current, "adapterSha256": worker.PRE_LABEL_ADAPTER}
        self.assertIs(worker.compatible_identity(old, current), old)
        changed = {**current, "referencePromptSha256": ["edited"]}
        self.assertIs(worker.compatible_identity(old, changed), changed)

    def test_scoped_photo_uses_actual_slot_and_does_not_restore_shoes_or_face(self):
        prompt = hand_focus(self.compose(), self.shot)
        self.check(prompt)
        self.assertIn(self.shot["prompt"], prompt)
        self.assertIn("<Subject 2> uses <Picture 1>", prompt)
        self.assertIn("<Picture 2> is the previous shot", prompt)
        self.assertIn("forearms", prompt)
        self.assertNotRegex(prompt, "red shoes|profile|mouth|eyes|lips|fully_preserved")
        for invalid in [prompt.replace("<Picture 1>", "<Picture 2>"), prompt.replace("barefoot", "in shoes"),
                        prompt.replace(self.score["hints"], ""), prompt + " <Subject 9>", prompt + " <Picture 8>"]:
            with self.assertRaises(ValueError):
                self.check(invalid)
        for field, altered in [("previousFrame", False), ("referenceIndices", [1]), ("transition", "continue")]:
            with self.assertRaises(ValueError):
                worker.verify_score_prompt(self.shot, self.refs, {**self.route, field: altered}, self.score, prompt)

    def test_a_mention_is_not_a_binding_and_binding_needs_no_mention(self):
        self.shot["prompt"] = "Seen from behind, the singer walks barefoot."
        self.check(self.compose())
        self.shot["prompt"] += " <Subject 1>."
        with self.assertRaises(ValueError):
            self.check(self.compose())

    def test_original_and_derived_portrayal_share_one_picture(self):
        self.shot["prompt"] = "<Subject 2> sees <Subject 2.1>."
        prompt = self.compose()
        self.check(prompt)
        self.assertIn("<Subject 2> sees <Subject 3>.", prompt)
        self.assertNotIn("<Picture 3>", prompt)

    def test_selected_camera_and_voice_survive_final_assembly(self):
        self.shot["prompt"] = "The singer watches the leaves blow away."
        self.score.update(directedView=False, voice="silent")
        prompt = self.compose()
        self.check(prompt)
        for invalid in [prompt.replace("from profile", "from eye_level"),
                        prompt.replace("previous shot", "next shot"), prompt.replace("instrumental", "sung")]:
            with self.assertRaises(ValueError):
                self.check(invalid)

    def test_cutaway_and_approved_words_resembling_boilerplate(self):
        self.shot.update(performerVisible=False, transition="fresh", referenceIndices=[],
                         prompt="A note. The directed wardrobe is directed plain logo-free wardrobe.")
        self.route.update(performerVisible=False, transition="fresh", referenceIndices=[], previousFrame=False)
        self.score.update(scoped=[], hints="")
        prompt = self.compose()
        self.check(prompt)
        self.assertIn(self.shot["prompt"], prompt)
        self.assertNotRegex(prompt, "mouth|eyes|lips|<Picture")

    def test_style_is_scoped_per_shot_without_changing_the_approved_plan(self):
        style = "Evening haze. Amber and the blue of <Subject 2>’s coat. Soft grain."
        self.plan["globalStyle"] = style
        original = self.compose()
        self.check(original)
        self.assertIn(style, original)
        self.shot.update(performerVisible=False, transition="fresh", referenceIndices=[], prompt="A kite flies away.")
        self.route.update(performerVisible=False, transition="fresh", referenceIndices=[], previousFrame=False)
        self.score.update(scoped=[], hints="")
        prompt = self.compose()
        self.check(prompt)
        self.assertIn("Evening haze. Amber and the blue. Soft grain.", prompt)
        self.assertNotRegex(prompt, "Subject|Picture|coat")
        self.assertEqual(self.plan["globalStyle"], style)
        self.assertIn(self.shot["prompt"], prompt)
        self.plan["globalStyle"] = "Fog. <Subject 2> casts a shadow. Film grain."
        self.assertIn("Fog. Film grain.", self.compose())
        self.plan["globalStyle"] = "Fog. <Subject 9> casts a shadow."
        with self.assertRaises(ValueError):
            self.check(self.compose())

    def test_invalid_final_prompt_reports_only_scene_and_category(self):
        prompt = self.compose()
        for reason, invalid in [
                ("reference", prompt + " <Subject 1>"),
                ("framing", prompt.replace("from the specified viewpoint", "from behind")),
                ("voice", prompt.replace(worker._VOICE["soundtrack"], "")),
                ("action", prompt.replace(self.shot["prompt"], "An unrelated action."))]:
            with self.subTest(reason=reason), patch.object(worker, "emit") as emit:
                with self.assertRaises(ValueError):
                    worker.verify_score_prompt(self.shot, self.refs, self.route, self.score, invalid, total=78)
                emit.assert_called_once_with("prompt-invalid", index=2, total=78, reason=reason)

    def test_score_requires_explicit_opt_in_and_bound_adapter(self):
        request = {"scoreRender": {"version": 1, "shots": [self.score]}}
        with self.assertRaises(ValueError):
            worker.score_rows(request, [self.shot])
        request.update(newDirection=True)
        self.assertEqual(worker.score_rows(request, [self.shot]), [self.score])
        current = {"adapterSha256": "current", "newDirection": True, "referencePromptSha256": ["expected"]}
        old = {**current, "adapterSha256": worker.PRE_SCORE_ADAPTER}
        self.assertEqual(old, worker.compatible_identity(old, current))
        self.assertEqual(current, worker.compatible_identity({**old, "referencePromptSha256": ["other"]}, current))
        self.assertEqual({**current, **request}, worker.compatible_identity({**old, **request}, {**current, **request}))
        scored = {**current, **request}
        prior = {**scored, "adapterSha256": worker.PRE_SCOPED_STYLE_ADAPTER}
        self.assertEqual(prior, worker.compatible_identity(prior, scored))
        changed = {**prior, "referencePromptSha256": ["different"]}
        self.assertEqual(scored, worker.compatible_identity(changed, scored))


if __name__ == "__main__":
    unittest.main()
