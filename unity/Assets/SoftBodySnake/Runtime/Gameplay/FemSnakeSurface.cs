using SoftBodySnake.Physics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Smooth runtime tube generated from the FEM centreline.  Topology follows
    /// biological growth, so the rendered body is never a scaled fixed model.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    [DefaultExecutionOrder(50)]
    public sealed class FemSnakeSurface : MonoBehaviour
    {
        private struct Ring
        {
            public Vector3 center;
            public Vector3 axis;
            public Vector3 axialDirection;
            public float radius;
            public float radialNormal;
            public float axialNormal;
            public float u;
        }

        [SerializeField] private FemSnakeController controller;
        [Range(1, 8)] [SerializeField] private int ringsPerFemSegment = 3;
        [Range(8, 48)] [SerializeField] private int radialSegments = 24;
        [Range(2, 10)] [SerializeField] private int capSegments = 6;
        [SerializeField] private float surfaceClearance = 0.008f;

        private Mesh mesh;
        private Vector2[] femCenters;
        private Vector3[] bodySamples;
        private Ring[] rings;
        private Vector3[] vertices;
        private Vector3[] normals;
        private Vector2[] uv;
        private int[] triangles;
        private int cachedSections = -1;
        private int cachedRadialSegments = -1;
        private int cachedRingsPerSegment = -1;
        private int cachedCapSegments = -1;
        private int lastSurfaceRevision = int.MinValue;

        public int SurfaceRevision => lastSurfaceRevision;

        public Vector3 HeadPosition { get; private set; }
        public Vector3 HeadForward { get; private set; }
        public float Radius { get; private set; }
        public Mesh RuntimeMesh
        {
            get
            {
                EnsureMesh();
                return mesh;
            }
        }

        private void Awake()
        {
            EnsureMesh();
        }

        private void OnEnable()
        {
            EnsureMesh();
        }

        private void LateUpdate()
        {
            if (controller == null)
                controller = GetComponentInParent<FemSnakeController>();
            if (controller == null || controller.Body == null)
                return;
            if (lastSurfaceRevision == controller.Body.SimulationRevision)
                return;
            UpdateSurface(controller.Body, controller.SandPlaneY);
        }

        public void SetController(FemSnakeController owner)
        {
            controller = owner;
        }

        public void UpdateSurface(FemSnakeBody body, float sandPlaneY)
        {
            EnsureMesh();
            EnsureTopology(body.SectionCount);
            body.CopySectionCenters(femCenters);
            Radius = body.CurrentRadius;
            float centerY = sandPlaneY + Radius + surfaceClearance;

            int bodySampleCount = bodySamples.Length;
            float maximumMaterial = body.SectionCount - 1f;
            for (int sample = 0; sample < bodySampleCount; sample++)
            {
                float material = maximumMaterial * sample / Mathf.Max(1f, bodySampleCount - 1f);
                int segment = Mathf.Min(body.SectionCount - 2, Mathf.FloorToInt(material));
                float t = Mathf.Clamp01(material - segment);
                Vector2 p0 = femCenters[Mathf.Max(0, segment - 1)];
                Vector2 p1 = femCenters[segment];
                Vector2 p2 = femCenters[segment + 1];
                Vector2 p3 = femCenters[Mathf.Min(body.SectionCount - 1, segment + 2)];
                Vector2 point = CatmullRom(p0, p1, p2, p3, t);
                bodySamples[sample] = new Vector3(point.x, centerY, point.y);
            }

            FillRings();
            FillVerticesAndNormals();
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uv;
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            HeadPosition = rings[capSegments - 1].center;
            HeadForward = rings[0].axialDirection;
            lastSurfaceRevision = body.SimulationRevision;
        }

        private void FillRings()
        {
            int ring = 0;
            Vector3 headAxis = HorizontalDirection(bodySamples[1] - bodySamples[0], Vector3.left);
            Vector3 headOutward = -headAxis;

            for (int cap = 1; cap <= capSegments; cap++)
            {
                float theta = cap / (float)capSegments * Mathf.PI * 0.5f;
                rings[ring++] = new Ring
                {
                    center = bodySamples[0] + headOutward * (Radius * Mathf.Cos(theta)),
                    axis = headAxis,
                    axialDirection = headOutward,
                    radius = Radius * Mathf.Sin(theta),
                    radialNormal = Mathf.Sin(theta),
                    axialNormal = Mathf.Cos(theta),
                    u = cap / (float)(rings.Length + 1)
                };
            }

            for (int sample = 1; sample < bodySamples.Length; sample++)
            {
                Vector3 before = bodySamples[Mathf.Max(0, sample - 1)];
                Vector3 after = bodySamples[Mathf.Min(bodySamples.Length - 1, sample + 1)];
                Vector3 axis = HorizontalDirection(after - before, headAxis);
                rings[ring++] = new Ring
                {
                    center = bodySamples[sample],
                    axis = axis,
                    axialDirection = Vector3.zero,
                    radius = Radius,
                    radialNormal = 1f,
                    axialNormal = 0f,
                    u = ring / (float)(rings.Length + 1)
                };
            }

            Vector3 tailAxis = HorizontalDirection(
                bodySamples[bodySamples.Length - 1] - bodySamples[bodySamples.Length - 2],
                headAxis);
            Vector3 tailOutward = tailAxis;
            for (int cap = capSegments - 1; cap >= 1; cap--)
            {
                float theta = cap / (float)capSegments * Mathf.PI * 0.5f;
                rings[ring++] = new Ring
                {
                    center = bodySamples[bodySamples.Length - 1] +
                             tailOutward * (Radius * Mathf.Cos(theta)),
                    axis = tailAxis,
                    axialDirection = tailOutward,
                    radius = Radius * Mathf.Sin(theta),
                    radialNormal = Mathf.Sin(theta),
                    axialNormal = Mathf.Cos(theta),
                    u = ring / (float)(rings.Length + 1)
                };
            }
        }

        private void FillVerticesAndNormals()
        {
            Vector3 headTipWorld = bodySamples[0] + rings[0].axialDirection * Radius;
            vertices[0] = transform.InverseTransformPoint(headTipWorld);
            normals[0] = transform.InverseTransformDirection(rings[0].axialDirection).normalized;
            uv[0] = new Vector2(0f, 0.5f);

            for (int ringIndex = 0; ringIndex < rings.Length; ringIndex++)
            {
                Ring ring = rings[ringIndex];
                Vector3 side = Vector3.Cross(Vector3.up, ring.axis).normalized;
                int firstVertex = 1 + ringIndex * radialSegments;
                for (int radial = 0; radial < radialSegments; radial++)
                {
                    float v = radial / (float)radialSegments;
                    float angle = v * Mathf.PI * 2f;
                    Vector3 radialDirection = side * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle);
                    Vector3 worldPosition = ring.center + radialDirection * ring.radius;
                    Vector3 worldNormal = (
                        radialDirection * ring.radialNormal +
                        ring.axialDirection * ring.axialNormal).normalized;
                    int vertex = firstVertex + radial;
                    vertices[vertex] = transform.InverseTransformPoint(worldPosition);
                    normals[vertex] = transform.InverseTransformDirection(worldNormal).normalized;
                    uv[vertex] = new Vector2(ring.u, v);
                }
            }

            int tailTip = vertices.Length - 1;
            Ring lastRing = rings[rings.Length - 1];
            Vector3 tailTipWorld = bodySamples[bodySamples.Length - 1] + lastRing.axialDirection * Radius;
            vertices[tailTip] = transform.InverseTransformPoint(tailTipWorld);
            normals[tailTip] = transform.InverseTransformDirection(lastRing.axialDirection).normalized;
            uv[tailTip] = new Vector2(1f, 0.5f);
        }

        private void EnsureTopology(int sections)
        {
            if (sections == cachedSections && radialSegments == cachedRadialSegments &&
                ringsPerFemSegment == cachedRingsPerSegment && capSegments == cachedCapSegments)
                return;

            cachedSections = sections;
            cachedRadialSegments = radialSegments;
            cachedRingsPerSegment = ringsPerFemSegment;
            cachedCapSegments = capSegments;

            int bodySampleCount = (sections - 1) * ringsPerFemSegment + 1;
            int ringCount = capSegments + (bodySampleCount - 1) + (capSegments - 1);
            femCenters = new Vector2[sections];
            bodySamples = new Vector3[bodySampleCount];
            rings = new Ring[ringCount];
            vertices = new Vector3[2 + ringCount * radialSegments];
            normals = new Vector3[vertices.Length];
            uv = new Vector2[vertices.Length];

            int headTriangles = radialSegments;
            int stripTriangles = (ringCount - 1) * radialSegments * 2;
            int tailTriangles = radialSegments;
            triangles = new int[(headTriangles + stripTriangles + tailTriangles) * 3];
            int triangle = 0;
            int firstRing = 1;
            for (int radial = 0; radial < radialSegments; radial++)
            {
                int next = (radial + 1) % radialSegments;
                triangles[triangle++] = 0;
                triangles[triangle++] = firstRing + radial;
                triangles[triangle++] = firstRing + next;
            }

            for (int ring = 0; ring < ringCount - 1; ring++)
            {
                int current = 1 + ring * radialSegments;
                int nextRing = current + radialSegments;
                for (int radial = 0; radial < radialSegments; radial++)
                {
                    int next = (radial + 1) % radialSegments;
                    triangles[triangle++] = current + radial;
                    triangles[triangle++] = current + next;
                    triangles[triangle++] = nextRing + radial;
                    triangles[triangle++] = current + next;
                    triangles[triangle++] = nextRing + next;
                    triangles[triangle++] = nextRing + radial;
                }
            }

            int tailTip = vertices.Length - 1;
            int lastRing = 1 + (ringCount - 1) * radialSegments;
            for (int radial = 0; radial < radialSegments; radial++)
            {
                int next = (radial + 1) % radialSegments;
                triangles[triangle++] = tailTip;
                triangles[triangle++] = lastRing + next;
                triangles[triangle++] = lastRing + radial;
            }

            mesh.Clear();
            mesh.indexFormat = vertices.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uv;
            mesh.triangles = triangles;
            mesh.MarkDynamic();
        }

        private void EnsureMesh()
        {
            if (mesh != null)
                return;
            mesh = new Mesh { name = "Runtime FEM Snake Surface" };
            mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = mesh;
        }

        private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t +
                           (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                           (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private static Vector3 HorizontalDirection(Vector3 value, Vector3 fallback)
        {
            value.y = 0f;
            if (value.sqrMagnitude < 1e-10f)
                return fallback.normalized;
            return value.normalized;
        }
    }
}
