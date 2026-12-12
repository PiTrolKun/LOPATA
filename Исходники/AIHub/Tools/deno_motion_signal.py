"""Conservative motion check for a single progressive H3 shot, CPU arrays only."""
import numpy as np


def _groups(data, lag):
    """Match both margins in six bands. Return displacement in 32-cell units and correlation."""
    height, width = data.shape[-2:]
    scale = width / 32
    radius = max(2, round(2 * scale))
    lo, hi = max(radius, round(width * .10)), round(width * .31)
    bands = np.arange(6) * height // 6

    def margins(x, shift):
        strips = np.stack((x[..., lo + shift:hi + shift], x[..., width - hi + shift:width - lo + shift]))
        strips -= strips.mean(-1, keepdims=True)
        return strips

    def dot(a, b):
        rows = np.einsum("sctyx,sctyx->sy", a, b)
        return np.add.reduceat(rows, bands, axis=-1)

    first = margins(data[:, :-lag], 0)
    power = dot(first, first)
    scores = []
    for shift in range(-radius, radius + 1):
        next_group = margins(data[:, lag:], shift)
        norm = np.sqrt(np.maximum(power * dot(next_group, next_group), 1.e-8))
        scores.append(dot(first, next_group) / norm)
    scores = np.stack(scores)
    peak = np.argmax(scores, axis=0)
    center = np.clip(peak, 1, len(scores) - 2)
    left, mid, right = (np.take_along_axis(scores, (center + k)[None], axis=0)[0] for k in (-1, 0, 1))
    # Quadratic interpolation is meaningful only with a peak inside the search window.
    sharpness = 2 * mid - left - right
    valid = (peak == center) & (sharpness > 1.e-4)
    fraction = .5 * (right - left) / np.maximum(sharpness, 1.e-4)
    shift = (center + fraction - radius) / scale
    quality = mid + .25 * (right - left) * fraction
    return np.where(valid, shift, 0.), np.where(valid, quality, 0.)


def _measure(data, lag):
    # Transposing exchanges the roles of the margins and bands for vertical moves.
    return np.stack([_groups(data, lag), _groups(data.swapaxes(-2, -1), lag)])


def _suspects(anchor, current):
    """A pair of moving bands borders a slower band on both sides after scaling."""
    suspects = set()
    # The signs may agree (pan) or differ (zoom). Confirm the same directions on the next step.
    for axis, (moves, scores) in enumerate(current):
        previous, confidence = anchor[axis]
        for band in range(1, 5):
            for direction in (-1, 1):
                nearby = band - direction
                target = band + direction
                ref = moves[:, band]
                sign = np.sign(ref)
                if (scores[:, [nearby, band, target]].min() < .40
                        or confidence[:, [band, target]].min() < .35
                        or np.any(abs(ref) < .25)
                        or np.any(abs(ref - moves[:, nearby]) > .20)
                        or np.any(previous[:, band] * sign <= 0)):
                    continue
                motion = moves[:, target] * sign
                if np.any(motion < -.05) or np.any(motion >= .5 * abs(ref)):
                    continue
                initial = (previous[:, band] - previous[:, target]) * sign
                growth = abs(ref) - motion - initial
                if growth.min() > 0 and growth.mean() >= .5:
                    suspects.add((axis, band, target, *sign))
    return suspects


def _signature(data):
    # Retain a small, independent copy, never a view into an entire callback tensor.
    sample = data[:, ::4]
    detail = np.array([np.std(np.diff(sample, axis=k)) for k in (1, 2, 3)])
    c, t, h, w = sample.shape
    pooled = sample[:, :, :h // 4 * 4, :w // 4 * 4].reshape(c, t, h // 4, 4, w // 4, 4)
    return pooled.mean(axis=(3, 5)), detail


def _read(video):
    x = np.asarray(video)
    if (x.ndim != 5 or x.shape[0] != 1 or not x.shape[1] or min(x.shape[2:]) < 16
            or x.dtype.kind != "f" or not np.isfinite(x).all()):
        return None
    data = x[0, :, 2:-2].astype(np.float32, copy=False)
    rms = np.sqrt(np.mean(data * data, axis=(1, 2, 3), keepdims=True))
    return data, data / np.maximum(rms, 1.e-5), min(10, data.shape[1] // 3)


class MotionSignal:
    """One instance per shot. Observe in step order, then compare a single alternate final."""
    def __init__(self):
        self._reset()

    def _reset(self):
        self._shape = self._last = self._anchor = self._baseline = None
        self._pending = set()

    def observe(self, video):
        self._baseline = None
        sample = _read(video)
        if sample is None:
            self._reset()
            return False
        data, normalized, lag = sample
        if data.shape != self._shape:
            old = self._shape
            advancing = (old is not None and old[:2] == data.shape[:2]
                         and old[2] < data.shape[2] and old[3] < data.shape[3])
            self._anchor = self._last if advancing else None
            self._shape = data.shape
            self._pending.clear()
        # Compare with the last result before enlargement. A single noisy step must not fire.
        self._last = _measure(normalized, lag)
        if self._anchor is None:
            return False
        suspects = _suspects(self._anchor, self._last)
        confirmed = self._pending & suspects
        self._pending = suspects
        if not confirmed:
            return False
        self._baseline = (confirmed, _signature(data), _measure(normalized, lag // 2))
        return True

    def improved(self, video):
        if self._baseline is None:
            return False
        sample = _read(video)
        if sample is None or sample[0].shape != self._shape:
            return False
        data, normalized, lag = sample
        confirmed, (layout, detail), short = self._baseline
        replacement, energy = _signature(data)
        if (np.mean((layout - replacement) ** 2) > .01 * np.mean(layout ** 2)
                or np.any(energy < .90 * detail) or np.any(energy > 1.15 * detail)):
            return False
        candidate = _measure(normalized, lag)
        if _suspects(self._anchor, candidate) - confirmed:
            return False
        # Reject a gain from slowing the reference, losing texture, or moving past it.
        for original, trial in ((self._last, candidate), (short, _measure(normalized, lag // 2))):
            for axis, ref, target, *_ in confirmed:
                old, confidence = original[axis]
                new, quality = trial[axis]
                windows = [ref, target]
                if (min(quality[:, windows].min(), confidence[:, windows].min()) < .35
                        or (confidence[:, windows] - quality[:, windows]).max() > .10
                        or np.any(abs(old[:, ref] - new[:, ref]) > .08)):
                    return False
                before = abs(old[:, ref] - old[:, target])
                after = abs(new[:, ref] - new[:, target])
                gain = (new[:, target] - old[:, target]) * np.sign(old[:, ref])
                if (np.any(after > before + .03) or (before - after).mean() < .04
                        or gain.mean() < .04 or np.any(abs(new[:, target]) > abs(new[:, ref]) + .10)):
                    return False
        return True
