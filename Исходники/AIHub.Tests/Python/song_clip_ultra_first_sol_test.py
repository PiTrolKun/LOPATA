"""Regression coverage for forecast buffer lifetimes and native SOL telemetry."""
from pathlib import Path
import sys
from types import SimpleNamespace as NS
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_sparse as sparse

try:
    import torch as t
    import song_clip_ultra3_forecast as pred
except ImportError:
    t = None


def _mod_gate(*args):
    pass


class Net:
    def _run_blocks(self, x, emb, segments, layout, opts):
        for _ in range(100):
            _mod_gate(None, None, x, None)
        return x.add_(1)


@unittest.skipIf(t is None, "requires torch on CPU")
class FirstSolTests(unittest.TestCase):
    def play(self, reset_at_nine=False):
        net = Net()
        w = NS(device="cpu", model=NS(model=NS(diffusion_model=net)),
               request={"modelFolders": {"diffusion_models": "."}, "model": "test"})
        width = 8
        shape = (2, 3, 100, width)
        basis = (t.zeros(shape, dtype=t.bfloat16), t.zeros(10, 3), [False]*100, t.zeros(2, 10, 8), {})
        stats = {}
        x = t.zeros((1031, width), dtype=t.bfloat16)
        emb = t.zeros((2, 8))
        layout = NS(signature="small", segments=[(0, 1026, "video"), (1026, 1031, "audio")])
        segments = [(0, 1026, 0), (1026, 1031, 3)]
        make = t.zeros
        banks = []

        def observe(dims, *args, **kwargs):
            if isinstance(dims, tuple) and len(dims) == 3 and dims[0] == 3:
                banks.append(w.ultra_evaluation)
            return make(dims, *args, **kwargs)

        with patch.object(pred, "get_basis", return_value=basis), patch.object(pred, "adjust", return_value=None), \
                patch.object(t, "zeros", side_effect=observe), pred.predict(w, None, t.linspace(1., .04, 11), stats):
            for step in range(1, 11):
                if step == 8 or reset_at_nine and step == 9:
                    layout.signature = str(step)
                x = net._run_blocks(x, emb, segments, layout, {})
                self.assertEqual(step, w.ultra_evaluation)
                self.assertTrue(t.equal(x, t.full_like(x, step)))
        self.assertIsNone(w.ultra_evaluation)
        self.assertEqual([1, 2, 3, 4, 5, 8], banks[::2])
        self.assertEqual(12, len(banks))
        self.assertEqual([6, 7] if reset_at_nine else [6, 7, 9], stats["actual"])
        self.assertEqual(10, stats["full"][-1])

    def test_exact_outputs_and_no_bank_after_last_prediction(self):
        self.play()

    def test_reset_on_final_prediction_runs_full_without_new_bank(self):
        self.play(True)

    def test_failure_retains_original_oom_and_restores_native_hook(self):
        fault = t.cuda.OutOfMemoryError("insufficient memory")

        def kernel(*args, **kwargs):
            raise fault

        module = NS(sol_attn_chunked=kernel)
        log = []
        with patch.dict(sys.modules, {"comfy_kitchen": module}):
            with self.assertRaises(t.cuda.OutOfMemoryError) as error:
                with sparse.dispatch(NS(torch=t), None, 513, None, None, record=lambda *a: log.append(a)):
                    module.sol_attn_chunked(lambda: iter(()), 513, 56, None, None)
            self.assertIs(fault, error.exception)
            self.assertIs(kernel, module.sol_attn_chunked)
            self.assertEqual([("ultra-sol", 56), ("ultra-oom", 56, fault)], log)


if __name__ == "__main__":
    unittest.main()
