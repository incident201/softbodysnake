"""Turn the downloaded Blendkit scan into the SoftBodySnake gameplay apple."""

from __future__ import annotations

import math
import os
from pathlib import Path

import bpy
import numpy as np
from mathutils import Vector


OUTPUT = Path(r"C:\Users\lampp\Documents\SoftBodySnake\art\blender\apple")
RENDERS = OUTPUT / "renders"
TEXTURES = OUTPUT / "textures"


def set_input(node, name, value):
    socket = node.inputs.get(name)
    if socket is not None:
        socket.default_value = value


def look_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def select_only(objects):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.hide_set(False)
        obj.hide_render = False
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]


def new_principled(name, color, roughness, coat=0.0, coat_roughness=0.1):
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    nodes.clear()
    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    set_input(principled, "Base Color", color)
    set_input(principled, "Metallic", 0.0)
    set_input(principled, "Roughness", roughness)
    set_input(principled, "IOR", 1.46)
    set_input(principled, "Coat Weight", coat)
    set_input(principled, "Coat Roughness", coat_roughness)
    links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def make_red_albedo(source_image):
    width, height = source_image.size
    source_pixels = np.empty(len(source_image.pixels), dtype=np.float32)
    source_image.pixels.foreach_get(source_pixels)
    source_rgba = source_pixels.reshape((-1, 4))
    source_rgb = source_rgba[:, :3]
    luminance = source_rgb @ np.array((0.2126, 0.7152, 0.0722), dtype=np.float32)

    positions = np.array((0.00, 0.10, 0.26, 0.48, 0.72), dtype=np.float32)
    red_palette = np.array(
        (
            (0.085, 0.0008, 0.00025),
            (0.190, 0.0018, 0.00045),
            (0.360, 0.0048, 0.00100),
            (0.570, 0.0120, 0.00300),
            (0.740, 0.0300, 0.00700),
        ),
        dtype=np.float32,
    )
    result = np.empty_like(source_rgba)
    for channel in range(3):
        result[:, channel] = np.interp(luminance, positions, red_palette[:, channel])
    result[:, 3] = source_rgba[:, 3]

    image = bpy.data.images.new("Apple_Albedo_Red", width=width, height=height, alpha=True)
    image.colorspace_settings.name = "sRGB"
    image.pixels.foreach_set(result.reshape(-1))
    image.filepath_raw = str(TEXTURES / "apple_albedo_red.png")
    image.file_format = "PNG"
    image.save()
    image.pack()
    return image


