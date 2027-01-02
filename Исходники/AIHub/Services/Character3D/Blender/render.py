# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2027 LOPATA contributors
# Static, offline Blender adapter. Only consumes numeric scene data from this job.
from array import array
import hashlib
import json
import math
from pathlib import Path
import re
import sys

import bpy
from mathutils import Matrix, Vector

ROOT = Path(__file__).resolve().parent
VERSION = (4, 5, 18)
HEX = re.compile(r"#[a-fA-F0-9]{6}")
FACE_TINT = "LopataFaceTint"


def require(condition):
    if not condition:
        raise ValueError("Invalid 3D scene")


def number(value, lower=-10_000, upper=10_000):
    require(type(value) in (float, int) and lower <= value <= upper)
    return value


def vector(values):
    require(isinstance(values, list) and len(values) == 3)
    return Vector([number(x) for x in values])


def color(value):
    require(isinstance(value, str) and HEX.fullmatch(value))

    def channel(x):
        x /= 255.0
        return x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4

    return [channel(int(value[i:i + 2], 16)) for i in (1, 3, 5)] + [1.0]


def place(obj, position, target, up=None):
    eye = vector(position)
    back = eye - vector(target)
    require(back.length > 1e-5)
    back.normalize()
    if up is None:
        obj.location = eye
        obj.rotation_euler = (-back).to_track_quat('-Z', 'Y').to_euler()
        return
    right = vector(up).cross(back)
    require(right.length > 1e-6)
    right.normalize()
    basis = Matrix((right, back.cross(right), back)).transposed().to_4x4()
    basis.translation = eye
    obj.matrix_world = basis


def create_camera(scene, desc, aspect):
    data = bpy.data.cameras.new("Frame")
    obj = bpy.data.objects.new("Camera", data)
    scene.collection.objects.link(obj)
    scene.camera = obj
    place(obj, desc["position"], desc["target"], desc.get("up", [0, 0, 1]))
    data.sensor_fit = 'HORIZONTAL'
    data.clip_start = number(desc.get("near", .01), .0001, 1000)
    data.clip_end = number(desc.get("far", 1000), data.clip_start + .0001, 100_000)
    if desc["projection"] == "orthographic":
        data.type = 'ORTHO'
        data.ortho_scale = number(desc["orthoHeight"], .001, 10_000) * aspect
    else:
        require(desc["projection"] == "perspective")
        angle = math.radians(number(desc["fovY"], 1, 170))
        lens = data.sensor_width / (2 * aspect * math.tan(angle / 2))
        require(1 <= lens <= 5000)
        data.lens = lens


def create_material(desc):
    mat = bpy.data.materials.new("Surface")
    mat.use_nodes = True
    node = mat.node_tree.nodes.get("Principled BSDF")
    node.inputs["Base Color"].default_value = color(desc["color"])
    if desc.get("faceTint", False):
        require(desc["color"].lower() == "#ffffff")
        tint = mat.node_tree.nodes.new("ShaderNodeVertexColor")
        tint.layer_name = FACE_TINT
        mat.node_tree.links.new(tint.outputs["Color"], node.inputs["Base Color"])
    node.inputs["Roughness"].default_value = number(desc.get("roughness", .6), 0, 1)
    node.inputs["Metallic"].default_value = number(desc.get("metalness", 0), 0, 1)
    return mat


def create_mesh(scene, desc):
    positions, indices = desc["positions"], desc["indices"]
    require(isinstance(positions, list) and len(positions) >= 9 and len(positions) % 3 == 0)
    require(isinstance(indices, list) and len(indices) >= 3 and len(indices) % 3 == 0)
    n, t = len(positions) // 3, len(indices) // 3
    require(all(number(v) == v for v in positions))
    require(all(type(i) is int and 0 <= i < n for i in indices))
    require(type(desc.get("smooth", True)) is bool)
    palette = desc.get("materials", [desc])
    require(isinstance(palette, list) and 1 <= len(palette) <= 256)
    require(all(isinstance(m, dict) and type(m.get("faceTint", False)) is bool for m in palette))
    tinted = any(m.get("faceTint", False) for m in palette)
    require(("colors" in desc) == tinted)
    if tinted:
        rgb = desc["colors"]
        require(isinstance(rgb, list) and len(rgb) == 3 * n)
        require(all(number(v, 0, 1) == v for v in rgb))
    faces = desc.get("materialIndices")
    if faces is None:
        require(len(palette) == 1)
    else:
        require(isinstance(faces, list) and len(faces) == t)
        require(all(type(i) is int and 0 <= i < len(palette) for i in faces))
    mesh = bpy.data.meshes.new("Part")
    mesh.from_pydata(list(zip(*[iter(positions)] * 3)), [], list(zip(*[iter(indices)] * 3)))
    if tinted:
        # RGB is already scene-linear. Assign by vertex before face validation
        # so a discarded zero-area triangle cannot shift the colour indices.
        layer = mesh.color_attributes.new(name=FACE_TINT, type='FLOAT_COLOR', domain='POINT')
        rgba = array('f', [1.0]) * (4 * n)
        for channel in range(3):
            rgba[channel::4] = array('f', rgb[channel::3])
        layer.data.foreach_set("color", rgba)
    for material in palette:
        mesh.materials.append(create_material(material))
    if faces is not None:
        mesh.polygons.foreach_set('material_index', faces)
    if desc.get("smooth", True):
        mesh.polygons.foreach_set('use_smooth', [True] * t)
    # Discard zero-area triangles introduced at UV seams without changing face roles.
    mesh.validate(verbose=False)
    require(len(mesh.polygons) > 0)
    mesh.update()
    scene.collection.objects.link(bpy.data.objects.new("Object", mesh))


