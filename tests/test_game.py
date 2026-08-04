from __future__ import annotations

import numpy as np

from softbody_snake import GameConfig, SnakeGame
from softbody_snake.game import run_headless


def test_eating_increments_score_grows_mesh_and_respawns_food() -> None:
    game = SnakeGame(GameConfig(initial_sections=6))
    old_nodes = game.body.node_count
    game.food = game.body.head_position.copy()
    assert game.check_food()
    assert game.score == 1
    assert game.body.node_count == old_nodes + 3
    assert game.is_food_position_valid(game.food)


def test_reset_reproduces_food_and_initial_state() -> None:
    game = SnakeGame(GameConfig(seed=42))
    food = game.food.copy()
    game.food = game.body.head_position.copy()
    game.check_food()
    game.reset()
    assert game.score == 0
    assert not game.game_over
    assert np.allclose(game.food, food)
    assert game.body.section_count == game.config.initial_sections


def test_headless_smoke_remains_finite() -> None:
    game = run_headless(GameConfig(), frames=180)
    assert game.body.is_finite()
    assert game.simulation_time > 0.0


def test_fast_head_on_wall_impact_is_defeat_but_glancing_is_not() -> None:
    config = GameConfig(world_width=640, world_height=360, initial_sections=8)
    game = SnakeGame(config)
    forward = game.body.section_centers[0] - game.body.section_centers[1]
    forward /= np.linalg.norm(forward)
    desired_head_x = (
        config.world_width
        - config.arena_margin
        - game.body.current_width * 0.52
        + 1.0
    )
    game.body.positions[:, 0] += desired_head_x - game.body.head_position[0]
    section_velocities = np.zeros((game.body.section_count, 2), dtype=np.float64)

    assert (
        game._detect_direct_head_collision(forward * 110.0, section_velocities)
        == "лобовое столкновение со стеной"
    )
    assert game._detect_direct_head_collision(np.asarray((0.0, 110.0)), section_velocities) == ""


def test_fast_head_on_body_impact_is_defeat_but_glancing_is_not() -> None:
    config = GameConfig(world_width=640, world_height=360, initial_sections=8)
    game = SnakeGame(config)
    rows = game.body.positions.reshape(game.body.section_count, 3, 2)
    forward = game.body.section_centers[0] - game.body.section_centers[1]
    forward /= np.linalg.norm(forward)
    remote_index = config.self_contact_neighbor_skip + 2
    remote_center = game.body.head_position + forward * game.body.current_width * 0.90
    rows[remote_index] += remote_center - rows[remote_index].mean(axis=0)
    section_velocities = np.zeros((game.body.section_count, 2), dtype=np.float64)

    assert (
        game._detect_direct_head_collision(forward * 115.0, section_velocities)
        == "лобовое столкновение с телом"
    )
    tangent = np.asarray((-forward[1], forward[0]))
    assert game._detect_direct_head_collision(tangent * 115.0, section_velocities) == ""
