"""Pure contract/checkpoint tests; never imports a model or initializes a GPU."""
import ast
import copy
from contextlib import nullcontext
import hashlib
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "Исходники" / "AIHub" / "Tools"))
import song_clip_montage as worker
from song_clip_montage_state import MontageState, shot_frames, validate_plan


def plan():
    return {"version": 1, "framesPerSecond": 24, "inputHash": "a" * 64, "globalStyle": "Cinematic blue light",
            "shots": [{"index": 1, "startSeconds": 0, "durationSeconds": 5, "prompt": "A cat opens a door",
                       "performerVisible": True, "transition": "fresh", "referenceIndices": [1]},
                      {"index": 2, "startSeconds": 5, "durationSeconds": 5.125, "prompt": "The empty room",
                       "performerVisible": False, "transition": "match", "referenceIndices": [2]}],
            "referenceRoles": [{"index": 1, "kind": "performer", "description": "The lead performer sings about the cat."},
                               {"index": 2, "kind": "world", "description": "The room is where the song's events take place."}]}


REFERENCES = [{"kind": "performer"}, {"kind": "world"}]


class Selector:
    def select(self, *args, **kwargs):
        visible, transition = args[7], args[8]
        return None, None, "single_face", False, visible, transition != "fresh", not visible, "native-route", "route details"


class Composer:
    def compose(self, *args, **kwargs):
        return ("detailed_description:\nNative shot detail.\n\noverall_soundscape:\naudio",)


