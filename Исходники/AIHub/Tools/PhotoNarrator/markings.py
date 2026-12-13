"""Find a single human face or a simple drawn mascot once, before rendering."""

from itertools import combinations
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageOps


class MouthHintRequired(ValueError):
    """The user can choose the mouth with a single position hint."""


def enlarge_short_faces(source):
    width, height = source.size
    yield (0, 0, width, height)
    if height > width * 1.15:
        yield (0, 0, width, round(height * .55))


def human_face(source, task_path, hint=None):
    import mediapipe as mp
    from mediapipe.tasks.python import vision

    options = vision.FaceLandmarkerOptions(
        base_options=mp.tasks.BaseOptions(model_asset_path=str(task_path.resolve())),
        running_mode=vision.RunningMode.IMAGE,
        num_faces=2,
        min_face_detection_confidence=.58,
        min_face_presence_confidence=.58,
    )
    with vision.FaceLandmarker.create_from_options(options) as finder:
        for index, box in enumerate(enlarge_short_faces(source)):
            area = source.crop(box).convert("RGB")
            area.thumbnail((1400, 1400))
            pixels = np.ascontiguousarray(area)
            faces = finder.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=pixels)).face_landmarks
            if len(faces) > 1 and hint is None:
                raise MouthHintRequired("В кадре несколько лиц. Укажите рот нужного персонажа.")
            if faces:
                x, y, right, bottom = box
                candidates = [np.array([(x + p.x * (right - x), y + p.y * (bottom - y)) for p in face])
                              for face in faces]
                if hint is not None:
                    candidates.sort(key=lambda points: np.linalg.norm((points[13] + points[14]) / 2 - hint))
                    nearest = candidates[0]
                    offset = np.linalg.norm((nearest[13] + nearest[14]) / 2 - hint)
                    if offset > np.linalg.norm(nearest[61] - nearest[291]) * .7:
                        continue
                return human_profile(source.size, candidates[0]), "human-top" if index else "human"
    return None


def human_profile(size, points):
    left, right = sorted(points[[61, 291]], key=lambda p: p[0])
    center = (points[13] + points[14]) / 2
    width = right[0] - left[0]
    if width < size[0] * .012 or not left[0] < center[0] < right[0]:
        raise MouthHintRequired("Укажите рот персонажа на фотографии.")
    nose = points[1]
    if center[1] < nose[1] + width * .13:
        raise MouthHintRequired("Положение рта оказалось неоднозначным. Укажите его на фото.")
    eyes = []
    ratios = []
    for outer, inner, upper, lower in ((33, 133, 159, 145), (362, 263, 386, 374)):
        a, b = sorted(points[[outer, inner]], key=lambda p: p[0])
        eye_width = b[0] - a[0]
        if eye_width < 1:
            continue
        top_mid, bottom_mid = points[[upper, lower]]
        axis_y = (a[1] + b[1]) / 2
        upper_depth = max(eye_width * .035, axis_y - top_mid[1])
        lower_depth = max(eye_width * .035, bottom_mid[1] - axis_y)
        eyes.append({"points": [a.tolist(), b.tolist()], "depth": [upper_depth, lower_depth]})
        ratios.append(max(0., bottom_mid[1] - top_mid[1]) / eye_width)
    profile = {"size": list(size), "mouth": {"points": [left.tolist(), center.tolist(), right.tolist()],
                                              "opening": max(5., width * .15)}, "eyes": eyes}
    if ratios:
        ratio = float(np.mean(ratios))
        profile["eyeState"] = "closed" if ratio < .09 else "wide" if ratio >= .36 else "partly"
    return profile


def feature_components(rgba):
    height, width = rgba.shape[:2]
    alpha = rgba[..., 3]
    if np.any(alpha < 12):
        foreground = alpha > 210
    else:
        rgb = rgba[..., :3].astype(np.int16)
        border = np.concatenate((rgb[[0, -1]].reshape(-1, 3), rgb[:, [0, -1]].reshape(-1, 3)))
        color = np.median(border, axis=0)
        if np.percentile(np.max(np.abs(border - color), axis=1), 90) > 22:
            return []
        foreground = (np.max(np.abs(rgb - color), axis=-1) > 30)
    ys, xs = np.nonzero(foreground)
    if len(xs) < width * height * .04:
        return []
    x0, x1, y0, y1 = int(xs.min()), int(xs.max()), int(ys.min()), int(ys.max())
    ink = (rgba[..., :3].mean(axis=-1) < 142) & foreground
    ink[round(y0 + .56 * (y1 - y0)):] = False
    _, _, stats, centers = cv2.connectedComponentsWithStats(ink.astype(np.uint8))
    region = (x0, x1, y0, y1)
    components = [(tuple(map(int, rect)), tuple(map(float, c)), region)
                  for rect, c in zip(stats[1:], centers[1:]) if rect[-1] >= max(18, width * height * .00012)]
    components.sort(key=lambda part: -part[0][-1])
    return components[:32]


