"""Track face protection on the original shot, independently of V1. Never warp or average adjacent frames."""

import copy
from pathlib import Path
import cv2 as cv
import mediapipe as mp
import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.optimize import linear_sum_assignment


def f(x):
    return round(float(x), 4)


def coords(landmarks, w, h):
    return np.array([[x.x * w, x.y * h] for x in landmarks], np.float64)


def dist(a, b):
    return float(np.linalg.norm(a - b))


def detectors(stack, files):
    cv.setNumThreads(2)

    def core(key):
        return mp.tasks.BaseOptions(
            model_asset_buffer=Path(files[key]).read_bytes(), delegate=mp.tasks.BaseOptions.Delegate.CPU
        )

    v = mp.tasks.vision
    face = stack.enter_context(
        v.FaceLandmarker.create_from_options(
            v.FaceLandmarkerOptions(
                base_options=core("face"),
                num_faces=3,
                min_face_detection_confidence=0.45,
                min_face_presence_confidence=0.45,
            )
        )
    )
    pose = stack.enter_context(
        v.PoseLandmarker.create_from_options(
            v.PoseLandmarkerOptions(
                base_options=core("pose"),
                num_poses=2,
                min_pose_detection_confidence=0.4,
                min_pose_presence_confidence=0.45,
            )
        )
    )
    model = cv.FaceDetectorYN.create("onnx", Path(files["yunet"]).read_bytes(), b"", (640, 384), 0.38, 0.32, 3000)
    return face, pose, model


def candidates(whole, face, pose):
    height, width = whole.shape[:2]
    frame = lambda a: mp.Image(image_format=mp.ImageFormat.SRGB, data=np.ascontiguousarray(a))
    full = frame(whole)

    def detect(image, size, offset=(0, 0)):
        out = []
        for marks in face.detect(image).face_landmarks:
            xy = coords(marks, *size) + offset
            h = dist(xy[10], xy[152])
            w = dist(xy[234], xy[454])
            if h < 13 or w < 8 or h > 1.45 * height or not 0.31 < w / h < 1.6:
                continue
            center = (xy[10] + xy[152]) * 0.5
            out.append([float(center[0]), float(center[1]), float(h), float(w)])
        return out

    faces = detect(full, (width, height))
    if faces:
        return faces, "whole"
    # Pose is only a search hint. A pose alone does not override occlusion or create a face.
    persons = pose.detect(full).pose_landmarks
    if len(persons) != 1:
        return [], "uncertain"
    xy = coords(persons[0], width, height)
    shoulder = dist(xy[11], xy[12])
    if shoulder < 12:
        return [], "uncertain"
    for k in (0.86, 1.36):
        r = round(np.clip(k * shoulder, 40, min(width, height) * 0.46))
        x, y = np.rint(np.clip(xy[0], [r, r], [width - r, height - r])).astype(int)
        faces = detect(frame(whole[y - r : y + r, x - r : x + r]), (2 * r, 2 * r), (x - r, y - r))
        if faces:
            return faces, "poseROI"
    return [], "lost"


def supported(box, other, dt):
    scale = box[2] / other[2]
    tol = min(0.89, 0.30 + 0.09 * dt)
    return abs(np.log(scale)) <= tol and dist(box[:2], other[:2]) <= max(box[2], other[2]) * (0.42 + 0.14 * dt)


