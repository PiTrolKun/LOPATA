"""Layer geometry shared with the WPF preview, in output-pixel coordinates."""

import math

import cv2
import numpy as np

from portrait import Box


def matrix(pixels, canvas, layer, fill=False):
    height, width = pixels.shape[:2]
    fitted = (max if fill else min)(canvas[0] / width, canvas[1] / height)
    scale = fitted * layer["scale"] / 100
    angle = math.radians(layer["angle"])
    cosine, sine = math.cos(angle) * scale, math.sin(angle) * scale
    flip = -1 if layer["mirror"] else 1
    axes = np.array(((cosine * flip, -sine), (sine * flip, cosine)), dtype=np.float64)
    origin = np.array(((canvas[0] - 1) / 2 + layer["x"], (canvas[1] - 1) / 2 + layer["y"]))
    translate = origin - axes @ ((width - 1) / 2, (height - 1) / 2)
    return np.column_stack((axes, translate))


def premultiply(rgba):
    result = rgba.astype(np.float32) / 255
    result[..., :3] *= result[..., 3:4]
    return result


def warp(rgba, transform, size):
    return cv2.warpAffine(rgba, transform, size, flags=cv2.INTER_LINEAR,
                          borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))


def over(bottom, top):
    return top[..., :3] + bottom * (1 - top[..., 3:4])


def bytes_rgb(frame):
    return np.ascontiguousarray(np.rint(frame * 255).clip(0, 255), dtype=np.uint8)


def clip_box(region, transform, size):
    corners = ((region.left - 1, region.top - 1), (region.right, region.top - 1),
               (region.right, region.bottom), (region.left - 1, region.bottom))
    actual = np.asarray(corners) @ transform[:, :2].T + transform[:, 2]
    left, top = np.floor(actual.min(axis=0)).astype(int)
    right, bottom = np.ceil(actual.max(axis=0)).astype(int) + 1
    return Box(max(0, int(left) & ~1), max(0, int(top) & ~1),
               min(size[0], (int(right) + 1) & ~1), min(size[1], (int(bottom) + 1) & ~1))


class Composition:
    def __init__(self, size, portrait, rgba, transforms, background=None, frame=None):
        beneath = np.broadcast_to(np.array((32, 41, 56), dtype=np.float32) / 255, (size[1], size[0], 3))
        if background is not None:
            beneath = over(beneath, warp(premultiply(background), matrix(background, size, transforms["background"], True), size))
        transform = matrix(rgba, size, transforms["portrait"])
        subject = warp(premultiply(rgba), transform, size)
        above = None
        if frame is not None:
            above = warp(premultiply(frame), matrix(frame, size, transforms["frame"]), size)
        still = over(beneath, subject)
        if above is not None:
            still = over(still, above)
        self.still = bytes_rgb(still)
        self.region = clip_box(portrait.region, transform, size)
        self.portrait = portrait
        if min(self.region.size) <= 0:
            return
        # A fixed alpha contour is retained while the original RGB facial features animate.
        self.alpha = rgba[portrait.region.slices][..., 3:4].astype(np.float32) / 65025
        self.source = portrait.image[portrait.region.slices].astype(np.float32)
        self.transform = transform.copy()
        self.transform[:, 2] += transform[:, :2] @ (portrait.region.left, portrait.region.top)
        self.transform[:, 2] -= (self.region.left, self.region.top)
        self.face = still[self.region.slices] if above is None else over(beneath, subject)[self.region.slices]
        self.above = None if above is None else above[self.region.slices]
        self.cache = {}

    def patch(self, mouth, eyes):
        key = (mouth, eyes)
        if key in self.cache:
            return self.cache[key]
        animated = self.portrait.patch(mouth, eyes)
        delta = (animated.astype(np.float32) - self.source) * self.alpha
        layer = self.face + cv2.warpAffine(delta, self.transform, self.region.size, flags=cv2.INTER_LINEAR)
        if self.above is not None:
            layer = over(layer, self.above)
        pixels = bytes_rgb(layer)
        if pixels.nbytes * len(self.cache) < 30_000_000:
            self.cache[key] = pixels
        return pixels
