"""Stabilized close-up editing with source lighting at the selection edge."""
import cv2 as cv
import numpy as np


SIDE = 704


def _track(selection):
    # Fit a square around the moving selection. Interpolate through fully hidden
    # frames; those frames still return their unmodified original pixels.
    path = []
    for mask in selection:
        x, y, w, h = cv.boundingRect(mask.view(np.uint8))
        path.append([x + .5*w, y + .5*h, np.log(max(w,h,1))] if w else [np.nan]*3)
    path = np.array(path, dtype=np.float64)
    visible = np.isfinite(path[:, 0])
    if not visible.any():
        raise ValueError("A close-up needs a visible selection")
    at = np.arange(len(path))
    for col in path.T:
        col[:] = np.interp(at, at[visible], col[visible])
    # Suppress frame-to-frame mask jitter, but never leave a fast-moving target
    # outside the area supplied to the model.
    smooth = cv.GaussianBlur(path, (1, 13), 1.65, borderType=cv.BORDER_REPLICATE)
    for (x, y, log_span), original in zip(smooth, path):
        displacement = np.max(np.abs(original[:2] - [x, y]))
        side = max(32., np.exp(log_span)*1.48, np.exp(original[2])*1.15 + 2*displacement)
        scale = SIDE / side
        yield np.float32([[scale, 0., SIDE/2 - x*scale],
                          [0., scale, SIDE/2 - y*scale]])


def _low(image):
    small = cv.resize(image, (88,88), interpolation=cv.INTER_AREA)
    return cv.resize(cv.GaussianBlur(small, (0,0), 2.4), (SIDE,SIDE), interpolation=cv.INTER_CUBIC)


class CloseUp:
    def __init__(self, source, selection):
        if selection is None:
            raise ValueError("A close-up needs a selection")
        self.base = source
        self.selection = selection
        self.expression = None
        self.transforms = list(_track(selection))
        self.video = np.empty((len(source), SIDE, SIDE, 3), dtype=np.uint8)
        self.mask = np.empty(self.video.shape[:3], dtype=np.uint8)
        for i, transform in enumerate(self.transforms):
            cv.warpAffine(source[i], transform, (SIDE, SIDE), dst=self.video[i],
                          flags=cv.INTER_CUBIC, borderMode=cv.BORDER_REPLICATE)
            cv.warpAffine(selection[i].view(np.uint8), transform, (SIDE, SIDE),
                          dst=self.mask[i], flags=cv.INTER_NEAREST)

    def composite(self, image, index):
        # The outer compositor also has the protected foreground and soft matte.
        # Leave it in charge of the actual fade. Match light here in crop space.
        if not self.mask[index].any():
            return self.base[index]
        if self.expression is not None:
            image = self.expression.register(image, index)
        edge = cv.distanceTransform(self.mask[index], cv.DIST_L2, 5)
        edge = np.clip(1.-edge/58., 0, 1)
        edge = (edge*edge*(3.-2.*edge))[...,None]
        generated = image.astype(np.float32)
        correction = _low(self.video[index].astype(np.float32)) - _low(generated)
        generated += np.clip(correction, -64., 64.) * edge
        inverse = cv.invertAffineTransform(self.transforms[index])
        original = self.base[index]
        h, w = original.shape[:2]
        pixels = np.clip(generated+.5, 0, 255).astype(np.uint8)
        result = cv.warpAffine(pixels, inverse, (w,h), flags=cv.INTER_CUBIC)
        return np.where(self.selection[index,...,None], result, original)
