from __future__ import annotations

import numpy as np

from softbody_snake import FEMBody, GameConfig
from softbody_snake.wgpu_renderer import (
    HEAD_CAP_RING_COUNT,
    TAIL_CAP_RING_COUNT,
    _tube_indices,
    build_tube_data,
    catmull_rom,
    make_sand_texture,
)


def test_catmull_rom_keeps_endpoints_and_is_subpixel() -> None:
    points = np.asarray(((1.25, 2.5), (7.75, 5.0), (13.5, 3.25)), dtype=np.float32)
    curve = catmull_rom(points, 4)
    assert curve.shape == (9, 2)
    assert np.allclose(curve[0], points[0])
    assert np.allclose(curve[-1], points[-1])
    assert curve.dtype == np.float32


def test_tube_mesh_is_finite_and_matches_fem_tail() -> None:
    config = GameConfig(initial_sections=8)
    body = FEMBody(config)
    tube = build_tube_data(body, config.world_height)
    physical_ring_count = (body.section_count - 1) * 4 + 1
    assert tube.ring_count == (
        HEAD_CAP_RING_COUNT + physical_ring_count + TAIL_CAP_RING_COUNT
    )
    assert tube.positions.shape == (tube.ring_count * 14 + 15, 3)
    assert np.all(np.isfinite(tube.positions))
    assert np.allclose(np.linalg.norm(tube.normals, axis=1), 1.0, atol=1.0e-4)

    rings = tube.positions[: tube.ring_count * 14].reshape(tube.ring_count, 14, 3)
    rows = body.positions.reshape(body.section_count, 3, 2).copy()
    rows[:, :, 1] = config.world_height - rows[:, :, 1]
    visual_tail = rings[tube.tail_base_index]
    assert np.allclose(visual_tail[0, :2], rows[-1, 2], atol=1.0e-4)
    assert np.allclose(visual_tail[7, :2], rows[-1, 0], atol=1.0e-4)

    physical_head_width = np.linalg.norm(rows[0, 2] - rows[0, 0])
    physical_tail_width = np.linalg.norm(rows[-1, 2] - rows[-1, 0])
    visual_tail_width = np.linalg.norm(visual_tail[0, :2] - visual_tail[7, :2])
    assert np.isclose(visual_tail_width, physical_tail_width, atol=1.0e-4)
    assert physical_tail_width < physical_head_width * 0.30
    assert np.ptp(rings[-1, :, :2], axis=0).max() < visual_tail_width * 0.20


def test_index_topology_has_exact_side_and_cap_triangle_count() -> None:
    rings = 37
    sides = 14
    indices = _tube_indices(rings, sides)
    assert indices.shape == ((rings - 1) * sides * 2 + sides, 3)


def test_procedural_sand_is_reproducible_and_not_flat() -> None:
    config = GameConfig(world_width=160, world_height=90, seed=42)
    first = make_sand_texture(config)
    second = make_sand_texture(config)
    assert first.shape == (90, 160, 3)
    assert first.dtype == np.uint8
    assert np.array_equal(first, second)
    assert float(first.std()) > 8.0
