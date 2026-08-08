using SoftBodySnake.Physics;
using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Unity-facing owner of the pure FEM simulation.  Mouse input only chooses
    /// a target direction; propulsion remains a force applied to the FEM head.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class FemSnakeController : MonoBehaviour
    {
        [SerializeField] private FemSnakeSettings settings = new FemSnakeSettings();
        [SerializeField] private Camera inputCamera;
        [SerializeField] private Transform explicitTarget;
        [SerializeField] private float sandPlaneY;
        [SerializeField] private bool drive = true;
        [SerializeField] private bool allowMouseTarget = true;
        [SerializeField] private bool simulationEnabled = true;
        [SerializeField] private bool allowDebugGrowthInput = true;
        [Tooltip("Normalizes legacy scene overrides to the Python movement/growth profile while preserving geometry.")]
        [SerializeField] private bool applyPythonDynamicsProfile = true;

        [Header("Arena contacts")]
        [SerializeField] private bool configureArenaBounds;
        [SerializeField] private Vector2 arenaMinimum = new Vector2(-8f, -4.5f);
        [SerializeField] private Vector2 arenaMaximum = new Vector2(8f, 4.5f);
        [SerializeField, Min(0f)] private float arenaBodyMargin;
        [SerializeField, Range(0f, 1f)] private float arenaRestitution = 0.08f;
        [SerializeField, Range(0f, 1f)] private float arenaTangentialDamping = 0.92f;
        [SerializeField, Min(0f)] private float headImpactSpeed = 1.2f;

        private FemSnakeBody body;
        private Vector2 targetOnPlane;
        private Vector2 initialOrigin;
        private Vector2 initialDirection;
        private int dispatchedImpactSequence;
        private float simulationAccumulator;
        private double latestInputSampleTime;

        /// <summary>Raised once for each fast head-wall impact.</summary>
        public event Action<FemSnakeBody.BoundaryContactReport> HeadBoundaryImpact;
        /// <summary>Raised once for each fast head/self-body impact.</summary>
        public event Action<FemSnakeBody.BoundaryContactReport> HeadSelfImpact;

        public FemSnakeBody Body => body;
        public FemSnakeSettings Settings => settings;
        public Vector2 TargetOnPlane => targetOnPlane;
        public float SandPlaneY => sandPlaneY;
        public bool SimulationEnabled => simulationEnabled;
        public bool DriveEnabled => drive;
        public int LastPhysicsSteps { get; private set; }
        public long TotalPhysicsSteps { get; private set; }
        public long CatchUpLimitHits { get; private set; }
        public double DroppedSimulationTime { get; private set; }
        public double LastInputToPhysicsMilliseconds { get; private set; }
        public float SimulationBacklogSteps => settings != null && settings.physicsTimestep > 0f
            ? simulationAccumulator / settings.physicsTimestep
            : 0f;
        public double LastSimulatedInputSampleTime { get; private set; }
        public float PhysicsTimestep => settings != null ? settings.physicsTimestep : 1f / 120f;
        public bool ArenaBoundsConfigured => body != null && body.ArenaBoundsEnabled;
        public FemSnakeBody.BoundaryContactReport LastBoundaryContact =>
            body != null ? body.LastBoundaryContact : default;

        private void Awake()
        {
            InitialiseIfNeeded();
        }

        private void OnEnable()
        {
            InitialiseIfNeeded();
        }

        private void OnDestroy()
        {
            body?.Dispose();
            body = null;
        }

        private void Update()
        {
            if (body == null)
                return;
            LastPhysicsSteps = 0;

            if (!simulationEnabled)
                return;

            ApplyFixedTimestep();
            UpdateTarget();
            latestInputSampleTime = Time.realtimeSinceStartupAsDouble;
            if (allowDebugGrowthInput && Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame)
                body.Grow();
            float frameTime = Time.deltaTime;
            if (!(frameTime > 0f) || !float.IsFinite(frameTime))
                return;

            float timestep = Mathf.Max(1e-5f, settings.physicsTimestep);
            const int maximumStepsPerFrame = 4;
            simulationAccumulator += frameTime;
            int steps = 0;
            using (SnakePerformanceMarkers.PhysicsFrame.Auto())
            {
                while (simulationAccumulator + 1e-7f >= timestep && steps < maximumStepsPerFrame)
                {
                    using (SnakePerformanceMarkers.FemTotal.Auto())
                        body.Step(timestep, targetOnPlane, drive);
                    if (steps == 0)
                    {
                        LastInputToPhysicsMilliseconds = Math.Max(
                            0.0,
                            (Time.realtimeSinceStartupAsDouble - latestInputSampleTime) * 1000.0);
                    }
                    LastSimulatedInputSampleTime = latestInputSampleTime;
                    simulationAccumulator -= timestep;
                    steps++;
                    TotalPhysicsSteps++;
                    DispatchContactReport();
                }
            }
            if (steps == maximumStepsPerFrame)
            {
                CatchUpLimitHits++;
                if (simulationAccumulator >= timestep)
                {
                    float fractionalRemainder = Mathf.Repeat(simulationAccumulator, timestep);
                    DroppedSimulationTime += simulationAccumulator - fractionalRemainder;
                    simulationAccumulator = fractionalRemainder;
                }
            }
            LastPhysicsSteps = steps;
        }

        private void DispatchContactReport()
        {
            FemSnakeBody.BoundaryContactReport report = body.LastBoundaryContact;
            if (report.HeadImpact && report.Sequence != dispatchedImpactSequence)
            {
                dispatchedImpactSequence = report.Sequence;
                HeadBoundaryImpact?.Invoke(report);
            }
            else if (report.HeadSelfImpact && report.Sequence != dispatchedImpactSequence)
            {
                dispatchedImpactSequence = report.Sequence;
                HeadSelfImpact?.Invoke(report);
            }
        }

        [ContextMenu("Grow one FEM section")]
        public void GrowOneSection()
        {
            InitialiseIfNeeded();
            body.Grow();
        }

        public bool TryGrowOneSection()
        {
            InitialiseIfNeeded();
            return body.Grow();
        }

        public void SetSimulationEnabled(bool enabled)
        {
            simulationEnabled = enabled;
            if (!enabled)
            {
                simulationAccumulator = 0f;
                LastPhysicsSteps = 0;
            }
        }

        public void SetDriveEnabled(bool enabled)
        {
            drive = enabled;
        }

        public void SetDebugGrowthInputEnabled(bool enabled)
        {
            allowDebugGrowthInput = enabled;
        }

        public void ConfigureArenaBounds(
            Vector2 minimum,
            Vector2 maximum,
            float bodyMargin = 0f,
            float restitution = 0.08f,
            float tangentialDamping = 0.92f,
            float impactSpeed = 1.2f)
        {
            InitialiseIfNeeded();
            body.ConfigureArenaBounds(
                minimum,
                maximum,
                bodyMargin,
                restitution,
                tangentialDamping,
                impactSpeed);
            arenaMinimum = minimum;
            arenaMaximum = maximum;
            arenaBodyMargin = bodyMargin;
            arenaRestitution = restitution;
            arenaTangentialDamping = tangentialDamping;
            headImpactSpeed = impactSpeed;
            configureArenaBounds = true;
        }

        public void ClearArenaBounds()
        {
            InitialiseIfNeeded();
            body.ClearArenaBounds();
            configureArenaBounds = false;
        }

        /// <summary>
        /// Resets the FEM body in place and keeps its visual skin references
        /// valid. The no-argument overload returns to the initial scene pose.
        /// </summary>
        public void ResetSimulation()
        {
            ResetSimulation(initialOrigin, initialDirection);
        }

        public void ResetSimulation(Vector2 origin, Vector2 direction)
        {
            InitialiseIfNeeded();
            Vector2 safeDirection = direction.sqrMagnitude > 1e-8f ? direction.normalized : initialDirection;
            body.Reset(origin, safeDirection);
            simulationAccumulator = 0f;
            LastPhysicsSteps = 0;
            targetOnPlane = origin + safeDirection * 4f;
            dispatchedImpactSequence = body.LastBoundaryContact.Sequence;
            simulationEnabled = true;
        }

        public void SetExplicitTarget(Transform target)
        {
            explicitTarget = target;
        }

        /// <summary>
        /// Assigns the camera used to project the mouse target onto the sand plane.
        /// The production scene builder uses this explicit reference so the gameplay
        /// input does not depend on a Camera.main tag or scene load order.
        /// </summary>
        public void SetInputCamera(Camera camera)
        {
            inputCamera = camera;
        }

        public void SetSandPlaneY(float height)
        {
            sandPlaneY = height;
        }

        public void SetTargetOnPlane(Vector2 target)
        {
            explicitTarget = null;
            allowMouseTarget = false;
            targetOnPlane = target;
        }

        public void Simulate(float dt, Vector2 target, bool powered)
        {
            InitialiseIfNeeded();
            targetOnPlane = target;
            body.Step(dt, target, powered);
        }

        private void InitialiseIfNeeded()
        {
            if (body != null)
                return;
            if (applyPythonDynamicsProfile)
                settings.ApplyPythonDynamicsProfile();
            settings.Validate();
            ApplyFixedTimestep();
            Vector3 forward3 = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            Vector2 forward = new Vector2(forward3.x, forward3.z);
            if (forward.sqrMagnitude < 1e-8f)
                forward = Vector2.right;
            Vector2 origin = new Vector2(transform.position.x, transform.position.z);
            initialOrigin = origin;
            initialDirection = forward.normalized;
            body = new FemSnakeBody(settings, origin, initialDirection);
            if (configureArenaBounds)
            {
                body.ConfigureArenaBounds(
                    arenaMinimum,
                    arenaMaximum,
                    arenaBodyMargin,
                    arenaRestitution,
                    arenaTangentialDamping,
                    headImpactSpeed);
            }
            dispatchedImpactSequence = body.LastBoundaryContact.Sequence;
            targetOnPlane = origin + forward.normalized * 4f;
        }

        private void ApplyFixedTimestep()
        {
            if (settings == null || !settings.enforceFixedTimestep)
                return;
            float timestep = Mathf.Max(1e-5f, settings.physicsTimestep);
            if (Mathf.Abs(Time.fixedDeltaTime - timestep) > 1e-7f)
                Time.fixedDeltaTime = timestep;
        }

        private void UpdateTarget()
        {
            if (explicitTarget != null)
            {
                Vector3 position = explicitTarget.position;
                targetOnPlane = new Vector2(position.x, position.z);
                return;
            }

            if (!allowMouseTarget || Mouse.current == null)
                return;
            Camera cameraToUse = inputCamera != null ? inputCamera : Camera.main;
            if (cameraToUse == null)
                return;

            Ray ray = cameraToUse.ScreenPointToRay(Mouse.current.position.ReadValue());
            Plane plane = new Plane(Vector3.up, new Vector3(0f, sandPlaneY, 0f));
            if (!plane.Raycast(ray, out float distance))
                return;
            Vector3 point = ray.GetPoint(distance);
            targetOnPlane = new Vector2(point.x, point.z);
        }

        private void OnDrawGizmosSelected()
        {
            if (body == null)
                return;
            Gizmos.color = new Color(0.20f, 1f, 0.15f, 0.65f);
            for (int section = 0; section < body.SectionCount - 1; section++)
            {
                for (int across = 0; across < FemSnakeBody.NodesPerSection; across++)
                {
                    DrawSimulationLine(
                        body.GetNodePosition(section, across),
                        body.GetNodePosition(section + 1, across));
                }
                DrawSimulationLine(body.GetNodePosition(section, 0), body.GetNodePosition(section, 2));
            }
            int tail = body.SectionCount - 1;
            DrawSimulationLine(body.GetNodePosition(tail, 0), body.GetNodePosition(tail, 2));
        }

        private void DrawSimulationLine(Vector2 first, Vector2 second)
        {
            Gizmos.DrawLine(
                new Vector3(first.x, sandPlaneY + 0.02f, first.y),
                new Vector3(second.x, sandPlaneY + 0.02f, second.y));
        }
    }
}
