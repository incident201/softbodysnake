"""Triangular corotational FEM body solved with Projective Dynamics.

The snake is a real two-dimensional continuum discretisation rather than a
chain of distance springs.  Each triangular element contributes a deformation
gradient and a corotational finite-element energy.  A local/global Projective
Dynamics iteration makes that energy practical for a real-time game.
"""

from __future__ import annotations

from dataclasses import dataclass
from math import atan2, exp, pi

import numpy as np
from numpy.typing import NDArray

from .config import GameConfig
from .gpu_solver import CudaProjectiveDynamics

FloatArray = NDArray[np.float64]
IntArray = NDArray[np.int32]


def _normalise(vector: FloatArray, fallback: tuple[float, float] = (1.0, 0.0)) -> FloatArray:
    length = float(np.linalg.norm(vector))
    if length < 1.0e-9:
        return np.asarray(fallback, dtype=np.float64)
    return vector / length


def _perpendicular(vector: FloatArray) -> FloatArray:
    return np.asarray((-vector[1], vector[0]), dtype=np.float64)


@dataclass(slots=True)
class ContactStats:
    wall_contacts: int = 0
    self_contacts: int = 0


class FEMBody:
    """A growing three-column triangular FEM strip.

    Rows run from head (row zero) to tail.  Material X is longitudinal and
    material Y spans the width.  The middle node of every row is useful for
    steering and collision broad phase, but all three nodes participate in the
    finite-element solve.
    """

    nodes_per_section = 3

    def __init__(
        self,
        config: GameConfig,
        *,
        center: tuple[float, float] | None = None,
        sections: int | None = None,
    ) -> None:
        self.config = config
        self.section_count = sections or config.initial_sections
        if self.section_count < 2:
            raise ValueError("A FEM snake needs at least two sections")
        if self.section_count > config.max_sections:
            raise ValueError("Initial section count exceeds max_sections")

        if center is None:
            center = (config.world_width * 0.5, config.world_height * 0.5)
        self._origin = np.asarray(center, dtype=np.float64)
        self.rest_positions = self._make_rest_positions(self.section_count)
        self.positions = self.rest_positions + self._origin
        self.velocities = np.zeros_like(self.positions)

        self.width_scale = 1.0
        self.target_width_scale = 1.0
        self.last_direction = np.asarray((1.0, 0.0), dtype=np.float64)
        self.contact_stats = ContactStats()

        self.triangles = np.empty((0, 3), dtype=np.int32)
        self.shape_gradients = np.empty((0, 3, 2), dtype=np.float64)
        self.rest_areas = np.empty(0, dtype=np.float64)
        self.element_weights = np.empty(0, dtype=np.float64)
        self.masses = np.empty(0, dtype=np.float64)
        self._gpu_solver: CudaProjectiveDynamics | None = None
        self._build_topology_and_solver()

    @property
    def node_count(self) -> int:
        return self.positions.shape[0]

    @property
    def element_count(self) -> int:
        return self.triangles.shape[0]

    @property
    def head_position(self) -> FloatArray:
        return self.positions[: self.nodes_per_section].mean(axis=0)

    @property
    def head_velocity(self) -> FloatArray:
        return self.velocities[: self.nodes_per_section].mean(axis=0)

    @property
    def current_width(self) -> float:
        return self.config.base_width * self.width_scale

    @property
    def speed_scale(self) -> float:
        """Small gameplay speed increase earned by growing longer."""

        added_sections = max(0, self.section_count - self.config.initial_sections)
        return min(
            self.config.max_speed_growth_scale,
            1.0 + added_sections * self.config.speed_growth_per_section,
        )

    @property
    def backend_name(self) -> str:
        if self._gpu_solver is None:
            return "CUDA unavailable"
        return self._gpu_solver.backend_name

    @property
    def section_centers(self) -> FloatArray:
        rows = self.positions.reshape(self.section_count, self.nodes_per_section, 2)
        return rows.mean(axis=1)

    def _make_rest_positions(self, sections: int) -> FloatArray:
        longitudinal = -np.arange(sections, dtype=np.float64) * self.config.segment_length
        width_profile = self._tail_width_profile(sections)
        half_width = self.config.base_width * 0.5 * width_profile
        result = np.empty((sections, self.nodes_per_section, 2), dtype=np.float64)
        result[:, :, 0] = longitudinal[:, None]
        result[:, 0, 1] = -half_width
        result[:, 1, 1] = 0.0
        result[:, 2, 1] = half_width
        return result.reshape(-1, 2)

    def _tail_width_profile(self, sections: int) -> FloatArray:
        """Material width factors; the visible tail is now real FEM geometry."""

        profile = np.ones(sections, dtype=np.float64)
        taper_count = min(sections, max(2, self.config.tail_taper_sections))
        start = sections - taper_count
        parameter = np.linspace(0.0, 1.0, taper_count, dtype=np.float64)
        smooth = parameter * parameter * (3.0 - 2.0 * parameter)
        profile[start:] = 1.0 - (1.0 - self.config.tail_tip_width_scale) * smooth
        return profile

    def _build_topology_and_solver(self) -> None:
        triangles: list[tuple[int, int, int]] = []
        for row in range(self.section_count - 1):
            for band in range(2):
                a = row * 3 + band
                b = a + 1
                c = (row + 1) * 3 + band
                d = c + 1
                # Alternating diagonals avoid a persistent directional bias.
                if (row + band) % 2 == 0:
                    cell = ((a, c, d), (a, d, b))
                else:
                    cell = ((a, c, b), (b, c, d))
                triangles.extend(cell)

        self.triangles = np.asarray(triangles, dtype=np.int32)

        gradients: list[FloatArray] = []
        areas: list[float] = []
        for triangle in self.triangles:
            rest = self.rest_positions[triangle]
            dm = np.column_stack((rest[1] - rest[0], rest[2] - rest[0]))
            determinant = float(np.linalg.det(dm))
            area = abs(determinant) * 0.5
            if area < 1.0e-9:
                raise ValueError("Degenerate rest-state FEM triangle")
            inv_dm = np.linalg.inv(dm)
            # grad N1 and grad N2 are rows of inv(Dm); grad N0 closes unity.
            grad = np.empty((3, 2), dtype=np.float64)
            grad[1] = inv_dm[0]
            grad[2] = inv_dm[1]
            grad[0] = -grad[1] - grad[2]
            gradients.append(grad)
            areas.append(area)

        self.shape_gradients = np.asarray(gradients, dtype=np.float64)
        self.rest_areas = np.asarray(areas, dtype=np.float64)
        self.element_weights = self.config.fem_stiffness * self.rest_areas

        masses = np.zeros(self.node_count, dtype=np.float64)
        triangle_mass = self.rest_areas * self.config.density
        np.add.at(masses, self.triangles.ravel(), np.repeat(triangle_mass / 3.0, 3))
        # All vertices have area in this mesh, but a floor makes future topology
        # edits fail safely rather than producing a division by zero.
        self.masses = np.maximum(masses, 1.0e-6)

        stiffness = np.zeros((self.node_count, self.node_count), dtype=np.float64)
        for triangle, grad, weight in zip(
            self.triangles, self.shape_gradients, self.element_weights, strict=True
        ):
            local = weight * (grad @ grad.T)
            for local_i, global_i in enumerate(triangle):
                for local_j, global_j in enumerate(triangle):
                    stiffness[global_i, global_j] += local[local_i, local_j]

        inverse_h2 = 1.0 / (self.config.physics_dt * self.config.physics_dt)
        system = stiffness + np.diag(self.masses * inverse_h2)
        self._gpu_solver = CudaProjectiveDynamics(
            system,
            self.triangles,
            self.shape_gradients,
            self.element_weights,
            self.masses,
            self.config.physics_dt,
        )

    def deformation_gradients(self) -> FloatArray:
        current = self.positions[self.triangles]
        return np.einsum("eia,eib->eab", current, self.shape_gradients, optimize=True)

    @staticmethod
    def _proper_rotations(matrices: FloatArray) -> FloatArray:
        u, _, vt = np.linalg.svd(matrices)
        rotations = u @ vt
        reflected = np.linalg.det(rotations) < 0.0
        if np.any(reflected):
            u = u.copy()
            u[reflected, :, -1] *= -1.0
            rotations = u @ vt
        return rotations

    def elastic_energy(self) -> float:
        """Passive corotational FEM energy, useful for diagnostics/tests."""

        deformation = self.deformation_gradients()
        rotations = self._proper_rotations(deformation)
        delta = deformation - rotations
        squared = np.einsum("eij,eij->e", delta, delta, optimize=True)
        return float(0.5 * np.dot(self.element_weights, squared))

    def element_strain(self) -> FloatArray:
        deformation = self.deformation_gradients()
        rotations = self._proper_rotations(deformation)
        return np.linalg.norm(deformation - rotations, axis=(1, 2))

    def _active_targets(self, deformation: FloatArray) -> FloatArray:
        """Return passive corotational targets plus slow transverse growth.

        Locomotion never enters the element rest state: only the head is
        powered.  The width scale remains here because eating physically grows
        the material instead of applying a movement force to the body.
        """
        active = np.zeros((self.element_count, 2, 2), dtype=np.float64)
        active[:, 0, 0] = 1.0
        active[:, 1, 1] = self.width_scale

        # For anisotropic targets the closest rotation is the polar factor of
        # F A^T, not simply the polar factor of F.
        covariance = deformation @ np.swapaxes(active, 1, 2)
        rotations = self._proper_rotations(covariance)
        return rotations @ active

    def _section_tangents(self, centers: FloatArray) -> FloatArray:
        tangents = np.empty_like(centers)
        if len(centers) == 2:
            tangent = _normalise(centers[0] - centers[1], tuple(self.last_direction))
            tangents[:] = tangent
            return tangents
        tangents[0] = centers[0] - centers[1]
        tangents[1:-1] = centers[:-2] - centers[2:]
        tangents[-1] = centers[-2] - centers[-1]
        lengths = np.linalg.norm(tangents, axis=1)
        valid = lengths >= 1.0e-9
        tangents[valid] /= lengths[valid, None]
        tangents[~valid] = self.last_direction
        return tangents

    def _external_forces(self, target: FloatArray, drive: bool) -> FloatArray:
        forces = np.zeros_like(self.positions)
        rows_velocity = self.velocities.reshape(self.section_count, 3, 2).mean(axis=1)
        centers = self.section_centers
        tangents = self._section_tangents(centers)

        # Sand has high lateral resistance and lower longitudinal resistance.
        # This is one array operation for the whole strip; the old per-row
        # Python loop became visible once the snake had several dozen rows.
        normals = np.column_stack((-tangents[:, 1], tangents[:, 0]))
        tangent_speed = np.einsum("ij,ij->i", rows_velocity, tangents)
        normal_speed = np.einsum("ij,ij->i", rows_velocity, normals)
        drag_acceleration = (
            -self.config.tangential_drag * tangent_speed[:, None] * tangents
            -self.config.normal_drag * normal_speed[:, None] * normals
        )
        node_masses = self.masses.reshape(self.section_count, 3)
        force_rows = forces.reshape(self.section_count, 3, 2)
        force_rows += node_masses[:, :, None] * drag_acceleration[:, None, :]

        if drive:
            forward = tangents[0]
            normal = _perpendicular(forward)
            self.last_direction = forward
            to_target = target - self.head_position
            if np.linalg.norm(to_target) >= self.config.mouse_dead_zone:
                desired = _normalise(to_target, tuple(forward))
            else:
                desired = forward

            # The cursor only chooses a turn direction.  Propulsion is always
            # non-negative along the physical head tangent, so a target behind
            # the snake produces a U-turn instead of reverse gear.
            dot = float(np.clip(np.dot(forward, desired), -1.0, 1.0))
            cross = float(forward[0] * desired[1] - forward[1] * desired[0])
            steering_angle = atan2(cross, dot)
            forward_speed = float(np.dot(self.head_velocity, forward))
            desired_speed = self.config.target_speed * self.speed_scale
            length_ratio = self.section_count / max(1, self.config.initial_sections)
            load_compensation = (
                1.0
                + (length_ratio - 1.0) * self.config.propulsion_load_compensation
            ) * self.width_scale
            propulsion = np.clip(
                (desired_speed - forward_speed)
                * self.config.drive_gain
                * load_compensation,
                0.0,
                self.config.max_propulsion_acceleration
                * load_compensation
                * self.speed_scale,
            )
            steering = (
                steering_angle / pi * self.config.max_steering_acceleration
            )
            acceleration = forward * propulsion + normal * steering

            # Only the three nodes of row zero are powered.  Every other node
            # moves solely through FEM stresses, inertia, contacts, and drag.
            head = slice(0, self.nodes_per_section)
            forces[head] += self.masses[head, None] * acceleration

        return forces

    def step(
        self,
        dt: float,
        target: FloatArray | tuple[float, float],
        simulation_time: float,
        *,
        drive: bool = True,
    ) -> None:
        """Advance one fixed Projective Dynamics substep."""

        if abs(dt - self.config.physics_dt) > 1.0e-9:
            raise ValueError("FEMBody uses the fixed timestep from GameConfig")
        if self._gpu_solver is None:
            raise RuntimeError("CUDA FEM solver is not initialised")

        target_array = np.asarray(target, dtype=np.float64)
        old_positions = self.positions.copy()
        old_velocities = self.velocities.copy()

        blend = 1.0 - exp(-self.config.width_growth_rate * dt)
        self.width_scale += (self.target_width_scale - self.width_scale) * blend

        forces = self._external_forces(target_array, drive)
        predicted = (
            self.positions
            + dt * self.velocities
            + dt * dt * forces / self.masses[:, None]
        )
        displacement = predicted - self.positions
        distance = np.linalg.norm(displacement, axis=1)
        too_far = distance > self.config.max_substep_displacement
        if np.any(too_far):
            displacement[too_far] *= (
                self.config.max_substep_displacement / distance[too_far]
            )[:, None]
            predicted = self.positions + displacement

        candidate = self._gpu_solver.solve(
            predicted,
            self.width_scale,
            self.config.solver_iterations,
        )

        movement = candidate - old_positions
        move_length = np.linalg.norm(movement, axis=1)
        too_far = move_length > self.config.max_substep_displacement
        if np.any(too_far):
            movement[too_far] *= (
                self.config.max_substep_displacement / move_length[too_far]
            )[:, None]
            candidate = old_positions + movement

        self.positions = candidate
        self._resolve_centerline_lengths()
        self.contact_stats = self.resolve_contacts()

        if not np.all(np.isfinite(self.positions)):
            self.positions = old_positions
            self.velocities = np.zeros_like(old_velocities)
            return

        self.velocities = (self.positions - old_positions) / dt
        self._apply_wall_velocity_response(old_velocities)
        self.velocities *= exp(-self.config.velocity_damping * dt)
        speed = np.linalg.norm(self.velocities, axis=1)
        fast = speed > self.config.max_velocity
        if np.any(fast):
            self.velocities[fast] *= (self.config.max_velocity / speed[fast])[:, None]

    def _resolve_centerline_lengths(self) -> None:
        """Keep arc length without adding bending stiffness.

        The soft FEM material is deliberately easy to bend.  These passive
        centerline constraints stop that softness from turning into visible
        longitudinal stretching while allowing adjacent rows to rotate freely.
        """

        rows = self.positions.reshape(self.section_count, 3, 2)
        target_length = self.config.segment_length
        stiffness = self.config.length_constraint_stiffness
        edge_count = self.section_count - 1
        edge_indices = np.arange(edge_count, dtype=np.int32)
        for iteration in range(self.config.length_constraint_iterations):
            # Even and odd edges are independent within each colour.  Two
            # vectorised colour passes preserve Gauss-Seidel propagation while
            # removing the per-section Python loop.
            first_parity = 0 if iteration % 2 == 0 else (edge_count - 1) % 2
            for parity in (first_parity, 1 - first_parity):
                indices = edge_indices[edge_indices % 2 == parity]
                if len(indices) == 0:
                    continue
                first = rows[indices].mean(axis=1)
                second = rows[indices + 1].mean(axis=1)
                delta = first - second
                lengths = np.linalg.norm(delta, axis=1)
                valid = lengths >= 1.0e-8
                correction = np.zeros_like(delta)
                correction[valid] = (
                    0.5
                    * stiffness
                    * (lengths[valid] - target_length)[:, None]
                    * delta[valid]
                    / lengths[valid, None]
                )
                rows[indices] -= correction[:, None, :]
                rows[indices + 1] += correction[:, None, :]

    def resolve_contacts(self) -> ContactStats:
        stats = ContactStats()
        margin = self.config.arena_margin
        maximum = np.asarray(
            (self.config.world_width - margin, self.config.world_height - margin),
            dtype=np.float64,
        )
        minimum = np.asarray((margin, margin), dtype=np.float64)

        before = self.positions.copy()
        self.positions[:] = np.clip(self.positions, minimum, maximum)
        stats.wall_contacts = int(np.count_nonzero(np.any(before != self.positions, axis=1)))

        for _ in range(self.config.self_contact_iterations):
            stats.self_contacts += self._resolve_self_contact_iteration()

        # A self-contact correction can push an already compressed row a few
        # pixels through a wall, so finish with a second boundary projection.
        after_self_contact = self.positions.copy()
        self.positions[:] = np.clip(self.positions, minimum, maximum)
        stats.wall_contacts += int(
            np.count_nonzero(np.any(after_self_contact != self.positions, axis=1))
        )
        return stats

    def _resolve_self_contact_iteration(self) -> int:
        rows = self.positions.reshape(self.section_count, 3, 2)
        centers = rows.mean(axis=1)
        radius = self.config.base_width * self.width_scale * self.config.collision_radius_factor
        diameter = 2.0 * radius
        cell_size = max(diameter, 1.0)
        grid: dict[tuple[int, int], list[int]] = {}
        contacts = 0

        for index, center in enumerate(centers):
            cell = tuple(np.floor(center / cell_size).astype(np.int64))
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    for other in grid.get((cell[0] + dx, cell[1] + dy), ()):
                        if abs(index - other) <= self.config.self_contact_neighbor_skip:
                            continue
                        delta = center - centers[other]
                        distance = float(np.linalg.norm(delta))
                        if distance >= diameter:
                            continue
                        if distance < 1.0e-8:
                            angle = (index * 2.399963229728653) % (2.0 * pi)
                            normal = np.asarray((np.cos(angle), np.sin(angle)))
                        else:
                            normal = delta / distance
                        correction = (
                            0.5
                            * (diameter - distance)
                            * self.config.self_contact_stiffness
                            * normal
                        )
                        rows[index] += correction
                        rows[other] -= correction
                        centers[index] += correction
                        centers[other] -= correction
                        contacts += 1
            grid.setdefault(cell, []).append(index)
        return contacts

    def _apply_wall_velocity_response(self, previous_velocity: FloatArray) -> None:
        margin = self.config.arena_margin
        max_x = self.config.world_width - margin
        max_y = self.config.world_height - margin
        restitution = self.config.wall_restitution

        at_left = self.positions[:, 0] <= margin + 1.0e-7
        at_right = self.positions[:, 0] >= max_x - 1.0e-7
        at_top = self.positions[:, 1] <= margin + 1.0e-7
        at_bottom = self.positions[:, 1] >= max_y - 1.0e-7
        self.velocities[at_left, 0] = np.maximum(0.0, -previous_velocity[at_left, 0] * restitution)
        self.velocities[at_right, 0] = np.minimum(0.0, -previous_velocity[at_right, 0] * restitution)
        self.velocities[at_top, 1] = np.maximum(0.0, -previous_velocity[at_top, 1] * restitution)
        self.velocities[at_bottom, 1] = np.minimum(0.0, -previous_velocity[at_bottom, 1] * restitution)

    def grow(self) -> bool:
        """Add one tail row and increase the target girth.

        Returns True if topology grew.  Width and score may continue increasing
        after the topology cap, so False is not an error.
        """

        self.target_width_scale = min(
            self.config.max_width_scale,
            self.target_width_scale + self.config.width_growth_per_food,
        )
        if self.section_count >= self.config.max_sections:
            return False

        rows = self.positions.reshape(self.section_count, 3, 2)
        velocity_rows = self.velocities.reshape(self.section_count, 3, 2)
        tail = rows[-1]
        previous = rows[-2]
        tail_center = tail.mean(axis=0)
        previous_center = previous.mean(axis=0)
        direction = _normalise(tail_center - previous_center, (-1.0, 0.0))
        new_center = tail_center + direction * self.config.segment_length

        across = _normalise(tail[2] - tail[0], (0.0, 1.0))
        tail_scale = self._tail_width_profile(self.section_count + 1)[-1]
        half_width = (
            0.5 * self.config.base_width * self.width_scale * tail_scale
        )
        new_row = np.vstack(
            (new_center - across * half_width, new_center, new_center + across * half_width)
        )
        tail_velocity = velocity_rows[-1].mean(axis=0)

        self.positions = np.vstack((self.positions, new_row))
        self.velocities = np.vstack((self.velocities, np.tile(tail_velocity, (3, 1))))
        self.section_count += 1
        self.rest_positions = self._make_rest_positions(self.section_count)
        self._build_topology_and_solver()
        self.resolve_contacts()
        return True

    def is_finite(self) -> bool:
        return bool(
            np.all(np.isfinite(self.positions))
            and np.all(np.isfinite(self.velocities))
            and np.all(np.isfinite(self.masses))
        )
