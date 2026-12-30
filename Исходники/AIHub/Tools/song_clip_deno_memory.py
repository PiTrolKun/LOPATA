"""Limit scratch space for large eager INT8 projections in the Deno render process."""
from functools import wraps
from pathlib import Path
import runpy
import sys


MAX_DEVICE_BYTES = 8 * 1024**3
BLOCK_BYTES = 128 * 1024**2  # INT32 accumulator, excluding output and kernel scratch


def block_rows(columns, budget=BLOCK_BYTES):
    # Match the CUDA kernel's row alignment. The original kernel pads the final tail.
    return max(32, budget // (columns * 4 * 32) * 32)


def project_blocks(x, weight, weight_scale, rows, options):
    import torch
    from comfy_kitchen.backends.eager import quantization as kernels
    from comfy_kitchen.tensor.int8_utils import _build_hadamard

    # Pack the weight only once. H3's fc1 would otherwise transpose ~147 MiB per block.
    packed = weight.T.contiguous()
    scales = weight_scale.to(device=x.device, dtype=torch.float32).reshape(1, -1).expand(1, weight.shape[0])
    group = options.get("convrot_groupsize", 256)
    rotation = _build_hadamard(group, x.device, x.dtype) if options.get("convrot") else None
    output = x.new_empty((x.shape[0], weight.shape[0]), dtype=options.get("out_dtype", torch.bfloat16))
    bias = options.get("bias")
    if bias is not None:
        bias = bias.to(output).reshape(1, -1)

    # Rowwise quantization and rotation are independent of neighbouring tokens.
    # Keep both the INT32 accumulator and the FP32 scale product local to one block.
    for start in range(0, x.shape[0], rows):
        block = x[start:start + rows]
        if rotation is None:
            values, factors = kernels.quantize_int8_rowwise(block)
        else:
            values, factors = kernels.quantize_and_rotate_rowwise(block, rotation, group)
        products = kernels.mm_int8(values, packed)
        scaled = factors * scales
        scaled.mul_(products)
        target = output[start:start + rows]
        target.copy_(scaled)
        if bias is not None:
            target.add_(bias)
        del values, factors, products, scaled
    return output


def install(eager, torch, device, emit):
    if device.type != "cuda" or torch.version.hip is not None:
        return False
    capacity = torch.cuda.get_device_properties(device).total_memory
    if not 0 < capacity <= MAX_DEVICE_BYTES:
        return False
    original = getattr(eager, "int8_linear", None)
    if original is None or getattr(original, "_lopata_blocked", False):
        return False
    announced = False

    @wraps(original)
    def bounded(x, weight, weight_scale, *args, **options):
        nonlocal announced
        # Only the plain matrix path used by H3. Leave fused and training calls alone.
        if (args or x.ndim != 2 or weight.ndim != 2 or x.device != device
                or not x.is_contiguous() or torch.is_grad_enabled() or weight.device != device
                or weight.dtype != torch.int8 or weight.shape[0] == 0 or x.shape[1] != weight.shape[1]
                or weight_scale.numel() not in (1, weight.shape[0])
                or options.get("input_act") is not None or options.get("residual") is not None):
            return original(x, weight, weight_scale, *args, **options)
        rows = block_rows(weight.shape[0])
        if x.shape[0] <= rows:
            return original(x, weight, weight_scale, **options)
        if not announced:
            emit("stage", stage="deno-int8-blocks", capacityBytes=capacity, blockBytes=BLOCK_BYTES,
                 rows=rows, tokens=x.shape[0], columns=weight.shape[0])
            announced = True
        return project_blocks(x, weight, weight_scale, rows, options)

    # The registry resolves a function on its selected backend at dispatch time.
    # This process runs one job. Do not change torch, the registry order or files on disk.
    bounded._lopata_blocked = True
    eager.int8_linear = bounded
    return True


def main():
    tools = Path(__file__).resolve().parent
    sys.path.insert(0, str(tools))
    sys.argv = sys.argv[1:]
    large_grid = sys.argv[0] == "--large-grid"
    if large_grid:
        sys.argv = sys.argv[1:]
    script = Path(sys.argv[0]).name
    if script in ("song_clip_deno_preview.py", "song_clip_live_preview.py"):
        script = sys.argv[1]
    if large_grid:
        if script not in ("song_clip_deno.py", "song_clip_deno_sol.py", "song_clip_deno_turbo.py",
                          "song_clip_deno_codecopsd.py", "song_clip_deno_scene_turbo.py"):
            raise ValueError("Unexpected renderer for large Deno grid.")
        import song_clip_motion
        import song_clip_deno_ultra_memory
        song_clip_deno_ultra_memory.install_song(song_clip_motion)
    elif script == "h3_worker.py":
        # Workshop has its own loader. Its references and continuation can
        # exceed the dense scratch budget even without a raised background.
        import h3_deno
        import song_clip_deno_ultra_memory
        song_clip_deno_ultra_memory.install_workshop(h3_deno)
        runpy.run_path(sys.argv[0], run_name="__main__")
        return

    import h3_memory
    initialize = h3_memory.initialize_memory

    def with_blocks(settings, emit):
        # Leave native host initialization before PyTorch and device selection intact.
        result = initialize(settings, emit)
        import comfy.model_management as mm
        if mm.is_nvidia():
            import torch
            from comfy_kitchen.backends import eager
            device = mm.get_torch_device()
            if script in ("song_clip_deno_ultra.py", "song_clip_ultra3.py") and device.type == "cuda":
                song_clip_deno_ultra_memory.announce_memory(torch, device, emit)
            install(eager, torch, device, emit)
        return result

    h3_memory.initialize_memory = with_blocks
    if script in ("song_clip_deno_ultra.py", "song_clip_ultra3.py"):
        import song_clip_deno
        import song_clip_deno_ultra_memory
        song_clip_deno_ultra_memory.install(song_clip_deno)
    runpy.run_path(sys.argv[0], run_name="__main__")


if __name__ == "__main__":
    main()
