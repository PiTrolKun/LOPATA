"""Memory policy for one serial Ideogram worker (ComfyUI 0.50.0)."""
from contextlib import contextmanager
from functools import partial


GIB = 1024 ** 3


@contextmanager
def render_budget(cuda, mm, device):
    # Comfy sees driver-free memory plus its reusable cache. The private
    # PyTorch allocator ceiling can be lower, especially on Windows.
    free, total = cuda.mem_get_info(device)
    available = min(total, free + cuda.memory_reserved(device))
    budget = available
    if cuda.get_allocator_backend() == "native":
        limit = cuda.get_per_process_memory_fraction(device)
        budget = min(available, int(limit * cuda.get_device_properties(device).total_memory))
    previous = mm.EXTRA_RESERVED_VRAM
    try:
        mm.EXTRA_RESERVED_VRAM = previous + available - budget
        yield budget
    finally:
        mm.EXTRA_RESERVED_VRAM = previous


@contextmanager
def bounded_layers(model, budget, pixels):
    # 128 latent channels per 16x16 patch. The eager INT8 path builds multiple
    # 12288-wide temporaries in each FFN. Budget about 1 KiB per image pixel
    # for the whole layer, plus headroom for buffers and weights in transit.
    if pixels * 1024 + GIB < budget:
        yield
        return
    chunk = 4096 if pixels > 3072 ** 2 and budget < 7 * GIB else 8192
    overrides = []
    try:
        # Instance-local, not a change to the installed engine or other workers.
        for layer in model.model.diffusion_model.layers:
            overrides.append((layer, vars(layer).get("forward")))
            layer.forward = partial(_bounded_block, layer, chunk)
        yield
    finally:
        for layer, previous in overrides:
            if previous is None:
                del layer.forward
            else:
                layer.forward = previous


def _project(layer, x, scale, frequencies):
    import comfy.ops as ops
    from comfy.quant_ops import ck

    attn = layer.attention
    projected = attn.qkv(layer.attention_norm1(x) * scale)
    q, k, v = projected.view(*x.shape[:2], 3, attn.num_heads, attn.head_dim).unbind(2)
    qs, _, q_stream = ops.cast_bias_weight(attn.norm_q, q, offloadable=True)
    try:
        ks, _, k_stream = ops.cast_bias_weight(attn.norm_k, k, offloadable=True)
        try:
            q, k = ck.rms_rope_split_half(q, k, frequencies, qs, ks, attn.norm_q.eps)
        finally:
            ops.uncast_bias_weight(attn.norm_k, ks, None, k_stream)
    finally:
        ops.uncast_bias_weight(attn.norm_q, qs, None, q_stream)
    return q, k, v


def _bounded_block(layer, chunk, x, attn_mask, freqs_cis, adaln_input, transformer_options):
    # Only split operations that act independently on each token. Every
    # attention query still sees all text and all image keys/values.
    import torch
    from comfy.ldm.modules.attention import AttentionTensorContainer, optimized_attention_masked

    attn = layer.attention
    scale_a, gate_a, scale_f, gate_f = layer.adaln_modulation(adaln_input).chunk(4, dim=-1)
    scale_a, scale_f = 1.0 + scale_a, 1.0 + scale_f
    gate_a, gate_f = gate_a.tanh(), gate_f.tanh()
    shape = (*x.shape[:2], attn.num_heads, attn.head_dim)
    buffers = [x.new_empty(shape) for _ in range(3)]
    for start in range(0, x.size(1), chunk):
        span = slice(start, start + chunk)
        parts = _project(layer, x[:, span], scale_a, freqs_cis[:, span])
        for buf, part in zip(buffers, parts):
            buf[:, span].copy_(part)
        del parts, buf, part
    # SDPA's workspace can exceed 1 GiB at 4096x4096. Reuse each completed
    # query slice for its result. K and V are separate and always full length.
    queries, keys, values = (buf.transpose(1, 2) for buf in buffers)
    context = buffers[0].flatten(2)
    del buffers
    for start in range(0, x.size(1), chunk):
        span = slice(start, start + chunk)
        mask = attn_mask
        if mask is not None and mask.size(-2) != 1:
            mask = mask[..., span, :]
        inputs = [AttentionTensorContainer(t) for t in (queries[:, :, span], keys, values)]
        context[:, span].copy_(optimized_attention_masked(
            *inputs, attn.num_heads, mask, skip_reshape=True,
            preferred_attention=attn.comfy_attention, transformer_options=transformer_options))
    del inputs, queries, keys, values
    output = torch.empty_like(x)
    for start in range(0, x.size(1), chunk):
        span = slice(start, start + chunk)
        residual = x[:, span] + gate_a * layer.attention_norm2(attn.o(context[:, span]))
        features = layer.feed_forward(layer.ffn_norm1(residual) * scale_f)
        output[:, span].copy_(residual + gate_f * layer.ffn_norm2(features))
    return output


def decode(vae, samples, mm, device, budget, pixels, partial):
    # On a partial load the denoiser's streamed weights and transfer buffers
    # can still occupy the space needed by the first upsampling convolution.
    if partial:
        mm.free_memory(1e30, device)
        mm.reset_cast_buffers()
    # VAE tiles are in latent units (one unit per 16 pixels). Retain the
    # normal single-pass path on small images and use overlapping tiles on
    # large ones. No resampling or reduction in native output dimensions.
    if pixels > 3072 ** 2 or (pixels > 1024 ** 2 and budget < 12 * GIB):
        tile = 32 if budget < 7 * GIB else 64
        return vae.decode_tiled(samples, tile_x=tile, tile_y=tile, overlap=tile // 4)
    return vae.decode(samples)
