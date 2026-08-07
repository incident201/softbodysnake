using System;
using SoftBodySnake.Physics;
using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Owns one visible apple and places it in a valid point of the planar
    /// arena. The spawner deliberately uses the FEM head/section centres for
    /// pickup and respawn validation, so it does not depend on a pile of
    /// rigid-body colliders attached to a deforming mesh.
    /// </summary>
    [DefaultExecutionOrder(20)]
    public sealed class AppleSpawner : MonoBehaviour
    {
        public readonly struct ApplePickup
        {
            public readonly Vector2 PlanePosition;
            public readonly Vector3 WorldPosition;

            public ApplePickup(Vector2 planePosition, Vector3 worldPosition)
            {
                PlanePosition = planePosition;
                WorldPosition = worldPosition;
            }
        }

        [SerializeField] private FemSnakeController snake;
        [SerializeField] private Transform apple;
        [SerializeField] private Vector2 arenaMinimum = new Vector2(-8f, -4.5f);
        [SerializeField] private Vector2 arenaMaximum = new Vector2(8f, 4.5f);
        [SerializeField, Min(0f)] private float edgePadding = 0.55f;
        [SerializeField, Min(0.01f)] private float appleRadius = 0.22f;
        [SerializeField, Min(0.01f)] private float headPickupDistance = 0.60f;
        [SerializeField, Min(0f)] private float minimumDistanceFromBody = 0.72f;
        [SerializeField, Min(1)] private int spawnAttempts = 48;
        [SerializeField, Min(0.1f)] private float surfaceRayHeight = 6f;
        [SerializeField, Min(0.1f)] private float surfaceRayDistance = 12f;
        [SerializeField, Min(0f)] private float surfaceOffset = 0.015f;
        [SerializeField] private bool spawnOnEnable = true;
        [SerializeField] private bool pickupEnabled = true;

        private bool hasApple;

        /// <summary>Raised exactly once when the head enters pickup distance.</summary>
        public event Action<ApplePickup> PickedUp;

        public FemSnakeController Snake => snake;
        public Transform AppleTransform => apple;
        public bool HasApple => hasApple && apple != null && apple.gameObject.activeSelf;
        public bool PickupEnabled
        {
            get => pickupEnabled;
            set => pickupEnabled = value;
        }
        public Vector2 ArenaMinimum => arenaMinimum;
        public Vector2 ArenaMaximum => arenaMaximum;
        public float HeadPickupDistance => headPickupDistance;

        private void OnEnable()
        {
            if (spawnOnEnable && apple != null && !hasApple)
                SpawnApple();
        }

        private void Update()
        {
            if (!pickupEnabled || !HasApple || snake == null || snake.Body == null)
                return;
            TryCollectHead(snake.Body.HeadPosition);
        }

        /// <summary>
        /// Binds references and immediately creates a valid apple placement.
        /// Arena coordinates are X/Z plane coordinates, not local transform
        /// coordinates.
        /// </summary>
        public void Configure(
            FemSnakeController owner,
            Transform appleObject,
            Vector2 minimum,
            Vector2 maximum,
            bool spawnImmediately = true)
        {
            if (owner == null)
                throw new ArgumentNullException(nameof(owner));
            ValidateBounds(minimum, maximum);
            snake = owner;
            apple = appleObject;
            arenaMinimum = minimum;
            arenaMaximum = maximum;
            hasApple = false;
            if (apple != null)
                apple.gameObject.SetActive(false);
            if (spawnImmediately)
                SpawnApple();
        }

        public void SetArenaBounds(Vector2 minimum, Vector2 maximum)
        {
            ValidateBounds(minimum, maximum);
            arenaMinimum = minimum;
            arenaMaximum = maximum;
        }

        /// <summary>Spawns one apple and returns its X/Z plane position.</summary>
        public Vector2 SpawnApple()
        {
            if (apple == null)
            {
                hasApple = false;
                return Vector2.zero;
            }

            if (!TryFindValidSpawnPoint(out Vector2 candidate))
            {
                // A completely occupied arena is a valid terminal condition for
                // spawning, but placing food inside the body would create a
                // misleading instant pickup. Keep the apple hidden until the
                // next reset/space becomes available.
                ClearApple();
                return Vector2.zero;
            }
            float surfaceY = ResolveSurfaceHeight(candidate, apple.position.y);
            apple.position = new Vector3(candidate.x, surfaceY, candidate.y);
            apple.gameObject.SetActive(true);
            hasApple = true;
            return candidate;
        }

        public void ClearApple()
        {
            hasApple = false;
            if (apple != null)
                apple.gameObject.SetActive(false);
        }

        /// <summary>
        /// Tests a supplied FEM head position. This is public so deterministic
        /// tests and a fixed-step game loop can drive pickup without relying on
        /// Update ordering.
        /// </summary>
        public bool TryCollectHead(Vector2 headPosition)
        {
            if (!pickupEnabled || !HasApple)
                return false;

            Vector2 applePosition = new Vector2(apple.position.x, apple.position.z);
            if (Vector2.Distance(headPosition, applePosition) > headPickupDistance)
                return false;

            hasApple = false;
            apple.gameObject.SetActive(false);
            ApplePickup pickup = new ApplePickup(applePosition, apple.position);
            PickedUp?.Invoke(pickup);
            if (pickupEnabled)
                SpawnApple();
            return true;
        }

        private bool TryFindValidSpawnPoint(out Vector2 result)
        {
            result = Vector2.zero;
            float padding = edgePadding + appleRadius;
            float minX = arenaMinimum.x + padding;
            float maxX = arenaMaximum.x - padding;
            float minY = arenaMinimum.y + padding;
            float maxY = arenaMaximum.y - padding;
            if (maxX <= minX || maxY <= minY)
            {
                Vector2 centre = (arenaMinimum + arenaMaximum) * 0.5f;
                if (!IsValidSpawnPoint(centre))
                    return false;
                result = centre;
                return true;
            }

            for (int attempt = 0; attempt < Mathf.Max(1, spawnAttempts); attempt++)
            {
                Vector2 candidate = new Vector2(
                    UnityEngine.Random.Range(minX, maxX),
                    UnityEngine.Random.Range(minY, maxY));
                if (IsValidSpawnPoint(candidate))
                {
                    result = candidate;
                    return true;
                }
            }

            // Deterministic coverage makes the no-overlap guarantee independent
            // of the random sequence, which is important after a reset and in
            // headless tests.
            const int gridX = 17;
            const int gridY = 11;
            for (int y = 0; y < gridY; y++)
            {
                float v = y / (float)(gridY - 1);
                for (int x = 0; x < gridX; x++)
                {
                    float u = x / (float)(gridX - 1);
                    Vector2 candidate = new Vector2(
                        Mathf.Lerp(minX, maxX, u),
                        Mathf.Lerp(minY, maxY, v));
                    if (IsValidSpawnPoint(candidate))
                    {
                        result = candidate;
                        return true;
                    }
                }
            }

            return false;
        }

        private bool IsValidSpawnPoint(Vector2 candidate)
        {
            if (snake == null || snake.Body == null)
                return true;

            FemSnakeBody body = snake.Body;
            float clearance = Mathf.Max(
                minimumDistanceFromBody,
                body.CurrentRadius + appleRadius + 0.10f + body.Settings.segmentLength * 0.5f);
            float clearanceSquared = clearance * clearance;
            for (int section = 0; section < body.SectionCount; section++)
            {
                Vector2 sectionCentre = body.GetSectionCenter(section);
                if ((candidate - sectionCentre).sqrMagnitude < clearanceSquared)
                    return false;
            }
            return true;
        }

        private float ResolveSurfaceHeight(Vector2 candidate, float fallback)
        {
            float rayStart = (snake != null ? snake.SandPlaneY : fallback) + surfaceRayHeight;
            Ray ray = new Ray(new Vector3(candidate.x, rayStart, candidate.y), Vector3.down);
            if (UnityEngine.Physics.Raycast(ray, out RaycastHit hit, surfaceRayDistance,
                UnityEngine.Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore))
                return hit.point.y + surfaceOffset;
            return fallback;
        }

        private static void ValidateBounds(Vector2 minimum, Vector2 maximum)
        {
            if (!float.IsFinite(minimum.x) || !float.IsFinite(minimum.y) ||
                !float.IsFinite(maximum.x) || !float.IsFinite(maximum.y) ||
                maximum.x <= minimum.x || maximum.y <= minimum.y)
                throw new ArgumentException("Apple arena bounds must be finite and have positive size.");
        }
    }
}
