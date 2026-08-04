"""Command-line entry point for ``python -m softbody_snake``."""

from __future__ import annotations

import argparse

from .config import GameConfig
from .game import config_with_seed, run_headless, run_interactive


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Soft-body FEM snake on procedural sand")
    parser.add_argument("--seed", type=int, default=None, help="procedural/game RNG seed")
    parser.add_argument("--headless", action="store_true", help="run a deterministic smoke simulation")
    parser.add_argument("--frames", type=int, default=300, help="headless render-frame count")
    return parser


def main() -> None:
    args = build_parser().parse_args()
    config = config_with_seed(GameConfig(), args.seed)
    if args.headless:
        game = run_headless(config, max(1, args.frames))
        print(
            f"headless-ok frames={max(1, args.frames)} score={game.score} "
            f"nodes={game.body.node_count} elements={game.body.element_count} "
            f"backend={game.body.backend_name}"
        )
        return
    run_interactive(config)


if __name__ == "__main__":
    main()
