"""ULTRA memory policy, using tiny inputs. No installed model, GPU or project required."""
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_ultra_memory as policy

try:
    import torch
except ImportError:
    torch = None


class SingleOwner:
    def __init__(self, tensor):
        self.tensor = tensor

    def take(self):
        value, self.tensor = self.tensor, None
        assert value is not None
        return value

    def peek(self):
        return self.tensor


class MemoryTest(unittest.TestCase):
    def test_budget_scales_with_device_without_cutting_time(self):
        gib = 1024 ** 3
        self.assertEqual("native", policy.memory_plan(84000, 24 * gib))
        self.assertEqual("bounded", policy.memory_plan(178863, 24 * gib))
        self.assertEqual("staged", policy.memory_plan(226000, 24 * gib))
        self.assertEqual("native", policy.memory_plan(178863, 48 * gib))
        self.assertEqual("bounded", policy.memory_plan(84000, 12 * gib))
        self.assertEqual("native", policy.memory_plan(84000, 0))

    def test_hooks_have_pass_lifetime_even_on_failure(self):
        seen = []
        def block(*args):
            return args[1]
        model = SimpleNamespace(MLP=SimpleNamespace(forward=None),
                                DiTBlock=SimpleNamespace(forward=block), optimized_attention=None)
        cuda = SimpleNamespace(get_device_properties=lambda _: SimpleNamespace(total_memory=24 * 1024**3),
                               current_stream=lambda _: SimpleNamespace(synchronize=lambda: seen.append("sync")),
                               memory_allocated=lambda _: 1048576, memory_reserved=lambda _: 2097152,
                               max_memory_allocated=lambda _: 3145728)
        worker = SimpleNamespace(torch=SimpleNamespace(cuda=cuda), device="selected",
                                 model=SimpleNamespace(model=SimpleNamespace(
                                     diffusion_model=SimpleNamespace(blocks=range(50)))),
                                 profile="RV91")
        def emit(kind, **event):
            self.assertEqual("deno-block", kind)
            self.assertEqual("sync", seen[-1])
            seen.append(event)
        with patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}):
            with self.assertRaisesRegex(RuntimeError, "break"):
                with policy.refinement(worker, {"index": 2}, emit):
                    for step in (1, 2):
                        for i in range(50):
                            model.DiTBlock.forward(None, range(178863), None, None, None, {"block_index": i})
                    raise RuntimeError("break")
            self.assertIs(block, model.DiTBlock.forward)
            self.assertIsNone(model.MLP.forward)
            self.assertIsNone(model.optimized_attention)
            worker.profile = "SS12"
            with policy.refinement(worker, {"index": 3}, emit):
                self.assertIsNone(model.optimized_attention)
        self.assertEqual([(i, j) for i in (1, 2) for j in range(5, 51, 5)],
                         [(e["step"], e["blocksDone"]) for e in seen[1::2]])
        self.assertEqual(2, seen[-1]["index"])
        self.assertEqual(2, seen[-1]["passIndex"])
        self.assertEqual(2, seen[-1]["reservedMiB"])
        self.assertEqual(3, seen[-1]["workerPeakAllocatedMiB"])
        self.assertGreaterEqual(seen[-1]["passSeconds"], seen[1]["passSeconds"])

    @unittest.skipIf(torch is None, "Torch unavailable")
    def test_row_tail_no_padding_or_omission(self):
        x = torch.arange(85).reshape(17, 5)
        sizes = []
        def forward(module, value):
            sizes.append(len(value))
            return value * 7
        self.assertTrue(torch.equal(x * 7, policy.rowwise(forward, None, x, 8)))
        self.assertEqual([8, 8, 1], sizes)

    @unittest.skipIf(torch is None, "Torch unavailable")
    def test_attention_preserves_all_frames_and_head_order(self):
        torch.manual_seed(7)
        values = torch.randn(1, 19, 3, 56, 8)
        inputs = [values[:, :, i].transpose(1, 2) for i in range(3)]
        def forward(q, k, v, heads, **kw):
            x, y, z = (t.take() for t in (q, k, v))
            self.assertEqual((1, heads, 19, 8), tuple(x.shape))
            a = (x @ y.transpose(-1, -2)).softmax(-1) @ z
            return a.transpose(1, 2).reshape(1, 19, -1)
        def wrap():
            return [SingleOwner(t) for t in inputs]
        expected = forward(*wrap(), 56)
        for host in (None, torch.empty_like(expected)):
            owners = wrap()
            actual = policy.grouped_attention(forward, SingleOwner, owners, 56, {}, host)
            self.assertTrue(all(o.peek() is None for o in owners))
            torch.testing.assert_close(actual, expected)


if __name__ == "__main__":
    unittest.main()
