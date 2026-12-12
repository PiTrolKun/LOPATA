"""Exercise the actual SongClip Turbo worker without ComfyUI, torch or a GPU."""
from contextlib import nullcontext
from itertools import chain, product
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "Исходники" / "AIHub" / "Tools"))
import song_clip_deno_scene_turbo as scenes
from song_clip_deno_turbo import TurboDeno, DenoLipSync, montage


class Grid(tuple):
    """Tiny tensor stand-in. The largest initial gap is between s7 and s8."""
    def __getitem__(self, key):
        if isinstance(key, (list, tuple)):
            return Grid(self[i] for i in key)
        value = super().__getitem__(key)
        return Grid(value) if isinstance(key, slice) else value

    def __sub__(self, other):
        return Grid(a - b for a, b in zip(self, other))

    def argmax(self):
        return SimpleNamespace(item=lambda: self.index(max(self)))

    def __add__(self, other):
        return Grid(a + b for a, b in zip(self, other))

    def __truediv__(self, divisor):
        return Grid(a / divisor for a in self)


class TurboSchedule(unittest.TestCase):
    def setUp(self):
        nodes = SimpleNamespace(
            LTXVSeparateAVLatent=SimpleNamespace(execute=lambda latent: latent),
            LTXVConcatAVLatent=SimpleNamespace(execute=lambda video, audio: ((video, audio),)),
        )
        self.worker = w = Mock()
        w.torch = SimpleNamespace(cuda=SimpleNamespace(device=nullcontext), no_grad=nullcontext,
                                  cat=lambda pieces: Grid(chain.from_iterable(pieces)))
        self.enterContext(patch.dict(sys.modules, {"torch": w.torch, "comfy_extras.nodes_lt": nodes}))
        self.emit = self.enterContext(patch.object(montage, "emit"))
        self.shot = dict(index=13, startSeconds=60, durationSeconds=5)
        self.grid = Grid(1 - (i / 12) ** 2 for i in range(13))
        w.sage_patch = None
        w.sage_calls = w.sparse_calls = 0
        w.nodes.CLIPLoader.return_value.load_clip.return_value = ("encoder",)
        w.nodes.UNETLoader.return_value.load_unet.return_value = ("model",)
        w.shift.execute.return_value = ("shifted",)
        w.noise.get_noise.return_value = (object(),)
        w.guider.get_guider.return_value = (object(),)
        w.scheduler.get_sigmas.return_value = (self.grid,)
        w.sampler_select.get_sampler.return_value = (object(),)
        w.tensors.side_effect = lambda latent: {"video": latent[0]}

    def render(self, steps, vertical=False, primary=False):
        w = self.worker
        w.reset_mock()
        self.emit.reset_mock()
        orient = lambda x, y: (y, x) if vertical else (x, y)
        width, height = orient(1024, 576)
        w.request = dict(width=width, height=height, steps=steps, deno={"primary": primary},
                         model="model", encoder="encoder")
        original, locked = object(), object()
        w.encode.execute.return_value = ("condition", ("first", original))
        scales = []
        samples = []

        def resize(video, model, target, *options):
            self.assertIs(video, samples[-1])
            x, y = target["width"], target["height"]
            scales.append((x, y))
            return ({"samples": SimpleNamespace(shape=(y // 16, x // 16))},)

        def sample(node, noise, guider, sampler, segment, latent, first_pass):
            self.assertIs(latent[1], original if not samples else locked)
            self.assertEqual(first_pass, not samples)
            self.assertIs(noise, w.noise.get_noise.return_value[0])
            samples.append(object())
            return samples[-1], locked

        w.upscaler.MinimaxH3LatentUpscaler3D.execute.side_effect = resize
        lip = Mock(mode="enhanced", step=3)
        lip.sample.side_effect = sample
        with patch.object(DenoLipSync, "for_shot", return_value=lip) as bind:
            result = TurboDeno.generate_shot(w, self.shot, "song", [], "prompt", 609484336)
        self.assertIs(result, samples[-1])
        self.assertTrue(bind.call_args.kwargs["turbo"])
        w.noise.get_noise.assert_called_once_with(609484336)
        w.sampler_select.get_sampler.assert_called_once_with("res_multistep")
        w.scheduler.get_sigmas.assert_called_once_with(w.model, "simple", 12, 1.0)
        self.assertEqual(w.encode.execute.call_args.args[2:4], orient(512, 288))
        self.assertEqual(scales, ([(orient(768, 448))] if steps == 12 else []) + [(width, height)])

        s = self.grid
        first = list(s[:9])
        if primary:
            first.insert(8, (s[7] + s[8]) / 2)
        expected = [first, [s[8], s[10], s[11], s[12]]] if steps == 11 else [
            first, list(s[8:11]), list(s[10:13])]
        self.assertEqual([list(c.args[4]) for c in lip.sample.call_args_list], expected)
        events = [c.kwargs for c in self.emit.call_args_list if c.args == ("deno-pass",)]
        offsets = [0, 8] if steps == 11 else [0, 8, 10]
        self.assertEqual(events, [
            dict(index=13, offset=offset, steps=len(grid) - 1, width=x, height=y)
            for offset, grid, (x, y) in zip(offsets, expected, [orient(512, 288), *scales])])

    def test_schedules(self):
        for steps, vertical, primary in product((11, 12), (False, True), (False, True)):
            with self.subTest(steps=steps, vertical=vertical, primary=primary):
                self.render(steps, vertical, primary)

    def test_invalid_budget_rejected_before_sampling(self):
        for steps in (0, 10, 13, 30):
            with self.subTest(steps=steps), self.assertRaises(ValueError):
                self.render(steps)
            self.worker.nodes.CLIPLoader.assert_not_called()
            self.worker.scheduler.get_sigmas.assert_not_called()

    def test_scene_routing(self):
        self.worker.request = {"deno": {}}
        with patch.object(scenes.AcceleratedDeno, "generate_shot", return_value="sol"), \
                patch.object(TurboDeno, "generate_shot", return_value="turbo"):
            for reason, turbo in (("calm", True), ("motion", False), ("articulation", False),
                                  ("uncertain", False), ("manual", False), ("manual", True)):
                self.shot["sceneAcceleration"] = dict(reason=reason, turbo=turbo)
                result = scenes.SceneTurboDeno.generate_shot(self.worker, self.shot, "song", [], "prompt", 9)
                self.assertEqual(result, "turbo" if turbo else "sol")


if __name__ == "__main__":
    unittest.main()
