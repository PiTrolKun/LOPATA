"""ULTRA revision 1. No GPU, models, network or user projects required."""

from contextlib import ExitStack, contextmanager, nullcontext
from copy import deepcopy
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "AIHub" / "Tools"))
import song_clip_deno_ultra as ultra
from song_clip_deno_ultra_mask import correction_mask, local_resize

try:
    import torch
except ImportError:
    torch = None


def request(profile="SS12", vertical=False, scale=2):
    w, h = (1152, 2048) if vertical else (2048, 1152)
    a, b = (1080, 1920) if vertical else (1920, 1080)
    return dict(ultraProfile=profile, ultraRevision=1, width=w, height=h, steps=11,
                outputWidth=a, outputHeight=b, pins={"lopata-ultra-profile": profile},
                deno=dict(torch="overlay", width=a * scale, height=b * scale))


@unittest.skipUnless(os.name == "nt", "Win32 MAX_PATH")
class UltraComponentPaths(unittest.TestCase):
    def test_boundary_validation_and_loader_use_the_same_files(self):
        with tempfile.TemporaryDirectory() as temp:
            for length in (259, 260, 317):
                for key, name in (("ultraFl2va", ultra.FL_NAME), ("ultraAdapter", ultra.ADAPTER_NAME)):
                    root = Path(temp, "Мои модели " + str(length))
                    folder = root / ("ш" * (length - len(str(root / name)) - 1))
                    path = str(folder / name)
                    self.assertEqual(len(path), length)
                    file = Path("\\\\?\\" + path)
                    file.parent.mkdir(parents=True, exist_ok=True)
                    try:
                        payload = request("RV91C" if key == "ultraFl2va" else "RG91")
                        if key == "ultraAdapter":
                            base = Path(temp, ultra.FL_NAME)
                            base.touch()
                            payload["ultraFl2va"] = str(base)
                        payload[key] = path
                        saved = deepcopy(payload)
                        with self.assertRaisesRegex(FileNotFoundError, key):
                            ultra.validate_ultra(payload)
                        file.write_bytes(b"test")
                        for verify in (False, True):
                            with patch.object(ultra.montage, "run") as run:
                                ultra.run_ultra_montage(payload, "request.json", verify_only=verify)
                                passed = run.call_args.args[0][key]
                                self.assertEqual(passed, path if length < 260 else str(file))
                                self.assertEqual(Path(passed).read_bytes(), b"test")
                                self.assertEqual(payload, saved)
                    finally:
                        file.unlink(missing_ok=True)
                        file.parent.rmdir()

    def test_ss12_shared_weights_and_kj_child_can_exceed_limit(self):
        folder = "C:\\Мои модели\\" + "а" * 224
        data = dict(request(), model="m", encoder="e", videoVae="v", audioVae="a",
                    modelFolders={"latent_upscale_models": folder})
        data["deno"]["kjNodes"] = folder
        saved = deepcopy(data)
        converted = ultra._runtime_request(data)
        for path in (converted["modelFolders"]["latent_upscale_models"], converted["deno"]["kjNodes"]):
            self.assertEqual(path, "\\\\?\\" + folder)
        self.assertEqual(data, saved)
        self.assertEqual(ultra._runtime_request(converted), converted)

    def test_unc_utf16_and_traversal(self):
        unc = "\\\\server\\share\\" + "п" * 134 + "\\" + "а" * 120
        self.assertEqual(ultra._component_path(unc), "\\\\?\\UNC\\" + unc[2:])
        path = "C:\\" + "а" * 127 + "\\" + "б" * 127 + "\U0001f3b5"
        self.assertEqual(len(path), 259)
        self.assertEqual(ultra._component_path(path), "\\\\?\\" + path)
        for invalid in ("C:relative", "relative", path + "\\..\\file"):
            with self.assertRaises(ValueError):
                ultra._component_path(invalid)

    def test_long_weight_inside_junction_is_rejected(self):
        import _winapi
        with tempfile.TemporaryDirectory() as temp:
            true_root = Path(temp, "weights")
            true_root.mkdir()
            (true_root / ultra.FL_NAME).touch()
            # The junction itself must be beyond MAX_PATH to exercise the parent checks.
            parent = Path(temp, "а" * 122, "б" * 122)
            junction = parent / "подмена"
            extended = Path("\\\\?\\" + str(junction))
            extended.parent.mkdir(parents=True)
            try:
                _winapi.CreateJunction(str(true_root), str(extended))
                try:
                    self.assertGreater(len(str(junction)), 260)
                    self.assertTrue((extended / ultra.FL_NAME).is_file())
                    with self.assertRaisesRegex(ValueError, "reparse"):
                        ultra.validate_ultra(dict(request("RV91C"), ultraFl2va=str(junction / ultra.FL_NAME)))
                finally:
                    extended.rmdir()
            finally:
                extended.parent.rmdir()


