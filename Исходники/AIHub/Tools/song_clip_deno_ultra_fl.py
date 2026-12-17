"""FL2VA refinement for ULTRA. The first pass belongs to Ref2VA."""

from collections import Counter
from contextlib import contextmanager, ExitStack
from functools import wraps

from song_clip_deno import sample_deno_pass


FINAL_GRID = (.909375, .857143, .666667, 0.)
RANKS = {"qkv_proj": 384, "out_proj": 128, "fc1": 128, "fc2": 128}


def encode_text(worker, prompt, raw_frames):
    """Call before releasing CLIP. Keep the same text without reapplying pictures."""
    from comfy_extras.nodes_minimax_h3 import MiniMaxH3ImageToVideo

    torch = worker.torch
    with torch.random.fork_rng(devices=[torch.cuda.current_device()]):
        condition, _ = MiniMaxH3ImageToVideo.execute(
            worker.clip, worker.video_vae, prompt, worker.request["width"], worker.request["height"], raw_frames)
    if not condition or any("minimax_refs" in meta or "minimax_keyframes" in meta for _, meta in condition):
        raise RuntimeError("The ULTRA refinement requires text-only conditioning.")
    return condition


def adapter_targets(state):
    names = {key[:-6] for key in state if key.endswith(".alpha")}
    if (len(state) != 624 or len(names) != 208
            or Counter(key.rsplit(".", 1)[-1] for key in names) != {key: 52 for key in RANKS}):
        raise RuntimeError("Unexpected Regenerate-2K adapter layout.")
    for name in names:
        rank = RANKS[name.rsplit(".", 1)[-1]]
        if (state[name + ".lora_A.weight"].shape[0] != rank
                or state[name + ".lora_B.weight"].shape[1] != rank
                or float(state[name + ".alpha"]) != rank):
            raise RuntimeError("Regenerate-2K adapter dimensions or alpha do not match the pinned weights.")
    return {name + ".weight" for name in names}


def load_model(worker, lipsync):
    import comfy.sd
    import comfy.utils
    import comfy.ldm.modules.attention as attention
    from comfy_extras.nodes_model_advanced import ModelAttentionBackend

    if (not attention.COMFY_KITCHEN_INT8_ATTENTION_IS_AVAILABLE
            or attention.get_attention_function("comfy_kitchen_int8", None) is None):
        raise RuntimeError("ULTRA FL2VA requires Comfy Kitchen INT8 attention.")
    model = comfy.sd.load_diffusion_model(worker.request["ultraFl2va"])
    if model is None or model.patches:
        raise RuntimeError("Expected a clean FL2VA base model.")
    targets = set()
    if worker.request["ultraProfile"] in ("RG91", "RV91"):
        state = comfy.utils.load_torch_file(worker.request["ultraAdapter"], safe_load=True)
        targets = adapter_targets(state)
        model, _ = comfy.sd.load_lora_for_models(model, None, state, 1., 0)
        if set(model.patches) != targets or any(model.patches[k][0][0] != 1. for k in targets):
            raise RuntimeError("Regenerate-2K was not registered at full strength on all 208 modules.")
    model = ModelAttentionBackend.execute(model, "comfy kitchen attention")[0]
    if lipsync is not None:
        model = lipsync.attach(model)
    return model, targets


@contextmanager
def observe_operations():
    """Verify actual use, including weights patched lazily during sampling."""
    import comfy_kitchen
    import comfy.lora

    applied = set()
    calls = Counter()

    def watch(fn):
        @wraps(fn)
        def counted(*args, **kwargs):
            result = fn(*args, **kwargs)
            calls["kitchen"] += 1
            return result
        return counted

    calculate = comfy.lora.calculate_weight

    @wraps(calculate)
    def track(patches, weight, key, *args, **kwargs):
        result = calculate(patches, weight, key, *args, **kwargs)
        applied.add(key)
        return result

    # These are process-local hooks in the isolated SongClip worker.
    with ExitStack() as stack:
        for name in ("int8_attention", "int8_attention_from_prequantized"):
            original = getattr(comfy_kitchen, name, None)
            if original is not None:
                stack.callback(setattr, comfy_kitchen, name, original)
                setattr(comfy_kitchen, name, watch(original))
        stack.callback(setattr, comfy.lora, "calculate_weight", calculate)
        comfy.lora.calculate_weight = track
        yield applied, calls


def refine(worker, lipsync, noise, condition, segment, latent, shot):
    torch = worker.torch
    worker.release_sampling()
    torch.cuda.synchronize(worker.device)
    sparse_before, sage_before = worker.sparse_calls, worker.sage_calls
    with observe_operations() as (applied, calls):
        with worker.loading(), torch.random.fork_rng(devices=[torch.cuda.current_device()]):
            worker.model, targets = load_model(worker, lipsync)
        guider = worker.guider.get_guider(worker.model, condition)[0]  # BasicGuider, CFG 1
        sampler = worker.sampler_select.get_sampler("euler")[0]
        if sampler.sampler_function.__name__ != "sample_euler":
            raise RuntimeError("ULTRA FL2VA requires Euler.")

        def check_inputs(module, args, kwargs):
            payload = kwargs.get("minimax_payload") or {}
            if payload.get("keyframes") or payload.get("refs"):
                raise RuntimeError("ULTRA FL2VA received unexpected picture conditioning.")
            calls["forward"] += 1

        network = worker.model.model.diffusion_model
        with network.register_forward_pre_hook(check_inputs, with_kwargs=True):
            result = sample_deno_pass(worker, lipsync, noise, guider, sampler,
                                      segment.new_tensor(FINAL_GRID), latent, shot, 8)
    if not targets.issubset(applied) or (not targets and applied):
        raise RuntimeError(f"Unexpected Regenerate-2K application ({len(targets & applied)} of {len(targets)}).")
    if (calls["forward"] != 3 or calls["kitchen"] < 150
            or worker.sparse_calls != sparse_before or worker.sage_calls != sage_before):
        raise RuntimeError("ULTRA did not complete three dense FL2VA passes with Comfy Kitchen.")
    return result, dict(regenerateModules=len(targets), kitchenCalls=calls["kitchen"], solver="euler")
