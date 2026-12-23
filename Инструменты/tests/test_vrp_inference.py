"""Full H3 repair worker. Run tensor cases in the managed video runtime."""
from pathlib import Path
import sys
from types import SimpleNamespace as NS
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).parents[2] / 'Исходники/AIHub/Tools/VideoRepair'))
import repair_memory as mem

try:
    import torch
except ImportError:
    torch = None


class RepairMemory(unittest.TestCase):
    def test_device_sizes_and_headroom(self):
        def limit(gib, reserve=2):
            return mem.row_limit(gib * 1024**3, reserve, 28672)
        values = [limit(size) for size in (4, 8, 12, 16, 24, 32, 48, 96, 192)]
        self.assertEqual(values, sorted(values))
        self.assertTrue(all(1024 <= n <= 32768 and n % 1024 == 0 for n in values))
        self.assertLess(limit(12), limit(16))
        self.assertLess(limit(16), limit(24))
        self.assertEqual(limit(24), 8192)
        self.assertLess(limit(24, 8), limit(24))
        self.assertEqual(limit(6, 8), 1024)
        self.assertLess(limit(24), limit(48))

    def test_decision_accounts_for_current_headroom_and_larger_sequences(self):
        gib = 1024**3
        enough = mem.fits_whole
        self.assertTrue(enough(39237, 28672, 24*gib, 16*gib, 2))
        self.assertFalse(enough(39237, 28672, 24*gib, 12*gib, 2))
        self.assertFalse(enough(39237, 28672, 24*gib, 16*gib, 4))
        self.assertFalse(enough(39237, 28672, 16*gib, 16*gib, 2))
        self.assertFalse(enough(70585, 28672, 24*gib, 22*gib, 2))
        self.assertTrue(enough(70585, 28672, 48*gib, 36*gib, 2))

    def test_lite_and_cpu_do_not_require_the_full_model(self):
        for lite, device in [(True, 'cuda'), (False, 'cpu')]:
            with mem.bounded_activations(NS(lite=lite), NS(get_torch_device=lambda: NS(type=device))):
                pass

    def test_restores_all_attributes_on_interruption(self):
        class Layer:
            def forward(self, x):
                return x

        mlp = Layer()
        mlp.fc1 = NS(out_features=28672)
        project = lambda x: x
        rotary = lambda *a: a
        attn = NS(qkv_proj=NS(forward=project), out_proj=Layer())
        hooks = []
        def attach(callback):
            hooks.append(callback)
            return NS(remove=lambda: hooks.remove(callback))
        layer = NS(mlp=mlp, attn=attn, register_forward_pre_hook=attach)
        network = NS(blocks=[layer])
        ck = NS(rms_rope_split_half_=rotary)
        events = []
        device = NS(type="xpu", index=2)
        seen = []
        def capacity(selected):
            seen.append(selected)
            return 24 * 1024**3
        usage = []
        def free(selected):
            usage.append(selected)
            return 16 * 1024**3
        memory = NS(get_torch_device=lambda: device, get_total_memory=capacity, get_free_memory=free)
        native = NS(lite=False, model=NS(model=NS(diffusion_model=network)),
                    memory_mode="classic", settings={"VramReserveGb": 2},
                    emit=lambda name, **values: events.append((name, values)))
        with patch.dict(sys.modules, {"comfy": NS(quant_ops=NS(ck=ck))}):
            with self.assertRaises(InterruptedError):
                with mem.bounded_activations(native, memory):
                    self.assertEqual(len(hooks), 1)
                    self.assertIs(attn.qkv_proj.forward, project)
                    def run(rows):
                        hooks[0](layer, (NS(ndim=2, shape=(rows, 5376)),))
                    run(39237)
                    run(39237)
                    self.assertIs(attn.qkv_proj.forward, project)
                    self.assertIs(ck.rms_rope_split_half_, rotary)
                    run(70585)
                    run(70585)
                    self.assertIsNot(ck.rms_rope_split_half_, rotary)
                    self.assertIsNot(attn.qkv_proj.forward, project)
                    self.assertIn("forward", vars(mlp))
                    raise InterruptedError()
        self.assertEqual(seen, [device])
        self.assertIs(ck.rms_rope_split_half_, rotary)
        self.assertIs(attn.qkv_proj.forward, project)
        self.assertNotIn("forward", vars(mlp))
        self.assertNotIn("forward", vars(attn.out_proj))
        self.assertFalse(hooks)
        self.assertEqual(usage, [device, device])
        self.assertEqual(events, [
            ("memory", {"loader": "classic", "repair_rows": 39237}),
            ("memory", {"loader": "classic", "repair_rows": 8192})])


