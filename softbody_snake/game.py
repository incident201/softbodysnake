"""Gameplay state and the real-time application loop."""

from __future__ import annotations

from dataclasses import replace
from math import cos, pi, sin
import numpy as np
from numpy.typing import NDArray

from .config import GameConfig
from .physics import FEMBody


class SnakeGame:
    """Renderer-independent game state suitable for tests and the WGPU app."""

    def __init__(
        self,
        config: GameConfig | None = None,
        *,
        enable_defeat: bool = True,
    ) -> None:
        self.config = config or GameConfig()
        self.enable_defeat = enable_defeat
        self.reset()

    def reset(self) -> None:
        self.rng = np.random.default_rng(self.config.seed)
        self.body = FEMBody(self.config)
        self.score = 0
        self.simulation_time = 0.0
        self.game_over = False
        self.defeat_reason = ""
        self.food = self._spawn_food()

    def step(
        self,
        target: NDArray[np.float64] | tuple[float, float],
        *,
        drive: bool = True,
    ) -> bool:
        if self.game_over:
            return False
        dt = self.config.physics_dt
        previous_head_velocity = self.body.head_velocity.copy()
        previous_section_velocities = self.body.velocities.reshape(
            self.body.section_count, 3, 2
        ).mean(axis=1)
        self.simulation_time += dt
        self.body.step(dt, target, self.simulation_time, drive=drive)
        if self.enable_defeat:
            reason = self._detect_direct_head_collision(
                previous_head_velocity,
                previous_section_velocities,
            )
            if reason:
                self.game_over = True
                self.defeat_reason = reason
                return False
        return self.check_food()

    def _detect_direct_head_collision(
        self,
        previous_head_velocity: NDArray[np.float64],
        previous_section_velocities: NDArray[np.float64],
    ) -> str:
        """Return a defeat reason for a fast, nearly head-on impact.

        Side contacts remain ordinary soft constraints.  The test uses the
        rendered nose, travel direction and relative closing speed, rather
        than declaring defeat for every FEM node that touches something.
        """

        speed = float(np.linalg.norm(previous_head_velocity))
        if speed < self.config.defeat_min_impact_speed:
            return ""
        travel = previous_head_velocity / speed
        centers = self.body.section_centers
        forward = centers[0] - centers[1]
        forward_length = float(np.linalg.norm(forward))
        if forward_length < 1.0e-8:
            forward = self.body.last_direction.copy()
        else:
            forward /= forward_length
        nose = self.body.head_position + forward * self.body.current_width * 0.52
        direct_cosine = self.config.defeat_direct_cosine
        tolerance = self.config.defeat_wall_tolerance
        margin = self.config.arena_margin
        wall_checks = (
            (nose[0] <= margin + tolerance, np.asarray((-1.0, 0.0))),
            (
                nose[0] >= self.config.world_width - margin - tolerance,
                np.asarray((1.0, 0.0)),
            ),
            (nose[1] <= margin + tolerance, np.asarray((0.0, -1.0))),
            (
                nose[1] >= self.config.world_height - margin - tolerance,
                np.asarray((0.0, 1.0)),
            ),
        )
        for touching, outward in wall_checks:
            if (
                touching
                and float(np.dot(forward, outward)) >= direct_cosine
                and float(np.dot(travel, outward)) >= direct_cosine
            ):
                return "лобовое столкновение со стеной"

        first_remote = min(
            self.body.section_count,
            self.config.self_contact_neighbor_skip + 2,
        )
        if first_remote >= self.body.section_count:
            return ""
        to_sections = centers[first_remote:] - self.body.head_position
        distances = np.linalg.norm(to_sections, axis=1)
        collision_distance = (
            self.body.current_width * self.config.defeat_body_distance_factor
        )
        candidates = np.flatnonzero(distances <= collision_distance)
        for local_index in candidates:
            distance = float(distances[local_index])
            if distance < 1.0e-8:
                continue
            direction = to_sections[local_index] / distance
            remote_index = first_remote + int(local_index)
            relative_velocity = (
                previous_head_velocity - previous_section_velocities[remote_index]
            )
            closing_speed = float(np.dot(relative_velocity, direction))
            if (
                float(np.dot(forward, direction)) >= direct_cosine
                and float(np.dot(travel, direction)) >= direct_cosine
                and closing_speed >= self.config.defeat_min_impact_speed
            ):
                return "лобовое столкновение с телом"
        return ""

    def check_food(self) -> bool:
        if self.game_over:
            return False
        capture_distance = self.config.food_radius + self.body.current_width * 0.52
        if np.linalg.norm(self.body.head_position - self.food) > capture_distance:
            return False
        self.score += 1
        self.body.grow()
        self.food = self._spawn_food()
        return True

    def is_food_position_valid(self, position: NDArray[np.float64]) -> bool:
        margin = self.config.arena_margin + self.config.food_radius
        if not (
            margin <= position[0] <= self.config.world_width - margin
            and margin <= position[1] <= self.config.world_height - margin
        ):
            return False
        clearance = (
            self.config.food_radius
            + self.config.food_spawn_clearance
            + self.body.current_width * 0.5
        )
        distances = np.linalg.norm(self.body.section_centers - position, axis=1)
        return bool(np.all(distances >= clearance))

    def _spawn_food(self) -> NDArray[np.float64]:
        margin = self.config.arena_margin + self.config.food_radius
        low = np.asarray((margin, margin), dtype=np.float64)
        high = np.asarray(
            (self.config.world_width - margin, self.config.world_height - margin),
            dtype=np.float64,
        )
        for _ in range(self.config.food_random_attempts):
            candidate = self.rng.uniform(low, high)
            if self.is_food_position_valid(candidate):
                return candidate

        # Deterministic grid fallback.  If an extremely long snake leaves no
        # fully clear cell, choose the point with the greatest body clearance.
        step = max(32.0, self.config.base_width * self.body.width_scale)
        candidates: list[NDArray[np.float64]] = []
        y = margin
        while y <= self.config.world_height - margin:
            x = margin
            while x <= self.config.world_width - margin:
                candidates.append(np.asarray((x, y), dtype=np.float64))
                x += step
            y += step
        if not candidates:
            return np.asarray((self.config.world_width * 0.5, margin), dtype=np.float64)

        offset = self.score % len(candidates)
        ordered = candidates[offset:] + candidates[:offset]
        for candidate in ordered:
            if self.is_food_position_valid(candidate):
                return candidate
        centers = self.body.section_centers
        return max(ordered, key=lambda point: float(np.min(np.linalg.norm(centers - point, axis=1))))


def run_headless(config: GameConfig, frames: int = 300) -> SnakeGame:
    """Run a deterministic no-window smoke simulation."""

    game = SnakeGame(config, enable_defeat=False)
    substeps_per_frame = max(1, config.physics_hz // config.render_fps)
    for frame in range(frames):
        angle = frame * 2.0 * pi / 360.0
        target = np.asarray(
            (
                config.world_width * 0.5 + cos(angle) * config.world_width * 0.32,
                config.world_height * 0.5 + sin(angle) * config.world_height * 0.30,
            ),
            dtype=np.float64,
        )
        for _ in range(substeps_per_frame):
            game.step(target)
        if not game.body.is_finite():
            raise RuntimeError(f"Non-finite FEM state at headless frame {frame}")
    return game


def run_interactive(config: GameConfig | None = None) -> None:
    """Start the direct D3D12/WGPU application."""

    from .wgpu_renderer import run_wgpu_application

    run_wgpu_application(config or GameConfig())


def config_with_seed(config: GameConfig, seed: int | None) -> GameConfig:
    return config if seed is None else replace(config, seed=seed)
