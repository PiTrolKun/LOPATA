"""Run the locally installed terrain models and write projection assets."""

import argparse
import json
import math
import os
import sys
from pathlib import Path


MODEL_LIMIT = 2048
VIT_TOKENS = 4096
FLAT_SURFACES = frozenset(('bed', 'floor', 'road', 'sidewalk', 'runway', 'path', 'table', 'desk',
                           'counter', 'countertop', 'pool table', 'stage', 'platform', 'playground'))
NATURAL_SURFACES = frozenset(('earth', 'grass', 'ground', 'sand', 'hill', 'mountain', 'land', 'field',
                              'rock', 'water', 'river', 'sea', 'snow', 'dirt track'))
BACKGROUND = frozenset(('wall', 'ceiling', 'windowpane', 'door', 'building', 'house', 'fence', 'sky'))


def parse_request(path):
    scene = json.loads(path.read_text(encoding='utf-8-sig'))
    layout = scene['layout']
    keys = ('viewX', 'viewY', 'viewWidth', 'viewHeight', 'shovelX', 'shovelY', 'enemyX', 'enemyY')
    if any(not number(layout[key], 0, 1) for key in keys):
        raise ValueError('Invalid terrain scene coordinates')
    if (not layout['viewWidth'] or not layout['viewHeight'] or layout['viewX'] + layout['viewWidth'] > 1 + 1e-9
            or layout['viewY'] + layout['viewHeight'] > 1 + 1e-9):
        raise ValueError('Invalid terrain scene rectangle')
    camera = scene['camera']
    if camera.get('view') not in ('top', 'side'):
        raise ValueError('Invalid terrain projection mode')
    for key in ('elevation', 'horizontal', 'vertical'):
        bound = 90 if key == 'elevation' else 180
        if camera.get(key) is not None and not number(camera[key], -bound, bound):
            raise ValueError('Invalid terrain camera angle')
    scale = scene.get('scale')
    if scale is not None and (not number(scale['meters'], 1e-6, 1e6)
                              or any(not number(scale[key], 0, 1) for key in ('x1', 'y1', 'x2', 'y2'))):
        raise ValueError('Invalid terrain calibration line')
    return scene


def number(value, minimum, maximum):
    return type(value) in (int, float) and math.isfinite(value) and minimum <= value <= maximum


def load_rgb(filename):
    from PIL import Image

    with Image.open(filename) as source:
        # Match the stored pixel orientation used by the layout editor.
        rgba = source.convert('RGBA')
        background = Image.new('RGBA', rgba.size, (255, 255, 255, 255))
        return Image.alpha_composite(background, rgba).convert('RGB')


def estimate_geometry(scene_image, weights, device):
    import numpy as np
    import torch
    from moge.model.v2 import MoGeModel

    if not weights.is_file():
        raise FileNotFoundError(weights)
    model = MoGeModel.from_pretrained(weights).to(device).eval()
    pixels = torch.from_numpy(np.asarray(scene_image).copy()).to(device).permute(2, 0, 1).float() / 255.
    with torch.inference_mode():
        result = model.infer(pixels, num_tokens=VIT_TOKENS, apply_mask=False, use_fp16=device.type == 'cuda')
    points = result['points'].float().cpu().numpy()
    intrinsics = result['intrinsics'].float().cpu().numpy()
    valid = result['mask'].cpu().numpy() & np.isfinite(points).all(axis=-1) & (points[..., 2] > 0)
    if (points.shape != (scene_image.height, scene_image.width, 3) or intrinsics.shape != (3, 3)
            or not np.isfinite(intrinsics).all() or np.linalg.det(intrinsics) <= 0):
        raise ValueError('Invalid model geometry')
    return points, valid, intrinsics


def semantic_labels(image, size, weights, device):
    import numpy as np
    import torch
    import torch.nn.functional as functional
    from PIL import Image
    from transformers import AutoImageProcessor, AutoModelForSemanticSegmentation

    processor = AutoImageProcessor.from_pretrained(weights, local_files_only=True)
    model = AutoModelForSemanticSegmentation.from_pretrained(weights, local_files_only=True,
                                                            use_safetensors=True).to(device).eval()
    scale = 1024 / max(image.size)
    width, height = (max(32, round(dimension * scale / 32) * 32) for dimension in image.size)
    pixels = processor(images=image, size={'width': width, 'height': height}, return_tensors='pt').to(device)
    with torch.inference_mode():
        logits = model(**pixels).logits
        labels = functional.interpolate(logits, size=(height, width), mode='bilinear', align_corners=False)
        indices = labels[0].argmax(dim=0).to(torch.uint8).cpu().numpy()
    names = {int(index): name.split(',')[0].strip().lower() for index, name in model.config.id2label.items()}
    if 'sky' not in names.values():
        raise ValueError('The segmentation model has no sky class')
    resized = np.asarray(Image.fromarray(indices).resize(size, Image.Resampling.NEAREST))
    return resized, names, mask_for(resized, names, {'sky'})


