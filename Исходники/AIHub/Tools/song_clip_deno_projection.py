"""Stage H3's packed projection only when it will not fit alongside the active block."""
from contextlib import contextmanager
from types import SimpleNamespace


GIB = 1024 ** 3
GROUP = 8
ROWS = 8192


def projection_bytes(tokens, element_bytes):
    return tokens * 3 * 56 * 128 * element_bytes


def needs_host(tokens, element_bytes, capacity, reserve, allocated, ram):
    # At block entry one residual is already live. Allow for its normalized copy,
    # packed QKV and the dense kernel's working space, separately from model weights.
    hidden = tokens * 5376 * element_bytes
    packed = projection_bytes(tokens, element_bytes)
    need = max(allocated, hidden) + hidden + packed + packed // 6
    return (0 < capacity and need > capacity - reserve
            and ram >= packed + max(2 * GIB, packed // 2))


def workspace(worker, model, network, x, capacity, reserve):
    torch = worker.torch
    if (torch.is_grad_enabled() or x.ndim != 2 or x.shape[1] != 5376
            or x.dtype not in (torch.float16, torch.bfloat16)):
        return None
    for block in network.blocks:
        layer = block.attn
        if (type(layer) is not model.Attention or layer.heads != 56 or layer.head_dim != 128
                or layer._forward_pre_hooks or layer._forward_hooks):
            return None
    ram = worker.memory.get_free_memory(torch.device("cpu"))
    if not needs_host(len(x), x.element_size(), capacity, reserve,
                      torch.cuda.memory_allocated(worker.device), ram):
        return None
    return x.new_empty((56 // GROUP, len(x), 3 * GROUP * 128), device="cpu")


def project(layer, x, rope_freqs, transformer_options, core, host, per_group=GROUP, rows=ROWS):
    # Quantization of the projection is per row. Keep the original module, including
    # its weight handling and any active adapter. Feed every row exactly once.
    length, hidden = x.shape
    dim = layer.head_dim
    groups, width = layer.heads // per_group, per_group * dim
    for start in range(0, length, rows):
        end = min(start + rows, length)
        qkv = layer.qkv_proj(x[start:end]).view(end - start, 3, groups, width)
        by_group = qkv.permute(2, 0, 1, 3).contiguous().view(groups, end - start, 3 * width)
        host[:, start:end].copy_(by_group)
        del qkv, by_group

    # Reuse the consumed portion of each CPU slab for its answer. The pinned attention
    # implementation still applies the original Q/K norms, rotary positions and kernel.
    answers = host.view(groups, -1)[:, :length * width].view(groups, length, width)
    for index, packed in enumerate(host):
        part = SimpleNamespace(qkv_proj=lambda _, slab=packed: slab.to(x.device),
                               out_proj=lambda data: data, heads=per_group, head_dim=dim,
                               q_norm=layer.q_norm, k_norm=layer.k_norm,
                               comfy_attention=layer.comfy_attention)
        answer = core(part, x, rope_freqs=rope_freqs, transformer_options=transformer_options)
        answers[index].copy_(answer)
        del answer, part

    # Recombine all heads before the output projection, preserving order and row tails.
    result = x.new_empty((length, hidden))
    for start in range(0, length, rows):
        end = min(start + rows, length)
        slab = answers[:, start:end].to(x.device).transpose(0, 1).reshape(end - start, -1)
        result[start:end].copy_(layer.out_proj(slab))
        del slab
    return result


def callback(layer, core, host, speed_worker=None):
    def projected(x, rope_freqs=None, transformer_options=None):
        before = speed_worker.sage_calls if speed_worker is not None else 0
        out = project(layer, x, rope_freqs, transformer_options, core, host)
        if speed_worker is not None:
            if speed_worker.sage_calls - before != len(host):
                raise RuntimeError("Missing SageAttention call in staged H3 projection.")
            speed_worker.ss12_sage_groups.append(len(host))
        return out
    return projected


def output_rows(forward, x, shift, scale, segment, torch, device, budget, rows=16384):
    # The native final layer creates two FP32 video-sized temporaries even
    # with BF16 weights. Retain the single full input to the original FP32 head.
    start, stop, index = segment
    length = stop - start
    if (length <= rows or x.ndim != 2 or x.shape[1] != 5376 or torch.is_grad_enabled()
            or shift.dtype != torch.float32 or scale.dtype != torch.float32
            or torch.cuda.memory_allocated(device) + length * x.shape[1] * 8 <= budget):
        return forward(x, shift, scale, segment)
    varying = getattr(index, "ndim", 0) > 0
    if varying and len(index) != length:
        return forward(x, shift, scale, segment)
    out = x.new_empty((length, x.shape[1]), dtype=torch.float32)
    for begin in range(start, stop, rows):
        end = min(stop, begin + rows)
        span = slice(begin - start, end - start)
        part = index[span] if varying else index
        out[span].copy_(forward(x, shift, scale, (begin, end, part)))
    return out


@contextmanager
def limit_output(network, torch, device, budget):
    layer = getattr(network, "final_layer", None)
    forward = getattr(layer, "_modulate", None)
    if forward is None or "_modulate" in vars(layer):
        yield
        return

    def apply(x, shift, scale, seg):
        return output_rows(forward, x, shift, scale, seg, torch, device, budget)

    layer._modulate = apply
    try:
        yield
    finally:
        del layer._modulate
