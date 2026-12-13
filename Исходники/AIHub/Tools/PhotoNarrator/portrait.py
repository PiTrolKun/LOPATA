"""Static image and small precomputed patches for speech and blinks."""

from dataclasses import dataclass
import math

import cv2
import numpy as np

MOUTH_LEVELS = 24
EYE_LEVELS = 12


@dataclass(frozen=True)
class Box:
    left: int
    top: int
    right: int
    bottom: int

    @property
    def slices(self):
        return np.s_[self.top:self.bottom, self.left:self.right]

    @property
    def size(self):
        return self.right - self.left, self.bottom - self.top

    def inside(self, outer):
        return Box(self.left - outer.left, self.top - outer.top,
                   self.right - outer.left, self.bottom - outer.top)


def feature_box(left, top, right, bottom, size):
    box = Box(max(0, math.floor(left)), max(0, math.floor(top)),
              min(size[0], math.ceil(right) + 1), min(size[1], math.ceil(bottom) + 1))
    if min(box.size) < 3:
        raise ValueError("The feature area is too small or outside the image.")
    return box


def merge_boxes(boxes):
    return Box(min(box.left for box in boxes) & ~1,
               min(box.top for box in boxes) & ~1,
               (max(box.right for box in boxes) + 1) & ~1,
               (max(box.bottom for box in boxes) + 1) & ~1)


@dataclass
class Feature:
    box: Box
    frames: list[np.ndarray]


@dataclass
class Portrait:
    image: np.ndarray
    mouth: Feature
    eyes: list[Feature]
    region: Box

    def patch(self, mouth, blink):
        block = self.image[self.region.slices].copy()
        block[self.mouth.box.inside(self.region).slices] = self.mouth.frames[mouth]
        for eye in self.eyes:
            block[eye.box.inside(self.region).slices] = eye.frames[blink]
        return block


def coordinates(box):
    y, x = np.mgrid[box.top:box.bottom, box.left:box.right].astype(np.float32)
    return x, y


def along_feature(x, left, right, middle_offset=0):
    width = right[0] - left[0]
    t = np.clip((x - left[0]) / width, 0, 1)
    taper = np.sin(np.pi * t).clip(0, 1) ** 0.75
    center = left[1] + t * (right[1] - left[1]) + middle_offset * taper
    return center, taper


def remap_vertical(patch, x, source_y, box):
    return cv2.remap(patch, (x - box.left).astype(np.float32),
                     (source_y - box.top).astype(np.float32),
                     cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)


def blend(source, color, alpha):
    weight = np.asarray(alpha, dtype=np.float32)[..., None]
    return np.rint(source * (1 - weight) + np.asarray(color) * weight).clip(0, 255).astype(np.uint8)


def speech_mouth(image, size, annotation, sx, sy):
    left, middle, right = [(x * sx, y * sy) for x, y in annotation["points"]]
    if not 0 <= left[0] < middle[0] < right[0] < size[0] or not all(0 <= p[1] < size[1] for p in (left, middle, right)):
        raise ValueError("Mark the two ends of the lips and a point between them.")
    width = right[0] - left[0]
    height = annotation["opening"] * sy
    if not 1 <= height <= width * 0.70:
        raise ValueError("Mouth opening is outside the supported range.")
    upper, lower = width * .26, width * .46
    box = feature_box(left[0] - 2, min(left[1], middle[1], right[1]) - upper - 4,
                      right[0] + 2, max(left[1], middle[1], right[1]) + lower + 4, size)
    x, y = coordinates(box)
    middle_offset = middle[1] - np.interp(middle[0], [left[0], right[0]], [left[1], right[1]])
    seam, taper = along_feature(x, left, right, middle_offset)
    patch = image[box.slices]
    mouth_color = np.array(annotation.get("color", [48, 21, 22]), dtype=np.float32)
    frames = [patch]
    for level in range(1, MOUTH_LEVELS + 1):
        gap = height * level / MOUTH_LEVELS * taper
        top = seam - .23 * gap
        bottom = seam + .77 * gap
        above = np.clip((y - seam + upper) / np.maximum(top - seam + upper, 1), 0, 1)
        below = np.clip((seam + lower - y) / np.maximum(seam + lower - bottom, 1), 0, 1)
        source_y = y + np.where(y < seam, .23 * gap * above, -.77 * gap * below)
        warped = remap_vertical(patch, x, source_y, box)
        inside = np.clip(np.minimum(y - top + .32, bottom - y + .32), 0, 1) * np.minimum(gap, 1)
        light = .78 + .45 * np.clip((y - top) / np.maximum(gap, 1), 0, 1)
        frames.append(blend(warped, mouth_color * light[..., None], inside))
    return Feature(box, frames)


