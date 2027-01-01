"""Predict selected H3 block outputs from the last two full evaluations in this shot."""

from contextlib import ExitStack, contextmanager
from functools import wraps
from pathlib import Path
import itertools, sys
import torch as t
import numpy as np
from song_clip_ultra3_grid import tail


def box(H, b):
    # At K<=3 enumerating active sets is cheaper to audit than an iterative solver.
    import numpy as np

    H = np.asarray(H, "f8") + 0.1 * np.eye(len(b))
    b = np.asarray(b, "f8")
    for flags in itertools.product((0, 1, -1), repeat=len(b)):
        z = np.array(flags, "f8")
        x = z * 5.0
        free = z == 0
        if free.any():
            x[free] = np.linalg.solve(H[free][:, free], (b - H @ x)[free])
        if max(abs(x), default=0) > 5 + 1e-8:
            continue
        g = H @ x - b
        if max(abs(g[free]), default=0) < 1e-7 and max(z * g, default=0) < 1e-7:
            return x
    raise ArithmeticError("No valid box solution")


def get_basis(sigmas, k, lock, p):
    import torch as t
    from safetensors import safe_open

    # Use table and projection values directly from the source storage, never memory-map the DiT again onto VRAM.
    with safe_open(str(p), framework="pt", device="cpu") as f:
        prefix = "model.diffusion_model." if "model.diffusion_model.adaln_t_table" in f.keys() else ""
        get = lambda v: f.get_tensor(prefix + v)
        table = get("adaln_t_table").float()
        sig = sigmas[:-1].detach().cpu().float().clamp(min=1e-6)
        n = sig.numel()
        base = sig / (12.0 - 11.0 * sig)
        audio = 3.0 * base / (1.0 + 2.0 * base)
        if lock is not None:
            audio[lock.step :] = 0.0
        pos = (1.0 - t.stack((sig, audio))).clamp(0, 1) * (table.shape[0] - 1)
        ix = pos.floor().long().clamp(max=table.shape[0] - 2)
        curve = t.lerp(table[ix], table[ix + 1], (pos - ix).unsqueeze(-1))
        w = t.stack(
            [
                get(f"blocks.{i}.adaln_proj.linear.weight").reshape(3, 6, 5376, 8)[[0, 2]][:, [2, 5]]
                for i in range(50)
            ],
            dim=1,
        ).reshape(2, 100 * 5376, 8)
        # Factor the 2x8 time curve before expanding across hidden coordinates.
        dc = curve.double() - curve.double().mean(1, keepdim=True)
        w = w.double()
        gram = (dc @ (w.transpose(1, 2) @ w) @ dc.transpose(1, 2)).sum(0)
        eig, U = t.linalg.eigh(gram)
        lam = eig.flip(0)[:k].clamp_min(0)
        U = U.flip(1)[:, :k]
        good = lam > lam[0] * n * t.finfo(t.float64).eps
        alpha = U * lam.sqrt() * good
        proj = (U / lam.sqrt().clamp_min(1.0e-12) * good).T
        weights = (proj @ dc @ w.transpose(1, 2)).reshape(2, k, 100, 5376)
        active = (weights.abs().amax((0, 1, 3)) >= 1e-5).tolist()
        heads = {}
        for name in [
            "norm.weight",
            "adaln_proj.linear.weight",
            "adaln_proj.linear.bias",
            "audio_out.weight",
            "video_out.weight",
        ]:
            heads[name] = get("final_layer." + name).to(t.float32).clone()
    return weights.to(t.bfloat16), alpha, active, curve, heads


def parts(a, b, n):
    for i in range(a, b, n or b - a):
        yield slice(i, min(i + (n or b - a), b))


def blend(hist, idx):
    if len(hist) == 1:
        return [1.0]
    a, b = hist
    delta = (idx - b[0]) / (b[0] - a[0])
    return [-delta, 1.0 + delta]


def extrapolate(hist, idx, alpha, coeff, source, chunk):
    weights = blend(hist, idx)
    out = t.empty_like(source)
    for sl in parts(0, len(source), chunk):
        z = source[sl].float().clone()
        for (prev, slots), w in zip(hist, weights):
            z.add_(slots[0][sl].float(), alpha=w)
            for k, slot in enumerate(slots[1:]):
                z.add_(slot[sl].float(), alpha=float(w * coeff[k] * (alpha[idx, k] - alpha[prev, k])))
        out[sl] = z
    return out