def mask_for(labels, names, roles):
    import numpy as np

    return np.isin(labels, [index for index, name in names.items() if name in roles])


def read_mask(filename, source_size, size, description):
    import numpy as np
    from PIL import Image

    if not filename:
        return None
    with Image.open(filename) as mask:
        if mask.size != source_size:
            raise ValueError(f'Invalid dimensions of {description} mask')
        alpha = mask.convert('RGBA').getchannel('A')
        values = alpha if alpha.getextrema() != (255, 255) else mask.convert('L')
        result = np.asarray(values.resize(size, Image.Resampling.NEAREST)) >= 128
    return result


def find_support(labels, names, valid, scene, source_size):
    import numpy as np
    from scipy.ndimage import binary_dilation, label
    from throwing_games_terrain_geometry import image_crop

    size = valid.shape[::-1]
    left, top, right, bottom = image_crop(scene['layout'], size)
    scope = np.zeros(valid.shape, dtype=bool)
    scope[top:bottom, left:right] = valid[top:bottom, left:right]
    visible = labels[scope]
    if not len(visible):
        return scope, None, False, 'none'
    natural = mask_for(labels, names, NATURAL_SURFACES) & scope
    support = read_mask(scene.get('supportMaskPath'), source_size, size, 'support')
    obstacles = read_mask(scene.get('obstacleMaskPath'), source_size, size, 'obstacle')
    surface_type, flat = ('provided', True) if support is not None else ('terrain', False)
    if support is None:
        counts = np.bincount(visible, minlength=max(names) + 1)
        flat_codes = [code for code, name in names.items() if name in FLAT_SURFACES]
        dominant = max(flat_codes, key=lambda code: counts[code], default=None)
        if (dominant is not None and counts[dominant] >= .09 * len(visible)
                and np.count_nonzero(natural) < counts[dominant]):
            support, flat, surface_type = labels == dominant, True, names[dominant]
        else:
            plausible = natural | (scope & mask_for(labels, names, FLAT_SURFACES))
            support = plausible if plausible.any() else scope.copy()
    support &= scope
    if flat and obstacles is None and support.any():
        eligible = scope & ~support & ~mask_for(labels, names, BACKGROUND | FLAT_SURFACES | NATURAL_SURFACES)
        components, _ = label(eligible)
        reach = max(3, round(max(right - left, bottom - top) * .012))
        contact = binary_dilation(support, iterations=reach)
        attached = np.unique(components[contact & eligible])
        obstacles = np.isin(components, attached) & eligible
    return support, obstacles, flat, surface_type


def load_local_worker(path, name):
    import importlib.util

    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def grounder(args, image):
    import torch

    module = load_local_worker(args.florence_script, 'lopata_terrain_florence')
    model, processor = module.load_weights(args.florence)

    def boxes(label):
        task = '<CAPTION_TO_PHRASE_GROUNDING>'
        inputs = processor(images=image, text=task + label, return_tensors='pt')
        with torch.inference_mode():
            output = model.generate(**inputs, max_new_tokens=160, num_beams=3, do_sample=False)
        decoded = processor.batch_decode(output, skip_special_tokens=False)[0]
        result = processor.post_process_generation(decoded, task=task, image_size=image.size)[task]
        return result['bboxes']

    return boxes


