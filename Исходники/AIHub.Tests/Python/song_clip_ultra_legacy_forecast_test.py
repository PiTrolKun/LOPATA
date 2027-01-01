"""CPU regression for both MiniMax H3 block APIs. No model files or downloads."""
import os
from pathlib import Path
import sys
from types import SimpleNamespace as NS
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
try:
    import torch as t
    import song_clip_ultra3_forecast as pred
except ImportError:
    t = None


def _mod_gate(x, gate, other, segments):
    return x.add_(other)


class Inline:
    blocks = range(50)

    def _forward(self, x, timestep, context, transformer_options):
        opts = transformer_options
        layout = NS(signature=x.shape, segments=[(0, 3, "audio"), (3, len(x), "video")])
        patches = opts["patches_replace"]["dit"]

        def native(data):
            for _ in range(2):
                _mod_gate(x, None, t.ones_like(x), None)
            return {"img": x}

        for i in self.blocks:
            opts["block_index"] = i
            data = dict(img=x, layout=layout, mod_segments=[(0, 3, 0), (3, len(x), 3)],
                        t_emb=context, transformer_options=opts)
            x = patches["double_block", i](data, {"original_block": native})["img"]
        return x


class Separate:
    def _run_blocks(self, x, emb, segments, layout, opts):
        for _ in range(100):
            _mod_gate(x, None, t.ones_like(x), None)
        return x


def setup(net):
    worker = NS(device="cpu", model=NS(model=NS(diffusion_model=net)),
                request={"modelFolders": {"diffusion_models": "."}, "model": "unused"})
    basis = (t.ones(2, 3, 100, 8), t.zeros(10, 3), [True] * 100, t.zeros(2, 10, 8), {})
    return worker, basis


