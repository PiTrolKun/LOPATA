"""Spatial grid transfer for the 10-step H3 pass. Imported after the accelerated Torch overlay."""

import torch as t
import math
from functools import lru_cache


@lru_cache(maxsize=32)
def basis(n, device, dtype):
    import torch

    x = torch.arange(n, device=device, dtype=torch.float64)
    mat = ((math.pi / n) * x[:, None] * (x[None, :] + 0.5)).cos() * math.sqrt(2 / n)
    mat[0] *= 2**-0.5
    return mat.to(dtype)


def dct(x):
    h, w = x.shape[-2:]
    return basis(h, x.device, x.dtype) @ x @ basis(w, x.device, x.dtype).T


def inverse(x):
    h, w = x.shape[-2:]
    return basis(h, x.device, x.dtype).T @ x @ basis(w, x.device, x.dtype)


def schedule(sigmas, lock):
    first = sigmas
    pos = lock.step if lock else 0
    if len(first) != 9 or not 0 <= pos <= 7:
        raise ValueError("Unexpected H3 first pass or audio switch")
    while len(first) < 11:
        k = int((first[pos:-1] - first[pos + 1 :]).argmax().item()) + pos + 1
        first = t.cat((first[:k], (first[k - 1 : k] + first[k : k + 1]) * 0.5, first[k:]))
    if not (first[1:] < first[:-1]).all():
        raise ValueError("Invalid sigma grid")
    return first


def tail(grid):
    rest = grid[7:].clone()
    start = float(rest[0])
    goal = 2 * start / (1 + start)
    rest = rest[-1] + (rest - rest[-1]) * (goal - float(rest[-1])) / float(rest[0] - rest[-1])
    rest[-1] = grid[-1]
    if not (rest[:-1] > rest[1:]).all():
        raise ValueError("Invalid sigma transfer")
    return rest


def expand(video, audio, sigma, size, seed, locked):
    v = video.float()
    dims = v.shape
    h, b = dims[-2:]
    H, W = size
    if (H, W) != (2 * h, 2 * b) or dims[0] != 1:
        raise ValueError("Expected 2x H3 transfer")
    gen = t.Generator(device=v.device).manual_seed(seed)
    old = float(sigma)
    goal = 2 * old / (1 + old)
    eps = t.randn((*dims[:-2], H, W), dtype=t.float32, device=v.device, generator=gen)
    coeff = dct(eps)
    coeff.mul_(goal)
    coeff[..., :h, :b] = dct(v) / (old + (1 - old) / 2)
    nv = inverse(coeff)
    na = audio
    if not locked:
        mul = (1.0 - goal) / max(1.0 - old, 1e-8)
        sd = math.sqrt(max(0.0, goal**2 - (old * mul) ** 2))
        na = audio * mul + sd * t.randn(audio.shape, dtype=audio.dtype, device=audio.device, generator=gen)
    if not t.isfinite(nv).all() or not t.isfinite(na).all():
        raise RuntimeError("Nonfinite H3 transfer")
    return nv.to(video), na


def split_pass(lock, stock, target):
    cut = 7
    original_switch = lock._switch_in_solver if lock else None

    def run(model, x, grid, extra_args=None, callback=None, **kw):
        base = model.inner_model.inner_model
        shapes = base.latent_shapes
        extra = dict(extra_args or {})
        if len(shapes) != 2 or len(grid) != 11:
            raise ValueError("Invalid packed H3 latent")
        mask = extra.get("denoise_mask")
        if mask is not None and (mask[..., : math.prod(shapes[0][1:])] < 1.0 - 1.0e-5).any():
            raise RuntimeError("video mask must bypass")
        lstep = lock.step if lock else 0
        oldshape = tuple(shapes[0])
        count = math.prod(oldshape[1:])
        have = lock is not None and (not lstep or cut >= lstep)

        def cb(state):
            if callback:
                callback(state)

        def take(part, state, offset, args):
            options = dict(kw, extra_args=args, callback=lambda d: cb({**d, "i": int(d["i"]) + offset}))
            if lstep and offset < lstep < offset + len(part) - 1:
                orig = lock.step
                lock.step = lstep - offset
                try:
                    return original_switch(stock, model, state, part, **options)
                finally:
                    lock.step = orig
            return stock(model, state, part, **options)

        mid = take(grid[: cut + 1], x, 0, extra)
        v = mid[..., :count].reshape(oldshape)
        a = mid[..., count:]
        if not t.isfinite(v).all():
            raise RuntimeError("unstable x_t")
        nz, newaudio = expand(v, a, grid[cut], target, (int(extra["seed"]) + 31007) % 2**63, have)
        # Comfy's callbacks, condition payload, audio mask and inverse pack share this list.
        shapes[0] = tuple(nz.shape)
        num = math.prod(shapes[0][1:])

        def repack(y, field):
            return t.cat((field.reshape(1, 1, -1), y[..., count:]), -1)

        mid = t.cat((nz.reshape(1, 1, -1), newaudio), -1)
        model.noise = repack(model.noise, t.zeros_like(nz))
        model.latent_image = repack(model.latent_image, t.zeros_like(nz))
        if mask is not None:
            extra["denoise_mask"] = repack(mask, t.ones_like(nz))
        if have and lstep:
            clean = base.latent_format.process_in(lock.target.to(mid)) * base.audio_scale()
            model.latent_image[..., num:] = clean.flatten(1).reshape(1, 1, -1)
            mask = extra["denoise_mask"] = t.ones_like(mid)
            mask[..., num:] = 0
            lock._mask_active = True
        rest = tail(grid)
        try:
            if have and lstep:
                injected = base.scale_latent_inpaint(
                    rest[:1], model.noise, model.latent_image, x=mid, denoise_mask=mask
                )
                mid[..., num:] = injected[..., num:]
            return take(rest, mid, cut, extra)
        finally:
            if lock and lstep:
                lock._mask_active = False

    run.__name__ = stock.__name__
    return run
