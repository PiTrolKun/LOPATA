"""Small offline SOL checks. No installed model or physical GPU is required."""
from contextlib import contextmanager
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_sparse as sparse

try:
    import torch
except ImportError:
    torch = None


class SparseTest(unittest.TestCase):
    def test_ss12_validates_physical_and_logical_attention_counts(self):
        import song_clip_deno_ultra as ultra

        def simulate(groups, actual, sol=(50, 50, 0), early=0, pieces=None):
            @contextmanager
            def listen(callback):
                network.callback = callback
                yield

            network = SimpleNamespace(register_forward_pre_hook=listen)
            worker = SimpleNamespace(sage_patch=True, sparse_calls=17, sage_calls=11,
                                     model=SimpleNamespace(model=SimpleNamespace(diffusion_model=network)))

            def sample(*args):
                self.assertEqual(args[-1], 8)
                for index, count in enumerate(sol):
                    network.callback(network, ())
                    worker.sparse_calls += count
                    worker.sage_calls += actual if index == 2 else early
                worker.ss12_sage_groups.extend(groups)
                if pieces:
                    worker.ss12_sol_groups = pieces
                return "sample"

            with patch.object(ultra, "sample_deno_pass", sample), patch.object(ultra, "shifted_sigmas"):
                return ultra.refine_speed(worker, None, None, None, None, None, None, {})

        for groups, count in (([], 50), ([3] * 50, 150), ([7] * 50, 350)):
            result, record = simulate(groups, count)
            self.assertEqual((result, record["sage"], record["sageBlocks"]), ("sample", [0, 0, count], [0, 0, 50]))
        _, record = simulate([7] * 50, 350, (100, 200, 0), pieces=([2] * 50, [4] * 50))
        self.assertEqual(record["sparse"], [100, 200, 0])
        self.assertEqual(record["sparseBlocks"], [50, 50, 0])
        for bad in (([2] * 49, [4] * 50), ([3] * 50, [4] * 50), ([2] * 50, [4] * 49)):
            with self.assertRaisesRegex(RuntimeError, "SS12 attention schedule"):
                simulate([], 50, (100, 200, 0), pieces=bad)
        for args in (([], 49), ([3] * 49, 147), ([3] * 50, 149), ([1] * 50, 50),
                     ([57] * 50, 2850), ([], 50, (50, 49, 1)), ([7] * 50, 350, (50, 50, 0), 1)):
            with self.subTest(args=args), self.assertRaisesRegex(RuntimeError, "SS12 attention schedule"):
                simulate(*args)

    def test_device_reserve_and_available_ram_matter(self):
        gb = sparse.GIB
        def plan(card, reserve=4, available=24, ram=32, tokens=226843):
            return sparse.sol_group(tokens, card * gb, reserve * gb, 4 * gb, available * gb, ram * gb)

        for card in (24, 32, 48, 64):
            self.assertIsNone(plan(card))
        self.assertIsNone(plan(16, tokens=63648))
        self.assertEqual(28, plan(16))
        self.assertEqual(14, plan(12))
        self.assertEqual(14, plan(8, 2))
        self.assertEqual(14, plan(24, available=6))
        self.assertIsNone(plan(16, ram=6))
        self.assertIsNone(plan(0))

    def test_same_grid_does_not_inflate_after_cached_memory_becomes_available(self):
        gb = sparse.GIB
        def plan(free, limit=None, ram=20):
            return sparse.sol_group(133784, 24 * gb, 4 * gb, 3 * gb, free * gb, ram * gb, limit)

        first = plan(6)
        self.assertEqual(28, first)
        self.assertIsNone(plan(17))
        self.assertEqual(first, plan(17, first))
        self.assertEqual(14, plan(3, first))
        self.assertEqual(14, plan(17, 14))
        self.assertIsNone(plan(17, first, ram=2))

    def test_sol_choice_is_local_to_this_sequence_and_respects_host_pressure(self):
        from contextlib import nullcontext
        import song_clip_deno_ultra_memory as policy
        gb = sparse.GIB
        decisions, empty = [], []
        module = SimpleNamespace(attn=SimpleNamespace(out_proj=None))
        model = SimpleNamespace(MLP=SimpleNamespace(forward=None),
                                DiTBlock=SimpleNamespace(forward=lambda *args: args[1]),
                                optimized_attention=None)
        cuda = SimpleNamespace(get_device_properties=lambda dev: SimpleNamespace(total_memory=24*gb),
                               device=lambda dev: nullcontext(), empty_cache=lambda: empty.append(True),
                               memory_reserved=lambda dev: 10*gb, memory_allocated=lambda dev: 3*gb)
        torch0 = SimpleNamespace(cuda=cuda, is_grad_enabled=lambda: False, device=lambda d: d,
                                 float16=0, bfloat16=1)
        worker = SimpleNamespace(torch=torch0, device="cuda:2", request={"vramReserveGb": 4},
                                 memory=SimpleNamespace(get_free_memory=lambda dev: (ram if dev=="cpu" else free)*gb),
                                 profile="legacy", sage_enabled=True,
                                 model=SimpleNamespace(model=SimpleNamespace(
                                     diffusion_model=SimpleNamespace(blocks=[module]))))

        class Grid:
            ndim, dtype = 2, 1
            def __len__(self):
                return self.shape[0]
        x = Grid()
        ck = SimpleNamespace(sol_attn_chunked=None)
        def record(_, **fields):
            decisions.append(fields["solHeadsPerGroup"])
        cuda.current_stream = lambda dev: SimpleNamespace(synchronize=lambda: None)
        cuda.max_memory_allocated = cuda.memory_allocated
        with (patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model), "comfy_kitchen": ck}),
              policy.refinement(worker, {"index": 8}, record, raised=True)):
            for tokens, free, ram in [(133784, 6, 20), (133784, 17, 20), (134000, 17, 20),
                                      (134000, 6, 20), (134000, 17, 2)]:
                x.shape = (tokens, 5376)
                model.DiTBlock.forward(module, x, None, None, None, {"block_index": 0}, object())
        self.assertEqual([28, 28, None, 28, None], decisions)
        self.assertEqual([True, True], empty)

        # The same head count can still leave incompatible cached tiles across
        # two long SOL steps. Release once before the FP32 layer and once after.
        empty.clear()
        decisions.clear()
        cuda.memory_reserved = lambda dev: 12618*policy.MIB if len(decisions) == 1 else 8*gb
        with (patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model), "comfy_kitchen": ck}),
              policy.refinement(worker, {"index": 1}, record, raised=True)):
            x.shape, free, ram = (168397, 5376), 8, 24
            model.DiTBlock.forward(module, x, None, None, None, {"block_index": 0}, object())
            self.assertEqual([True], empty)
            free = 17
            model.DiTBlock.forward(module, x, None, None, None, {"block_index": 0}, object())
        self.assertEqual([28, 28], decisions)
        self.assertEqual([True, True], empty)

    def test_restore_even_after_kernel_error_and_do_not_process_other_layouts(self):
        def original(*args, **kwargs):
            raise ArithmeticError("baseline")
        ck = SimpleNamespace(sol_attn_chunked=original)
        with patch.dict(sys.modules, {"comfy_kitchen": ck}):
            with self.assertRaisesRegex(ArithmeticError, "baseline"), sparse.dispatch(None, 28, 17, None):
                ck.sol_attn_chunked(None, 17, 8, None, None)
            self.assertIs(original, ck.sol_attn_chunked)

    @unittest.skipIf(torch is None, "needs torch")
    def test_bootstrap_full_width_and_reuse_of_statistics(self):
        length = 137
        # The leading and trailing blocks use different row counts. Every head
        # and every channel has its own value, including the final position.
        full = torch.arange(length * 3 * 56 * 128).view(length, 3, 56, 128)
        def chunks():
            yield from full.flatten(1).split(64)
        worker = SimpleNamespace(torch=torch, sparse_calls=0)
        rot = torch.empty(0)
        extent = (length + 63) // 64
        sums = torch.arange(56 * 64 * 128, dtype=torch.float32).view(56, 64, 128)
        scale = -sums[:, 0]
        expected = sums[:, :extent].sum(1)
        def original(produce, n, heads, pe, norms, kmean=None, vscale=None, **options):
            self.assertIs(pe, rot)
            self.assertEqual(options, {"tau": 1.3, "sink_q": [0, 3]})
            x = torch.cat(list(produce())).view(n, 3, heads, 128)
            pos = x[0, 0, 0, 0].item() // 128
            span = slice(pos, pos + heads)
            if kmean is None:
                pooled = sums[span, :extent].sum(1)
                self.assertTrue(torch.equal(torch.cat(list(produce())), x.flatten(1)))
            else:
                self.assertTrue(torch.equal(kmean, expected[span]))
                self.assertTrue(torch.equal(vscale, scale[span]))
                pooled = kmean
            worker.sparse_calls += 1
            return x.sum(1).unsqueeze(0), pooled, scale[span]

        ck = SimpleNamespace(sol_attn_chunked=original)
        for size in (14, 28):
            calls = []
            with patch.dict(sys.modules, {"comfy_kitchen": ck}), sparse.dispatch(worker, size, length, calls):
                k = v = None
                for _ in range(2):
                    answer, k, v = ck.sol_attn_chunked(chunks, length, 56, rot, None, kmean=k, vscale=v,
                                                       tau=1.3, sink_q=[0, 3])
                    self.assertTrue(torch.equal(answer[0], full.sum(1)))
                    self.assertTrue(torch.equal(k, expected))
                    self.assertTrue(torch.equal(v, scale))
            self.assertEqual([56 // size] * 2, calls)
            self.assertIs(ck.sol_attn_chunked, original)

    @unittest.skipIf(torch is None, "needs torch")
    def test_missing_native_reduction_rejected(self):
        def kernel(*args, **kwargs):
            return None, None, None
        with self.assertRaisesRegex(RuntimeError, "bootstrap"):
            sparse.grouped(kernel, iter, 20, None, None, torch, {}, 28)

    @unittest.skipIf(torch is None, "needs torch")
    def test_grouped_output_rows_tail_dtype_and_restore(self):
        class Probe(torch.nn.Module):
            in_features = 7168

            def forward(self, x):
                lengths.append(len(x))
                return x[:, :3].to(torch.float64)
        head = Probe()
        x = torch.arange(5 * 7168).view(5, 7168)
        lengths = []
        with self.assertRaisesRegex(ValueError, "cleanup"), sparse.output_tiles(head, len(x), rows=2):
            out = head(x)
            self.assertEqual(torch.float64, out.dtype)
            self.assertTrue(torch.equal(x[:, :3].double(), out))
            self.assertEqual(lengths, [2, 2, 1])
            head(x[:4])
            self.assertEqual(lengths[-1], 4)
            raise ValueError("cleanup")
        self.assertNotIn("forward", vars(head))
        with head.register_forward_pre_hook(lambda *args: None), sparse.output_tiles(head, len(x), rows=2):
            self.assertNotIn("forward", vars(head))
            head(x)
        self.assertEqual(lengths[-1], 5)
        head.forward = lambda y: y
        with sparse.output_tiles(head, len(x), rows=2):
            self.assertIs(head(x), x)
        self.assertIs(head(x), x)

    @unittest.skipIf(torch is None, "needs torch")
    def test_sol_output_only_wraps_the_actual_grouped_kernel(self):
        ck = SimpleNamespace(sol_attn_chunked=lambda *a, **k: 1)
        head = torch.nn.Linear(7168, 1)
        with (patch.dict(sys.modules, {"comfy_kitchen": ck}), patch.object(sparse, "grouped", return_value=2),
              sparse.dispatch(SimpleNamespace(torch=torch), 28, 8193, None, head)):
            self.assertEqual(ck.sol_attn_chunked(iter, 8193, 8, None, None), 1)
            self.assertNotIn("forward", vars(head))
            self.assertEqual(ck.sol_attn_chunked(iter, 8193, 56, None, None), 2)
            self.assertIn("forward", vars(head))
        self.assertNotIn("forward", vars(head))


if __name__ == "__main__":
    unittest.main()
