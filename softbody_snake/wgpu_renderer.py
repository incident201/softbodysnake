"""Direct-to-swapchain rendering with pygfx and wgpu-native.

The FEM simulation remains two-dimensional.  For presentation its smooth
centreline is turned into a small three-dimensional tube.  pygfx owns the
materials, lighting, projected-shadow material, depth buffer and anti-aliasing;
there is no framebuffer readback or software alpha compositing in the game
loop.
"""

from __future__ import annotations

from collections import deque
from dataclasses import dataclass
from math import exp, pi, sin
import os
from pathlib import Path
import time

import numpy as np
from numpy.typing import NDArray
from PIL import Image, ImageFilter

from .config import GameConfig
from .physics import FEMBody


# This build is intentionally tuned for the user's Windows laptop.  Set these
# before importing pygfx: its shared WGPU device is selected at import time.
os.environ.setdefault("WGPU_BACKEND_TYPE", "D3D12")
os.environ.setdefault(
    "PYGFX_WGPU_ADAPTER_NAME",
    "NVIDIA GeForce RTX 3060 Laptop GPU (DiscreteGPU) via D3D12",
)

import pygfx as gfx  # noqa: E402  (adapter environment must be set first)
import pylinalg as la  # noqa: E402
from pygfx.renderers import WgpuRenderer  # noqa: E402
from pygfx.renderers.wgpu import get_shared  # noqa: E402


Float32Array = NDArray[np.float32]
HEAD_CAP_RING_COUNT = 4
TAIL_CAP_RING_COUNT = 4


def _normalise_rows(vectors: Float32Array) -> Float32Array:
    lengths = np.linalg.norm(vectors, axis=1, keepdims=True)
    return vectors / np.maximum(lengths, 1.0e-6)


