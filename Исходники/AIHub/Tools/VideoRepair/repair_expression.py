"""Optional local motion registration. Only deform the generated pixels."""
from pathlib import Path
import cv2 as cv
import numpy as np


_UPPER = [33, 133, 362, 263, 168, 6, 197]
_AMBIGUOUS = object()


def _detect(engine, image, mask):
    import mediapipe as mp
    result = engine.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=np.ascontiguousarray(image)))
    h, w = mask.shape
    found = []
    for face in result.face_landmarks:
        p = np.float32([(v.x*w, v.y*h) for v in face])
        eyes = np.linalg.norm(p[263]-p[33])
        if not np.isfinite(p).all() or eyes < 30:
            continue
        x, y = p[_UPPER].round().astype(int).T
        valid = (x >= 0) & (y >= 0) & (x < w) & (y < h)
        if np.count_nonzero(mask[y[valid], x[valid]]) >= 4:
            found.append(p)
    if len(found) == 1:
        return found[0]
    return _AMBIGUOUS if found else None


def _unrotate(points, turn, height, width):
    # Undo np.rot90 in pixel coordinates. Do not rotate or resample the video.
    if turn == 2:
        return np.float32((width - 1, height - 1)) - points
    if turn == 1:
        return np.column_stack((width - 1 - points[:, 1], points[:, 0]))
    if turn == -1:
        return np.column_stack((points[:, 1], height - 1 - points[:, 0]))
    return points


def _match(engine, source, mask, generated):
    target = None
    for turn in (0, 2, 1, -1):
        area = np.rot90(mask, turn) if turn else mask
        a = _detect(engine, np.rot90(source, turn) if turn else source, area)
        if a is _AMBIGUOUS:
            return None
        if a is None:
            continue
        if target is None:
            target = generated()
        b = _detect(engine, np.rot90(target, turn) if turn else target, area)
        if b is _AMBIGUOUS:
            return None
        if b is None:
            continue
        # A failed pose check is a disagreement, not a missing detection.
        a = _unrotate(a, turn, *mask.shape)
        b = _unrotate(b, turn, *mask.shape)
        pose = _pose(a, b)
        return None if pose is None else (a, b, pose, turn)
    return None


def _pose(source, generated):
    # Upper-face geometry follows the original head movement. Do not copy
    # the damaged face, its teeth, skin or hair into the generated image.
    p, q = generated[_UPPER], source[_UPPER]
    a, b = p.mean(0), q.mean(0)
    u, v = p-a, q-b
    d = float(np.sum(u*u))
    if d < 1:
        return None
    scale = np.sum(u*v)/d
    turn = np.sum(u[:, 0]*v[:, 1]-u[:, 1]*v[:, 0])/d
    span = np.linalg.norm(source[263]-source[33])
    if not (.78 <= scale <= 1.24 and abs(turn) < .24 and np.linalg.norm(a-b) < .44*span):
        return None
    # Parameters about the generated face centre, to avoid jitter from the
    # translation term when the face moves around the model canvas.
    return np.array([scale, turn, *(b-a)], dtype=np.float32)


def _normal(p):
    e = p[308]-p[78]
    width = np.linalg.norm(e)
    e = e / max(1., width)
    normal = np.float32([-e[1], e[0]])
    return e, normal, width, max(0., (p[14]-p[13]) @ normal)


def _mouth(grid, p, source):
    e, normal, width, height = _normal(p)
    if width < 9:
        return grid
    # The aperture is measured along the local vertical of the lips. Bound
    # stretch when a microphone hides them or the model closed them entirely.
    span = np.linalg.norm(p[263]-p[33])
    height = max(1., height)
    target = np.clip(_normal(source)[3], 0., span*.74)
    change = np.clip((target-height)*.92, .6-height, max(height*.76, span*.06))
    if abs(change) < .25:
        return grid
    mid = (p[13]+p[14])*.5
    delta = grid-mid
    u = delta @ e
    v = delta @ normal
    radius = width*.51
    v -= (((p[78]+p[308])*.5-mid) @ normal) * np.minimum((u/radius)**2, 1.3)
    def fade(a):
        t = np.clip(a, 0., 1.)
        return t*t*(3.-2.*t)
    extent = span*np.where(v > 0, np.float32(.61), np.float32(.31))
    half = .5*(height+change)
    weight = fade((1.57-np.abs(u)/radius)/.97)*fade(1.+(half+span*.06-np.abs(v))/extent)
    dy = -change*(.5*np.clip(v/half, -1., 1.)+.12)
    return grid+(dy*weight)[..., None]*normal


class Expression:
    """Track only unambiguous frames. Hidden or uncertain faces stay unwarped."""
    def __init__(self, path):
        import mediapipe as mp
        from mediapipe.tasks.python import vision
        self.detector = vision.FaceLandmarker.create_from_options(vision.FaceLandmarkerOptions(
            base_options=mp.tasks.BaseOptions(model_asset_buffer=Path(path).read_bytes()),
            running_mode=vision.RunningMode.IMAGE, num_faces=2,
            min_face_detection_confidence=.28, min_face_presence_confidence=.4))

    def prepare(self, closeup, decoded, count, emit):
        self.faces = {}
        self.grid = np.mgrid[:closeup.video.shape[1], :closeup.video.shape[2]][::-1].transpose(1,2,0).copy().astype(np.float32)
        params = np.zeros((count, 5), np.float32)
        rotated = 0
        with self.detector as engine:
            for i, mask in enumerate(closeup.mask[:count]):
                if not mask.any():
                    continue
                pair = _match(engine, closeup.video[i], mask,
                              lambda: decoded[i].clamp(0, 1).mul_(255).round_().byte().cpu().contiguous().numpy())
                if pair is None:
                    continue
                a, b, pose, turn = pair
                params[i] = [*pose, 1.]
                self.faces[i] = (a, b)
                rotated += int(turn != 0)
        emit("expression", tracked=len(self.faces), visible=int(closeup.mask[:count].any(axis=(1,2)).sum()),
             reoriented=rotated)
        # Weighted smoothing of the relative alignment, never across missing
        # frames. Preserve the instantaneous mouth aperture during fast vocals.
        for start in self.faces:
            if start-1 in self.faces:
                continue
            end = start+1
            while end in self.faces:
                end += 1
            params[start:end] = cv.GaussianBlur(params[start:end], (1, 9), 1.55,
                                                 borderType=cv.BORDER_REPLICATE)
        self.params = params[:, :4]

    def register(self, image, index):
        if index not in self.faces:
            return image
        source, p = self.faces[index]
        centre = p[_UPPER].mean(0)
        s, r, dx, dy = self.params[index]
        rotation = np.float32([[s, -r], [r, s]])
        shift = centre + [dx, dy] - rotation @ centre
        transform = np.float32(np.column_stack((rotation, shift)))
        points = cv.transform(p[None], transform)[0]
        lookup = cv.transform(_mouth(self.grid, points, source), cv.invertAffineTransform(transform))
        return cv.remap(image, lookup.astype(np.float32), None, cv.INTER_CUBIC, borderMode=cv.BORDER_REFLECT_101)