def adjust(history, i, alpha, head, groups, k, heads):
    directions = []
    weights = blend(history, i)
    # JVP through RMSNorm, final modulation and frozen projection, sampled across each modality.
    for mod, (lo, hi, ck, rank, curve) in groups.items():
        if rank <= 0:
            continue
        y = head[lo:hi]
        cols = t.linspace(0, len(y) - 1, min(len(y), 256), device=y.device).round().long()
        x = y[cols].float()
        raw = ck["source"][cols].float()
        rhs = x - raw
        ix = cols
        z = t.zeros((k, len(x), x.shape[1]), device=x.device)
        for (j, entries), w in zip(history, weights):
            slots = entries[mod]
            rhs.add_(slots[0][ix].float(), alpha=-w)
            for d, item in enumerate(slots[1:]):
                z[d].add_(item[ix].float(), alpha=float(w * (alpha[i, d] - alpha[j, d])))
        z = t.cat([z, rhs[None]])
        inv = t.rsqrt(x.square().mean(-1, True) + 1.0e-5)
        norm = x * inv
        sm = t.nn.functional.linear(
            curve.float(), heads["adaln_proj.linear.weight"], heads["adaln_proj.linear.bias"]
        ).chunk(2)[1]
        z = (z - norm * (norm * z).mean(-1, True)) * inv
        z = z * (1.0 + sm) * heads["norm.weight"]
        directions.append(t.nn.functional.linear(z, heads[mod + "_out.weight"]).reshape(k + 1, -1))
    if not directions:
        return None
    d = t.cat(directions, 1).double()
    gram = (d @ d.T).cpu().numpy()
    return box(gram[:k, :k], gram[:k, k])


@contextmanager
def _inline_blocks(net, evaluation):
    """Comfy 426f5ee keeps its block loop inside _forward. Use its per-block API."""
    forward = net._forward
    own = "_forward" in vars(net)

    @wraps(forward)
    def run(x, timestep, context, transformer_options=None, *args, **kwargs):
        opts = {} if transformer_options is None else transformer_options
        previous = opts.get("patches_replace")
        patches = previous or {}
        dit = patches.get("dit", {})
        count = len(net.blocks)
        position = 0
        output = None

        def block(data, hooks):
            nonlocal position, output
            i = data["transformer_options"]["block_index"]
            if position != i or i >= count:
                raise RuntimeError("Unexpected inline H3 block order")
            position += 1
            if i == 0:
                output = stack.enter_context(evaluation(
                    data["img"], data["t_emb"], data["mod_segments"], data["layout"]))
            if output is None:
                # The forecast has already updated both target streams in place.
                result = {"img": data["img"]}
            else:
                patch = dit.get(("double_block", i))
                result = patch(data, hooks) if patch is not None else hooks["original_block"](data)
                if position == count:
                    output.append(result["img"])
            if position == count:
                stack.close()  # restore the native gates before the output heads
                output = None
            return result

        with ExitStack() as stack:
            opts["patches_replace"] = {**patches, "dit": {**dit, **{("double_block", i): block for i in range(count)}}}
            try:
                result = forward(x, timestep, context, opts, *args, **kwargs)
                if position != count:
                    raise RuntimeError("Missing inline H3 blocks")
                return result
            finally:
                if previous is None:
                    opts.pop("patches_replace", None)
                else:
                    opts["patches_replace"] = previous

    net._forward = run
    try:
        yield
    finally:
        if own:
            net._forward = forward
        else:
            del net._forward


