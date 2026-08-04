import math
import os

import bpy
from mathutils import Vector


OUTPUT_DIR = r"C:\Users\lampp\Documents\SoftBodySnake\art\blender\apple\downloaded_asset_inspection"


def look_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def add_area(name, location, energy, size, color):
    data = bpy.data.lights.new(name, "AREA")
    data.energy = energy
    data.shape = "DISK"
    data.size = size
    data.color = color
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    obj.location = location
    look_at(obj, (0.0, 0.0, 0.035))
    return obj


os.makedirs(OUTPUT_DIR, exist_ok=True)
scene = bpy.context.scene
scene.render.engine = "BLENDER_EEVEE"
scene.render.resolution_x = 720
scene.render.resolution_y = 720
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGBA"
scene.render.film_transparent = False
scene.render.image_settings.color_depth = "8"
scene.view_settings.look = "Medium High Contrast"

world = scene.world or bpy.data.worlds.new("Inspection World")
scene.world = world
world.use_nodes = True
world.node_tree.nodes.clear()
world_bg = world.node_tree.nodes.new("ShaderNodeBackground")
world_out = world.node_tree.nodes.new("ShaderNodeOutputWorld")
world_bg.inputs["Color"].default_value = (0.055, 0.045, 0.032, 1.0)
world_bg.inputs["Strength"].default_value = 0.12
world.node_tree.links.new(world_bg.outputs["Background"], world_out.inputs["Surface"])

mesh = bpy.data.objects.get("apple_mesh")
if mesh is None:
    raise RuntimeError("apple_mesh was not found")

# Preserve the downloaded mesh and material exactly; only reposition it in this
# temporary render session.
world_corners = [mesh.matrix_world @ Vector(corner) for corner in mesh.bound_box]
center = sum(world_corners, Vector()) / 8.0
mesh.matrix_world.translation -= center

world_corners = [mesh.matrix_world @ Vector(corner) for corner in mesh.bound_box]
min_z = min(v.z for v in world_corners)

ground_mat = bpy.data.materials.new("Inspection Sand")
ground_mat.diffuse_color = (0.38, 0.19, 0.065, 1.0)
ground_mat.use_nodes = True
ground_mat.node_tree.nodes.clear()
bsdf = ground_mat.node_tree.nodes.new("ShaderNodeBsdfPrincipled")
ground_out = ground_mat.node_tree.nodes.new("ShaderNodeOutputMaterial")
ground_mat.node_tree.links.new(bsdf.outputs["BSDF"], ground_out.inputs["Surface"])
bsdf.inputs["Base Color"].default_value = (0.38, 0.19, 0.065, 1.0)
bsdf.inputs["Roughness"].default_value = 0.82

bpy.ops.mesh.primitive_plane_add(size=0.55, location=(0.0, 0.0, min_z - 0.0015))
ground = bpy.context.object
ground.name = "Inspection Ground"
ground.data.materials.append(ground_mat)

add_area("Key", (-0.17, -0.20, 0.27), 22.0, 0.17, (1.0, 0.78, 0.56))
add_area("Fill", (0.20, -0.04, 0.15), 7.0, 0.14, (0.68, 0.83, 1.0))
add_area("Rim", (0.03, 0.20, 0.22), 11.0, 0.11, (1.0, 0.42, 0.23))

camera_data = bpy.data.cameras.new("Inspection Camera")
camera = bpy.data.objects.new("Inspection Camera", camera_data)
bpy.context.collection.objects.link(camera)
scene.camera = camera
camera_data.lens = 58

views = [
    ("apple_asset_close", (0.135, -0.18, 0.125), (0.0, 0.0, 0.003), 58),
    ("apple_asset_game_angle", (0.0, -0.22, 0.30), (0.0, 0.0, 0.0), 65),
]

for filename, location, target, lens in views:
    camera.location = location
    camera.data.lens = lens
    look_at(camera, target)
    scene.render.filepath = os.path.join(OUTPUT_DIR, filename + ".png")
    bpy.ops.render.render(write_still=True)
    print("RENDERED", scene.render.filepath)
