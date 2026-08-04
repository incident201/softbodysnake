"""Create the SoftBodySnake presentation model and its runtime template.

Run with Blender, not regular Python::

    blender --background --python tools/blender/create_snake.py -- \
        --output art/blender/snake

The curved object is a presentation asset.  ``Snake_Runtime_Body`` is the
straight, normalized runtime template.  Its second UV set and ``SnakeData``
point attribute store ``(u, radial_v)`` so Unity can bend every longitudinal
ring along the live FEM centreline and apply a per-section radius.
"""

from __future__ import annotations

import argparse
import math
import sys
from pathlib import Path
from typing import Callable

import bpy
from mathutils import Vector


Centerline = Callable[[float], Vector]
MODEL_REVISION = "sausage_v3"


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    return parser.parse_args(args)


def set_input(node: bpy.types.Node, name: str, value) -> None:
    socket = node.inputs.get(name)
    if socket is not None:
        socket.default_value = value


def clear_scene() -> None:
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for datablocks in (
        bpy.data.meshes,
        bpy.data.curves,
        bpy.data.materials,
        bpy.data.cameras,
        bpy.data.lights,
    ):
        for datablock in list(datablocks):
            if datablock.users == 0:
                datablocks.remove(datablock)


def make_collection(name: str) -> bpy.types.Collection:
    collection = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(collection)
    return collection


def move_to_collection(obj: bpy.types.Object, collection: bpy.types.Collection) -> None:
    for owner in list(obj.users_collection):
        owner.objects.unlink(obj)
    collection.objects.link(obj)


def set_collection_visible(collection: bpy.types.Collection, visible: bool) -> None:
    collection.hide_render = not visible
    collection.hide_viewport = not visible


def smoothstep(edge0: float, edge1: float, value: float) -> float:
    if edge0 == edge1:
        return 0.0
    x = max(0.0, min(1.0, (value - edge0) / (edge1 - edge0)))
    return x * x * (3.0 - 2.0 * x)


def radius_profile(u: float) -> float:
    """A single sausage-like volume with almost symmetric rounded ends."""
    head_round_length = 0.075
    tail_round_length = 0.085

    if u < head_round_length:
        x = (u - head_round_length) / head_round_length
        return math.sqrt(max(0.0, 1.0 - x * x))

    tail_start = 1.0 - tail_round_length
    if u > tail_start:
        x = (u - tail_start) / tail_round_length
        return math.sqrt(max(0.0, 1.0 - x * x))

    return 1.0


def tangent_xy(centerline: Centerline, u: float) -> Vector:
    eps = 1.0e-4
    before = centerline(max(0.0, u - eps))
    after = centerline(min(1.0, u + eps))
    tangent = after - before
    tangent.z = 0.0
    if tangent.length_squared < 1.0e-10:
        tangent = Vector((1.0, 0.0, 0.0))
    return tangent.normalized()