def drawn_profile(rgba, hint=None):
    parts = feature_components(rgba)
    if len(parts) < 3:
        return None
    x0, x1, y0, y1 = parts[0][2]
    span = x1 - x0
    vertical = y1 - y0
    candidates = []
    for first, second in combinations(parts, 2):
        a, b = sorted((first, second), key=lambda row: row[1][0])
        x_left, y_left = a[1]
        x_right, y_right = b[1]
        distance = x_right - x_left
        axis_x, axis_y = (x_left + x_right) / 2, (y_left + y_right) / 2
        if not span * .17 < distance < span * .50 or abs(y_left - y_right) > distance * .14:
            continue
        if abs(axis_x - (x0 + x1) / 2) > distance * .25 or not .1 < (axis_y - y0) / vertical < .48:
            continue
        a_width, b_width = a[0][2], b[0][2]
        if min(a_width, b_width) < .15 * distance or max(a_width, b_width) > .70 * distance:
            continue
        if not .67 <= a[0][4] / b[0][4] <= 1.5:
            continue
        for mouth in parts:
            mx, my = mouth[1]
            rect = mouth[0]
            if abs(mx - axis_x) > distance * .16 or not distance * .30 < my - axis_y < distance * .93:
                continue
            if not distance * .16 < rect[2] < distance * .62 or not .2 < rect[3] / rect[2] < 1.5:
                continue
            if hint is not None and np.linalg.norm(np.array(hint) - mouth[1]) > max(rect[2], rect[3]) * .8:
                continue
            score = abs(y_left - y_right) / distance + abs(mx - axis_x) / distance + abs(a[0][4] - b[0][4]) / max(a[0][4], b[0][4])
            candidates.append((score, a, b, mouth))
    if not candidates:
        return None
    candidates.sort(key=lambda row: row[0])
    score, first, second, mouth = candidates[0]
    if score > .2 or len(candidates) > 1 and candidates[1][0] - score < .1:
        return None

    def shape(part, eye=False):
        (x, y, w, h, _), (cx, cy), _ = part
        # The rasterizer restores the original line at maximum closure.
        cy = y + .18 * h if eye else cy - .07 * h
        return {"center": [cx, cy], "radii": [w * (.20 if eye else .29), h * (.82 if eye else .39)],
                "erase": [max(0, x - 3), max(0, y - 3), min(rgba.shape[1], x + w + 3),
                          min(rgba.shape[0], y + h + 3)]}

    ratio = (first[0][3] / first[0][2] + second[0][3] / second[0][2]) / 2
    return {"size": [rgba.shape[1], rgba.shape[0]], "style": "illustration",
            "eyeState": "closed" if ratio <= .40 else "partly",
            "mouth": shape(mouth), "eyes": [shape(first, True), shape(second, True)]}


def auto_marking(path: Path, model: Path, hint=None, prefer_drawing=None):
    cv2.setNumThreads(1)
    with Image.open(path) as unopened:
        source = ImageOps.exif_transpose(unopened)
        drawing_first = unopened.format in ("PNG", "WEBP") if prefer_drawing is None else prefer_drawing
        if drawing_first:
            painted = drawn_profile(np.asarray(source.convert("RGBA")), hint)
            if painted is not None:
                return painted, "drawn"
        person = human_face(source, model, hint)
        if person is not None:
            return person
        if not drawing_first:
            painted = drawn_profile(np.asarray(source.convert("RGBA")), hint)
            if painted is not None:
                return painted, "drawn"
        if hint is None:
            raise MouthHintRequired("Укажите рот персонажа одним нажатием на изображение.")
        x, y = hint
        width, height = source.size
        radius = max(8., width * .045)
        if not radius < x < width - radius or not .03 * height < y < .97 * height:
            raise MouthHintRequired("Отметьте рот внутри изображения.")
        return {"size": [width, height], "mouth": {"points": [[x-radius, y], [x, y], [x+radius, y]],
                                                  "opening": radius * .25}}, "mouth-hint"
