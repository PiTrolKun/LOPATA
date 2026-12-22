"""ULTRA LOPATA revision 1. Use the existing Turbo runtime and Any Song checkpoints."""

from contextlib import contextmanager, nullcontext
import faulthandler
import json
import logging
import os
import re
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import h3_memory
from song_clip_deno import DenoMontage, LATENT_MODEL, SAGE_KERNEL, sample_deno_pass
from song_clip_deno_lipsync import DenoLipSync
from song_clip_deno_turbo import TurboDeno, montage
import song_clip_deno_ultra_fl as fl
from song_clip_deno_ultra_mask import local_resize


PROFILES = ("SS12", "RV91C", "RG91", "RV91")
SAGE_REQUIRED = "SongClip.Ultra.SageRequired"
FL_NAME = "minimax_h3_fl2va_pruned_int8_convrot.safetensors"
ADAPTER_NAME = "minimax_h3_open_regenerate_2k_r128_comfyui_bf16_swiglu_fixed.safetensors"
LEGACY_SETTINGS = ("primary", "motion", "background", "denseFinish", "lightDetail",
                   "kandinsky", "codecOpsd", "situationalTurbo")


def _component_path(path, child=""):
    """Keep normal paths unless opening the component would reach Win32 MAX_PATH."""
    if os.name != "nt":
        return path
    absolute = Path(path)
    if not absolute.is_absolute() or ".." in absolute.parts:
        raise ValueError("Invalid absolute ULTRA component path.")
    full = str(absolute)
    if full.startswith(("\\\\?\\", "\\\\.\\")):
        return full
    # MAX_PATH includes the terminating NUL. Count UTF-16 code units, including surrogate pairs.
    if len(str(absolute / child).encode("utf-16-le", "surrogatepass")) < 260 * 2:
        return path
    return "\\\\?\\UNC\\" + full[2:] if full.startswith("\\\\") else "\\\\?\\" + full


def _runtime_request(request):
    """Adapt only the worker's filesystem view. Keep the saved request and identity pins intact."""
    runtime = request.copy()
    for key in ("ultraFl2va", "ultraAdapter"):
        if request.get(key):
            runtime[key] = _component_path(request[key])
    if "modelFolders" in request:
        # Comfy joins each registered directory with a file name later, including on SS12.
        longest = max(LATENT_MODEL, *(request[k] for k in ("model", "encoder", "videoVae", "audioVae")), key=len)
        runtime["modelFolders"] = {key: _component_path(folder, longest)
                                   for key, folder in request["modelFolders"].items()}
    config = runtime["deno"] = request["deno"].copy()
    for key, child in (("kjNodes", "nodes/model_optimization_nodes.py"), ("upscaler", "__init__.py")):
        if config.get(key):
            config[key] = _component_path(config[key], child)
    return runtime


def validate_ultra(request):
    profile = request.get("ultraProfile")
    pins = request.get("pins")
    deno = request.get("deno")
    if (profile not in PROFILES or type(request.get("ultraRevision")) is not int
            or request["ultraRevision"] != 1 or not isinstance(pins, dict)
            or pins.get("lopata-ultra-profile") != profile or not isinstance(deno, dict)
            or not deno.get("torch") or any(deno.get(key) for key in LEGACY_SETTINGS)):
        raise ValueError("Invalid or incompatible ULTRA profile.")
    frame = request.get("width"), request.get("height")
    hd = request.get("outputWidth"), request.get("outputHeight")
    if (request.get("steps") != 11 or (frame, hd) not in (
            ((2048, 1152), (1920, 1080)), ((1152, 2048), (1080, 1920)))
            or (deno.get("width"), deno.get("height")) not in (hd, (hd[0] * 2, hd[1] * 2))):
        raise ValueError("Misaligned ULTRA scene, montage or output dimensions.")
    # ComponentAudit on the host owns model integrity. Do not rehash the models here.
    for key, name, needed in (("ultraFl2va", FL_NAME, profile != "SS12"),
                              ("ultraAdapter", ADAPTER_NAME, profile in ("RG91", "RV91"))):
        path = request.get(key)
        if not needed:
            if path:
                raise ValueError("Unexpected ULTRA weight: " + key)
            continue
        if not isinstance(path, str) or not Path(path).is_absolute() or Path(path).name != name:
            raise ValueError("Invalid ULTRA weight path: " + key)
        path = _component_path(path)
        montage.reject_links(path)
        if not Path(path).is_file():
            raise FileNotFoundError("Missing ULTRA weight: " + key)
    return profile


