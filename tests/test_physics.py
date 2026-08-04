from __future__ import annotations

from dataclasses import replace

import numpy as np

from softbody_snake import FEMBody, GameConfig


def passive_config(**changes: object) -> GameConfig:
    base = GameConfig(
        initial_sections=8,
        world_width=640,
        world_height=360,
    )
    return replace(base, **changes)


def test_rest_state_has_zero_corotational_energy() -> None:
    body = FEMBody(passive_config())
    assert body.elastic_energy() < 1.0e-8


def test_rigid_translation_and_rotation_have_zero_energy() -> None:
    body = FEMBody(passive_config())
    angle = 0.73
    rotation = np.asarray(
        ((np.cos(angle), -np.sin(angle)), (np.sin(angle), np.cos(angle)))
    )
    body.positions = body.rest_positions @ rotation.T + np.asarray((330.0, 172.0))
    assert body.elastic_energy() < 1.0e-7


def test_stretched_body_relaxes_without_nonfinite_values() -> None:
    config = passive_config()
    body = FEMBody(config)
    body.positions[0] += np.asarray((24.0, 4.0))
    initial_energy = body.elastic_energy()
    target = body.head_position.copy()
    for step in range(180):
        body.step(config.physics_dt, target, step * config.physics_dt, drive=False)
    assert body.is_finite()
    assert body.elastic_energy() < initial_energy * 0.02


def test_growth_adds_one_fem_row_and_four_triangles() -> None:
    config = passive_config()
    body = FEMBody(config)
    old_nodes = body.node_count
    old_elements = body.element_count
    old_mass = body.masses.sum()
    assert body.grow()
    assert body.node_count == old_nodes + 3
    assert body.element_count == old_elements + 4
    assert body.masses.sum() > old_mass
    assert body.target_width_scale == 1.0 + config.width_growth_per_food


def test_tail_taper_is_part_of_the_fem_mesh_and_survives_growth() -> None:
    config = passive_config(initial_sections=8, max_sections=12)
    body = FEMBody(config)
    rest_rows = body.rest_positions.reshape(body.section_count, 3, 2)
    widths = np.linalg.norm(rest_rows[:, 2] - rest_rows[:, 0], axis=1)

    assert np.isclose(widths[0], config.base_width)
    assert np.isclose(widths[-1], config.base_width * config.tail_tip_width_scale)
    assert np.all(np.diff(widths[-config.tail_taper_sections :]) <= 0.0)

    assert body.grow()
    grown_rows = body.positions.reshape(body.section_count, 3, 2)
    grown_tail_width = np.linalg.norm(grown_rows[-1, 2] - grown_rows[-1, 0])
    assert np.isclose(
        grown_tail_width,
        config.base_width * config.tail_tip_width_scale,
        atol=1.0e-6,
    )


def test_growth_cap_keeps_topology_but_still_updates_width_target() -> None:
    config = passive_config(initial_sections=4, max_sections=4)
    body = FEMBody(config)
    assert not body.grow()
    assert body.section_count == 4
    assert body.target_width_scale > 1.0


def test_wall_projection_keeps_every_node_in_arena() -> None:
    config = passive_config()
    body = FEMBody(config)
    body.positions[0] = (-50.0, config.world_height + 80.0)
    stats = body.resolve_contacts()
    assert stats.wall_contacts >= 1
    assert np.all(body.positions[:, 0] >= config.arena_margin)
    assert np.all(body.positions[:, 0] <= config.world_width - config.arena_margin)
    assert np.all(body.positions[:, 1] >= config.arena_margin)
    assert np.all(body.positions[:, 1] <= config.world_height - config.arena_margin)


def test_non_neighbor_self_contact_reduces_overlap() -> None:
    config = passive_config(self_contact_iterations=1)
    body = FEMBody(config)
    rows = body.positions.reshape(body.section_count, 3, 2)
    rows[6] = rows[0]
    before = np.linalg.norm(rows[6].mean(axis=0) - rows[0].mean(axis=0))
    stats = body.resolve_contacts()
    rows = body.positions.reshape(body.section_count, 3, 2)
    after = np.linalg.norm(rows[6].mean(axis=0) - rows[0].mean(axis=0))
    assert before == 0.0
    assert stats.self_contacts >= 1
    assert after > before


def test_propulsion_is_applied_only_to_head_and_never_in_reverse() -> None:
    config = passive_config()
    body = FEMBody(config)
    forward = body._section_tangents(body.section_centers)[0]
    target_behind = body.head_position - forward * 200.0
    forces = body._external_forces(target_behind, drive=True)
    head_force = forces[: body.nodes_per_section].sum(axis=0)

    assert np.linalg.norm(head_force) > 0.0
    assert np.allclose(forces[body.nodes_per_section :], 0.0)
    assert np.dot(head_force, forward) > 0.0


def test_growth_increases_speed_target_and_compensates_long_body_load() -> None:
    config = passive_config(initial_sections=8, max_sections=40)
    short = FEMBody(config, sections=8)
    long = FEMBody(config, sections=40)
    target = short.head_position + np.asarray((1_000.0, 0.0))
    short_force = np.linalg.norm(short._external_forces(target, drive=True)[:3].sum(axis=0))
    long_force = np.linalg.norm(long._external_forces(target, drive=True)[:3].sum(axis=0))

    assert long.speed_scale > short.speed_scale
    assert long_force > short_force * 3.0


def test_straight_head_drive_does_not_actively_wag_tail() -> None:
    config = passive_config()
    body = FEMBody(config)
    initial_tail_y = body.section_centers[-1, 1]
    target = body.head_position + np.asarray((1_000.0, 0.0))
    tail_y: list[float] = []

    for step in range(360):
        body.step(config.physics_dt, target, step * config.physics_dt)
        tail_y.append(float(body.section_centers[-1, 1]))

    assert body.is_finite()
    # CUDA float32 round-off may drift by a fraction of one screen pixel, but
    # there must be no visible periodic tail actuation.
    assert max(abs(value - initial_tail_y) for value in tail_y) < 0.25


def test_soft_material_bends_deeply_without_large_centerline_stretch() -> None:
    config = passive_config()
    body = FEMBody(config)
    target = body.head_position + np.asarray((80.0, -280.0))
    maximum_total_curve = 0.0
    maximum_segment_length = 0.0

    for step in range(360):
        body.step(config.physics_dt, target, step * config.physics_dt)
        centers = body.section_centers
        segments = centers[:-1] - centers[1:]
        lengths = np.linalg.norm(segments, axis=1)
        directions = segments / lengths[:, None]
        turns = np.arccos(
            np.clip(np.sum(directions[:-1] * directions[1:], axis=1), -1.0, 1.0)
        )
        maximum_total_curve = max(maximum_total_curve, float(np.degrees(turns).sum()))
        maximum_segment_length = max(maximum_segment_length, float(lengths.max()))

    assert maximum_total_curve > 45.0
    assert maximum_segment_length < config.segment_length * 1.08
    assert body.is_finite()
