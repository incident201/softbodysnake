using System;
using SoftBodySnake.Physics;
using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Deforms the approved dense Blender runtime mesh along the FEM centreline.
    /// The authored caps, flattening, UVs and eye meshes are retained.  Growth is
    /// inserted into the cylindrical middle zone while the head and tail zones
    /// keep a radius-relative physical length.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class FemSnakeArtSkin : MonoBehaviour
    {
        [SerializeField] private FemSnakeController controller;
        [SerializeField] private Mesh sourceMesh;
        [SerializeField] private MeshFilter coreFilter;
        [SerializeField] private MeshFilter shellFilter;
        [SerializeField] private Transform[] anchoredParts = Array.Empty<Transform>();
        [SerializeField, HideInInspector] private Vector3[] anchorSourcePositions = Array.Empty<Vector3>();
        [SerializeField, HideInInspector] private Quaternion[] anchorSourceRotations = Array.Empty<Quaternion>();
        [SerializeField, HideInInspector] private Vector3[] anchorSourceScales = Array.Empty<Vector3>();

        [Range(0.02f, 0.25f)] [SerializeField] private float fixedHeadZone = 0.10f;
        [Range(0.02f, 0.25f)] [SerializeField] private float fixedTailZone = 0.10f;
        [SerializeField] private float surfaceClearance = 0.012f;
        [Range(0f, 0.04f)] [SerializeField] private float shellInflationByRadius = 0.012f;

        private Mesh coreMesh;
        private Mesh shellMesh;
        private Vector3[] sourceVertices;
        private Vector3[] sourceNormals;
        private Vector4[] sourceTangents;
        private Vector3[] coreVertices;
        private Vector3[] coreNormals;
        private Vector4[] coreTangents;
        private Vector3[] shellVertices;
        private Vector3[] shellNormals;
        private Vector4[] shellTangents;
        private Vector2[] sectionCenters;
        private float[] sectionRadii;
        private Vector3[] pathPoints;
        private float[] pathRadii;
        private float[] cumulativeLengths;
        private float templateLength;
        private float templateRadius;
        private float templateWorldRadius;
        private float templateMinUp;
        private float templateMinX;
        private bool initialised;

        public Mesh RuntimeCoreMesh => coreMesh;
        public Mesh RuntimeShellMesh => shellMesh;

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
            UpdateSkinNow();
        }

        private void OnDestroy()
        {
            DestroyRuntimeMesh(coreMesh);
            DestroyRuntimeMesh(shellMesh);
        }

        public void Configure(
            FemSnakeController owner,
            MeshFilter approvedBody,
            MeshFilter approvedShell,
            Transform[] faceParts)
        {
            controller = owner;
            coreFilter = approvedBody;
            shellFilter = approvedShell;
            sourceMesh = approvedBody != null ? approvedBody.sharedMesh : null;
            anchoredParts = faceParts ?? Array.Empty<Transform>();
            CaptureAnchorSourceData();
            initialised = false;
            InitialiseIfNeeded();
        }

        public void UpdateSkinNow()
        {
            InitialiseIfNeeded();
            if (!initialised || controller == null || controller.Body == null)
                return;

            BuildPath(controller.Body, controller.SandPlaneY);
            DeformBody();
            UpdateAnchoredParts();
        }

        private void InitialiseIfNeeded()
        {
            if (initialised || sourceMesh == null || coreFilter == null)
                return;

            sourceVertices = sourceMesh.vertices;
            sourceNormals = sourceMesh.normals;
            sourceTangents = sourceMesh.tangents;
            if (sourceVertices == null || sourceVertices.Length == 0)
                throw new InvalidOperationException("The approved Blender snake mesh has no readable vertices.");

            Bounds bounds = sourceMesh.bounds;
            templateMinX = bounds.min.x;
            templateLength = Mathf.Max(1e-5f, bounds.size.x);
            // The FBX keeps Blender's semantic mesh axes in local space:
            // X = longitudinal, Y = lateral, Z = up.  The imported child transform
            // performs the Blender-to-Unity axis conversion afterwards.
            templateRadius = Mathf.Max(1e-5f, bounds.extents.y);
            templateWorldRadius = Mathf.Max(
                1e-5f,
                coreFilter.transform.TransformVector(Vector3.up * templateRadius).magnitude);
            templateMinUp = bounds.min.z;

            coreMesh = Instantiate(sourceMesh);
            coreMesh.name = "Snake_Runtime_Approved_Art_Core";
            coreMesh.MarkDynamic();
            shellMesh = Instantiate(sourceMesh);
            shellMesh.name = "Snake_Runtime_Approved_Art_Shell";
            shellMesh.MarkDynamic();

            Vector2[] opticalUv = sourceMesh.uv2;
            if (opticalUv != null && opticalUv.Length == sourceVertices.Length)
            {
                coreMesh.uv = opticalUv;
                shellMesh.uv = opticalUv;
            }

            coreVertices = new Vector3[sourceVertices.Length];
            coreNormals = new Vector3[sourceVertices.Length];
            shellVertices = new Vector3[sourceVertices.Length];
            shellNormals = new Vector3[sourceVertices.Length];
            coreTangents = new Vector4[sourceVertices.Length];
            shellTangents = new Vector4[sourceVertices.Length];
            coreFilter.sharedMesh = coreMesh;
            if (shellFilter != null)
                shellFilter.sharedMesh = shellMesh;

            if (anchorSourcePositions == null || anchorSourcePositions.Length != anchoredParts.Length)
                CaptureAnchorSourceData();
            initialised = true;
        }

        private void CaptureAnchorSourceData()
        {
            if (coreFilter == null || anchoredParts == null)
                return;
            anchorSourcePositions = new Vector3[anchoredParts.Length];
            anchorSourceRotations = new Quaternion[anchoredParts.Length];
            anchorSourceScales = new Vector3[anchoredParts.Length];
            for (int i = 0; i < anchoredParts.Length; i++)
            {
                Transform part = anchoredParts[i];
                if (part == null)
                    continue;
                anchorSourcePositions[i] = coreFilter.transform.InverseTransformPoint(part.position);
                anchorSourceRotations[i] = Quaternion.Inverse(coreFilter.transform.rotation) * part.rotation;
                anchorSourceScales[i] = part.localScale;
            }
        }

        private void BuildPath(FemSnakeBody body, float sandPlaneY)
        {
            int sections = body.SectionCount;
            if (sectionCenters == null || sectionCenters.Length != sections)
            {
                sectionCenters = new Vector2[sections];
                sectionRadii = new float[sections];
                pathPoints = new Vector3[sections + 2];
                pathRadii = new float[sections + 2];
                cumulativeLengths = new float[sections + 2];
            }

            body.CopySectionCenters(sectionCenters);
            body.CopySectionRadii(sectionRadii);
            Vector2 headToTail = Normalise(sectionCenters[1] - sectionCenters[0], Vector2.left);
            Vector2 tailDirection = Normalise(
                sectionCenters[sections - 1] - sectionCenters[sections - 2],
                headToTail);
            Vector2 headTip = sectionCenters[0] - headToTail * sectionRadii[0];
            Vector2 tailTip = sectionCenters[sections - 1] + tailDirection * sectionRadii[sections - 1];

            pathPoints[0] = ToWorld(headTip, sandPlaneY);
            pathRadii[0] = sectionRadii[0];
            for (int section = 0; section < sections; section++)
            {
                pathPoints[section + 1] = ToWorld(sectionCenters[section], sandPlaneY);
                pathRadii[section + 1] = sectionRadii[section];
            }
            pathPoints[pathPoints.Length - 1] = ToWorld(tailTip, sandPlaneY);
            pathRadii[pathRadii.Length - 1] = sectionRadii[sections - 1];

            cumulativeLengths[0] = 0f;
            for (int i = 1; i < pathPoints.Length; i++)
            {
                cumulativeLengths[i] = cumulativeLengths[i - 1] +
                                       Vector3.Distance(pathPoints[i - 1], pathPoints[i]);
            }
        }

        private void DeformBody()
        {
            for (int i = 0; i < sourceVertices.Length; i++)
            {
                Vector3 source = sourceVertices[i];
                float u = Mathf.Clamp01((source.x - templateMinX) / templateLength);
                SampleArtFrame(u, out Vector3 point, out Vector3 tangent, out Vector3 side, out float radius);
                float scale = radius / templateRadius;
                Vector3 world = point + Vector3.up * surfaceClearance +
                                side * (source.y * scale) +
                                Vector3.up * ((source.z - templateMinUp) * scale);

                Vector3 sourceNormal = sourceNormals != null && sourceNormals.Length == sourceVertices.Length
                    ? sourceNormals[i]
                    : Vector3.up;
                Vector3 worldNormal = TransformDirection(sourceNormal, tangent, side).normalized;
                coreVertices[i] = coreFilter.transform.InverseTransformPoint(world);
                coreNormals[i] = coreFilter.transform.InverseTransformDirection(worldNormal).normalized;

                float shellInflation = radius * shellInflationByRadius;
                Vector3 shellWorld = world + worldNormal * shellInflation;
                shellVertices[i] = shellFilter != null
                    ? shellFilter.transform.InverseTransformPoint(shellWorld)
                    : coreVertices[i];
                shellNormals[i] = shellFilter != null
                    ? shellFilter.transform.InverseTransformDirection(worldNormal).normalized
                    : coreNormals[i];

                if (sourceTangents != null && sourceTangents.Length == sourceVertices.Length)
                {
                    Vector4 sourceTangent = sourceTangents[i];
                    Vector3 tangentDirection = TransformDirection(
                        new Vector3(sourceTangent.x, sourceTangent.y, sourceTangent.z),
                        tangent,
                        side).normalized;
                    Vector3 localCoreTangent = coreFilter.transform.InverseTransformDirection(tangentDirection).normalized;
                    coreTangents[i] = new Vector4(
                        localCoreTangent.x,
                        localCoreTangent.y,
                        localCoreTangent.z,
                        sourceTangent.w);
                    Vector3 localShellTangent = shellFilter != null
                        ? shellFilter.transform.InverseTransformDirection(tangentDirection).normalized
                        : localCoreTangent;
                    shellTangents[i] = new Vector4(
                        localShellTangent.x,
                        localShellTangent.y,
                        localShellTangent.z,
                        sourceTangent.w);
                }
            }

            coreMesh.vertices = coreVertices;
            coreMesh.normals = coreNormals;
            if (sourceTangents != null && sourceTangents.Length == sourceVertices.Length)
                coreMesh.tangents = coreTangents;
            coreMesh.RecalculateBounds();

            if (shellFilter != null)
            {
                shellMesh.vertices = shellVertices;
                shellMesh.normals = shellNormals;
                if (sourceTangents != null && sourceTangents.Length == sourceVertices.Length)
                    shellMesh.tangents = shellTangents;
                shellMesh.RecalculateBounds();
            }
        }

        private void UpdateAnchoredParts()
        {
            for (int i = 0; i < anchoredParts.Length; i++)
            {
                Transform part = anchoredParts[i];
                if (part == null)
                    continue;
                Vector3 source = anchorSourcePositions[i];
                float u = Mathf.Clamp01((source.x - templateMinX) / templateLength);
                SampleArtFrame(u, out Vector3 point, out Vector3 tangent, out Vector3 side, out float radius);
                float scale = radius / templateRadius;
                part.position = point + Vector3.up * surfaceClearance +
                                side * (source.y * scale) +
                                Vector3.up * ((source.z - templateMinUp) * scale);
                part.rotation = Quaternion.LookRotation(Vector3.up, side) * anchorSourceRotations[i];
                // FBX imports keep the mesh in centimetre-sized local coordinates and
                // compensate with a 100x child transform.  Vertex deformation works in
                // world space, but multiplying the eye's imported local scale by the raw
                // mesh-space ratio would apply that conversion twice and create gigantic
                // white spheres.  Scale rigid face parts against the authored world radius.
                part.localScale = anchorSourceScales[i] * (radius / templateWorldRadius);
            }
        }

        private void SampleArtFrame(
            float u,
            out Vector3 point,
            out Vector3 tangent,
            out Vector3 side,
            out float radius)
        {
            float distance = MapUToDistance(u);
            int segment = FindPathSegment(distance);
            float start = cumulativeLengths[segment];
            float end = cumulativeLengths[segment + 1];
            float t = end > start + 1e-7f ? Mathf.Clamp01((distance - start) / (end - start)) : 0f;

            Vector3 p1 = pathPoints[segment];
            Vector3 p2 = pathPoints[segment + 1];
            Vector3 chord = p2 - p1;
            float chordLength = Mathf.Max(1e-6f, chord.magnitude);
            Vector3 m1 = segment > 0
                ? SafeDirection(p2 - pathPoints[segment - 1], chord) * chordLength
                : chord;
            Vector3 m2 = segment + 2 < pathPoints.Length
                ? SafeDirection(pathPoints[segment + 2] - p1, chord) * chordLength
                : chord;

            // Cubic Hermite interpolation preserves every FEM section centre while
            // making the art-frame tangent continuous across section boundaries.
            // The physical mesh remains piecewise FEM; only the dense render skin is
            // smoothed, eliminating circumferential highlight seams.
            float t2 = t * t;
            float t3 = t2 * t;
            float h00 = 2f * t3 - 3f * t2 + 1f;
            float h10 = t3 - 2f * t2 + t;
            float h01 = -2f * t3 + 3f * t2;
            float h11 = t3 - t2;
            point = p1 * h00 + m1 * h10 + p2 * h01 + m2 * h11;

            Vector3 derivative = p1 * (6f * t2 - 6f * t) +
                                 m1 * (3f * t2 - 4f * t + 1f) +
                                 p2 * (-6f * t2 + 6f * t) +
                                 m2 * (3f * t2 - 2f * t);
            tangent = Vector3.ProjectOnPlane(derivative, Vector3.up).normalized;
            if (tangent.sqrMagnitude < 1e-8f)
                tangent = Vector3.ProjectOnPlane(chord, Vector3.up).normalized;
            if (tangent.sqrMagnitude < 1e-8f)
                tangent = Vector3.left;
            side = Vector3.Cross(Vector3.up, tangent).normalized;
            radius = Mathf.Lerp(pathRadii[segment], pathRadii[segment + 1], t);
        }

        private static Vector3 SafeDirection(Vector3 value, Vector3 fallback)
        {
            if (value.sqrMagnitude > 1e-10f)
                return value.normalized;
            if (fallback.sqrMagnitude > 1e-10f)
                return fallback.normalized;
            return Vector3.left;
        }

        private float MapUToDistance(float u)
        {
            float total = cumulativeLengths[cumulativeLengths.Length - 1];
            float headLength = templateLength * fixedHeadZone * pathRadii[0] / templateRadius;
            float tailLength = templateLength * fixedTailZone * pathRadii[pathRadii.Length - 1] / templateRadius;
            float capSum = headLength + tailLength;
            if (capSum > total * 0.90f && capSum > 1e-6f)
            {
                float scale = total * 0.90f / capSum;
                headLength *= scale;
                tailLength *= scale;
            }

            float tailStartUv = 1f - fixedTailZone;
            if (u <= fixedHeadZone)
                return headLength * (u / Mathf.Max(1e-6f, fixedHeadZone));
            if (u >= tailStartUv)
            {
                float t = (u - tailStartUv) / Mathf.Max(1e-6f, fixedTailZone);
                return total - tailLength + tailLength * t;
            }

            float middleT = (u - fixedHeadZone) /
                            Mathf.Max(1e-6f, tailStartUv - fixedHeadZone);
            return headLength + (total - headLength - tailLength) * middleT;
        }

        private int FindPathSegment(float distance)
        {
            int low = 0;
            int high = cumulativeLengths.Length - 2;
            while (low < high)
            {
                int middle = (low + high) >> 1;
                if (cumulativeLengths[middle + 1] < distance)
                    low = middle + 1;
                else
                    high = middle;
            }
            return low;
        }

        private static Vector3 TransformDirection(
            Vector3 source,
            Vector3 tangent,
            Vector3 side)
        {
            return tangent * source.x + side * source.y + Vector3.up * source.z;
        }

        private static Vector3 ToWorld(Vector2 point, float y)
        {
            return new Vector3(point.x, y, point.y);
        }

        private static Vector2 Normalise(Vector2 value, Vector2 fallback)
        {
            return value.sqrMagnitude > 1e-12f ? value.normalized : fallback.normalized;
        }

        private static void DestroyRuntimeMesh(Mesh mesh)
        {
            if (mesh == null)
                return;
            if (Application.isPlaying)
                Destroy(mesh);
            else
                DestroyImmediate(mesh);
        }
    }
}
