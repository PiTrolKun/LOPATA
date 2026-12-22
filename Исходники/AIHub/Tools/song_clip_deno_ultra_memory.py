"""Bound temporary tensors during ULTRA refinement. The clip, sampler and model stay intact."""
from contextlib import contextmanager
from functools import wraps
import time


ROWS = 16384
HEADS = 8
MIB = 1024 ** 2


def memory_plan(tokens, capacity):
    # BF16 H3: 5376 hidden, 28672 gated FC1, 56 x 128 heads. Allow space for
    # loaded weights, the desktop, the next layer and allocator fragmentation.
    # This is a working-set estimate, not a CUDA allocation limit.
    if capacity <= 0 or tokens * 112 * 1024 <= capacity * .55:
        return "native"
    if tokens * 88 * 1024 <= capacity * .66:
        return "bounded"
    return "staged"


def rowwise(forward, module, x, rows=ROWS):
    # FC1, SwiGLU, per-row quantization and FC2 have no cross-token dependencies.
    out = x.new_empty(x.shape)
    for start in range(0, len(x), rows):
        span = slice(start, start + rows)
        out[span].copy_(forward(module, x[span]))
    return out


def grouped_attention(forward, container, inputs, heads, options, host=None):
    # Keep every position in K and V. Only divide independent heads, in order.
    # On a tighter budget, collect the answer on the host until QKV is released.
    values = [item.take() for item in inputs]
    batch, _, tokens, dim = values[0].shape
    device = values[0].device
    out = host if host is not None else values[0].new_empty((batch, tokens, heads * dim))
    for start in range(0, heads, HEADS):
        group = [container(value[:, start:start + HEADS]) for value in values]
        result = forward(*group, HEADS, **options)
        out[:, :, start * dim:(start + HEADS) * dim].copy_(result)
        del result, group
    del values
    return out.to(device)


@contextmanager
def refinement(worker, shot, emit):
    from comfy.ldm.minimax import model
    torch = worker.torch
    network = worker.model.model.diffusion_model
    total = len(network.blocks)
    started = time.monotonic()
    device = worker.device
    capacity = torch.cuda.get_device_properties(device).total_memory
    block = model.DiTBlock.forward
    mlp = model.MLP.forward
    attention = model.optimized_attention
    step, plan, host = 0, None, None

    @wraps(mlp)
    def feed_forward(module, x):
        if plan in ("bounded", "staged", "rows") and x.ndim == 2 and len(x) > ROWS and not torch.is_grad_enabled():
            return rowwise(mlp, module, x)
        return mlp(module, x)

    @wraps(attention)
    def dense(q, k, v, heads, **options):
        nonlocal host
        inputs = (q, k, v)
        carrier = model.AttentionTensorContainer
        if (plan not in ("bounded", "staged") or heads != 56 or not options.get("skip_reshape")
                or options.get("mask") is not None or options.get("skip_output_reshape")
                or torch.is_grad_enabled() or not all(isinstance(item, carrier) for item in inputs)):
            return attention(*inputs, heads, **options)
        x = q.peek()
        if x.ndim != 4 or x.shape[1] != heads or any(item.peek().shape != x.shape for item in inputs):
            return attention(*inputs, heads, **options)
        if plan == "staged":
            shape = (x.shape[0], x.shape[2], heads * x.shape[3])
            if host is None or host.shape != shape or host.dtype != x.dtype:
                host = torch.empty(shape, dtype=x.dtype, device="cpu")
        del x
        return grouped_attention(attention, carrier, inputs, heads, options, host)

    @wraps(block)
    def observe(module, x, t_emb, mod_segments, rope_freqs, transformer_options=None, attention=None):
        nonlocal step, plan
        opts = transformer_options or {}
        index = opts.get("block_index", -1)
        if index == 0:
            step += 1
            plan = memory_plan(len(x), capacity)
            if worker.profile == "SS12" and plan != "native":
                plan = "rows"
        result = block(module, x, t_emb, mod_segments, rope_freqs, opts, attention)
        done = index + 1
        if done > 0 and (done % 5 == 0 or done == total):
            # Report completed work, not the number of kernels queued by the CPU.
            torch.cuda.current_stream(device).synchronize()
            emit("deno-block", index=shot["index"], passIndex=2, step=step,
                 blocksDone=done, blocksTotal=total, memoryPlan=plan, tokens=len(x),
                 passSeconds=round(time.monotonic() - started, 3),
                 allocatedMiB=torch.cuda.memory_allocated(device) // MIB,
                 workerPeakAllocatedMiB=torch.cuda.max_memory_allocated(device) // MIB,
                 reservedMiB=torch.cuda.memory_reserved(device) // MIB)
        if done == total:
            # Text refinement before the next step shares the same attention class.
            plan = None
        return result

    # Process-local, single-renderer hooks only during the high-resolution pass.
    # SS12 must retain its original SOL / Sage schedule and call counts.
    try:
        model.DiTBlock.forward = observe
        model.MLP.forward = feed_forward
        if worker.profile in ("RV91", "RV91C", "RG91"):
            model.optimized_attention = dense
        yield
    finally:
        model.DiTBlock.forward = block
        model.MLP.forward = mlp
        model.optimized_attention = attention
        host = None


def install(deno):
    original = deno.sample_deno_pass

    @wraps(original)
    def run(worker, lipsync, noise, guider, sampler, segment, latent, shot, offset):
        args = worker, lipsync, noise, guider, sampler, segment, latent, shot, offset
        if offset != 8 or not worker.memory.is_nvidia():
            return original(*args)
        with refinement(worker, shot, deno.montage.emit):
            return original(*args)

    deno.sample_deno_pass = run