@contextmanager
def predict(w, lock, sigmas, stats):
    n, k, chunk = 10, 3, 1024
    skip = (5, 6, 8)
    net = w.model.model.diffusion_model
    impl = sys.modules[net.__class__.__module__]
    old = getattr(net, "_run_blocks", None)
    if old is None and (not callable(getattr(net, "_forward", None))
                        or len(getattr(net, "blocks", ())) != 50 or not callable(getattr(impl, "_mod_gate", None))):
        raise RuntimeError("Unsupported MiniMax H3 block interface")
    lock_at = lock.step if lock else None
    applied = sigmas.clone()
    applied[7:] = tail(sigmas)
    path = Path(w.request["modelFolders"]["diffusion_models"]) / w.request["model"]
    wt, alpha, active, curve, heads = get_basis(applied, k, lock, path)
    alpha = alpha.numpy()
    wt = wt.to(w.device)
    heads = {k: v.to(w.device) for k, v in heads.items()}
    stats.update(actual=[], full=[], resets=[])
    hist = []
    coeff = np.ones(k)
    last = None

    @contextmanager
    def evaluation(h, t_emb, mod_segments, layout):
        nonlocal last, coeff
        i = len(stats["actual"]) + len(stats["full"])
        if i >= n:
            raise RuntimeError("more evals than predicted")
        w.ultra_evaluation = i + 1
        segments = []
        delta = []
        for a, b, tag in layout.segments:
            if tag not in ("audio", "video"):
                continue
            row = next(ix for start, end, ix in mod_segments if a == start and b == end)
            if t.is_tensor(row):
                if row.unique().numel() != 1:
                    raise RuntimeError("nonuniform mask requires full block")
                row = int(row.flatten()[0])
            mode = int(tag == "audio")
            e = t_emb[row // 3]
            delta.append((e - curve[mode, i].to(e)).abs().amax())
            segments.append((a, b, tag, k, e))
        residual = t.stack(delta).max()
        signature = (
            layout.signature,
            tuple((a, b, kind) for a, b, kind in layout.segments),
            bool(lock_at is not None and i >= lock_at),
        )
        if last != signature:
            hist.clear()
            coeff = np.ones(k)
            stats["resets"].append(i + 1)
        last = signature
        predicted = {}
        if i in skip and hist:
            for a, b, tag, rank, c in segments:
                predicted[tag] = extrapolate([(j, v[tag]) for j, v in hist], i, alpha, coeff, h[a:b], chunk)
        if predicted:
            for a, b, tag, rank, c in segments:
                h[a:b].copy_(predicted[tag])
            stats["actual"].append(i + 1)
            if i == skip[-1]:
                hist.clear()
            yield None

        elif i >= skip[-1]:
            # No later call can consume a prediction. Drop the previous grids
            # before entering SOL, and do not allocate another FP32 basis bank.
            # Also covers a forced full evaluation after a last-step reset.
            stats["full"].append(i + 1)
            hist.clear()
            yield []
        else:
            stats["full"].append(i + 1)
            groups = {}
            for a, b, tag, rank, c in segments:
                d = dict(
                    source=h[a:b].clone(),
                    bank=t.zeros((rank, b - a, h.shape[-1]), device=h.device, dtype=t.float32),
                )
                groups[tag] = (a, b, d, rank, c)
            index = 0
            call = impl._mod_gate

            def record(x, gate, other, packed):
                nonlocal index
                if active[index]:
                    for mod, (a, b, area, rank, _) in groups.items():
                        if rank:
                            factors = wt[int(mod == "audio"), :rank, index, None, :]
                            for sl in parts(0, b - a, chunk):
                                area["bank"][:, sl].addcmul_(factors, other[a:b][sl].unsqueeze(0))
                index += 1
                return call(x, gate, other, packed)

            result = []
            impl._mod_gate = record
            try:
                yield result
            finally:
                impl._mod_gate = call

            out, = result
            if index != 100:
                raise RuntimeError(f"{index} gate calls")
            if i >= 4 and hist:
                cc = adjust(hist, i, alpha, out, groups, k, heads)
                if cc is not None:
                    coeff = cc
            if len(hist) >= 2:
                hist.pop(0)
            slots = {}
            for mod, (a, b, part, rank, _) in groups.items():
                # Keep the FP32 subtraction, but never materialize three full
                # FP32 grids just to store a BF16 residual for the next step.
                source = part.pop("source")
                diff = t.empty_like(source, dtype=t.bfloat16)
                for sl in parts(0, b - a, chunk):
                    diff[sl].copy_(out[a:b][sl].float() - source[sl].float())
                del source
                slots[mod] = [diff] + [d.bfloat16() for d in part.pop("bank")]
            hist.append((i, slots))
        if float(residual) > 0.005:
            raise RuntimeError("H3 time embedding mismatch")

    def wrapped(h, t_emb, mod_segments, layout, transformer_options):
        with evaluation(h, t_emb, mod_segments, layout) as output:
            if output is None:
                return h
            out = old(h, t_emb, mod_segments, layout, transformer_options)
            output.append(out)
            return out

    try:
        with ExitStack() as stack:
            if old is None:
                stack.enter_context(_inline_blocks(net, evaluation))
            else:
                net._run_blocks = wrapped
            yield
        if len(stats["actual"]) + len(stats["full"]) != n:
            raise RuntimeError("Unexpected H3 solver calls")
    finally:
        if old is not None:
            net._run_blocks = old
        w.ultra_evaluation = None
        hist.clear()