def refine_support(args, image, labels, names, support, obstacle, name):
    import numpy as np
    from scipy.ndimage import label

    if not args.sam or obstacle is None or name not in FLAT_SURFACES:
        return support, obstacle, False, False
    module = load_local_worker(args.sam_script, 'lopata_terrain_sam')
    model = module.Sam2Image(args.sam)
    embedding = model.embed(image)
    boxes_for = grounder(args, image) if args.florence else None

    def refine(seed, original, phrase, avoid=None):
        ys, xs = np.nonzero(seed)
        if len(ys) < 64:
            return original, False, False
        left, top, right, bottom = xs.min(), ys.min(), xs.max() + 1, ys.max() + 1
        dx, dy = max(2, round((right - left) * .025)), max(2, round((bottom - top) * .025))
        fallback = [max(0, left - dx), max(0, top - dy), min(image.width, right + dx), min(image.height, bottom + dy)]
        grounded = []
        if boxes_for is not None:
            for box in boxes_for(phrase):
                # Use the same normalized boxes as the image-layer model worker.
                normalized = [min(1000, max(0, round(value * 1000 / extent))) for value, extent in zip(box, image.size * 2)]
                grounded_box = [value * extent / 1000 for value, extent in zip(normalized, image.size * 2)]
                x1, y1, x2, y2 = [round(value) for value in grounded_box]
                if x2 <= x1 or y2 <= y1:
                    continue
                overlap = np.count_nonzero(seed[y1:y2, x1:x2])
                if overlap >= .15 * len(ys):
                    grounded.append((overlap, grounded_box))
        candidates = [(box, True) for _, box in sorted(grounded, reverse=True)[:2]] + [(fallback, False)]
        for box, used_florence in candidates:
            mask, confidence = model.mask(image.size, box, embedding)
            count = np.count_nonzero(mask)
            coverage = np.count_nonzero(mask & seed) / len(ys)
            if confidence < .48 or coverage < (.36 if used_florence else .56) or count > 2.35 * len(ys):
                continue
            if avoid is not None and np.count_nonzero(mask & avoid) > .22 * count:
                continue
            return mask, True, used_florence
        return original, False, False

    support_seed = mask_for(labels, names, {name})
    components, _ = label(support_seed)
    component_ids = np.unique(components[support])
    support_seed = support_seed & np.isin(components, component_ids)
    refined_support, used, used_florence = refine(support_seed, support, name)
    obstacle_codes, counts = np.unique(labels[obstacle], return_counts=True)
    refined_obstacle = obstacle & ~refined_support
    for code in obstacle_codes[np.argsort(-counts)[:4]]:
        seed = labels == code
        visible = seed & refined_obstacle
        if np.count_nonzero(visible) < max(96, .03 * np.count_nonzero(obstacle)):
            continue
        groups, _ = label(seed)
        seed &= np.isin(groups, np.unique(groups[visible]))
        mask, accepted, grounded = refine(seed, visible, names[int(code)], avoid=refined_support)
        if accepted:
            refined_obstacle = (refined_obstacle & ~visible) | mask
            used = True
            used_florence |= grounded
    return refined_support, refined_obstacle, used, used_florence


