"""Native Windows NAR training on short excerpts with pinned FTW weights."""

from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
import json
import os
from pathlib import Path
import sys
import time
from zipfile import ZipFile

import torch
import torch.nn.functional as F
from torch.nn.attention import SDPBackend, sdpa_kernel
from safetensors import safe_open
from safetensors.torch import save_file

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cpu_gradient_batch import cpu_gradients, create_cpu_twin


REVISION = "532edc584eb7d3f127980003462b28f07efb4791"
UPSTREAM_FILES = {
    "model.py": "2e0715c0b54fc600976f9b56fd251f9de830631c18bc5b796c1975f4befbe67d",
    "prompt.py": "63294b8b69e48621147c595f29e332b786ee45a6dd971ee93559fb50b8c2dd78",
    "lora.py": "418285b80ecaf2959837b9dd5e92652aa71beac2f2fc6606dfec5d09af39fce7",
    "vae.py": "0abe02dd1d391970761cc7232cf4fea0354277fb5da534a2e6c6a105f536f51d",
    "semantic.py": "89fd52ff030a6914457e2652f97c8315eaff4392a7ecb1ee7b14a22ad469ee30",
}
LAYERS = 38
RANK = 4
SEED = 1603


def use_upstream(package, workdir):
    source = workdir / "ruach-trainer"
    source.mkdir()
    with ZipFile(package) as archive:
        for name, digest in UPSTREAM_FILES.items():
            member = archive.getinfo("RuachStudio/lab/trainer/" + name)
            if member.file_size > 512 * 1024:
                raise ValueError("Trainer module exceeds its pinned size limit.")
            data = archive.read(member)
            if sha256(data).hexdigest() != digest:
                raise ValueError(f"Ruach trainer code does not match its pin: {name}")
            (source / name).write_bytes(data)
    sys.path.insert(0, str(source))


def load_experts(weights, should_stop):
    from model import YuE2Config, YuE2Model

    cfg = YuE2Config()
    cfg.num_hidden_layers = LAYERS
    with torch.device("meta"):
        model = YuE2Model(cfg)
    prefixes = (("ar.", "text_encoders."), ("nar.", "model.diffusion_model."))
    with safe_open(str(weights), framework="pt", device="cpu") as source:
        name_map = {
            key: local + key[len(remote):]
            for key in source.keys()
            if not key.endswith("yue2_tokenizer_json")
            for local, remote in prefixes
            if key.startswith(remote)
        }
        expected = model.state_dict()
        if set(name_map.values()) != set(expected):
            raise ValueError("The FTW AR/NAR tensors do not match the upstream 38-layer architecture.")
        values = {}
        for key, name in name_map.items():
            if should_stop():
                raise InterruptedError("Stopped while loading frozen FTW weights.")
            tensor = source.get_tensor(key)
            if tensor.dtype != torch.bfloat16 or tensor.shape != expected[name].shape:
                raise ValueError(f"Unexpected base weight type or size for {key}")
            # Fault each read-only mapped tensor on CPU before it can enter a CUDA time slice.
            values[name] = tensor.clone()
        model.load_state_dict(values, assign=True, strict=True)
    model.requires_grad_(False)
    return model


def add_nar_adapters(nar):
    from lora import LoRALinear, TARGETS

    modules = []
    for index, layer in enumerate(nar.model.layers):
        for target in TARGETS:
            group, name = target.split(".")
            parent = getattr(layer, group)
            adapter = LoRALinear(getattr(parent, name), RANK, RANK)
            adapter.ruach_key = f"diffusion_model.model.layers.{index}.{target}"
            setattr(parent, name, adapter)
            modules.append(adapter)
    return modules


class BudgetedForward(torch.nn.Module):
    """Keep Ruach's layer operations and put a pacing boundary between them."""

    def __init__(self, layer, chunk):
        super().__init__()
        self.layer = layer
        self.chunk = chunk

    def forward(self, x, cos, sin, prefix, causal, return_kv):
        layer = self.layer
        q, k, v = self.chunk(lambda: layer.self_attn.project(layer.input_layernorm(x), cos, sin))
        present = (k, v) if return_kv else None
        if prefix is not None:
            k, v = self.chunk(lambda: (torch.cat([prefix[0], k], dim=2), torch.cat([prefix[1], v], dim=2)))
        with sdpa_kernel(SDPBackend.MATH):
            x = self.chunk(lambda: x + layer.self_attn.attend(q, k, v, causal))
        x = self.chunk(lambda: x + layer.mlp(layer.post_attention_layernorm(x)))
        return x, present