def make_apple_material(albedo, normal_image):
    material = bpy.data.materials.new("Apple_Red_Waxy_PBR")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    nodes.clear()

    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    albedo_node = nodes.new("ShaderNodeTexImage")
    normal_node = nodes.new("ShaderNodeTexImage")
    normal_map = nodes.new("ShaderNodeNormalMap")
    albedo_node.image = albedo
    albedo_node.interpolation = "Linear"
    normal_node.image = normal_image
    normal_node.interpolation = "Linear"
    normal_image.colorspace_settings.name = "Non-Color"

    set_input(principled, "Metallic", 0.0)
    set_input(principled, "Roughness", 0.31)
    set_input(principled, "IOR", 1.46)
    set_input(principled, "Coat Weight", 0.22)
    set_input(principled, "Coat Roughness", 0.14)
    set_input(principled, "Subsurface Weight", 0.028)
    set_input(normal_map, "Strength", 0.18)

    links.new(albedo_node.outputs["Color"], principled.inputs["Base Color"])
    links.new(normal_node.outputs["Color"], normal_map.inputs["Color"])
    links.new(normal_map.outputs["Normal"], principled.inputs["Normal"])
    links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def create_tube(name, points, radii, material, radial_segments=20):
    vertices = []
    faces = []
    ring_starts = []
    for index, (point, radius) in enumerate(zip(points, radii, strict=True)):
        before = points[max(index - 1, 0)]
        after = points[min(index + 1, len(points) - 1)]
        tangent = (after - before).normalized()
        reference = Vector((1.0, 0.0, 0.0))
        if abs(tangent.dot(reference)) > 0.88:
            reference = Vector((0.0, 1.0, 0.0))
        side = (reference - tangent * tangent.dot(reference)).normalized()
        normal = tangent.cross(side).normalized()
        ring_starts.append(len(vertices))
        for radial in range(radial_segments):
            angle = math.tau * radial / radial_segments
            offset = side * math.cos(angle) * radius + normal * math.sin(angle) * radius
            vertices.append(tuple(point + offset))

    for ring in range(len(points) - 1):
        for radial in range(radial_segments):
            next_radial = (radial + 1) % radial_segments
            faces.append(
                (
                    ring_starts[ring] + radial,
                    ring_starts[ring] + next_radial,
                    ring_starts[ring + 1] + next_radial,
                    ring_starts[ring + 1] + radial,
                )
            )
    vertices.extend((tuple(points[0]), tuple(points[-1])))
    start_cap = len(vertices) - 2
    end_cap = len(vertices) - 1
    for radial in range(radial_segments):
        next_radial = (radial + 1) % radial_segments
        faces.append((start_cap, ring_starts[0] + next_radial, ring_starts[0] + radial))
        faces.append((end_cap, ring_starts[-1] + radial, ring_starts[-1] + next_radial))

    mesh = bpy.data.meshes.new(name + "_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.data.materials.append(material)
    for polygon in mesh.polygons:
        polygon.use_smooth = True
    return obj


def create_stem(attachment, material):
    points = []
    radii = []
    for index in range(18):
        t = index / 17.0
        points.append(
            Vector(
                (
                    attachment.x + 0.0038 * t + 0.0007 * math.sin(math.pi * t),
                    attachment.y + 0.0012 * t,
                    attachment.z - 0.0007 + 0.0215 * t,
                )
            )
        )
        radii.append(0.00255 * (1.0 - 0.30 * t))
    return create_tube("Apple_Stem", points, radii, material), points


def create_leaf(attachment, material):
    length_segments = 28
    width_segments = 8
    length = 0.0275
    max_half_width = 0.0075
    forward = Vector((0.90, 0.28, 0.33)).normalized()
    side = Vector((-forward.y, forward.x, 0.0)).normalized()
    up = Vector((0.0, 0.0, 1.0))
    vertices = []
    faces = []

    for longitudinal in range(length_segments + 1):
        t = longitudinal / length_segments
        center = attachment + forward * (length * t)
        center += up * (0.0015 * math.sin(math.pi * t) - 0.0005 * t)
        half_width = max_half_width * math.sin(math.pi * t) ** 0.72
        for lateral in range(width_segments + 1):
            q = lateral / width_segments * 2.0 - 1.0
            camber = 0.0008 * (1.0 - q * q) * math.sin(math.pi * t)
            vertices.append(tuple(center + side * (q * half_width) + up * camber))

    row = width_segments + 1
    for longitudinal in range(length_segments):
        for lateral in range(width_segments):
            start = longitudinal * row + lateral
            faces.append((start, start + 1, start + row + 1, start + row))

    mesh = bpy.data.meshes.new("Apple_Leaf_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new("Apple_Leaf", mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.data.materials.append(material)
    for polygon in mesh.polygons:
        polygon.use_smooth = True
    solidify = obj.modifiers.new("Leaf_Thickness", "SOLIDIFY")
    solidify.thickness = 0.00032
    solidify.offset = 0.0
    bevel = obj.modifiers.new("Leaf_Edge_Soften", "BEVEL")
    bevel.width = 0.00016
    bevel.segments = 2
    select_only([obj])
    bpy.ops.object.modifier_apply(modifier=solidify.name)
    bpy.ops.object.modifier_apply(modifier=bevel.name)
    return obj


def find_stem_attachment(body):
    points = [body.matrix_world @ vertex.co for vertex in body.data.vertices]
    max_z = max(point.z for point in points)
    min_z = min(point.z for point in points)
    height = max_z - min_z
    width = max(body.dimensions.x, body.dimensions.y)
    search_radius = width * 0.18
    candidates = [
        point
        for point in points
        if point.z > max_z - height * 0.30
        and math.hypot(point.x, point.y) < search_radius
    ]
    if not candidates:
        raise RuntimeError("Could not locate the apple's stem dimple")
    dimple_z = min(point.z for point in candidates)
    bottom_band = [point for point in candidates if point.z <= dimple_z + height * 0.018]
    attachment = sum(bottom_band, Vector()) / len(bottom_band)
    print(
        "DIMPLE",
        tuple(round(value, 6) for value in attachment),
        "samples",
        len(bottom_band),
    )
    return attachment


def add_area(name, location, energy, size, color, target):
    data = bpy.data.lights.new(name, "AREA")
    data.energy = energy
    data.shape = "DISK"
    data.size = size
    data.color = color
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    look_at(obj, target)
    return obj


def add_sun(name, location, energy, angle, color, target, specular_factor=1.0):
    data = bpy.data.lights.new(name, "SUN")
    data.energy = energy
    data.angle = angle
    data.color = color
    data.specular_factor = specular_factor
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    look_at(obj, target)
    return obj


def configure_preview(asset_objects):
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    scene.view_settings.look = "Medium Contrast"
    scene.view_settings.exposure = 0.20

    world = scene.world or bpy.data.worlds.new("Apple Preview World")
    scene.world = world
    world.use_nodes = True
    world.node_tree.nodes.clear()
    background = world.node_tree.nodes.new("ShaderNodeBackground")
    output = world.node_tree.nodes.new("ShaderNodeOutputWorld")
    background.inputs["Color"].default_value = (0.045, 0.026, 0.012, 1.0)
    background.inputs["Strength"].default_value = 0.12
    world.node_tree.links.new(background.outputs["Background"], output.inputs["Surface"])

    ground_material = new_principled("Preview_Sand", (0.34, 0.13, 0.025, 1.0), 0.78)
    bpy.ops.mesh.primitive_plane_add(size=8.00, location=(0.0, 0.0, -0.0012))
    ground = bpy.context.object
    ground.name = "Preview_Ground"
    ground.data.materials.append(ground_material)

    target = Vector((0.0, 0.0, 0.040))
    add_sun(
        "Apple_Key",
        (-3.0, -4.0, 8.0),
        2.1,
        math.radians(18.0),
        (1.0, 0.72, 0.48),
        target,
    )
    add_sun(
        "Apple_Sky_Fill",
        (4.0, 2.0, 6.0),
        1.40,
        math.radians(28.0),
        (0.55, 0.70, 1.0),
        target,
        specular_factor=0.0,
    )

    camera_data = bpy.data.cameras.new("Apple_Preview_Camera")
    camera_data.type = "ORTHO"
    camera = bpy.data.objects.new("Apple_Preview_Camera", camera_data)
    bpy.context.scene.collection.objects.link(camera)
    scene.camera = camera

    views = (
        ("apple_downloaded_v2_hero.png", (0.13, -0.17, 0.125), (0.0, 0.0, 0.041), 0.142, (900, 900)),
        ("apple_downloaded_v2_game.png", (0.0, -0.12, 0.30), (0.0, 0.0, 0.034), 0.155, (900, 900)),
        ("apple_downloaded_v2_game_scale.png", (0.0, -0.55, 1.10), (0.0, 0.0, 0.010), 1.65, (1200, 700)),
    )
    for filename, location, view_target, ortho_scale, resolution in views:
        camera.location = location
        camera.data.ortho_scale = ortho_scale
        look_at(camera, view_target)
        scene.render.resolution_x, scene.render.resolution_y = resolution
        scene.render.filepath = str(RENDERS / filename)
        bpy.ops.render.render(write_still=True)
        print("RENDERED", scene.render.filepath)

    for obj in asset_objects:
        obj.hide_render = False


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    RENDERS.mkdir(parents=True, exist_ok=True)
    TEXTURES.mkdir(parents=True, exist_ok=True)

    body = bpy.data.objects.get("apple_mesh")
    if body is None:
        raise RuntimeError("Run this script with the downloaded Blendkit .blend file")

    body_world = body.matrix_world.copy()
    body.parent = None
    body.matrix_world = body_world
    for obj in tuple(bpy.data.objects):
        if obj is not body:
            bpy.data.objects.remove(obj, do_unlink=True)

    body.name = "Apple_Body"
    body.data.name = "Apple_Body_Mesh"
    for polygon in body.data.polygons:
        polygon.use_smooth = True

    corners = [body.matrix_world @ Vector(corner) for corner in body.bound_box]
    center_xy = Vector(
        (
            sum(point.x for point in corners) / 8.0,
            sum(point.y for point in corners) / 8.0,
            0.0,
        )
    )
    min_z = min(point.z for point in corners)
    body.matrix_world.translation += Vector((-center_xy.x, -center_xy.y, -min_z))
    corners = [body.matrix_world @ Vector(corner) for corner in body.bound_box]
    attachment = find_stem_attachment(body)

    source_albedo = bpy.data.images.get("Apple2k_C.jpg")
    source_normal = bpy.data.images.get("Apple2k_N.png")
    if source_albedo is None or source_normal is None:
        raise RuntimeError("Packed apple textures were not found")
    albedo = make_red_albedo(source_albedo)
    apple_material = make_apple_material(albedo, source_normal)
    body.data.materials.clear()
    body.data.materials.append(apple_material)
    body["asset_role"] = "gameplay_apple_body"
    body["source"] = "Blendkit Photorealistic Apple, optimized"

    stem_material = new_principled("Apple_Stem_Brown", (0.010, 0.0022, 0.0004, 1.0), 0.58, 0.02, 0.24)
    leaf_material = new_principled("Apple_Leaf_Green", (0.0035, 0.038, 0.0008, 1.0), 0.52, 0.03, 0.22)
    stem, stem_points = create_stem(attachment, stem_material)
    leaf = create_leaf(stem_points[14], leaf_material)
    stem["asset_role"] = "gameplay_apple_stem"
    leaf["asset_role"] = "gameplay_apple_leaf"

    root = bpy.data.objects.new("Apple_Runtime_Root", None)
    bpy.context.scene.collection.objects.link(root)
    for obj in (body, stem, leaf):
        obj.parent = root

    asset_objects = [root, body, stem, leaf]
    select_only(asset_objects)
    bpy.ops.file.pack_all()
    bpy.ops.wm.save_as_mainfile(filepath=str(OUTPUT / "apple_model.blend"))

    select_only(asset_objects)
    bpy.ops.export_scene.gltf(
        filepath=str(OUTPUT / "apple_model.glb"),
        export_format="GLB",
        use_selection=True,
        export_apply=True,
        export_yup=True,
    )
    select_only(asset_objects)
    bpy.ops.export_scene.fbx(
        filepath=str(OUTPUT / "apple_model.fbx"),
        use_selection=True,
        apply_unit_scale=True,
        axis_forward="-Z",
        axis_up="Y",
        mesh_smooth_type="FACE",
        use_mesh_modifiers=True,
        use_custom_props=True,
    )

    configure_preview(asset_objects)
    bpy.ops.wm.save_as_mainfile(filepath=str(OUTPUT / "apple_preview.blend"))
    print("BODY", len(body.data.vertices), len(body.data.polygons), tuple(round(v, 5) for v in body.dimensions))
    print("DONE", OUTPUT)


if __name__ == "__main__":
    main()