class UltraContract(unittest.TestCase):
    def test_sizes_and_model_routes(self):
        with tempfile.TemporaryDirectory() as temp:
            names = [Path(temp, filename) for filename in (ultra.FL_NAME, ultra.ADAPTER_NAME)]
            for file in names:
                file.touch()
            for profile in ultra.PROFILES:
                for vertical, scale in ((False, 1), (False, 2), (True, 1), (True, 2)):
                    payload = request(profile, vertical, scale)
                    with self.subTest(profile=profile, vertical=vertical, scale=scale):
                        if profile != "SS12":
                            with self.assertRaises(ValueError):
                                ultra.validate_ultra(payload)
                            payload["ultraFl2va"] = str(names[0])
                        if profile in ("RG91", "RV91"):
                            with self.assertRaises(ValueError):
                                ultra.validate_ultra(payload)
                            payload["ultraAdapter"] = str(names[1])
                        self.assertEqual(ultra.validate_ultra(payload), profile)
                        if profile in ("SS12", "RV91C"):
                            payload["ultraAdapter"] = str(names[1])
                            with self.assertRaises(ValueError):
                                ultra.validate_ultra(payload)

    def test_never_mix_legacy_or_unknown_options(self):
        for fields in ({"ultraProfile": "SS13"}, {"ultraRevision": True}, {"ultraRevision": 0},
                       {"steps": 12}, {"width": 1024}, {"outputHeight": 1920},
                       {"pins": {"lopata-ultra-profile": "RV91C"}}):
            with self.assertRaises(ValueError):
                ultra.validate_ultra(dict(request(), **fields))
        for option in ultra.LEGACY_SETTINGS:
            payload = request()
            payload["deno"][option] = True
            with self.assertRaises(ValueError):
                ultra.validate_ultra(payload)

    def test_measurement_grid(self):
        plan = ultra.montage.shot_frames(dict(index=1, startSeconds=0, durationSeconds=4.375))
        self.assertEqual((plan["outputFrames"], plan["rawFrames"]), (105, 107))

    def test_ss12_requires_the_compiled_sage_kernel_before_loading_weights(self):
        worker = ultra.UltraDeno.__new__(ultra.UltraDeno)
        worker.profile, worker.device, worker.sage_calls = "SS12", "cuda:0", 0
        worker.torch = SimpleNamespace(__version__="2.10.0+cu130", __file__=__file__, cuda=SimpleNamespace())
        config = dict(libraries=["sage"], torch=str(Path(__file__).parent), kjNodes="nodes")
        for arch in ((7, 5), (10, 0), (12, 0)):
            worker.torch.cuda.get_device_capability = lambda device: arch
            with self.assertRaisesRegex(RuntimeError, ultra.SAGE_REQUIRED):
                worker.prepare_attention(config)
        worker.torch.cuda.get_device_capability = lambda device: (8, 9)
        with self.assertRaisesRegex(RuntimeError, ultra.SAGE_REQUIRED):
            worker.prepare_attention(dict(config, libraries=[]))
        worker.sage_patch = None
        with self.assertRaisesRegex(RuntimeError, ultra.SAGE_REQUIRED):
            ultra.refine_speed(worker, None, None, None, None, None, None, None)

        def sage(qk_quant_gran):
            self.assertEqual(qk_quant_gran, "per_warp")
            return "sage"

        def dense(model, kernel, compile_model):
            self.assertEqual(kernel, ultra.SAGE_KERNEL)
            return [getattr(library, kernel)()]

        def sparse(model, *args, **kwargs):
            return ["SOL+" + model]

        for arch in ((8, 9), (9, 0)):
            worker.torch.cuda.get_device_capability = lambda device: arch
            library = SimpleNamespace(**{ultra.SAGE_KERNEL: sage})
            ck = SimpleNamespace(sol_attn_is_available=lambda _: True, sol_attn=sparse, sol_attn_chunked=sparse)
            node = SimpleNamespace(PathchSageAttentionKJ=lambda: SimpleNamespace(patch=dense))
            compiled = SimpleNamespace(SM80_ENABLED=False)
            nodes = SimpleNamespace(BlockSparseAttention=SimpleNamespace(execute=sparse))
            modules = {"sageattention": library, "sageattention.core": compiled, "comfy_kitchen": ck,
                       "comfy_extras.nodes_sparse_attention": nodes}
            with patch.dict(sys.modules, modules), patch.object(sys, "path", sys.path.copy()), \
                    patch.object(ultra.montage, "load_module", return_value=node), patch.object(ultra.montage, "emit"):
                with self.assertRaisesRegex(RuntimeError, ultra.SAGE_REQUIRED):
                    worker.prepare_attention(config)
                compiled.SM80_ENABLED = True
                self.assertEqual(worker.prepare_attention(config).patch("model", ultra.SAGE_KERNEL, False), ["SOL+sage"])
                worker.torch.cuda.get_device_capability = lambda device: (12, 0)
                worker.shift = SimpleNamespace(execute=lambda *_: ["model"])
                for worker.profile in ("RG91", "RV91C", "RV91"):
                    self.assertIsNone(worker.prepare_attention(config))
                worker.profile = "SS12"
        self.assertEqual(worker.sage_calls, 2)

    def test_profile_receipt_preview_and_timing(self):
        class Probe:
            model_load_seconds = 1.25

            def generate_shot(self):
                return "video"

        m = ultra.montage
        renderer = m.NativeMontage
        original = m.reference_receipt

        def run(payload, source, verify_only):
            facts = m.reference_receipt(payload)
            if not verify_only:
                self.assertEqual(m.NativeMontage().generate_shot(), "video")
                self.assertEqual(m.assemble(), "clip")
                m.reference_receipt(payload)  # Final input check must not replace the first receipt.
            return facts

        with patch.object(m, "run", run), patch.object(m, "assemble", return_value="clip"), \
                patch.object(ultra.time, "monotonic", side_effect=[1., 3., 9., 10., 11.]):
            fields = ultra.run_ultra_montage(request(), "source", worker=Probe)
            self.assertEqual(fields, dict(ultraProfile="SS12", ultraRevision=1, ultraSetupSeconds=2.,
                                          ultraSceneSeconds=6., ultraAssemblySeconds=1., ultraModelLoadSeconds=1.25))
            self.assertEqual(ultra.run_ultra_montage(request(), "source", verify_only=True),
                             dict(ultraProfile="SS12", ultraRevision=1))
        self.assertIs(m.NativeMontage, renderer)
        self.assertIs(m.reference_receipt, original)

    def test_motion_prompt_bound_before_hashing_and_read_only_verification(self):
        q = request()
        shots = [dict(index=1, performerVisible=True, prompt="She quickly raises her arms."),
                 dict(index=2, performerVisible=False, prompt="An empty road.")]
        q["montagePlan"] = {"shots": shots}
        q["pins"].update({"lopata-ultra-motion": "1", "lopata-ultra-actions": "hands,standard"})
        original = "detailed_description:\nOne shot.\n\noverall_soundscape:\nKeep the song."
        m = ultra.montage
        before = m.compose_prompt

        def run(payload, source, verify_only):
            compose = lambda shot: m.compose_prompt(None, q["montagePlan"], shot, [], {}, preserve_legacy_text_rules=False)
            text = compose(shots[0])
            self.assertIn("One shot. Keep the fast tempo", text)
            self.assertTrue(text.endswith("no trailing blur.\n\noverall_soundscape:\nKeep the song."))
            self.assertEqual(ultra.hand_focus(text, shots[0]), text)
            self.assertEqual(compose(shots[1]), original)
            return m.reference_receipt(payload)

        for verify in (True, False):
            with patch.object(m, "run", run), patch.object(m, "compose_prompt", return_value=original) as compose:
                facts = ultra.run_ultra_montage(q, "source", verify_only=verify)
                self.assertEqual(facts["ultraMotion"], ["hands", "standard"])
                self.assertIs(m.compose_prompt, compose)
        self.assertIs(m.compose_prompt, before)
        ru = ultra.hand_focus(original, dict(performerVisible=True, prompt="Она быстро машет рукой."))
        self.assertIn("Кисти и предплечья", ru)

    def test_reject_cross_profile_or_partial_policy(self):
        for profile, choice in (("SS12", "hands"), ("SS12", "calm"), ("RV91C", "hands"),
                                ("RV91C", "motion,calm"), ("RG91", "motion"), ("RV91", "standard")):
            q = request(profile)
            q["montagePlan"] = dict(shots=[dict(index=1, performerVisible=False)])
            q["pins"].update({"lopata-ultra-motion": "1", "lopata-ultra-actions": choice})
            with self.assertRaises(ValueError):
                ultra.motion_actions(q)

    def test_adapter_layout(self):
        state = {}
        for layer in range(52):
            for name, rank in ultra.fl.RANKS.items():
                stem = f"module.{layer}.{name}"
                state[stem + ".alpha"] = rank
                state[stem + ".lora_A.weight"] = SimpleNamespace(shape=(rank, 1))
                state[stem + ".lora_B.weight"] = SimpleNamespace(shape=(1, rank))
        self.assertEqual(len(ultra.fl.adapter_targets(state)), 208)
        state["module.0.qkv_proj.alpha"] = 128
        with self.assertRaises(RuntimeError):
            ultra.fl.adapter_targets(state)

    def test_ss12_grid(self):
        class Segment(list):
            new_tensor = list

            def tolist(self):
                return list(self)

        result = ultra.shifted_sigmas(Segment([.8575096726417542, .7063800096511841, .5239084959030151, 0.]))
        self.assertEqual([round(x, 6) for x in result], [.878370, .742727, .569063, 0.])


