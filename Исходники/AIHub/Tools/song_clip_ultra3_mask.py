"""Apply the V61 outlier test after the early 2x transition, inside the last 2x resize."""

from contextlib import contextmanager
import song_clip_deno_ultra_mask as mask


@contextmanager
def local_resize(worker, stats):
    node = worker.upscaler
    cls = node.LatentResizer3D
    previous = cls.forward
    torch = worker.torch

    def resize(net, x, scale=None, target_size=None, enable_chunking=True):
        expected = (x.shape[2], x.shape[3] * 2, x.shape[4] * 2)
        if stats or scale != 2 or tuple(target_size) != expected:
            raise ValueError((scale, target_size, expected))
        primary = previous(net, x, scale, target_size, enable_chunking)
        mean, std = node._make_norm_tensors(primary.device, primary.dtype)
        alpha, measure = mask.correction_mask(torch, primary * std + mean)
        accepted = False
        result = primary
        compact = measure.get("skipped") == "non_local"
        candidate = measure
        if compact:
            alpha, candidate = mask.correction_mask(torch, primary * std + mean, compact=True)
        after = measure
        if alpha is not None:
            # The stock alternative uses half the embedding at the exact same target shape.
            # On a 2x boundary this is experimental. Reject a worsening or a non-local correction.
            secondary = previous(net, x, scale / 2, target_size, enable_chunking)
            mixed = mask.correct(torch, primary, secondary, alpha)
            _, after = mask.correction_mask(torch, mixed * std + mean)
            if after["peak"] < measure["peak"] and after["hits"] < measure["hits"]:
                result = mixed
                accepted = True
        changed = (result != primary).any(1, keepdim=True)
        outside = int((changed & (alpha == 0)).sum()) if alpha is not None else int(changed.sum())
        if outside or not torch.isfinite(result).all().item():
            raise RuntimeError("leak or invalid sample")
        stats.update(measure, compatScale=scale, accepted=accepted)
        if accepted:
            stats.update(
                touched=candidate["touched"],
                full=candidate["full"],
                afterHits=after["hits"],
                afterPeak=after["peak"],
            )
            stats.pop("skipped", None)
        else:
            stats.update(touched=0, full=0)
        return result

    cls.forward = resize
    try:
        yield
        if not stats:
            raise RuntimeError("2x V61 was not measured")
    finally:
        cls.forward = previous
