"""Run with python -B -I -S. No torch, models, GPU, or external test runner."""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, call, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "Исходники" / "AIHub" / "Tools"))
import deno_motion as quality


class Interrupted(BaseException):
    """ComfyUI's InterruptProcessingException is a BaseException."""


class Pair:
    is_nested = True

    def __init__(self, streams):
        self.streams = streams

    def unbind(self):
        return self.streams

    def cpu(self):
        return self


def latent(label, shape=(36, 64)):
    video = Mock(shape=(1, 24, 37, *shape), ndim=5)
    video.detach.return_value.cpu.return_value.float.return_value.numpy.return_value = label
    return dict(samples=Pair((video, SimpleNamespace(shape=(1, 8, 24, 200)))), metadata=label)


class Quality(unittest.TestCase):
    def setUp(self):
        self.folder = Path(self.enterContext(TemporaryDirectory()))
        self.clock = 0.
        self.enterContext(patch.object(quality, "monotonic", lambda: self.clock))
        self.emit = Mock()
        self.sparse = SimpleNamespace(dense_reason=lambda *args: None)
        self.preview = SimpleNamespace(prepare_callback=Mock(return_value=Mock()))
        self.dit = SimpleNamespace(pad_to_patch_size=lambda img, patch, mode: mode)
        self.signal = Mock()
        self.signal.observe.return_value = self.signal.improved.return_value = True
        self.enterContext(patch.dict(sys.modules, {
            "comfy": SimpleNamespace(utils=SimpleNamespace(unpack_latents=lambda x, shapes: x.streams)),
            "comfy.utils": Mock(), "comfy.ldm": SimpleNamespace(common_dit=self.dit),
            "comfy.nested_tensor": SimpleNamespace(NestedTensor=Pair),
            "comfy_extras.nodes_sparse_attention": SimpleNamespace(SparseAttnPatch=self.sparse),
            "latent_preview": self.preview,
            "deno_motion_signal": SimpleNamespace(MotionSignal=lambda: self.signal),
        }))
        self.hooks = self.snapshot()
        self.cpu, self.gpu = 17, 29
        cuda = SimpleNamespace(get_rng_state=lambda device: self.gpu,
                               set_rng_state=lambda value, device: setattr(self, "gpu", value))
        torch = SimpleNamespace(get_rng_state=lambda: self.cpu, cuda=cuda,
                                set_rng_state=lambda value: setattr(self, "cpu", value))
        self.worker = SimpleNamespace(device="cuda:1", torch=torch, sparse=True, sparse_calls=0, emit=self.emit)
        self.base = latent("original")
        self.trial = latent("trial")
        self.runs = []

    def snapshot(self):
        return self.sparse.dense_reason, self.preview.prepare_callback, self.dit.pad_to_patch_size

    def tearDown(self):
        self.assertEqual(self.snapshot(), self.hooks)

    def shot(self, *, config=None, key=1, **options):
        flags = {"motion": True} if config is None else config
        return quality.ShotQuality(self.worker, flags, self.emit, self.folder, key,
                                   **{"accelerated": True, "turbo": False, **options})

    def render(self, guard, *, error=None, seconds=5, trial_seconds=5, sol=True, last=True):
        self.clock += 60
        model = SimpleNamespace(model=SimpleNamespace(process_latent_out=lambda x: x))

        def run():
            dense = self.sparse.dense_reason({}, 20000, 0) is not None
            self.runs.append((dense, self.cpu, self.gpu))
            self.cpu, self.gpu = (90, 91) if dense else (48, 49)
            self.worker.sparse_calls += int(sol and not dense)
            self.clock += trial_seconds if dense else seconds
            if dense and error:
                raise error
            callback = self.preview.prepare_callback(model, 3)
            for i in range(3):
                x0 = latent(f"step-{i}")["samples"]
                x0.is_nested = i != 0
                callback(i, x0, None, 3)
            return self.trial if dense else self.base

        return guard.sample(run, latent("input"), last=last)

    def test_profiles(self):
        landscape = [(12, 512, 288), (3, 1024, 576)]
        portrait = [(20, 512, 288), (5, 768, 448), (5, 1024, 576)]
        larger = self.shot(config={"background": True})
        self.assertEqual(larger.profiles(landscape), [(12, 768, 432), (3, 1536, 864)])
        self.assertEqual(larger.profiles(portrait), [(20, 768, 432), (5, 1024, 576), (5, 1536, 864)])
        light = self.shot(config={"lightDetail": True}, performer=True)
        self.assertEqual(light.profiles(portrait), [*portrait[:2], (5, 1152, 640)])
        self.assertEqual(self.shot(config={"lightDetail": True}).profiles(landscape), landscape)
        for opts in (dict(turbo=True), dict(accelerated=False)):
            self.assertEqual(self.shot(config={"background": True}, **opts).profiles(landscape), landscape)
        with self.assertRaises(ValueError):
            self.shot(config={"background": True, "lightDetail": True}, performer=True)

    def test_route_protection(self):
        for opts in (dict(accelerated=False), dict(protected=True), dict(performer=True),
                     dict(config={"motion": True, "denseFinish": True})):
            self.assertIsNone(self.shot(**opts).signal)
        cfg = dict(width=2160, height=3840, torch="SOL", motion=True)
        self.worker.request = dict(job=self.folder, deno=cfg)
        shot = dict(index=2, performerVisible=False)
        self.assertIsNotNone(quality.ShotQuality.song(self.worker, shot, False, self.emit).signal)
        self.assertIsNone(quality.ShotQuality.song(self.worker, shot, False, self.emit, has_images=True).signal)
        shot["referenceIndices"] = [1]
        self.assertIsNone(quality.ShotQuality.song(self.worker, shot, False, self.emit).signal)
        cfg.update(width=1080, height=1920)
        with self.assertRaises(ValueError):
            quality.ShotQuality.song(self.worker, shot, False, self.emit)
        self.worker.request = dict(Output=self.folder / "result", Deno={"motion": True}, Items=[{}])
        for item, parent in (({"Prompt": "Поёт девушка"}, None), ({"Images": ["x"]}, None), ({}, "take")):
            self.assertIsNone(quality.ShotQuality.workshop(self.worker, dict(item, Id="1"), parent).signal)

    def test_edge_and_forced_dense_are_scoped(self):
        guard = self.shot(config={"denseFinish": True, "background": True})
        for shape in ((27, 48), (48, 27)):
            source = latent("before", shape)

            def initial():
                pad = self.dit.pad_to_patch_size
                video = source["samples"].unbind()[0]
                self.assertEqual(pad(video, (1, 2, 2)), "replicate")
                self.assertEqual(pad(video, (1, 2, 2), "reflect"), "reflect")
                self.assertEqual(pad(video, (2, 2, 2)), "circular")
                self.assertIsNone(self.sparse.dense_reason())
                return source

            self.assertIs(guard.sample(initial, source, last=False), source)
            self.assertEqual(self.snapshot(), self.hooks)
        self.assertIs(self.render(guard), self.trial)
        self.assertEqual(self.runs, [(True, 17, 29)])

    def test_success_only_replaces_video_and_preserves_rng(self):
        result = self.render(self.shot())
        self.assertEqual(self.runs, [(False, 17, 29), (True, 17, 29)])
        self.assertEqual((self.cpu, self.gpu), (48, 49))
        video, audio = result["samples"].unbind()
        self.assertIs(video, self.trial["samples"].unbind()[0])
        self.assertIs(audio, self.base["samples"].unbind()[1])
        self.assertEqual(result["metadata"], "original")
        self.signal.improved.assert_called_once_with("trial")
        self.assertEqual(self.signal.observe.call_args_list, [call("step-0"), call("step-1"), call("original")])
        self.emit.assert_called_with("MotionAccepted", "improved")

    def test_nonfinal_no_sol_or_withdrawn_evidence(self):
        self.assertIs(self.render(self.shot(), last=False), self.base)
        self.assertIs(self.render(self.shot(), sol=False), self.base)
        self.signal.observe.side_effect = [True, True, False]
        self.assertIs(self.render(self.shot()), self.base)
        self.assertEqual(len(self.runs), 3)
        self.signal.improved.assert_not_called()
        self.assertFalse(list(self.folder.iterdir()))

    def test_trial_rejected_and_restart(self):
        self.signal.improved.return_value = False
        self.assertIs(self.render(self.shot()), self.base)
        self.emit.assert_called_with("MotionKept", "no-gain")
        self.assertEqual((self.cpu, self.gpu), (48, 49))
        self.assertIs(self.render(self.shot()), self.base)
        self.emit.assert_called_with("MotionSkipped", "budget-or-resume")
        self.assertEqual(len(self.runs), 3)

    def test_budget_and_quota(self):
        guard = self.shot()
        guard.analysis = 2.
        # 100 seconds of work plus 2 of analysis leaves 18 for this single-shot attempt.
        self.assertIsNone(guard._reserve(102, 19))
        self.assertEqual(guard._reserve(102, 18), 18)
        self.assertIsNone(self.shot(key=2)._reserve(100, 3))

    def test_montage_reservations_carry_across_shots(self):
        # Four equally long shots allow 80 seconds in total, at most 60 in one.
        first = self.shot(count=4)
        self.assertIsNone(first._reserve(100, 61))
        self.assertEqual(first._reserve(100, 60), 60)
        second = self.shot(key=2, count=4)
        self.assertIsNone(second._reserve(100, 21))
        self.assertAlmostEqual(second._reserve(100, 19), 20, places=2)
        self.assertIsNone(self.shot(key=3, count=4)._reserve(100, 1))

    def test_interrupted_ledger_fails_closed(self):
        stamp = self.folder / "deno-motion-other.once"
        for partial in (b"", b"0", b"-1", b"unreadable"):
            stamp.write_bytes(partial)
            self.assertIsNone(self.shot()._reserve(100, 1))
            self.assertEqual(stamp.read_bytes(), partial)

    def test_scoring_error_keeps_original(self):
        self.signal.improved.side_effect = TypeError("invalid candidate")
        with self.assertLogs(level="WARNING"):
            self.assertIs(self.render(self.shot()), self.base)
        self.emit.assert_called_with("MotionKept", "trial-failed")
        self.assertEqual((self.cpu, self.gpu), (48, 49))

    def test_expensive_pass_cannot_start_a_trial(self):
        self.assertIs(self.render(self.shot(), seconds=30), self.base)
        self.emit.assert_called_with("MotionSkipped", "budget-or-resume")
        self.assertFalse(list(self.folder.iterdir()))
        self.assertEqual(len(self.runs), 1)

    def test_workshop_counter_and_safe_reservation_name(self):
        del self.worker.sparse_calls
        self.worker.calls = 0
        self.worker.request = dict(Output=self.folder / "result", Deno={"motion": True}, Items=[{}])
        shot = quality.ShotQuality.workshop(self.worker, {"Id": "../nested", "Prompt": "Road"}, None)
        self.worker.calls += 1
        self.assertEqual(shot._calls(), 1)
        self.assertIsNotNone(shot._reserve(100, 1))
        self.assertEqual(len(list(self.folder.glob("deno-motion-*.once"))), 1)

    def test_resume_uses_take_number_even_if_generated_id_and_seed_change(self):
        self.worker.request = dict(Output=self.folder / "result", Deno={"motion": True}, Items=[{}] * 6)
        first = quality.ShotQuality.workshop(self.worker, {"Id": "a", "Seed": 3}, None)
        second = quality.ShotQuality.workshop(self.worker, {"Id": "b", "Seed": 4}, None)
        self.assertNotEqual(first.token, second.token)
        self.assertIsNotNone(second._reserve(100, 1))
        del self.worker._quality_ordinal
        self.worker.request["Takes"] = [{}]
        retry = quality.ShotQuality.workshop(self.worker, {"Id": "c", "Seed": 5}, None)
        self.assertEqual(second.token, retry.token)
        self.assertIsNone(retry._reserve(100, 1))

    def test_trial_deadline(self):
        self.assertIs(self.render(self.shot(), trial_seconds=25), self.base)
        self.emit.assert_called_with("MotionKept", "time")
        self.assertEqual((self.cpu, self.gpu), (48, 49))
        self.signal.improved.assert_not_called()

    def test_failed_probe_or_trial_keeps_original(self):
        self.signal.observe.side_effect = ValueError("unusable grid")
        with self.assertLogs(level="WARNING"):
            self.assertIs(self.render(self.shot()), self.base)
        self.signal.observe.side_effect = None
        with self.assertLogs(level="WARNING"):
            self.assertIs(self.render(self.shot(), error=RuntimeError("trial")), self.base)
        self.emit.assert_called_with("MotionKept", "trial-failed")
        self.assertEqual((self.cpu, self.gpu), (48, 49))

    def test_cancellation_is_propagated_but_spends_the_slot(self):
        with self.assertRaises(Interrupted):
            self.render(self.shot(), error=Interrupted())
        self.assertEqual(self.snapshot(), self.hooks)
        self.assertEqual((self.cpu, self.gpu), (48, 49))
        self.assertIs(self.render(self.shot()), self.base)
        self.assertEqual(len(self.runs), 3)

    def test_base_error_is_not_an_optional_failure(self):
        with self.assertRaisesRegex(RuntimeError, "baseline"):
            self.shot().sample(Mock(side_effect=RuntimeError("baseline")), self.base, last=True)
        self.assertFalse(list(self.folder.iterdir()))


if __name__ == "__main__":
    unittest.main()