@unittest.skipIf(torch is None, "requires managed video runtime")
class RowOperations(unittest.TestCase):
    def test_projection_preserves_short_tail_and_dtype(self):
        calls = []
        def lift(x):
            calls.append(len(x))
            return torch.cat((x, x.square()), dim=-1)
        for length in (0, 4, 5, 6, 10, 11):
            x = torch.arange(length * 8, dtype=torch.bfloat16).reshape(length, 8)[:, ::2]
            expected = lift(x)
            calls.clear()
            y = mem._project(lift, 5)(x)
            self.assertTrue(torch.equal(y, expected))
            self.assertEqual(y.dtype, x.dtype)
            self.assertLessEqual(max(calls), 5)
            self.assertEqual(sum(calls), length)

    def test_rotary_keeps_absolute_positions_and_mutates_only_qk(self):
        original = torch.arange(11 * 3 * 2 * 4).view(1, 11, 3, 2, 4)
        full = original.clone()
        sliced = original.clone()
        freqs = torch.arange(11).reshape(1, 11, 1, 1, 1, 1)
        def rotate(q, k, f, scale, *, offset):
            bias = f[..., 0, 0] * scale + offset
            return q.add_(bias), k.sub_(bias)
        for target, func in ((full, rotate), (sliced, mem._rotate(rotate, 4))):
            q, k, v = target.unbind(2)
            result = func(q, k, freqs, 3, offset=4)
            self.assertIs(result[0], q)
            self.assertIs(result[1], k)
            self.assertTrue(torch.equal(v, original[:, :, 2]))
        self.assertTrue(torch.equal(sliced, full))


try:
    import numpy as np
    import repair_expression as expr
except ImportError:
    expr = None


@unittest.skipIf(expr is None, "requires managed video runtime")
class ExpressionCoordinates(unittest.TestCase):
    def setUp(self):
        self.mask = np.zeros((90, 150), dtype=np.uint8)
        self.mask[3:64, 18:127] = 255
        self.image = np.repeat(self.mask[..., None], 3, axis=2)
        self.points = np.zeros((478, 2), dtype=np.float32)
        self.points[expr._UPPER] = [[40, 35], [55, 37], [70, 37], [85, 35],
                                    [63, 39], [62, 44], [61, 50]]

    def test_inverse_turn_in_non_square_mask(self):
        for turn in (0, 1, -1, 2):
            with self.subTest(turn=turn):
                loc = np.argwhere(np.rot90(self.mask, turn) > 0)[:, ::-1].copy()
                refs = expr._unrotate(loc.astype(np.float32), turn, *self.mask.shape)
                x, y = refs.astype(int).T
                self.assertEqual(len(set(zip(x, y))), np.count_nonzero(self.mask))
                self.assertTrue(np.all(self.mask[y, x] == 255))

    def test_upside_down_detection_restores_points_before_registration(self):
        source = self.image.copy()
        expected = np.float32((149, 89)) - self.points
        visits = []
        def detect(_, image, area):
            self.assertTrue(np.array_equal(image[:, :, 0], area))
            visits.append(area.copy())
            if np.array_equal(area, np.rot90(self.mask, 2)):
                return expected
        with patch.object(expr, '_detect', detect):
            pair = expr._match(None, source, self.mask, lambda: self.image)
        self.assertEqual(len(visits), 3)
        a, b, pose, turn = pair
        self.assertEqual(turn, 2)
        self.assertTrue(np.array_equal(a, self.points))
        self.assertTrue(np.array_equal(a, b))
        np.testing.assert_allclose(pose, [1., 0., 0., 0.], atol=1e-6)
        self.assertTrue(np.array_equal(source, self.image))

    def test_do_not_retry_an_ambiguous_or_incompatible_pair(self):
        for responses in ([expr._AMBIGUOUS], [self.points, expr._AMBIGUOUS],
                          [self.points, self.points + 80], [None] * 4):
            with patch.object(expr, '_detect', side_effect=responses) as detect:
                self.assertIsNone(expr._match(None, self.image, self.mask, lambda: self.image))
                self.assertEqual(detect.call_count, len(responses))

    def test_direct_match_avoids_rotations(self):
        with patch.object(expr, '_detect', return_value=self.points) as detect:
            self.assertEqual(expr._match(None, self.image, self.mask, lambda: self.image)[3], 0)
            self.assertEqual(detect.call_count, 2)

    def test_ambiguous_mask_rejected_by_real_selection(self):
        class Detector:
            def detect(inner, image):
                face = [NS(x=x/150, y=y/90) for x, y in self.points]
                return NS(face_landmarks=[face, face])
        stub = NS(Image=lambda **kw: kw, ImageFormat=NS(SRGB=1))
        with patch.dict(sys.modules, {"mediapipe": stub}):
            self.assertIs(expr._detect(Detector(), self.image, self.mask), expr._AMBIGUOUS)
            self.assertIsNone(expr._detect(Detector(), self.image, self.mask * 0))


if __name__ == "__main__":
    unittest.main()