def speech_eye(image, size, annotation, sx, sy):
    left, right = [(x * sx, y * sy) for x, y in annotation["points"]]
    above, below = (v * sy for v in annotation["depth"])
    width = right[0] - left[0]
    if not 0 <= left[0] < right[0] < size[0] or not all(0 <= p[1] < size[1] for p in (left, right)):
        raise ValueError("Place eye corners inside the image.")
    if min(above, below) <= 0 or max(above, below) >= width:
        raise ValueError("Measure the height of the eye opening.")
    box = feature_box(left[0] - 2, min(left[1], right[1]) - above * 2.4 - 3,
                      right[0] + 2, max(left[1], right[1]) + below * 2.4 + 3, size)
    x, y = coordinates(box)
    seam, taper = along_feature(x, left, right)
    original_top = seam - above * taper
    original_bottom = seam + below * taper
    patch = image[box.slices]
    frames = [patch]
    for level in range(1, EYE_LEVELS + 1):
        closure = level / EYE_LEVELS * .96
        move_upper = (above + below) * .85 * closure * taper
        move_lower = (above + below) * .15 * closure * taper
        top, bottom = original_top + move_upper, original_bottom - move_lower
        upper_weight = np.clip((y - original_top + above * 1.4) /
                               np.maximum(top - original_top + above * 1.4, .1), 0, 1)
        lower_weight = np.clip((original_bottom + below * 1.4 - y) /
                               np.maximum(original_bottom + below * 1.4 - bottom, .1), 0, 1)
        eye_y = original_top + (y - top) / np.maximum(bottom - top, .1) * (original_bottom - original_top)
        source_y = np.where(y < top, y - move_upper * upper_weight,
                            np.where(y > bottom, y + move_lower * lower_weight, eye_y))
        source_y = np.where(taper > 0, source_y, y)
        frames.append(remap_vertical(patch, x, source_y, box))
    return Feature(box, frames)


def shape_mask(box, center, radii):
    mask = np.zeros((box.size[1], box.size[0]), np.uint8)
    xy = tuple(round(v * 16) for v in (center[0] - box.left, center[1] - box.top))
    axes = tuple(max(1, round(r * 16)) for r in radii)
    cv2.ellipse(mask, xy, axes, 0, 0, 360, 255, -1, cv2.LINE_AA, shift=4)
    return mask.astype(np.float32) / 255


def painted_feature(image, size, annotation, sx, sy, is_eye, source_closed=None):
    cx, cy = (annotation["center"][0] * sx, annotation["center"][1] * sy)
    rx, ry = (annotation["radii"][0] * sx, annotation["radii"][1] * sy)
    left, top, right, bottom = (v * s for v, s in zip(annotation["erase"], [sx, sy, sx, sy]))
    if min(rx, ry) <= 0 or not 0 <= left < right <= size[0] or not 0 <= top < bottom <= size[1]:
        raise ValueError("Place the illustrated feature and its outline inside the image.")
    box = feature_box(min(left, cx - rx) - 5, min(top, cy - ry) - 5,
                      max(right, cx + rx) + 5, max(bottom, cy + ry) + 5, size)
    x, y = coordinates(box)
    patch = image[box.slices]
    intensity = patch[..., :3].astype(np.float32).mean(axis=-1)
    ink = (x >= left) & (x <= right) & (y >= top) & (y <= bottom) & (intensity < 151)
    mask = cv2.dilate(ink.astype(np.uint8), np.ones((3, 3), np.uint8))
    # Fill just the old line with nearby flat artwork. Keep the nose and whiskers.
    clean = cv2.inpaint(patch, mask, 4, cv2.INPAINT_TELEA)
    frames = []
    levels = EYE_LEVELS if is_eye else MOUTH_LEVELS
    for level in range(levels + 1):
        if source_closed is not None and level == 0:
            frames.append(patch)
            continue
        opening = 1 - level / levels if is_eye else level / levels
        if source_closed:
            opening = level / levels
        if opening == 0 and source_closed is None:
            frames.append(patch)
            continue
        ellipse = shape_mask(box, (cx, cy), (rx * (.73 + opening * .27), max(.5, ry * opening)))
        color = [98, 53, 25] if is_eye else [102, 47, 28]
        animated = blend(clean, color, ellipse)
        if is_eye and opening > .35:
            light = shape_mask(box, (cx - rx * .25, cy - ry * opening * .32),
                               (rx * .14, ry * opening * .16))
            animated = blend(animated, [255, 230, 177], light * min((opening - .35) * 2.5, 1))
        strength = level / levels if source_closed is not None else opening
        frames.append(blend(patch, animated, min(strength * (3 if is_eye else 4), 1)))
    return Feature(box, frames)


