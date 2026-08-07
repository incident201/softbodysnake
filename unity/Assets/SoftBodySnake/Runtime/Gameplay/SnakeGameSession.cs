using System;
using SoftBodySnake.Physics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Coordinates the playable game state around the FEM controller and the
    /// apple spawner. Physics remains owned by FemSnakeBody; this class owns
    /// score, reset, pause/game-over transitions and the one-growth-per-apple
    /// rule.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class SnakeGameSession : MonoBehaviour
    {
        public enum GameState
        {
            Playing,
            GameOver,
            Paused
        }

        [SerializeField] private FemSnakeController snake;
        [SerializeField] private AppleSpawner appleSpawner;
        [SerializeField] private SnakeHud hud;
        [SerializeField] private SnakeTrailField trailField;
        [SerializeField] private bool configureArenaBounds = true;
        [SerializeField] private Vector2 arenaMinimum = new Vector2(-8f, -4.5f);
        [SerializeField] private Vector2 arenaMaximum = new Vector2(8f, 4.5f);
        [SerializeField, Min(0f)] private float arenaBodyMargin;
        [SerializeField, Range(0f, 1f)] private float arenaRestitution = 0.08f;
        [SerializeField, Range(0f, 1f)] private float arenaTangentialDamping = 0.92f;
        [SerializeField, Min(0f)] private float headImpactSpeed = 1.2f;
        [SerializeField, Range(0f, 1f)] private float directImpactCosine = 0.82f;
        [SerializeField, Min(0f)] private float directImpactSpeed = 1.2f;
        [SerializeField] private bool keyboardShortcuts = true;
        [SerializeField] private bool resetOnStart = true;

        private GameState state;
        private int score;
        private bool bound;

        public event Action<GameState> StateChanged;
        public event Action<int> ScoreChanged;
        public event Action<AppleSpawner.ApplePickup, bool> FoodCollected;
        public event Action<FemSnakeBody.BoundaryContactReport> GameOverTriggered;

        public FemSnakeController Snake => snake;
        public AppleSpawner AppleSpawner => appleSpawner;
        public SnakeTrailField TrailField => trailField;
        public GameState State => state;
        public int Score => score;
        public Vector2 ArenaMinimum => arenaMinimum;
        public Vector2 ArenaMaximum => arenaMaximum;

        private void Awake()
        {
            // Keep the production loop on the same fixed timestep as the Python
            // reference implementation.  This is set at runtime so the project
            // remains usable even when Unity's generated TimeManager asset is
            // read-only in an imported workspace.
            Time.fixedDeltaTime = 1f / 120f;
            ResolveReferences();
            Bind();
            if (snake != null)
                snake.SetDebugGrowthInputEnabled(false);
            if (configureArenaBounds && snake != null)
                ConfigureArenaBounds(arenaMinimum, arenaMaximum);
        }

        private void Start()
        {
            if (resetOnStart)
                ResetGame();
            else
                SetState(GameState.Playing);
        }

        private void Update()
        {
            if (!keyboardShortcuts || Keyboard.current == null)
                return;

            if (Keyboard.current.rKey.wasPressedThisFrame)
            {
                ResetGame();
                return;
            }

            if (Keyboard.current.spaceKey.wasPressedThisFrame)
            {
                if (state == GameState.Playing)
                    SetState(GameState.Paused);
                else if (state == GameState.Paused)
                    SetState(GameState.Playing);
            }
        }

        private void OnDestroy()
        {
            Unbind();
        }

        /// <summary>
        /// Assigns the production scene's authored references. The builder uses
        /// this instead of relying on hierarchy searches because the trail and
        /// HUD intentionally live on separate roots from the game session.
        /// </summary>
        public void Configure(
            FemSnakeController owner,
            AppleSpawner spawner,
            SnakeHud gameHud,
            SnakeTrailField trail)
        {
            if (Application.isPlaying)
                Unbind();
            snake = owner;
            appleSpawner = spawner;
            hud = gameHud;
            trailField = trail;
            if (Application.isPlaying)
            {
                ResolveReferences();
                Bind();
                ApplyStateToSystems();
                hud?.Refresh(this);
            }
        }

        public void Bind()
        {
            if (bound)
                return;
            if (snake != null)
            {
                snake.HeadBoundaryImpact += HandleHeadBoundaryImpact;
                snake.HeadSelfImpact += HandleHeadBoundaryImpact;
            }
            if (appleSpawner != null)
                appleSpawner.PickedUp += HandleApplePickedUp;
            if (hud != null)
                hud.Bind(this);
            bound = true;
        }

        public void Unbind()
        {
            if (!bound)
                return;
            if (snake != null)
            {
                snake.HeadBoundaryImpact -= HandleHeadBoundaryImpact;
                snake.HeadSelfImpact -= HandleHeadBoundaryImpact;
            }
            if (appleSpawner != null)
                appleSpawner.PickedUp -= HandleApplePickedUp;
            if (hud != null)
                hud.Unbind(this);
            bound = false;
        }

        public void ConfigureArenaBounds(Vector2 minimum, Vector2 maximum)
        {
            if (snake != null)
            {
                snake.ConfigureArenaBounds(
                    minimum,
                    maximum,
                    arenaBodyMargin,
                    arenaRestitution,
                    arenaTangentialDamping,
                    headImpactSpeed);
            }
            if (appleSpawner != null)
                appleSpawner.SetArenaBounds(minimum, maximum);
            arenaMinimum = minimum;
            arenaMaximum = maximum;
            configureArenaBounds = true;
        }

        public void SetKeyboardShortcutsEnabled(bool enabled)
        {
            keyboardShortcuts = enabled;
        }

        public void SetState(GameState nextState)
        {
            if (state == nextState && snake != null)
            {
                ApplyStateToSystems();
                hud?.Refresh(this);
                return;
            }

            state = nextState;
            ApplyStateToSystems();
            StateChanged?.Invoke(state);
            hud?.Refresh(this);
        }

        public void ResetGame()
        {
            score = 0;
            trailField?.ClearTrail();
            if (snake != null)
                snake.ResetSimulation();
            if (configureArenaBounds && snake != null)
                snake.ConfigureArenaBounds(
                    arenaMinimum,
                    arenaMaximum,
                    arenaBodyMargin,
                    arenaRestitution,
                    arenaTangentialDamping,
                    headImpactSpeed);

            SetState(GameState.Playing);
            ScoreChanged?.Invoke(score);
            if (appleSpawner != null)
            {
                appleSpawner.PickupEnabled = true;
                appleSpawner.SpawnApple();
            }
            hud?.Refresh(this);
        }

        private void HandleApplePickedUp(AppleSpawner.ApplePickup pickup)
        {
            if (state != GameState.Playing)
                return;

            score++;
            bool grew = snake != null && snake.TryGrowOneSection();
            ScoreChanged?.Invoke(score);
            FoodCollected?.Invoke(pickup, grew);
            hud?.Refresh(this);
        }

        private void HandleHeadBoundaryImpact(FemSnakeBody.BoundaryContactReport report)
        {
            if (state != GameState.Playing)
                return;
            if (!IsDirectHeadImpact(report))
                return;
            GameOverTriggered?.Invoke(report);
            SetState(GameState.GameOver);
        }

        private bool IsDirectHeadImpact(FemSnakeBody.BoundaryContactReport report)
        {
            if (snake == null || snake.Body == null)
                return false;

            Vector2 forward = snake.Body.HeadForward;
            Vector2 travel = snake.Body.HeadVelocity;
            if (travel.sqrMagnitude < 1e-8f)
                return false;
            travel.Normalize();

            if (report.HeadImpact)
            {
                // FemSnakeBody stores the inward wall normal; Python's direct
                // collision filter compares against the outward normal.
                Vector2 outward = -report.HeadNormal;
                return report.HeadImpactSpeed >= directImpactSpeed &&
                       Vector2.Dot(forward, outward) >= directImpactCosine &&
                       Vector2.Dot(travel, outward) >= directImpactCosine;
            }

            if (!report.HeadSelfImpact)
                return false;

            // Self-contact stores the normal from the remote section toward the
            // head. The impact direction is therefore its inverse.
            Vector2 toBody = -report.HeadSelfNormal;
            return report.HeadSelfImpactSpeed >= directImpactSpeed &&
                   Vector2.Dot(forward, toBody) >= directImpactCosine &&
                   Vector2.Dot(travel, toBody) >= directImpactCosine;
        }

        private void ApplyStateToSystems()
        {
            bool playing = state == GameState.Playing;
            if (snake != null)
                snake.SetSimulationEnabled(playing);
            if (appleSpawner != null)
                appleSpawner.PickupEnabled = playing;
        }

        private void ResolveReferences()
        {
            if (snake == null)
                snake = GetComponentInChildren<FemSnakeController>();
            if (appleSpawner == null)
                appleSpawner = GetComponentInChildren<AppleSpawner>();
            if (hud == null)
                hud = GetComponentInChildren<SnakeHud>(true);
            if (trailField == null)
                trailField = FindAnyObjectByType<SnakeTrailField>();
        }
    }
}
