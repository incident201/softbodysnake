"""Central configuration for SoftBody Snake."""

from __future__ import annotations

from dataclasses import dataclass


@dataclass(slots=True)
class GameConfig:
    """All simulation, gameplay, and presentation parameters.

    Coordinates are expressed in virtual-world pixels.  The renderer may scale
    that virtual world, but the simulation always remains 1280 x 720 by
    default.
    """

    world_width: int = 1280
    world_height: int = 720
    render_fps: int = 60
    physics_hz: int = 120
    solver_iterations: int = 4
    max_frame_time: float = 0.1
    max_physics_steps_per_frame: int = 4
    seed: int = 731_2026

    initial_sections: int = 12
    max_sections: int = 120
    segment_length: float = 16.0
    base_width: float = 32.0
    tail_taper_sections: int = 5
    tail_tip_width_scale: float = 0.24
    density: float = 0.02
    fem_stiffness: float = 2_200.0
    velocity_damping: float = 0.42
    max_velocity: float = 300.0
    max_substep_displacement: float = 8.0
    length_constraint_stiffness: float = 0.72
    length_constraint_iterations: int = 2

    width_growth_per_food: float = 0.02
    max_width_scale: float = 1.5
    width_growth_rate: float = 1.8

    target_speed: float = 160.0
    speed_growth_per_section: float = 0.004
    max_speed_growth_scale: float = 1.35
    propulsion_load_compensation: float = 1.0
    drive_gain: float = 28.0
    max_propulsion_acceleration: float = 2_600.0
    max_steering_acceleration: float = 3_800.0
    mouse_dead_zone: float = 10.0
    tangential_drag: float = 0.65
    normal_drag: float = 2.8

    arena_margin: float = 26.0
    wall_restitution: float = 0.08
    self_contact_stiffness: float = 0.72
    self_contact_iterations: int = 2
    self_contact_neighbor_skip: int = 3
    collision_radius_factor: float = 0.43

    food_radius: float = 13.0
    food_spawn_clearance: float = 22.0
    food_random_attempts: int = 128

    defeat_direct_cosine: float = 0.82
    defeat_min_impact_speed: float = 48.0
    defeat_body_distance_factor: float = 0.98
    defeat_wall_tolerance: float = 3.0

    trail_half_life: float = 45.0

    @property
    def physics_dt(self) -> float:
        return 1.0 / self.physics_hz

    @property
    def world_size(self) -> tuple[int, int]:
        return self.world_width, self.world_height
