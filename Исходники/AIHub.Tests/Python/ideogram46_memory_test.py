"""The Ideogram profiles' private CUDA budget must not leak into later requests."""
import sys
import unittest
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, call, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
from ideogram46 import sampling_budget
from ideogram46_memory import GIB, _bounded_block, bounded_layers, decode, render_budget


@patch.object(sys, "platform", "win32")
class SamplingBudgetTests(unittest.TestCase):
    def setUp(self):
        self.cuda = Mock()
        self.cuda.get_allocator_backend.return_value = "native"
        self.cuda.get_per_process_memory_fraction.return_value = 1.0
        self.cuda.mem_get_info.return_value = (20, 100)
        self.cuda.memory_reserved.return_value = 75
        self.cuda.device.return_value = nullcontext()

    def test_existing_worker_counts_its_own_reservation(self):
        with sampling_budget(self.cuda, 1, True):
            self.cuda.set_per_process_memory_fraction.assert_called_once_with(.82, 1)
        self.cuda.set_per_process_memory_fraction.assert_called_with(1., 1)
        self.cuda.empty_cache.assert_not_called()

    def test_release_unused_blocks_once_and_restore_even_on_failure(self):
        self.cuda.memory_reserved.return_value = 86
        with self.assertRaises(MemoryError):
            with sampling_budget(self.cuda, 1, True):
                raise MemoryError()
        self.cuda.device.assert_called_once_with(1)
        self.cuda.empty_cache.assert_called_once_with()
        self.assertEqual(self.cuda.set_per_process_memory_fraction.call_args_list, [call(.82, 1), call(1., 1)])

    def test_occupied_device_and_stricter_external_limit(self):
        self.cuda.memory_reserved.return_value = 50
        with sampling_budget(self.cuda, 1, True):
            self.assertAlmostEqual(self.cuda.set_per_process_memory_fraction.call_args.args[0], .64)
        self.cuda.reset_mock()
        self.cuda.get_per_process_memory_fraction.return_value = .5
        with sampling_budget(self.cuda, 1, True):
            self.cuda.set_per_process_memory_fraction.assert_not_called()

    def test_does_not_change_other_allocators_or_small_requests(self):
        with sampling_budget(self.cuda, 1, False):
            self.assertFalse(self.cuda.mock_calls)
        self.cuda.get_allocator_backend.return_value = "cudaMallocAsync"
        with sampling_budget(self.cuda, 1, True):
            self.cuda.set_per_process_memory_fraction.assert_not_called()


