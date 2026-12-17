"""V61. Correct local H3 latent outliers before the final FL2VA pass."""

from contextlib import contextmanager


def correction_mask(torch, denormalized):
    # The window is spatial, in latent pixels. Keep its size independent of orientation.
    if (denormalized.ndim != 5 or tuple(denormalized.shape[:2]) != (1, 24)
            or tuple(denormalized.shape[-2:]) not in ((72, 128), (128, 72))):
        raise ValueError("Unexpected ULTRA latent shape.")
    ops = torch.nn.functional
    energy = denormalized.float().square().mean(1).sqrt()[0]
    if not torch.isfinite(energy).all().item():
        raise RuntimeError("The H3 upscaler produced a non-finite latent.")
    scores = ops.avg_pool2d(energy.unsqueeze(1), (7, 10), stride=1)
    hits = scores >= 1.8
    stats = dict(peak=scores.max().item(), hits=int(hits.sum().item()),
                 voxels=energy.numel(), touched=0, full=0)
    if not stats["hits"]:
        return None, stats
    selected = ops.max_pool2d(ops.pad(hits.float(), (9, 9, 6, 6)), (7, 10), stride=1)
    volume = selected[:, 0][None, None]
    # Preserve the core and feather the boundary in space and time.
    region = ops.max_pool3d(volume, (5, 17, 17), stride=1, padding=(2, 8, 8))
    alpha = ops.avg_pool3d(ops.pad(region, (4, 4, 4, 4, 1, 1), mode="replicate"), (3, 9, 9), stride=1)
    stats.update(touched=int((alpha > 0).sum().item()), full=int((alpha == 1).sum().item()))
    if not 0 < stats["full"] <= stats["touched"] < .25 * stats["voxels"]:
        raise RuntimeError("ULTRA V61 refused a non-local correction "
                           f"({stats['touched']} of {stats['voxels']} positions, limit <25%).")
    return alpha, stats


def correct(torch, primary, alternative, weights):
    if (primary.shape != alternative.shape or primary.dtype != alternative.dtype
            or not torch.isfinite(alternative).all().item()):
        raise RuntimeError("Invalid secondary H3 upscaler result.")
    mixed = torch.lerp(primary.float(), alternative.float(), weights).to(primary.dtype)
    return torch.where(weights == 0, primary, torch.where(weights == 1, alternative, mixed))


@contextmanager
def local_resize(worker, stats):
    """The node normalizes internally. Intervene only inside this one node call."""
    node = worker.upscaler
    resizer = node.LatentResizer3D
    forward = resizer.forward

    def resize(net, x, scale=None, target_size=None, enable_chunking=True):
        expected = (x.shape[2], x.shape[3] * 4, x.shape[4] * 4)
        if stats or scale != 4 or tuple(target_size) != expected:
            raise RuntimeError("ULTRA V61 requires a single fourfold spatial resize.")
        primary = forward(net, x, scale, target_size, enable_chunking)
        mean, std = node._make_norm_tensors(primary.device, primary.dtype)
        weights, measured = correction_mask(worker.torch, primary * std + mean)
        stats.update(measured)
        if weights is None:
            return primary
        # The second branch changes the scale embedding, never the output dimensions.
        alternate = forward(net, x, 2., target_size, enable_chunking)
        return correct(worker.torch, primary, alternate, weights)

    resizer.forward = resize
    try:
        yield
        if not stats:
            raise RuntimeError("ULTRA V61 did not run inside the H3 upscaler.")
    finally:
        resizer.forward = forward
