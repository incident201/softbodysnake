using SoftBodySnake.Physics;
using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Accumulates the snake contact into the sand height field and its PBR maps.
    /// The trail is a single deformed surface, so crossings and repeated passes
    /// merge without overlapping ribbons, z fighting, or ever-deeper geometry.
    /// </summary>
    [DefaultExecutionOrder(80)]
    public sealed class SnakeTrailField : MonoBehaviour
    {
        private const string SandObjectName = "Sand - physical macro relief and trail";

        [Header("Bindings")]
        [SerializeField] private FemSnakeController controller;
        [SerializeField] private MeshFilter sandFilter;
        [SerializeField] private MeshRenderer sandRenderer;
        [SerializeField] private MeshCollider sandCollider;

        [Header("Contact sampling")]
        [SerializeField, Min(0.025f)] private float sampleSpacing = 0.065f;
        [SerializeField, Range(0.65f, 1.20f)] private float grooveRadiusScale = 0.92f;
        [SerializeField, Range(1.0f, 1.6f)] private float shoulderRadiusScale = 1.17f;
        [SerializeField, Range(0.12f, 0.45f)] private float shoulderSoftness = 0.28f;

        [Header("Sand displacement")]
        [SerializeField, Range(0.015f, 0.18f)] private float grooveDepth = 0.105f;
        [SerializeField, Range(0.005f, 0.09f)] private float shoulderHeight = 0.060f;
        [SerializeField, Range(0f, 0.25f)] private float brokenEdgeAmount = 0.13f;

        [Header("Compaction appearance")]
        [SerializeField, Range(0f, 0.25f)] private float compactedDarkening = 0.105f;
        [SerializeField, Range(0f, 0.18f)] private float shoulderBrightening = 0.050f;
        [SerializeField, Range(0f, 0.25f)] private float compactedSmoothness = 0.105f;
        [SerializeField, Range(2f, 30f)] private float maximumSurfaceUpdatesPerSecond = 15f;

        private Mesh runtimeSandMesh;
        private Material runtimeSandMaterial;
        private Texture2D runtimeAlbedo;
        private Texture2D runtimeMask;

        private Vector3[] baseVertices;
        private Vector3[] displacedVertices;
        private float[] vertexCompaction;
        private float[] vertexShoulder;
        private float[] vertexEdgeNoise;

        private Color32[] baseAlbedoPixels;
        private Color32[] albedoPixels;
        private Color32[] baseMaskPixels;
        private Color32[] maskPixels;
        private float[] textureCompaction;
        private float[] textureShoulder;
        private float[] textureLocalX;
        private float[] textureLocalZ;
        private float[] textureEdgeNoise;
        private float[] textureGranularNoise;
        private byte[] textureNoiseReady;
        private int textureWidth;
        private int textureHeight;
        private int dirtyTextureMinX;
        private int dirtyTextureMinY;
        private int dirtyTextureMaxX = -1;
        private int dirtyTextureMaxY = -1;
        private Color32[] albedoUploadBlock;
        private Color32[] maskUploadBlock;
        private Bounds sandBounds;
        private int meshColumns;
        private int meshRows;

        private Vector2[] previousSectionPositions;
        private float[] previousSectionRadii;
        private bool seeded;
        private bool meshDirty;
        private bool textureDirty;
        private float nextSurfaceUpdate;
        private int runtimeStampCount;
        private int lastRecordedRevision = int.MinValue;
#if UNITY_EDITOR
        private bool editorValidationMode;
#endif

        public bool HasSandSurfaceBinding =>
            sandFilter != null && sandRenderer != null && sandCollider != null;

        public bool UsesLegacyOverlayStrips =>
            transform.Find("Snake compacted sand trail") != null ||
            transform.Find("Snake raised sand trail rim") != null;

        public int RuntimeStampCount => runtimeStampCount;

#if UNITY_EDITOR
        public bool InitialiseForEditorValidation()
        {
            editorValidationMode = true;
            BindSceneReferences();
            return InitialiseRuntimeSurface();
        }

        public void StampForEditorValidation(Vector2 worldPoint, float worldRadius)
        {
            if (InitialiseForEditorValidation())
                TryStampWorld(worldPoint, worldRadius, true);
        }

        public void FlushForEditorValidation()
        {
            FlushSurfaceIfDue(true);
        }

        public float ContactCoverageForEditorValidation(Vector2 worldPoint, float worldRadius)
        {
            if (runtimeSandMesh == null || sandFilter == null)
                return 0f;
            Vector3 local3 = sandFilter.transform.InverseTransformPoint(
                new Vector3(worldPoint.x, 0f, worldPoint.y));
            Vector3 scale = sandFilter.transform.lossyScale;
            float horizontalScale = Mathf.Max(0.0001f, Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z)));
            return MinimumContactCoverage(
                new Vector2(local3.x, local3.z),
                Mathf.Max(0.03f, worldRadius / horizontalScale));
        }