class CudaLayer:
    def __init__(self, layer, device, budget):
        self.device = device
        self.budget = budget
        self.fixed = {}
        self.trainable = {}
        self.resident = None
        self.forward = BudgetedForward(layer, self.chunk)
        for name, value in layer.named_parameters():
            (self.trainable if value.requires_grad else self.fixed)[name] = value
        if list(layer.buffers()):
            raise ValueError("Update the layer staging contract for upstream buffers.")

    def chunk(self, action):
        return self.budget.run_chunk(action, lambda: torch.cuda.synchronize(self.device))

    def upload(self, tensor):
        return tensor.detach().to(self.device)

    def keep_weights(self):
        self.resident = self.stage_weights()

    def stage_weights(self):
        return {name: self.chunk(lambda: self.upload(value)) for name, value in self.fixed.items()}

    def prefix(self, x, cos, sin):
        inputs = self.chunk(lambda: tuple(self.upload(value) for value in (x, cos, sin)))
        output, (key, value) = self.call(self.resident, (*inputs, None, True, True))
        return self.chunk(lambda: (output.cpu(), (key.cpu(), value.cpu())))

    def call(self, weights, inputs):
        return torch.func.functional_call(
            self.forward, {f"layer.{key}": value for key, value in weights.items()}, inputs, strict=True
        )

    def evaluate(self, inputs, trainable, gradient=None):
        weights = self.stage_weights() if self.resident is None else self.resident.copy()
        parameters = self.chunk(lambda: tuple(self.upload(value) for value in trainable))
        weights.update(zip(self.trainable, parameters, strict=True))
        hidden, cos, sin, key, value = self.chunk(lambda: tuple(self.upload(x) for x in inputs))

        def forward():
            return self.call(weights, (hidden, cos, sin, (key, value), False, False))[0]

        if gradient is None:
            result = forward()
            return self.chunk(lambda: result.cpu())

        hidden.requires_grad_(True)
        for parameter in parameters:
            parameter.requires_grad_(True)
        output_gradient = self.chunk(lambda: self.upload(gradient))
        with torch.enable_grad():
            result = forward()
            derivatives = self.chunk(lambda: torch.autograd.grad(result, (hidden, *parameters), output_gradient))
        return self.chunk(lambda: tuple(tensor.cpu() for tensor in derivatives))


class StagedLayer(torch.autograd.Function):
    @staticmethod
    def forward(ctx, runner, hidden, cos, sin, key, value, *trainable):
        ctx.runner = runner
        ctx.save_for_backward(hidden, cos, sin, key, value, *trainable)
        return runner.evaluate((hidden, cos, sin, key, value), trainable)

    @staticmethod
    def backward(ctx, grad):
        hidden, cos, sin, key, value, *trainable = ctx.saved_tensors
        dx, *parameters = ctx.runner.evaluate((hidden, cos, sin, key, value), trainable, grad)
        return None, dx, None, None, None, None, *parameters


def append_event(path, fields):
    with path.open("a", encoding="utf-8") as stream:
        stream.write(json.dumps({"unix_seconds": time.time(), **fields}) + "\n")


def keep_used_weights(model, nar, args, device, budget, report):
    ar_layers = list(model.ar.model.layers)[-args.resident_ar_layers:]
    ar = {id(layer): CudaLayer(layer, device, budget) for layer in ar_layers}
    embedding = model.ar.model.embed_tokens.weight.detach()
    bytes_required = embedding.numel() * embedding.element_size() + sum(
        weight.numel() * weight.element_size()
        for layer in (*nar.values(), *ar.values()) for weight in layer.fixed.values()
    )
    free, total = torch.cuda.mem_get_info(device)
    if bytes_required + 1024**3 > min(args.allocator_bytes, free):
        raise ValueError("The saved resident profile needs more free video memory. Free VRAM before resuming.")
    for layer in (*nar.values(), *ar.values()):
        layer.keep_weights()

    def chunk(action):
        return budget.run_chunk(action, lambda: torch.cuda.synchronize(device))

    gpu_embedding = chunk(lambda: torch.empty_like(embedding, device=device))
    for offset in range(0, embedding.shape[0], 8192):
        source = embedding[offset:offset + 8192]
        chunk(lambda: gpu_embedding[offset:offset + len(source)].copy_(source))

    def embed(ids):
        device_ids = chunk(lambda: ids.to(device))
        value = chunk(lambda: F.embedding(device_ids, gpu_embedding))
        return chunk(lambda: value.cpu())

    def prefix_layer(layer, x, cos, sin, kv, causal, return_kv):
        if not causal or not return_kv or kv is not None:
            raise ValueError("Unexpected call to the upstream AR prefix layer.")
        if id(layer) in ar:
            return ar[id(layer)].prefix(x, cos, sin)
        return layer(x, cos, sin, None, True, True)

    model.ar._run_layer = prefix_layer
    model.ar.embed = embed
    report["resident_used_weight_bytes"] = bytes_required
    report["resident_ar_layers"] = len(ar)
    report["resident_nar_layers"] = len(nar)
    report["total_vram_bytes"] = total