def catmull_rom(points: NDArray[np.floating], samples_per_segment: int = 4) -> Float32Array:
    """Sample a clamped Catmull-Rom curve including both endpoints."""

    points32 = np.asarray(points, dtype=np.float32)
    if len(points32) < 2:
        return points32.copy()
    padded = np.vstack((points32[0], points32, points32[-1]))
    p0 = padded[:-3, None, :]
    p1 = padded[1:-2, None, :]
    p2 = padded[2:-1, None, :]
    p3 = padded[3:, None, :]
    parameter = (
        np.arange(samples_per_segment, dtype=np.float32)[None, :, None]
        / float(samples_per_segment)
    )
    t2 = parameter * parameter
    t3 = t2 * parameter
    sampled = 0.5 * (
        2.0 * p1
        + (-p0 + p2) * parameter
        + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2
        + (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3
    )
    result = np.empty(
        ((len(points32) - 1) * samples_per_segment + 1, points32.shape[1]),
        dtype=np.float32,
    )
    result[:-1] = sampled.reshape(-1, points32.shape[1])
    result[-1] = points32[-1]
    return result


def _sample_scalar(values: Float32Array, samples_per_segment: int) -> Float32Array:
    return catmull_rom(np.asarray(values, dtype=np.float32)[:, None], samples_per_segment)[:, 0]


@dataclass(slots=True)
class TubeData:
    positions: Float32Array
    normals: Float32Array
    colors: Float32Array
    ring_count: int
    centerline: Float32Array
    radii: Float32Array
    lateral: Float32Array
    triangle_count: int
    head_base_index: int
    tail_base_index: int


def build_tube_data(
    body: FEMBody,
    world_height: float,
    *,
    samples_per_segment: int = 4,
    ring_vertices: int = 14,
) -> TubeData:
    """Convert the FEM strip into one continuous, capped 3D mesh.

    Every physical ring uses the measured FEM centre, edge-to-edge width and
    cross-section direction.  Only the rounded head cap extends beyond the
    first physical row; it is part of this same indexed mesh and material.
    """

    rows = body.positions.reshape(body.section_count, 3, 2).astype(np.float32)
    rows_scene = rows.copy()
    rows_scene[:, :, 1] = float(world_height) - rows_scene[:, :, 1]
    centers_2d = rows_scene.mean(axis=1)
    physical_centerline = catmull_rom(centers_2d, samples_per_segment)

    measured_width = np.linalg.norm(rows[:, 2] - rows[:, 0], axis=1).astype(np.float32)
    lower = body.current_width * body.config.tail_tip_width_scale * 0.72
    upper = body.current_width * 1.20
    measured_width = np.clip(measured_width, lower, upper)
    physical_radii = 0.5 * _sample_scalar(measured_width, samples_per_segment)

    across_rows = _normalise_rows((rows_scene[:, 2] - rows_scene[:, 0]).astype(np.float32))
    physical_lateral = _normalise_rows(
        catmull_rom(across_rows, samples_per_segment).astype(np.float32)
    )

    forward = physical_centerline[0] - physical_centerline[1]
    forward /= max(float(np.linalg.norm(forward)), 1.0e-6)
    head_radius = float(physical_radii[0])
    cap_offsets = head_radius * np.asarray((0.98, 0.82, 0.52, 0.20), dtype=np.float32)
    cap_radii = head_radius * np.asarray((0.16, 0.57, 0.86, 0.985), dtype=np.float32)
    cap_centers = physical_centerline[0] + cap_offsets[:, None] * forward[None, :]
    cap_lateral = np.repeat(physical_lateral[0:1], HEAD_CAP_RING_COUNT, axis=0)

    # The last FEM row is kept as the exact base of the tail.  A very short
    # rounded continuation removes the visibly flat, angular cut while adding
    # only a few pixels beyond the simulation mesh.
    tail_direction = physical_centerline[-1] - physical_centerline[-2]
    tail_direction /= max(float(np.linalg.norm(tail_direction)), 1.0e-6)
    tail_radius = float(physical_radii[-1])
    tail_offsets = tail_radius * np.asarray((0.26, 0.55, 0.78, 0.94), dtype=np.float32)
    tail_radii = tail_radius * np.asarray((0.93, 0.72, 0.43, 0.13), dtype=np.float32)
    tail_centers = physical_centerline[-1] + tail_offsets[:, None] * tail_direction[None, :]
    tail_lateral = np.repeat(physical_lateral[-1:], TAIL_CAP_RING_COUNT, axis=0)

    centerline = np.vstack(
        (cap_centers, physical_centerline, tail_centers)
    ).astype(np.float32)
    radii = np.concatenate((cap_radii, physical_radii, tail_radii)).astype(np.float32)
    lateral = np.vstack((cap_lateral, physical_lateral, tail_lateral)).astype(np.float32)
    tail_base_index = HEAD_CAP_RING_COUNT + len(physical_centerline) - 1

    angles = np.arange(ring_vertices, dtype=np.float32) * (2.0 * pi / ring_vertices)
    cosine = np.cos(angles)[None, :]
    sine = np.sin(angles)[None, :]
    horizontal_radius = radii[:, None]
    vertical_radius = np.maximum(1.0, radii * 0.66)[:, None]
    # The lower surface almost touches the sand.  The remaining tenth of a
    # world pixel prevents z-fighting without making the body look airborne.
    centre_z = vertical_radius + 0.10

    positions = np.empty((len(centerline), ring_vertices, 3), dtype=np.float32)
    positions[:, :, :2] = (
        centerline[:, None, :]
        + lateral[:, None, :] * horizontal_radius[:, :, None] * cosine[:, :, None]
    )
    positions[:, :, 2] = centre_z + vertical_radius * sine

    # Finite-difference surface normals include the head's changing radius, so
    # there is no lighting seam where the cap meets the physical body.
    along = np.gradient(positions, axis=0)
    around = np.roll(positions, -1, axis=1) - np.roll(positions, 1, axis=1)
    normals = np.cross(around, along)
    normals = _normalise_rows(normals.reshape(-1, 3)).reshape(normals.shape)

    # Close the final tiny ring of the rounded tail.  Duplicate it so the end
    # face can have one longitudinal normal without disturbing side normals.
    tail_ring = positions[-1].copy()
    tail_center = tail_ring.mean(axis=0, keepdims=True)
    tail_direction_2d = centerline[-1] - centerline[-2]
    tail_direction_2d /= max(float(np.linalg.norm(tail_direction_2d)), 1.0e-6)
    tail_normal = np.asarray(
        (tail_direction_2d[0], tail_direction_2d[1], 0.0), dtype=np.float32
    )
    cap_normals = np.repeat(tail_normal[None, :], ring_vertices + 1, axis=0)
    all_positions = np.vstack(
        (positions.reshape(-1, 3), tail_ring, tail_center)
    ).astype(np.float32)
    all_normals = np.vstack((normals.reshape(-1, 3), cap_normals)).astype(np.float32)

    # A gentle colour gradient sells the thickness of the jelly even in the
    # top-down camera.  The physical material still provides the actual PBR
    # response; vertex colour only gives the translucent body a richer core,
    # a warmer crown and a subtly darker underside.
    crown = np.clip((sine + 0.22) / 1.22, 0.0, 1.0)
    side_light = np.clip((cosine + 1.0) * 0.5, 0.0, 1.0)
    along_body = np.linspace(0.0, 1.0, len(centerline), dtype=np.float32)[:, None]
    variation = 0.018 * np.sin(along_body * 37.0 + cosine * 8.0)
    base_green = np.asarray((0.045, 0.62, 0.10), dtype=np.float32)
    top_green = np.asarray((0.24, 0.95, 0.16), dtype=np.float32)
    ring_colors = (
        base_green[None, None, :] * (1.0 - crown[:, :, None])
        + top_green[None, None, :] * crown[:, :, None]
    )
    ring_colors = ring_colors * (
        0.90 + side_light[:, :, None] * 0.10 + variation[:, :, None]
    )
    ring_colors = np.clip(ring_colors, 0.0, 1.0)
    ring_rgba = np.empty((len(centerline), ring_vertices, 4), dtype=np.float32)
    ring_rgba[:, :, :3] = ring_colors
    ring_rgba[:, :, 3] = 1.0
    tail_cap_colors = np.vstack((ring_rgba[-1], ring_rgba[-1:].mean(axis=1)))
    all_colors = np.vstack((ring_rgba.reshape(-1, 4), tail_cap_colors)).astype(np.float32)
    # Indices depend only on topology and are allocated by the scene when the
    # snake grows.  Rebuilding thousands of Python tuples here every rendered
    # frame was the main long-snake CPU bottleneck.
    triangle_count = (len(centerline) - 1) * ring_vertices * 2 + ring_vertices
    return TubeData(
        all_positions,
        all_normals,
        all_colors,
        len(centerline),
        centerline,
        radii,
        lateral,
        triangle_count,
        HEAD_CAP_RING_COUNT,
        tail_base_index,
    )


def _tube_indices(max_rings: int, ring_vertices: int) -> NDArray[np.uint32]:
    side_triangle_count = (max_rings - 1) * ring_vertices * 2
    triangles = np.empty((side_triangle_count + ring_vertices, 3), dtype=np.uint32)
    index = 0
    for ring in range(max_rings - 1):
        current = ring * ring_vertices
        following = current + ring_vertices
        for side in range(ring_vertices):
            next_side = (side + 1) % ring_vertices
            # The curve runs head-to-tail.  This order keeps the outer surface
            # counter-clockwise, so its supplied normals are not flipped as a
            # back face by the physical material.
            triangles[index] = (current + side, following + next_side, following + side)
            triangles[index + 1] = (current + side, current + next_side, following + next_side)
            index += 2
    cap_start = max_rings * ring_vertices
    cap_center = cap_start + ring_vertices
    for side in range(ring_vertices):
        next_side = (side + 1) % ring_vertices
        triangles[index] = (cap_start + side, cap_start + next_side, cap_center)
        index += 1
    return triangles


def _ribbon_indices(ring_count: int) -> NDArray[np.uint32]:
    triangles = np.empty(((ring_count - 1) * 2, 3), dtype=np.uint32)
    for ring in range(ring_count - 1):
        current = ring * 2
        following = current + 2
        triangles[ring * 2] = (current, following, following + 1)
        triangles[ring * 2 + 1] = (current, following + 1, current + 1)
    return triangles


def _snake_shadow_texture(*, contact: bool = False) -> NDArray[np.uint8]:
    """Soft directional body shadow or tight contact-occlusion ribbon."""

    width = 128
    across = np.linspace(-1.0, 1.0, width, dtype=np.float32)
    distance = np.abs(across)
    if contact:
        edge = np.clip((1.0 - distance) / 0.48, 0.0, 1.0)
        edge = edge * edge * (3.0 - 2.0 * edge)
        alpha = edge * 0.20
    else:
        # A wide Gaussian penumbra plus a faint core is much more natural than
        # a uniformly dark decal, especially along tight bends.
        penumbra = np.exp(-3.2 * distance * distance)
        core = np.clip((0.78 - distance) / 0.62, 0.0, 1.0)
        core = core * core * (3.0 - 2.0 * core)
        alpha = penumbra * 0.105 + core * 0.085
    texture = np.empty((2, width, 4), dtype=np.uint8)
    texture[:, :, :3] = (38, 24, 11)
    texture[:, :, 3] = np.clip(alpha * 255.0, 0.0, 255.0).astype(np.uint8)
    return texture


def _radial_shadow_texture(
    size: int = 96, maximum_alpha: float = 0.32
) -> NDArray[np.uint8]:
    coordinate = np.linspace(-1.0, 1.0, size, dtype=np.float32)
    yy, xx = np.meshgrid(coordinate, coordinate, indexing="ij")
    radius = np.sqrt(xx * xx + yy * yy)
    alpha = np.clip((1.0 - radius) / 0.45, 0.0, 1.0)
    alpha = alpha * alpha * (3.0 - 2.0 * alpha) * maximum_alpha
    texture = np.empty((size, size, 4), dtype=np.uint8)
    texture[:, :, :3] = (43, 29, 17)
    texture[:, :, 3] = np.clip(alpha * 255.0, 0.0, 255.0).astype(np.uint8)
    return texture


def _jelly_glow_texture() -> NDArray[np.uint8]:
    """Soft inner-light band layered over the physical jelly material."""

    width = 128
    across = np.linspace(-1.0, 1.0, width, dtype=np.float32)
    glow = np.exp(-2.8 * across**4) * 0.21
    texture = np.empty((2, width, 4), dtype=np.uint8)
    texture[:, :, :3] = (224, 255, 128)
    texture[:, :, 3] = np.clip(glow * 255.0, 0.0, 255.0).astype(np.uint8)
    return texture


def _trail_relief_texture() -> NDArray[np.uint8]:
    """Cross-section colour/opacity for a shallow furrow in golden sand."""

    width = 256
    across = np.linspace(-1.0, 1.0, width, dtype=np.float32)
    distance = np.abs(across)
    shoulder = np.exp(-((distance - 0.84) / 0.12) ** 2) * 0.12
    trough = np.exp(-((distance - 0.52) / 0.23) ** 2) * 0.16
    bed = np.exp(-((distance / 0.48) ** 4)) * 0.075
    total_alpha = np.clip(shoulder + trough + bed, 0.0, 0.24)
    weighted_rgb = (
        shoulder[:, None] * np.asarray((246.0, 184.0, 91.0), dtype=np.float32)
        + trough[:, None] * np.asarray((93.0, 57.0, 25.0), dtype=np.float32)
        + bed[:, None] * np.asarray((173.0, 111.0, 47.0), dtype=np.float32)
    ) / np.maximum(total_alpha[:, None], 1.0e-6)
    height = 256
    along = np.linspace(0.0, 1.0, height, dtype=np.float32)
    age_fade = np.clip(along / 0.18, 0.0, 1.0)
    age_fade = age_fade * age_fade * (3.0 - 2.0 * age_fade)
    age_fade *= 0.32 + 0.68 * np.sqrt(along)
    texture = np.zeros((height, width, 4), dtype=np.uint8)
    texture[:, :, :3] = np.clip(weighted_rgb, 0.0, 255.0).astype(np.uint8)[None, :, :]
    texture[:, :, 3] = np.clip(
        total_alpha[None, :] * age_fade[:, None] * 255.0, 0.0, 255.0
    ).astype(np.uint8)
    return texture


def _value_noise(
    rng: np.random.Generator, width: int, height: int, cells_x: int, cells_y: int
) -> Float32Array:
    """Smooth seeded value noise without a rendering or image dependency."""

    grid = rng.random((cells_y + 1, cells_x + 1), dtype=np.float32)
    x = np.linspace(0.0, cells_x, width, endpoint=False, dtype=np.float32)
    y = np.linspace(0.0, cells_y, height, endpoint=False, dtype=np.float32)
    x0 = np.floor(x).astype(np.int32)
    y0 = np.floor(y).astype(np.int32)
    tx = x - x0
    ty = y - y0
    tx = tx * tx * (3.0 - 2.0 * tx)
    ty = ty * ty * (3.0 - 2.0 * ty)
    a = grid[y0[:, None], x0[None, :]]
    b = grid[y0[:, None], x0[None, :] + 1]
    c = grid[y0[:, None] + 1, x0[None, :]]
    d = grid[y0[:, None] + 1, x0[None, :] + 1]
    top = a + (b - a) * tx[None, :]
    bottom = c + (d - c) * tx[None, :]
    return (top + (bottom - top) * ty[:, None]).astype(np.float32)


@dataclass(frozen=True, slots=True)
class SandMaps:
    """Shader-ready procedural surface maps for the full arena."""

    albedo: NDArray[np.uint8]
    normal: NDArray[np.uint8]
    roughness: NDArray[np.uint8]


def make_sand_maps(config: GameConfig) -> SandMaps:
    """Create coherent albedo, tangent normal and roughness maps.

    All maps originate from the same height field, so lit dune edges line up
    with the visible colour variation instead of looking like an overlay.
    """

    width, height = config.world_size
    rng = np.random.default_rng(config.seed + 19_871)
    broad = _value_noise(rng, width, height, 7, 4)
    medium = _value_noise(rng, width, height, 28, 16)
    fine = _value_noise(rng, width, height, 180, 100)
    micro = rng.normal(0.0, 1.0, (height, width)).astype(np.float32)
    micro = (
        micro
        + np.roll(micro, 1, axis=0)
        + np.roll(micro, -1, axis=0)
        + np.roll(micro, 1, axis=1)
        + np.roll(micro, -1, axis=1)
    ) / 5.0

    yy, xx = np.mgrid[0:height, 0:width].astype(np.float32)
    # Long, gently warped ridges provide the large-scale structure visible in
    # real wind-combed sand.  Value noise is used only to bend those ridges;
    # feeding it directly into the colour was what produced cloudy mud patches.
    primary_phase = (
        xx * 0.0145
        + yy * 0.0042
        + (broad - 0.5) * 2.8
        + (medium - 0.5) * 0.42
    )
    secondary_phase = (
        xx * 0.0065 - yy * 0.0125 + (broad - 0.5) * 1.6 + 1.7
    )
    tertiary_phase = xx * 0.021 + yy * 0.013 + (medium - 0.5) * 1.8 + 0.4
    primary_dunes = np.sin(primary_phase)
    secondary_dunes = np.sin(secondary_phase)
    tertiary_dunes = np.sin(tertiary_phase)
    crest_detail = np.sin(primary_phase * 2.0 + 0.8) * 0.18
    height_field = (
        primary_dunes * 0.105
        + secondary_dunes * 0.028
        + tertiary_dunes * 0.010
        + crest_detail * 0.026
        + (medium - 0.5) * 0.016
        + (fine - 0.5) * 0.008
        + micro * 0.0035
    )
    gradient_y, gradient_x = np.gradient(height_field)
    directional_light = np.clip(-gradient_x * 5.5 + gradient_y * 3.0, -0.030, 0.030)
    grain = rng.normal(0.0, 0.0075, (height, width)).astype(np.float32)
    tone = np.clip(
        primary_dunes * 0.026
        + secondary_dunes * 0.012
        + tertiary_dunes * 0.006
        + (medium - 0.5) * 0.020
        + (fine - 0.5) * 0.034
        + directional_light * 0.72
        + grain * 1.32,
        -0.075,
        0.075,
    )

    base = np.asarray((0.965, 0.785, 0.50), dtype=np.float32)
    warm = np.asarray((1.00, 0.80, 0.46), dtype=np.float32)
    rgb = base[None, None, :] + tone[:, :, None] * warm[None, None, :] * 2.05

    # Sparse quartz grains catch the sun without turning the arena into noise.
    sparkle_mask = rng.random((height, width)) > 0.99915
    dark_grain_mask = rng.random((height, width)) > 0.99925
    rgb[sparkle_mask] += np.asarray((0.12, 0.095, 0.055), dtype=np.float32)
    rgb[dark_grain_mask] -= np.asarray((0.085, 0.06, 0.035), dtype=np.float32)

    # Subtle edge darkening frames the arena without a flat colour wash.
    nx = (xx - width * 0.5) / (width * 0.5)
    ny = (yy - height * 0.5) / (height * 0.5)
    vignette = np.clip((nx * nx + ny * ny - 0.34) * 0.036, 0.0, 0.046)
    rgb -= vignette[:, :, None]

    # Encode a tangent-space normal.  The two frequency bands give broad dune
    # curvature and a crisp granular response under the same directional key.
    normal_x = -gradient_x * 52.0
    normal_y = gradient_y * 52.0
    normal_z = np.ones_like(normal_x)
    normal_length = np.sqrt(normal_x * normal_x + normal_y * normal_y + normal_z)
    normal_rgb = np.stack(
        (
            normal_x / normal_length * 0.5 + 0.5,
            normal_y / normal_length * 0.5 + 0.5,
            normal_z / normal_length * 0.5 + 0.5,
        ),
        axis=2,
    )

    slope = np.sqrt(gradient_x * gradient_x + gradient_y * gradient_y)
    roughness = np.clip(
        0.86 + (fine - 0.5) * 0.14 + micro * 0.035 - slope * 2.8,
        0.63,
        0.98,
    )
    roughness_rgb = np.repeat(roughness[:, :, None], 3, axis=2)
    return SandMaps(
        np.clip(rgb * 255.0, 0.0, 255.0).astype(np.uint8),
        np.clip(normal_rgb * 255.0, 0.0, 255.0).astype(np.uint8),
        np.clip(roughness_rgb * 255.0, 0.0, 255.0).astype(np.uint8),
    )


def make_sand_texture(config: GameConfig) -> NDArray[np.uint8]:
    """Backward-compatible albedo helper used by tests and external callers."""

    return make_sand_maps(config).albedo


def make_production_sand_maps(config: GameConfig) -> SandMaps:
    """Build PBR maps from the authored natural-grain sand asset.

    The asset is deliberately colour-normalised here instead of being used as
    baked final lighting.  That preserves its photographic structure while the
    WGPU material remains responsible for the scene's key light and roughness.
    """

    asset_path = Path(__file__).with_name("assets") / "sand_albedo_v2.png"
    if not asset_path.is_file():
        return make_sand_maps(config)

    with Image.open(asset_path) as source:
        source = source.convert("RGB").resize(config.world_size, Image.Resampling.LANCZOS)
        source_rgb = np.asarray(source, dtype=np.float32)
        blurred = np.asarray(source.filter(ImageFilter.GaussianBlur(radius=1.6)), dtype=np.float32)
        macro_blurred = np.asarray(
            source.filter(ImageFilter.GaussianBlur(radius=28.0)), dtype=np.float32
        )

    # Match the reference's honey-gold average without crushing the mineral
    # variation authored into the source texture.
    surface_rgb = source_rgb * 0.38 + blurred * 0.62
    macro = macro_blurred - macro_blurred.mean(axis=(0, 1), keepdims=True)
    detail = surface_rgb - macro_blurred
    macro /= np.maximum(macro.std(axis=(0, 1), keepdims=True), 1.0)
    detail -= detail.mean(axis=(0, 1), keepdims=True)
    detail /= np.maximum(detail.std(axis=(0, 1), keepdims=True), 1.0)
    target_mean = np.asarray((249.0, 198.0, 122.0), dtype=np.float32)[None, None, :]
    macro_contrast = np.asarray((6.5, 6.0, 4.0), dtype=np.float32)[None, None, :]
    detail_contrast = np.asarray((13.5, 12.0, 8.0), dtype=np.float32)[None, None, :]
    graded = target_mean + macro * macro_contrast + detail * detail_contrast

    luminance = (
        blurred[:, :, 0] * 0.2126
        + blurred[:, :, 1] * 0.7152
        + blurred[:, :, 2] * 0.0722
    ) / 255.0
    detail_luminance = (
        source_rgb[:, :, 0] * 0.2126
        + source_rgb[:, :, 1] * 0.7152
        + source_rgb[:, :, 2] * 0.0722
    ) / 255.0
    height_field = luminance * 0.19 + (detail_luminance - luminance) * 0.075
    gradient_y, gradient_x = np.gradient(height_field)
    normal_x = -gradient_x * 16.0
    normal_y = gradient_y * 16.0
    normal_z = np.ones_like(normal_x)
    normal_length = np.sqrt(normal_x * normal_x + normal_y * normal_y + normal_z)
    normal_rgb = np.stack(
        (
            normal_x / normal_length * 0.5 + 0.5,
            normal_y / normal_length * 0.5 + 0.5,
            normal_z / normal_length * 0.5 + 0.5,
        ),
        axis=2,
    )

    local_detail = np.abs(detail_luminance - luminance)
    roughness = np.clip(0.90 - local_detail * 0.72, 0.70, 0.96)
    roughness_rgb = np.repeat(roughness[:, :, None], 3, axis=2)
    return SandMaps(
        np.clip(graded, 0.0, 255.0).astype(np.uint8),
        np.clip(normal_rgb * 255.0, 0.0, 255.0).astype(np.uint8),
        np.clip(roughness_rgb * 255.0, 0.0, 255.0).astype(np.uint8),
    )


def make_apple_geometry() -> gfx.Geometry:
    """Build a smooth five-lobed apple with a real top dimple."""

    sphere = gfx.sphere_geometry(1.0, 64, 40)
    source = np.asarray(sphere.positions.data, dtype=np.float32)
    x = source[:, 0]
    y = source[:, 2]
    vertical = source[:, 1]
    # Keep the top-down silhouette mathematically circular.  Organic character
    # comes from the shoulder profile and top dimple, never from angular lobes.
    radial_scale = 1.0 + 0.045 * (1.0 - vertical * vertical)

    positions = np.empty_like(source)
    positions[:, 0] = x * radial_scale
    positions[:, 1] = y * radial_scale
    top_dimple = 0.075 * np.exp(-((vertical - 0.92) / 0.16) ** 2)
    positions[:, 2] = vertical * 0.80 - top_dimple + 0.015

    # The axis permutation above changes handedness; restore outward winding,
    # then compute area-weighted smooth normals from the deformed surface.
    indices = np.asarray(sphere.indices.data, dtype=np.uint32).copy()
    indices[:, [1, 2]] = indices[:, [2, 1]]
    triangle_normals = np.cross(
        positions[indices[:, 1]] - positions[indices[:, 0]],
        positions[indices[:, 2]] - positions[indices[:, 0]],
    )
    normals = np.zeros_like(positions)
    np.add.at(normals, indices[:, 0], triangle_normals)
    np.add.at(normals, indices[:, 1], triangle_normals)
    np.add.at(normals, indices[:, 2], triangle_normals)
    normals = _normalise_rows(normals)
    return gfx.Geometry(
        positions=positions,
        normals=normals,
        indices=indices,
        texcoords=np.asarray(sphere.texcoords.data, dtype=np.float32).copy(),
    )


def make_apple_texture(size: int = 192) -> NDArray[np.uint8]:
    """Paint subtle skin bands and lenticel speckles for the apple shader."""

    rng = np.random.default_rng(46_219)
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float32)
    u = xx / float(size)
    v = yy / float(size)
    bands = 0.5 + 0.5 * np.sin(u * pi * 12.0 + np.sin(v * pi * 2.0) * 0.8)
    shoulder = np.clip(1.0 - np.abs(v - 0.42) * 1.15, 0.0, 1.0)
    noise = rng.normal(0.0, 0.018, (size, size)).astype(np.float32)
    tone = (bands - 0.5) * 0.07 + (shoulder - 0.5) * 0.045 + noise
    base = np.asarray((0.92, 0.23, 0.24), dtype=np.float32)
    tint = np.asarray((0.58, 0.20, 0.18), dtype=np.float32)
    rgb = base[None, None, :] + tone[:, :, None] * tint[None, None, :]
    speckles = rng.random((size, size)) > 0.996
    rgb[speckles] += np.asarray((0.24, 0.10, 0.055), dtype=np.float32)
    return np.clip(rgb * 255.0, 0.0, 255.0).astype(np.uint8)


