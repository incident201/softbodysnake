"""Deterministic Python handling reference used by Unity HandlingBenchmark."""

from __future__ import annotations

import numpy as np

from softbody_snake.config import GameConfig
from softbody_snake.physics import FEMBody


def run() -> None:
    config = GameConfig()
    body = FEMBody(config)  # Start at arena centre; contacts must not affect the turn.
    dt = config.physics_dt
    target_distance = 800.0

    for step in range(round(2.0 / dt)):
        body.step(
            dt,
            body.head_position + np.asarray((target_distance, 0.0)),
            (step + 1) * dt,
        )

    initial_forward = body.section_centers[0] - body.section_centers[1]
    initial_forward /= np.linalg.norm(initial_forward)
    points: list[np.ndarray] = []
    headings: list[float] = []
    speeds: list[float] = []
    times: list[float] = []

    for step in range(round(4.0 / dt)):
        body.step(
            dt,
            body.head_position + np.asarray((0.0, target_distance)),
            2.0 + (step + 1) * dt,
        )
        forward = body.section_centers[0] - body.section_centers[1]
        forward /= np.linalg.norm(forward)
        heading = np.degrees(
            np.arctan2(
                initial_forward[0] * forward[1] - initial_forward[1] * forward[0],
                np.dot(initial_forward, forward),
            )
        )
        points.append(body.head_position.copy())
        headings.append(float(heading))
        speeds.append(float(np.linalg.norm(body.head_velocity)))
        times.append((step + 1) * dt)
        if heading >= 90.0:
            break

    thresholds = {
        degrees: next(time for time, heading in zip(times, headings, strict=True) if heading >= degrees)
        for degrees in (30, 60, 90)
    }
    selected = np.asarray(
        [point for point, heading in zip(points, headings, strict=True) if 10.0 <= heading <= 80.0]
    )
    matrix = np.column_stack(
        (2.0 * selected[:, 0], 2.0 * selected[:, 1], np.ones(len(selected)))
    )
    solution = np.linalg.lstsq(matrix, np.sum(selected * selected, axis=1), rcond=None)[0]
    centre = solution[:2]
    radius_pixels = np.sqrt(solution[2] + np.dot(centre, centre))

    print(
        "PYTHON_HANDLING_METRICS "
        f"hz={config.physics_hz} t30={thresholds[30]:.4f} t60={thresholds[60]:.4f} "
        f"t90={thresholds[90]:.4f} radius={radius_pixels / 40.0:.4f} "
        f"meanSpeed={np.mean(speeds) / 40.0:.4f}"
    )


if __name__ == "__main__":
    run()
