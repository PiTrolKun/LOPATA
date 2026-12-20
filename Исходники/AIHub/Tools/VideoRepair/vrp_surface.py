"""Reproject real texture from a selected frame using motion outside the faulty area."""
import cv2 as cv
import numpy as np


def _step(a, b, points, first, second):
    # Re-seed at every interval; persistent tracks over-represent static objects.
    p = points[first[points[:, 1], points[:, 0]] < 32].astype(np.float32)
    if len(p) < 12:
        return None
    options = dict(winSize=(25, 25), maxLevel=2, minEigThreshold=.000003,
                   criteria=(cv.TERM_CRITERIA_EPS | cv.TERM_CRITERIA_COUNT, 18, .01))
    q, status, err = cv.calcOpticalFlowPyrLK(a, b, p, None, **options)
    back, good, _ = cv.calcOpticalFlowPyrLK(b, a, q, None, **options)
    h, w = a.shape
    x, y = q.T
    valid = ((status.ravel() > 0) & (good.ravel() > 0) & (err.ravel() < 22) &
             (np.linalg.norm(back-p, axis=1) < 1.15) &
             (x >= 0) & (y >= 0) & (x < w) & (y < h))
    p, q = p[valid], q[valid]
    if len(p) < 12:
        return None
    visible = second[q[:, 1].astype(int), q[:, 0].astype(int)] < 32
    p, q = p[visible], q[visible]
    if len(p) < 12:
        return None
    # Similarity avoids projective folds when the user marked only an edge
    # and all the surviving scene features are on one side of the window.
    matrix, keep = cv.estimateAffinePartial2D(p, q, ransacReprojThreshold=2.)
    if matrix is None or keep.sum() < max(12, .32*len(p)):
        return None
    if not .82 < np.linalg.det(matrix[:, :2]) < 1.22:
        return None
    return np.vstack((matrix, [0., 0., 1.]))


def _camera(images, masks, anchor):
    n = len(images)
    h, w = images[0].shape[:2]
    stride = max(5, round(max(w, h) / 80))
    grid = np.mgrid[stride//2:h:stride, stride//2:w:stride][::-1].transpose(1,2,0).reshape(-1,2)
    keys = sorted(set(range(0, n, 3)) | {anchor, n-1})
    path = [np.eye(3)]
    before = cv.cvtColor(images[0], cv.COLOR_BGR2GRAY)
    for i, j in zip(keys, keys[1:]):
        after = cv.cvtColor(images[j], cv.COLOR_BGR2GRAY)
        matrix = _step(before, after, grid, masks[i], masks[j])
        if matrix is None:
            raise ValueError("VideoRepair.SurfaceMotion")
        path.append(matrix @ path[-1])
        before = after
    # Smooth the camera trajectory, not the pixels. Offset from the actual
    # donor frame so the anchor is an exact identity even after smoothing.
    dense = np.stack([np.interp(np.arange(n), keys, a) for a in np.reshape(path, (-1, 9)).T], axis=1)
    smooth = cv.GaussianBlur(dense, (1, 11), 1.4, borderType=cv.BORDER_REPLICATE).reshape(n,3,3)
    return smooth @ np.linalg.inv(smooth[anchor])


def _light(y):
    # Keep local brightness changes (e.g. moving street lights and reflections).
    small = cv.resize(y, None, fx=.25, fy=.25, interpolation=cv.INTER_AREA)
    return cv.resize(cv.GaussianBlur(small, (0,0), 3.), y.shape[::-1], interpolation=cv.INTER_CUBIC)


def restore(images, masks, anchor):
    """Yield BGR frames. The caller applies the original protection and soft matte."""
    if len(images) != len(masks) or not 0 <= anchor < len(images):
        raise ValueError("VideoRepair.SurfaceMotion")
    if len(images) < 2 or not (masks[anchor] > 127).any():
        raise ValueError("VideoRepair.SurfaceMotion")
    matrices = _camera(images, masks, anchor)
    donor = cv.cvtColor(images[anchor], cv.COLOR_BGR2GRAY).astype(np.float32)
    h, w = donor.shape
    source_mask = np.uint8(masks[anchor] > 127)
    for i, img in enumerate(images):
        if i == anchor or not masks[i].any():
            yield img
            continue
        transform = matrices[i, :2]
        # Only borrow from visible pixels in the donor, never from adjacent
        # objects, protected foreground details or a fabricated reflected edge.
        known = cv.warpAffine(source_mask, transform, (w,h), flags=cv.INTER_NEAREST)
        weight = np.minimum(cv.distanceTransform(known, cv.DIST_L2, 5) / 9., 1.)
        weight[masks[i] == 0] = 0.
        plate = cv.warpAffine(donor, transform, (w,h), flags=cv.INTER_CUBIC,
                              borderMode=cv.BORDER_REPLICATE)
        live = cv.cvtColor(img, cv.COLOR_BGR2GRAY).astype(np.float32)
        ambient = _light(live)
        base = _light(plate)
        texture = (plate - base) * np.sqrt((ambient + 16.)/(base + 16.)).clip(.7,1.45)
        # Allow highlights in the source to survive at the edge of a moving lake.
        weight *= 1. - ((np.abs(ambient - base) - 25.) / 45.).clip(0,1)
        delta = np.rint((ambient + texture - live)*weight).astype(np.int16)
        yield np.clip(img.astype(np.int16) + delta[...,None], 0, 255).astype(np.uint8)