def warm_up_cuda(device, allocator_bytes, quiet_seconds, should_stop, set_stage):
    if should_stop():
        raise InterruptedError("Stopped before CUDA warm-up.")
    set_stage("cuda_warmup")
    try:
        _, total = torch.cuda.mem_get_info(device)
        torch.cuda.set_per_process_memory_fraction(min(allocator_bytes / total, 1.0), device)
        with torch.cuda.device(device):
            torch.cuda.current_blas_handle()
            # First-use CUDA and autograd setup add host latency to this fixed probe.
            # Only training submissions belong to the cooperative chunk timer.
            value = torch.ones((256, 256), device=device, dtype=torch.bfloat16, requires_grad=True)
            (value @ value).float().mean().backward()
        torch.cuda.synchronize(device)
        del value
    except RuntimeError as error:
        heading = str(error).partition("\n")[0].strip().lower()
        if heading in ("cuda error: initialization error", "cuda error: system not yet initialized") and not should_stop():
            set_stage("cuda_warmup_retryable")
        raise
    # Keep the fixed probe outside the first training sampling window.
    quiet_until = time.monotonic() + quiet_seconds
    while True:
        if should_stop():
            raise InterruptedError("Stopped during CUDA warm-up.")
        remaining = quiet_until - time.monotonic()
        if remaining <= 0:
            break
        time.sleep(min(remaining, 0.05))
    set_stage("cuda_warmup_ready")


def setup_training(args, budget, should_stop, report, set_stage):
    set_stage("weights")
    model = load_experts(args.weights, should_stop)
    adapters = add_nar_adapters(model.nar)
    twin = create_cpu_twin(model) if args.cpu_per_gpu else None
    device = torch.device("cuda", args.cuda_index)
    warm_up_cuda(device, args.allocator_bytes, budget.window_seconds, should_stop, set_stage)
    runners = {id(layer): CudaLayer(layer, device, budget) for layer in model.nar.model.layers}
    if args.resident_ar_layers:
        set_stage("placement")
        print("Placing reusable AR/NAR weights on CUDA in budgeted chunks", flush=True)
        keep_used_weights(model, runners, args, device, budget, report)

    def run_layer(layer, x, cos, sin, kv, causal, return_kv):
        if causal or return_kv or kv is None:
            raise ValueError("Unexpected call to the upstream NAR layer.")
        runner = runners[id(layer)]
        return StagedLayer.apply(runner, x, cos, sin, *kv, *runner.trainable.values()), None

    model.nar._run_layer = run_layer
    params = [weight for module in adapters for weight in (module.lora_A, module.lora_B)]
    optimizer = torch.optim.AdamW(params, lr=1e-4, eps=1e-6, weight_decay=1e-2)
    return model, device, adapters, params, optimizer, twin


def prepare_sample(tokenizer, latents, tokens, style):
    from model import CODEC_OFFSET, MUSIC_END

    prefix = tokenizer.prefix_ids(style)
    ids = torch.tensor([*prefix, *(tokens + CODEC_OFFSET).tolist(), MUSIC_END], dtype=torch.long)
    x = latents[None]
    noise = torch.randn_like(x)
    t = torch.sigmoid(torch.randn(1))
    return ids, (1 - t) * x + t * noise, t.to(torch.bfloat16), noise - x