@unittest.skipIf(t is None, "requires CPU torch")
class InlineTests(unittest.TestCase):
    def run_grid(self, net, call):
        worker, basis = setup(net)
        original = net._forward
        seen = []
        stats = {}

        def existing(data, callbacks):
            seen.append(worker.ultra_evaluation)
            return callbacks["original_block"](data)

        replacements = {"dit": {("double_block", 17): existing}}
        opts = {"patches_replace": replacements}
        with patch.object(pred, "get_basis", return_value=basis), patch.object(pred, "adjust", return_value=None), \
                pred.predict(worker, None, t.linspace(1., .04, 11), stats):
            for step in range(1, 11):
                outputs = call(opts, 4 if step < 8 else 8)
                self.assertIs(opts["patches_replace"], replacements)
                for out in outputs:
                    self.assertTrue(t.equal(out, t.full_like(out, 100)), (step, out))
        self.assertEqual(net._forward, original)
        self.assertEqual([6, 7, 9], stats["actual"])
        self.assertEqual([1, 2, 3, 4, 5, 8, 10], stats["full"])
        self.assertEqual(stats["full"], seen)
        self.assertEqual([1, 8], stats["resets"])

    def test_existing_callbacks_and_skip_plan(self):
        net = Inline()
        self.run_grid(net, lambda opts, n: [net._forward(t.zeros((n, 8)), None, t.zeros((2, 8)), opts)])
        self.assertNotIn("_forward", vars(net))

    def test_incomplete_block_interface_fails_before_weight_access(self):
        net = Inline()
        net.blocks = range(49)
        worker, _ = setup(net)
        with patch.object(pred, "get_basis") as weights:
            with self.assertRaisesRegex(RuntimeError, "Unsupported MiniMax H3 block interface"), \
                    pred.predict(worker, None, t.linspace(1., .04, 11), {}):
                self.fail("An incomplete model must not enter sampling")
            weights.assert_not_called()
        self.assertNotIn("_forward", vars(net))

    def test_same_tensor_values_with_active_adjustment(self):
        generator = t.Generator().manual_seed(8501)

        def rand(*shape):
            return t.randn(*shape, generator=generator)

        heads = {"norm.weight": rand(8), "adaln_proj.linear.weight": rand(16, 8),
                 "adaln_proj.linear.bias": rand(16), "audio_out.weight": rand(4, 8), "video_out.weight": rand(4, 8)}
        basis = (rand(2, 3, 100, 8).bfloat16(), rand(10, 3), [True] * 100, t.zeros(2, 10, 8), heads)
        sources = [rand(n, 8).bfloat16() for n in [7] * 7 + [11] * 3]
        emb = t.zeros(2, 8)

        def collect(net):
            worker, _ = setup(net)
            stats = {}
            results = []
            with patch.object(pred, "get_basis", return_value=basis), \
                    pred.predict(worker, None, t.linspace(1., .04, 11), stats):
                for source in sources:
                    x = source.clone()
                    if isinstance(net, Inline):
                        out = net._forward(x, None, emb, {})
                    else:
                        layout = NS(signature=x.shape, segments=[(0, 3, "audio"), (3, len(x), "video")])
                        out = net._run_blocks(x, emb, [(0, 3, 0), (3, len(x), 3)], layout, {})
                    results.append(out)
            return stats, results

        expected, outputs = collect(Separate())
        actual, values = collect(Inline())
        self.assertEqual(expected, actual)
        self.assertEqual([6, 7, 9], actual["actual"])
        for left, right in zip(outputs, values, strict=True):
            self.assertTrue(t.isfinite(left).all() and t.equal(left, right))

    def test_exception_restores_gate_options_and_forward(self):
        net = Inline()
        original = _mod_gate
        worker, basis = setup(net)
        fault = RuntimeError("native error")

        def fail(*_):
            raise fault

        patches = {"dit": {("double_block", 19): fail}}
        opts = {"patches_replace": patches}
        with self.assertRaises(RuntimeError) as error, patch.object(pred, "get_basis", return_value=basis), \
                pred.predict(worker, None, t.linspace(1., .04, 11), {}):
            net._forward(t.zeros((8, 8)), None, t.zeros((2, 8)), opts)
        self.assertIs(error.exception, fault)
        self.assertIs(_mod_gate, original)
        self.assertIs(opts["patches_replace"], patches)
        self.assertNotIn("_forward", vars(net))
        self.assertIsNone(worker.ultra_evaluation)

    @unittest.skipUnless(os.environ.get("LOPATA_COMFY_CPU_SOURCE"), "optional local Comfy integration")
    def test_installed_comfy_with_small_synthetic_tensors(self):
        # Exercise the installed forward, actual layout, 100 gates, block replacement,
        # prefetch and unpacking. The projections and weights are tiny test doubles.
        sys.path.insert(0, os.environ["LOPATA_COMFY_CPU_SOURCE"])
        if os.environ.get("LOPATA_COMFY_CPU_LIBRARIES"):
            sys.path.insert(1, os.environ["LOPATA_COMFY_CPU_LIBRARIES"])
        from comfy.cli_args import args
        args.cpu = True
        from comfy.ldm.minimax import model
        self.assertTrue(Path(model.__file__).resolve().is_relative_to(Path(os.environ["LOPATA_COMFY_CPU_SOURCE"]).resolve()))
        print("CPU MiniMax H3:", Path(os.environ["LOPATA_COMFY_CPU_SOURCE"]).name,
              "separate blocks" if hasattr(model.MiniMaxH3Model, "_run_blocks") else "inline blocks")
        net = model.MiniMaxH3Model.__new__(model.MiniMaxH3Model)
        t.nn.Module.__init__(net)
        net.patch_size = (1, 2, 2)
        net.latents_dim = 2
        net.sigma_shift_video = 12.
        net.sigma_shift_audio = 3.
        net.use_adaln_curves = False
        net.time_embedder = lambda vals: t.zeros(len(vals), 8)
        net.rope_freqs = lambda pos, device: t.zeros(len(pos), 8)
        net._embed_and_pack = lambda v, a, c, layout, *rest: t.zeros((layout.seq_len, 8))

        def final(h, emb, video, audio, *rest):
            return h[video[0]:video[1]], h[audio[0]:audio[1]]

        def block(h, emb, segments, rope, **kw):
            for _ in range(2):
                model._mod_gate(h, t.ones(len(emb) * 3, 8), t.ones_like(h), segments)
            return h

        final.pdd_steps = 1
        net.final_layer = final
        net.blocks = [block] * 50

        def run(opts, n):
            values = [t.zeros((1, 2, 1, n, n)), t.zeros((1, 8, 2, 3))]
            payload = {"refs": [{"kind": "image", "latent_h": 4, "latent_w": 4}]}
            result = net(values, t.tensor([500.]), t.zeros((1, 3, 8)), opts, minimax_payload=payload)
            return [-part for part in result]

        self.run_grid(net, run)


if __name__ == "__main__":
    unittest.main()