def track_from(images, box, j, t, s):
    if abs(j - t) > 16:
        return None
    h = box[2] * s
    dy, dx = np.mgrid[-0.38:0.381:0.105, -0.30:0.321:0.10]
    xy = box[:2] * s
    dp = np.column_stack([dx.ravel(), dy.ravel()]) * h
    p = np.asarray(dp + xy, np.float32)
    ok = (p[:, 0] >= 2) & (p[:, 0] < images[j].shape[1] - 2) & (p[:, 1] >= 2) & (p[:, 1] < images[j].shape[0] - 2)
    if sum(ok) < 23:
        return None
    p = p[ok]
    q = dp[ok]
    # Check round-trip distance and spatial spread for every proposed displacement.
    a, b = images[j], images[t]
    lk = dict(winSize=(17, 17), maxLevel=3, criteria=(3, 24, 0.01), minEigThreshold=0.00007)
    v, l, _ = cv.calcOpticalFlowPyrLK(a, b, p, None, **lk)
    back, r, _ = cv.calcOpticalFlowPyrLK(b, a, v, None, **lk)
    ii = (l[:, 0] > 0) & (r[:, 0] > 0) & (np.linalg.norm(back - p, axis=1) < 0.9)
    if sum(ii) < max(18, 0.45 * len(p)):
        return None
    u = q[ii]
    dst = v[ii] - xy
    if np.ptp(u[:, 0]) < 0.3 * h or np.ptp(u[:, 1]) < 0.4 * h:
        return None
    # Similarity fit with robust residual weights. Geometry only, never warp pixels.
    x, y = u.T
    z = np.zeros(len(u))
    c = np.ones(len(u))
    M = np.stack([np.stack([c, z, x, -y], -1), np.stack([z, c, y, x], -1)], 1).reshape(-1, 4)
    w = np.ones(len(M))
    for _ in range(5):
        val, _, rank, _ = np.linalg.lstsq(M * w[:, None], dst.ravel() * w, rcond=None)
        if rank < 4:
            return None
        e = np.linalg.norm((M @ val).reshape(-1, 2) - dst, axis=1)
        w = np.repeat(np.sqrt(np.minimum(1, max(0.55, h * 0.03) / np.maximum(0.001, e))), 2)
    k = np.linalg.norm(val[2:])
    if not 0.65 < k < 1.6 or np.median(e) > max(1.7, 0.075 * h):
        return None
    return np.concatenate([box[:2] + val[:2] / s, box[2:] * k])


def segment(d, start, end, ims):
    n = end - start
    r = {t: np.array(d["raw"][t]["box"]) for t in range(start, end) if d["raw"][t]["box"]}
    keep = {}
    for t, b in r.items():
        neighbors = [supported(b, c, abs(t - p)) for p, c in r.items() if 0 < abs(t - p) <= 5]
        if neighbors and sum(neighbors) >= max(1, 0.51 * len(neighbors)):
            keep[t] = b
    # An isolated plausible detection in a longer gap can be admitted if it agrees with surrounding accepted tracks.
    for i, b in r.items():
        if i in keep:
            continue
        l = max([j for j in keep if j < i], default=None)
        z = min([j for j in keep if j > i], default=None)
        if l is not None and z is not None and z - l <= 18:
            expected = keep[l] + (keep[z] - keep[l]) * (i - l) / (z - l)
            if (
                np.linalg.norm(expected[:2] - b[:2]) < expected[2] * 0.15
                and abs(np.log(expected[2] / b[2])) < 0.16
            ):
                keep[i] = b
    rows = []
    for i in range(start, end):
        row = dict(i=i, cut=int(i == start), detected=int(i in r), outlier=int(i in r and i not in keep))
        rows.append(row)
        if i in keep:
            row["how"] = "face"
            row["loc"] = keep[i]
            continue
        row["how"] = "skip"
        if len(keep) < 3:
            continue
        if d["raw"][i]["count"] > 1 and not (i - 1 in keep and i + 1 in keep):
            continue
        js = [
            k
            for k in [max([t for t in keep if t < i], default=None), min([t for t in keep if t > i], default=None)]
            if k != None
        ]
        estimates = [(j, track_from(ims, keep[j], j, i, d["analysis"][0] / d["shape"][0])) for j in js]
        valid = [(j, v) for j, v in estimates if v is not None]
        if len(valid) == 2:
            (j, left), (k, right) = valid
            ex = np.linalg.norm(left[:2] - right[:2]) / max(left[2], right[2])
            row["error"] = f(float(ex))
            if ex < 0.27 and abs(np.log(left[2] / right[2])) < 0.32:
                row["loc"] = left + (right - left) * (i - j) / (k - j)
                row["how"] = "both"
        elif len(valid) == 1 and abs(valid[0][0] - i) <= 3:
            j, x = valid[0]
            if len(js) == 2:
                p, q = js
                expected = keep[p] + (keep[q] - keep[p]) * (i - p) / (q - p)
                if dist(expected[:2], x[:2]) > 0.25 * x[2] or abs(np.log(x[2] / expected[2])) > 0.3:
                    continue
            row["loc"] = x
            row["how"] = "one"
    idx = [k for k, v in enumerate(rows) if "loc" in v]
    if len(keep) < 3:
        idx = []
    if not idx:
        for v in rows:
            v.pop("loc", None)
            v["mask"] = [0] * 5
            v["how"] = "skip"
        return rows
    t = np.arange(n)
    v = np.array([rows[i]["loc"] for i in idx])
    dense = np.column_stack([np.interp(t, idx, row) for row in v.T])
    x, y, h, w = gaussian_filter1d(dense, 1.05, axis=0, mode="nearest", truncate=3.0).T
    # Fade only near an unresolved loss. Suppress unsupported multi-person shots.
    good = np.isin(t, idx).astype(float)
    smooth = gaussian_filter1d(good, 1.4, mode="nearest", truncate=2.5)
    masks = np.column_stack((x, y + 0.066 * h, np.maximum(0.85 * h, 1.06 * w), 1.20 * h, 0.62 * smooth))
    for j, row in enumerate(rows):
        if d["raw"][start + j]["count"] > 1 and row["how"] != "both":
            masks[j, 4] = 0
        row.pop("loc", None)
        row["mask"] = [round(float(t), 4) for t in masks[j]]
    return rows