#endif

        private void Awake()
        {
            BindSceneReferences();
            InitialiseRuntimeSurface();
        }

        private void OnEnable()
        {
            BindSceneReferences();
            if (Application.isPlaying)
                InitialiseRuntimeSurface();
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying || !InitialiseRuntimeSurface())
                return;

            if (controller != null && controller.Body != null &&
                lastRecordedRevision != controller.Body.SimulationRevision)
            {
                using (SnakePerformanceMarkers.TrailRecord.Auto())
                    RecordBodyNow();
                lastRecordedRevision = controller.Body.SimulationRevision;
            }
            using (SnakePerformanceMarkers.TrailFlush.Auto())
                FlushSurfaceIfDue(false);
        }

        private void OnDestroy()
        {
            DestroyRuntimeObject(runtimeAlbedo);
            DestroyRuntimeObject(runtimeMask);
            DestroyRuntimeObject(runtimeSandMaterial);
            DestroyRuntimeObject(runtimeSandMesh);
        }

        public void Configure(FemSnakeController owner)
        {
            controller = owner;
            BindSceneReferences();
        }

        public void ClearTrail()
        {
            seeded = false;
            previousSectionPositions = null;
            previousSectionRadii = null;
            runtimeStampCount = 0;

            if (runtimeSandMesh == null)
                return;

            System.Array.Clear(vertexCompaction, 0, vertexCompaction.Length);
            System.Array.Clear(vertexShoulder, 0, vertexShoulder.Length);
            System.Array.Copy(baseVertices, displacedVertices, baseVertices.Length);
            meshDirty = true;

            if (textureCompaction != null)
                System.Array.Clear(textureCompaction, 0, textureCompaction.Length);
            if (textureShoulder != null)
                System.Array.Clear(textureShoulder, 0, textureShoulder.Length);
            if (baseAlbedoPixels != null)
            {
                System.Array.Copy(baseAlbedoPixels, albedoPixels, baseAlbedoPixels.Length);
                textureDirty = true;
                MarkTextureDirty(0, 0, textureWidth - 1, textureHeight - 1);
            }
            if (baseMaskPixels != null)
                System.Array.Copy(baseMaskPixels, maskPixels, baseMaskPixels.Length);

            FlushSurfaceIfDue(true);
        }

        public void RecordBodyNow()
        {
            if (!Application.isPlaying || controller == null || controller.Body == null)
                return;

            FemSnakeBody body = controller.Body;
            EnsureSectionHistory(body.SectionCount);
            if (!seeded)
            {
                // The initial contact beneath the whole body prevents the trail from
                // abruptly beginning at the head on the first moving frame.
                for (int section = body.SectionCount - 1; section >= 0; section--)
                {
                    Vector2 point = body.GetSectionCenter(section);
                    float radius = body.GetVisualSectionRadius(section);
                    TryStampWorld(point, radius, section == body.SectionCount - 1);
                    previousSectionPositions[section] = point;
                    previousSectionRadii[section] = radius;
                }
                seeded = true;
                return;
            }

            // Every FEM section is a sand contact patch. Most sections follow an
            // already compacted centreline and are rejected by NeedsContactStamp;
            // a drifting belly or tail immediately exposes an uncompressed probe
            // and records its real swept position.
            for (int section = 0; section < body.SectionCount; section++)
            {
                Vector2 current = body.GetSectionCenter(section);
                float radius = body.GetVisualSectionRadius(section);
                Vector2 previous = previousSectionPositions[section];
                float previousRadius = previousSectionRadii[section];
                float distance = Vector2.Distance(previous, current);
                if (distance > 0.0001f)
                {
                    int steps = Mathf.Max(1, Mathf.CeilToInt(distance / sampleSpacing));
                    for (int step = 1; step <= steps; step++)
                    {
                        float t = step / (float)steps;
                        TryStampWorld(
                            Vector2.Lerp(previous, current, t),
                            Mathf.Lerp(previousRadius, radius, t),
                            false);
                    }
                }
                previousSectionPositions[section] = current;
                previousSectionRadii[section] = radius;
            }
        }

        private void EnsureSectionHistory(int sectionCount)
        {
            if (previousSectionPositions != null && previousSectionPositions.Length == sectionCount)
                return;

            Vector2[] positions = new Vector2[sectionCount];
            float[] radii = new float[sectionCount];
            if (previousSectionPositions != null)
            {
                int copyCount = Mathf.Min(previousSectionPositions.Length, sectionCount);
                System.Array.Copy(previousSectionPositions, positions, copyCount);
                System.Array.Copy(previousSectionRadii, radii, copyCount);
                // Growth adds sections at the tail. Seed only the new indices on
                // this frame; established section histories remain continuous.
                if (copyCount < sectionCount && controller != null && controller.Body != null)
                {
                    for (int section = copyCount; section < sectionCount; section++)
                    {
                        positions[section] = controller.Body.GetSectionCenter(section);
                        radii[section] = controller.Body.GetVisualSectionRadius(section);
                        TryStampWorld(positions[section], radii[section], false);
                    }
                }
            }
            previousSectionPositions = positions;
            previousSectionRadii = radii;
        }

        private void BindSceneReferences()
        {
            if (controller == null)
                controller = GetComponentInParent<FemSnakeController>();

            if (sandFilter != null && sandRenderer != null && sandCollider != null)
                return;

            GameObject sand = GameObject.Find(SandObjectName);
            if (sand == null)
                return;
            sandFilter = sand.GetComponent<MeshFilter>();
            sandRenderer = sand.GetComponent<MeshRenderer>();
            sandCollider = sand.GetComponent<MeshCollider>();
        }

        private bool InitialiseRuntimeSurface()
        {
            if (runtimeSandMesh != null)
                return true;
            if (!Application.isPlaying
#if UNITY_EDITOR
                && !editorValidationMode
#endif
               )
                return false;

            BindSceneReferences();
            if (!HasSandSurfaceBinding || sandFilter.sharedMesh == null || sandRenderer.sharedMaterial == null)
            {
                Debug.LogError("SnakeTrailField requires the production sand mesh, renderer, and collider.", this);
                enabled = false;
                return false;
            }

            runtimeSandMesh = Instantiate(sandFilter.sharedMesh);
            runtimeSandMesh.name = "Sand_Runtime_Deformable_HeightField";
            runtimeSandMesh.MarkDynamic();
            sandFilter.sharedMesh = runtimeSandMesh;

            baseVertices = runtimeSandMesh.vertices;
            displacedVertices = (Vector3[])baseVertices.Clone();
            vertexCompaction = new float[baseVertices.Length];
            vertexShoulder = new float[baseVertices.Length];
            sandBounds = runtimeSandMesh.bounds;
            ResolveMeshGrid(runtimeSandMesh);
            PrecomputeVertexNoise();
            SetConservativeMeshBounds();

            runtimeSandMaterial = Instantiate(sandRenderer.sharedMaterial);
            runtimeSandMaterial.name = "M_Sand_Runtime_Deformable_Instance";
            sandRenderer.sharedMaterial = runtimeSandMaterial;
            InitialiseRuntimeTextures();
            return true;
        }

        private void InitialiseRuntimeTextures()
        {
            Texture2D sourceAlbedo = runtimeSandMaterial.GetTexture("_BaseColorMap") as Texture2D;
            if (sourceAlbedo != null)
            {
                runtimeAlbedo = Instantiate(sourceAlbedo);
                runtimeAlbedo.name = "Sand_Runtime_Compaction_Albedo";
                baseAlbedoPixels = runtimeAlbedo.GetPixels32();
                albedoPixels = (Color32[])baseAlbedoPixels.Clone();
                textureWidth = runtimeAlbedo.width;
                textureHeight = runtimeAlbedo.height;
                textureCompaction = new float[albedoPixels.Length];
                textureShoulder = new float[albedoPixels.Length];
                PrecomputeTextureCoordinatesAndNoise();
                ResetTextureDirtyBounds();
                runtimeSandMaterial.SetTexture("_BaseColorMap", runtimeAlbedo);
            }

            Texture2D sourceMask = runtimeSandMaterial.GetTexture("_MaskMap") as Texture2D;
            if (sourceMask == null || sourceAlbedo == null ||
                sourceMask.width != textureWidth || sourceMask.height != textureHeight)
                return;

            runtimeMask = Instantiate(sourceMask);
            runtimeMask.name = "Sand_Runtime_Compaction_Mask";
            baseMaskPixels = runtimeMask.GetPixels32();
            maskPixels = (Color32[])baseMaskPixels.Clone();
            runtimeSandMaterial.SetTexture("_MaskMap", runtimeMask);
        }

        private void ResolveMeshGrid(Mesh mesh)
        {
            meshColumns = 0;
            meshRows = 0;
            Vector2[] meshUv = mesh.uv;
            if (meshUv == null || meshUv.Length != baseVertices.Length || meshUv.Length < 2)
                return;

            float firstRowV = meshUv[0].y;
            int columns = 1;
            while (columns < meshUv.Length && Mathf.Abs(meshUv[columns].y - firstRowV) <= 0.000001f)
                columns++;
            if (columns <= 1 || meshUv.Length % columns != 0)
                return;

            meshColumns = columns;
            meshRows = meshUv.Length / columns;
        }

        private void TryStampWorld(Vector2 worldPoint, float worldRadius, bool force)
        {
            if (runtimeSandMesh == null)
                return;

            Vector3 local3 = sandFilter.transform.InverseTransformPoint(
                new Vector3(worldPoint.x, 0f, worldPoint.y));
            Vector2 localPoint = new Vector2(local3.x, local3.z);
            Vector3 scale = sandFilter.transform.lossyScale;
            float horizontalScale = Mathf.Max(0.0001f, Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z)));
            float localRadius = Mathf.Max(0.03f, worldRadius / horizontalScale);
            if (!force && !NeedsContactStamp(localPoint, localRadius))
                return;

            StampVertices(localPoint, localRadius);
            StampTextures(localPoint, localRadius);
            runtimeStampCount++;
        }

        private bool NeedsContactStamp(Vector2 point, float radius)
        {
            if (textureCompaction == null || textureWidth <= 0 || textureHeight <= 0)
                return true;

            return MinimumContactCoverage(point, radius) < 0.55f;
        }

        private float MinimumContactCoverage(Vector2 point, float radius)
        {
            // The centre plus an eight-point ring detects exposed sand around a
            // slipping section while rejecting sections travelling inside the
            // already recorded footprint. The ring lies within the compacted
            // centre, not on the raised shoulder.
            float minimum = SampleTextureCompaction(point);
            float probeRadius = radius * 0.60f;
            for (int probe = 0; probe < 8; probe++)
            {
                float angle = probe * Mathf.PI * 0.25f;
                Vector2 offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * probeRadius;
                minimum = Mathf.Min(minimum, SampleTextureCompaction(point + offset));
            }
            return minimum;
        }

        private float SampleTextureCompaction(Vector2 point)
        {
            int x = Mathf.Clamp(LocalXToPixel(point.x), 0, textureWidth - 1);
            int y = Mathf.Clamp(LocalZToPixel(point.y), 0, textureHeight - 1);
            return textureCompaction[y * textureWidth + x];
        }

        private void StampVertices(Vector2 point, float radius)
        {
            float reach = radius * (shoulderRadiusScale + shoulderSoftness * 3f);
            float reachSquared = reach * reach;
            float grooveWidth = Mathf.Max(0.01f, radius * grooveRadiusScale);
            float shoulderCentre = radius * shoulderRadiusScale;
            float shoulderWidth = Mathf.Max(0.01f, radius * shoulderSoftness);

            if (meshColumns <= 0 || meshRows <= 0)
            {
                for (int index = 0; index < baseVertices.Length; index++)
                    StampVertex(index, point, reachSquared, grooveWidth, shoulderCentre, shoulderWidth);
                return;
            }

            int minColumn = Mathf.Clamp(LocalXToVertexColumn(point.x - reach) - 1, 0, meshColumns - 1);
            int maxColumn = Mathf.Clamp(LocalXToVertexColumn(point.x + reach) + 1, 0, meshColumns - 1);
            int minRow = Mathf.Clamp(LocalZToVertexRow(point.y - reach) - 1, 0, meshRows - 1);
            int maxRow = Mathf.Clamp(LocalZToVertexRow(point.y + reach) + 1, 0, meshRows - 1);
            for (int row = minRow; row <= maxRow; row++)
            {
                int rowStart = row * meshColumns;
                for (int column = minColumn; column <= maxColumn; column++)
                    StampVertex(rowStart + column, point, reachSquared, grooveWidth, shoulderCentre, shoulderWidth);
            }
        }

        private void StampVertex(
            int index,
            Vector2 point,
            float reachSquared,
            float grooveWidth,
            float shoulderCentre,
            float shoulderWidth)
        {
            Vector3 vertex = baseVertices[index];
            float dx = vertex.x - point.x;
            float dz = vertex.z - point.y;
            float distanceSquared = dx * dx + dz * dz;
            if (distanceSquared > reachSquared)
                return;

            float distance = Mathf.Sqrt(distanceSquared);
            float disturbedDistance = Mathf.Max(0f, distance + vertexEdgeNoise[index]);
            float compacted = Gaussian(disturbedDistance / grooveWidth);
            float shoulder = Gaussian((disturbedDistance - shoulderCentre) / shoulderWidth);
            if (compacted > vertexCompaction[index])
                vertexCompaction[index] = compacted;
            if (shoulder > vertexShoulder[index])
                vertexShoulder[index] = shoulder;

            float compaction = vertexCompaction[index];
            float exposedShoulder = vertexShoulder[index] * (1f - Smooth01(compaction));
            float displacedY = vertex.y - grooveDepth * compaction + shoulderHeight * exposedShoulder;
            if (Mathf.Abs(displacedVertices[index].y - displacedY) > 1e-6f)
            {
                displacedVertices[index].y = displacedY;
                meshDirty = true;
            }
        }

        private void StampTextures(Vector2 point, float radius)
        {
            if (albedoPixels == null || textureWidth <= 0 || textureHeight <= 0)
                return;

            float reach = radius * (shoulderRadiusScale + shoulderSoftness * 3f);
            int minX = Mathf.Clamp(LocalXToPixel(point.x - reach), 0, textureWidth - 1);
            int maxX = Mathf.Clamp(LocalXToPixel(point.x + reach), 0, textureWidth - 1);
            int minY = Mathf.Clamp(LocalZToPixel(point.y - reach), 0, textureHeight - 1);
            int maxY = Mathf.Clamp(LocalZToPixel(point.y + reach), 0, textureHeight - 1);
            float grooveWidth = Mathf.Max(0.01f, radius * grooveRadiusScale);
            float shoulderCentre = radius * shoulderRadiusScale;
            float shoulderWidth = Mathf.Max(0.01f, radius * shoulderSoftness);
            bool anyChanged = false;

            for (int y = minY; y <= maxY; y++)
            {
                float localZ = textureLocalZ[y];
                for (int x = minX; x <= maxX; x++)
                {
                    float localX = textureLocalX[x];
                    float dx = localX - point.x;
                    float dz = localZ - point.y;
                    float distance = Mathf.Sqrt(dx * dx + dz * dz);
                    if (distance > reach)
                        continue;

                    int index = y * textureWidth + x;
                    EnsureTextureNoise(index, localX, localZ);
                    float disturbedDistance = Mathf.Max(0f, distance + textureEdgeNoise[index]);
                    float compacted = Gaussian(disturbedDistance / grooveWidth);
                    float shoulder = Gaussian((disturbedDistance - shoulderCentre) / shoulderWidth);
                    float nextCompaction = Mathf.Max(textureCompaction[index], compacted);
                    float nextShoulder = Mathf.Max(textureShoulder[index], shoulder);
                    if (nextCompaction <= textureCompaction[index] + 1e-6f &&
                        nextShoulder <= textureShoulder[index] + 1e-6f)
                        continue;
                    textureCompaction[index] = nextCompaction;
                    textureShoulder[index] = nextShoulder;
                    RecolourPixel(index);
                    anyChanged = true;
                }
            }
            if (!anyChanged)
                return;
            textureDirty = true;
            MarkTextureDirty(minX, minY, maxX, maxY);
        }

        private void RecolourPixel(int index)
        {
            float compaction = textureCompaction[index];
            float exposedShoulder = textureShoulder[index] * (1f - Smooth01(compaction));
            float granularVariation = textureGranularNoise[index] * exposedShoulder;
            float luminance =
                1f - compactedDarkening * compaction +
                shoulderBrightening * exposedShoulder + granularVariation;

            Color32 source = baseAlbedoPixels[index];
            albedoPixels[index] = new Color32(
                ScaleByte(source.r, luminance),
                ScaleByte(source.g, luminance),
                ScaleByte(source.b, luminance),
                source.a);

            if (maskPixels == null || baseMaskPixels == null)
                return;
            Color32 mask = baseMaskPixels[index];
            maskPixels[index] = new Color32(
                mask.r,
                AddByte(mask.g, -compaction * 0.10f),
                mask.b,
                AddByte(mask.a, compaction * compactedSmoothness - exposedShoulder * 0.025f));
        }

        private void FlushSurfaceIfDue(bool force)
        {
            if (!meshDirty && !textureDirty)
                return;
            if (!force && Time.unscaledTime < nextSurfaceUpdate)
                return;

            nextSurfaceUpdate = Time.unscaledTime + 1f / Mathf.Max(1f, maximumSurfaceUpdatesPerSecond);
            if (meshDirty)
            {
                runtimeSandMesh.vertices = displacedVertices;
                runtimeSandMesh.RecalculateNormals();
                meshDirty = false;
            }
            if (textureDirty)
            {
                int minX = Mathf.Clamp(dirtyTextureMinX, 0, textureWidth - 1);
                int minY = Mathf.Clamp(dirtyTextureMinY, 0, textureHeight - 1);
                int maxX = Mathf.Clamp(dirtyTextureMaxX, minX, textureWidth - 1);
                int maxY = Mathf.Clamp(dirtyTextureMaxY, minY, textureHeight - 1);
                int blockWidth = maxX - minX + 1;
                int blockHeight = maxY - minY + 1;
                int blockPixels = blockWidth * blockHeight;
                EnsureUploadBlocks(blockPixels);
                CopyTextureBlock(albedoPixels, albedoUploadBlock, minX, minY, blockWidth, blockHeight);
                runtimeAlbedo.SetPixels32(minX, minY, blockWidth, blockHeight, albedoUploadBlock);
                runtimeAlbedo.Apply(true, false);
                if (runtimeMask != null && maskPixels != null)
                {
                    CopyTextureBlock(maskPixels, maskUploadBlock, minX, minY, blockWidth, blockHeight);
                    runtimeMask.SetPixels32(minX, minY, blockWidth, blockHeight, maskUploadBlock);
                    runtimeMask.Apply(true, false);
                }
                textureDirty = false;
                ResetTextureDirtyBounds();
            }
        }

        private void MarkTextureDirty(int minX, int minY, int maxX, int maxY)
        {
            dirtyTextureMinX = Mathf.Min(dirtyTextureMinX, minX);
            dirtyTextureMinY = Mathf.Min(dirtyTextureMinY, minY);
            dirtyTextureMaxX = Mathf.Max(dirtyTextureMaxX, maxX);
            dirtyTextureMaxY = Mathf.Max(dirtyTextureMaxY, maxY);
        }

        private void ResetTextureDirtyBounds()
        {
            dirtyTextureMinX = textureWidth;
            dirtyTextureMinY = textureHeight;
            dirtyTextureMaxX = -1;
            dirtyTextureMaxY = -1;
        }

        private void EnsureUploadBlocks(int requiredPixels)
        {
            // SetPixels32 accepts a larger source array and consumes the block
            // prefix, so these buffers grow but never allocate during steady play.
            if (albedoUploadBlock == null || albedoUploadBlock.Length < requiredPixels)
                albedoUploadBlock = new Color32[requiredPixels];
            if (runtimeMask != null && (maskUploadBlock == null || maskUploadBlock.Length < requiredPixels))
                maskUploadBlock = new Color32[requiredPixels];
        }

        private void CopyTextureBlock(
            Color32[] source,
            Color32[] destination,
            int minX,
            int minY,
            int blockWidth,
            int blockHeight)
        {
            for (int row = 0; row < blockHeight; row++)
            {
                int sourceStart = (minY + row) * textureWidth + minX;
                System.Array.Copy(source, sourceStart, destination, row * blockWidth, blockWidth);
            }
        }

        private float EdgeNoise(float x, float z)
        {
            float broad = Mathf.PerlinNoise(x * 2.7f + 31.2f, z * 2.7f + 6.8f) - 0.5f;
            float grains = Mathf.PerlinNoise(x * 7.5f + 9.1f, z * 7.5f + 23.5f) - 0.5f;
            // Matches the authored static trail: about +/- 6.5 cm of broad
            // breakup plus +/- 2.3 cm of grain-scale breakup at the edge.
            return broad * brokenEdgeAmount + grains * brokenEdgeAmount * 0.35f;
        }

        private void PrecomputeVertexNoise()
        {
            vertexEdgeNoise = new float[baseVertices.Length];
            for (int index = 0; index < baseVertices.Length; index++)
            {
                Vector3 vertex = baseVertices[index];
                vertexEdgeNoise[index] = EdgeNoise(vertex.x, vertex.z);
            }
        }

        private void PrecomputeTextureCoordinatesAndNoise()
        {
            textureLocalX = new float[textureWidth];
            textureLocalZ = new float[textureHeight];
            for (int x = 0; x < textureWidth; x++)
                textureLocalX[x] = PixelToLocalX(x);
            for (int y = 0; y < textureHeight; y++)
                textureLocalZ[y] = PixelToLocalZ(y);

            textureEdgeNoise = new float[textureWidth * textureHeight];
            textureGranularNoise = new float[textureWidth * textureHeight];
            textureNoiseReady = new byte[textureWidth * textureHeight];
        }

        private void EnsureTextureNoise(int index, float localX, float localZ)
        {
            if (textureNoiseReady[index] != 0)
                return;
            textureEdgeNoise[index] = EdgeNoise(localX, localZ);
            textureGranularNoise[index] =
                (Mathf.PerlinNoise(localX * 8.3f + 41.7f, localZ * 8.3f + 9.2f) - 0.5f) * 0.085f;
            textureNoiseReady[index] = 1;
        }

        private void SetConservativeMeshBounds()
        {
            Vector3 minimum = sandBounds.min;
            Vector3 maximum = sandBounds.max;
            minimum.y -= grooveDepth + 0.001f;
            maximum.y += shoulderHeight + 0.001f;
            Bounds conservative = sandBounds;
            conservative.SetMinMax(minimum, maximum);
            runtimeSandMesh.bounds = conservative;
        }

        private int LocalXToPixel(float x)
        {
            float u = Mathf.InverseLerp(sandBounds.min.x, sandBounds.max.x, x);
            return Mathf.RoundToInt(u * (textureWidth - 1));
        }

        private int LocalXToVertexColumn(float x)
        {
            float u = Mathf.InverseLerp(sandBounds.min.x, sandBounds.max.x, x);
            return Mathf.RoundToInt(u * (meshColumns - 1));
        }

        private int LocalZToPixel(float z)
        {
            float v = Mathf.InverseLerp(sandBounds.min.z, sandBounds.max.z, z);
            return Mathf.RoundToInt(v * (textureHeight - 1));
        }

        private int LocalZToVertexRow(float z)
        {
            float v = Mathf.InverseLerp(sandBounds.min.z, sandBounds.max.z, z);
            return Mathf.RoundToInt(v * (meshRows - 1));
        }

        private float PixelToLocalX(int x)
        {
            return Mathf.Lerp(sandBounds.min.x, sandBounds.max.x, x / (float)(textureWidth - 1));
        }

        private float PixelToLocalZ(int y)
        {
            return Mathf.Lerp(sandBounds.min.z, sandBounds.max.z, y / (float)(textureHeight - 1));
        }

        private static float Gaussian(float value)
        {
            return Mathf.Exp(-(value * value));
        }

        private static float Smooth01(float value)
        {
            value = Mathf.Clamp01(value);
            return value * value * (3f - 2f * value);
        }

        private static byte ScaleByte(byte value, float multiplier)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(value * multiplier), 0, 255);
        }

        private static byte AddByte(byte value, float normalizedDelta)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(value + normalizedDelta * 255f), 0, 255);
        }

        private static void DestroyRuntimeObject(Object value)
        {
            if (value == null)
                return;
            if (Application.isPlaying)
                Destroy(value);
            else
                DestroyImmediate(value);
        }
    }
}
