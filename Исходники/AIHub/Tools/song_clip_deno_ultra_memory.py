"""Bound H3 scratch space during ULTRA refinement and large Deno passes."""
from contextlib import contextmanager
from functools import wraps
from types import SimpleNamespace
import os
import time

import song_clip_deno_projection as projection
import song_clip_deno_sparse as sparse


ROWS = 16384
HEADS = 8
MIB = 1024 ** 2
GIB = 1024 * MIB


def memory_plan(tokens, capacity, reserve=0):
    # BF16 H3: 5376 hidden, 28672 gated FC1, 56 x 128 heads. Allow space for
    # loaded weights, the desktop, the next layer and allocator fragmentation.
    # This is a working-set estimate, not a CUDA allocation limit.
    if capacity <= 0 or tokens * 112 * 1024 <= min(capacity * .55, capacity - reserve):
        return "native"
    if tokens * 88 * 1024 <= min(capacity * .66, capacity - reserve):
        return "bounded"
    return "staged"


def cache_pressure(tokens, capacity, reserve, cached, *, grouped=False):
    # After grouped SOL, cached tiles may fit none of the next contiguous
    # FP32 buffers. Up to three video-sized segments were added across the
    # output layer and the following input. Include audio/text as a margin.
    workspace = tokens * 5376 * 4 * (3 if grouped else 1)
    return capacity > 0 and cached + workspace > capacity - reserve


def release_unused(torch, device):
    with torch.cuda.device(device):
        torch.cuda.empty_cache()