def agree(b, c):
    return float(np.linalg.norm(b[:2] - c[:2]) / max(b[2], c[2])), float(abs(np.log(b[2] / c[2])))


def evaluate(t, proposals, left, right, images, s):
    if left is None or right is None:
        return None, dict(reason="unbounded")
    j, l = left
    k, r = right
    if k - j > 12:
        return None, dict(reason="gap")
    p = track_from(images, l, j, t, s)
    q = track_from(images, r, k, t, s)
    if p is None or q is None:
        return None, dict(reason="no track")
    e, h = agree(p, q)
    info = dict(left=j, right=k, e=f(e), h=f(h))
    if e > 0.20 or h > 0.23:
        return None, dict(info, reason="disagree")
    expected = ((k - t) * p + (t - j) * q) / (k - j)
    errors = [agree(expected, a) for a in proposals]
    ok = [u for u, (xy, sz) in enumerate(errors) if xy < 0.19 and sz < 0.24]
    info.update(distances=errors, predicted=expected.tolist(), indices=ok)
    if not ok:
        return None, dict(info, reason="none near both")
    if len(ok) > 1:
        if any(agree(proposals[u], proposals[v])[0] > 0.18 for u in ok for v in ok if u != v):
            return None, dict(info, reason="ambiguous")
    box = (expected + np.median(np.asarray(proposals)[ok], axis=0)) * 0.5
    return box, dict(info, reason="agreed")


def solve(d, old, gray, others):
    rows = []
    probes = []
    W, H = d["analysis"]
    w, h = d["shape"]
    s = W / w
    film = [(i, r["count"]) for i, r in enumerate(d["raw"]) if r["count"] > 1 and old["rows"][i]["how"] != "both"]
    updated = copy.deepcopy(d)
    for start, end in zip(d["cuts"], d["cuts"][1:]):
        anchors = {r["i"]: np.array(d["raw"][r["i"]]["box"]) for r in old["rows"][start:end] if r["how"] == "face"}
        recovered = set()
        remaining = set()
        for i, count in film:
            if not start <= i < end:
                continue
            left = max((u for u in anchors if u < i), default=None)
            right = min((u for u in anchors if u > i), default=None)
            options = others[i]
            if len(options) != count:
                box = None
                info = dict(reason="indeterminate")
            else:
                box, info = evaluate(
                    i,
                    options,
                    None if left is None else (left, anchors[left]),
                    None if right is None else (right, anchors[right]),
                    gray,
                    s,
                )
            probes.append(dict(i=i, options=np.asarray(options).tolist(), **info))
            if box is None:
                remaining.add(i)
                continue
            recovered.add(i)
            updated["raw"][i].update(count=1, box=box.tolist())
        part = segment(updated, start, end, gray) if recovered else copy.deepcopy(old["rows"][start:end])
        # Do not silently drop a previously accepted face in the same take.
        if any(new["how"] == "skip" and ref["how"] == "face" for new, ref in zip(part, old["rows"][start:end])):
            part = copy.deepcopy(old["rows"][start:end])
            remaining.update(recovered)
            recovered.clear()
        # A conservative envelope. Only REDUCE a previous weight near an unresolved region.
        if remaining:
            for a in part:
                i = a["i"]
                a["mask"][4] = round(min(a["mask"][4], 0.155 * min(abs(i - j) for j in remaining)), 4)
        for a in part:
            a["resolved"] = a["i"] in recovered and a["how"] != "skip"
        rows.extend(part)
    return rows, probes


