"""Smaller SOL workspaces for full-length H3 attention on limited devices."""
from contextlib import ExitStack, contextmanager, nullcontext
from functools import wraps


GIB = 1024 ** 3
MIN_GROUP = 14


def host_required(tokens):
    # Grouped attention collects the full result on the CPU before its final transfer.
    return 2 * tokens * 56 * 128 * 2 + GIB


def host_budget(worker, tokens):
    try:
        free = int(worker.memory.get_free_memory(worker.torch.device("cpu")))
    except Exception:
        free = None
    required = host_required(tokens)
    reason = "host-unavailable" if free is None else "host-pressure" if free < required else None
    return dict(hostFree=free, hostRequired=required, retryBlocker=reason)


def supported(torch, x):
    return (not torch.is_grad_enabled() and x.ndim == 2 and x.shape[1] == 5376
            and x.dtype in (torch.float16, torch.bfloat16))


def retry_policy(worker, x, heads, retry):
    """Only a provably smaller supported SOL workspace is a useful automatic retry."""
    data = host_budget(worker, len(x))
    if retry:
        data["retryBlocker"] = "already-retried"
    elif heads == MIN_GROUP:
        data["retryBlocker"] = "minimum-group"
    elif heads not in (28, 56) or not supported(worker.torch, x):
        data["retryBlocker"] = "unsupported-layout"
    possible = data["retryBlocker"] is None
    return dict(data, retryPossible=possible, retryHeadsPerGroup=MIN_GROUP if possible else None)


def sol_group(tokens, capacity, reserve, allocated, available, ram, limit=None):
    # The current packed residual is already live. Budget the normalized input,
    # SOL's quantized carriers, sparse tiles and full output at the next call.
    hidden = tokens * 5376 * 2
    output = tokens * 56 * 128 * 2
    budget = min(capacity - reserve - allocated, available) - hidden - GIB // 4
    work = output * 13 // 4
    if capacity <= 0 or ram < host_required(tokens):
        return None
    # Free memory can include cached segments made for the previous groups.
    # Do not expand to larger, incompatible allocations on the same grid.
    if work <= budget:
        return limit
    return min(limit or 56, 28 if work // 2 <= budget else MIN_GROUP)


def choose(worker, x, capacity, reserve, limit=None):
    torch = worker.torch
    if not supported(torch, x):
        return None
    return sol_group(len(x), capacity, reserve, torch.cuda.memory_allocated(worker.device),
                     worker.memory.get_free_memory(worker.device),
                     worker.memory.get_free_memory(torch.device("cpu")), limit)


def bootstrap(torch, start, end, tokens):
    # The first SOL call reduces K block sums across time. Changing the number of
    # heads can change CUDA reduction order. Restore only that small summary's
    # original shape and strides, never padding the actual attention sequence.
    class OriginalSize(torch.overrides.TorchFunctionMode):
        hits = 0

        def __torch_function__(self, func, types, args=(), kwargs=None):
            if (func is torch.Tensor.sum and len(args) == 2 and args[1] == 1 and not kwargs
                    and args[0].shape == (end - start, (tokens + 63) // 64, 128)
                    and args[0].dtype == torch.float32 and args[0].stride(1) == 128):
                values = args[0]
                self.hits += 1
                full = values.new_zeros((56, values.stride(0) // 128, 128))[:, :values.size(1)]
                full[start:end].copy_(values)
                return full.sum(1)[start:end].contiguous()
            return func(*args, **(kwargs or {}))

    return OriginalSize()


def grouped(kernel, chunks, tokens, rotation, norms, torch, options, size):
    # Reuse the native row producer and kernel. Replaying a frozen projection
    # trades computation for memory without storing a second QKV on the host.
    out = None
    means, scales = [], []
    for start in range(0, 56, size):
        end = start + size

        def produce(lo=start, hi=end):
            for block in chunks():
                part = block.view(-1, 3, 56, 128)[:, :, lo:hi]
                yield part.contiguous().view(-1, 3 * size * 128)

        params = dict(options)
        for key in ("kmean", "vscale"):
            if params.get(key) is not None:
                params[key] = params[key][start:end]
        first = params.get("kmean") is None or params.get("vscale") is None
        with bootstrap(torch, start, end, tokens) if first else nullcontext() as stats:
            result, mean, scale = kernel(produce, tokens, size, rotation, norms, **params)
        if first and stats.hits != 1:
            raise RuntimeError("Unexpected SOL bootstrap reduction.")
        if out is None:
            out = result.new_empty((1, tokens, 56, 128), device="cpu")
        out[:, :, start:end].copy_(result)
        means.append(mean)
        scales.append(scale)
        del result
    return out.to(rotation.device), torch.cat(means), torch.cat(scales)


@contextmanager
def output_tiles(head, tokens, rows=8192):
    # All heads have been reassembled. The final linear operation is independent
    # per row. Keep its original dtype and weight handling, including adapters.
    if (head is None or tokens <= rows or getattr(head, "in_features", None) != 7168
            or "forward" in vars(head) or getattr(head, "_forward_hooks", None) or getattr(head, "_forward_pre_hooks", None)):
        yield
        return
    original = head.forward

    def tiled(x):
        if x.shape != (tokens, 7168):
            return original(x)
        result = None
        for start in range(0, tokens, rows):
            span = slice(start, start + rows)
            part = original(x[span])
            if result is None:
                result = part.new_empty((tokens, part.shape[1]))
            result[span].copy_(part)
            del part
        return result

    head.forward = tiled
    try:
        yield
    finally:
        del head.forward


@contextmanager
def dispatch(worker, size, tokens, log, head=None, *, record=None):
    import comfy_kitchen as ck
    kernel = ck.sol_attn_chunked

    @wraps(kernel)
    def run(chunks, n, heads, rotation, norms, **options):
        if (n != tokens or heads != 56 or not callable(chunks) or options.get("token_aug") or options.get("topk_ratio")
                or options.get("coarse_gate") is not None or options.get("block_len") is not None):
            return kernel(chunks, n, heads, rotation, norms, **options)
        before = worker.sparse_calls if log is not None else 0
        if record is None:
            result = grouped(kernel, chunks, n, rotation, norms, worker.torch, options, size)
        else:
            record("ultra-sol", size or heads)
            try:
                if size is None:
                    return kernel(chunks, n, heads, rotation, norms, **options)
                result = grouped(kernel, chunks, n, rotation, norms, worker.torch, options, size)
            except worker.torch.cuda.OutOfMemoryError as error:
                try:
                    record("ultra-oom", size or heads, error)
                except Exception:
                    # A CUDA failure may also break diagnostic queries or the output channel.
                    # Preserve the original exception for the worker's outer error handler.
                    pass
                raise
        if log is not None:
            if worker.sparse_calls - before != 56 // size:
                raise RuntimeError("Missing SOL call in grouped H3 block.")
            log.append(56 // size)
        scope.enter_context(output_tiles(head, n))
        return result

    with ExitStack() as scope:
        try:
            ck.sol_attn_chunked = run
            yield
        finally:
            ck.sol_attn_chunked = kernel