def flow_loss(model, sample, set_stage):
    ids, noisy, t, target = sample
    set_stage("ar")
    with torch.no_grad():
        embeds = model.ar.embed(ids)[None]
        cache, _ = model.ar.prefill(embeds)
        dtype = model.nar.vae2llm.weight.dtype
        if noisy.dtype != dtype:
            cache = [(key.to(dtype), value.to(dtype)) for key, value in cache]
            noisy, t = noisy.to(dtype), t.to(dtype)
    set_stage("nar_forward")
    prediction = model.nar(noisy, t, cache, ids.numel())
    return F.mse_loss(prediction.float(), target.float())


def gpu_gradient(model, sample, set_stage):
    loss = flow_loss(model, sample, set_stage)
    if not torch.isfinite(loss):
        raise ValueError("The CUDA flow loss is not finite.")
    set_stage("nar_backward")
    loss.backward()
    return loss.item()


def optimizer_step(optimizer, params, set_stage):
    set_stage("optimizer")
    grad_norm = torch.nn.utils.clip_grad_norm_(params, 1.0, error_if_nonfinite=True)
    if not grad_norm.item() > 0:
        raise ValueError("No learning signal reached the NAR LoRA parameters.")
    optimizer.step()
    return grad_norm.item()


def export_adapter(destination, adapters, report):
    from lora import state_dict

    tensors = state_dict({"nar": adapters})
    expected_count = LAYERS * 4 * 2
    if (len(tensors) != expected_count or not all(torch.isfinite(tensor).all() for tensor in tensors.values())
            or not any(torch.count_nonzero(tensor) for key, tensor in tensors.items() if key.endswith("lora_B.weight"))):
        raise ValueError("The exported adapter is incomplete, non-finite, or untrained.")
    report.update(depth=LAYERS, adapter_tensors=len(tensors))
    partial = destination.with_suffix(".part")
    save_file(tensors, str(partial), metadata={
        "base_revision": REVISION, "kind": report["kind"], "completed_steps": str(report["completed_steps"])
    })
    partial.replace(destination)


def mixed_batches(model, twin, params, optimizer, tokenizer, prepared, items, args, should_stop, workspace, set_stage,
                  save_step, *, start_epoch=0, start_window=0):
    cpu_params = []
    if twin is not None:
        names = {id(parameter): name for name, parameter in model.nar.named_parameters() if parameter.requires_grad}
        twin_parameters = dict(twin.nar.named_parameters())
        cpu_params = [twin_parameters[names[id(parameter)]] for parameter in params]

    def gather(samples, weights):
        append_event(workspace / "cpu-parallel.jsonl", {
            "stage": "cpu_gradients_start", "samples": len(samples), "intraop_threads": torch.get_num_threads()
        })
        try:
            return cpu_gradients(lambda sample: flow_loss(twin, sample, lambda _: None), cpu_params, samples,
                                 should_stop, weights)
        finally:
            append_event(workspace / "cpu-parallel.jsonl", {"stage": "cpu_gradients_end", "samples": len(samples)})

    group_size = args.cpu_per_gpu + 1
    warmed = False
    with ThreadPoolExecutor(max_workers=1, thread_name_prefix="ftw-cpu-train", initializer=torch.init_num_threads) as pool:
        for epoch in range(start_epoch, args.rounds):
            for start in range(start_window if epoch == start_epoch else 0, len(prepared), group_size):
                if should_stop():
                    raise InterruptedError("Stopped at a mixed training-step boundary.")
                batch = prepared[start:start + group_size]
                samples = [
                    prepare_sample(tokenizer, latents, tokens, items[start + ix]["caption"])
                    for ix, (latents, tokens) in enumerate(batch)
                ]
                frames = [tokens.numel() for _, tokens in batch]
                total_frames = sum(frames)
                weights = [count / total_frames for count in frames]
                optimizer.zero_grad(set_to_none=True)
                future = None
                if len(samples) > 1:
                    with torch.no_grad():
                        for cpu, shared in zip(cpu_params, params, strict=True):
                            cpu.copy_(shared)
                    if warmed:
                        future = pool.submit(gather, samples[1:], weights[1:])
                gpu_loss = gpu_gradient(model, samples[0], set_stage)
                losses = [gpu_loss]
                if len(samples) > 1:
                    set_stage("training")
                    if future is None:
                        future = pool.submit(gather, samples[1:], weights[1:])
                    grads, cpu_losses = future.result()
                    for parameter, cpu_grad in zip(params, grads, strict=True):
                        parameter.grad.mul_(weights[0]).add_(cpu_grad)
                    losses.extend(cpu_losses)
                warmed = True
                norm = optimizer_step(optimizer, params, set_stage)
                save_step(epoch, start, sum(tokens.numel() for _, tokens in batch), losses, norm)