def refine(raw, old, mid, frames):
    out = []
    if not mid["probes"] or not any(a["resolved"] for a in mid["rows"]):
        return mid["rows"]
    else:
        W, H = raw["analysis"]
        w, h = raw["shape"]
        assert len(frames) == raw["n"]
        extra = {q["i"]: q for q in mid["probes"]}
        for start, end in zip(raw["cuts"], raw["cuts"][1:]):
            fixed = copy.deepcopy(raw)
            anchors = {
                r["i"]: np.array(raw["raw"][r["i"]]["box"]) for r in old["rows"][start:end] if r["how"] == "face"
            }
            trusted = set()
            for a in mid["rows"][start:end]:
                i = a["i"]
                if not a["resolved"]:
                    continue
                q = extra[i]
                if not (q["reason"] == "agreed" and q["e"] < 0.06 and q["h"] < 0.08 and len(q["indices"]) == 1):
                    continue
                j = q["indices"][0]
                if max(q["distances"][j]) > 0.07:
                    continue
                anchors[i] = np.array(q["options"][j])
                trusted.add(i)
                fixed["raw"][i].update(count=1, box=anchors[i].tolist())
            confirmed = set(trusted)
            rejected = set()
            for i, z in extra.items():
                if i in trusted or not start <= i < end:
                    continue
                j = max((k for k in anchors if k < i), default=None)
                k = min((u for u in anchors if u > i), default=None)
                box, info = evaluate(
                    i,
                    np.array(z["options"]),
                    None if j is None else (j, anchors[j]),
                    None if k is None else (k, anchors[k]),
                    frames,
                    W / w,
                )

                if box is None:
                    rejected.add(i)
                    continue
                confirmed.add(i)
                fixed["raw"][i].update(count=1, box=box.tolist())
            part = segment(fixed, start, end, frames)
            for row in part:
                i = row["i"]
                row["resolved"] = i in confirmed and row["how"] != "skip"
                if rejected:
                    row["mask"][4] = round(min(row["mask"][4], 0.155 * min(abs(i - j) for j in rejected)), 4)
            if any(a["how"] == "skip" and b["how"] == "face" for a, b in zip(part, old["rows"][start:end])):
                part = copy.deepcopy(mid["rows"][start:end])
            out.extend(part)
    return out


def cost(box, prev, dt):
    d = np.linalg.norm(box[:2] - prev[:2]) / max(box[2], prev[2])
    s = abs(np.log(box[2] / prev[2]))
    if d > 0.41 + 0.14 * dt or s > 0.365 + 0.086 * dt:
        return 5.0
    return d + 0.5 * s + 0.034 * dt


def contained(b, m):
    x, y, a, r, z = m
    return z > 0.08 and abs(x - b[0]) < a * 0.65 and abs(y - b[1]) < r * 0.62 and 0.34 * r < b[2] < 1.7 * r


def measurements(q, base):
    # YuNet and the face mesh do not agree on the outer extent of the head.
    # Preserve the measured centre. Collapse repeats from a single frame before tracking.
    boxes = []
    for item in q["yu"]:
        score = item["score"]
        b = np.array(item["box"])
        if score < 0.62 or contained(b, base):
            continue
        val = 0.62 if score >= 0.8 else 0.45 if score >= 0.68 else 0.30
        boxes.append([b, val, "Y"])
    for item in q["mesh"]:
        b = np.array(item)
        if contained(b, base):
            continue
        i = next((k for k, (b2, v, s) in enumerate(boxes) if cost(b, b2, 1) < 0.47), None)
        if i is not None:
            if boxes[i][2] == "Y":
                boxes[i][1] = 0.62
                boxes[i][2] = "YM"
            continue
        boxes.append([b, 0.34, "M"])
    return boxes