class MontageTests(unittest.TestCase):
    def test_derived_portrayal_keeps_source_picture_and_singing_decision(self):
        class CaptureComposer(Composer):
            def compose(self, description, *args, **kwargs):
                self.prompt = json.loads(description)["scene_prompt"]
                return super().compose(description, *args, **kwargs)

        for singing in (False, True):
            with self.subTest(singing=singing):
                montage = plan()
                montage["shots"][1].update(prompt="<Subject 1.1> is a pixel art avatar crossing a bridge.",
                                           referenceIndices=[1], performerVisible=singing, transition="fresh")
                shot = validate_plan(montage, 10.125, REFERENCES)[1]
                route = worker.route_shot(Selector(), shot, REFERENCES)
                self.assertEqual(route["referenceIndices"], [1])
                self.assertEqual(route["performerVisible"], singing)
                composer = CaptureComposer()
                prompt = worker.compose_prompt(composer, montage, shot, REFERENCES, route)
                self.assertIn("<Subject 1> is a pixel art avatar", composer.prompt)
                self.assertIn("<Picture 1> is its appearance source", prompt)
                self.assertIn("partially_preserved", prompt)
                self.assertNotIn("<Subject 1.1>", prompt)
                self.assertEqual("without singing or lip-sync" in prompt, not singing)

    def test_derived_portrayal_cannot_reuse_a_wrong_picture_or_the_original_frame(self):
        for expression, reference_indices, transition in (
                ("<Subject 1.1>", [2], "fresh"),
                ("<Subject 2.1>", [2], "fresh"),
                ("<Subject 1> and <Subject 1.1>", [1], "fresh"),
                ("<Subject 1.1>", [1], "match")):
            with self.subTest(expression=expression, transition=transition):
                montage = plan()
                montage["shots"][1].update(prompt=f"{expression} at the door", referenceIndices=reference_indices,
                                           transition=transition)
                with self.assertRaises(ValueError):
                    validate_plan(montage, 10.125, REFERENCES)

    def test_previous_adapter_pins_resume_ordinary_plans_only(self):
        current = {"adapterSha256": "new", "stateAdapterSha256": "new-state", "montagePlan": plan()}
        previous = {**current, **worker.PRE_SUBJECT_VARIANTS_ADAPTERS}
        self.assertEqual(worker.compatible_identity(previous, current), previous)
        current["montagePlan"]["shots"][1]["prompt"] = "The avatar <Subject 1.1> crosses the bridge"
        self.assertEqual(worker.compatible_identity(previous, current), current)
        previous = {**current, **worker.PRE_SHARED_SUBJECT_ADAPTERS}
        self.assertEqual(worker.compatible_identity(previous, current), previous)
        current["montagePlan"]["shots"][1]["prompt"] = "<Subject 1.1> crosses the bridge while <Subject 1> sings"
        self.assertEqual(worker.compatible_identity(previous, current), current)

    def test_original_and_derived_subject_share_one_picture_but_keep_distinct_labels(self):
        class CaptureComposer(Composer):
            def compose(self, description, *args, **kwargs):
                self.prompt = json.loads(description)["scene_prompt"]
                return super().compose(description, *args, **kwargs)

        montage = plan()
        montage["shots"][1].update(prompt="<Subject 1> sings beside an insert of <Subject 1.1> in <Subject 2>.",
                                   referenceIndices=[1, 2], performerVisible=True, transition="fresh")
        shot = validate_plan(montage, 10.125, REFERENCES)[1]
        route = worker.route_shot(Selector(), shot, REFERENCES)
        self.assertEqual(route["referenceIndices"], [1, 2])
        composer = CaptureComposer()
        prompt = worker.compose_prompt(composer, montage, shot, REFERENCES, route)
        self.assertIn("<Subject 1> sings beside an insert of <Subject 3> in <Subject 2>.", composer.prompt)
        self.assertIn("<Subject 1> is the performer or performers from <Picture 1>", prompt)
        self.assertIn("<Subject 3> is the derived portrayal directed in this shot. <Picture 1>", prompt)
        self.assertNotIn("<Subject 1.1>", prompt)
        self.assertEqual(prompt.count("<Picture 1>"), 2)

    def test_beat_analysis_places_numba_cache_inside_the_attempt_before_importing_helpers(self):
        with tempfile.TemporaryDirectory() as folder:
            job = Path(folder) / "attempt"
            request = {"job": str(job), "analysisLibraries": str(Path(folder) / "audited-analysis"),
                       "libraries": str(Path(folder) / "audited-runtime")}
            class StopBeforeModelImports(Exception):
                pass
            def inspect_environment(_):
                self.assertEqual(Path(worker.os.environ["NUMBA_CACHE_DIR"]), job / "numba-cache")
                raise StopBeforeModelImports()
            with patch.object(worker, "validate_request"), patch.object(worker, "operation_lock", return_value=nullcontext()), \
                 patch.object(worker, "source_files", side_effect=inspect_environment), \
                 patch.dict(worker.os.environ, {"NUMBA_CACHE_DIR": str(Path(folder) / "shared-cache")}), \
                 patch.dict(sys.modules, {"torch": SimpleNamespace()}), patch.object(sys, "path", list(sys.path)):
                with self.assertRaises(StopBeforeModelImports):
                    worker.analyze(request)

    def test_read_only_verification_rejects_a_missing_state_without_creating_it(self):
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "missing"
            with self.assertRaises(ValueError):
                MontageState(target, {"song": "fixture"}, 1, read_only=True)
            self.assertFalse(target.exists())

    def test_cached_verification_never_constructs_native_or_remuxes_and_detects_tampering(self):
        for defect in ("none", "prompt", "request", "missing-piece"):
            with self.subTest(defect=defect), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                project = root / "project"
                job = project / "attempts" / "operation"
                job.mkdir(parents=True)
                for name in ("libraries", "comfy", "motionSource", "anySongSource"):
                    (root / name).mkdir()
                for name in ("song.wav", "ffmpeg.exe", "ffprobe.exe"):
                    (root / name).write_bytes(name.encode())
                for name in ("__init__.py", "director_parser.py", "audio_preprocessor.py"):
                    (root / "anySongSource" / name).write_text("# pure fixture; never executed\n", encoding="utf-8")
                attachments = project / "attachments"
                attachments.mkdir()
                references = []
                for name, kind in (("actor", "performer"), ("room", "world")):
                    image = attachments / (name + ".png")
                    image.write_bytes(name.encode())
                    references.append({"file": str(image), "kind": kind, "description": "User-authored role for " + name})
                request = {**{name: str(root / name) for name in ("libraries", "comfy", "motionSource", "anySongSource")},
                    "job": str(job), "song": str(root / "song.wav"), "ffmpeg": str(root / "ffmpeg.exe"),
                    "ffprobe": str(root / "ffprobe.exe"), "sourceRevision": worker.SOURCE_REVISION,
                    "anySongSourceRevision": worker.ANY_SONG_REVISION, "generationMode": "montage",
                    "pins": {"fixture": "immutable"}, "width": 608, "height": 352, "seed": 42,
                    "reference": references[0]["file"], "references": references, "montagePlan": plan()}
                request_file = job / "request.json"
                request_file.write_text(json.dumps(request), encoding="utf-8")
                routes = [worker.route_shot(Selector(), shot, references) for shot in request["montagePlan"]["shots"]]
                prompts = [worker.compose_prompt(Composer(), request["montagePlan"], shot, references, route)
                           for shot, route in zip(request["montagePlan"]["shots"], routes)]
                facts = worker.reference_receipt(request)
                facts["referencePromptSha256"] = [hashlib.sha256(prompt.encode()).hexdigest() for prompt in prompts]
                identity = worker.operation_identity(request, 10.125, worker.source_files(request), facts)
                state = MontageState(job, identity, 42)
                verify = lambda path, item: {"frames": item["outputFrames"]}
                receipts, previous = [], state.input_hash
                for shot, route in zip(request["montagePlan"]["shots"], routes):
                    receipt = state.commit(shot, previous, lambda path: path.write_bytes(b"MP4-fixture"), verify, route)
                    receipts.append(receipt)
                    previous = receipt["data"]["sha256"]
                output = job / "montage-raw.mp4"
                output.write_bytes(b"final-MP4-fixture")
                receipt_path = job / "worker-result.json"
                receipt = {"output": str(output), "duration": 10.125, "frames": 243, "seconds": 100,
                    "outputSha256": worker.file_hash(output), "outputBytes": output.stat().st_size,
                    "completedChunks": 2, "completedShots": 2, "inputHash": state.input_hash, "seed": 42,
                    "sourceRevision": worker.SOURCE_REVISION, "anySongSourceRevision": worker.ANY_SONG_REVISION,
                    "generationMode": "montage", "montagePlanInputHash": request["montagePlan"]["inputHash"],
                    "montagePlanSha256": worker.object_hash(request["montagePlan"]), "checkpointHash": previous,
                    "audioMuxRequired": False, "actualAdapterSha256": identity["adapterSha256"],
                    "hostRequestSha256": worker.file_hash(request_file), "shotReceipts": receipts, **facts}
                if defect == "prompt":
                    receipt["referencePromptSha256"][0] = "0" * 64
                if defect == "request":
                    request_file.write_text(request_file.read_text(encoding="utf-8") + "\n", encoding="utf-8")
                if defect == "missing-piece":
                    (job / "montage-clips" / "000002.json").unlink()
                worker.atomic_json(receipt_path, receipt)
                before = {str(path): (path.stat().st_mtime_ns, path.read_bytes()) for path in (output, receipt_path, job / "montage-state.json")}
                director = SimpleNamespace(MiniMaxH3ReferenceSelector=Selector, MiniMaxH3PromptComposer=Composer)
                with patch.object(worker, "probe_audio_seconds", return_value=10.125), \
                     patch.object(worker, "load_module", return_value=director), \
                     patch.object(worker, "verify_media", side_effect=lambda _request, path, item: verify(path, item)), \
                     patch.object(worker, "NativeMontage", side_effect=AssertionError("Read-only verification initialized a native runtime")) as native, \
                     patch.object(worker, "assemble", side_effect=AssertionError("Read-only verification re-muxed output")) as assemble, \
                     patch.object(worker, "emit"):
                    if defect == "none":
                        result = worker.run(request, request_file, verify_only=True)
                        self.assertEqual(result, receipt)
                    else:
                        with self.assertRaises(ValueError):
                            worker.run(request, request_file, verify_only=True)
                    native.assert_not_called()
                    assemble.assert_not_called()
                after = {str(path): (path.stat().st_mtime_ns, path.read_bytes()) for path in (output, receipt_path, job / "montage-state.json")}
                self.assertEqual(before, after)

    def test_24fps_full_song_slots_and_native_grid(self):
        item = plan()
        self.assertEqual(len(validate_plan(item, 10.125, REFERENCES)), 2)
        self.assertEqual(sum(shot_frames(shot)["outputFrames"] for shot in item["shots"]), 243)
        self.assertTrue(all((shot_frames(shot)["rawFrames"] - 5) % 17 == 0 for shot in item["shots"]))

    def test_reject_gaps_overlap_shortening_wrong_mode_and_performer_broll(self):
        for mutate in (lambda p: p["shots"][1].update(startSeconds=5.1),
                       lambda p: p["shots"][1].update(startSeconds=4.9),
                       lambda p: p["shots"][1].update(durationSeconds=4),
                       lambda p: p.update(framesPerSecond=25),
                       lambda p: p["shots"][1].update(referenceIndices=[1]),
                       lambda p: p["shots"][0].update(transition="continue")):
            item = plan()
            mutate(item)
            with self.assertRaises(ValueError):
                validate_plan(item, 10.125, REFERENCES)

    def test_upstream_cut_quantization_covers_fractional_tail(self):
        slots = worker.grid_slots([(0, 3.017), (3.017, 3.017), (6.034, 1.076)], 7.11)
        self.assertEqual(slots[-1]["endSeconds"], 7.11)
        self.assertTrue(all(abs(slot["startSeconds"] * 24 - round(slot["startSeconds"] * 24)) < 1e-8 for slot in slots))
        self.assertAlmostEqual(sum(slot["durationSeconds"] for slot in slots), 7.11)

    def test_reference_router_excludes_identity_from_broll_and_anchors_match(self):
        shot = plan()["shots"][1]
        route = worker.route_shot(Selector(), shot, REFERENCES)
        self.assertEqual(route["referenceIndices"], [2])
        self.assertTrue(route["previousFrame"])
        self.assertFalse(route["performerVisible"])
        self.assertEqual(route["transition"], "match")

    def test_global_subject_number_local_picture_number_and_previous_anchor(self):
        item = plan()
        shot = item["shots"][1]
        route = worker.route_shot(Selector(), shot, REFERENCES)
        prompt = worker.compose_prompt(Composer(), item, shot, REFERENCES, route)
        self.assertIn("<Subject 2> is the setting or event world from <Picture 1>", prompt)
        self.assertIn("<Picture 2> is the previous shot", prompt)
        self.assertNotIn("<Subject 1>", prompt)
        self.assertIn("<Audio 1>", prompt)
        self.assertNotIn("[Arabic]", prompt)

    def test_previous_anchor_cannot_overflow_nine_images(self):
        shot = {**plan()["shots"][1], "referenceIndices": list(range(1, 10))}
        with self.assertRaises(ValueError):
            worker.route_shot(Selector(), shot, [{"kind": "world"}] * 9)

    def test_author_defaults_do_not_override_user_performance_clothing_or_style(self):
        class AuthorComposer:
            def compose(self, *_args, **_kwargs):
                return ("detailed_description:\nThe target video uses a premium contemporary cinematic music-video style with physically credible live-action "
                        "movement, the directed scene lighting, and a consistent song-inspired palette. "
                        "The directed wardrobe is directed plain logo-free wardrobe. "
                        "No visible character lip-syncs; any visible mouth stays naturally closed or remains outside clear view."
                        "\n\noverall_soundscape:\nAudio",)
        item = plan()
        shot = item["shots"][0]
        prompt = worker.compose_prompt(AuthorComposer(), item, shot, REFERENCES, worker.route_shot(Selector(), shot, REFERENCES))
        self.assertNotIn("live-action", prompt)
        self.assertNotIn("mouth stays naturally closed", prompt)
        self.assertIn("defining clothing", prompt)
        self.assertIn("stated role", prompt)

    def test_source_loader_never_executes_plugin_cloud_registration(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "upstream.py"
            source.write_text('raise RuntimeError("cloud registration executed")\ndef safe(value):\n return value + 1\n', encoding="utf-8")
            defs = worker.load_definitions(source, {"safe"}, {})
            self.assertEqual(defs["safe"](2), 3)
            with self.assertRaises(ValueError):
                worker.load_definitions(source, {"absent"}, {})

    def test_mp4_commit_resume_change_detection_and_no_overwrite(self):
        with tempfile.TemporaryDirectory() as directory:
            state = MontageState(directory, {"song": "source", "mode": "montage", "plan": plan()}, 42)
            shot = plan()["shots"][0]
            verify = lambda path, identity: {"frames": identity["outputFrames"]}
            write = lambda path: path.write_bytes(b"verified-mp4-fixture")
            self.assertIsNone(state.load(shot, state.input_hash, verify))
            first = state.commit(shot, state.input_hash, write, verify, {"route": "fresh"})
            restored = MontageState(directory, {"song": "source", "mode": "montage", "plan": plan()}, 42)
            self.assertEqual(restored.load(shot, restored.input_hash, verify), first)
            with self.assertRaises(ValueError):
                state.commit(shot, state.input_hash, write, verify, {})
            with self.assertRaises(ValueError):
                MontageState(directory, {"song": "different"}, 42)
            state.data_path(first).write_bytes(b"corrupt-mp4")
            with self.assertRaises(ValueError):
                state.load(shot, state.input_hash, verify)

    def test_orphan_mp4_is_not_accepted(self):
        with tempfile.TemporaryDirectory() as directory:
            state = MontageState(directory, {"song": "source"}, -1)
            (Path(directory) / "montage-clips" / "000001.mp4").write_bytes(b"incomplete")
            self.assertIsNone(state.load(plan()["shots"][0], state.input_hash, lambda *_: {}))

    def test_assembly_uses_original_song_complete_duration_and_explicit_output(self):
        request = {"ffmpeg": "audited-ffmpeg", "song": "original.wav", "width": 608, "height": 352,
                   "outputWidth": 1280, "outputHeight": 720}
        command = worker.assembly_command(request, "joined.mp4", "owned.mp4", 17.235)
        self.assertEqual(command[0], "audited-ffmpeg")
        self.assertEqual(command[command.index("-t") + 1], "17.235000000")
        self.assertIn("original.wav", command)
        self.assertEqual(command[command.index("-i") + 1], "joined.mp4")
        self.assertNotIn("concat", command)
        self.assertNotIn("-safe", command)
        self.assertNotIn("-shortest", command)
        self.assertEqual(command[-1], "owned.mp4")

    def test_native_worker_supplies_audio_reference_not_masked_motion_context(self):
        tree = ast.parse((ROOT / "Исходники" / "AIHub" / "Tools" / "song_clip_montage.py").read_text(encoding="utf-8"))
        native = next(item for item in tree.body if isinstance(item, ast.ClassDef) and item.name == "NativeMontage")
        calls = [item for item in ast.walk(native) if isinstance(item, ast.Call)]
        reference_calls = [item for item in calls if any(keyword.arg == "ref_audios" for keyword in item.keywords)]
        self.assertEqual(len(reference_calls), 1)
        self.assertTrue(any(keyword.arg == "ref_images" for keyword in reference_calls[0].keywords))
        self.assertNotIn("MiniMaxH3SongMaskedAVContext", ast.unparse(native))

    def test_native_ref2va_call_receives_this_shots_audio_images_and_frame_grid(self):
        captured = {}
        class Guard:
            def __enter__(self):
                return None
            def __exit__(self, *_):
                return False
        class Encode:
            @staticmethod
            def execute(*args, **kwargs):
                captured.update(args=args, kwargs=kwargs)
                return "conditioning", "empty-joint-latent"
        def node(method, value):
            return lambda: SimpleNamespace(**{method: lambda *_args: (value,)})
        native = object.__new__(worker.NativeMontage)
        native.request = {"encoder": "audited-encoder", "model": "audited-model", "width": 608, "height": 352, "steps": 20}
        native.torch = SimpleNamespace(no_grad=Guard)
        native.nodes = SimpleNamespace(CLIPLoader=node("load_clip", "clip"), UNETLoader=node("load_unet", "model"))
        native.memory = SimpleNamespace(unload_all_models=lambda: None, soft_empty_cache=lambda: None)
        native.encode = Encode
        native.video_vae, native.audio_vae = "audited-video-vae", "audited-audio-vae"
        native.shift = SimpleNamespace(execute=lambda *_: ("shifted",))
        native.noise, native.guider = node("get_noise", "noise"), node("get_guider", "guider")
        native.scheduler, native.sampler_select = node("get_sigmas", "sigmas"), node("get_sampler", "sampler")
        native.sampler = node("sample", "sample")
        # NativeMotion stores node classes and invokes class methods directly.
        for name in ("noise", "guider", "scheduler", "sampler_select", "sampler"):
            setattr(native, name, getattr(native, name)())
        native.tensors = lambda _: {"video": "video-latent", "audio": "discarded-reconstruction"}
        audio = {"waveform": "current-source-segment", "sample_rate": 32000}
        result = native.generate_shot(plan()["shots"][0], audio, ["selected-image", "previous-anchor"], "native-prompt", 42)
        self.assertEqual(result, "video-latent")
        self.assertEqual(captured["args"][4], shot_frames(plan()["shots"][0])["rawFrames"])
        self.assertEqual(captured["kwargs"]["ref_audios"], {"ref_audio_0": audio})
        self.assertEqual(captured["kwargs"]["ref_images"], {"ref_image_0": "selected-image", "ref_image_1": "previous-anchor"})

    def test_previous_frame_follows_authors_count_minus_three_with_bounded_tail(self):
        class Value:
            def astype(self, _):
                return self
            def __truediv__(self, _):
                return self
        class Source:
            streams = SimpleNamespace(video=["video-stream"])
            def __enter__(self):
                return self
            def __exit__(self, *_):
                return False
            def decode(self, _):
                for index in range(7):
                    value = Value()
                    value.index = index
                    yield SimpleNamespace(width=608, height=352, to_ndarray=lambda format, value=value: value)
        class Torch:
            @staticmethod
            def from_numpy(value):
                return {None: value.index}
        with patch.dict(sys.modules, {"av": SimpleNamespace(open=lambda _: Source())}):
            self.assertEqual(worker.previous_frame("verified.mp4", Torch, 608, 352), 4)

    def test_video_decode_disables_gradients_during_lazy_iteration_and_cleanup(self):
        for fail in (False, True):
            with self.subTest(decode_failure=fail):
                events, enabled = [], [True]
                class Guard:
                    def __enter__(self):
                        enabled[0] = False
                    def __exit__(self, *_):
                        enabled[0] = True
                class Pixels:
                    def clamp(self, *_):
                        return self
                    def numpy(self):
                        return self
                    def __mul__(self, _):
                        return self
                    def round(self):
                        return self
                    def astype(self, _):
                        return self
                def frames(*_):
                    try:
                        events.append(("decode", enabled[0]))
                        if fail:
                            raise RuntimeError("decoder fixture failure")
                        for _ in range(4):
                            yield Pixels()
                    finally:
                        events.append(("decoder-closed", enabled[0]))
                stream = SimpleNamespace(codec_context=SimpleNamespace(), encode=lambda *_: [])
                class Output:
                    def __enter__(self):
                        return self
                    def __exit__(self, *_):
                        return False
                    def add_stream(self, *_args, **_kwargs):
                        return stream
                    def mux(self, _):
                        pass
                av = SimpleNamespace(open=lambda *_args, **_kwargs: Output(),
                    VideoFrame=SimpleNamespace(from_ndarray=lambda *_args, **_kwargs: SimpleNamespace()))
                native = SimpleNamespace(torch=SimpleNamespace(no_grad=Guard),
                    request={"width": 608, "height": 352}, video_vae="audited-vae",
                    streamer=SimpleNamespace(_generated_frame_generator=frames),
                    memory=SimpleNamespace(soft_empty_cache=lambda: events.append(("cleanup", enabled[0]))))
                with patch.dict(sys.modules, {"av": av, "numpy": SimpleNamespace(uint8="uint8")}):
                    if fail:
                        with self.assertRaisesRegex(RuntimeError, "decoder fixture failure"):
                            worker.encode_shot(native, {"index": 1, "startSeconds": 0, "durationSeconds": .125}, "latent", "fixture.mp4")
                    else:
                        worker.encode_shot(native, {"index": 1, "startSeconds": 0, "durationSeconds": .125}, "latent", "fixture.mp4")
                self.assertEqual(events, [("decode", False), ("decoder-closed", False), ("cleanup", False)])
                self.assertTrue(enabled[0], "The caller's gradient mode must be restored even after decode failure.")


if __name__ == "__main__":
    unittest.main()
