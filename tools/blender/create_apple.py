"""Create the stylized SoftBodySnake apple asset with Blender 5.2 LTS."""

from __future__ import annotations

import argparse
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from create_snake import (  # noqa: E402
    add_area_light,
    add_ground,
    clear_scene,
    configure_scene,
    create_camera,
    export_runtime_fbx,
    export_runtime_template,
    look_at,
    make_collection,
    make_ground_material,
    make_principled_material,
    render_to,
    set_input,
)


MODEL_REVISION = "apple_v1"


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = sys.argv[sys.argv.index("--") + 1 :] if "--" in sys.argv else []
    return parser.parse_args(args)


def apple_point(theta: float, phi: float) -> Vector:
    """Round apple with a shallow stem dimple and restrained five-lobe form."""
    sin_theta = math.sin(theta)
    cos_theta = math.cos(theta)

    shoulder = math.exp(-((cos_theta - 0.42) / 0.36) ** 2)
    lower_taper = math.exp(-((cos_theta + 0.73) / 0.24) ** 2)
    radius = sin_theta * (0.93 + 0.12 * sin_theta + 0.045 * shoulder)
    radius *= 1.0 - 0.045 * lower_taper

    # Five very soft lobes prevent a mathematically perfect sphere while
    # remaining invisible as polygonal scallops at game scale.
    radius *= 1.0 + 0.024 * math.cos(phi * 5.0 + 0.22) * sin_theta**2
    radius *= 1.0 + 0.012 * math.cos(phi - 0.45)

    x = radius * math.cos(phi) + 0.025 * cos_theta
    y = radius * math.sin(phi) * 0.965

    z = cos_theta * 0.98
    if cos_theta >= 0.0:
        z -= 0.175 * math.exp(-((sin_theta / 0.27) ** 2))
    else:
        z += 0.055 * math.exp(-((sin_theta / 0.25) ** 2))
    return Vector((x, y, z))


