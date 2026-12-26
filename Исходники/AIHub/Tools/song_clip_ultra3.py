"""Generation for the three revised ULTRA profiles. Revision-zero attempts use the original entry point."""

from contextlib import contextmanager, ExitStack
from pathlib import Path
import faulthandler
import json
import logging
import math
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import song_clip_deno_ultra as base
from song_clip_deno_ultra import montage

WAS = "minimax_h3_singularity_v3_lora_r16_bf16.safetensors"


def validate(request):
    profile = base.validate_ultra(request)
    if profile not in ("SS12", "RG91", "RV91") or request["pins"].get("lopata-ultra-improvements") != "1":
        raise ValueError("Incompatible ULTRA improvement policy")
    if profile != "SS12":
        path = Path(base._component_path(request["ultraWas"]))
        montage.reject_links(path)
        if path.name != WAS or not path.is_file():
            raise ValueError("Missing ULTRA r16 adapter")
    elif "ultraWas" in request:
        raise ValueError("Unexpected adapter for SS12")
    if (profile == "RV91") != ("ultraRestore" in request):
        raise ValueError("Incompatible V1 profile")
    return profile


@contextmanager
def motion_adapter(worker, guide):
    import comfy.lora, comfy.sd, comfy.utils

    old = worker.model
    if guide.model_patcher is not old:
        raise ValueError("Unexpected H3 model")
    state = comfy.utils.load_torch_file(base._component_path(worker.request["ultraWas"]), safe_load=True)
    names = {k[:-6] for k in state if k.endswith(".alpha")}
    if len(state) != 624 or len(names) != 208:
        raise ValueError("Invalid WAS r16 adapter")
    for name in names:
        if not name.startswith("diffusion_model.") or not math.isfinite(float(state[name + ".alpha"])):
            raise ValueError("Invalid WAS target")
        a, b = state[name + ".lora_A.weight"], state[name + ".lora_B.weight"]
        if (
            a.shape[0] != 16
            or b.shape[1] != 16
            or list(old.model.get_submodule(name).weight.shape) != [b.shape[0], a.shape[1]]
        ):
            raise ValueError("Invalid WAS rank or shape")
    before = {k: len(v) for k, v in old.patches.items()}
    new, _ = comfy.sd.load_lora_for_models(old, None, state, 0.45, 0.0)
    targets = {k + ".weight" for k in names}
    if {k for k, v in new.patches.items() if len(v) == before.get(k, 0) + 1 and v[-1][0] == 0.45} != targets:
        raise RuntimeError("Incomplete WAS adapter registration")
    applied = set()
    calc = comfy.lora.calculate_weight

    def track(patches, weight, key, *args, **kwargs):
        out = calc(patches, weight, key, *args, **kwargs)
        if key in targets:
            applied.add(key)
        return out

    worker.model = guide.model_patcher = new
    comfy.lora.calculate_weight = track
    try:
        yield
        if applied != targets:
            raise RuntimeError("WAS adapter was not applied to every target")
    finally:
        worker.model = guide.model_patcher = old
        comfy.lora.calculate_weight = calc


def first_pass(sample, w, lock, noise, guide, sampler, segment, latent, shot, offset):
    if offset:
        return sample(w, lock, noise, guide, sampler, segment, latent, shot, offset)
    # Import torch only after the actual accelerated runtime has been selected.
    from song_clip_ultra3_grid import schedule, split_pass
    from song_clip_ultra3_forecast import predict

    grid = schedule(segment, lock)
    target = (w.request["height"] // 32, w.request["width"] // 32)
    stats = {}
    with ExitStack() as stack:
        if w.profile != "SS12":
            stack.enter_context(motion_adapter(w, guide))
        stack.enter_context(predict(w, lock, grid, stats))
        original = sampler.sampler_function
        stack.callback(setattr, sampler, "sampler_function", original)
        sampler.sampler_function = split_pass(lock, original, target)
        if lock and lock.step:
            stack.callback(setattr, lock, "_switch_in_solver", lock._switch_in_solver)
            lock._switch_in_solver = lambda solver, model, state, grid, **kw: solver(model, state, grid, **kw)
        result = sample(w, lock, noise, guide, sampler, grid, latent, shot, offset)
    if tuple(result["samples"].unbind()[0].shape[-2:]) != target:
        raise RuntimeError("Missing H3 spatial transition")
    montage.emit(
        "deno-ultra-improved",
        index=shot["index"],
        profile=w.profile,
        was=0 if w.profile == "SS12" else 208,
        **stats,
    )
    return result


class UltraDeno(base.UltraDeno):
    def sample_shot(self, *args, **kwargs):
        # The worker is single-threaded. Scope all callbacks to one shot, including on failure.
        original, emit = base.sample_deno_pass, montage.emit

        def display(kind, **values):
            if kind == "deno-pass":
                if values["offset"] == 0:
                    values["steps"] = 10
                else:
                    values["offset"] = 10
            if kind == "deno-ultra-motion":
                values["steps"] = 10
            return emit(kind, **values)

        try:
            montage.emit = display
            base.sample_deno_pass = lambda *a, **kw: first_pass(original, *a, **kw)
            return super().sample_shot(*args, **kwargs)
        finally:
            base.sample_deno_pass, montage.emit = original, emit

    def upscale(self, latent, shot):
        if self.profile != "RV91":
            return super().upscale(latent, shot)
        from song_clip_ultra3_mask import local_resize

        previous = base.local_resize
        try:
            base.local_resize = local_resize
            return super().upscale(latent, shot)
        finally:
            base.local_resize = previous


def run_ultra_montage(request, source, verify_only=False, worker=UltraDeno):
    profile = validate(request)
    original = montage.assemble
    if profile == "RV91" and not verify_only:
        from song_clip_ultra3_post import assemble_v1

        montage.assemble = lambda *args: assemble_v1(original, *args)
    try:
        return base.run_ultra_montage(request, source, verify_only, worker)
    finally:
        montage.assemble = original


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, stream=sys.stderr, force=True)
    faulthandler.enable(file=sys.stderr)
    try:
        source = sys.argv[-1]
        run_ultra_montage(json.loads(Path(source).read_text("utf-8-sig")), source, "--verify" in sys.argv)
    except Exception as error:
        montage.emit("error", fraction=0, message=str(error), type=type(error).__name__)
        logging.exception("ULTRA generation failed")
        sys.exit(1)