def group(raw, base, a, b):
    tracks = []
    for i in range(a, b):
        obs = measurements(raw[i], base[i])
        if not obs:
            continue
        active = [k for k, t in enumerate(tracks) if i - t[-1][0] <= 6]

        def likelihood(track, val):
            j, x = track[-1][:2]
            return cost(val[0], x, i - j)

        used = set()
        if active:
            scores = np.array([[likelihood(tracks[k], v) for v in obs] for k in active])
            for i0, j in zip(*linear_sum_assignment(scores)):
                if scores[i0, j] >= 1.32:
                    continue
                tracks[active[i0]].append((i, *obs[j]))
                used.add(j)
        for j, box in enumerate(obs):
            if j not in used:
                tracks.append([(i, *box)])
    dense = [[] for _ in range(b - a)]
    events = []
    for k, t in enumerate(tracks):
        fixed = [i - a for i, *_ in t]
        boxes = np.stack([x for i, x, v, s in t])
        strength = np.array([v for i, x, v, s in t])
        if len(t) == 1:
            strength *= 0.47
        # Interpolate short gaps and let the existing mask fade around the first and last observations.
        u, v = fixed[0], fixed[-1]
        times = np.arange(b - a)
        soft = np.zeros(b - a)
        soft[u : v + 1] = np.interp(times[u : v + 1], fixed, strength)
        soft = gaussian_filter1d(soft, 1.35, mode="nearest", truncate=3.0)
        coords = np.column_stack([np.interp(times, fixed, d) for d in boxes.T])
        coords = gaussian_filter1d(coords, 1.05, axis=0, mode="nearest", truncate=3.0)
        events.append(
            dict(id=k, start=u + a, end=v + a, n=len(t), kinds=[q[3] for q in t], hits=[z + a for z in fixed])
        )
        for j in np.flatnonzero(soft > 0.003):
            x, y, h, w = coords[j]
            dense[j].append([f(float(x)), f(float(y)), f(max(0.85 * h, 1.06 * w)), f(1.20 * h), f(float(soft[j]))])
    return dense, events


def track(images, models, w, h):
    face, pose, model = models
    H, W = images[0].shape[:2]
    n = len(images)
    model.setInputSize((W, H))
    gray = []
    others = {}
    raw = []
    rows = []
    for i, img in enumerate(images):
        gray.append(cv.cvtColor(img, cv.COLOR_RGB2GRAY))
        faces, how = candidates(img, face, pose)
        mesh = [(np.array(v) * [w / W, h / H, h / H, w / W]).tolist() for v in faces]
        if len(mesh) > 1:
            others[i] = np.array(mesh)
        box = list(map(f, mesh[0])) if len(mesh) == 1 else None
        raw.append(dict(i=i, count=len(mesh), how=how, box=box))
        if box:
            mesh = [box]
        boxes = []
        _, vals = model.detect(np.ascontiguousarray(img[:, :, ::-1]))
        for row in [] if vals is None else vals:
            x, y, a, b = map(float, row[:4])
            score = float(row[-1])
            if not (9 < b <= 1.55 * H and a > 6 and 0.26 < a / b < 1.6):
                continue
            boxes.append(
                dict(
                    box=[f((x + a * 0.5) * w / W), f((y + b * 0.48) * h / H), f(b * h / H), f(a * w / W)],
                    score=f(score),
                )
            )
        rows.append(dict(i=i, mesh=mesh, yu=boxes))
    d = dict(raw=raw, analysis=[W, H], shape=[w, h], n=n, cuts=[0, n])
    old = dict(rows=segment(d, 0, n, gray))
    core, probes = solve(d, old, gray, others)
    main = refine(d, old, dict(rows=core, probes=probes), gray)
    base = [v["mask"] for v in main]
    layers, _ = group(rows, base, 0, n)
    for i, masks in enumerate(layers):
        if base[i][4] > 0:
            masks.insert(0, base[i])
    return layers


def blend(before, after, layers):
    if not layers:
        return after
    H, W = before.shape[:2]
    w, h = W // 3, H // 3
    x = (np.arange(w, dtype=np.float32) + 0.5) * W / w - 0.5
    y = (np.arange(h, dtype=np.float32)[:, None] + 0.5) * H / h - 0.5
    mask = np.zeros((h, w), np.float32)
    for cx, cy, rx, ry, s in layers:
        radius = np.sqrt(((x - cx) / max(rx, 1)) ** 2 + ((y - cy) / max(ry, 1)) ** 2)
        np.maximum(mask, s * (0.5 + 0.5 * np.cos(np.pi * np.clip((radius - 0.83) / 0.52, 0, 1))), out=mask)
    alpha = cv.resize(mask, (W, H), interpolation=cv.INTER_LINEAR)[:, :, None]
    return np.rint(after + (before.astype(np.float32) - after) * alpha).astype(np.uint8)