@unittest.skipIf(torch is None, "CPU tensors require the local Torch runtime")
class TensorChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        threads = torch.get_num_threads()
        torch.set_num_threads(2)
        cls.addClassCleanup(torch.set_num_threads, threads)

    def test_skip_nonlocal_but_refuse_invalid_mask(self):
        alpha, stats = correction_mask(torch, torch.full((1, 24, 7, 72, 128), 2.))
        self.assertIsNone(alpha)
        self.assertEqual(stats["candidateTouched"], stats["voxels"])
        self.assertEqual(stats["touched"], 0)
        self.assertEqual(stats["skipped"], "non_local")
        for bad in (float("nan"), float("inf")):
            with self.assertRaises(RuntimeError):
                correction_mask(torch, torch.full((1, 24, 7, 72, 128), bad))

    def test_all_passes_with_substitute_models(self):
        for profile in ultra.PROFILES:
            for vertical in (False, True):
                with self.subTest(profile=profile, vertical=vertical):
                    self.exercise_profile(profile, vertical)

    def test_motion_subdivides_only_after_lip_lock(self):
        initial = torch.tensor([1., .98, .93, .90, .85, .79, .70, .52, .33])
        for lock in (0, 3, 5):
            grid = ultra.motion_grid(initial, lock)
            self.assertEqual(len(grid), 13)
            self.assertTrue(torch.equal(grid[:lock + 1], initial[:lock + 1]))
            self.assertTrue(torch.isin(initial, grid).all().item())
            self.assertEqual(grid[-1], initial[-1])

    def test_motion_with_substitute_models(self):
        for action in ("motion", "uncertain", "articulation", "calm"):
            self.exercise_profile("RV91C", False, action)
        self.exercise_profile("RV91C", True, "motion")
        self.exercise_profile("SS12", False, "hands")
        self.exercise_profile("SS12", True, "standard")

    def test_v61_non_local_keeps_all_three_refinement_steps(self):
        for profile in ("RV91C", "RV91"):
            with self.subTest(profile=profile):
                self.exercise_profile(profile, False, non_local=True)

    def exercise_profile(self, profile, vertical, action=None, *, non_local=False):
        cfg = request(profile, vertical)
        cfg.update(model="ref", encoder="encoder")
        scene = dict(index=1, durationSeconds=4.375, startSeconds=0, performerVisible=True)
        if action:
            cfg["montagePlan"] = dict(shots=[scene])
            cfg["pins"].update({"lopata-ultra-motion": "1", "lopata-ultra-actions": action})
        worker = ultra.UltraDeno.__new__(ultra.UltraDeno)
        worker.profile, worker.request = profile, cfg
        worker.device = "cpu"
        worker.sage_calls = worker.sparse_calls = 0
        worker.video_vae = worker.audio_vae = None
        worker.model_load_seconds = 0.
        worker.release_sampling = lambda: None
        worker.torch = SimpleNamespace(cuda=SimpleNamespace(current_device=lambda: 0, synchronize=lambda *_: None),
                                       random=SimpleNamespace(fork_rng=lambda **_: nullcontext()),
                                       isfinite=torch.isfinite, nn=torch.nn)
        calls, latent_shapes, resize = [], [], []
        targets = {str(i) for i in range(208)} if profile in ("RG91", "RV91") else set()
        observed = set()
        counts = dict(kitchen=0, forward=0)
        audio = torch.ones(1)

        class Network(torch.nn.Module):
            def forward(self):
                pass

        def encode(clip, prompt, width, height, raw, *args, **kwargs):
            self.assertEqual(prompt, "test")
            self.assertEqual((width * 4, height * 4, raw), (cfg["width"], cfg["height"], 107))
            self.assertEqual(len(kwargs["ref_images"]), 3)
            self.assertIs(kwargs["ref_audios"]["ref_audio_0"], audio)
            video = torch.zeros(1, 24, 7, height // 16, width // 16)
            return "ref", {"samples": (video, audio)}

        class Resizer:
            def forward(self, sample, scale, size, chunk):
                resize.append((scale, size))
                return torch.full((1, 24, *size), 1.9 if non_local else 0.)

        def upscale(video, filename, goal, *options):
            size = 7, goal["height"] // 16, goal["width"] // 16
            return [{"samples": Resizer().forward(video["samples"], 4., size, True)}]

        def sample(noise, guider, sampler, grid, latent):
            self.assertEqual(noise, 54)
            self.assertIs(latent["samples"][1], audio)
            calls.append((guider, sampler.sampler_function.__name__, grid.tolist()))
            latent_shapes.append(latent["samples"][0].shape[-2:])
            for i in range(len(grid) - 1):
                worker.model.model.diffusion_model()
                if guider == "fl":
                    observed.update(targets)
                    counts["kitchen"] += 50
                elif len(grid) == 4 and i < 2:
                    worker.sparse_calls += 50
                else:
                    worker.sage_calls += 50
            return None, latent

        net = SimpleNamespace(model=SimpleNamespace(diffusion_model=Network()))
        worker.nodes = SimpleNamespace(CLIPLoader=lambda: SimpleNamespace(load_clip=lambda *_: ["clip"]),
                                       UNETLoader=lambda: SimpleNamespace(load_unet=lambda *_: [net]))
        worker.encode = SimpleNamespace(execute=encode)
        worker.shift = SimpleNamespace(execute=lambda base, *_: [base])
        worker.noise = SimpleNamespace(get_noise=lambda seed: [seed])
        worker.guider = SimpleNamespace(get_guider=lambda model, condition: [condition])
        worker.sage_patch = SimpleNamespace(patch=lambda base, *_: [base])
        worker.sampler_select = SimpleNamespace(get_sampler=lambda name: [
            SimpleNamespace(sampler_function=SimpleNamespace(__name__="sample_" + name))])
        sigmas = torch.tensor([1.] * 8 + [.85750967264, .79, .70638000965, .52390849590, 0.])
        if action:
            sigmas[:8] = torch.linspace(1., .875, 8)
        worker.scheduler = SimpleNamespace(get_sigmas=lambda *args: [sigmas])
        worker.sampler = SimpleNamespace(sample=sample)
        worker.upscaler = SimpleNamespace(UpscaleMode=SimpleNamespace(TARGET_DIMENSIONS=0),
                                          MinimaxH3LatentUpscaler3D=SimpleNamespace(execute=upscale),
                                          LatentResizer3D=Resizer, _make_norm_tensors=lambda *_: (0., 1.))
        combine = SimpleNamespace(execute=lambda video, sound: [{"samples": (video["samples"], sound)}])
        split = SimpleNamespace(execute=lambda latent: ({"samples": latent["samples"][0]}, latent["samples"][1]))
        nodes = SimpleNamespace(LTXVConcatAVLatent=combine, LTXVSeparateAVLatent=split)

        @contextmanager
        def observe():
            yield observed, counts

        with ExitStack() as stack:
            stack.enter_context(patch.dict(sys.modules, {"comfy_extras.nodes_lt": nodes}))
            stack.enter_context(patch.object(ultra.DenoLipSync, "for_shot", return_value=None))
            stack.enter_context(patch.object(ultra.fl, "encode_text", return_value="fl"))
            stack.enter_context(patch.object(ultra.fl, "load_model", return_value=(net, targets)))
            stack.enter_context(patch.object(ultra.fl, "observe_operations", observe))
            events = stack.enter_context(patch.object(ultra.montage, "emit"))
            output = worker.sample_shot(scene, audio, [1, 2, 3], "test", 54)
        extra = action in ("motion", "uncertain", "articulation")
        first = ultra.motion_grid(sigmas[:9], 0) if extra else sigmas[:9]
        self.assertEqual(calls[0], ("ref", "sample_res_multistep", first.tolist()))
        passes = [event.kwargs for event in events.call_args_list if event.args[0] == "deno-pass"]
        self.assertEqual([(p["offset"], p["steps"]) for p in passes], [(0, len(first)-1), (len(first)-1, 3)])
        actions = [e.kwargs["action"] for e in events.call_args_list if e.args[0] == "deno-ultra-motion"]
        self.assertEqual(actions, [action] if action else [])
        grid = (ultra.shifted_sigmas(sigmas[[8, 10, 11, 12]]) if profile == "SS12"
                else torch.tensor(ultra.fl.FINAL_GRID))
        expected = ("ref", "sample_res_multistep") if profile == "SS12" else ("fl", "sample_euler")
        self.assertEqual(calls[1:], [(*expected, grid.tolist())])
        self.assertEqual(resize, [(4., (7, cfg["height"] // 16, cfg["width"] // 16))])
        self.assertEqual(latent_shapes, [(cfg["height"] // 64, cfg["width"] // 64), output.shape[-2:]])
        self.assertEqual("deno-ultra-v61" in [event.args[0] for event in events.call_args_list],
                         profile in ("RV91C", "RV91"))
        if non_local:
            mask, = [e.kwargs for e in events.call_args_list if e.args[0] == "deno-ultra-v61"]
            self.assertEqual((mask["index"], mask["skipped"]), (1, "non_local"))
            self.assertEqual(mask["candidateTouched"], mask["voxels"])
            self.assertEqual((mask["touched"], mask["full"]), (0, 0))
            final, = [e.kwargs for e in events.call_args_list if e.args[0] == "deno-ultra"]
            self.assertEqual(final["profile"], profile)
            self.assertEqual(final["regenerateModules"], 208 if profile == "RV91" else 0)
            self.assertEqual((final["solver"], final["kitchenCalls"]), ("euler", 150))

    def test_v61_quarter_boundary_uses_feathered_volume_in_both_orientations(self):
        for height, width in ((72, 128), (128, 72)):
            for frames in (20, 21, 22):
                with self.subTest(height=height, width=width, frames=frames):
                    # Only complete 7x10 windows reach 1.8. The corner mask grows by
                    # 3 in time and 12 on each spatial axis, so 21 gives exactly 25%.
                    primary = torch.zeros(1, 24, 42, height, width, dtype=torch.float16)
                    primary[:, :, :frames, :44, :60] = 1.81
                    alpha, stats = correction_mask(torch, primary)
                    expected = (frames + 3) * 56 * 72
                    self.assertEqual(stats["voxels"], 387072)
                    if frames == 20:
                        self.assertIsNotNone(alpha)
                        self.assertNotIn("skipped", stats)
                        self.assertEqual(stats["touched"], expected)
                        self.assertLess(4 * expected, stats["voxels"])
                    else:
                        self.assertIsNone(alpha)
                        self.assertEqual(stats["skipped"], "non_local")
                        self.assertEqual(stats["candidateTouched"], expected)
                        self.assertTrue(0 < stats["candidateFull"] < expected)
                        self.assertEqual((stats["touched"], stats["full"]), (0, 0))
                        self.assertEqual(4 * expected == stats["voxels"], frames == 21)

    def test_v61_narrow_margin_preserves_the_core_and_requires_measured_improvement(self):
        target = (42, 72, 128)
        x = torch.zeros(1, 24, 42, 18, 32)
        primary = torch.zeros(1, 24, *target)
        primary[:, :, :21, :44, :60] = 1.81
        alpha, original = correction_mask(torch, primary)
        self.assertIsNone(alpha)
        self.assertEqual(original["candidateTouched"] * 4, original["voxels"])
        narrow, candidate = correction_mask(torch, primary, compact=True)
        self.assertLess(4 * candidate["touched"], candidate["voxels"])
        self.assertTrue((narrow[:, :, :21, :44, :60] == 1).all())

        class Resizer:
            def forward(self, sample, scale, size, chunk):
                return primary if scale == 4 else alternative

        node = SimpleNamespace(LatentResizer3D=Resizer, _make_norm_tensors=lambda *_: (0., 1.))
        worker = SimpleNamespace(torch=torch, upscaler=node)
        for value in (0.25, 2.5):
            alternative = torch.full_like(primary, value)
            stats = {}
            with local_resize(worker, stats):
                result = Resizer().forward(x, 4., target)
            if value < 1:
                self.assertTrue(stats["compact"])
                self.assertNotIn("skipped", stats)
                self.assertEqual(stats["touched"], candidate["touched"])
                self.assertEqual(stats["afterHits"], 0)
                self.assertTrue(torch.equal(result, torch.where(narrow == 0, primary, result)))
                self.assertTrue((result[:, :, :21, :44, :60] == value).all())
            else:
                self.assertIs(result, primary)
                self.assertEqual(stats["skipped"], "non_local")
                self.assertEqual(stats["touched"], 0)

    def test_v61_only_replaces_local_spike_and_restores_upscaler(self):
        for width, height in ((128, 72), (72, 128)):
            x = torch.zeros(1, 24, 7, height // 4, width // 4)
            target = (7, height, width)
            primary = torch.zeros(1, 24, *target, dtype=torch.float16)
            calls = []

            class Resizer:
                def forward(self, sample, scale, size, chunk):
                    calls.append((scale, size))
                    return primary if scale == 4 else torch.full_like(primary, .5)

            original = Resizer.forward
            node = SimpleNamespace(LatentResizer3D=Resizer, _make_norm_tensors=lambda *_: (0., 1.))
            worker = SimpleNamespace(torch=torch, upscaler=node)
            stats = {}
            with local_resize(worker, stats):
                self.assertIs(Resizer().forward(x, 4., target), primary)
            self.assertEqual(stats["hits"], 0)
            self.assertEqual(calls, [(4., target)])
            calls.clear()
            primary[:, :, 3, 32:39, 32:42] = 1.9
            alpha, stats = correction_mask(torch, primary)
            self.assertEqual(stats["hits"], 1)
            with local_resize(worker, {}):
                result = Resizer().forward(x, 4., target)
            self.assertEqual(calls, [(4., target), (2., target)])
            self.assertEqual(result.dtype, primary.dtype)
            self.assertTrue(torch.equal(result, (alpha * .5).half().expand_as(primary)))
            self.assertEqual(int(result.count_nonzero()), stats["touched"] * 24)
            calls.clear()
            primary.fill_(1.9)
            stats = {}
            with local_resize(worker, stats):
                self.assertIs(Resizer().forward(x, 4., target), primary)
            self.assertEqual(calls, [(4., target)])
            self.assertEqual(stats["skipped"], "non_local")
            self.assertIs(Resizer.forward, original)
            primary[0, 0, 0, 0, 0] = float("nan")
            with self.assertRaisesRegex(RuntimeError, "non-finite"), local_resize(worker, {}):
                Resizer().forward(x, 4., target)
            self.assertIs(Resizer.forward, original)
            with self.assertRaises(RuntimeError), local_resize(worker, {}):
                Resizer().forward(x, 3., target)
            self.assertIs(Resizer.forward, original)


if __name__ == "__main__":
    unittest.main()
