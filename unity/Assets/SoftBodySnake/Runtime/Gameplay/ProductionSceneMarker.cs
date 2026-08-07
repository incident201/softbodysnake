using UnityEngine;
using UnityEngine.UI;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Stable hand-off point for the production scene. It keeps the authored visual
    /// roots discoverable while gameplay components own score, spawning, impact
    /// handling and trail behaviour.
    /// </summary>
    public sealed class ProductionSceneMarker : MonoBehaviour
    {
        [SerializeField] private FemSnakeController snakeController;
        [SerializeField] private GameObject apple;
        [SerializeField] private Camera gameplayCamera;
        [SerializeField] private Transform arenaBounds;
        [SerializeField] private Transform trailField;
        [SerializeField] private Text scoreText;

        public FemSnakeController SnakeController => snakeController;
        public GameObject Apple => apple;
        public Camera GameplayCamera => gameplayCamera;
        public Transform ArenaBounds => arenaBounds;
        public Transform TrailField => trailField;
        public Text ScoreText => scoreText;

        public void Configure(
            FemSnakeController controller,
            GameObject appleObject,
            Camera camera,
            Transform bounds,
            Transform trail,
            Text score)
        {
            snakeController = controller;
            apple = appleObject;
            gameplayCamera = camera;
            arenaBounds = bounds;
            trailField = trail;
            scoreText = score;
        }
    }
}
