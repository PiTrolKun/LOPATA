"""Geometry and image overlays for a monocular Throwing Games scene."""

import math

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import binary_dilation, binary_erosion, gaussian_filter, maximum_filter1d


CONTOUR_PALETTE = ((39, 67, 129), (26, 114, 146), (31, 152, 121),
                   (127, 163, 98), (201, 169, 102), (240, 202, 151))
DISTANCE_PALETTE = ((236, 135, 81), (231, 181, 90), (139, 209, 162), (69, 156, 200), (55, 81, 174))
PROFILE_COUNT = 141


def image_crop(layout, size):
    left, top = layout['viewX'], layout['viewY']
    right, bottom = left + layout['viewWidth'], top + layout['viewHeight']
    width, height = size
    return tuple(max(0, min(limit, math.ceil(value * limit - .5)))
                 for value, limit in zip((left, top, right, bottom), (width, height, width, height)))


def sample_point(uv, points, valid):
    height, width = valid.shape
    location = np.asarray(uv) * (width, height) - .5
    x, y = np.clip(np.floor(location).astype(int), (0, 0), (width - 2, height - 2))
    if not valid[y:y + 2, x:x + 2].all():
        return None
    dx, dy = np.clip(location - (x, y), 0., 1.)
    patch = points[y:y + 2, x:x + 2]
    return (patch[0, 0] * (1 - dx) + patch[0, 1] * dx) * (1 - dy) + (patch[1, 0] * (1 - dx) + patch[1, 1] * dx) * dy


def camera_normal(camera):
    view = camera.get('view', 'top')
    tilt = np.asarray([camera.get('horizontal') or 0., camera.get('vertical') or 0.])
    magnitude = float(np.linalg.norm(tilt))
    elevation = camera.get('elevation')
    if elevation is None:
        elevation = 90. - magnitude if magnitude else (90. if view == 'top' else 0.)
    angle = math.radians(elevation)
    direction = tilt / magnitude if magnitude > 1e-8 else np.array((0., 1.))
    return np.r_[-direction * math.cos(angle), -math.sin(angle)], float(elevation)


def fit_plane(cloud, tolerance):
    if len(cloud) < 12:
        return None
    rng = np.random.default_rng(32)
    cloud = cloud[rng.choice(len(cloud), min(7000, len(cloud)), replace=False)]
    best = np.zeros(len(cloud), dtype=bool)
    best_count = 0
    for _ in range(300):
        a, b, c = cloud[rng.choice(len(cloud), 3, replace=False)]
        direction = np.cross(b - a, c - a)
        length = np.linalg.norm(direction)
        if length < 1e-8:
            continue
        inliers = np.abs((cloud - a) @ (direction / length)) <= tolerance
        count = np.count_nonzero(inliers)
        if count > best_count:
            best, best_count = inliers, count
    if best_count < max(12, .32 * len(cloud)):
        return None
    support = cloud[best]
    origin = support.mean(axis=0)
    _, _, basis = np.linalg.svd(support - origin, full_matrices=False)
    normal = basis[-1]
    if normal @ origin > 0:
        normal = -normal
    return normal, support, best_count / len(cloud)


def smooth_within(values, mask, sigma):
    numerator = gaussian_filter(np.where(mask, values, 0.), sigma=sigma)
    weights = gaussian_filter(mask.astype(np.float64), sigma=sigma)
    np.divide(numerator, weights, out=numerator, where=weights > 1e-8)
    return np.where(mask, numerator, 0.)


def plane_point(uv, intrinsics, normal, datum):
    ray = np.linalg.solve(intrinsics, np.r_[uv, 1.])
    facing = float(ray @ normal)
    if abs(facing) < 1e-6:
        return None
    depth = datum / facing
    return ray * depth if depth > 0 else None