def make_leaf_geometry(segments: int = 12) -> gfx.Geometry:
    """Create a pointed, slightly curled leaf instead of a flattened sphere."""

    along = np.linspace(-1.0, 1.0, segments, dtype=np.float32)
    half_width = np.sin((along + 1.0) * (pi * 0.5)) * 0.34
    arch = (1.0 - along * along) * 0.12
    positions = np.empty((segments * 2, 3), dtype=np.float32)
    positions[0::2] = np.column_stack((along, half_width, arch))
    positions[1::2] = np.column_stack((along, -half_width, arch * 0.65))
    indices = _ribbon_indices(segments)
    normals = np.zeros_like(positions)
    triangle_normals = np.cross(
        positions[indices[:, 1]] - positions[indices[:, 0]],
        positions[indices[:, 2]] - positions[indices[:, 0]],
    )
    np.add.at(normals, indices[:, 0], triangle_normals)
    np.add.at(normals, indices[:, 1], triangle_normals)
    np.add.at(normals, indices[:, 2], triangle_normals)
    normals = _normalise_rows(normals)
    return gfx.Geometry(positions=positions, normals=normals, indices=indices)


class TrailMesh:
    """A tapered, age-faded GPU ribbon that looks carved into the sand."""

    sample_interval = 1.0 / 15.0

    def __init__(self, config: GameConfig, scene: gfx.Scene) -> None:
        self.config = config
        self.capacity = max(64, int(config.trail_half_life / self.sample_interval) + 4)
        self.samples: deque[tuple[float, Float32Array]] = deque(maxlen=self.capacity)
        self._last_sample_time = -1.0
        self._positions_data = np.zeros((self.capacity * 2, 3), dtype=np.float32)
        self._positions = gfx.Buffer(self._positions_data)
        self._indices = gfx.Buffer(_ribbon_indices(self.capacity))
        self._texcoords_data = np.zeros((self.capacity * 2, 2), dtype=np.float32)
        self._texcoords_data[0::2, 0] = 0.0
        self._texcoords_data[1::2, 0] = 1.0
        self._texcoords = gfx.Buffer(self._texcoords_data)
        relief_texture = gfx.Texture(
            _trail_relief_texture(), dim=2, colorspace="srgb"
        )
        material = gfx.MeshBasicMaterial(
            map=gfx.TextureMap(
                relief_texture,
                mag_filter="linear",
                min_filter="linear",
                wrap="clamp",
            ),
            color="#ffffff",
            alpha_mode="blend",
            depth_test=False,
            depth_write=False,
            side="both",
        )
        self.mesh = gfx.Mesh(
            gfx.Geometry(
                positions=self._positions,
                indices=self._indices,
                texcoords=self._texcoords,
            ),
            material,
            visible=False,
            render_order=2,
        )
        scene.add(self.mesh)
        self.clear()

    def clear(self) -> None:
        self.samples.clear()
        self._last_sample_time = -1.0
        self._positions_data.fill(0.0)
        self.mesh.visible = False
        self._indices.draw_range = (0, 1)
        self._positions.update_full()

    def update(self, body: FEMBody, simulation_time: float) -> None:
        if simulation_time - self._last_sample_time >= self.sample_interval:
            # The head cuts the groove.  It is rendered beneath the complete
            # body, so the visible part naturally starts behind the tail while
            # still matching the route actually taken by the snake.
            head = body.section_centers[0].astype(np.float32)
            point = np.asarray(
                (head[0], self.config.world_height - head[1], 0.24), dtype=np.float32
            )
            if not self.samples or np.linalg.norm(point[:2] - self.samples[-1][1][:2]) > 0.75:
                self.samples.append((simulation_time, point))
            self._last_sample_time = simulation_time

        maximum_age = self.config.trail_half_life * 2.2
        cutoff = simulation_time - maximum_age
        while self.samples and self.samples[0][0] < cutoff:
            self.samples.popleft()

        count = len(self.samples)
        if count < 2:
            self.mesh.visible = False
            return
        sample_list = list(self.samples)
        centers = np.asarray([entry[1] for entry in sample_list], dtype=np.float32)
        tangent = np.gradient(centers[:, :2], axis=0)
        tangent = _normalise_rows(tangent.astype(np.float32))
        lateral = np.column_stack((-tangent[:, 1], tangent[:, 0])).astype(np.float32)
        half_width = body.current_width * 0.61
        self._positions_data[: count * 2 : 2, :2] = centers[:, :2] + lateral * half_width
        self._positions_data[1 : count * 2 : 2, :2] = centers[:, :2] - lateral * half_width
        self._positions_data[: count * 2, 2] = 0.24

        along = np.linspace(0.0, 1.0, count, dtype=np.float32)
        self._texcoords_data[: count * 2 : 2, 1] = along
        self._texcoords_data[1 : count * 2 : 2, 1] = along
        self._positions.update_range(0, count * 2)
        self._texcoords.update_range(0, count * 2)
        self._indices.draw_range = (0, (count - 1) * 2)
        self.mesh.visible = True


