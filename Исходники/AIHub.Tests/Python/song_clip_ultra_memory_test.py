"""ULTRA memory policy, using tiny inputs. No installed model, GPU or project required."""
from pathlib import Path
import os
from contextlib import nullcontext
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
    def test_selected_gpu_is_reported_at_startup_before_render_and_preview(self):
        import song_clip_deno_memory as launcher
        gpu = SimpleNamespace(type="cuda", index=2)
        capacity = SimpleNamespace(total_memory=8190 * policy.MIB)
        events = []

        def properties(device):
            self.assertIs(gpu, device)
            return capacity

        def start(path, run_name):
            self.assertEqual("__main__", run_name)
            memory.initialize_memory({}, lambda name, **details: events.append((name, details)))
            self.assertEqual([("ultra-vram", dict(totalMiB=8190, rows=4096, retry=False))], events)

        for args in (["song_clip_deno_ultra.py"], ["song_clip_live_preview.py", "song_clip_ultra3.py"]):
            events.clear()
            memory = SimpleNamespace(initialize_memory=lambda *_: None)
            mm = SimpleNamespace(is_nvidia=lambda: True, get_torch_device=lambda: gpu)
            modules = {
                "torch": SimpleNamespace(cuda=SimpleNamespace(get_device_properties=properties),
                                         version=SimpleNamespace(hip=None)),
                "comfy": SimpleNamespace(model_management=mm), "comfy.model_management": mm,
                "comfy_kitchen.backends": SimpleNamespace(eager=SimpleNamespace()),
                "h3_memory": memory, "song_clip_deno": SimpleNamespace(sample_deno_pass=lambda: None),
            }
            with (patch.dict(sys.modules, modules), patch.object(sys, "path", list(sys.path)),
                  patch.object(sys, "argv", ["launcher", *args, "request.json"]),
                  patch.dict(os.environ, LOPATA_H3_RETRY_ROWS="0"),
                  patch.object(launcher.runpy, "run_path", start)):
                launcher.main()

    def test_capacity_boundary_and_second_attempt(self):
        for retry, small, regular in [("0", 4096, policy.ROWS), ("1", 2048, 4096)]:
            with patch.dict(os.environ, LOPATA_H3_RETRY_ROWS=retry):
                for gb in (4, 6, 8):
                    self.assertEqual(small, policy.mlp_rows(gb * policy.GIB))
                for gb in (0, 10, 12, 16, 24):
                    self.assertEqual(regular, policy.mlp_rows(gb * policy.GIB))

    def test_ultra_first_pass_on_small_cuda_and_retry_with_smaller_chunks(self):
        sizes = []
        events = []
        class Fake:
            device = "cuda:1"
            ndim = 2
            shape = (10301, 1)

            def __len__(self):
                return self.shape[0]

            def __getitem__(self, selection):
                result = Fake()
                result.shape = (len(range(*selection.indices(len(self)))), 1)
                return result

            def new_empty(self, shape):
                return Fake()

            def copy_(self, value):
                sizes.append(len(value))

        def forward(module, x):
            return x

        model = SimpleNamespace(MLP=SimpleNamespace(forward=forward))
        properties = SimpleNamespace(total_memory=8 * policy.GIB)
        def gpu(device):
            self.assertEqual("cuda:1", device)
            return properties
        worker = SimpleNamespace(device="cuda:1", memory=SimpleNamespace(is_nvidia=lambda: True),
                                 torch=SimpleNamespace(is_grad_enabled=lambda: False,
                                                       cuda=SimpleNamespace(get_device_properties=gpu)))
        def sample(*args):
            self.assertTrue(events)
            return model.MLP.forward(None, Fake())

        deno = SimpleNamespace(sample_deno_pass=sample,
                               montage=SimpleNamespace(emit=lambda *a, **k: events.append(k)))
        policy.install(deno)
        with patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}), patch.dict(os.environ):
            for retry, expected in [("0", [4096, 4096, 2109]), ("1", [2048] * 5 + [61])]:
                os.environ["LOPATA_H3_RETRY_ROWS"] = retry
                sizes.clear()
                policy.announce_memory(worker.torch, worker.device, deno.montage.emit)
                deno.sample_deno_pass(worker, None, None, None, None, None, None, {"index": 1}, 0)
                self.assertEqual(expected, sizes)
                self.assertIs(forward, model.MLP.forward)
            self.assertEqual([4096, 2048], [e["rows"] for e in events])
            self.assertEqual([8192, 8192], [e["totalMiB"] for e in events])
            self.assertEqual([False, True], [e["retry"] for e in events])
            os.environ["LOPATA_H3_RETRY_ROWS"] = "0"
            properties.total_memory = 24 * policy.GIB
            policy.announce_memory(worker.torch, worker.device, deno.montage.emit)
            self.assertEqual(0, events[-1]["rows"])
            sizes.clear()
            deno.sample_deno_pass(worker, None, None, None, None, None, None, {"index": 1}, 0)
            self.assertEqual([], sizes)
            with self.assertRaises(RuntimeError), policy.first_pass_mlp(worker, 2048):
                raise RuntimeError("interrupted")
            self.assertIs(forward, model.MLP.forward)

    def test_budget_scales_with_device_without_cutting_time(self):
        gib = 1024 ** 3
        self.assertEqual("native", policy.memory_plan(84000, 24 * gib))
        self.assertEqual("bounded", policy.memory_plan(178863, 24 * gib))
        self.assertEqual("staged", policy.memory_plan(226000, 24 * gib))
        self.assertEqual("native", policy.memory_plan(178863, 48 * gib))
        self.assertEqual("bounded", policy.memory_plan(84000, 12 * gib))
        self.assertEqual("native", policy.memory_plan(84000, 0))

    def test_video_scratch_lifetime_on_selected_device_and_hook_restore(self):
        calls = []
        class Audio:
            hook = None

            def register_forward_pre_hook(self, hook):
                from contextlib import ExitStack
                self.hook = hook
                stack = ExitStack()
                stack.callback(setattr, self, "hook", None)
                return stack

        class Network:
            def __init__(self):
                self.audio_patch_proj = Audio()

            def _embed_and_pack(self, video_x, audio_x, context, layout, payload, transformer_options):
                calls.append("video")
                if self.audio_patch_proj.hook is not None:
                    self.audio_patch_proj.hook(self.audio_patch_proj, (audio_x,))
                if payload == "error":
                    raise RuntimeError("interrupted")
                calls.append("pack")
                return layout

        original = Network._embed_and_pack
        model = SimpleNamespace(MiniMaxH3Model=Network)
        cuda = SimpleNamespace(device=lambda dev: nullcontext(calls.append(dev)),
                               empty_cache=lambda: calls.append("trim"))
        network, unrelated = Network(), Network()
        def run(net, length, payload=None):
            data = SimpleNamespace(seq_len=length)
            self.assertIs(net._embed_and_pack(None, None, None, data, payload, {}), data)
            self.assertIsNone(net.audio_patch_proj.hook)

        with self.assertRaisesRegex(RuntimeError, "interrupted"):
            with policy.packed_frames(model, network, SimpleNamespace(cuda=cuda), "cuda:2", 24 * policy.GIB, 4 * policy.GIB):
                run(network, 225130)
                self.assertEqual(["video", "cuda:2", "trim", "pack", "cuda:2", "trim"], calls)
                calls.clear()
                run(network, 18000)
                run(unrelated, 225130)
                self.assertEqual(["video", "pack"] * 2, calls)
                run(network, 225130, "error")
        self.assertIs(Network._embed_and_pack, original)
        self.assertIsNone(network.audio_patch_proj.hook)

    def test_grouped_sol_allows_for_separate_output_and_input_allocations(self):
        gib, mib = policy.GIB, policy.MIB
        args = 168397, 24 * gib, 4 * gib, 12618 * mib
        self.assertEqual("bounded", policy.memory_plan(*args[:3]))
        self.assertFalse(policy.cache_pressure(*args))
        self.assertTrue(policy.cache_pressure(*args, grouped=True))
        self.assertFalse(policy.cache_pressure(168397, 32 * gib, 4 * gib, 12618 * mib, grouped=True))
        self.assertFalse(policy.cache_pressure(133784, 24 * gib, 4 * gib, 9942 * mib, grouped=True))
        self.assertTrue(policy.cache_pressure(133784, 24 * gib, 7 * gib, 9942 * mib, grouped=True))

    def test_release_before_projection_and_next_step_only_when_needed(self):
        gib, mib = policy.GIB, policy.MIB
        self.assertTrue(policy.cache_pressure(226843, 24 * gib, 4 * gib, 20372 * mib))
        self.assertFalse(policy.cache_pressure(226843, 48 * gib, 4 * gib, 20372 * mib))
        self.assertFalse(policy.cache_pressure(226843, 0, 4 * gib, 20372 * mib))
        self.assertEqual("staged", policy.memory_plan(84000, 12 * gib, 6 * gib))
        changes = []
        def block(*args):
            changes.append("block")
            return args[1]
        model = SimpleNamespace(MLP=SimpleNamespace(forward=None),
                                DiTBlock=SimpleNamespace(forward=block), optimized_attention=None)
        cuda = SimpleNamespace(get_device_properties=lambda dev: SimpleNamespace(total_memory=24*gib),
                               device=lambda dev: nullcontext(changes.append(dev)),
                               empty_cache=lambda: changes.append("release"),
                               memory_reserved=lambda dev: reserved)
        worker = SimpleNamespace(torch=SimpleNamespace(cuda=cuda), device="cuda:2", request={"vramReserveGb": 4},
                                 model=SimpleNamespace(model=SimpleNamespace(
                                     diffusion_model=SimpleNamespace(blocks=range(2)))))
        with patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}):
            for profile in ("SS12", "RV91", "RV91C", "RG91"):
                worker.profile = profile
                changes.clear()
                reserved = 20372 * mib
                with policy.refinement(worker, {}, None):
                    for step in (1, 2):
                        for index in (0, 1):
                            model.DiTBlock.forward(None, range(226843), None, None, None, {"block_index": index})
                        reserved = 6 * gib
                trim = ["cuda:2", "release"]
                start = [] if profile == "SS12" else trim
                self.assertEqual(changes, start + ["block"] * 2 + trim * 2 + ["block"] * 2)
                self.assertIs(model.DiTBlock.forward, block)

    def test_song_checks_live_sampler_with_or_without_quality_options(self):
        class Motion:
            def __init__(self):
                self.sampler = SimpleNamespace(sample=lambda v, *, step: (v, step))

        policy.install_song(SimpleNamespace(NativeMotion=Motion))
        worker = Motion()
        worker.torch, worker.device, worker.request = object(), "cuda:2", {"vramReserveGb": 6}
        mm = SimpleNamespace(is_nvidia=lambda: nvidia)
        for nvidia, sage in ((False, True), (True, False), (True, True)):
            worker.model, worker.sage_patch = object(), object() if sage else None
            with patch.dict(sys.modules, {"comfy": SimpleNamespace(model_management=mm),
                                          "comfy.model_management": mm}), \
                    patch.object(policy, "refinement", return_value=nullcontext()) as refine:
                self.assertEqual(("test", 2), worker.sampler.sample("test", step=2))
                if nvidia:
                    refine.assert_called_once()
                    view = refine.call_args.args[0]
                    self.assertIs(view.model, worker.model)
                    self.assertEqual(6, view.request["vramReserveGb"])
                    self.assertEqual(sage, view.sage_enabled)
                    self.assertTrue(refine.call_args.kwargs["raised"])
                else:
                    refine.assert_not_called()

    def test_workshop_checks_standard_and_raised_passes_without_switching_attention(self):
        class Renderer:
            def sample(self, item, parent, conditioning, latent):
                return item, parent, conditioning, latent
        policy.install_workshop(SimpleNamespace(ProgressiveH3=Renderer))
        worker = Renderer()
        mm = SimpleNamespace(is_nvidia=lambda: nvidia)
        worker.device = "cuda:2"
        worker.torch = SimpleNamespace(cuda=SimpleNamespace(get_device_capability=lambda dev: (family, 9)))
        worker.model = object()
        args = object(), object(), object(), object()
        for family, libs, background, nvidia in ((8, ["lib"], False, True), (8, [], True, True),
                                                  (12, ["lib"], True, True), (8, ["lib"], True, False)):
            worker.request = {"Settings": {"VramReserveGb": 5}, "Deno": {"libraries": libs, "background": background}}
            with patch.dict(sys.modules, {"comfy": SimpleNamespace(model_management=mm),
                                          "comfy.model_management": mm}), \
                    patch.object(policy, "refinement", return_value=nullcontext()) as refine:
                self.assertEqual(args, worker.sample(*args))
                if nvidia:
                    refine.assert_called_once()
                    view = refine.call_args.args[0]
                    self.assertIs(view.model, worker.model)
                    self.assertEqual(5, view.request["vramReserveGb"])
                    self.assertEqual(family == 8 and bool(libs), view.sage_enabled)
                else:
                    refine.assert_not_called()

    def test_launcher_preserves_direct_and_preview_arguments(self):
        import song_clip_deno_memory as launcher
        for worker in ("song_clip_deno.py", "song_clip_deno_sol.py", "song_clip_deno_turbo.py",
                       "song_clip_deno_scene_turbo.py", "song_clip_deno_codecopsd.py", "h3_worker.py"):
            args = (["song_clip_live_preview.py", worker, "--run"] if worker == "h3_worker.py"
                    else ["song_clip_deno_preview.py", worker])
            workshop = worker == "h3_worker.py"
            flags = [] if workshop else ["--large-grid"]
            hook = "install_workshop" if workshop else "install_song"
            for command in ([str(Path("tools") / worker)], args):
                with patch.object(sys, "argv", ["launcher", *flags, *command, "job.json"]), \
                        patch.object(sys, "path", list(sys.path)), patch.object(policy, hook) as setup, \
                        patch.dict(sys.modules, {"h3_memory": SimpleNamespace(initialize_memory=None)}), \
                        patch.object(launcher.runpy, "run_path") as run:
                    launcher.main()
                    self.assertEqual(sys.argv, [*command, "job.json"])
                    setup.assert_called_once()
                    run.assert_called_once_with(command[0], run_name="__main__")
        with patch.object(sys, "argv", ["launcher", "--large-grid", "song_clip_deno_ultra.py", "job.json"]), \
                patch.object(sys, "path", list(sys.path)), self.assertRaisesRegex(ValueError, "Unexpected renderer"):
            launcher.main()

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
                self.assertTrue(callable(model.optimized_attention))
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
        for size in (1, 2, 4, 7, 8, 14, 20, 28, 56):
            for host in (None, torch.empty_like(expected)):
                owners = wrap()
                actual = policy.grouped_attention(forward, SingleOwner, owners, 56, {}, host, size)
                self.assertTrue(all(o.peek() is None for o in owners))
                torch.testing.assert_close(actual, expected)

    def test_packed_group_leaves_headroom_for_the_output_projection(self):
        gb = policy.GIB
        out = 168397 * 56 * 128 * 2
        # The old estimate selected 20 heads throughout this interval.
        for remaining in (8, 8.5, 9):
            allocated = int((20 - remaining) * gb)
            args = 24 * gb, 4 * gb, allocated, 14 * gb, 32 * gb
            heads, host = policy.sage_layout(out, True, *args)
            self.assertLess(heads, 20)
            self.assertFalse(host)
            self.assertLessEqual(2 * out + 6 * out * heads // 56, 20 * gb - allocated)
            self.assertEqual((56, False), policy.sage_layout(out, False, *args))
        self.assertEqual((56, False), policy.sage_layout(out, True, 48 * gb, 4 * gb, 12 * gb, 24 * gb, 32 * gb))

    def test_sage_plan_obeys_live_vram_selected_device_and_ram(self):
        gib = policy.GIB
        out = 226843 * 56 * 128 * 2
        def plan(free, ram=32, reserve=2, capacity=32):
            return policy.sage_layout(out, True, capacity*gib, reserve*gib, 10*gib, free*gib, ram*gib)
        self.assertEqual((56, False), plan(22))
        self.assertEqual((28, False), plan(16))
        self.assertEqual((20, False), plan(13))
        self.assertEqual((8, False), plan(10))
        self.assertEqual((8, True), plan(3))
        self.assertFalse(plan(3, ram=5)[1])
        self.assertLess(plan(22, reserve=8)[0], plan(22)[0])
        self.assertLess(plan(22, capacity=24)[0], plan(22)[0])
        for size in (8, 12, 16, 24, 32, 48, 64):
            # The live projection can already be larger than the card on a paging driver.
            heads, _ = plan(max(0, size - 10), capacity=size)
            self.assertGreaterEqual(heads, 1)
            self.assertLessEqual(heads, 56)
        seen = []
        worker = SimpleNamespace(device="cuda:2", request={"vramReserveGb": 3},
            torch=SimpleNamespace(device=str, cuda=SimpleNamespace(memory_allocated=lambda dev: 10*gib,
                mem_get_info=lambda dev: seen.append(("driver", dev)) or (18*gib, 24*gib))),
            memory=SimpleNamespace(get_free_memory=lambda dev: seen.append(dev) or 20*gib))
        for n, copies in ((99865, False), (99866, True)):
            x = SimpleNamespace(shape=(1, 56, n, 128), stride=lambda dim: 21504,
                                numel=lambda: n*56*128, element_size=lambda: 2)
            with patch.object(policy, "sage_layout") as choose:
                policy.choose_sage_layout(worker, x, 24*gib)
                choose.assert_called_once_with(n*56*128*2, copies, 24*gib, 3*gib, 10*gib,
                                               (7 if copies else 20)*gib, 20*gib)
        self.assertEqual(["cuda:2", "cpu", ("driver", "cuda:2"), "cpu"], seen)

    def test_native_rows_can_need_packed_sage_even_with_apparently_free_cache(self):
        gib = policy.GIB
        worker = SimpleNamespace(device="cuda:2", request={"vramReserveGb": 4},
            torch=SimpleNamespace(device=str, cuda=SimpleNamespace(memory_allocated=lambda dev: 7*gib,
                mem_get_info=lambda dev: (free*gib, size*gib))),
            memory=SimpleNamespace(get_free_memory=lambda dev: 32*gib))

        def layout(tokens, stride=21504):
            x = SimpleNamespace(shape=(1, 56, tokens, 128), stride=lambda dim: stride,
                                numel=lambda: tokens*56*128, element_size=lambda: 2)
            return policy.choose_sage_layout(worker, x, size*gib)

        size, free = 24, 16
        self.assertEqual("native", policy.memory_plan(110482, size*gib, 4*gib))
        self.assertEqual((56, False), layout(75201))
        self.assertEqual((56, False), layout(99865))
        self.assertLess(layout(99866)[0], 56)
        self.assertEqual((56, False), layout(110482, stride=7168))
        self.assertEqual((20, False), layout(110482))
        self.assertEqual((8, True), layout(191923))
        free = 2
        self.assertEqual((8, True), layout(110482))
        size, free = 48, 30
        self.assertEqual((56, False), layout(110482))

    @unittest.skipIf(torch is None, "Torch unavailable")
    def test_ss12_native_grid_switches_before_the_first_dense_block(self):
        # Actual packed dimensions and strides, without allocating a multi-GiB tensor.
        n, gib = 110482, policy.GIB
        packed = torch.empty((1, n, 3, 56, 128), device="meta", dtype=torch.bfloat16)
        tensors = [item.transpose(1, 2) for item in packed.unbind(2)]
        calls, events = [], []
        cuda = SimpleNamespace(get_device_properties=lambda dev: SimpleNamespace(total_memory=24*gib),
            device=lambda dev: nullcontext(), empty_cache=lambda: calls.append("trim"),
            mem_get_info=lambda dev: calls.append(("free", dev)) or (16*gib, 24*gib),
            current_stream=lambda dev: SimpleNamespace(synchronize=lambda: None),
            memory_allocated=lambda dev: 7*gib, memory_reserved=lambda dev: 16394*policy.MIB,
            max_memory_allocated=lambda dev: 16*gib)
        backend = SimpleNamespace(cuda=cuda, device=str, is_grad_enabled=lambda: False,
                                  float16=torch.float16, bfloat16=torch.bfloat16)
        worker = SimpleNamespace(torch=backend, device="cuda:1", profile="SS12", request={"vramReserveGb": 4},
            memory=SimpleNamespace(get_free_memory=lambda dev: 32*gib), sage_calls=0, ss12_sage_groups=[],
            model=SimpleNamespace(model=SimpleNamespace(diffusion_model=SimpleNamespace(blocks=range(50)))))

        def attention(q, k, v, heads, **options):
            calls.append(heads)
            worker.sage_calls += 1
            for item in (q, k, v):
                self.assertEqual((1, heads, n, 128), tuple(item.take().shape))
            return packed.new_empty((1, n, heads*128))

        def block(*args):
            return model.optimized_attention(*(SingleOwner(t) for t in tensors), 56, skip_reshape=True)

        model = SimpleNamespace(AttentionTensorContainer=SingleOwner, optimized_attention=attention,
                                DiTBlock=SimpleNamespace(forward=block), MLP=SimpleNamespace(forward=None))
        with patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}), \
                policy.refinement(worker, {"index": 4}, lambda kind, **ev: events.append(ev)):
            for _ in range(3):
                for index in range(50):
                    result = model.DiTBlock.forward(None, range(n), None, None, None, {"block_index": index})
                    self.assertEqual((1, n, 7168), tuple(result.shape))
        self.assertEqual([56]*100 + ["trim", ("free", "cuda:1")] + [20, 20, 16]*50, calls)
        self.assertEqual([3]*50, worker.ss12_sage_groups)
        self.assertEqual(["native"]*20 + ["sage-grouped"]*10, [ev["memoryPlan"] for ev in events])
        self.assertIs(model.optimized_attention, attention)

    @unittest.skipIf(torch is None, "Torch unavailable")
    def test_real_shapes_only_on_final_speed_step_with_unchanged_sequence(self):
        # A tiny time dimension makes this independent of the installed graphics card.
        original = torch.arange(56*3*128, dtype=torch.float16).reshape(1, 56, 3, 128)
        expected = original.transpose(1, 2).reshape(1, 3, -1)
        calls, events = [], []
        cuda = SimpleNamespace(get_device_properties=lambda _: SimpleNamespace(total_memory=24*policy.GIB),
            device=lambda dev: nullcontext(), empty_cache=lambda: None,
            current_stream=lambda dev: SimpleNamespace(synchronize=lambda: None),
            memory_allocated=lambda dev: 0, memory_reserved=lambda dev: 0, max_memory_allocated=lambda dev: 0)
        mock_torch = SimpleNamespace(cuda=cuda, is_grad_enabled=lambda: False, empty=torch.empty,
                                    float16=torch.float16, bfloat16=torch.bfloat16)
        worker = SimpleNamespace(torch=mock_torch, device="cuda:1", profile="SS12",
            model=SimpleNamespace(model=SimpleNamespace(diffusion_model=SimpleNamespace(blocks=range(50)))))
        def native(q, k, v, heads, **options):
            a, b, c = q.take(), k.take(), v.take()
            self.assertEqual((1, heads, 3, 128), tuple(a.shape))
            self.assertEqual(a.shape, b.shape)
            self.assertEqual(b.shape, c.shape)
            calls.append(heads)
            if count_sage:
                worker.sage_calls += 1
            return a.transpose(1, 2).reshape(1, 3, -1)
        def block(*args):
            inputs = [SingleOwner(original) for _ in range(3)]
            return model.optimized_attention(*inputs, 56, skip_reshape=True)
        model = SimpleNamespace(AttentionTensorContainer=SingleOwner, optimized_attention=native,
            DiTBlock=SimpleNamespace(forward=block), MLP=SimpleNamespace(forward=None))
        def run():
            calls.clear()
            events.clear()
            worker.sage_calls, worker.ss12_sage_groups = 0, []
            with policy.refinement(worker, {"index": 10}, lambda k, **ev: events.append(ev)):
                for step in (1, 2, 3):
                    for index in range(50):
                        out = model.DiTBlock.forward(None, range(226843), None, None, None, {"block_index": index})
                        self.assertTrue(torch.equal(out, expected))
                    self.assertIsNotNone(model.optimized_attention)
        with patch.dict(sys.modules, {"comfy.ldm.minimax": SimpleNamespace(model=model)}):
            count_sage = True
            for size, stage, per_block in ((56, False, [56]), (20, False, [20, 20, 16]), (7, True, [7]*8)):
                with patch.object(policy, "choose_sage_layout", return_value=(size, stage)) as choose:
                    run()
                    choose.assert_called_once()
                    self.assertEqual([56]*100 + per_block*50, calls)
                    self.assertEqual([] if size == 56 else [len(per_block)]*50, worker.ss12_sage_groups)
                    self.assertEqual(size, events[-1]["sageHeadsPerGroup"])
                    self.assertEqual(30, len(events))
                    self.assertIs(model.optimized_attention, native)
            count_sage = False
            with patch.object(policy, "choose_sage_layout", return_value=(8, True)):
                with self.assertRaisesRegex(RuntimeError, "SageAttention"):
                    run()
            self.assertIs(model.optimized_attention, native)
            self.assertIs(model.DiTBlock.forward, block)

            # A workshop sampler can change its grid, available memory and
            # output placement while it keeps the same model and seed.
            worker.profile = "legacy"
            worker.sage_enabled = True
            calls.clear()
            with patch.object(policy, "choose_sage_layout", side_effect=[(7, True), (28, False)]) as choose, \
                    policy.refinement(worker, None, None, raised=True):
                for size in (4000, 226843, 226843, 4000):
                    out = model.DiTBlock.forward(None, range(size), None, None, None, {"block_index": 0})
                    self.assertTrue(torch.equal(out, expected))
                self.assertEqual(2, choose.call_count)
                self.assertEqual([56] + [7]*8 + [28]*2 + [56], calls)
            self.assertIs(model.optimized_attention, native)


if __name__ == "__main__":
    unittest.main()