class AutomaticHybridTests(unittest.TestCase):
    def test_driver_free_cache_and_private_limit_are_not_counted_twice(self):
        mm, cuda = Mock(EXTRA_RESERVED_VRAM=400), Mock()
        cuda.mem_get_info.return_value = (4 * GIB, 24 * GIB)
        cuda.memory_reserved.return_value = 18 * GIB
        cuda.get_allocator_backend.return_value = "native"
        cuda.get_device_properties.return_value.total_memory = 24 * GIB
        cuda.get_per_process_memory_fraction.return_value = .75
        with self.assertRaises(MemoryError):
            with render_budget(cuda, mm, 1) as budget:
                self.assertEqual(budget, 18 * GIB)
                self.assertEqual(mm.EXTRA_RESERVED_VRAM, 4 * GIB + 400)
                raise MemoryError()
        self.assertEqual(mm.EXTRA_RESERVED_VRAM, 400)
        cuda.mem_get_info.return_value = (GIB, 24 * GIB)
        cuda.memory_reserved.return_value = 4 * GIB
        with render_budget(cuda, mm, 1) as budget:
            self.assertEqual(budget, 5 * GIB)
            self.assertEqual(mm.EXTRA_RESERVED_VRAM, 400)

    def test_non_native_allocator_keeps_existing_reserve(self):
        mm, cuda = Mock(EXTRA_RESERVED_VRAM=127), Mock()
        cuda.mem_get_info.return_value = (5 * GIB, 8 * GIB)
        cuda.memory_reserved.return_value = GIB
        cuda.get_allocator_backend.return_value = "cudaMallocAsync"
        with render_budget(cuda, mm, 2) as budget:
            self.assertEqual(budget, 6 * GIB)
            self.assertEqual(mm.EXTRA_RESERVED_VRAM, 127)
        cuda.get_per_process_memory_fraction.assert_not_called()

    def test_decoder_only_evicts_partial_model_and_reduces_tile_size_for_low_budget(self):
        events = Mock()
        decode(events.vae, "samples", events.mm, "gpu", 5 * GIB, 3072**2, True)
        self.assertEqual(events.mock_calls, [
            call.mm.free_memory(1e30, "gpu"), call.mm.reset_cast_buffers(),
            call.vae.decode_tiled("samples", tile_x=32, tile_y=32, overlap=8)])
        events.reset_mock()
        decode(events.vae, "samples", events.mm, "gpu", 22 * GIB, 1024**2, False)
        self.assertEqual(events.mock_calls, [call.vae.decode("samples")])

    def test_low_memory_overrides_never_leak_to_the_next_request(self):
        class Layer:
            def forward(self):
                return "normal"
        model = Mock()
        layers = model.model.diffusion_model.layers = [Layer(), Layer()]
        layers[1].forward = lambda: "existing"
        original = [layer.forward for layer in layers]
        with self.assertRaises(MemoryError):
            with bounded_layers(model, 5 * GIB, 4096**2):
                self.assertTrue(all(layer.forward not in original for layer in layers))
                raise MemoryError()
        with bounded_layers(model, 5 * GIB, 1024**2):
            self.assertEqual(original, [layer.forward for layer in layers])
            self.assertNotIn("forward", vars(layers[0]))

    def test_sliced_attention_keeps_all_keys_and_values_and_the_last_partial_slice(self):
        try:
            import torch
        except ModuleNotFoundError:
            self.skipTest("Run with the local Ideogram Python runtime for the CPU attention test")

        # A tiny two-head CPU layer. Make the residual observable and the FFN
        # contribution zero. Compare against one full attention operation.
        identity = torch.nn.Identity()
        attn = SimpleNamespace(num_heads=2, head_dim=4, o=identity, comfy_attention=None)
        layer = SimpleNamespace(attention=attn, adaln_modulation=identity, attention_norm2=identity,
                                feed_forward=identity, ffn_norm1=identity, ffn_norm2=identity)
        x = torch.linspace(-1., 1., 2 * 11 * 8).reshape(2, 11, 8)
        original = x.clone()
        modulation = torch.zeros(2, 1, 32)
        modulation[..., 8:16] = 1.

        def project(layer, rows, scale, frequencies):
            q = rows.unflatten(-1, (2, 4))
            return q, q.flip(-1), q.square()

        def attention(q, k, v, heads, mask, **options):
            self.assertEqual((k.size(2), v.size(2)), (11, 11))
            return torch.nn.functional.scaled_dot_product_attention(q, k, v, mask).transpose(1, 2).flatten(2)

        api = SimpleNamespace(AttentionTensorContainer=identity, optimized_attention_masked=attention)
        mask = torch.ones(11, 11, dtype=torch.bool).tril()
        with torch.no_grad(), patch.dict(sys.modules, {"comfy.ldm.modules.attention": api}), \
                patch("ideogram46_memory._project", side_effect=project):
            for m in (None, mask, mask[5:6]):
                q, k, v = (t.transpose(1, 2) for t in project(layer, x, None, None))
                expected = x + modulation[..., 8:16].tanh() * attention(q, k, v, 2, m)
                actual = _bounded_block(layer, 4, x, m, x, modulation, {})
                torch.testing.assert_close(actual, expected)
                torch.testing.assert_close(x, original, rtol=0, atol=0)


if __name__ == "__main__":
    unittest.main()