class WgpuSnakeScene:
    """Engine scene and dynamic GPU resources for one game instance."""

    samples_per_segment = 6
    ring_vertices = 24

    def __init__(self, config: GameConfig, target: object) -> None:
        self.config = config
        self.scene = gfx.Scene()
        self.camera = gfx.OrthographicCamera(
            config.world_width,
            config.world_height,
            maintain_aspect=True,
            depth_range=(-2_000.0, 2_000.0),
        )
        self.camera.show_rect(
            0.0,
            float(config.world_width),
            0.0,
            float(config.world_height),
            view_dir=(0.0, 0.0, -1.0),
            up=(0.0, 1.0, 0.0),
            depth=1_000.0,
        )
        # An orthographic camera has no intrinsic viewing distance.  Keep it
        # above all game geometry so positive Z means visibly raised from sand.
        self.camera.local.position = (
            config.world_width * 0.5,
            config.world_height * 0.5,
            1_000.0,
        )
        self.renderer = WgpuRenderer(
            target,
            pixel_ratio=1.35,
            pixel_filter="mitchell",
            ppaa="ddaa",
            sort_objects=True,
            gamma_correction=1.0,
        )

        self._make_ground()
        self._make_lighting()
        self.trail = TrailMesh(config, self.scene)
        self._make_snake()
        self._make_food()
        self._make_target_marker()
        self._make_hud()

    @property
    def adapter_summary(self) -> str:
        return get_shared().adapter.summary

    def _make_ground(self) -> None:
        sand = make_production_sand_maps(self.config)
        albedo_texture = gfx.Texture(
            sand.albedo,
            dim=2,
            colorspace="srgb",
            generate_mipmaps=True,
        )
        normal_texture = gfx.Texture(
            sand.normal,
            dim=2,
            generate_mipmaps=True,
        )
        roughness_texture = gfx.Texture(
            sand.roughness,
            dim=2,
            generate_mipmaps=True,
        )
        texture_options = dict(
            mag_filter="linear",
            min_filter="linear",
            mipmap_filter="linear",
            wrap="clamp",
        )
        albedo_map = gfx.TextureMap(albedo_texture, **texture_options)
        normal_map = gfx.TextureMap(normal_texture, **texture_options)
        roughness_map = gfx.TextureMap(roughness_texture, **texture_options)
        ground_geometry = gfx.plane_geometry(*self.config.world_size)
        ground_material = gfx.MeshStandardMaterial(
            map=albedo_map,
            normal_map=normal_map,
            normal_scale=(0.72, 0.72),
            roughness_map=roughness_map,
            roughness=0.96,
            metalness=0.0,
            color=(1.0, 0.98, 1.0, 1.0),
            side="front",
        )
        self.ground = gfx.Mesh(
            ground_geometry,
            ground_material,
            receive_shadow=True,
            render_order=-20,
        )
        self.ground.local.position = (
            self.config.world_width * 0.5,
            self.config.world_height * 0.5,
            0.0,
        )
        self.scene.add(self.ground)

        margin = self.config.arena_margin
        border_points = np.asarray(
            (
                (margin, margin, 0.6),
                (self.config.world_width - margin, margin, 0.6),
                (self.config.world_width - margin, self.config.world_height - margin, 0.6),
                (margin, self.config.world_height - margin, 0.6),
            ),
            dtype=np.float32,
        )
        border_shadow = gfx.Line(
            gfx.Geometry(positions=border_points),
            gfx.LineMaterial(
                color=(0.24, 0.125, 0.045, 0.45),
                thickness=3.4,
                thickness_space="screen",
                loop=True,
                aa=True,
                depth_write=False,
            ),
            render_order=-5,
        )
        highlight_points = border_points.copy()
        highlight_points[:, :2] += (1.7, 1.7)
        border_highlight = gfx.Line(
            gfx.Geometry(positions=highlight_points),
            gfx.LineMaterial(
                color=(1.0, 0.77, 0.38, 0.23),
                thickness=1.15,
                thickness_space="screen",
                loop=True,
                aa=True,
                depth_write=False,
            ),
            render_order=-4,
        )
        self.scene.add(border_shadow, border_highlight)

    def _make_lighting(self) -> None:
        # Lower ambient contrast lets the normal map and the rounded silhouettes
        # read clearly.  Warm key + cool fill keeps the palette sunlit without
        # pushing shaded green and red surfaces toward grey.
        self.scene.add(gfx.AmbientLight("#d8b983", intensity=0.34))
        target = gfx.WorldObject()
        target.local.position = (
            self.config.world_width * 0.5,
            self.config.world_height * 0.5,
            0.0,
        )
        sun = gfx.DirectionalLight(
            "#ffe7b0", intensity=3.15, cast_shadow=False, target=target
        )
        sun.local.position = (-430.0, 1_080.0, 690.0)
        self.scene.add(target, sun)

        fill = gfx.DirectionalLight("#bfe0d0", intensity=0.38, target=target)
        fill.local.position = (1_400.0, -400.0, 450.0)
        self.scene.add(fill)

        rim = gfx.DirectionalLight("#ffe8bd", intensity=0.52, target=target)
        rim.local.position = (1_250.0, 980.0, 260.0)
        self.scene.add(rim)

    def _make_snake(self) -> None:
        material = gfx.MeshPhysicalMaterial(
            color="#ffffff",
            color_mode="vertex",
            emissive="#062408",
            emissive_intensity=0.14,
            roughness=0.16,
            metalness=0.0,
            clearcoat=1.0,
            clearcoat_roughness=0.065,
            ior=1.43,
            specular=(0.76, 1.0, 0.82, 1.0),
            specular_intensity=1.0,
            sheen=0.26,
            sheen_color="#8cff88",
            sheen_roughness=0.42,
            opacity=1.0,
            alpha_mode="solid",
            depth_write=True,
            side="front",
        )
        self._snake_ring_capacity = 0
        self._snake_positions_data = np.empty((0, 3), dtype=np.float32)
        self._snake_normals_data = np.empty((0, 3), dtype=np.float32)
        self._snake_colors_data = np.empty((0, 4), dtype=np.float32)
        self._snake_positions = gfx.Buffer(np.zeros((1, 3), dtype=np.float32))
        self._snake_normals = gfx.Buffer(np.zeros((1, 3), dtype=np.float32))
        self._snake_colors = gfx.Buffer(np.ones((1, 4), dtype=np.float32))
        self._snake_indices = gfx.Buffer(np.zeros((1, 3), dtype=np.uint32))
        self.snake = gfx.Mesh(
            gfx.Geometry(
                positions=self._snake_positions,
                normals=self._snake_normals,
                colors=self._snake_colors,
                indices=self._snake_indices,
            ),
            material,
            cast_shadow=False,
            render_order=20,
        )
        cast_shadow_texture = gfx.Texture(
            _snake_shadow_texture(), dim=2, colorspace="srgb"
        )
        cast_shadow_material = gfx.MeshBasicMaterial(
            map=gfx.TextureMap(
                cast_shadow_texture,
                mag_filter="linear",
                min_filter="linear",
                wrap="clamp",
            ),
            color="#ffffff",
            alpha_mode="blend",
            depth_write=False,
            side="both",
        )
        contact_shadow_texture = gfx.Texture(
            _snake_shadow_texture(contact=True), dim=2, colorspace="srgb"
        )
        contact_shadow_material = gfx.MeshBasicMaterial(
            map=gfx.TextureMap(
                contact_shadow_texture,
                mag_filter="linear",
                min_filter="linear",
                wrap="clamp",
            ),
            color="#ffffff",
            alpha_mode="blend",
            depth_write=False,
            side="both",
        )
        self._shadow_positions_data = np.zeros((2, 3), dtype=np.float32)
        self._shadow_positions = gfx.Buffer(self._shadow_positions_data)
        placeholder_shadow_geometry = gfx.Geometry(
            positions=self._shadow_positions,
            indices=np.zeros((1, 3), dtype=np.uint32),
            texcoords=np.zeros((2, 2), dtype=np.float32),
        )
        self.snake_shadow = gfx.Mesh(
            placeholder_shadow_geometry,
            cast_shadow_material,
            render_order=8,
        )
        self.snake_shadow.local.position = (6.5, -6.5, 0.0)
        self.snake_contact_shadow = gfx.Mesh(
            placeholder_shadow_geometry,
            contact_shadow_material,
            render_order=9,
        )
        self.snake_contact_shadow.local.position = (1.3, -1.3, 0.0)

        glow_texture = gfx.Texture(
            _jelly_glow_texture(), dim=2, colorspace="srgb"
        )
        glow_material = gfx.MeshBasicMaterial(
            map=gfx.TextureMap(
                glow_texture,
                mag_filter="linear",
                min_filter="linear",
                wrap="clamp",
            ),
            color="#ffffff",
            alpha_mode="blend",
            depth_write=False,
            side="both",
        )
        self._glow_positions_data = np.zeros((2, 3), dtype=np.float32)
        self._glow_positions = gfx.Buffer(self._glow_positions_data)
        self.snake_glow = gfx.Mesh(
            gfx.Geometry(
                positions=self._glow_positions,
                indices=np.zeros((1, 3), dtype=np.uint32),
                texcoords=np.zeros((2, 2), dtype=np.float32),
            ),
            glow_material,
            render_order=21,
        )
        self.snake_glow.visible = False
        self._bubble_positions_data = np.zeros((1, 3), dtype=np.float32)
        self._bubble_positions = gfx.Buffer(self._bubble_positions_data)
        self.snake_bubbles = gfx.Points(
            gfx.Geometry(positions=self._bubble_positions),
            gfx.PointsMaterial(
                color=(0.86, 1.0, 0.58, 0.34),
                size=1.35,
                size_space="screen",
                aa=True,
                alpha_mode="blend",
                depth_write=False,
            ),
            render_order=22,
        )
        self._allocate_snake_geometry(
            HEAD_CAP_RING_COUNT
            + (self.config.initial_sections - 1) * self.samples_per_segment
            + 1
            + TAIL_CAP_RING_COUNT
        )
        # The rounded head is generated by ``build_tube_data`` and therefore
        # shares this mesh, material, normals and projected shadow with the
        # physical body.  Only the eyes remain separate objects.
        # The broad ribbon already contains a darker core.  Keeping a second
        # tight decal enabled caused a scalloped dark outline at mesh edges.
        self.snake_contact_shadow.visible = False
        self.scene.add(
            self.snake_shadow,
            self.snake_contact_shadow,
            self.snake,
            self.snake_glow,
            self.snake_bubbles,
        )

        eye_white = gfx.MeshPhysicalMaterial(
            color="#f5fff9",
            emissive="#b6d8c5",
            emissive_intensity=0.62,
            roughness=0.22,
            clearcoat=0.45,
            side="both",
        )
        pupil_material = gfx.MeshPhysicalMaterial(
            color="#06130d",
            roughness=0.16,
            clearcoat=0.78,
            clearcoat_roughness=0.11,
            side="both",
        )
        glint_material = gfx.MeshBasicMaterial(
            color="#ffffff", alpha_mode="blend", opacity=0.92, side="both"
        )
        eye_geometry = gfx.sphere_geometry(1.0, 24, 16)
        pupil_geometry = gfx.sphere_geometry(1.0, 20, 14)
        glint_geometry = gfx.sphere_geometry(1.0, 10, 8)
        self.eyes: list[gfx.Mesh] = []
        self.pupils: list[gfx.Mesh] = []
        self.eye_glints: list[gfx.Mesh] = []
        for _ in range(2):
            eye = gfx.Mesh(eye_geometry, eye_white, cast_shadow=False, render_order=30)
            pupil = gfx.Mesh(pupil_geometry, pupil_material, render_order=31)
            glint = gfx.Mesh(glint_geometry, glint_material, render_order=32)
            self.eyes.append(eye)
            self.pupils.append(pupil)
            self.eye_glints.append(glint)
            self.scene.add(eye, pupil, glint)

        debug_capacity = max(2, self.config.max_sections * 12)
        self._debug_positions_data = np.zeros((debug_capacity, 3), dtype=np.float32)
        self._debug_positions = gfx.Buffer(self._debug_positions_data)
        self.debug_lines = gfx.Line(
            gfx.Geometry(positions=self._debug_positions),
            gfx.LineSegmentMaterial(
                color=(1.0, 0.91, 0.43, 0.8),
                thickness=1.2,
                aa=True,
                depth_test=False,
                depth_write=False,
            ),
            visible=False,
            render_order=80,
        )
        self.scene.add(self.debug_lines)

    def _allocate_snake_geometry(self, ring_count: int) -> None:
        """Allocate exact-size buffers, only when growth changes topology.

        pygfx 0.17's shadow pass intentionally draws an indexed buffer in full,
        independent of ``indices.draw_range``.  Exact topology is therefore
        required: a max-size reserve would let unused indices form bogus
        shadow triangles.  Growth is rare, so this allocation is cheap.
        """

        self._snake_ring_capacity = ring_count
        # Side rings plus a duplicated final ring and one centre vertex for
        # the tail end face.
        vertex_count = ring_count * self.ring_vertices + self.ring_vertices + 1
        self._snake_positions_data = np.zeros((vertex_count, 3), dtype=np.float32)
        self._snake_normals_data = np.zeros((vertex_count, 3), dtype=np.float32)
        self._snake_colors_data = np.ones((vertex_count, 4), dtype=np.float32)
        self._snake_positions = gfx.Buffer(self._snake_positions_data)
        self._snake_normals = gfx.Buffer(self._snake_normals_data)
        self._snake_colors = gfx.Buffer(self._snake_colors_data)
        self._snake_indices = gfx.Buffer(_tube_indices(ring_count, self.ring_vertices))
        self.snake.geometry = gfx.Geometry(
            positions=self._snake_positions,
            normals=self._snake_normals,
            colors=self._snake_colors,
            indices=self._snake_indices,
        )

        self._shadow_positions_data = np.zeros((ring_count * 2, 3), dtype=np.float32)
        self._shadow_positions = gfx.Buffer(self._shadow_positions_data)
        texcoords = np.empty((ring_count * 2, 2), dtype=np.float32)
        along = np.linspace(0.0, 1.0, ring_count, dtype=np.float32)
        texcoords[0::2, 0] = 0.0
        texcoords[1::2, 0] = 1.0
        texcoords[0::2, 1] = along
        texcoords[1::2, 1] = along
        shadow_geometry = gfx.Geometry(
            positions=self._shadow_positions,
            indices=_ribbon_indices(ring_count),
            texcoords=texcoords,
        )
        self.snake_shadow.geometry = shadow_geometry
        self.snake_contact_shadow.geometry = shadow_geometry

        self._glow_positions_data = np.zeros((ring_count * 2, 3), dtype=np.float32)
        self._glow_positions = gfx.Buffer(self._glow_positions_data)
        self.snake_glow.geometry = gfx.Geometry(
            positions=self._glow_positions,
            indices=_ribbon_indices(ring_count),
            texcoords=texcoords.copy(),
        )

        bubble_capacity = max(2, (ring_count + 5) // 6)
        self._bubble_positions_data = np.zeros((bubble_capacity, 3), dtype=np.float32)
        self._bubble_positions = gfx.Buffer(self._bubble_positions_data)
        self.snake_bubbles.geometry = gfx.Geometry(positions=self._bubble_positions)
    def _make_food(self) -> None:
        radius = self.config.food_radius
        shadow_texture = gfx.Texture(
            _radial_shadow_texture(size=128, maximum_alpha=0.34),
            dim=2,
            colorspace="srgb",
        )
        self.food_shadow = gfx.Mesh(
            gfx.plane_geometry(radius * 3.8, radius * 3.45),
            gfx.MeshBasicMaterial(
                map=gfx.TextureMap(
                    shadow_texture,
                    mag_filter="linear",
                    min_filter="linear",
                    wrap="clamp",
                ),
                color="#ffffff",
                alpha_mode="blend",
                depth_write=False,
                side="both",
            ),
            render_order=-6,
        )
        apple_texture = gfx.Texture(
            make_apple_texture(), dim=2, colorspace="srgb", generate_mipmaps=True
        )
        berry_material = gfx.MeshPhysicalMaterial(
            map=gfx.TextureMap(
                apple_texture,
                mag_filter="linear",
                min_filter="linear",
                mipmap_filter="linear",
                wrap="repeat",
            ),
            color="#ffffff",
            roughness=0.18,
            clearcoat=0.92,
            clearcoat_roughness=0.085,
            ior=1.42,
            specular="#ffd5ce",
            specular_intensity=0.76,
            sheen=0.20,
            sheen_color="#ff303c",
            sheen_roughness=0.48,
        )
        self.food = gfx.Mesh(
            make_apple_geometry(),
            berry_material,
            cast_shadow=False,
            render_order=10,
        )
        self.food.local.scale = (radius * 1.12, radius * 1.12, radius * 1.06)

        stem_material = gfx.MeshStandardMaterial(
            color="#6b3b16", roughness=0.72, side="both"
        )
        self.food_stem = gfx.Mesh(
            gfx.cylinder_geometry(
                radius_bottom=radius * 0.13,
                radius_top=radius * 0.10,
                height=radius * 0.67,
                radial_segments=12,
            ),
            stem_material,
            cast_shadow=False,
            render_order=11,
        )
        self.food_stem.local.position = (
            radius * 0.14,
            radius * 0.01,
            radius * 0.98,
        )
        self.food_stem.local.rotation = la.quat_from_euler((0.18, -0.48, 0.04))

        leaf_material = gfx.MeshPhysicalMaterial(
            color="#58ae43",
            emissive="#0b250d",
            emissive_intensity=0.18,
            roughness=0.48,
            clearcoat=0.24,
            sheen=0.18,
            sheen_color="#70cb69",
            side="both",
        )
        self.food_leaf = gfx.Mesh(
            make_leaf_geometry(),
            leaf_material,
            cast_shadow=False,
            render_order=12,
        )
        self.food_leaf.local.position = (
            radius * 0.54,
            radius * 0.03,
            radius * 1.20,
        )
        self.food_leaf.local.scale = (radius * 0.46, radius * 0.42, radius * 0.22)
        self.food_leaf.local.rotation = la.quat_from_euler((0.18, -0.30, 0.42))

        self.food_group = gfx.Group()
        self.food_group.add(self.food, self.food_stem, self.food_leaf)
        self.scene.add(self.food_shadow, self.food_group)

    def _make_target_marker(self) -> None:
        angle = np.linspace(0.0, 2.0 * pi, 49, endpoint=False, dtype=np.float32)
        ring = np.column_stack((np.cos(angle), np.sin(angle), np.zeros_like(angle)))
        self.target_marker = gfx.Line(
            gfx.Geometry(positions=ring),
            gfx.LineMaterial(
                color=(0.18, 0.30, 0.20, 0.48),
                thickness=1.5,
                loop=True,
                aa=True,
                depth_test=False,
                depth_write=False,
            ),
            render_order=90,
        )
        self.scene.add(self.target_marker)

    def _make_hud(self) -> None:
        text_material = gfx.TextMaterial(
            color="#fff4d2",
            outline_color=(0.18, 0.11, 0.055, 0.82),
            outline_thickness=0.18,
            aa=True,
            depth_test=False,
            depth_write=False,
        )
        self.score_text = gfx.Text(
            material=text_material,
            text="Счёт  0",
            font_size=26,
            family="Segoe UI",
            screen_space=False,
            anchor="top-left",
            render_order=100,
        )
        self.score_text.local.position = (38.0, self.config.world_height - 31.0, 80.0)
        self.status_text = gfx.Text(
            material=gfx.TextMaterial(
                color=(1.0, 0.96, 0.82, 0.88),
                outline_color=(0.18, 0.11, 0.055, 0.75),
                outline_thickness=0.13,
                aa=True,
                depth_test=False,
                depth_write=False,
            ),
            text="",
            font_size=17,
            family="Segoe UI",
            screen_space=False,
            anchor="top-left",
            render_order=100,
        )
        self.status_text.local.position = (35.0, self.config.world_height - 70.0, 80.0)
        self.defeat_text = gfx.Text(
            material=gfx.TextMaterial(
                color="#ffd9c2",
                outline_color=(0.20, 0.045, 0.025, 0.92),
                outline_thickness=0.22,
                aa=True,
                depth_test=False,
                depth_write=False,
            ),
            text="ПОРАЖЕНИЕ\nR — начать заново",
            font_size=42,
            family="Segoe UI",
            screen_space=False,
            anchor="middle-center",
            text_align="center",
            visible=False,
            render_order=110,
        )
        self.defeat_text.local.position = (
            self.config.world_width * 0.5,
            self.config.world_height * 0.58,
            90.0,
        )
        self._last_score = -1
        self._last_status: str | None = None
        self.scene.add(self.score_text, self.status_text, self.defeat_text)

    def reset(self) -> None:
        self.trail.clear()

    def update_trail(self, body: FEMBody, simulation_time: float) -> None:
        self.trail.update(body, simulation_time)

    def _update_snake_mesh(self, body: FEMBody) -> None:
        tube = build_tube_data(
            body,
            float(self.config.world_height),
            samples_per_segment=self.samples_per_segment,
            ring_vertices=self.ring_vertices,
        )
        if tube.ring_count != self._snake_ring_capacity:
            self._allocate_snake_geometry(tube.ring_count)
        vertex_count = len(tube.positions)
        self._snake_positions_data[:vertex_count] = tube.positions
        self._snake_normals_data[:vertex_count] = tube.normals
        self._snake_colors_data[:vertex_count] = tube.colors
        self._snake_positions.draw_range = (0, vertex_count)
        self._snake_normals.draw_range = (0, vertex_count)
        self._snake_colors.draw_range = (0, vertex_count)
        self._snake_positions.update_range(0, vertex_count)
        self._snake_normals.update_range(0, vertex_count)
        self._snake_colors.update_range(0, vertex_count)
        self._snake_indices.draw_range = (0, tube.triangle_count)

        # One unified top-down projected shadow.  Its footprint overlaps the
        # complete integrated mesh, including the rounded head.  There is no
        # second disc under the head that could create a seam or dark overlap.
        shadow_radius = tube.radii + 10.0
        self._shadow_positions_data[0::2, :2] = (
            tube.centerline + tube.lateral * shadow_radius[:, None]
        )
        self._shadow_positions_data[1::2, :2] = (
            tube.centerline - tube.lateral * shadow_radius[:, None]
        )
        self._shadow_positions_data[:, 2] = 0.045
        self._shadow_positions.update_full()

        glow_radius = tube.radii * 0.54
        self._glow_positions_data[0::2, :2] = (
            tube.centerline + tube.lateral * glow_radius[:, None]
        )
        self._glow_positions_data[1::2, :2] = (
            tube.centerline - tube.lateral * glow_radius[:, None]
        )
        glow_z = np.maximum(1.0, tube.radii * 0.66) * 2.0 + 0.28
        self._glow_positions_data[0::2, 2] = glow_z
        self._glow_positions_data[1::2, 2] = glow_z
        self._glow_positions.update_full()

        bubble_rings = np.arange(4, tube.ring_count - 4, 6, dtype=np.int32)
        bubble_count = min(len(bubble_rings), len(self._bubble_positions_data))
        if bubble_count:
            selected = bubble_rings[:bubble_count]
            offsets = np.sin(selected.astype(np.float32) * 2.37) * tube.radii[selected] * 0.42
            self._bubble_positions_data[:bubble_count, :2] = (
                tube.centerline[selected] + tube.lateral[selected] * offsets[:, None]
            )
            self._bubble_positions_data[:bubble_count, 2] = glow_z[selected] + 0.08
        self._bubble_positions.draw_range = (0, bubble_count)
        self._bubble_positions.update_range(0, bubble_count)

        head_index = tube.head_base_index
        head_center_2d = tube.centerline[head_index]
        forward = tube.centerline[0] - head_center_2d
        forward /= max(float(np.linalg.norm(forward)), 1.0e-6)
        side = np.asarray((-forward[1], forward[0]), dtype=np.float32)
        radius = float(tube.radii[head_index])
        vertical_radius = radius * 0.66
        head_position = np.asarray(
            (head_center_2d[0], head_center_2d[1], vertical_radius + 0.10),
            dtype=np.float32,
        )

        eye_radius = max(3.8, radius * 0.265)
        for sign, eye, pupil, glint in zip(
            (-1.0, 1.0), self.eyes, self.pupils, self.eye_glints, strict=True
        ):
            eye_position = head_position.copy()
            eye_position[:2] += forward * radius * 0.47 + side * sign * radius * 0.45
            eye_position[2] += vertical_radius * 0.67
            eye.local.position = eye_position
            eye.local.scale = (eye_radius * 0.82, eye_radius, eye_radius * 0.62)
            pupil_position = eye_position.copy()
            pupil_position[:2] += forward * eye_radius * 0.18
            pupil_position[2] += eye_radius * 0.56
            pupil.local.position = pupil_position
            pupil.local.scale = (eye_radius * 0.31, eye_radius * 0.35, eye_radius * 0.18)
            glint_position = pupil_position.copy()
            glint_position[:2] += side * -sign * eye_radius * 0.055
            glint_position[2] += eye_radius * 0.19
            glint.local.position = glint_position
            glint.local.scale = (eye_radius * 0.075,) * 3

    def _update_debug(self, body: FEMBody, visible: bool) -> None:
        self.debug_lines.visible = visible
        if not visible:
            return
        points: list[tuple[float, float, float]] = []
        for triangle in body.triangles:
            a, b, c = body.positions[triangle]
            for first, second in ((a, b), (b, c), (c, a)):
                points.append((first[0], self.config.world_height - first[1], 38.0))
                points.append((second[0], self.config.world_height - second[1], 38.0))
        count = min(len(points), len(self._debug_positions_data))
        self._debug_positions_data[:count] = np.asarray(points[:count], dtype=np.float32)
        self._debug_positions.draw_range = (0, count)
        self._debug_positions.update_range(0, count)

    def update(
        self,
        game: object,
        target: NDArray[np.float64],
        *,
        paused: bool,
        debug: bool,
        fps: float,
    ) -> None:
        body: FEMBody = game.body
        self._update_snake_mesh(body)
        self._update_debug(body, debug)

        food = np.asarray(game.food)
        food_z = self.config.food_radius * 0.78 + 0.12
        self.food_group.local.position = (
            food[0],
            self.config.world_height - food[1],
            food_z,
        )
        self.food_shadow.local.position = (
            food[0] + 6.4,
            self.config.world_height - food[1] - 6.4,
            0.055,
        )
        self.food_group.local.rotation = la.quat_from_euler(
            (0.0, 0.0, game.simulation_time * 0.22)
        )

        pulse = 13.0 + 1.5 * sin(game.simulation_time * 4.0)
        self.target_marker.local.position = (
            float(target[0]),
            self.config.world_height - float(target[1]),
            42.0,
        )
        self.target_marker.local.scale = (pulse, pulse, 1.0)

        game_over = bool(getattr(game, "game_over", False))
        self.target_marker.visible = not game_over
        self.defeat_text.visible = game_over
        if game.score != self._last_score:
            self.score_text.set_text(f"Счёт  {game.score}")
            self._last_score = game.score
        if game_over:
            status = str(getattr(game, "defeat_reason", ""))
        elif paused:
            status = "ПАУЗА   ·   Space — продолжить"
        elif debug:
            contacts = body.contact_stats
            status = (
                f"{fps:4.0f} FPS   ·   {body.section_count} секций   ·   "
                f"{body.element_count} FEM   ·   контакты {contacts.self_contacts}"
            )
        else:
            status = ""
        if status != self._last_status:
            self.status_text.set_text(status)
            self._last_status = status

    def render(self) -> None:
        self.renderer.render(
            self.scene,
            self.camera,
            clear=True,
        )


class WgpuApplication:
    """Fixed-timestep game loop hosted by rendercanvas/GLFW."""

    def __init__(self, config: GameConfig) -> None:
        from rendercanvas.glfw import RenderCanvas

        from .game import SnakeGame

        self.config = config
        self.canvas = RenderCanvas(
            size=config.world_size,
            title="SoftBody Snake · WGPU · $fps FPS / $ms ms",
            update_mode="continuous",
            max_fps=config.render_fps,
            vsync=True,
        )
        self.game = SnakeGame(config)
        self.scene = WgpuSnakeScene(config, self.canvas)
        self.canvas.set_title(
            f"SoftBody Snake · {self.scene.adapter_summary} · $fps FPS / $ms ms"
        )
        self.paused = False
        self.debug = False
        self.target = np.asarray(
            (config.world_width * 0.75, config.world_height * 0.5), dtype=np.float64
        )
        self._last_frame = time.perf_counter()
        self._accumulator = 0.0
        self._fps = float(config.render_fps)
        self._register_events()
        self.canvas.request_draw(self.draw_frame)

    def _screen_to_world(self, x: float, y: float) -> NDArray[np.float64]:
        width, height = self.canvas.get_logical_size()
        if width <= 0.0 or height <= 0.0:
            return self.target.copy()
        scale = min(width / self.config.world_width, height / self.config.world_height)
        view_width = self.config.world_width * scale
        view_height = self.config.world_height * scale
        offset_x = (width - view_width) * 0.5
        offset_y = (height - view_height) * 0.5
        world_x = (x - offset_x) / max(scale, 1.0e-6)
        world_y = (y - offset_y) / max(scale, 1.0e-6)
        return np.asarray(
            (
                np.clip(world_x, 0.0, float(self.config.world_width)),
                np.clip(world_y, 0.0, float(self.config.world_height)),
            ),
            dtype=np.float64,
        )

    def _register_events(self) -> None:
        @self.canvas.add_event_handler("pointer_move")
        def on_pointer_move(event: dict) -> None:
            self.target = self._screen_to_world(float(event["x"]), float(event["y"]))

        @self.canvas.add_event_handler("key_down")
        def on_key(event: dict) -> None:
            key = str(event.get("key", ""))
            if key == "Escape":
                self.canvas.close()
            elif key in (" ", "Space"):
                self.paused = not self.paused
                self._accumulator = 0.0
            elif key.lower() == "r":
                self.game.reset()
                self.scene.reset()
                self._accumulator = 0.0
            elif key == "F1":
                self.debug = not self.debug

    def draw_frame(self) -> None:
        now = time.perf_counter()
        frame_dt = min(now - self._last_frame, self.config.max_frame_time)
        self._last_frame = now
        if frame_dt > 1.0e-6:
            instantaneous = 1.0 / frame_dt
            smoothing = 1.0 - exp(-frame_dt * 3.5)
            self._fps += (instantaneous - self._fps) * smoothing

        if not self.paused and not self.game.game_over:
            self._accumulator += frame_dt
            # A topology rebuild after eating can miss one refresh interval.
            # Limit catch-up so that one hitch cannot create a feedback loop
            # of ever more simulation work on the following frames.
            max_steps = self.config.max_physics_steps_per_frame
            steps = 0
            while self._accumulator >= self.config.physics_dt and steps < max_steps:
                self.game.step(self.target)
                self._accumulator -= self.config.physics_dt
                steps += 1
            if steps == max_steps:
                self._accumulator = min(self._accumulator, self.config.physics_dt)
            self.scene.update_trail(self.game.body, self.game.simulation_time)
        elif self.game.game_over:
            self._accumulator = 0.0

        self.scene.update(
            self.game,
            self.target,
            paused=self.paused,
            debug=self.debug,
            fps=self._fps,
        )
        self.scene.render()


def run_wgpu_application(config: GameConfig) -> None:
    """Start the native WGPU application and block until its window closes."""

    from rendercanvas.glfw import loop

    application = WgpuApplication(config)
    loop.run()
    del application