def create_apple_body(
    material: bpy.types.Material,
    collection: bpy.types.Collection,
    *,
    latitude_rings: int = 72,
    longitude_segments: int = 128,
) -> tuple[bpy.types.Object, float]:
    vertices: list[tuple[float, float, float]] = []
    faces: list[tuple[int, ...]] = []
    uv_by_vertex: list[tuple[float, float]] = []
    ring_starts: list[int] = []

    for latitude in range(latitude_rings):
        v = (latitude + 1.0) / (latitude_rings + 1.0)
        theta = math.pi * v
        ring_starts.append(len(vertices))
        for longitude in range(longitude_segments):
            u = longitude / longitude_segments
            point = apple_point(theta, math.tau * u)
            vertices.append(tuple(point))
            uv_by_vertex.append((u, 1.0 - v))

    for latitude in range(latitude_rings - 1):
        current = ring_starts[latitude]
        following = ring_starts[latitude + 1]
        for longitude in range(longitude_segments):
            next_longitude = (longitude + 1) % longitude_segments
            faces.append(
                (
                    current + longitude,
                    current + next_longitude,
                    following + next_longitude,
                    following + longitude,
                )
            )

    top_index = len(vertices)
    top_point = apple_point(0.0, 0.0)
    vertices.append(tuple(top_point))
    uv_by_vertex.append((0.5, 1.0))
    bottom_index = len(vertices)
    bottom_point = apple_point(math.pi, 0.0)
    vertices.append(tuple(bottom_point))
    uv_by_vertex.append((0.5, 0.0))

    first_ring = ring_starts[0]
    last_ring = ring_starts[-1]
    for longitude in range(longitude_segments):
        next_longitude = (longitude + 1) % longitude_segments
        faces.append((top_index, first_ring + longitude, first_ring + next_longitude))
        faces.append((bottom_index, last_ring + next_longitude, last_ring + longitude))

    minimum_z = min(vertex[2] for vertex in vertices)
    ground_shift = 0.035 - minimum_z
    vertices = [(x, y, z + ground_shift) for x, y, z in vertices]
    top_z = top_point.z + ground_shift

    mesh = bpy.data.meshes.new("Apple_Body_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new("Apple_Body", mesh)
    collection.objects.link(obj)
    obj.data.materials.append(material)
    for polygon in mesh.polygons:
        polygon.use_smooth = True

    uv_layer = mesh.uv_layers.new(name="UVMap")
    for polygon in mesh.polygons:
        for loop_index in polygon.loop_indices:
            vertex_index = mesh.loops[loop_index].vertex_index
            uv_layer.data[loop_index].uv = uv_by_vertex[vertex_index]

    obj["asset_role"] = "gameplay_apple_body"
    obj["latitude_rings"] = latitude_rings
    obj["longitude_segments"] = longitude_segments
    return obj, top_z


def create_tube(
    name: str,
    points: list[Vector],
    radii: list[float],
    material: bpy.types.Material,
    collection: bpy.types.Collection,
    radial_segments: int = 20,
) -> bpy.types.Object:
    vertices: list[tuple[float, float, float]] = []
    faces: list[tuple[int, ...]] = []
    ring_starts: list[int] = []

    for index, (point, radius) in enumerate(zip(points, radii, strict=True)):
        before = points[max(0, index - 1)]
        after = points[min(len(points) - 1, index + 1)]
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

    start_cap = len(vertices)
    vertices.append(tuple(points[0]))
    end_cap = len(vertices)
    vertices.append(tuple(points[-1]))
    for radial in range(radial_segments):
        next_radial = (radial + 1) % radial_segments
        faces.append((start_cap, ring_starts[0] + next_radial, ring_starts[0] + radial))
        faces.append((end_cap, ring_starts[-1] + radial, ring_starts[-1] + next_radial))

    mesh = bpy.data.meshes.new(f"{name}_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    collection.objects.link(obj)
    obj.data.materials.append(material)
    for polygon in mesh.polygons:
        polygon.use_smooth = True
    return obj


def create_stem(
    top_z: float,
    material: bpy.types.Material,
    collection: bpy.types.Collection,
) -> tuple[bpy.types.Object, list[Vector]]:
    points: list[Vector] = []
    radii: list[float] = []
    for index in range(22):
        t = index / 21.0
        point = Vector(
            (
                0.02 + 0.15 * t + 0.035 * math.sin(math.pi * t),
                -0.015 + 0.045 * t,
                top_z - 0.025 + 0.58 * t,
            )
        )
        points.append(point)
        radii.append(0.075 * (1.0 - 0.32 * t))
    return create_tube("Apple_Stem", points, radii, material, collection), points


def create_leaf(
    attachment: Vector,
    material: bpy.types.Material,
    collection: bpy.types.Collection,
) -> bpy.types.Object:
    length_segments = 36
    width_segments = 8
    vertices: list[tuple[float, float, float]] = []
    faces: list[tuple[int, int, int, int]] = []
    uv_by_vertex: list[tuple[float, float]] = []

    forward = Vector((0.82, 0.36, 0.10)).normalized()
    side = Vector((-forward.y, forward.x, 0.0)).normalized()
    up = Vector((0.0, 0.0, 1.0))

    for longitudinal in range(length_segments + 1):
        t = longitudinal / length_segments
        center = attachment + forward * (0.88 * t)
        center += up * (0.11 * math.sin(math.pi * t) + 0.025 * t)
        half_width = 0.255 * math.sin(math.pi * t) ** 0.78
        for lateral in range(width_segments + 1):
            q = lateral / width_segments * 2.0 - 1.0
            camber = 0.045 * (1.0 - q * q) * math.sin(math.pi * t)
            curl = 0.022 * q * math.sin(math.pi * t)
            point = center + side * (q * half_width) + up * (camber + curl)
            vertices.append(tuple(point))
            uv_by_vertex.append((t, (q + 1.0) * 0.5))

    row = width_segments + 1
    for longitudinal in range(length_segments):
        for lateral in range(width_segments):
            start = longitudinal * row + lateral
            faces.append((start, start + 1, start + row + 1, start + row))

    mesh = bpy.data.meshes.new("Apple_Leaf_Mesh")
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    obj = bpy.data.objects.new("Apple_Leaf", mesh)
    collection.objects.link(obj)
    obj.data.materials.append(material)
    for polygon in mesh.polygons:
        polygon.use_smooth = True

    uv_layer = mesh.uv_layers.new(name="UVMap")
    for polygon in mesh.polygons:
        for loop_index in polygon.loop_indices:
            vertex_index = mesh.loops[loop_index].vertex_index
            uv_layer.data[loop_index].uv = uv_by_vertex[vertex_index]

    solidify = obj.modifiers.new(name="Leaf_Thickness", type="SOLIDIFY")
    solidify.thickness = 0.014
    solidify.offset = 0.0
    bevel = obj.modifiers.new(name="Leaf_Edge_Soften", type="BEVEL")
    bevel.width = 0.008
    bevel.segments = 2
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.shade_smooth()
    bpy.ops.object.modifier_apply(modifier=solidify.name)
    bpy.ops.object.modifier_apply(modifier=bevel.name)
    obj.select_set(False)
    return obj


def make_apple_material() -> bpy.types.Material:
    material = bpy.data.materials.new("Apple_Red_Skin_Clearcoat")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    links = material.node_tree.links
    nodes.clear()

    output = nodes.new("ShaderNodeOutputMaterial")
    principled = nodes.new("ShaderNodeBsdfPrincipled")
    texcoord = nodes.new("ShaderNodeTexCoord")
    broad_noise = nodes.new("ShaderNodeTexNoise")
    micro_noise = nodes.new("ShaderNodeTexNoise")
    ramp = nodes.new("ShaderNodeValToRGB")
    bump = nodes.new("ShaderNodeBump")

    set_input(broad_noise, "Scale", 2.2)
    set_input(broad_noise, "Detail", 5.0)
    set_input(broad_noise, "Roughness", 0.66)
    set_input(micro_noise, "Scale", 135.0)
    set_input(micro_noise, "Detail", 2.5)
    set_input(bump, "Strength", 0.055)
    set_input(bump, "Distance", 0.018)

    ramp.color_ramp.elements[0].position = 0.24
    ramp.color_ramp.elements[0].color = (0.07, 0.0015, 0.001, 1.0)
    ramp.color_ramp.elements[1].position = 0.78
    ramp.color_ramp.elements[1].color = (0.55, 0.012, 0.004, 1.0)

    set_input(principled, "Roughness", 0.24)
    set_input(principled, "IOR", 1.46)
    set_input(principled, "Coat Weight", 0.62)
    set_input(principled, "Coat Roughness", 0.075)
    set_input(principled, "Subsurface Weight", 0.045)
    set_input(principled, "Subsurface Scale", 0.10)

    links.new(texcoord.outputs["Generated"], broad_noise.inputs["Vector"])
    links.new(texcoord.outputs["Generated"], micro_noise.inputs["Vector"])
    links.new(broad_noise.outputs["Fac"], ramp.inputs["Fac"])
    links.new(ramp.outputs["Color"], principled.inputs["Base Color"])
    links.new(micro_noise.outputs["Fac"], bump.inputs["Height"])
    links.new(bump.outputs["Normal"], principled.inputs["Normal"])
    links.new(principled.outputs["BSDF"], output.inputs["Surface"])
    return material


def make_leaf_material() -> bpy.types.Material:
    material = make_principled_material(
        "Leaf_Green",
        (0.025, 0.24, 0.018, 1.0),
        roughness=0.38,
        coat_weight=0.12,
        subsurface_weight=0.055,
    )
    return material


def main() -> None:
    args = parse_args()
    output = args.output.resolve()
    renders = output / "renders"
    output.mkdir(parents=True, exist_ok=True)
    renders.mkdir(parents=True, exist_ok=True)

    clear_scene()
    configure_scene()
    collection = make_collection("APPLE_ASSET")

    apple_material = make_apple_material()
    stem_material = make_principled_material(
        "Stem_Brown",
        (0.095, 0.028, 0.006, 1.0),
        roughness=0.52,
        coat_weight=0.05,
    )
    leaf_material = make_leaf_material()
    ground_material = make_ground_material()

    apple, top_z = create_apple_body(apple_material, collection)
    stem, stem_points = create_stem(top_z, stem_material, collection)
    leaf = create_leaf(stem_points[14], leaf_material, collection)
    ground = add_ground(ground_material)

    camera = create_camera()
    key = add_area_light(
        "Apple_Key",
        (-3.6, -4.4, 7.0),
        920.0,
        4.2,
        (1.0, 0.76, 0.52),
    )
    fill = add_area_light(
        "Apple_Fill",
        (4.2, 1.2, 5.0),
        620.0,
        4.5,
        (0.55, 0.72, 1.0),
    )
    rim = add_area_light(
        "Apple_Rim",
        (1.0, 4.0, 6.0),
        720.0,
        2.8,
        (0.82, 1.0, 0.66),
    )
    for light in (key, fill, rim):
        look_at(light, Vector((0.0, 0.0, 0.9)))

    camera.location = (3.7, -5.0, 3.9)
    camera.data.ortho_scale = 3.45
    look_at(camera, Vector((0.0, 0.0, 0.95)))
    render_to(renders / f"{MODEL_REVISION}_hero.png", (1100, 1100))

    camera.location = (0.0, -0.1, 7.0)
    camera.data.ortho_scale = 3.15
    look_at(camera, Vector((0.0, 0.0, 0.9)))
    render_to(renders / f"{MODEL_REVISION}_top.png", (1000, 1000))

    camera.location = (2.2, -3.0, 2.7)
    camera.data.ortho_scale = 2.45
    look_at(camera, Vector((0.05, 0.0, 1.02)))
    render_to(renders / f"{MODEL_REVISION}_closeup.png", (1200, 1000))

    asset_objects = [apple, stem, leaf]
    export_runtime_template(output / "apple_model.glb", asset_objects)
    export_runtime_fbx(output / "apple_model.fbx", asset_objects)
    bpy.ops.wm.save_as_mainfile(filepath=str(output / "apple_model.blend"))

    print(f"Created apple asset in: {output}")
    print(f"Apple vertices: {len(apple.data.vertices)}")
    print(f"Apple polygons: {len(apple.data.polygons)}")


if __name__ == "__main__":
    main()
