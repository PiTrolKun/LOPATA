"""Bound temporary tensors for the full, row-quantized H3 repair denoiser."""
from contextlib import contextmanager, ExitStack


def row_limit(total_bytes, reserve_gb, features):
    # The temporary storage of the FFN scales with the number of input rows.
    # Leave room for attention (over the complete sequence) and model weights.
    usable = max(0, total_bytes - int(reserve_gb * 1024**3))
    # Budget one tenth for a tile, allowing ten bytes per expanded
    # feature (including FP32 intermediates of the eager INT8 kernels).
    rows = (usable // 10) // (max(1, features) * 10)
    return max(1024, min(32768, rows // 1024 * 1024))


def _project(method, limit):
    def forward(x, *args, **kwargs):
        if x.ndim != 2 or x.shape[0] <= limit or args or kwargs:
            return method(x, *args, **kwargs)
        # Each projection uses one scale per input row. Keep the original
        # operation and dtype, including the final, possibly short tile.
        for start in range(0, x.shape[0], limit):
            part = method(x[start:start + limit])
            if start == 0:
                output = part.new_empty((x.shape[0], part.shape[1]))
            output[start:start + len(part)].copy_(part)
            del part
        return output
    return forward


def _rotate(method, limit):
    def apply(q, k, freqs_cis, *args, **kwargs):
        if (q.ndim != 4 or q.shape[1] <= limit or k.shape[1] != q.shape[1]
                or freqs_cis.ndim != 6 or freqs_cis.shape[1] != q.shape[1]):
            return method(q, k, freqs_cis, *args, **kwargs)
        # The positional table is precomputed for the whole clip. Never reset
        # positions at a row boundary. The original op mutates q and k in place.
        for start in range(0, q.shape[1], limit):
            span = slice(start, start + limit)
            method(q[:, span], k[:, span], freqs_cis[:, span], *args, **kwargs)
        return q, k
    return apply


def _replace(stack, obj, name, wrap, rows):
    old = getattr(obj, name)
    local = name in vars(obj)
    setattr(obj, name, wrap(old, rows))
    if local:
        stack.callback(setattr, obj, name, old)
    else:
        stack.callback(delattr, obj, name)


def fits_whole(length, features, total, free, reserve_gb):
    # Include the FP32/INT8 workspace and allocator rounding. Even on
    # an idle accelerator leave space for the next resident weight blocks.
    reserve = int(reserve_gb * 1024**3)
    budget = min(free - reserve, (total - reserve) * 3 // 5)
    return length * features * 12 <= budget


@contextmanager
def bounded_activations(native, memory):
    device = memory.get_torch_device()
    if native.lite or device.type == "cpu":
        yield
        return
    from comfy import quant_ops
    blocks = native.model.model.diffusion_model.blocks
    total = memory.get_total_memory(device)
    reserve = native.settings["VramReserveGb"]
    features = blocks[0].mlp.fc1.out_features
    checked = 0
    tiled = False
    # Wait until the sampler has placed its weights and computed the
    # real sequence length, including any padding, references and audio.
    with ExitStack() as stack:
        def prepare(block, inputs):
            nonlocal checked, tiled
            if tiled or not inputs or inputs[0].ndim != 2 or inputs[0].shape[0] <= checked:
                return
            checked = inputs[0].shape[0]
            free = memory.get_free_memory(device)
            if fits_whole(checked, features, total, free, reserve):
                native.emit("memory", loader=native.memory_mode, repair_rows=checked)
                return
            tiled = True
            rows = row_limit(total, reserve, features)
            for layer in blocks:
                _replace(stack, layer.mlp, "forward", _project, rows)
                _replace(stack, layer.attn.qkv_proj, "forward", _project, rows)
                _replace(stack, layer.attn.out_proj, "forward", _project, rows)
            _replace(stack, quant_ops.ck, "rms_rope_split_half_", _rotate, rows)
            native.emit("memory", loader=native.memory_mode, repair_rows=rows)

        hook = blocks[0].register_forward_pre_hook(prepare)
        stack.callback(hook.remove)
        yield