def motion_actions(request):
    """The host binds one scene decision to each shot. An absent policy is a pre-motion job."""
    pins = request["pins"]
    if "lopata-ultra-motion" not in pins and "lopata-ultra-actions" not in pins:
        return None
    profile = request["ultraProfile"]
    shots = request["montagePlan"]["shots"]
    choices = pins.get("lopata-ultra-actions")
    allowed = {"SS12": ("hands", "standard"), "RV91C": ("calm", "articulation", "motion", "uncertain")}
    if pins.get("lopata-ultra-motion") != "1" or not isinstance(choices, str) or profile not in allowed:
        raise ValueError("Invalid ULTRA motion policy.")
    actions = choices.split(",")
    if len(actions) != len(shots) or any(
            action not in allowed[profile] or shot["index"] != i
            or (action == "hands" and not shot["performerVisible"])
            for i, (action, shot) in enumerate(zip(actions, shots), 1)):
        raise ValueError("ULTRA motion policy and montage shots disagree.")
    return actions


def hand_focus(prompt, shot):
    # Apply before the montage hashes the actual H3 text, also on read-only resume.
    marker = "\n\noverall_soundscape:\n"
    body, boundary, sound = prompt.rpartition(marker)
    if not boundary or "detailed_description:\n" not in body or not shot["performerVisible"]:
        raise ValueError("Invalid ULTRA hand focus prompt.")
    action = shot["prompt"]
    if len(re.findall(r"[а-яё]", action, re.I)) > len(re.findall(r"[a-z]", action, re.I)):
        addition = ("Сохранить быстрый темп и полный размах движения. Кисти и предплечья остаются "
                    "в резком фокусе даже при смене направления, с чётким контуром без шлейфа.")
    else:
        addition = ("Keep the fast tempo and full range of motion. Hands and forearms stay in sharp "
                    "focus even at direction changes, with crisp contours and no trailing blur.")
    return prompt if addition in body else body + " " + addition + boundary + sound


def motion_grid(segment, lock):
    """Subdivide four intervals without changing the lip-sync step or the refinement boundary."""
    grid = segment.tolist()
    if len(grid) != 9 or not 0 <= lock < 8:
        raise ValueError("Unexpected ULTRA first pass or lip-sync step.")
    for _ in range(4):
        i = max(range(lock, len(grid) - 1), key=lambda k: grid[k] - grid[k + 1])
        grid.insert(i + 1, (grid[i] + grid[i + 1]) / 2)
    result = segment.new_tensor(grid)
    if not (result[:-1] > result[1:]).all().item():
        raise ValueError("Invalid ULTRA motion grid.")
    return result


def shifted_sigmas(segment):
    # Use double precision to compute the grid and cast only once, as in SS12.
    return segment.new_tensor([1.2 * s / (1. + .2 * s) for s in segment.tolist()])


def refine_speed(worker, lipsync, noise, guider, sampler, segment, latent, shot):
    if worker.sage_patch is None:
        raise RuntimeError(SAGE_REQUIRED)
    grid = shifted_sigmas(segment)
    counts = []
    worker.ss12_sage_groups = []
    worker.ss12_sol_groups = [[], []]
    network = worker.model.model.diffusion_model

    def before(module, args):
        counts.append((worker.sparse_calls, worker.sage_calls))

    with network.register_forward_pre_hook(before):
        result = sample_deno_pass(worker, lipsync, noise, guider, sampler, grid, latent, shot, 8)
    counts.append((worker.sparse_calls, worker.sage_calls))
    sparse = [b[0] - a[0] for a, b in zip(counts, counts[1:])]
    sage = [b[1] - a[1] for a, b in zip(counts, counts[1:])]
    # Keep physical kernel counts intact. A split block is recorded only after
    # every group has run the selected Sage kernel with the full sequence.
    groups = worker.ss12_sage_groups
    expected = sum(groups) if groups else 50
    partitions = worker.ss12_sol_groups
    expected_sol = [sum(step) if step else 50 for step in partitions] + [0]
    if (sparse != expected_sol or sage != [0, 0, expected]
            or any(step and (len(step) != 50 or any(n not in (2, 4) for n in step)) for step in partitions)
            or groups and (len(groups) != 50 or any(n < 2 or n > 56 for n in groups))):
        raise RuntimeError(f"Unexpected SS12 attention schedule. SOL {sparse}, Sage {sage}.")
    return result, dict(solver="res_multistep", sparse=sparse, sage=sage,
                        sparseBlocks=[50, 50, 0], sageBlocks=[0, 0, 50], dense="SageAttention")


@contextmanager
def sampling_headroom():
    # Keep the 3 GiB DynamicVRAM margin separate from the desktop reserve.
    # The standard memory launcher may already wrap the initializer on small GPUs.
    initialize = h3_memory.initialize_memory

    def with_margin(settings, emit):
        import comfy.cli_args as cli
        if settings["MemoryMode"] == "auto" and hasattr(cli.args, "vram_headroom"):
            cli.args.vram_headroom = max(cli.args.vram_headroom, 3)
        return initialize(settings, emit)

    h3_memory.initialize_memory = with_margin
    try:
        yield
    finally:
        h3_memory.initialize_memory = initialize