def projection(points, valid, intrinsics, scene, support, obstacle, flat):
    layout, camera = scene['layout'], scene['camera']
    reference = scene.get('scale')
    model_size = valid.shape[::-1]
    left, top, right, bottom = image_crop(layout, model_size)
    zone = np.zeros(valid.shape, dtype=bool)
    zone[top:bottom, left:right] = True
    region = valid & zone
    region_points = points[region].astype(np.float64)
    if len(region_points) < 12:
        return None
    stride = max(1, len(region_points) // 16000)
    lower, upper = np.percentile(region_points[::stride, :2], [5, 95], axis=0)
    extent = max(float(np.max(upper - lower)), .001)
    scale_factor, scale_mode = 1 / extent, 'relative'
    metric = False
    if reference is not None:
        a, b = (sample_point([reference[f'x{i}'], reference[f'y{i}']], points, valid) for i in (1, 2))
        length = float(np.linalg.norm(a - b)) if a is not None and b is not None else 0.
        if length > 1e-6:
            scale_factor, scale_mode, metric = reference['meters'] / length, 'reference', True
        else:
            scale_mode = 'reference-unavailable'
    region_points *= scale_factor
    extent *= scale_factor
    points = points.astype(np.float64) * scale_factor
    support = support & region
    if obstacle is not None:
        obstacle = obstacle & region
        support &= ~obstacle
    level_candidates = support
    if flat and np.count_nonzero(support) >= 100:
        erosion = max(2, min(14, round(14 * max(model_size) / 2048)))
        inner = binary_erosion(support, iterations=erosion)
        if np.count_nonzero(inner) >= 100:
            level_candidates = inner
    tolerance = (.022 if metric and .5 <= extent <= 3 else max(.008 if metric else .003, extent * .008))
    fit = fit_plane(points[level_candidates], tolerance)
    normal, elevation = camera_normal(camera)
    camera_mode = 'saved-angle' if camera.get('elevation') is not None or camera.get('horizontal') or camera.get('vertical') else (
        'overhead-90' if camera.get('view') == 'top' else 'level-side')
    discrepancy = None
    if fit is not None:
        measured, samples, coverage = fit
        discrepancy = math.degrees(math.acos(float(np.clip(measured @ normal, -1, 1))))
        if camera.get('fromAi') and discrepancy > 12. and (camera_mode == 'saved-angle' or camera.get('view') == 'side'):
            normal = measured
            camera_mode = 'ai-frame-estimate'
        datum = float(np.median(samples @ normal))
    else:
        coverage = 0.
        if np.any(support):
            samples = points[support]
        else:
            near = np.zeros(valid.shape, dtype=bool)
            near[max(top, bottom - max(4, (bottom - top) // 5)):bottom, left:right] = True
            samples = points[near & region] if (near & region).any() else region_points
        datum = float(np.median(samples @ normal))
    raw = points @ normal - datum
    stable_plane = flat and fit is not None
    if stable_plane:
        if obstacle is None:
            reach = max(2, round(max(right - left, bottom - top) * .025))
            near_support = binary_dilation(support, iterations=reach, brute_force=False)
            obstacle = region & near_support & ~support & (raw > tolerance * .8)
        mask = support | obstacle
        heights = np.where(mask, np.maximum(smooth_within(raw, obstacle, 1.65), 0.), np.nan)
        heights[support] = 0.
    else:
        mask = region
        obstacle = np.zeros(valid.shape, dtype=bool) if obstacle is None else obstacle
        heights = np.where(mask, smooth_within(raw, mask, 1.65), np.nan)
    distance = np.where(region, np.linalg.norm(points, axis=-1), np.nan)
    start_uv, end_uv = (layout['shovelX'], layout['shovelY']), (layout['enemyX'], layout['enemyY'])
    def project_marker(uv):
        point = sample_point(uv, points, region)
        if point is None:
            return None
        projected = plane_point(uv, intrinsics, normal, datum)
        return projected if projected is not None else point - (point @ normal - datum) * normal

    start, end = (project_marker(uv) for uv in (start_uv, end_uv))
    return dict(height=heights, valid=mask, support=support, obstacle=obstacle, zone=zone, distance=distance,
                points=points, normal=normal, datum=datum, start=start, end=end, metric=metric, model_crop=(left, top, right, bottom),
                extent=extent, scale_factor=scale_factor, scale_mode=scale_mode, flat=stable_plane,
                elevation=elevation, estimated_elevation=math.degrees(math.asin(float(np.clip(-normal[2], -1, 1)))),
                camera_mode=camera_mode, discrepancy=discrepancy, support_coverage=coverage)


def profile_values(values):
    return [float(value) if np.isfinite(value) else None for value in values]


def view_profile(geometry):
    empty = dict(length=None, profile=[None] * PROFILE_COUNT, distanceProfile=[None] * PROFILE_COUNT, outcomes=[], probeRadius=None)
    left, top, right, bottom = geometry['model_crop']
    middle = (left + right) // 2
    radius = max(1, round((right - left) * .025))
    column = np.s_[top:bottom, max(left, middle - radius):min(right, middle + radius + 1)]
    allowed = geometry['valid'][column]
    if not allowed.any():
        return empty
    points = geometry['points'][column][allowed]
    heights = geometry['height'][column][allowed]
    distances = geometry['distance'][column][allowed]
    normal = geometry['normal']
    position = np.linalg.norm(points - (points @ normal)[:, None] * normal, axis=-1)
    low, high = np.percentile(position, [0, 99.5])
    length = float(high - low)
    if length < 1e-7:
        return empty
    valid = position <= high
    indices = np.rint((position[valid] - low) / length * (PROFILE_COUNT - 1)).astype(int)
    elevation = np.full(PROFILE_COUNT, -np.inf)
    observer = np.full(PROFILE_COUNT, np.inf)
    np.maximum.at(elevation, indices, heights[valid])
    np.minimum.at(observer, indices, distances[valid])
    return dict(length=length, profile=profile_values(elevation), distanceProfile=profile_values(observer), outcomes=[],
                probeRadius=None)


def trajectory(geometry):
    start, target = geometry['start'], geometry['end']
    if start is None or target is None:
        return view_profile(geometry)
    direction = target - start
    length = float(np.linalg.norm(direction))
    if length < 1e-7:
        return view_profile(geometry)
    normal, datum = geometry['normal'], geometry['datum']
    radius = .025 if geometry['metric'] and .6 <= geometry['extent'] <= 3. else max(length * .015, 1e-5)
    points = geometry['points'][geometry['valid']]
    raw_height = points @ normal - datum
    projected = points - raw_height[:, None] * normal
    adjusted = geometry['height'][geometry['valid']]
    offset = projected - start
    along = offset @ (direction / length)
    side = np.linalg.norm(offset - along[:, None] * (direction / length), axis=1)
    t = along / length
    corridor = (t >= 0) & (t <= 1) & (side < radius)
    if not corridor.any():
        return view_profile(geometry)
    t, side, heights = t[corridor], side[corridor], adjusted[corridor]
    distances = geometry['distance'][geometry['valid']][corridor]
    indices = np.rint(t * (PROFILE_COUNT - 1)).astype(int)
    elevation = np.full(PROFILE_COUNT, -np.inf)
    observer = np.full(PROFILE_COUNT, np.inf)
    np.maximum.at(elevation, indices, heights)
    np.minimum.at(observer, indices, distances)
    nearby = maximum_filter1d(elevation, size=3, mode='nearest')
    elevation[np.isfinite(elevation)] = nearby[np.isfinite(elevation)]
    sample = (t > 0) & (t < 1)
    if geometry['flat']:
        sample &= geometry['obstacle'][geometry['valid']][corridor]
    t, side, heights = t[sample], side[sample], heights[sample]
    center = 4 * t * (1 - t)
    reach = np.sqrt(np.maximum(radius ** 2 - side ** 2, 0.))
    midpoints = (.105, .7) if radius == .025 else (length * .09, length * .59)
    outcomes = []
    for middle in midpoints:
        clearance = radius + center * middle - heights - reach
        hit = clearance <= 0
        outcomes.append(dict(apex=radius + middle, contact=bool(hit.any()),
                             clearance=float(clearance.min()) if len(clearance) else None,
                             firstContact=float(t[hit].min()) if hit.any() else None))
    return dict(length=length, profile=profile_values(elevation), distanceProfile=profile_values(observer), outcomes=outcomes,
                probeRadius=radius)


def contour_lines(values, valid, levels, stroke):
    height, width = values.shape
    canvas = Image.new('RGBA', (width * 2, height * 2))
    draw = ImageDraw.Draw(canvas)
    corners = (values[:-1, :-1], values[:-1, 1:], values[1:, 1:], values[1:, :-1])
    usable = valid[:-1, :-1] & valid[:-1, 1:] & valid[1:, 1:] & valid[1:, :-1]
    offsets = np.asarray(((0., 0.), (1., 0.), (1., 1.), (0., 1.)))
    for level in levels:
        above = [corner >= level for corner in corners]
        edges = [above[i] != above[(i + 1) % 4] for i in range(4)]
        rows, cols = np.nonzero(usable & (edges[0] | edges[1] | edges[2] | edges[3]))
        for row, col in zip(rows, cols):
            intersections = []
            for i in range(4):
                if edges[i][row, col]:
                    j = (i + 1) % 4
                    first, second = corners[i][row, col], corners[j][row, col]
                    fraction = (level - first) / (second - first)
                    x, y = offsets[i] + (offsets[j] - offsets[i]) * fraction
                    intersections.append(((col + .5 + x) * 2, (row + .5 + y) * 2))
            if len(intersections) == 2:
                draw.line(intersections, fill=stroke, width=1)
            else:
                center_above = sum(corner[row, col] for corner in corners) * .25 >= level
                if center_above != above[0][row, col]:
                    intersections = intersections[1:] + intersections[:1]
                draw.line(intersections[:2], fill=stroke, width=1)
                draw.line(intersections[2:], fill=stroke, width=1)
    return canvas.resize((width, height), Image.Resampling.LANCZOS)


def nice_interval(delta):
    if delta <= 1e-7:
        return 1.
    exponent = 10 ** math.floor(math.log10(delta))
    return next(multiplier * exponent for multiplier in (1, 2, 2.5, 5, 10) if multiplier * exponent >= delta)


def overlay(values, base, support, *, flat=False, metric=False, height=True):
    valid = np.isfinite(values)
    if not valid.any():
        return base.convert('RGB'), None
    useful = valid & ~support if flat else valid
    lo, hi = np.percentile(values[useful if useful.any() else valid], [3, 98])
    if height:
        lo, hi = min(0., lo), max(0., hi)
    interval = .015 if height and flat and metric and .13 <= hi - lo <= .48 else nice_interval((hi - lo) / 16)
    palette = np.array(CONTOUR_PALETTE if height else DISTANCE_PALETTE)
    ramp = np.linspace(lo, max(hi, lo + 1e-7), len(palette))
    filled = np.nan_to_num(values, nan=lo)
    colors = np.stack([np.interp(filled, ramp, channel) for channel in palette.T], axis=-1)
    if height and min(values.shape) > 1:
        slope = binary_erosion(useful, iterations=3)
        if slope.any():
            gy, gx = np.gradient(filled)
            signed = .60 * gx + .80 * gy
            strength = max(.00001, float(np.percentile(np.abs(signed[slope]), 94)))
            light = np.where(slope, np.clip(signed / strength, -1, 1), 0)
            colors += light[:, :, None] * 38
    alpha = np.where(valid, 153 if height else 114, 0)
    if flat:
        colors[support] = (46, 78, 145)
        alpha[support] = 119
    pixels = np.dstack((np.clip(colors, 0, 255), alpha)).astype(np.uint8)
    pixels[~valid] = 0
    layer = Image.fromarray(pixels)
    levels = np.arange((math.floor(lo / interval) + 1) * interval, hi, interval)
    if len(levels) and min(values.shape) > 1:
        lines = np.asarray(contour_lines(filled, useful, levels, (15, 32, 28, 125))).copy()
        lines[~useful] = 0
        layer = Image.alpha_composite(layer, Image.fromarray(lines))
    if layer.size != base.size:
        layer = layer.resize(base.size, Image.Resampling.BILINEAR)
        native_mask = np.asarray(Image.fromarray(valid).resize(base.size, Image.Resampling.NEAREST))
        pixels = np.asarray(layer).copy()
        pixels[~native_mask] = 0
        layer = Image.fromarray(pixels)
    return Image.alpha_composite(base.convert('RGBA'), layer).convert('RGB'), float(interval)
