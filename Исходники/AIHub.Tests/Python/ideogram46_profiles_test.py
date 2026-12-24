"""Ideogram worker contracts. No downloads, model execution or GPU."""
import importlib
import io
import json
import os
import sys
import tempfile
import unittest
from contextlib import nullcontext
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, call, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import ideogram46 as worker


REALISM = "ideogram46-realism"


def weights():
    shapes = {"attention.o": (4608, 4608), "attention.qkv": (13824, 4608),
              "feed_forward.w1": (12288, 4608), "feed_forward.w2": (4608, 12288),
              "feed_forward.w3": (12288, 4608), "adaln_modulation": (18432, 512)}
    base, adapter = {}, {}
    for layer in range(34):
        for module, (rows, cols) in shapes.items():
            prefix = f"diffusion_model.layers.{layer}.{module}."
            base[prefix + "weight"] = SimpleNamespace(shape=(rows, cols))
            adapter[prefix + "lokr_w1"] = SimpleNamespace(shape=(4, 4))
            adapter[prefix + "lokr_w2"] = SimpleNamespace(shape=(rows // 4, cols // 4))
            adapter[prefix + "alpha"] = SimpleNamespace(shape=())
    return base, adapter


class AdapterTests(unittest.TestCase):
    def test_require_every_pair_and_scalar_and_match_base(self):
        base, adapter = weights()
        self.assertEqual(worker.adapter_targets(adapter, base), set(base))
        for key in [k for k in adapter if ".33.attention.qkv." in k]:
            with self.subTest(key=key):
                missing = adapter.copy()
                missing.pop(key)
                with self.assertRaises(ValueError):
                    worker.adapter_targets(missing, base)
                with self.assertRaises(ValueError):
                    worker.adapter_targets(adapter | {key: SimpleNamespace(shape=(1, 2))}, base)
        with self.assertRaises(ValueError):
            worker.adapter_targets(dict(adapter, unexpected=None), base)

    def test_adapter_is_mandatory_even_before_warmup(self):
        for path, strength in [(None, 1.), ("adapter", 0.)]:
            with self.assertRaises(ValueError):
                worker.serve(dict(modelId=REALISM, accelerator=path, strength=strength), io.StringIO())

    def test_retired_profiles_are_rejected_before_imports(self):
        for model in ("ideogram46-dmd2", "ideogram46-fusion", "ideogram46-distill4", "ideogram46-dev",
                      "ideogram46-distill", "ideogram46-turbotime"):
            with self.subTest(model=model), self.assertRaises(ValueError):
                worker.serve(dict(modelId=model, accelerator="adapter", strength=1.), io.StringIO())


@unittest.skipUnless(os.name == "nt", "Win32 MAX_PATH")
class WorkerPaths(unittest.TestCase):
    def test_real_file_at_each_boundary(self):
        with tempfile.TemporaryDirectory() as temp:
            for length in (220, 259, 260, 317):
                root = Path(temp, "Мои модели", "я" * 75)
                name = "адаптер.safetensors"
                folder = root / ("а" * (length - len(str(root / name)) - 1))
                path = str(folder / name)
                self.assertEqual(len(path), length)
                extended = Path("\\\\?\\" + path)
                extended.parent.mkdir(parents=True, exist_ok=True)
                try:
                    extended.write_bytes(b"test")
                    actual = worker.worker_path(path)
                    self.assertEqual(actual, path if length < 260 else str(extended))
                    self.assertEqual(Path(actual).read_bytes(), b"test")
                finally:
                    extended.unlink(missing_ok=True)
                    extended.parent.rmdir()

    def test_late_import_and_explicit_source(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(sys, "path", sys.path.copy()):
            folder = Path(temp, "Среда для Comfy", "я" * 115, "а" * 100)
            module = "ideogram_test_import"
            source = folder / (module + ".py")
            self.assertGreater(len(str(source)), 260)
            root = Path(worker.worker_path(str(folder), import_root=True))
            root.mkdir(parents=True)
            sys.path.insert(0, str(root))
            try:
                (root / source.name).write_text("value = 46", encoding="utf-8")
                with patch.object(sys, "dont_write_bytecode", True):
                    self.assertEqual(importlib.import_module(module).value, 46)
                    spec = importlib.util.spec_from_file_location(module, worker.worker_path(str(source)))
                    loaded = importlib.util.module_from_spec(spec)
                    spec.loader.exec_module(loaded)
                    self.assertEqual(loaded.value, 46)
            finally:
                sys.modules.pop(module, None)
                sys.path_importer_cache.pop(str(root), None)
                (root / source.name).unlink(missing_ok=True)
                root.rmdir()


class WorkerProtocol(unittest.TestCase):
    def run_profile(self, *, incomplete=False, invalid_request=None, references=None, broken_image=False):
        steps, strength = 12, 1.
        base, adapter = weights()
        config = dict(modelId=REALISM, steps=steps, strength=strength, model="base", accelerator="adapter",
                      text="text", vae="vae", comfy="comfy", libraries="libraries", device="cuda:1")
        request = dict(prompt="Белый кот", width=4096, height=4096, seed=7, progress=True,
                       reportPlacement=True, output="out.png")
        if references is not None:
            request["references"] = references
        if invalid_request is not None:
            request.update(invalid_request)
        second = dict(request, width=1024, height=1024, prompt="Green eyes", references=[])
        channel = io.StringIO()
        comfy, torch, scheduler = Mock(), Mock(), Mock()
        modules = {"comfy": comfy, "torch": torch, "PIL": Mock(), "node_helpers": Mock(),
                   "comfy_extras.nodes_ideogram4": scheduler}
        for name in ("options", "model_management", "sd", "utils", "sample", "samplers"):
            modules["comfy." + name] = getattr(comfy, name)
        torch.no_grad.return_value = lambda draw: draw
        torch.cuda.OutOfMemoryError = MemoryError
        torch.cuda.mem_get_info.return_value = (4 * 1024**3, 24 * 1024**3)
        torch.cuda.memory_reserved.return_value = 18 * 1024**3
        torch.cuda.get_allocator_backend.return_value = "native"
        torch.cuda.get_per_process_memory_fraction.return_value = 0.82
        torch.cuda.get_device_properties.return_value.total_memory = 24 * 1024**3
        mm = comfy.model_management
        mm.EXTRA_RESERVED_VRAM = 700 * 1024**2
        mm.get_torch_device.return_value.type = "cuda"
        mm.get_total_memory.return_value = 24 * 1024**3
        sd = comfy.sd
        model = sd.load_diffusion_model.return_value
        model.model.state_dict.return_value = base
        patched = Mock(patches=set(base))
        patched.model_size.return_value = 9 * 1024**3
        patched.loaded_size.side_effect = [5 * 1024**3, 9 * 1024**3]
        if incomplete:
            patched.patches.pop()
        sd.load_lora_for_models.return_value = patched, None
        comfy.utils.load_torch_file.side_effect = [adapter, {}]
        clip = sd.load_clip.return_value
        vae = sd.VAE.return_value
        for side, decode in ((4096, vae.decode_tiled), (1024, vae.decode)):
            image = Mock()
            image.float().cpu().mul(255).round().clamp(0, 255).byte().shape = (side, side, 3)
            decode.return_value = [image]

        def sample(*args, callback, **kwargs):
            for index in range(steps):
                callback(index, None, None, steps)

        comfy.sample.sample_custom.side_effect = sample
        latents = [SimpleNamespace(shape=(1, 128, 64, 64)) for _ in references or ()]
        with (patch.dict(sys.modules, modules), patch.object(sys, "path", sys.path.copy()), patch.object(sys, "argv"),
              patch.object(worker, "reference_latents", return_value=latents) as encode,
              patch.object(sys, "stdin", [json.dumps(request), json.dumps(second)]),
              patch.object(worker, "sampling_budget", return_value=nullcontext()) as budget):
            if incomplete:
                with self.assertRaisesRegex(RuntimeError, "Incomplete"):
                    worker.serve(config, channel)
                self.assertEqual(channel.getvalue(), "")
                mm.load_models_gpu.assert_not_called()
                return
            if invalid_request is not None:
                with self.assertRaisesRegex(ValueError, "Unsupported Ideogram request"):
                    worker.serve(config, channel)
                self.assertEqual(channel.getvalue().splitlines(), ["ok"])
                clip.tokenize.assert_not_called()
                comfy.sample.sample_custom.assert_not_called()
                return
            if broken_image:
                encode.side_effect = worker.ReferenceDecodeError()
                worker.serve(config, channel)
                self.assertEqual(channel.getvalue().splitlines()[:3], ["ok", "reference_error", "step 0"])
                self.assertTrue(channel.getvalue().endswith("ok hybrid\n"))
                comfy.sample.sample_custom.assert_called_once()
                modules["node_helpers"].conditioning_set_values.assert_not_called()
                return
            worker.serve(config, channel)
        self.assertEqual(len(patched.patches), 204)
        sd.load_lora_for_models.assert_called_once_with(model, None, adapter, strength, 0)
        mm.load_models_gpu.assert_called_once_with([patched, clip.patcher], memory_required=4 * 1024**3)
        self.assertEqual(clip.tokenize.call_args_list, [call(request["prompt"]), call(second["prompt"])])
        text = clip.encode_from_tokens_scheduled.return_value
        add = modules["node_helpers"].conditioning_set_values
        first_call, second_call = comfy.sample.sample_custom.call_args_list
        if references:
            encode.assert_called_once_with(references, vae)
            add.assert_called_once_with(text, {"reference_latents": latents}, append=True)
            self.assertEqual(first_call.args[5:7], (add.return_value, add.return_value))
        else:
            encode.assert_not_called()
            add.assert_not_called()
            self.assertEqual(first_call.args[5:7], (text, text))
        self.assertEqual(second_call.args[5:7], (text, text))
        self.assertEqual([c.args[0] for c in scheduler.ideogram4_sigmas.call_args_list], [steps, steps])
        self.assertEqual([c.args[2] for c in budget.call_args_list], [True, False])
        vae.decode_tiled.assert_called_once_with(None, tile_x=64, tile_y=64, overlap=16)
        vae.decode.assert_called_once_with(None)
        mm.free_memory.assert_called_once_with(1e30, mm.get_torch_device.return_value)
        mm.reset_cast_buffers.assert_called_once_with()
        self.assertEqual(mm.EXTRA_RESERVED_VRAM, 700 * 1024**2)
        replies = [f"step {i}" for i in range(steps + 1)]
        self.assertEqual(channel.getvalue().splitlines(), ["ok", *replies, "ok hybrid", *replies, "ok vram"])

    def test_direct_prompt_warm_reuse_progress_and_memory_policy(self):
        self.run_profile()

    def test_partial_application_never_signals_ready(self):
        self.run_profile(incomplete=True)

    def test_images_reach_sampler_only_on_referenced_turn(self):
        for paths in (["first.png"], ["first.png", "second.png"]):
            with self.subTest(paths=paths):
                self.run_profile(references=paths)

    def test_bad_image_does_not_close_worker_or_render_prompt_without_attachment(self):
        self.run_profile(references=["bad.png"], broken_image=True)

    def test_retired_request_or_malformed_images_rejected_before_encoding(self):
        for request in ({"modelId": "ideogram46-fusion"}, {"references": [" "]},
                        {"references": ["first", "second", "third"]}, {"references": "invalid"},
                        {"references": [None]}, {"references": None}):
            with self.subTest(request=request):
                self.run_profile(invalid_request=request)


if __name__ == "__main__":
    unittest.main()