def adjusted_feature(image, mark, is_eye, drawn, closed=False):
    """Animate in the plane selected in the editor, then put the patch back."""
    x, y = mark["x"], mark["y"]
    width, height = mark["width"], mark["height"]
    angle = math.radians(mark["angle"])
    cosine, sine = math.cos(angle), math.sin(angle)
    if not all(math.isfinite(v) for v in (x, y, width, height, angle)) or min(width, height) < 3:
        raise ValueError("Invalid feature geometry.")
    radius_x, radius_y = width / 2, height / 2
    axis = np.array(((cosine, sine), (-sine, cosine)), dtype=np.float64)
    bounds = np.abs(axis.T) @ (radius_x, radius_y)
    size = (image.shape[1], image.shape[0])
    region = feature_box(x - bounds[0] - 2, y - bounds[1] - 2, x + bounds[0] + 2, y + bounds[1] + 2, size)
    # Cap the working tile independently of the selected area of a large image.
    ratio = min(1., 640 / max(width, height))
    radius_x *= ratio
    radius_y *= ratio
    px, py = math.ceil(radius_x) + 6, math.ceil(radius_y) + 6
    local_size = (px * 2 + 1, py * 2 + 1)
    axis *= ratio
    offset = np.array((px, py)) - axis @ (x - region.left, y - region.top)
    to_local = np.column_stack((axis, offset))
    source = image[region.slices]
    tile = cv2.warpAffine(source, to_local, local_size, flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    if drawn:
        definition = {"center": [px, py], "radii": [radius_x * .91, radius_y * .82],
                      "erase": [px - radius_x * .98, py - radius_y * .88, px + radius_x * .98, py + radius_y * .88]}
        effect = painted_feature(tile, local_size, definition, 1, 1, is_eye,
                                 source_closed=closed if is_eye else None)
    elif is_eye:
        span = max(1.5, radius_x * .84)
        depth = max(.5, min(span * .7, radius_y * .58))
        effect = speech_eye(tile, local_size, {"points": [[px - span, py], [px + span, py]],
                                             "depth": [depth, depth]}, 1, 1)
    else:
        span = max(1.5, radius_x * .88)
        depth = max(1, min(span, radius_y * .68))
        # Sample the original lip gap. A fully closed mouth still needs a dark interior.
        center = tile[max(0, py - 1):py + 2, max(0, px - 2):px + 3]
        color = np.minimum(np.quantile(center.reshape(-1, 3), .25, axis=0), [74, 36, 40]).tolist()
        effect = speech_mouth(tile, local_size, {"points": [[px-span, py], [px, py], [px+span, py]],
                                                "opening": depth, "color": color}, 1, 1)
    xx, yy = coordinates(effect.box)
    dist = np.sqrt(((xx - px) / max(radius_x, 1)) ** 2 + ((yy - py) / max(radius_y, 1)) ** 2)
    weight = np.clip((1 - dist) * 5, 0, 1)[..., None]
    tile_area = tile[effect.box.slices].astype(np.float32)
    inverse = cv2.invertAffineTransform(to_local)
    inverse[:, 2] += inverse[:, :2] @ (effect.box.left, effect.box.top)
    frames = [source]
    for frame in effect.frames[1:]:
        delta = (frame.astype(np.float32) - tile_area) * weight
        mapped = cv2.warpAffine(delta, inverse, region.size, flags=cv2.INTER_LINEAR)
        frames.append(np.rint(source + mapped).clip(0, 255).astype(np.uint8))
    return Feature(region, frames)


def prepare(pixels, annotation):
    cv2.setNumThreads(1)
    size = (pixels.shape[1], pixels.shape[0])
    if list(size) != annotation["size"]:
        raise ValueError("The saved markings are for a different image size.")
    image = np.ascontiguousarray(pixels[..., :3])
    if "features" in annotation:
        specs = annotation["features"]
        drawn = annotation.get("style") == "illustration"
        mouth = adjusted_feature(image, specs[0], False, drawn)
        eyes = [adjusted_feature(image, mark, True, drawn, annotation.get("eyeState") == "closed")
                for mark in specs[1:] if mark["enabled"]]
    elif annotation.get("style", "photo") == "illustration":
        mouth = painted_feature(image, size, annotation["mouth"], 1, 1, is_eye=False)
        eyes = [painted_feature(image, size, eye, 1, 1, is_eye=True) for eye in annotation.get("eyes", [])]
    else:
        mouth = speech_mouth(image, size, annotation["mouth"], 1, 1)
        eyes = [speech_eye(image, size, eye, 1, 1) for eye in annotation.get("eyes", [])]
    area = merge_boxes([mouth.box, *(eye.box for eye in eyes)])
    area = Box(area.left, area.top, min(area.right, size[0]), min(area.bottom, size[1]))
    return Portrait(image, mouth, eyes, area)