def train_selection(args, manifest, budget, should_stop, report, workspace, set_stage, update):
    from full_track_checkpoint import load_full_checkpoint, save_full_checkpoint
    from full_track_inputs import FullTrackInputs
    from prompt import tokenizer_from_checkpoint

    items = manifest["items"]
    data_digest = sha256(json.dumps(manifest, sort_keys=True, ensure_ascii=False).encode("utf-8")).hexdigest()
    study_dir = Path(__file__).resolve().parent
    sources = ("full_track_inputs.py", "native_audio_fixture.py", "native_hybrid_probe.py", "full_track_checkpoint.py",
               "cpu_gradient_batch.py", "gpu_budget.py", "train_lora.py")
    code = {name: sha256((study_dir / name).read_bytes()).hexdigest() for name in sources}
    cache_key = sha256(json.dumps({"inputs": data_digest, "revision": REVISION, "code": code}, sort_keys=True).encode()).hexdigest()
    tracks = FullTrackInputs(args, items, workspace / "prepared" / cache_key[:24], cache_key, 0, should_stop)
    prepared = []
    try:
        for index in range(len(items)):
            latents, tokens, _, _ = tracks.read(index)
            prepared.append((latents, tokens))
            update("audio", f"Prepared excerpt {index + 1}/{len(items)}", .2 + .25 * (index + 1) / len(items))
    finally:
        tracks.close()

    model, device, adapters, params, optimizer, twin = setup_training(args, budget, should_stop, report, set_stage)
    parameter_names = {id(parameter): name for name, parameter in model.nar.named_parameters() if parameter.requires_grad}
    contract = {
        "revision": REVISION, "inputs": data_digest, "rounds": args.rounds, "rank": RANK,
        "resident_ar_layers": args.resident_ar_layers, "cpu_threads": args.cpu_threads,
        "cpu_per_gpu": args.cpu_per_gpu, "seed": SEED, "code": code,
        "parameter_names": [parameter_names[id(parameter)] for parameter in params],
    }
    checkpoint = workspace / "checkpoint.pt"
    group_size = args.cpu_per_gpu + 1
    total_steps = args.rounds * ((len(items) + group_size - 1) // group_size)
    state = load_full_checkpoint(checkpoint, contract, params, optimizer) if checkpoint.is_file() else {
        "epoch": 0, "offset": 0, "completed_steps": 0, "audio_frames": 0}
    if (not 0 <= state["epoch"] <= args.rounds or not 0 <= state["offset"] < len(items)
            or state["offset"] % group_size or not 0 <= state["completed_steps"] <= total_steps
            or (state["epoch"] == args.rounds and state["offset"] != 0)):
        raise ValueError("The saved optimizer position does not match the selected excerpts.")
    tokenizer = tokenizer_from_checkpoint(str(args.weights))

    def save_step(epoch, index, frames, losses, grad_norm):
        end = index + len(losses)
        last = end == len(items)
        state.update(epoch=epoch + int(last), offset=0 if last else end,
                     completed_steps=state["completed_steps"] + 1, audio_frames=state["audio_frames"] + frames)
        save_full_checkpoint(checkpoint, contract, params, optimizer, state)
        report.update(completed_steps=state["completed_steps"], audio_frames=state["audio_frames"], grad_norm=grad_norm)
        update("training", f"Training step {state['completed_steps']}/{total_steps}", .45 + .53 * state["completed_steps"] / total_steps)

    mixed_batches(model, twin, params, optimizer, tokenizer, prepared, items, args, should_stop, workspace, set_stage,
                  save_step, start_epoch=state["epoch"], start_window=state["offset"])
    if state["completed_steps"] != total_steps or should_stop():
        raise InterruptedError("Stopped at the last committed training step.")
    set_stage("export")
    report.update(
        completed_steps=state["completed_steps"], audio_frames=state["audio_frames"],
        gpu_peak_allocated=torch.cuda.max_memory_allocated(device),
        gpu_peak_reserved=torch.cuda.max_memory_reserved(device),
    )
    export_adapter(Path(os.environ["LOPATA_FTW_ADAPTER"]), adapters, report)