def configure_lighting(scene, job):
    # Keep the camera background independent of the ambient radiance.
    world = bpy.data.worlds.new("Studio")
    scene.world = world
    world.use_nodes = True
    nodes = world.node_tree.nodes
    links = world.node_tree.links
    bg = nodes.get("Background")
    mix = nodes.new("ShaderNodeMixRGB")
    mix.inputs[1].default_value = (.20, .20, .20, 1)
    mix.inputs[2].default_value = color(job.get("background", "#798598"))
    links.new(nodes.new("ShaderNodeLightPath").outputs["Is Camera Ray"], mix.inputs[0])
    links.new(mix.outputs[0], bg.inputs["Color"])
    lights = job.get("lights", [
        {"position": [-2.4, -3.4, 3.9], "power": 310, "size": 3.1},
        {"position": [2.4, -1.5, 2.0], "power": 110, "size": 2.5},
        {"position": [1.5, 2.3, 3.1], "power": 190, "size": 1.8}
    ])
    require(isinstance(lights, list) and len(lights) <= 16)
    for light in lights:
        data = bpy.data.lights.new("Softbox", type='AREA')
        data.energy = number(light["power"], 0, 100000)
        data.size = number(light.get("size", 3), .001, 1000)
        data.color = color(light.get("color", "#FFFFFF"))[:3]
        obj = bpy.data.objects.new("Light", data)
        scene.collection.objects.link(obj)
        place(obj, light["position"], light.get("target", [0, 0, 1]))
    return [dict(position=light["position"], target=light.get("target", [0, 0, 1]),
                 color=light.get("color", "#FFFFFF"), size=light.get("size", 3), power=light["power"])
            for light in lights]


def render():
    require(bpy.app.version == VERSION and bpy.app.background and not bpy.app.online_access)
    identifier = sys.argv[sys.argv.index("--") + 1]
    require(re.fullmatch(r"[a-f0-9]{32}", identifier))
    raw = (ROOT / "scene.json").read_bytes()
    require(len(raw) <= 64 * 1024 * 1024)
    digest = hashlib.sha256(raw).hexdigest()
    job = json.loads(raw)
    del raw
    require(job["version"] == 1)
    width, height = job["width"], job["height"]
    require(all(type(v) is int and 16 <= v <= 8192 for v in (width, height)))
    require(width * height <= 16_777_216)
    meshes = job["meshes"]
    require(isinstance(meshes, list) and 1 <= len(meshes) <= 512)
    require(sum(len(m["positions"]) for m in meshes) <= 3_000_000)
    require(sum(len(m["indices"]) for m in meshes) <= 6_000_000)
    require(sum(len(m.get("materials", [m])) for m in meshes) <= 2048)
    require(type(job.get("transparent", False)) is bool)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    create_camera(scene, job["camera"], width / height)
    lights = configure_lighting(scene, job)
    for mesh in meshes:
        create_mesh(scene, mesh)
    settings = scene.render
    settings.engine = 'CYCLES'
    scene.cycles.device = 'CPU'
    samples = job.get("samples", 12)
    require(type(samples) is int and 1 <= samples <= 256)
    scene.cycles.samples = samples
    scene.cycles.use_adaptive_sampling = False
    scene.cycles.use_denoising = True
    scene.cycles.denoiser = 'OPENIMAGEDENOISE'
    scene.cycles.seed = 13
    scene.cycles.max_bounces = 3
    settings.resolution_x, settings.resolution_y = width, height
    settings.resolution_percentage = 100
    settings.film_transparent = job.get("transparent", False)
    settings.image_settings.file_format = 'PNG'
    settings.image_settings.color_mode = 'RGBA'
    settings.image_settings.color_depth = '8'
    settings.use_stamp = False
    settings.use_stamp_render_time = False
    scene.view_settings.view_transform = 'Standard'
    output = ROOT / "frame.png"
    settings.filepath = str(output)
    bpy.context.view_layer.update()
    world_to_camera = [list(row) for row in scene.camera.matrix_world.inverted()]
    print("LOPATA_RENDER " + identifier, flush=True)
    require(bpy.ops.render.render(write_still=True) == {'FINISHED'})
    camera = job["camera"]
    lens = "orthoHeight" if camera["projection"] == "orthographic" else "fovY"
    projection = dict(position=camera["position"], target=camera["target"], up=camera.get("up", [0, 0, 1]),
                      near=scene.camera.data.clip_start, far=scene.camera.data.clip_end, projection=camera["projection"])
    projection[lens] = camera[lens]
    proof = dict(jobId=identifier, sceneSha256=digest, rawPngSha256=hashlib.sha256(output.read_bytes()).hexdigest(),
                 version=bpy.app.version_string, engine=settings.engine, device=scene.cycles.device,
                 samples=samples, seed=scene.cycles.seed, denoiser=scene.cycles.denoiser,
                 maxBounces=scene.cycles.max_bounces, colorSpace=scene.display_settings.display_device,
                 viewTransform=scene.view_settings.view_transform, width=width, height=height,
                 transparent=settings.film_transparent, ambient=.2, background=job.get("background", "#798598"),
                 camera=projection, worldToCamera=world_to_camera, lights=lights)
    (ROOT / "proof.json").write_text(json.dumps(proof, allow_nan=False), encoding="utf-8")
    print("LOPATA_DONE " + identifier, flush=True)


if __name__ == "__main__":
    render()
