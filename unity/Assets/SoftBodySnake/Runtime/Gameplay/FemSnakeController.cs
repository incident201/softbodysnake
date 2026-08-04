using SoftBodySnake.Physics;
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

        private FemSnakeBody body;
        private Vector2 targetOnPlane;

        public FemSnakeBody Body => body;
        public FemSnakeSettings Settings => settings;
        public Vector2 TargetOnPlane => targetOnPlane;
        public float SandPlaneY => sandPlaneY;

        private void Awake()
        {
            InitialiseIfNeeded();
        }

        private void OnEnable()
        {
            InitialiseIfNeeded();
        }

        private void Update()
        {
            if (body == null)
                return;

            UpdateTarget();
            if (Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame)
                body.Grow();
        }

        private void FixedUpdate()
        {
            if (body == null)
                return;
            body.Step(Time.fixedDeltaTime, targetOnPlane, drive);
        }

        [ContextMenu("Grow one FEM section")]
        public void GrowOneSection()
        {
            InitialiseIfNeeded();
            body.Grow();
        }

        public void SetExplicitTarget(Transform target)
        {
            explicitTarget = target;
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
            settings.Validate();
            Vector3 forward3 = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            Vector2 forward = new Vector2(forward3.x, forward3.z);
            if (forward.sqrMagnitude < 1e-8f)
                forward = Vector2.right;
            Vector2 origin = new Vector2(transform.position.x, transform.position.z);
            body = new FemSnakeBody(settings, origin, forward.normalized);
            targetOnPlane = origin + forward.normalized * 4f;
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
