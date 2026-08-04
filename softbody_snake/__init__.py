"""SoftBody Snake: a corotational FEM jelly-snake game."""

from .config import GameConfig
from .game import SnakeGame
from .physics import FEMBody

__all__ = ["FEMBody", "GameConfig", "SnakeGame"]
__version__ = "0.1.0"