def make_body_mesh(
    name: str,
    centerline: Centerline,
    material: bpy.types.Material,
    collection: bpy.types.Collection,
    *,
    base_radius: float = 0.48,
    longitudinal_rings: int = 256,
    radial_segments: int = 40,
) -> bpy.types.Object:
    vertices: list[tuple[float, float, float]] = []
    faces: list[tuple[int, ...]] = []
    vertex_runtime_data: list[tuple[float, float, float, float]] = []

    up = Vector((0.0, 0.0, 1.0))
    ring_starts: list[int] = []

    # Endpoints are represented by cap vertices.  Rings deliberately avoid
    # u=0 and u=1 to prevent degenerate circles at the rounded tips.
    for ring in range(longitudinal_rings):
        u = (ring + 1.0) / (longitudinal_rings + 1.0)
        radius = base_radius * radius_profile(u)
        vertical_radius = radius * 0.86
        center = centerline(u).copy()
        # A constant centre height makes both end profiles true rounded caps.
        # Letting the centre follow the shrinking radius creates a wedge that
        # visually reads as a separate head or a thread-like tail.
        center.z += base_radius * 0.86 * 0.82 + 0.035
        tangent = tangent_xy(centerline, u)
        side = Vector((-tangent.y, tangent.x, 0.0)).normalized()

        ring_starts.append(len(vertices))
        for radial in range(radial_segments):
            v = radial / radial_segments
            angle = math.tau * v
            c = math.cos(angle)
            s = math.sin(angle)

            # The lower half compresses subtly against the ground while the
            # upper half remains round enough to carry a broad highlight.
            vertical_component = s * vertical_radius
            if vertical_component < 0.0:
                vertical_component *= 0.82
            point = center + side * (c * radius) + up * vertical_component
            vertices.append(tuple(point))
            vertex_runtime_data.append((u, v, radius_profile(u), 1.0))

    for ring in range(longitudinal_rings - 1):
        current = ring_starts[ring]
        following = ring_starts[ring + 1]
        for radial in range(radial_segments):
            next_radial = (radial + 1) % radial_segments
            faces.append(
                (
                    current + radial,
                    current + next_radial,
                    following + next_radial,
                    following + radial,
                )
            )

    front_center = centerline(0.0).copy()
    front_center.z += base_radius * 0.86 * 0.82 + 0.035
    front_index = len(vertices)
    vertices.append(tuple(front_center))
    vertex_runtime_data.append((0.0, 0.5, 0.0, 1.0))

    tail_center = centerline(1.0).copy()
    tail_center.z += base_radius * 0.86 * 0.82 + 0.035
    tail_index = len(vertices)
    vertices.append(tuple(tail_center))
    vertex_runtime_data.append((1.0, 0.5, 0.0, 1.0))

    first_ring = ring_starts[0]
    last_ring = ring_starts[-1]
    for radial in range(radial_segments):
        next_radial = (radial + 1) % radial_segments
        faces.append((front_index, first_ring + next_radial, first_ring + radial))
        faces.append((tail_index, last_ring + radial, last_ring + next_radial))

    mesh = bpy.data.meshes.new(f"{name}_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()

    obj = bpy.data.objects.new(name, mesh)
    collection.objects.link(obj)
    obj.data.materials.append(material)

    for polygon in mesh.polygons:
        polygon.use_smooth = True

    uv_main = mesh.uv_layers.new(name="UVMap")
    uv_runtime = mesh.uv_layers.new(name="SnakeRuntime")
    for polygon in mesh.polygons:
        for loop_index in polygon.loop_indices:
            vertex_index = mesh.loops[loop_index].vertex_index
            u, v, _, _ = vertex_runtime_data[vertex_index]
            uv_main.data[loop_index].uv = (u * 4.0, v)
            uv_runtime.data[loop_index].uv = (u, v)

    runtime_attribute = mesh.color_attributes.new(
        name="SnakeData", type="FLOAT_COLOR", domain="POINT"
    )
    for index, data in enumerate(vertex_runtime_data):
        runtime_attribute.data[index].color = data

    obj["runtime_deformation"] = "sample FEM centreline by SnakeRuntime.x"
    obj["runtime_radius"] = "interpolated FEM section radius * radius_profile(u)"
    obj["head_u"] = 0.0
    obj["tail_u"] = 1.0
    obj["longitudinal_rings"] = longitudinal_rings
    obj["radial_segments"] = radial_segments
    return obj


def make_principled_material(
    name: str,
    base_color: tuple[float, float, float, float],
    *,
    roughness: float,
    coat_weight: float = 0.0,
    coat_roughness: float = 0.1,
    subsurface_weight: float = 0.0,
    metallic: float = 0.0,
) -> bpy.types.Material:
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    nodes = material.node_tree.nodes
    nodes.clear()
    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    set_input(principled, "Base Color", base_color)
    set_input(principled, "Roughness", roughness)
    set_input(principled, "Metallic", metallic)
    set_input(principled, "IOR", 1.45)
    set_input(principled, "Coat Weight", coat_weight)
    set_input(principled, "Coat Roughness", coat_roughness)
    set_input(principled, "Subsurface Weight", subsurface_weight)
    set_input(principled, "Subsurface Scale", 0.22)
    material.node_tree.links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def make_snake_material() -> bpy.types.Material:
    material = bpy.data.materials.new("Snake_Green_SSS_Clearcoat")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    nodes.clear()

    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    texcoord = nodes.new("ShaderNodeTexCoord")
    broad_noise = nodes.new("ShaderNodeTexNoise")
    micro_noise = nodes.new("ShaderNodeTexNoise")
    color_ramp = nodes.new("ShaderNodeValToRGB")
    bump = nodes.new("ShaderNodeBump")

    broad_noise.noise_dimensions = "3D"
    set_input(broad_noise, "Scale", 2.7)
    set_input(broad_noise, "Detail", 5.0)
    set_input(broad_noise, "Roughness", 0.62)

    micro_noise.noise_dimensions = "3D"
    set_input(micro_noise, "Scale", 85.0)
    set_input(micro_noise, "Detail", 3.0)
    set_input(micro_noise, "Roughness", 0.72)

    ramp = color_ramp.color_ramp
    ramp.elements[0].position = 0.24
    ramp.elements[0].color = (0.018, 0.14, 0.004, 1.0)
    ramp.elements[1].position = 0.79
    ramp.elements[1].color = (0.16, 0.68, 0.025, 1.0)

    set_input(principled, "Roughness", 0.24)
    set_input(principled, "IOR", 1.41)
    set_input(principled, "Coat Weight", 0.48)
    set_input(principled, "Coat Roughness", 0.075)
    set_input(principled, "Subsurface Weight", 0.16)
    set_input(principled, "Subsurface Scale", 0.24)
    set_input(principled, "Subsurface Radius", (0.55, 1.0, 0.28))

    set_input(bump, "Strength", 0.075)
    set_input(bump, "Distance", 0.028)

    links.new(texcoord.outputs["Generated"], broad_noise.inputs["Vector"])
    links.new(texcoord.outputs["Generated"], micro_noise.inputs["Vector"])
    links.new(broad_noise.outputs["Fac"], color_ramp.inputs["Fac"])
    links.new(color_ramp.outputs["Color"], principled.inputs["Base Color"])
    links.new(micro_noise.outputs["Fac"], bump.inputs["Height"])
    links.new(bump.outputs["Normal"], principled.inputs["Normal"])
    links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def make_ground_material() -> bpy.types.Material:
    material = bpy.data.materials.new("Warm_Matte_Ground")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    nodes.clear()

    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    texcoord = nodes.new("ShaderNodeTexCoord")
    noise_large = nodes.new("ShaderNodeTexNoise")
    noise_micro = nodes.new("ShaderNodeTexNoise")
    ramp = nodes.new("ShaderNodeValToRGB")
    bump = nodes.new("ShaderNodeBump")

    set_input(noise_large, "Scale", 0.62)
    set_input(noise_large, "Detail", 4.0)
    set_input(noise_large, "Roughness", 0.7)
    set_input(noise_micro, "Scale", 62.0)
    set_input(noise_micro, "Detail", 3.0)
    set_input(bump, "Strength", 0.18)
    set_input(bump, "Distance", 0.035)
    set_input(principled, "Roughness", 0.74)

    ramp.color_ramp.elements[0].color = (0.18, 0.075, 0.018, 1.0)
    ramp.color_ramp.elements[1].color = (0.68, 0.31, 0.07, 1.0)

    links.new(texcoord.outputs["Generated"], noise_large.inputs["Vector"])
    links.new(texcoord.outputs["Generated"], noise_micro.inputs["Vector"])
    links.new(noise_large.outputs["Fac"], ramp.inputs["Fac"])
    links.new(ramp.outputs["Color"], principled.inputs["Base Color"])
    links.new(noise_micro.outputs["Fac"], bump.inputs["Height"])
    links.new(bump.outputs["Normal"], principled.inputs["Normal"])
    links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def add_uv_sphere(
    name: str,
    location: Vector,
    radius: float,
    material: bpy.types.Material,
    collection: bpy.types.Collection,
    *,
    scale: tuple[float, float, float] = (1.0, 1.0, 1.0),
) -> bpy.types.Object:
    bpy.ops.mesh.primitive_uv_sphere_add(
        segments=48,
        ring_count=24,
        radius=radius,
        location=location,
    )
    obj = bpy.context.object
    obj.name = name
    obj.scale = scale
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    move_to_collection(obj, collection)
    obj.data.materials.append(material)
    for polygon in obj.data.polygons:
        polygon.use_smooth = True
    return obj


def add_eyes(
    prefix: str,
    centerline: Centerline,
    base_radius: float,
    collection: bpy.types.Collection,
    white_material: bpy.types.Material,
    pupil_material: bpy.types.Material,
) -> list[bpy.types.Object]:
    objects: list[bpy.types.Object] = []
    u = 0.052
    center = centerline(u).copy()
    profile = radius_profile(u)
    radius = base_radius * profile
    vertical_radius = radius * 0.86
    center.z += vertical_radius * 0.82 + 0.035
    tangent = tangent_xy(centerline, u)
    side = Vector((-tangent.y, tangent.x, 0.0)).normalized()
    up = Vector((0.0, 0.0, 1.0))

    for eye_index, sign in enumerate((-1.0, 1.0), start=1):
        surface_direction = (
            -tangent * 0.46 + side * (sign * 0.34) + up * 0.76
        ).normalized()
        eye_radius = base_radius * 0.300
        eye_center = center + surface_direction * (radius * 0.72)
        eye = add_uv_sphere(
            f"{prefix}_Eye_{eye_index:02d}",
            eye_center,
            eye_radius,
            white_material,
            collection,
            scale=(1.0, 0.92, 1.08),
        )
        eye["snake_u_anchor"] = u
        eye["snake_side"] = sign
        objects.append(eye)

        gaze = (-tangent * 0.34 + side * (sign * 0.05) + up * 0.94).normalized()
        pupil_center = eye_center + gaze * (eye_radius * 0.88)
        pupil = add_uv_sphere(
            f"{prefix}_Pupil_{eye_index:02d}",
            pupil_center,
            eye_radius * 0.50,
            pupil_material,
            collection,
            scale=(0.90, 0.90, 0.62),
        )
        pupil["snake_u_anchor"] = u
        pupil["snake_side"] = sign
        objects.append(pupil)
    return objects


def hero_centerline(u: float) -> Vector:
    angle = math.radians(132.0 + 226.0 * u)
    x = -0.25 + math.cos(angle) * 2.78
    y = 0.12 + math.sin(angle) * 2.20
    # Small, broad asymmetry prevents the result reading as a torus segment.
    x += 0.16 * math.sin(math.pi * u)
    y += 0.10 * math.sin(math.tau * u + 0.35)
    return Vector((x, y, 0.0))


def straight_centerline(length: float, y: float = 0.0, wave: float = 0.0) -> Centerline:
    def centerline(u: float) -> Vector:
        x = -length * 0.5 + length * u
        yy = y + wave * math.sin(math.tau * (u - 0.08)) * math.sin(math.pi * u)
        return Vector((x, yy, 0.0))

    return centerline


def add_ground(material: bpy.types.Material) -> bpy.types.Object:
    bpy.ops.mesh.primitive_plane_add(size=28.0, location=(0.0, 0.0, 0.0))
    ground = bpy.context.object
    ground.name = "Presentation_Ground"
    ground.data.materials.append(material)
    return ground


def add_area_light(
    name: str,
    location: tuple[float, float, float],
    energy: float,
    size: float,
    color: tuple[float, float, float],
) -> bpy.types.Object:
    data = bpy.data.lights.new(name=name, type="AREA")
    data.energy = energy
    data.shape = "DISK"
    data.size = size
    data.color = color
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    return obj


def look_at(obj: bpy.types.Object, point: Vector) -> None:
    direction = point - obj.location
    obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()


def create_camera() -> bpy.types.Object:
    data = bpy.data.cameras.new("Presentation_Camera")
    data.type = "ORTHO"
    data.ortho_scale = 8.1
    data.lens = 70.0
    obj = bpy.data.objects.new("Presentation_Camera", data)
    bpy.context.scene.collection.objects.link(obj)
    bpy.context.scene.camera = obj
    return obj


def configure_scene() -> None:
    scene = bpy.context.scene
    # Blender 5.2 exposes the current Eevee implementation under the concise
    # BLENDER_EEVEE identifier (4.x used BLENDER_EEVEE_NEXT).
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False

    scene.render.resolution_x = 1200
    scene.render.resolution_y = 900
    scene.render.image_settings.color_depth = "8"

    scene.world.color = (0.025, 0.025, 0.025)
    world_nodes = scene.world.node_tree.nodes if scene.world.use_nodes else None
    if world_nodes is None:
        scene.world.use_nodes = True
        world_nodes = scene.world.node_tree.nodes
    background = world_nodes.get("Background")
    if background is not None:
        background.inputs["Color"].default_value = (0.055, 0.075, 0.038, 1.0)
        background.inputs["Strength"].default_value = 0.32

    for look in ("AgX - Medium High Contrast", "AgX - Medium High Contrast"):
        try:
            scene.view_settings.look = look
            break
        except TypeError:
            continue
    scene.view_settings.exposure = 0.15


def render_to(path: Path, resolution: tuple[int, int]) -> None:
    scene = bpy.context.scene
    scene.render.resolution_x = resolution[0]
    scene.render.resolution_y = resolution[1]
    scene.render.filepath = str(path)
    bpy.ops.render.render(write_still=True)


def select_only(objects: list[bpy.types.Object]) -> None:
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.hide_set(False)
        obj.select_set(True)
    if objects:
        bpy.context.view_layer.objects.active = objects[0]


def export_runtime_template(path: Path, objects: list[bpy.types.Object]) -> None:
    select_only(objects)
    kwargs = dict(
        filepath=str(path),
        export_format="GLB",
        use_selection=True,
        export_apply=True,
        export_yup=True,
        export_attributes=True,
    )
    try:
        bpy.ops.export_scene.gltf(**kwargs)
    except TypeError:
        kwargs.pop("export_attributes", None)
        bpy.ops.export_scene.gltf(**kwargs)


def export_runtime_fbx(path: Path, objects: list[bpy.types.Object]) -> None:
    select_only(objects)
    bpy.ops.export_scene.fbx(
        filepath=str(path),
        use_selection=True,
        apply_unit_scale=True,
        bake_space_transform=False,
        axis_forward="-Z",
        axis_up="Y",
        add_leaf_bones=False,
        mesh_smooth_type="FACE",
        use_mesh_modifiers=True,
        use_custom_props=True,
    )


def main() -> None:
    args = parse_args()
    output = args.output.resolve()
    renders = output / "renders"
    output.mkdir(parents=True, exist_ok=True)
    renders.mkdir(parents=True, exist_ok=True)

    clear_scene()
    configure_scene()

    snake_material = make_snake_material()
    eye_material = make_principled_material(
        "Eye_White", (0.94, 0.96, 0.90, 1.0), roughness=0.18, coat_weight=0.28
    )
    pupil_material = make_principled_material(
        "Pupil_Black", (0.0025, 0.004, 0.002, 1.0), roughness=0.08, coat_weight=0.6
    )
    ground_material = make_ground_material()

    display_collection = make_collection("DISPLAY_SNAKE")
    runtime_collection = make_collection("RUNTIME_TEMPLATE")
    growth_collection = make_collection("GROWTH_DEMO")

    hero_body = make_body_mesh(
        "Snake_Display_Body",
        hero_centerline,
        snake_material,
        display_collection,
        base_radius=0.50,
    )
    hero_eyes = add_eyes(
        "Snake_Display",
        hero_centerline,
        0.50,
        display_collection,
        eye_material,
        pupil_material,
    )

    runtime_line = straight_centerline(7.8)
    runtime_body = make_body_mesh(
        "Snake_Runtime_Body",
        runtime_line,
        snake_material,
        runtime_collection,
        base_radius=0.50,
    )
    runtime_eyes = add_eyes(
        "Snake_Runtime",
        runtime_line,
        0.50,
        runtime_collection,
        eye_material,
        pupil_material,
    )

    growth_objects: list[bpy.types.Object] = []
    variants = (
        (4.8, 0.37, 2.2, 0.24),
        (6.6, 0.47, 0.0, 0.34),
        (8.4, 0.58, -2.4, 0.44),
    )
    for index, (length, radius, y, wave) in enumerate(variants, start=1):
        line = straight_centerline(length, y=y, wave=wave)
        body = make_body_mesh(
            f"Growth_{index:02d}_Body",
            line,
            snake_material,
            growth_collection,
            base_radius=radius,
            longitudinal_rings=192,
            radial_segments=36,
        )
        eyes = add_eyes(
            f"Growth_{index:02d}",
            line,
            radius,
            growth_collection,
            eye_material,
            pupil_material,
        )
        growth_objects.extend([body, *eyes])

    ground = add_ground(ground_material)
    camera = create_camera()

    key = add_area_light(
        "Key_Softbox",
        (-4.5, -5.0, 9.0),
        1150.0,
        4.5,
        (1.0, 0.78, 0.54),
    )
    fill = add_area_light(
        "Fill_Softbox",
        (5.0, 1.0, 6.5),
        720.0,
        5.5,
        (0.55, 0.72, 1.0),
    )
    rim = add_area_light(
        "Rim_Softbox",
        (0.0, 6.0, 8.0),
        900.0,
        3.0,
        (0.78, 1.0, 0.62),
    )
    for light in (key, fill, rim):
        look_at(light, Vector((0.0, 0.0, 0.3)))

    # Hero three-quarter view.
    set_collection_visible(display_collection, True)
    set_collection_visible(runtime_collection, False)
    set_collection_visible(growth_collection, False)
    camera.location = (6.8, -8.6, 10.8)
    camera.data.ortho_scale = 7.7
    look_at(camera, Vector((-0.1, 0.0, 0.25)))
    render_to(renders / f"snake_{MODEL_REVISION}_hero.png", (1200, 900))

    # Near-top reference-like view.
    camera.location = (0.0, 0.0, 14.0)
    camera.data.ortho_scale = 7.8
    look_at(camera, Vector((-0.1, 0.0, 0.15)))
    render_to(renders / f"snake_{MODEL_REVISION}_top.png", (1200, 900))

    # Head close-up to expose eye placement, surface continuity, and faceting.
    head_target = hero_centerline(0.06) + Vector((0.0, 0.0, 0.35))
    camera.location = head_target + Vector((3.4, -4.2, 3.3))
    camera.data.ortho_scale = 2.7
    look_at(camera, head_target)
    render_to(renders / f"snake_{MODEL_REVISION}_head_closeup.png", (1000, 1000))

    # Same construction at three lengths and per-section radii.
    set_collection_visible(display_collection, False)
    set_collection_visible(growth_collection, True)
    camera.location = (0.0, 0.0, 15.0)
    camera.data.ortho_scale = 8.8
    look_at(camera, Vector((0.0, -0.1, 0.0)))
    render_to(renders / f"snake_{MODEL_REVISION}_growth_demo.png", (1400, 900))

    # Export only the normalized template used by the runtime deformation.
    runtime_objects = [runtime_body, *runtime_eyes]
    set_collection_visible(runtime_collection, True)
    export_runtime_template(output / "snake_runtime_template.glb", runtime_objects)
    export_runtime_fbx(output / "snake_runtime_template.fbx", runtime_objects)

    # Save with the presentation model visible by default.
    set_collection_visible(display_collection, True)
    set_collection_visible(runtime_collection, False)
    set_collection_visible(growth_collection, False)
    camera.location = (6.8, -8.6, 10.8)
    camera.data.ortho_scale = 7.7
    look_at(camera, Vector((-0.1, 0.0, 0.25)))
    bpy.ops.wm.save_as_mainfile(filepath=str(output / "snake_model.blend"))

    print(f"Created snake asset in: {output}")
    print(f"Body vertices: {len(hero_body.data.vertices)}")
    print(f"Body polygons: {len(hero_body.data.polygons)}")
    head_samples = (0.060, 0.070, 0.074, 0.075, 0.076, 0.080, 0.090, 0.120)
    print(
        "Head radius samples:",
        [(sample, round(radius_profile(sample), 6)) for sample in head_samples],
    )


if __name__ == "__main__":
    main()