class _UltraDenseAttention(DenoMontage):
    """AcceleratedDeno calls this via super() and wraps the returned dense node with SOL."""

    def prepare_attention(self, config):
        if self.profile != "SS12":
            return super().prepare_attention(config)
        sys.path[:0] = config["libraries"]
        try:
            import sageattention
            from sageattention.core import SM80_ENABLED
            if not SM80_ENABLED:
                raise RuntimeError(SAGE_REQUIRED)
            kernel = getattr(sageattention, SAGE_KERNEL)
            source = Path(config["kjNodes"]) / "nodes" / "model_optimization_nodes.py"
            node = montage.load_module("lopata_deno_attention", source).PathchSageAttentionKJ()
        except (ImportError, OSError, AttributeError) as error:
            raise RuntimeError(SAGE_REQUIRED) from error

        def attention(*args, **kwargs):
            output = kernel(*args, **kwargs, qk_quant_gran="per_warp")
            self.sage_calls += 1
            return output

        setattr(sageattention, SAGE_KERNEL, attention)
        montage.emit("stage", stage="deno-attention", message="ULTRA SS12: SageAttention")
        return node


class UltraDeno(TurboDeno, _UltraDenseAttention):
    def __init__(self, request, job):
        self.profile = request["ultraProfile"]
        self.model_load_seconds = 0.
        with sampling_headroom():
            super().__init__(request, job)

    def prepare_attention(self, config):
        # Both _fused and _qattn_sm80 in the pinned SOL wheel contain sm_80
        # and sm_90 binaries. The generic Deno fallback cannot reproduce SS12.
        if self.profile == "SS12":
            major, _ = self.torch.cuda.get_device_capability(self.device)
            if major not in (8, 9) or not config.get("libraries"):
                raise RuntimeError(SAGE_REQUIRED)
        return super().prepare_attention(config)

    @contextmanager
    def loading(self):
        start = time.monotonic()
        try:
            yield
        finally:
            self.model_load_seconds += time.monotonic() - start

    def upscale(self, latent, shot):
        from comfy_extras.nodes_lt import LTXVConcatAVLatent, LTXVSeparateAVLatent

        width, height = self.request["width"], self.request["height"]
        video, sound = LTXVSeparateAVLatent.execute(latent)
        stats = {}
        with local_resize(self, stats) if self.profile in ("RV91C", "RV91") else nullcontext():
            video = self.upscaler.MinimaxH3LatentUpscaler3D.execute(
                video, LATENT_MODEL,
                {"mode": self.upscaler.UpscaleMode.TARGET_DIMENSIONS, "width": width, "height": height},
                32, True, True, "cuda", "fp16",
            )[0]
        if tuple(video["samples"].shape[-2:]) != (height // 16, width // 16):
            raise RuntimeError("H3 latent upscaler returned unexpected ULTRA dimensions.")
        if stats:
            montage.emit("deno-ultra-v61", index=shot["index"], **stats)
        return LTXVConcatAVLatent.execute(video, sound)[0]

    def generate_shot(self, shot, audio, images, prompt, seed):
        with self.torch.cuda.device(self.device), self.torch.no_grad():
            return self.sample_shot(shot, audio, images, prompt, seed)

    def sample_shot(self, shot, audio, images, prompt, seed):
        width, height = self.request["width"], self.request["height"]
        raw = montage.shot_frames(shot)["rawFrames"]
        with self.loading():
            self.clip = self.nodes.CLIPLoader().load_clip(self.request["encoder"], "minimax", "default")[0]
        conditioning, latent = self.encode.execute(
            self.clip, prompt, width // 4, height // 4, raw, "match", self.video_vae, self.audio_vae,
            ref_images={f"ref_image_{i}": image for i, image in enumerate(images)},
            ref_audios={"ref_audio_0": audio})
        final_text = fl.encode_text(self, prompt, raw) if self.profile != "SS12" else None
        lipsync = DenoLipSync.for_shot(self.request, shot, audio, latent, self.audio_vae, turbo=True)
        self.release_sampling()
        with self.loading():
            model = self.nodes.UNETLoader().load_unet(self.request["model"], "default")[0]
            self.model = self.shift.execute(model, 12.0, 3.0)[0]
            del model
        if lipsync is not None:
            self.model = lipsync.attach(self.model)
        start_sparse, start_sage = self.sparse_calls, self.sage_calls
        if self.sage_patch is not None:
            self.model = self.sage_patch.patch(self.model, SAGE_KERNEL, False)[0]
        noise = self.noise.get_noise(seed)[0]
        guider = self.guider.get_guider(self.model, conditioning)[0]
        sigmas = self.scheduler.get_sigmas(self.model, "simple", 12, 1.)[0]
        sampler = self.sampler_select.get_sampler("res_multistep")[0]
        if sampler.sampler_function.__name__ != "sample_res_multistep" or len(sigmas) != 13:
            raise RuntimeError("Unexpected ULTRA base scheduler or solver.")
        first = sigmas[:9]
        actions = motion_actions(self.request)
        if actions is not None:
            action = actions[shot["index"] - 1]
            if self.profile == "RV91C" and action != "calm":
                first = motion_grid(first, lipsync.step if lipsync is not None else 0)
            montage.emit("deno-ultra-motion", index=shot["index"], action=action, steps=len(first) - 1)
        montage.emit("deno-pass", index=shot["index"], offset=0, steps=len(first) - 1, width=width // 4, height=height // 4)
        latent = sample_deno_pass(self, lipsync, noise, guider, sampler, first, latent, shot, 0)
        if self.sage_patch is not None and self.sage_calls == start_sage:
            raise RuntimeError("SageAttention did not run during ULTRA sampling.")
        latent = self.upscale(latent, shot)
        # Reuse the original seed and AV latent. Start a fresh 3-step solver from x0.
        segment = sigmas[[8, 10, 11, 12]]
        montage.emit("deno-pass", index=shot["index"], offset=len(first) - 1, steps=3, width=width, height=height)
        if self.profile == "SS12":
            result, stats = refine_speed(self, lipsync, noise, guider, sampler, segment, latent, shot)
        else:
            del guider, conditioning
            result, stats = fl.refine(self, lipsync, noise, final_text, segment, latent, shot)
        montage.emit("deno-accelerated", index=shot["index"], calls=self.sparse_calls - start_sparse)
        montage.emit("deno-ultra", index=shot["index"], profile=self.profile, **stats)
        video = self.tensors(result)["video"]
        if not self.torch.isfinite(video).all().item():
            raise RuntimeError("Non-finite ULTRA scene.")
        return video


def run_ultra_montage(request, source, verify_only=False, worker=UltraDeno):
    profile = validate_ultra(request)
    actions = motion_actions(request)
    compose = montage.compose_prompt

    def effective_prompt(composer, plan, shot, *args, **kwargs):
        prompt = compose(composer, plan, shot, *args, **kwargs)
        return hand_focus(prompt, shot) if actions[shot["index"] - 1] == "hands" else prompt

    original = montage.NativeMontage
    receipt = montage.reference_receipt
    assemble = montage.assemble
    # Attach the profile to both normal and read-only receipt checks. The host's
    # pins already bind the profile and all three adapters into the checkpoint.
    facts = {}
    first_scene = native = None

    def reference_facts(payload):
        nonlocal facts
        facts = dict(receipt(payload), ultraProfile=profile, ultraRevision=1)
        if actions is not None:
            facts["ultraMotion"] = actions
        return facts

    class TimedWorker(worker):
        def generate_shot(self, *args, **kwargs):
            nonlocal first_scene, native
            if first_scene is None:
                first_scene, native = time.monotonic(), self
            return super().generate_shot(*args, **kwargs)

    def measured_assembly(*args, **kwargs):
        start = time.monotonic()
        output = assemble(*args, **kwargs)
        # A fully cached resume is not a speed measurement. Count repeated
        # CLIP/UNET loads inside scene time, not as a second one-off cost.
        boundary = first_scene if first_scene is not None else start
        facts.update(ultraSetupSeconds=boundary - begin,
                     ultraSceneSeconds=start - boundary,
                     ultraModelLoadSeconds=native.model_load_seconds if native is not None else 0.,
                     ultraAssemblySeconds=time.monotonic() - start)
        return output

    begin = time.monotonic()
    if actions is not None and profile == "SS12":
        montage.compose_prompt = effective_prompt
    montage.NativeMontage = TimedWorker
    montage.reference_receipt = reference_facts
    montage.assemble = measured_assembly
    try:
        return montage.run(_runtime_request(request), source, verify_only=verify_only)
    finally:
        montage.compose_prompt = compose
        montage.NativeMontage = original
        montage.reference_receipt = receipt
        montage.assemble = assemble


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, format="%(asctime)s %(levelname)s %(message)s", force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        source = sys.argv[-1]
        payload = json.loads(Path(source).read_text(encoding="utf-8-sig"))
        run_ultra_montage(payload, source, verify_only=len(sys.argv) == 3 and sys.argv[1] == "--verify")
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("ULTRA LOPATA generation failed")
        sys.exit(1)