def save_outputs(args, scene, source, model_image, points, valid, intrinsics, labels, names, sky):
    import numpy as np
    from throwing_games_terrain_geometry import image_crop, overlay, projection, trajectory

    allowed = valid & ~sky
    support, obstacle, flat, surface_type = find_support(labels, names, allowed, scene, source.size)
    sam_used = False
    florence_used = False
    if not scene.get('supportMaskPath') and not scene.get('obstacleMaskPath'):
        support, obstacle, sam_used, florence_used = refine_support(args, model_image, labels, names, support, obstacle, surface_type)
    result = projection(points, allowed, intrinsics, scene, support, obstacle, flat)
    if result is None:
        raise ValueError('The selected region contains no usable scene geometry')
    native_box = image_crop(scene['layout'], source.size)
    model_left, model_top, model_right, model_bottom = result['model_crop']
    window = np.s_[model_top:model_bottom, model_left:model_right]
    base = source.crop(native_box)
    height_image, interval = overlay(result['height'][window], base, result['support'][window],
                                     flat=result['flat'], metric=result['metric'])
    distance_image, _ = overlay(result['distance'][window], base, result['support'][window], height=False)
    args.output.mkdir(parents=True, exist_ok=True)
    height_image.save(args.output / 'height.png')
    distance_image.save(args.output / 'distance.png')
    del height_image, distance_image
    np.savez_compressed(args.output / 'geometry.npz', height=result['height'][window].astype('float32'),
                        distance=result['distance'][window].astype('float32'), support=result['support'][window],
                        obstacle=result['obstacle'][window], sky=sky[window], valid=result['valid'][window],
                        depth=np.where(allowed[window], result['points'][window][..., 2], np.nan).astype('float32'),
                        intrinsics=intrinsics, model_size=model_image.size, model_crop=result['model_crop'],
                        source_size=source.size, native_crop=native_box, datum=result['datum'], normal=result['normal'])
    width, height = base.size
    receipt = dict(width=width, height=height, crop=[native_box[0], native_box[1], width, height],
                   sourceWidth=source.width, sourceHeight=source.height, modelWidth=model_image.width,
                   modelHeight=model_image.height, tokens=VIT_TOKENS, metric=result['metric'], scaleMode=result['scale_mode'],
                   scaleFactor=result['scale_factor'], skyFraction=float(sky[window].mean()), contourInterval=interval,
                   requestedElevation=result['elevation'], estimatedElevation=result['estimated_elevation'],
                   cameraMode=result['camera_mode'], cameraDiscrepancy=result['discrepancy'], support=surface_type,
                   supportCoverage=result['support_coverage'], samUsed=sam_used, florenceUsed=florence_used,
                   **trajectory(result))
    temporary = args.output / 'result.tmp.json'
    temporary.write_text(json.dumps(receipt, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    temporary.replace(args.output / 'result.json')


def main():
    parser = argparse.ArgumentParser()
    for arg in ('request', 'output', 'weights', 'moge', 'utils3d', 'sky'):
        parser.add_argument('--' + arg, type=Path, required=True)
    parser.add_argument('--deps', type=Path)
    parser.add_argument('--sam', type=Path)
    parser.add_argument('--sam-script', type=Path)
    parser.add_argument('--florence', type=Path)
    parser.add_argument('--florence-script', type=Path)
    parser.add_argument('--device', default='cpu')
    args = parser.parse_args()
    os.environ['HF_HUB_OFFLINE'] = '1'
    os.environ['TRANSFORMERS_OFFLINE'] = '1'
    os.environ['HF_HUB_DISABLE_TELEMETRY'] = '1'
    os.environ['HF_HUB_DISABLE_PROGRESS_BARS'] = '1'
    required = (args.moge / 'moge' / 'model' / 'v2.py', args.utils3d / 'utils3d_moge' / '__init__.py',
                args.sky / 'config.json', args.sky / 'preprocessor_config.json', args.sky / 'model.safetensors')
    if args.sam:
        if not args.sam_script:
            parser.error('--sam requires --sam-script')
        required += (args.sam_script, args.sam / 'config.json', args.sam / 'model.safetensors',
                     args.sam / 'preprocessor_config.json')
    if args.florence:
        if not args.florence_script or not args.sam:
            parser.error('--florence requires --florence-script and --sam')
        required += (args.florence_script, args.florence / 'model.safetensors', args.florence / 'convert_mapping.py',
                     args.florence / 'processor' / 'config.json')
    if missing := next((path for path in required if not path.is_file()), None):
        raise FileNotFoundError(missing)
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    if args.deps:
        sys.path.append(str(args.deps.resolve()))
    sys.path.extend((str(args.moge.resolve()), str(args.utils3d.resolve())))

    import torch
    from PIL import Image
    from throwing_games_terrain_geometry import image_crop

    torch.set_num_threads(min(os.cpu_count() or 1, 8))
    torch.set_num_interop_threads(1)
    device = torch.device(args.device)
    if device.type not in ('cuda', 'cpu', 'xpu'):
        raise ValueError('Unsupported terrain compute device')
    scene = parse_request(args.request)
    source = load_rgb(scene['sourcePath'])
    model_image = source.copy()
    model_image.thumbnail((MODEL_LIMIT, MODEL_LIMIT), Image.Resampling.LANCZOS)
    left, top, right, bottom = image_crop(scene['layout'], model_image.size)
    if right - left < 2 or bottom - top < 2:
        raise ValueError('The selected region is too small for the terrain model')
    print(f'MoGe-2: {model_image.width}x{model_image.height}, {VIT_TOKENS} tokens, {device}', flush=True)
    points, valid, intrinsics = estimate_geometry(model_image, args.weights, device)
    print(f'SegFormer: classifying the visible scene on {device}', flush=True)
    labels, names, sky = semantic_labels(source, model_image.size, args.sky, device)
    print('Building terrain projection', flush=True)
    save_outputs(args, scene, source, model_image, points, valid, intrinsics, labels, names, sky)


if __name__ == '__main__':
    main()
