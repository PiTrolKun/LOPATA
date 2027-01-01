"""First-pass SOL retry eligibility. No CUDA, weights or torch installation required."""
import os
from pathlib import Path
import sys
from types import SimpleNamespace as NS
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_sparse as sparse
import song_clip_deno_ultra_memory as policy


class Grid:
    device, ndim, dtype, shape = "cuda:1", 2, "bf16", (50304, 5376)

    def __len__(self):
        return self.shape[0]


class FirstSolRetryTests(unittest.TestCase):
    def setUp(self):
        self.free = 8 * sparse.GIB
        self.allocated = 2 * sparse.GIB
        self.events = []
        self.calls = []
        self.failure = MemoryError("CUDA out of memory")
        cuda = NS(get_device_properties=lambda dev: NS(total_memory=8 * sparse.GIB),
                  memory_allocated=lambda dev: self.allocated, memory_reserved=lambda dev: 4 * sparse.GIB,
                  max_memory_allocated=lambda dev: 6 * sparse.GIB, mem_get_info=lambda dev: (0, 8 * sparse.GIB),
                  OutOfMemoryError=MemoryError)
        torch = NS(cuda=cuda, is_grad_enabled=lambda: False, device=lambda d: d, float16="fp16", bfloat16="bf16")
        memory = NS(get_free_memory=lambda dev: self.free if dev == "cpu" else 7 * sparse.GIB)
        self.worker = NS(device="cuda:1", request={}, torch=torch, memory=memory)
        self.ck = NS(sol_attn_chunked=self.kernel)
        self.model = NS(DiTBlock=NS(forward=self.block))

    def block(self, *args):
        return self.ck.sol_attn_chunked(lambda: iter(()), 50304, 56, None, None)

    def kernel(self, chunks, n, heads, *args, **kwargs):
        self.calls.append(heads)
        raise self.failure

    def grouped(self, kernel, chunks, n, rotation, norms, torch, options, size):
        return kernel(chunks, n, size)

    def execute(self, retry=False, target="", index=1, on_entry=None):
        def emit(kind, **fields):
            self.events.append((kind, fields))

        modules = {"comfy.ldm.minimax": NS(model=self.model), "comfy_kitchen": self.ck}
        with (patch.dict(os.environ, LOPATA_H3_RETRY_ROWS="1" if retry else "0", LOPATA_H3_RETRY_SOL=target),
              patch.dict(sys.modules, modules), patch.object(sparse, "grouped", self.grouped),
              policy.first_pass_sol(self.worker, {"index": index}, 2048 if retry else 4096, emit)):
            if on_entry:
                on_entry()
            self.model.DiTBlock.forward(NS(attn=NS(out_proj=None)), Grid(), None, None, None,
                                       {"block_index": 0}, object())

    def oom(self, *args, **kwargs):
        with self.assertRaises(MemoryError) as error:
            self.execute(*args, **kwargs)
        self.assertIs(error.exception, self.failure)
        self.assertEqual(self.block, self.model.DiTBlock.forward)
        self.assertEqual(self.kernel, self.ck.sol_attn_chunked)
        self.assertEqual("ultra-oom", self.events[-1][0])
        return self.events[-1][1]

    def test_only_56_and_28_can_shrink_and_only_once(self):
        for used, expected in ((2, 56), (4, 28), (6, 14)):
            with self.subTest(heads=expected):
                self.allocated = used * sparse.GIB
                first = self.oom()
                self.assertEqual(expected, first["solHeadsPerGroup"])
                self.assertEqual(expected != 14, first["retryPossible"])
                if expected == 14:
                    self.assertIsNone(first["retryHeadsPerGroup"])
                    self.assertEqual("minimum-group", first["retryBlocker"])
                else:
                    self.assertEqual(14, first["retryHeadsPerGroup"])
                    second = self.oom(True, "1:50304")
                    self.assertEqual(14, self.calls[-1])
                    self.assertFalse(second["retryPossible"])
                    self.assertEqual("already-retried", second["retryBlocker"])

    def test_host_pressure_disables_retry_even_when_native_sol_fails(self):
        self.free = sparse.host_required(50304) - 1
        first = self.oom()
        self.assertEqual(56, first["solHeadsPerGroup"])
        self.assertFalse(first["retryPossible"])
        self.assertEqual("host-pressure", first["retryBlocker"])
        self.assertEqual(first["hostRequired"] - 1, first["hostFree"])
        self.free += 1
        self.assertTrue(self.oom()["retryPossible"])

    def test_host_pressure_after_restart_stops_before_same_kernel(self):
        for at_start in (True, False):
            with self.subTest(at_start=at_start):
                self.free = 0 if at_start else 8 * sparse.GIB
                with self.assertRaisesRegex(RuntimeError, "SolRetryUnavailable"):
                    self.execute(True, "1:50304", on_entry=lambda: setattr(self, "free", 0))
                self.assertEqual([], self.calls)
                self.assertEqual("ultra-sol-blocked", self.events[-1][0])
                self.assertEqual("host-pressure", self.events[-1][1]["retryBlocker"])
                self.assertEqual(self.block, self.model.DiTBlock.forward)

    def test_no_sol_guard_on_different_scene_or_unrelated_mlp_failure(self):
        self.free = 0
        self.oom(True, "2:50304", index=1)
        self.oom(True)
        self.assertEqual([56, 56], self.calls)

    def test_missing_memory_query_cannot_replace_the_original_failure(self):
        def broken(*args):
            raise RuntimeError("CUDA query unavailable")
        self.worker.torch.cuda.mem_get_info = broken
        failed = self.oom()
        self.assertIsNone(failed["free"])
        self.worker.memory.get_free_memory = broken
        self.assertEqual("host-unavailable", sparse.retry_policy(self.worker, Grid(), 56, False)["retryBlocker"])


if __name__ == "__main__":
    unittest.main()