def sage_layout(output_bytes, copies, capacity, reserve, allocated, available, ram):
    """Choose a head group and output device with QKV already allocated."""
    # The pinned KJ node packs Q, K and V if a row offset overflows int32.
    # Sage also needs int8 Q+K, fp16 V, and output. Budget those allocations
    # separately from the already live projection and from the final assembly.
    scratch = output_bytes * (6 if copies else 3)
    budget = min(capacity - reserve - allocated, available) - max(128 * MIB, output_bytes // 16)
    if scratch <= budget:
        return 56, False
    # For copied QKV, fragmented group buffers must coexist with a complete
    # result and the following projection. Leave another output-sized margin
    # while assembling on the GPU. Host assembly below does not need it.
    group_budget = budget - output_bytes if copies else budget
    for group in (28, 20, 14, 8):
        if output_bytes + scratch * group // 56 <= group_budget:
            return group, False
    # Do not compete with other programs for the last pages of host RAM.
    host = ram >= 2 * output_bytes + GIB
    workspace = budget if host else budget - output_bytes
    for group in (8, 7, 4, 2):
        if scratch * group // 56 <= workspace:
            return group, host
    # No time slicing or quality downgrade, even under pressure. The engine
    # still reports a real allocation failure if one head cannot fit.
    return 1, host


def needs_packed_copies(x):
    return (x.shape[2] - 1) * x.stride(2) >= 2**31


def choose_sage_layout(worker, x, capacity):
    torch, device = worker.torch, worker.device
    reserve = int(worker.request.get("vramReserveGb", 2) * GIB)
    copies = needs_packed_copies(x)
    if copies:
        # Comfy includes inactive allocator segments, which may not fit even
        # one contiguous KJ copy. Use driver free space after releasing SOL.
        # Budget at most one third of usable VRAM for transient attention.
        # The other two shares cover live QKV/residuals and streaming weights
        # plus the following projection. A first-block free snapshot alone
        # can greatly overstate the room available across all 50 blocks.
        free, _ = torch.cuda.mem_get_info(device)
        available = min(free, max(0, capacity - reserve) // 3)
    else:
        available = worker.memory.get_free_memory(device)
    ram = worker.memory.get_free_memory(torch.device("cpu"))
    return sage_layout(x.numel() * x.element_size(), copies, capacity, reserve,
                       torch.cuda.memory_allocated(device), available, ram)


def rowwise(forward, module, x, rows=ROWS):
    # FC1, SwiGLU, per-row quantization and FC2 have no cross-token dependencies.
    out = x.new_empty(x.shape)
    for start in range(0, len(x), rows):
        span = slice(start, start + rows)
        out[span].copy_(forward(module, x[span]))
    return out


def mlp_rows(capacity):
    # On a small GPU the fused INT8 SwiGLU projection also runs during pass one.
    # Batch only its independent rows. Never split the attention sequence or audio.
    retry = os.environ.get("LOPATA_H3_RETRY_ROWS") == "1"
    if 0 < capacity <= 8 * GIB:
        return 2048 if retry else 4096
    return 4096 if retry else ROWS


def announce_memory(torch, device, emit):
    # Called after CUDA selection, before loading the model. Never assume GPU 0.
    capacity = torch.cuda.get_device_properties(device).total_memory
    if capacity > 0:
        rows = mlp_rows(capacity)
        emit("ultra-vram", totalMiB=capacity // MIB, rows=rows if rows < ROWS else 0,
             retry=os.environ.get("LOPATA_H3_RETRY_ROWS") == "1")


@contextmanager
def first_pass_mlp(worker, rows):
    from comfy.ldm.minimax import model
    original = model.MLP.forward

    @wraps(original)
    def bounded(module, x):
        if (x.ndim != 2 or x.device != worker.device or len(x) <= rows
                or worker.torch.is_grad_enabled()):
            return original(module, x)
        return rowwise(original, module, x, rows)

    try:
        model.MLP.forward = bounded
        yield
    finally:
        model.MLP.forward = original


@contextmanager
def first_pass_sol(worker, shot, rows, emit):
    """Bound the real first-pass SOL producer, keeping all tokens and head order."""
    from comfy.ldm.minimax import model
    if not hasattr(model, "DiTBlock"):
        yield
        return
    torch, device = worker.torch, worker.device
    cuda = torch.cuda
    capacity = cuda.get_device_properties(device).total_memory
    reserve = int(worker.request.get("vramReserveGb", 2) * GIB)
    original = model.DiTBlock.forward
    retry = os.environ.get("LOPATA_H3_RETRY_ROWS") == "1"
    target = os.environ.get("LOPATA_H3_RETRY_SOL", "") if retry else ""
    scene, _, tokens = target.partition(":")
    failed_grid = int(tokens) if scene == str(shot["index"]) and tokens.isdecimal() and len(tokens) <= 10 else None

    def require_smaller_group(group):
        # A previous process may have observed more free host memory. Never
        # silently fall back to a full SOL call for the failed scene and grid.
        data = sparse.host_budget(worker, failed_grid)
        if group != sparse.MIN_GROUP and data["retryBlocker"] is None:
            data["retryBlocker"] = "unchanged-group"
        if data["retryBlocker"]:
            emit("ultra-sol-blocked", index=shot["index"], passIndex=1, tokens=failed_grid,
                 type="SolRetryUnavailable", retryPossible=False, rows=rows,
                 retryHeadsPerGroup=sparse.MIN_GROUP, **data)
            raise RuntimeError("SongClip.SolRetryUnavailable")

    if failed_grid:
        require_smaller_group(sparse.MIN_GROUP)
    grid = size = last_record = None
    evaluation = 0

    @wraps(original)
    def observe(module, x, t_emb, mod_segments, rope_freqs, transformer_options=None, attention=None):
        nonlocal grid, size, last_record, evaluation
        opts = transformer_options or {}
        index = opts.get("block_index", -1)
        if index == 0:
            evaluation += 1
        args = module, x, t_emb, mod_segments, rope_freqs, opts, attention
        if attention is None or x.device != device or torch.is_grad_enabled():
            return original(*args)
        n = len(x)
        if grid != n or index == 0:
            previous = size if grid == n else None
            size = None
            if rows < ROWS or memory_plan(n, capacity, reserve) != "native":
                # Only shrink on the same grid. Retry must change the SOL
                # workspace too, even when the allocator reports free cache.
                size = sparse.choose(worker, x, capacity, reserve, sparse.MIN_GROUP if retry else previous)
            if n == failed_grid:
                require_smaller_group(size)
            grid = n
        step = getattr(worker, "ultra_evaluation", None) or evaluation
        state = (evaluation, n, size)
        def record(kind, width, error=None):
            nonlocal last_record
            if error is None and last_record == state:
                return
            last_record = state
            fields = dict(index=shot["index"], passIndex=1, step=step, evaluation=evaluation,
                          block=index, tokens=n, solHeadsPerGroup=width, rows=rows, limit=capacity)
            for key, query in (("allocated", lambda: cuda.memory_allocated(device)),
                               ("free", lambda: cuda.mem_get_info(device)[0]),
                               ("reserved", lambda: cuda.memory_reserved(device)),
                               ("peak", lambda: cuda.max_memory_allocated(device))):
                try:
                    fields[key] = query()
                except Exception:
                    fields[key] = None
            if error is not None:
                fields.update(type="OutOfMemoryError", message=str(error),
                              **sparse.retry_policy(worker, x, width, retry))
            emit(kind, **fields)

        head = getattr(module.attn, "out_proj", None)
        with sparse.dispatch(worker, size, n, None, head, record=record):
            return original(*args)

    try:
        model.DiTBlock.forward = observe
        yield
    finally:
        model.DiTBlock.forward = original


def grouped_attention(forward, container, inputs, heads, options, host=None, group_size=HEADS):
    # Keep every position in K and V. Only divide independent heads, in order.
    # On a tighter budget, collect the answer on the host until QKV is released.
    values = [item.take() for item in inputs]
    batch, _, tokens, dim = values[0].shape
    device = values[0].device
    out = host if host is not None else values[0].new_empty((batch, tokens, heads * dim))
    for start in range(0, heads, group_size):
        end = min(start + group_size, heads)
        group = [container(value[:, start:end]) for value in values]
        result = forward(*group, end - start, **options)
        out[:, :, start * dim:end * dim].copy_(result)
        del result, group
    del values
    return out.to(device)


@contextmanager
def packed_frames(model, network, torch, device, capacity, reserve):
    # A packed frame keeps a small rotary table for every block. If the allocator
    # puts it into a freed multi-GiB video segment, that entire segment stays live.
    # Return the two temporary segments right after their respective last use.
    cls = getattr(model, "MiniMaxH3Model", None)
    pack = getattr(cls, "_embed_and_pack", None)
    audio = getattr(network, "audio_patch_proj", None)
    if pack is None or audio is None:
        yield
        return

    @wraps(pack)
    def prepare(self, video_x, audio_x, context, layout, payload, transformer_options):
        args = self, video_x, audio_x, context, layout, payload, transformer_options
        if self is not network or memory_plan(layout.seq_len, capacity, reserve) != "staged":
            return pack(*args)
        # After the video projection has been cast to model dtype, release its FP32 buffer.
        with audio.register_forward_pre_hook(lambda *_: release_unused(torch, device)):
            result = pack(*args)
        # The packed tensor has now taken the place of the video embedding.
        release_unused(torch, device)
        return result

    try:
        cls._embed_and_pack = prepare
        yield
    finally:
        cls._embed_and_pack = pack


@contextmanager
def refinement(worker, shot, emit, *, raised=False):
    from comfy.ldm.minimax import model
    torch = worker.torch
    network = worker.model.model.diffusion_model
    total = len(network.blocks)
    started = time.monotonic()
    device = worker.device
    capacity = torch.cuda.get_device_properties(device).total_memory
    rows = mlp_rows(capacity)
    block = model.DiTBlock.forward
    mlp = model.MLP.forward
    attention = model.optimized_attention
    step, plan, host = 0, None, None
    clear_next = False
    reserve = int(getattr(worker, "request", {}).get("vramReserveGb", 2) * GIB)
    speed = worker.profile == "SS12"
    use_sage = speed or (raised and worker.sage_enabled)
    kitchen = worker.profile in ("RV91", "RV91C", "RG91")
    sage = slabs = sol = sol_tokens = None

    @wraps(mlp)
    def feed_forward(module, x):
        if ((rows < ROWS or plan in ("bounded", "staged", "rows", "sage-host", "sage-grouped", "host-qkv"))
                and x.ndim == 2 and len(x) > rows and not torch.is_grad_enabled()):
            return rowwise(mlp, module, x, rows)
        return mlp(module, x)

    @wraps(attention)
    def dense(q, k, v, heads, **options):
        nonlocal host, plan, sage
        inputs = (q, k, v)
        if use_sage:
            # SOL has its own block callback. Only full attention reaches this hook.
            # Text refinement outside DiT blocks must not use this policy.
            if plan is None or (speed and step != 3):
                return attention(*inputs, heads, **options)
        elif plan not in ("bounded", "staged"):
            return attention(*inputs, heads, **options)
        carrier = model.AttentionTensorContainer
        if (heads != 56 or not options.get("skip_reshape")
                or options.get("mask") is not None or options.get("skip_output_reshape")
                or torch.is_grad_enabled() or not all(isinstance(item, carrier) for item in inputs)):
            return attention(*inputs, heads, **options)
        x = q.peek()
        if x.ndim != 4 or x.shape[1] != heads or any(item.peek().shape != x.shape for item in inputs):
            return attention(*inputs, heads, **options)
        group_size = HEADS
        if use_sage:
            if x.shape[3] != 128 or x.dtype not in (torch.float16, torch.bfloat16):
                return attention(*inputs, heads, **options)
            if raised and plan == "native" and not needs_packed_copies(x):
                return attention(*inputs, heads, **options)
            if sage is None:
                # The row policy can be native even when the real QKV stride
                # requires copies. Larger SS12 steps already trim at entry.
                if plan == "native" and needs_packed_copies(x):
                    release_unused(torch, device)
                sage = choose_sage_layout(worker, x, capacity)
            group_size, stage = sage
            if group_size == heads:
                return attention(*inputs, heads, **options)
            plan = "sage-host" if stage else "sage-grouped"
        if plan in ("staged", "sage-host"):
            shape = (x.shape[0], x.shape[2], heads * x.shape[3])
            if host is None or host.shape != shape or host.dtype != x.dtype:
                host = torch.empty(shape, dtype=x.dtype, device="cpu")
        del x
        if not speed:
            return grouped_attention(attention, carrier, inputs, heads, options, host, group_size)
        before = worker.sage_calls
        output = grouped_attention(attention, carrier, inputs, heads, options, host, group_size)
        groups = (heads + group_size - 1) // group_size
        if worker.sage_calls - before != groups:
            raise RuntimeError("SS12 refinement did not run SageAttention once for each head group.")
        worker.ss12_sage_groups.append(groups)
        return output

    @wraps(block)
    def observe(module, x, t_emb, mod_segments, rope_freqs, transformer_options=None, attention=None):
        nonlocal step, plan, clear_next, sage, host, slabs, sol, sol_tokens
        opts = transformer_options or {}
        index = opts.get("block_index", -1)
        if index == 0:
            step += 1
            if raised:
                # The workshop keeps one sampler across different spatial grids
                # and continuation windows. Re-evaluate the live budget per step.
                sage = host = None
            plan = memory_plan(len(x), capacity, reserve)
            stage_dense = (plan == "staged" and attention is None and module is not None
                           and (kitchen or (speed and step == 3) or raised))
            if (speed or raised) and plan != "native":
                plan = "rows"
            if clear_next or (speed and step == 3 and plan != "native") or (plan == "staged" and step == 1):
                release_unused(torch, device)
                clear_next = False
            previous = sol if sol_tokens == len(x) else None
            sol = None
            if plan == "rows" and attention is not None and (raised or speed and step in (1, 2)):
                sol = sparse.choose(worker, x, capacity, reserve, previous)
                if sol_tokens == len(x) and sol != previous:
                    # Memory pressure or host RAM can still mandate a layout change.
                    release_unused(torch, device)
                sol_tokens = len(x)
            else:
                sol_tokens = None
            if stage_dense:
                slabs = projection.workspace(worker, model, network, x, capacity, reserve)
                if slabs is not None:
                    plan, host = "host-qkv", None
        if slabs is not None and attention is None:
            attention = projection.callback(module.attn, model.Attention.forward, slabs, worker if speed else None)
        if sol is not None and attention is not None:
            log = worker.ss12_sol_groups[step - 1] if speed else None
            output = getattr(module.attn, "out_proj", None)
            with sparse.dispatch(worker, sol, len(x), log, output):
                result = block(module, x, t_emb, mod_segments, rope_freqs, opts, attention)
        else:
            result = block(module, x, t_emb, mod_segments, rope_freqs, opts, attention)
        done = index + 1
        if emit is not None and done > 0 and (done % 5 == 0 or done == total):
            # Report completed work, not the number of kernels queued by the CPU.
            torch.cuda.current_stream(device).synchronize()
            emit("deno-block", index=shot["index"], passIndex=2, step=step,
                 blocksDone=done, blocksTotal=total, memoryPlan=plan, tokens=len(x),
                 solHeadsPerGroup=sol,
                 sageHeadsPerGroup=projection.GROUP if speed and slabs is not None else (sage[0] if sage else None),
                 passSeconds=round(time.monotonic() - started, 3),
                 allocatedMiB=torch.cuda.memory_allocated(device) // MIB,
                 workerPeakAllocatedMiB=torch.cuda.max_memory_allocated(device) // MIB,
                 reservedMiB=torch.cuda.memory_reserved(device) // MIB)
        if done == total:
            # Text refinement before the next step shares the same attention class.
            reserved = torch.cuda.memory_reserved(device)
            if (not raised or plan != "native") and cache_pressure(
                    len(x), capacity, reserve, reserved, grouped=sol is not None):
                release_unused(torch, device)
                clear_next = True
            plan = slabs = None
        return result

    # Process-local, single-renderer hooks only during the high-resolution pass.
    # SS12 keeps SOL for the first two steps and full Sage for the third.
    try:
        model.DiTBlock.forward = observe
        model.MLP.forward = feed_forward
        if use_sage or kitchen:
            model.optimized_attention = dense
        with (packed_frames(model, network, torch, device, capacity, reserve),
              projection.limit_output(network, torch, device, capacity - reserve)):
            yield
    finally:
        model.DiTBlock.forward = block
        model.MLP.forward = mlp
        model.optimized_attention = attention
        host = slabs = None


def install(deno):
    original = deno.sample_deno_pass

    @wraps(original)
    def run(worker, lipsync, noise, guider, sampler, segment, latent, shot, offset):
        args = worker, lipsync, noise, guider, sampler, segment, latent, shot, offset
        if offset not in (0, 8) or not worker.memory.is_nvidia():
            return original(*args)
        if offset == 0:
            rows = mlp_rows(worker.torch.cuda.get_device_properties(worker.device).total_memory)
            with first_pass_sol(worker, shot, rows, deno.montage.emit):
                if rows == ROWS:
                    return original(*args)
                with first_pass_mlp(worker, rows):
                    return original(*args)
        with refinement(worker, shot, deno.montage.emit):
            return original(*args)

    deno.sample_deno_pass = run


def _legacy_pass(worker, workshop):
    from contextlib import nullcontext
    import comfy.model_management as mm
    if not mm.is_nvidia():
        return nullcontext()
    request = worker.request
    if workshop:
        # Match the renderer's own capability check, without enabling a new kernel.
        sage = bool(request["Deno"]["libraries"]) and worker.torch.cuda.get_device_capability(worker.device)[0] == 8
        reserve = request["Settings"]["VramReserveGb"]
    else:
        sage = worker.sage_patch is not None
        reserve = request.get("vramReserveGb", 2)
    view = SimpleNamespace(torch=worker.torch, device=worker.device, memory=mm, model=worker.model,
                           request={"vramReserveGb": reserve}, profile="legacy", sage_enabled=sage)
    return refinement(view, None, None, raised=True)


def install_song(motion):
    """Cover both direct and preview samplers, including per-shot switches to Turbo."""
    from weakref import ref
    original = motion.NativeMotion.__init__

    @wraps(original)
    def initialize(worker, *args, **kwargs):
        original(worker, *args, **kwargs)
        owner = ref(worker)
        sample = worker.sampler.sample

        @wraps(sample)
        def run(*values, **options):
            # The model and the backend are selected after NativeMotion.__init__.
            with _legacy_pass(owner(), workshop=False):
                return sample(*values, **options)

        worker.sampler = SimpleNamespace(sample=run)

    motion.NativeMotion.__init__ = initialize


def install_workshop(deno):
    """Large max-size references and continuation pins count even on a standard grid."""
    original = deno.ProgressiveH3.sample

    @wraps(original)
    def sample(self, item, parent, conditioning, latent):
        with _legacy_pass(self, workshop=True):
            return original(self, item, parent, conditioning, latent)

    deno.ProgressiveH3.sample = sample
