"""Small independent checks for low-memory H3 projection. No GPU or installed model needed."""
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_projection as projection

try:
    import torch
except ImportError:
    torch = None


class ProjectionTest(unittest.TestCase):
    def test_existing_sdpa_can_stage_the_projection_without_installing_sage(self):
        from contextlib import nullcontext
        from unittest.mock import patch
        import song_clip_deno_ultra_memory as policy
        replacement = object()
        direct = object()
        block = SimpleNamespace(attn=object())
        model = SimpleNamespace(MLP=SimpleNamespace(forward=None),
                                DiTBlock=SimpleNamespace(forward=lambda *args: args[-1]),
                                Attention=SimpleNamespace(forward=direct), optimized_attention=direct)
        cuda = SimpleNamespace(get_device_properties=lambda dev: SimpleNamespace(total_memory=12*policy.GIB),
                               device=lambda dev: nullcontext(), empty_cache=lambda: None,
                               memory_reserved=lambda dev: 5*policy.GIB)
        worker = SimpleNamespace(torch=SimpleNamespace(cuda=cuda), device="cuda:1", request={"vramReserveGb": 4},
                                 profile="legacy", sage_enabled=False,
                                 model=SimpleNamespace(model=SimpleNamespace(
                                     diffusion_model=SimpleNamespace(blocks=[block]))))
        with (patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}),
              patch.object(projection, "workspace", return_value=[1]) as reserve,
              patch.object(projection, "callback", return_value=replacement) as split,
              policy.refinement(worker, {}, None, raised=True)):
            self.assertIsNone(model.DiTBlock.forward(block, range(35552), None, None, None, {"block_index": 0}))
            self.assertIs(model.DiTBlock.forward(block, range(129097), None, None, None, {"block_index": 0}), replacement)
            self.assertIs(model.optimized_attention, direct)
            reserve.assert_called_once()
            split.assert_called_once_with(block.attn, direct, [1], None)

    @unittest.skipIf(torch is None, "needs torch")
    def test_final_video_rows_preserve_scalar_or_per_token_offsets_and_audio(self):
        x = torch.arange(27 * 5376).view(27, -1).to(torch.bfloat16)
        shifts = torch.arange(4).view(4, 1).float()
        class Layer:
            def _modulate(self, x, shift, scale, seg):
                start, stop, index = seg
                return x[start:stop] * scale[index] + shift[index]
        layer = Layer()
        net = SimpleNamespace(final_layer=layer)
        tools = SimpleNamespace(is_grad_enabled=lambda: False, float32=torch.float32,
                                cuda=SimpleNamespace(memory_allocated=lambda dev: 0))
        for index in (2, torch.arange(18) % 4):
            seg = (6, 24, index)
            target = layer._modulate(x, shifts, shifts, seg)
            with projection.limit_output(net, tools, "cuda:2", 0):
                self.assertIn("_modulate", vars(layer))
            self.assertNotIn("_modulate", vars(layer))
            for room in (0, 2 ** 30):
                out = projection.output_rows(layer._modulate, x, shifts, shifts, seg, tools, "cuda:2", room, rows=7)
                self.assertTrue(torch.equal(out, target))
        with self.assertRaises(ArithmeticError), projection.limit_output(net, tools, "cuda:2", 0):
            self.assertTrue(torch.equal(layer._modulate(x, shifts, shifts, (1, 4, 0)), torch.zeros_like(x[1:4])))
            raise ArithmeticError()
        self.assertNotIn("_modulate", vars(layer))

    def test_sage_call_count_is_checked_before_a_staged_block_is_accepted(self):
        from unittest.mock import patch
        counter = SimpleNamespace(sage_calls=5, ss12_sage_groups=[])
        call = projection.callback(None, None, range(7), counter)
        def run(*args):
            counter.sage_calls += 7
            return "full"
        with patch.object(projection, "project", side_effect=run):
            self.assertEqual(call(None), "full")
        self.assertEqual(counter.ss12_sage_groups, [7])
        with patch.object(projection, "project", return_value="partial"):
            with self.assertRaisesRegex(RuntimeError, "SageAttention"):
                call(None)
        self.assertEqual(counter.ss12_sage_groups, [7])

    def test_device_reserve_and_host_room(self):
        gib = projection.GIB
        def use(gpu, reserve, ram=32, tokens=225130, live=4):
            return projection.needs_host(tokens, 2, gpu*gib, reserve*gib, live*gib, ram*gib)
        for size in (8, 12, 16):
            self.assertTrue(use(size, 2))
            self.assertFalse(use(size, 2, ram=9))
        for size in (24, 32, 48, 64):
            self.assertFalse(use(size, 4))
        self.assertTrue(use(24, 8))
        self.assertTrue(use(24, 4, live=9))
        self.assertFalse(use(12, 2, tokens=21000, live=1))
        self.assertFalse(use(0, 0))

    @unittest.skipIf(torch is None, "small PyTorch tensors required")
    def test_exact_projection_with_full_sequence_and_partial_last_row_tile(self):
        for heads, group, length, tile in [(56, 8, 17, 7), (8, 4, 10, 5), (4, 2, 1, 4)]:
            dim, hidden = 3, 5
            width = heads * dim
            rows = torch.arange(length * hidden).view(length, hidden)
            rotation = torch.arange(length).view(length, 1, 1)
            qkv = torch.arange(hidden * 3 * width).view(hidden, 3 * width) % 7
            out = torch.arange(width * hidden).view(width, hidden) % 5
            layer = SimpleNamespace(heads=heads, head_dim=dim, q_norm=None, k_norm=None, comfy_attention=None,
                                    qkv_proj=lambda x: x @ qkv, out_proj=lambda x: x @ out)
            calls = []
            def core(active, x, rope_freqs, transformer_options):
                self.assertEqual(len(x), length)
                self.assertIs(rotation, rope_freqs)
                self.assertIs(transformer_options, layer)
                calls.append(active.heads)
                q, k, v = active.qkv_proj(x).view(length, 3, active.heads, dim).unbind(1)
                result = q + 2*k + 3*v + v.sum(0, keepdim=True) + rope_freqs
                return active.out_proj(result.reshape(length, -1))
            host = rows.new_empty((heads//group, length, 3*group*dim))
            expected = core(layer, rows, rotation, layer)
            for _ in range(2):
                result = projection.project(layer, rows, rotation, layer, core, host, group, tile)
                self.assertTrue(torch.equal(expected, result))
            self.assertEqual([heads] + [group] * (2 * heads//group), calls)

    def test_no_host_allocation_without_space_or_when_layer_has_hooks(self):
        class Attention:
            heads, head_dim = 56, 128
            _forward_hooks, _forward_pre_hooks = {}, {}
        model = SimpleNamespace(Attention=Attention)
        layers = [SimpleNamespace(attn=Attention()) for _ in range(3)]
        network = SimpleNamespace(blocks=layers)
        gib = projection.GIB
        active = "cuda:2"
        allocations = []
        def available(device):
            self.assertEqual("cpu", device)
            return ram
        def allocated(device):
            self.assertEqual(active, device)
            return 4 * gib
        api = SimpleNamespace(device=str, float16=16, bfloat16=17, cuda=SimpleNamespace(memory_allocated=allocated),
                              is_grad_enabled=lambda: training)
        worker = SimpleNamespace(torch=api, memory=SimpleNamespace(get_free_memory=available), device=active)
        class Rows:
            shape, dtype, ndim = (225130, 5376), 17, 2
            def __len__(self): return self.shape[0]
            def element_size(self): return 2
            def new_empty(self, shape, device):
                allocations.append((shape, device))
                return shape
        def attempt():
            return projection.workspace(worker, model, network, Rows(), 16*gib, 2*gib)
        training, ram = True, 32*gib
        self.assertIsNone(attempt())
        training, ram = False, 8*gib
        self.assertIsNone(attempt())
        ram = 32*gib
        layers[-1].attn._forward_hooks = {1: "keep"}
        self.assertIsNone(attempt())
        layers[-1].attn._forward_hooks = {}
        self.assertEqual((7, 225130, 3072), attempt())
        self.assertEqual([((7, 225130, 3072), "cpu")], allocations)


if __name__ == "__main__":
    unittest.main()
