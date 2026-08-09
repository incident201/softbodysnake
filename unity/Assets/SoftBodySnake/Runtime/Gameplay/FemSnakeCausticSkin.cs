using SoftBodySnake.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Keeps the approved soft green caustic projection attached to the current
    /// FEM silhouette.  The projection is deliberately a thin sand-level ribbon:
    /// the body still casts the real HDRP shadow, while this layer only supplies
    /// the restrained transmitted-light colour visible in the static lookdev.
    /// </summary>
    [DefaultExecutionOrder(70)]
    public sealed class FemSnakeCausticSkin : MonoBehaviour
    {
        [SerializeField] private FemSnakeController controller;
        [SerializeField] private MeshFilter meshFilter;
        [SerializeField, Range(0.8f, 2.2f)] private float radiusWidth = 1.48f;
        [SerializeField, Range(0.002f, 0.05f)] private float sandClearance = 0.018f;

        private Mesh mesh;
        private Vector3[] path;
        private float[] radii;
        private Vector3[] vertices;
        private Vector3[] normals;
        private Vector2[] uv;
        private int[] triangles;
        private bool topologyDirty;
        private int lastSkinRevision = int.MinValue;

        private void Awake()
        {
            InitialiseIfNeeded();
        }

        private void OnEnable()
        {
            InitialiseIfNeeded();
        }

        private void LateUpdate()
        {
            UpdateCausticsNow();
        }

        private void OnDestroy()
        {
            if (mesh == null)
                return;
            if (Application.isPlaying)
                Destroy(mesh);
            else
                DestroyImmediate(mesh);
        }

        public void Configure(FemSnakeController owner, MeshFilter target)
        {
            controller = owner;
            meshFilter = target;
            lastSkinRevision = int.MinValue;
            InitialiseIfNeeded();
            UpdateCausticsNow();
        }

        public void UpdateCausticsNow()
        {
            InitialiseIfNeeded();
            FemSnakeBody body = controller != null ? controller.Body : null;
            if (body == null || mesh == null)
                return;
            if (lastSkinRevision == body.SimulationRevision)
                return;

            int sectionCount = body.SectionCount;
            int sampleCount = sectionCount + 2;
            EnsureBuffers(sampleCount);

            Vector2 head = body.GetSectionCenter(0);
            Vector2 next = body.GetSectionCenter(1);
            Vector2 headToTail = Normalise(next - head, Vector2.right);
            Vector2 tail = body.GetSectionCenter(sectionCount - 1);
            Vector2 beforeTail = body.GetSectionCenter(sectionCount - 2);
            Vector2 tailDirection = Normalise(tail - beforeTail, headToTail);

            float sandY = controller.SandPlaneY + sandClearance;
            path[0] = ToLocal(head - headToTail * body.GetVisualSectionRadius(0), sandY);
            radii[0] = body.GetVisualSectionRadius(0);
            for (int section = 0; section < sectionCount; section++)
            {
                path[section + 1] = ToLocal(body.GetSectionCenter(section), sandY);
                radii[section + 1] = body.GetVisualSectionRadius(section);
            }
            path[sampleCount - 1] = ToLocal(
                tail + tailDirection * body.GetVisualSectionRadius(sectionCount - 1), sandY);
            radii[sampleCount - 1] = body.GetVisualSectionRadius(sectionCount - 1);

            for (int sample = 0; sample < sampleCount; sample++)
            {
                int before = Mathf.Max(0, sample - 1);
                int after = Mathf.Min(sampleCount - 1, sample + 1);
                Vector3 tangent = path[after] - path[before];
                tangent.y = 0f;
                if (tangent.sqrMagnitude < 1e-8f)
                    tangent = Vector3.right;
                tangent.Normalize();
                Vector3 side = Vector3.Cross(Vector3.up, tangent).normalized;

                float u = sample / (float)(sampleCount - 1);
                float endFade = Mathf.Clamp01(Mathf.Min(u, 1f - u) / 0.065f);
                float halfWidth = radii[sample] * radiusWidth * Mathf.Sqrt(endFade);
                int vertex = sample * 2;
                vertices[vertex] = path[sample] - side * halfWidth;
                vertices[vertex + 1] = path[sample] + side * halfWidth;
                normals[vertex] = normals[vertex + 1] = Vector3.up;
                uv[vertex] = new Vector2(u * 3.5f, 0f);
                uv[vertex + 1] = new Vector2(u * 3.5f, 1f);
            }

            if (topologyDirty)
            {
                mesh.Clear(false);
                mesh.vertices = vertices;
                mesh.normals = normals;
                mesh.uv = uv;
                mesh.triangles = triangles;
                topologyDirty = false;
            }
            else
            {
                // Topology, UVs and upward normals only change when growth adds
                // a section. Upload positions alone during ordinary frames.
                mesh.vertices = vertices;
            }
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            lastSkinRevision = body.SimulationRevision;
        }

        private void InitialiseIfNeeded()
        {
            if (mesh != null || meshFilter == null)
                return;
            mesh = new Mesh { name = "Snake_Runtime_FEM_Caustic" };
            mesh.MarkDynamic();
            meshFilter.sharedMesh = mesh;
        }

        private void EnsureBuffers(int sampleCount)
        {
            if (path != null && path.Length == sampleCount)
                return;

            path = new Vector3[sampleCount];
            radii = new float[sampleCount];
            vertices = new Vector3[sampleCount * 2];
            normals = new Vector3[sampleCount * 2];
            uv = new Vector2[sampleCount * 2];
            triangles = new int[(sampleCount - 1) * 6];
            topologyDirty = true;
            for (int sample = 0; sample < sampleCount - 1; sample++)
            {
                int triangle = sample * 6;
                int vertex = sample * 2;
                triangles[triangle] = vertex;
                triangles[triangle + 1] = vertex + 1;
                triangles[triangle + 2] = vertex + 2;
                triangles[triangle + 3] = vertex + 1;
                triangles[triangle + 4] = vertex + 3;
                triangles[triangle + 5] = vertex + 2;
            }
        }

        private Vector3 ToLocal(Vector2 point, float y)
        {
            return transform.InverseTransformPoint(new Vector3(point.x, y, point.y));
        }

        private static Vector2 Normalise(Vector2 value, Vector2 fallback)
        {
            return value.sqrMagnitude > 1e-8f ? value.normalized : fallback;
        }
    }
}
