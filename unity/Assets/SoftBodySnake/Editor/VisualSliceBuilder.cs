using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SoftBodySnake.Editor
{
    public static class VisualSliceBuilder
    {
        private const string Root = "Assets/SoftBodySnake";
        private const string Generated = Root + "/Generated";
        private const string SandPbr = Root + "/Textures/PolyHaven_Sand03";
        private const string ScenePath = Root + "/Scenes/VisualSliceLookDev.unity";
        private const float FieldWidth = 32f;
        private const float FieldDepth = 18f;
        private const int MeshX = 321;
        private const int MeshZ = 181;
        private const int TextureWidth = 2048;
        private const int TextureHeight = 1152;

        internal const string RuntimeSandMeshPath = Generated + "/SandRuntimeMesh.asset";
        internal const string RuntimeSandAlbedoPath = Generated + "/SandRuntimeAlbedo.asset";
        internal const string RuntimeSandNormalPath = Generated + "/SandRuntimeNormal.asset";
        internal const string RuntimeSandMaskPath = Generated + "/SandRuntimeMask.asset";
        internal const string RuntimeSandMaterialPath = Generated + "/SandRuntimeMaterial.mat";

        private static readonly List<Vector2> Trail = BuildTrailPoints();

        [MenuItem("Soft Body Snake/Build HDRP LookDev")]
        public static void BuildLookDev()
        {
            EnsureFolders();
            DeleteGeneratedAssets();
            PrepareSandSourceTextures();

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            scene.name = "VisualSliceLookDev";

            Texture2D albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(Generated + "/SandAlbedo.asset") ?? CreateAlbedoTexture();
            Texture2D normal = AssetDatabase.LoadAssetAtPath<Texture2D>(Generated + "/SandNormal.asset") ?? CreateNormalTexture();
            Texture2D mask = AssetDatabase.LoadAssetAtPath<Texture2D>(Generated + "/SandMask.asset") ?? CreateMaskTexture();
            Texture2D detail = CreateSandDetailTexture();
            Material sandMaterial = CreateSandMaterial(albedo, normal, mask, detail);
            Mesh sandMesh = AssetDatabase.LoadAssetAtPath<Mesh>(Generated + "/SandMesh.asset") ?? CreateSandMesh();
            EnsureRuntimeSandAssets();
            DiffusionProfileSettings snakeDiffusion = CreateSnakeDiffusionProfile();

            CreateSandObject(sandMesh, sandMaterial);
            CreateHeroObjects(snakeDiffusion);
            CreateLighting();
            CreateVolume(snakeDiffusion);
            Camera camera = CreateCamera();
            CreateScoreUI(camera);

            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveScene(scene, ScenePath);
            RenderStill(camera, "visual_slice_full_v53.png");
            RenderMaterialCloseup(camera, "visual_slice_material_closeup_v53.png");
            RenderRuntimeMaterialCloseup(camera, "visual_slice_runtime_material_closeup_v54.png");
            RenderAppleCloseup(camera, "visual_slice_apple_closeup_v53.png");
            Debug.Log("SOFTBODY_SNAKE_LOOKDEV_COMPLETE: " + ScenePath);
        }

        public static void InspectSnakeUvs()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "/Models/SnakeDisplay.fbx");
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null || !filter.gameObject.name.ToLowerInvariant().Contains("body"))
                    continue;
                LogUvRange(filter.gameObject.name, "uv", mesh.uv);
                LogUvRange(filter.gameObject.name, "uv2", mesh.uv2);
            }
        }

        private static void LogUvRange(string objectName, string channel, Vector2[] values)
        {
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 max = new Vector2(float.MinValue, float.MinValue);
            foreach (Vector2 value in values)
            {
                min = Vector2.Min(min, value);
                max = Vector2.Max(max, value);
            }
            Debug.Log($"SNAKE_UV_RANGE {objectName} {channel}: count={values.Length} min={min} max={max}");
        }

        private static void EnsureFolders()
        {
            EnsureFolder("Assets", "SoftBodySnake");
            EnsureFolder(Root, "Editor");
            EnsureFolder(Root, "Generated");
            EnsureFolder(Root, "Scenes");
            Directory.CreateDirectory(Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Captures"));
        }

        private static void EnsureFolder(string parent, string child)
        {
            string path = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(path))
                AssetDatabase.CreateFolder(parent, child);
        }

        private static void DeleteGeneratedAssets()
        {
            string[] paths =
            {
                Generated + "/SandMaterial.mat",
                RuntimeSandMaterialPath,
                Generated + "/SandDetailMap.asset",
                Generated + "/SnakeDiffusionProfile.asset",
                Generated + "/SnakeCausticTexture.asset",
                Generated + "/SnakeCausticMesh.asset",
                Generated + "/SnakeCausticMaterial.mat",
                Generated + "/SnakeBodyMaterial.mat",
                Generated + "/SnakeRuntimeBodyMaterial.mat",
                Generated + "/SnakeAlbedo.asset",
                Generated + "/SnakeOpticalDepth.asset",
                Generated + "/SnakeShellNoise.asset",
                Generated + "/SnakeShellMaterial.mat",
                Generated + "/SnakeShellMesh.asset",
                Generated + "/SnakeCoreMesh.asset",
                Generated + "/SnakeInclusionTexture.asset",
                Generated + "/SnakeInclusionMaterial.mat",
                Generated + "/SnakeInclusionMesh.asset",
                Generated + "/EyeMaterial.mat",
                Generated + "/PupilMaterial.mat",
                Generated + "/AppleBodyMaterial.mat",
                Generated + "/AppleDisplayAlbedo.asset",
                Generated + "/AppleStemMaterial.mat",
                Generated + "/AppleLeafMaterial.mat",
                Generated + "/AppleLeafAlbedo.asset",
                Generated + "/LookDevVolume.asset"
            };
            foreach (string path in paths)
                AssetDatabase.DeleteAsset(path);
        }

        private static Mesh CreateSandMesh()
        {
            return CreateSandMesh(true, "Sand_Field_Physical_Relief", Generated + "/SandMesh.asset");
        }

        private static Mesh CreateSandMesh(bool includeAuthoredTrail, string meshName, string assetPath)
        {
            int vertexCount = MeshX * MeshZ;
            var vertices = new Vector3[vertexCount];
            var uv = new Vector2[vertexCount];
            var triangles = new int[(MeshX - 1) * (MeshZ - 1) * 6];

            for (int z = 0; z < MeshZ; z++)
            {
                float nz = z / (float)(MeshZ - 1);
                float worldZ = (nz - 0.5f) * FieldDepth;
                for (int x = 0; x < MeshX; x++)
                {
                    float nx = x / (float)(MeshX - 1);
                    float worldX = (nx - 0.5f) * FieldWidth;
                    int index = z * MeshX + x;
                    vertices[index] = new Vector3(worldX, SurfaceHeight(worldX, worldZ, includeAuthoredTrail), worldZ);
                    uv[index] = new Vector2(nx, nz);
                }
            }

            int t = 0;
            for (int z = 0; z < MeshZ - 1; z++)
            {
                for (int x = 0; x < MeshX - 1; x++)
                {
                    int i = z * MeshX + x;
                    triangles[t++] = i;
                    triangles[t++] = i + MeshX;
                    triangles[t++] = i + 1;
                    triangles[t++] = i + 1;
                    triangles[t++] = i + MeshX;
                    triangles[t++] = i + MeshX + 1;
                }
            }

            var mesh = new Mesh
            {
                name = meshName,
                indexFormat = IndexFormat.UInt32,
                vertices = vertices,
                uv = uv,
                triangles = triangles
            };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, assetPath);
            return mesh;
        }

        private static float SurfaceHeight(float x, float z)
        {
            return SurfaceHeight(x, z, true);
        }

        private static float SurfaceHeight(float x, float z, bool includeAuthoredTrail)
        {
            float warped = (Mathf.PerlinNoise(x * 0.045f + 13.1f, z * 0.045f + 7.4f) - 0.5f) * 2f;
            float diagonal = x * 0.30f + z * 0.52f + warped * 1.10f;
            float broad = Mathf.Sin(diagonal) * 0.140f;
            broad += Mathf.Sin(x * -0.19f + z * 0.40f + 1.9f) * 0.090f;
            float rolling = (Fbm(x * 0.11f + 8.7f, z * 0.11f + 3.2f, 4) - 0.5f) * 0.065f;
            float y = broad + rolling;

            if (includeAuthoredTrail)
            {
                float d = RoughTrailDistance(x, z);
                float groove = Mathf.Exp(-Square(d / 0.40f));
                float rim = Mathf.Exp(-Square((d - 0.54f) / 0.14f));
                y += -0.105f * groove + 0.045f * rim;
            }

            float edge = Mathf.Min(FieldWidth * 0.5f - Mathf.Abs(x), FieldDepth * 0.5f - Mathf.Abs(z));
            float borderGroove = Mathf.Exp(-Square((edge - 0.38f) / 0.075f));
            y -= borderGroove * 0.026f;
            float frameX = Mathf.Min(Mathf.Abs(x - 14.10f), Mathf.Abs(x + 14.10f));
            float frameZ = Mathf.Min(Mathf.Abs(z - 8.05f), Mathf.Abs(z + 7.83f));
            float frameLine = Mathf.Min(frameX, frameZ);
            y -= Mathf.Exp(-Square(frameLine / 0.055f)) * 0.021f;
            return y;
        }

        private static Texture2D CreateAlbedoTexture()
        {
            return CreateAlbedoTexture(true, "Sand_Albedo", Generated + "/SandAlbedo.asset");
        }

        private static Texture2D CreateAlbedoTexture(
            bool includeAuthoredTrail,
            string textureName,
            string assetPath)
        {
            var texture = NewTexture(textureName, false);
            var pixels = new Color[TextureWidth * TextureHeight];
            for (int y = 0; y < TextureHeight; y++)
            {
                float v = y / (float)(TextureHeight - 1);
                float wz = (v - 0.5f) * FieldDepth;
                for (int x = 0; x < TextureWidth; x++)
                {
                    float u = x / (float)(TextureWidth - 1);
                    float wx = (u - 0.5f) * FieldWidth;

                    float low = Fbm(wx * 0.16f + 2.3f, wz * 0.16f + 4.8f, 4) - 0.5f;
                    float medium = Fbm(wx * 1.15f + 21.7f, wz * 1.15f + 9.2f, 3) - 0.5f;
                    float fine = Hash01(x, y) - 0.5f;
                    float grain = 0.22f * low + 0.35f * medium + 0.43f * fine;

                    float compacted = 0f;
                    float rim = 0f;
                    if (includeAuthoredTrail)
                    {
                        float d = RoughTrailDistance(wx, wz);
                        compacted = Mathf.Exp(-Square(d / 0.43f));
                        rim = Mathf.Exp(-Square((d - 0.54f) / 0.15f));
                    }
                    float frameX = Mathf.Min(Mathf.Abs(wx - 14.10f), Mathf.Abs(wx + 14.10f));
                    float frameZ = Mathf.Min(Mathf.Abs(wz - 8.05f), Mathf.Abs(wz + 7.83f));
                    float frameLine = Mathf.Min(frameX, frameZ);
                    float frameInk = Mathf.Exp(-Square(frameLine / 0.050f));
                    float luminance = 1f + grain * 0.42f - compacted * 0.110f + rim * 0.055f - frameInk * 0.13f;

                    float brightSpeck = Mathf.Clamp01((Hash01(x * 11 + 7, y * 17 + 19) - 0.9945f) * 181.8f);
                    float darkSpeck = Mathf.Clamp01((Hash01(x * 23 + 31, y * 13 + 5) - 0.989f) * 91f);
                    float churn = (Fbm(wx * 5.2f + 41.3f, wz * 5.2f + 12.7f, 3) - 0.5f) * rim;
                    luminance += churn * 0.19f;
                    Color baseColor = new Color(0.72f, 0.515f, 0.250f, 1f) * luminance;
                    baseColor += new Color(0.22f, 0.17f, 0.085f, 0f) * brightSpeck;
                    baseColor -= new Color(0.095f, 0.068f, 0.032f, 0f) * darkSpeck;
                    baseColor.a = 1f;
                    pixels[y * TextureWidth + x] = baseColor;
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, assetPath);
            return texture;
        }

        private static Texture2D CreateNormalTexture()
        {
            return CreateNormalTexture(true, "Sand_Normal", Generated + "/SandNormal.asset");
        }

        private static Texture2D CreateNormalTexture(
            bool includeAuthoredTrail,
            string textureName,
            string assetPath)
        {
            var texture = NewTexture(textureName, true);
            var pixels = new Color[TextureWidth * TextureHeight];
            float du = FieldWidth / TextureWidth;
            float dv = FieldDepth / TextureHeight;
            for (int y = 0; y < TextureHeight; y++)
            {
                float wz = (y / (float)(TextureHeight - 1) - 0.5f) * FieldDepth;
                for (int x = 0; x < TextureWidth; x++)
                {
                    float wx = (x / (float)(TextureWidth - 1) - 0.5f) * FieldWidth;
                    float left = MicroHeight(wx - du, wz, includeAuthoredTrail);
                    float right = MicroHeight(wx + du, wz, includeAuthoredTrail);
                    float down = MicroHeight(wx, wz - dv, includeAuthoredTrail);
                    float up = MicroHeight(wx, wz + dv, includeAuthoredTrail);
                    float dx = (right - left) / (2f * du);
                    float dz = (up - down) / (2f * dv);
                    Vector3 n = new Vector3(-dx, -dz, 1f).normalized;
                    pixels[y * TextureWidth + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, assetPath);
            return texture;
        }

        private static Texture2D CreateMaskTexture()
        {
            return CreateMaskTexture(true, "Sand_Mask", Generated + "/SandMask.asset");
        }

        private static Texture2D CreateMaskTexture(
            bool includeAuthoredTrail,
            string textureName,
            string assetPath)
        {
            var texture = NewTexture(textureName, true);
            var pixels = new Color[TextureWidth * TextureHeight];
            for (int y = 0; y < TextureHeight; y++)
            {
                float wz = (y / (float)(TextureHeight - 1) - 0.5f) * FieldDepth;
                for (int x = 0; x < TextureWidth; x++)
                {
                    float wx = (x / (float)(TextureWidth - 1) - 0.5f) * FieldWidth;
                    float fine = Fbm(wx * 3.8f + 5.1f, wz * 3.8f + 17.2f, 3) - 0.5f;
                    float compacted = 0f;
                    if (includeAuthoredTrail)
                    {
                        float d = DistanceToTrail(new Vector2(wx, wz));
                        compacted = Mathf.Exp(-Square(d / 0.52f));
                    }
                    float ao = Mathf.Clamp01(0.93f - compacted * 0.10f + fine * 0.05f);
                    float smoothness = Mathf.Clamp01(0.18f + compacted * 0.110f + fine * 0.045f);
                    pixels[y * TextureWidth + x] = new Color(0f, ao, 1f, smoothness);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, assetPath);
            return texture;
        }

        private static Texture2D NewTexture(string name, bool linear)
        {
            var texture = new Texture2D(TextureWidth, TextureHeight, TextureFormat.RGBA32, true, linear)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4
            };
            return texture;
        }

        private static void PrepareSandSourceTextures()
        {
            ConfigureSandSourceImporter(SandPbr + "/sand_03_diff_2k.jpg", true);
            ConfigureSandSourceImporter(SandPbr + "/sand_03_nor_gl_2k.jpg", false);
            ConfigureSandSourceImporter(SandPbr + "/sand_03_rough_2k.jpg", false);
            ConfigureSandSourceImporter(SandPbr + "/sand_03_disp_2k.jpg", false);
        }

        private static void ConfigureSandSourceImporter(string path, bool srgb)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                throw new InvalidOperationException("Missing CC0 Poly Haven sand source: " + path);

            bool changed = importer.textureType != TextureImporterType.Default ||
                           importer.sRGBTexture != srgb || !importer.isReadable ||
                           importer.wrapMode != TextureWrapMode.Repeat || importer.mipmapEnabled == false;
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = srgb;
            importer.isReadable = true;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.mipmapEnabled = true;
            importer.maxTextureSize = 2048;
            if (changed)
                importer.SaveAndReimport();
        }

        private static Texture2D CreateSandDetailTexture()
        {
            Texture2D diffuse = AssetDatabase.LoadAssetAtPath<Texture2D>(SandPbr + "/sand_03_diff_2k.jpg");
            Texture2D normal = AssetDatabase.LoadAssetAtPath<Texture2D>(SandPbr + "/sand_03_nor_gl_2k.jpg");
            Texture2D roughness = AssetDatabase.LoadAssetAtPath<Texture2D>(SandPbr + "/sand_03_rough_2k.jpg");
            if (diffuse == null || normal == null || roughness == null)
                throw new InvalidOperationException("Poly Haven Sand 03 maps did not import.");

            float meanLuma = 0f;
            float meanSmoothness = 0f;
            const int probes = 64;
            for (int y = 0; y < probes; y++)
            {
                for (int x = 0; x < probes; x++)
                {
                    float u = (x + 0.5f) / probes;
                    float v = (y + 0.5f) / probes;
                    Color d = diffuse.GetPixelBilinear(u, v);
                    meanLuma += d.r * 0.2126f + d.g * 0.7152f + d.b * 0.0722f;
                    meanSmoothness += 1f - roughness.GetPixelBilinear(u, v).r;
                }
            }
            meanLuma /= probes * probes;
            meanSmoothness /= probes * probes;

            const int size = 1024;
            var detail = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = "Sand03_CC0_HDRP_Detail",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    Color d = diffuse.GetPixelBilinear(u, v);
                    Color n = normal.GetPixelBilinear(u, v);
                    float luma = d.r * 0.2126f + d.g * 0.7152f + d.b * 0.0722f;
                    float smoothness = 1f - roughness.GetPixelBilinear(u, v).r;
                    float detailAlbedo = Mathf.Clamp01(0.5f + (luma - meanLuma) * 1.35f);
                    float detailSmoothness = Mathf.Clamp01(0.5f + (smoothness - meanSmoothness) * 0.90f);
                    // HDRP detail packing: R albedo, G normal Y, B smoothness, A normal X.
                    pixels[y * size + x] = new Color(detailAlbedo, n.g, detailSmoothness, n.r);
                }
            }
            detail.SetPixels(pixels);
            detail.Apply(true, false);
            AssetDatabase.CreateAsset(detail, Generated + "/SandDetailMap.asset");
            return detail;
        }

        private static float MicroHeight(float x, float z)
        {
            return MicroHeight(x, z, true);
        }

        private static float MicroHeight(float x, float z, bool includeAuthoredTrail)
        {
            float medium = (Fbm(x * 3.4f + 12.4f, z * 3.4f + 3.7f, 3) - 0.5f) * 0.019f;
            float fine = (Fbm(x * 15.0f + 4.2f, z * 15.0f + 18.6f, 2) - 0.5f) * 0.009f;
            float churnMask = 0f;
            if (includeAuthoredTrail)
            {
                float d = RoughTrailDistance(x, z);
                churnMask = Mathf.Exp(-Square((d - 0.54f) / 0.18f));
            }
            float churn = (Fbm(x * 10.5f + 44.1f, z * 10.5f + 2.6f, 2) - 0.5f) * 0.018f * churnMask;
            return medium + fine + churn;
        }

        private static Material CreateSandMaterial(Texture2D albedo, Texture2D normal, Texture2D mask, Texture2D detail)
        {
            return CreateSandMaterial(
                albedo,
                normal,
                mask,
                detail,
                "M_Sand_HDRP",
                Generated + "/SandMaterial.mat");
        }

        private static Material CreateSandMaterial(
            Texture2D albedo,
            Texture2D normal,
            Texture2D mask,
            Texture2D detail,
            string materialName,
            string assetPath)
        {
            Shader shader = Shader.Find("HDRP/Lit");
            if (shader == null)
                throw new InvalidOperationException("HDRP/Lit shader was not found. The project is not using HDRP.");

            var material = new Material(shader) { name = materialName };
            material.SetColor("_BaseColor", Color.white);
            material.SetTexture("_BaseColorMap", albedo);
            material.SetTexture("_NormalMap", normal);
            material.SetFloat("_NormalScale", 1.20f);
            material.SetTexture("_MaskMap", mask);
            material.SetTexture("_DetailMap", detail);
            material.SetTextureScale("_DetailMap", new Vector2(FieldWidth * 2.5f, FieldDepth * 2.5f));
            material.SetFloat("_LinkDetailsWithBase", 0f);
            material.SetFloat("_DetailAlbedoScale", 0.46f);
            material.SetFloat("_DetailNormalScale", 1.15f);
            material.SetFloat("_DetailSmoothnessScale", 0.34f);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Smoothness", 0.17f);
            material.SetFloat("_CoatMask", 0f);
            material.SetFloat("_AORemapMin", 0.20f);
            HDMaterial.ValidateMaterial(material);
            AssetDatabase.CreateAsset(material, assetPath);
            return material;
        }

        internal static void EnsureRuntimeSandAssets()
        {
            Texture2D albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(RuntimeSandAlbedoPath) ??
                               CreateAlbedoTexture(false, "Sand_Runtime_Albedo", RuntimeSandAlbedoPath);
            Texture2D normal = AssetDatabase.LoadAssetAtPath<Texture2D>(RuntimeSandNormalPath) ??
                               CreateNormalTexture(false, "Sand_Runtime_Normal", RuntimeSandNormalPath);
            Texture2D mask = AssetDatabase.LoadAssetAtPath<Texture2D>(RuntimeSandMaskPath) ??
                             CreateMaskTexture(false, "Sand_Runtime_Mask", RuntimeSandMaskPath);
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(RuntimeSandMeshPath) ??
                        CreateSandMesh(false, "Sand_Field_Runtime_Clean_Relief", RuntimeSandMeshPath);
            Texture2D detail = AssetDatabase.LoadAssetAtPath<Texture2D>(Generated + "/SandDetailMap.asset");
            if (detail == null)
                detail = CreateSandDetailTexture();
            if (AssetDatabase.LoadAssetAtPath<Material>(RuntimeSandMaterialPath) == null)
            {
                CreateSandMaterial(
                    albedo,
                    normal,
                    mask,
                    detail,
                    "M_Sand_Runtime_HDRP",
                    RuntimeSandMaterialPath);
            }
            EditorUtility.SetDirty(mesh);
            AssetDatabase.SaveAssets();
        }

        private static void CreateSandObject(Mesh mesh, Material material)
        {
            var go = new GameObject("Sand - physical macro relief and trail");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
        }

        private static DiffusionProfileSettings CreateSnakeDiffusionProfile()
        {
            var profile = ScriptableObject.CreateInstance<DiffusionProfileSettings>();
            profile.name = "Snake Gel Diffusion Profile";
            AssetDatabase.CreateAsset(profile, Generated + "/SnakeDiffusionProfile.asset");

            var serialized = new SerializedObject(profile);
            SerializedProperty thickness = serialized.FindProperty("profile.thicknessRemap");
            if (thickness != null)
                thickness.vector2Value = new Vector2(0.5f, 35f);
            SerializedProperty hash = serialized.FindProperty("profile.hash");
            if (hash != null)
                hash.intValue = 123456789;
            SerializedProperty transmissionMode = serialized.FindProperty("profile.transmissionMode");
            if (transmissionMode != null)
                transmissionMode.enumValueIndex = 0;
            SerializedProperty texturingMode = serialized.FindProperty("profile.texturingMode");
            if (texturingMode != null)
                texturingMode.enumValueIndex = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            profile.scatteringDistance = new Color(0.18f, 0.52f, 0.075f, 1f);
            profile.transmissionTint = new Color(0.52f, 1.20f, 0.10f, 1f);
            profile.borderAttenuationColor = new Color(0.52f, 0.88f, 0.18f, 1f);
            profile.worldScale = 1f;
            profile.indexOfRefraction = 1.43f;
            profile.primarySmoothnessMultiplier = 1.68f;
            profile.secondarySmoothnessMultiplier = 0.62f;
            profile.lobeMix = 0.28f;
            profile.diffuseShadingPower = 1.38f;
            EditorUtility.SetDirty(profile);
            // A newly created profile has no stable hash until Unity imports it once. HDRP
            // treats hash 0 as the default/invalid profile and the translucent material then
            // evaluates black. Save, synchronously reimport, and use the initialized asset.
            AssetDatabase.SaveAssetIfDirty(profile);
            AssetDatabase.ImportAsset(Generated + "/SnakeDiffusionProfile.asset",
                ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<DiffusionProfileSettings>(Generated + "/SnakeDiffusionProfile.asset");
        }

        private static void CreateHeroObjects(DiffusionProfileSettings snakeDiffusion)
        {
            Texture2D snakeAlbedo = AssetDatabase.LoadAssetAtPath<Texture2D>(Generated + "/SnakeAlbedo.asset") ?? CreateSnakeAlbedoTexture();
            Material snakeBody = CreateLitMaterial(
                "SnakeBodyMaterial", new Color(0.42f, 0.58f, 0.44f, 1f), 0.52f, 0.08f, snakeAlbedo);
            snakeBody.SetMaterialType(MaterialId.LitColoredTranslucent);
            snakeBody.SetFloat("_TransmissionEnable", 1f);
            snakeBody.SetFloat("_SubsurfaceMask", 0.52f);
            snakeBody.SetFloat("_Thickness", 0.54f);
            HDMaterial.SetDiffusionProfile(snakeBody, snakeDiffusion);
            HDMaterial.ValidateMaterial(snakeBody);
            EditorUtility.SetDirty(snakeBody);
            Material eye = CreateLitMaterial(
                "EyeMaterial", new Color(0.94f, 0.97f, 0.91f), 0.68f, 0.20f, null);
            Material pupil = CreateLitMaterial(
                "PupilMaterial", new Color(0.003f, 0.006f, 0.002f), 0.76f, 0.42f, null);

            Texture2D appleAlbedo = CreateAppleDisplayAlbedo();
            Texture2D appleLeafAlbedo = CreateAppleLeafAlbedo();
            ConfigureNormalMapImporter(Root + "/Textures/Apple_Normal.png");
            Texture2D appleNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Textures/Apple_Normal.png");
            Material appleBody = CreateLitMaterial(
                "AppleBodyMaterial", new Color(1.22f, 1.06f, 1.06f), 0.79f, 0.46f, appleAlbedo);
            if (appleNormal != null)
            {
                appleBody.SetTexture("_NormalMap", appleNormal);
                appleBody.SetFloat("_NormalScale", 0.36f);
                HDMaterial.ValidateMaterial(appleBody);
                EditorUtility.SetDirty(appleBody);
            }
            Material appleStem = CreateLitMaterial(
                "AppleStemMaterial", new Color(0.22f, 0.080f, 0.022f), 0.34f, 0.03f, null);
            Material appleLeaf = CreateLitMaterial(
                "AppleLeafMaterial", Color.white, 0.32f, 0.04f, appleLeafAlbedo);
            appleLeaf.SetFloat("_DoubleSidedEnable", 1f);
            appleLeaf.SetFloat("_DoubleSidedNormalMode", 1f);
            HDMaterial.ValidateMaterial(appleLeaf);
            EditorUtility.SetDirty(appleLeaf);

            GameObject snakePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "/Models/SnakeDisplay.fbx");
            if (snakePrefab == null)
                throw new InvalidOperationException("SnakeDisplay.fbx was not imported.");
            GameObject snake = (GameObject)PrefabUtility.InstantiatePrefab(snakePrefab);
            snake.name = "Snake - approved Blender display mesh";
            snake.transform.localScale = Vector3.one * 0.86f;
            snake.transform.position = new Vector3(-4.1f, 0f, -1.75f);
            AssignMaterialsByName(snake, snakeBody, eye, pupil, null, null, null);
            RestOnSurface(snake, SurfaceHeight(-4.1f, -1.75f) + 0.012f);
            CreateSnakeShell(snake, snakeAlbedo);
            // The snake reads as gel without this layer; the caustic only adds a restrained
            // yellow-green modulation inside the otherwise natural soft shadow.
            CreateSnakeCaustics(snake);

            GameObject applePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "/Models/Apple.fbx");
            if (applePrefab == null)
                throw new InvalidOperationException("Apple.fbx was not imported.");
            GameObject apple = (GameObject)PrefabUtility.InstantiatePrefab(applePrefab);
            apple.name = "Apple - approved downloaded Blender mesh";
            apple.transform.localScale = Vector3.one;
            FitModelWidth(apple, 0.72f);
            float appleGround = SurfaceHeight(1.9f, 3.35f);
            apple.transform.position = new Vector3(1.9f, 0f, 3.35f);
            AssignMaterialsByName(apple, null, null, null, appleBody, appleStem, appleLeaf);
            RestOnSurface(apple, appleGround + 0.015f);
            Debug.Log("SNAKE_BOUNDS: " + CombinedBounds(snake));
            Debug.Log("APPLE_BOUNDS: " + CombinedBounds(apple));
        }

        private static void CreateSnakeShell(GameObject snake, Texture2D snakeAlbedo)
        {
            MeshFilter bodyFilter = null;
            foreach (MeshFilter filter in snake.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.gameObject.name.ToLowerInvariant().Contains("body"))
                {
                    bodyFilter = filter;
                    break;
                }
            }
            if (bodyFilter == null || bodyFilter.sharedMesh == null)
                return;

            Mesh sourceMesh = bodyFilter.sharedMesh;

            // A gel object needs actual optical thickness. The opaque/translucent core is
            // slightly smaller than the original body, while the refractive mesh keeps the
            // approved silhouette. This creates a real bright gel rim instead of painting a
            // fake green edge on an otherwise opaque plastic surface.
            Mesh coreMesh = UnityEngine.Object.Instantiate(sourceMesh);
            coreMesh.name = "Snake_Dense_Inner_Core";
            Vector3[] coreVertices = coreMesh.vertices;
            Vector3[] coreNormals = coreMesh.normals;
            float coreInset = 0f;
            for (int i = 0; i < coreVertices.Length && i < coreNormals.Length; i++)
                coreVertices[i] -= coreNormals[i] * coreInset;
            coreMesh.vertices = coreVertices;
            coreMesh.RecalculateBounds();
            AssetDatabase.CreateAsset(coreMesh, Generated + "/SnakeCoreMesh.asset");
            bodyFilter.sharedMesh = coreMesh;
            MeshRenderer bodyRenderer = bodyFilter.GetComponent<MeshRenderer>();
            if (bodyRenderer != null)
                bodyRenderer.shadowCastingMode = ShadowCastingMode.On;

            Mesh shellMesh = UnityEngine.Object.Instantiate(sourceMesh);
            shellMesh.name = "Snake_Gel_Outer_Shell";
            Vector3[] vertices = shellMesh.vertices;
            Vector3[] normals = shellMesh.normals;
            float inflate = shellMesh.bounds.extents.magnitude * 0.0015f;
            for (int i = 0; i < vertices.Length && i < normals.Length; i++)
                vertices[i] += normals[i] * inflate;
            shellMesh.vertices = vertices;
            Vector2[] runtimeUv = sourceMesh.uv2;
            var opticalUv = new Vector2[vertices.Length];
            if (runtimeUv != null && runtimeUv.Length == opticalUv.Length)
            {
                // SnakeRuntime is a continuous length/circumference unwrap authored with the
                // mesh.  Keeping the circumference coordinate is essential for round, local
                // inclusions; a normal-derived scalar would smear them into contour bands.
                Array.Copy(runtimeUv, opticalUv, opticalUv.Length);
            }
            else
            {
                for (int i = 0; i < opticalUv.Length; i++)
                    opticalUv[i] = new Vector2(i / (float)Mathf.Max(1, opticalUv.Length - 1), 0.25f);
            }
            shellMesh.uv = opticalUv;
            coreMesh.uv = opticalUv;
            EditorUtility.SetDirty(coreMesh);
            shellMesh.RecalculateBounds();
            AssetDatabase.CreateAsset(shellMesh, Generated + "/SnakeShellMesh.asset");
            Texture2D opticalDepth = CreateSnakeOpticalDepthTexture();
            if (bodyRenderer != null && bodyRenderer.sharedMaterial != null)
            {
                bodyRenderer.sharedMaterial.SetColor("_BaseColor", Color.white);
                bodyRenderer.sharedMaterial.SetTexture("_BaseColorMap", opticalDepth);
                bodyRenderer.sharedMaterial.SetMaterialType(MaterialId.LitSSS);
                bodyRenderer.sharedMaterial.SetFloat("_TransmissionEnable", 1f);
                bodyRenderer.sharedMaterial.SetFloat("_SubsurfaceMask", 0.42f);
                bodyRenderer.sharedMaterial.SetFloat("_Thickness", 0.46f);
                bodyRenderer.sharedMaterial.SetFloat("_Smoothness", 0.82f);
                bodyRenderer.sharedMaterial.SetFloat("_CoatMask", 0.06f);
                HDMaterial.ValidateMaterial(bodyRenderer.sharedMaterial);
                EditorUtility.SetDirty(bodyRenderer.sharedMaterial);

                // HDRP's screen-space SSS path corrupts the colour of this vertex-deformed
                // mesh (the same asset becomes wine-brown).  Coloured Translucent keeps
                // the approved diffusion profile and thickness transmission without that
                // screen-space dependency.  The optical-depth/Perlin map and outer
                // refractive shell remain identical to the static lookdev model.
                var runtimeBodyMaterial = new Material(bodyRenderer.sharedMaterial)
                {
                    name = "SnakeRuntimeBodyMaterial"
                };
                runtimeBodyMaterial.SetMaterialType(MaterialId.LitColoredTranslucent);
                runtimeBodyMaterial.SetFloat("_TransmissionEnable", 1f);
                runtimeBodyMaterial.SetFloat("_SubsurfaceMask", 0f);
                runtimeBodyMaterial.SetFloat("_Thickness", 0.38f);
                runtimeBodyMaterial.SetFloat("_TransmissionMask", 1f);
                runtimeBodyMaterial.SetFloat("_Smoothness", 0.86f);
                runtimeBodyMaterial.SetFloat("_CoatMask", 0.10f);
                HDMaterial.ValidateMaterial(runtimeBodyMaterial);
                AssetDatabase.CreateAsset(
                    runtimeBodyMaterial,
                    Generated + "/SnakeRuntimeBodyMaterial.mat");
            }

            Shader shader = Shader.Find("HDRP/Lit");
            var shellMaterial = new Material(shader) { name = "SnakeShellMaterial" };
            Texture2D shellNoise = CreateSnakeShellNoiseTexture();
            shellMaterial.SetColor("_BaseColor", new Color(0.58f, 0.96f, 0.34f, 0.090f));
            shellMaterial.SetTexture("_BaseColorMap", shellNoise);
            shellMaterial.SetFloat("_Metallic", 0f);
            shellMaterial.SetFloat("_Smoothness", 0.99f);
            shellMaterial.SetFloat("_CoatMask", 0.46f);
            shellMaterial.SetMaterialType(MaterialId.LitStandard);
            HDMaterial.SetSurfaceType(shellMaterial, true);
            shellMaterial.SetFloat("_BlendMode", 0f);
            shellMaterial.SetFloat("_TransparentDepthPrepassEnable", 0f);
            shellMaterial.SetFloat("_TransparentWritingMotionVec", 1f);
            shellMaterial.SetFloat("_TransparentBackfaceEnable", 0f);
            shellMaterial.SetFloat("_ReceivesSSRTransparent", 1f);
            shellMaterial.SetFloat("_RefractionModel", 3f);
            shellMaterial.SetFloat("_Ior", 1.30f);
            shellMaterial.SetColor("_TransmittanceColor", new Color(0.75f, 0.98f, 0.52f, 1f));
            shellMaterial.SetFloat("_ATDistance", 2.0f);
            shellMaterial.SetFloat("_Thickness", 0.08f);
            shellMaterial.SetFloat("_TransparentSortPriority", 5f);
            HDMaterial.ValidateMaterial(shellMaterial);
            AssetDatabase.CreateAsset(shellMaterial, Generated + "/SnakeShellMaterial.mat");

            var shell = new GameObject("Snake transparent refractive gel shell");
            shell.transform.SetParent(bodyFilter.transform.parent, false);
            shell.transform.localPosition = bodyFilter.transform.localPosition;
            shell.transform.localRotation = bodyFilter.transform.localRotation;
            shell.transform.localScale = bodyFilter.transform.localScale;
            shell.AddComponent<MeshFilter>().sharedMesh = shellMesh;
            MeshRenderer renderer = shell.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = shellMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            renderer.renderingLayerMask = 2u;

        }

        private static Texture2D CreateSnakeOpticalDepthTexture()
        {
            const int width = 256;
            const int height = 512;
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float circumference = y / (float)(height - 1);
                float dorsalDistance = Mathf.Abs(Mathf.DeltaAngle(circumference * 360f, 90f)) / 180f;
                float path = Mathf.Exp(-Square(dorsalDistance / 0.53f));
                float core = path * path * (3f - 2f * path);
                // Optical thickness changes hue and value, but never turns the centre into
                // opaque bottle-green.  The reference is a milky gel: the long path through
                // the crown is denser, while the short path at the silhouette stays lime.
                Color rim = new Color(0.64f, 0.94f, 0.34f, 0.48f);
                Color centre = new Color(0.34f, 0.58f, 0.28f, 0.78f);
                for (int x = 0; x < width; x++)
                {
                    float longitudinal = x / (float)(width - 1);
                    // Continuous anisotropy-corrected Perlin fields.  The circumference
                    // frequency is higher because one U turn spans the whole snake length,
                    // while one V turn spans only the tube circumference.
                    float broad = Fbm(longitudinal * 3.2f + 8.2f, circumference * 15.0f + 19.1f, 4) - 0.5f;
                    float medium = Fbm(longitudinal * 10.5f + 31.7f, circumference * 48.0f + 7.3f, 3) - 0.5f;
                    float variation = broad * 0.20f + medium * 0.085f;
                    Color color = Color.Lerp(rim, centre, core);
                    color.r *= 1f + variation * 1.10f;
                    color.g *= 1f + variation * 0.86f;
                    color.b *= 1f + variation * 1.18f;

                    float fine = Fbm(longitudinal * 58.0f + 13.4f, circumference * 240.0f + 61.8f, 2);
                    float gate = Fbm(longitudinal * 17.0f + 72.1f, circumference * 72.0f + 5.6f, 2);
                    float fineVariation = (fine - 0.5f) * 0.055f;
                    color.r *= 1f + fineVariation;
                    color.g *= 1f + fineVariation * 0.72f;
                    color.b *= 1f + fineVariation * 1.25f;
                    float fleck = Mathf.SmoothStep(0.60f, 0.74f, fine) * Mathf.SmoothStep(0.50f, 0.66f, gate);
                    color = Color.Lerp(color, new Color(0.76f, 0.94f, 0.50f, color.a), fleck * 0.22f);

                    pixels[y * width + x] = color;
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, false)
            {
                name = "Snake_Optical_Depth",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/SnakeOpticalDepth.asset");
            return texture;
        }

        private static Texture2D CreateSnakeShellNoiseTexture()
        {
            const int width = 512;
            const int height = 512;
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = y / (float)(height - 1);
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)(width - 1);
                    float broad = Fbm(u * 4.2f + 5.7f, v * 21.0f + 17.4f, 4) - 0.5f;
                    float fine = Fbm(u * 48.0f + 29.1f, v * 228.0f + 3.8f, 2);
                    float gate = Fbm(u * 19.0f + 81.0f, v * 92.0f + 43.2f, 2);
                    float fleck = Mathf.SmoothStep(0.55f, 0.69f, fine) * Mathf.SmoothStep(0.47f, 0.63f, gate);
                    float alpha = Mathf.Clamp01(0.38f + broad * 0.12f + fleck * 0.62f);
                    float pale = broad * 0.060f + fleck * 0.34f;
                    pixels[y * width + x] = new Color(
                        Mathf.Clamp01(0.80f + pale),
                        1f,
                        Mathf.Clamp01(0.78f + pale * 0.80f),
                        alpha);
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, false)
            {
                name = "Snake_Shell_Continuous_Perlin",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/SnakeShellNoise.asset");
            return texture;
        }

        private static void CreateSnakeInclusions(MeshFilter bodyFilter, Mesh sourceMesh)
        {
            Vector3[] sourceVertices = sourceMesh.vertices;
            Vector3[] sourceNormals = sourceMesh.normals;
            Vector4[] sourceTangents = sourceMesh.tangents;
            Vector2[] runtimeUv = sourceMesh.uv2;
            if (sourceVertices == null || sourceNormals == null || runtimeUv == null ||
                sourceVertices.Length != sourceNormals.Length || sourceVertices.Length != runtimeUv.Length)
                return;

            const int count = 34;
            var vertices = new Vector3[count * 4];
            var normals = new Vector3[count * 4];
            var uv = new Vector2[count * 4];
            var triangles = new int[count * 6];

            for (int inclusionIndex = 0; inclusionIndex < count; inclusionIndex++)
            {
                float jitterU = Hash01(inclusionIndex + 17, 91) - 0.5f;
                float targetU = Mathf.Lerp(0.045f, 0.955f,
                    (inclusionIndex + 0.5f + jitterU * 0.70f) / count);
                float targetV = 0.25f + (Hash01(inclusionIndex + 233, 47) - 0.5f) * 0.30f;

                int nearest = 0;
                float nearestDistance = float.MaxValue;
                for (int vertexIndex = 0; vertexIndex < runtimeUv.Length; vertexIndex++)
                {
                    float du = runtimeUv[vertexIndex].x - targetU;
                    float dv = Mathf.Abs(runtimeUv[vertexIndex].y - targetV);
                    dv = Mathf.Min(dv, 1f - dv);
                    float distance = du * du * 2.5f + dv * dv;
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearest = vertexIndex;
                    }
                }

                Vector3 normal = sourceNormals[nearest].normalized;
                Vector3 tangent = sourceTangents != null && sourceTangents.Length == sourceVertices.Length
                    ? ((Vector3)sourceTangents[nearest]).normalized
                    : Vector3.Cross(normal, Vector3.up).normalized;
                if (tangent.sqrMagnitude < 0.001f)
                    tangent = Vector3.Cross(normal, Vector3.right).normalized;
                Vector3 bitangent = Vector3.Cross(normal, tangent).normalized;
                float radius = Mathf.Lerp(0.008f, 0.014f, Hash01(inclusionIndex + 509, 121));
                Vector3 centre = sourceVertices[nearest] + normal * 0.0045f;

                int vertex = inclusionIndex * 4;
                vertices[vertex] = centre - tangent * radius - bitangent * radius;
                vertices[vertex + 1] = centre + tangent * radius - bitangent * radius;
                vertices[vertex + 2] = centre - tangent * radius + bitangent * radius;
                vertices[vertex + 3] = centre + tangent * radius + bitangent * radius;
                normals[vertex] = normals[vertex + 1] = normals[vertex + 2] = normals[vertex + 3] = normal;
                uv[vertex] = new Vector2(0f, 0f);
                uv[vertex + 1] = new Vector2(1f, 0f);
                uv[vertex + 2] = new Vector2(0f, 1f);
                uv[vertex + 3] = new Vector2(1f, 1f);

                int triangle = inclusionIndex * 6;
                triangles[triangle] = vertex;
                triangles[triangle + 1] = vertex + 1;
                triangles[triangle + 2] = vertex + 2;
                triangles[triangle + 3] = vertex + 1;
                triangles[triangle + 4] = vertex + 3;
                triangles[triangle + 5] = vertex + 2;
            }

            var mesh = new Mesh
            {
                name = "Snake_Soft_Gel_Inclusions",
                vertices = vertices,
                normals = normals,
                uv = uv,
                triangles = triangles
            };
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, Generated + "/SnakeInclusionMesh.asset");

            const int textureSize = 64;
            var texture = new Texture2D(textureSize, textureSize, TextureFormat.RGBA32, true, false)
            {
                name = "Snake_Soft_Inclusion_Disc",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear
            };
            var pixels = new Color[textureSize * textureSize];
            for (int y = 0; y < textureSize; y++)
            {
                for (int x = 0; x < textureSize; x++)
                {
                    float dx = x / (float)(textureSize - 1) - 0.5f;
                    float dy = y / (float)(textureSize - 1) - 0.5f;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = 1f - Mathf.SmoothStep(0.13f, 0.48f, distance);
                    pixels[y * textureSize + x] = new Color(1f, 1f, 1f, alpha * 0.22f);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/SnakeInclusionTexture.asset");

            Shader shader = Shader.Find("HDRP/Lit");
            var material = new Material(shader) { name = "SnakeInclusionMaterial" };
            material.SetColor("_BaseColor", new Color(0.80f, 1.00f, 0.56f, 0.34f));
            material.SetTexture("_BaseColorMap", texture);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Smoothness", 0.72f);
            HDMaterial.SetSurfaceType(material, true);
            material.SetFloat("_BlendMode", 0f);
            material.SetFloat("_TransparentDepthPrepassEnable", 0f);
            material.SetFloat("_TransparentSortPriority", 8f);
            HDMaterial.ValidateMaterial(material);
            AssetDatabase.CreateAsset(material, Generated + "/SnakeInclusionMaterial.mat");

            var go = new GameObject("Snake sparse suspended inclusions");
            go.transform.SetParent(bodyFilter.transform.parent, false);
            go.transform.localPosition = bodyFilter.transform.localPosition;
            go.transform.localRotation = bodyFilter.transform.localRotation;
            go.transform.localScale = bodyFilter.transform.localScale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            renderer.renderingLayerMask = 2u;
        }

        private static Texture2D CreateSnakeAlbedoTexture()
        {
            const int width = 1024;
            const int height = 256;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, false)
            {
                name = "Snake_Albedo",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = y / (float)(height - 1);
                float dorsalDistance = Mathf.Abs(Mathf.DeltaAngle(v * 360f, 90f)) / 180f;
                float sideBand = Mathf.Exp(-Square((dorsalDistance - 0.49f) / 0.23f));
                float dorsal = Mathf.Exp(-Square(dorsalDistance / 0.30f));
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)(width - 1);
                    float cloudy = Fbm(u * 2.0f + 3.8f, v * 4.0f + 17.2f, 4) - 0.5f;
                    float tiny = Hash01(x * 19 + 7, y * 31 + 3);
                    float spot = Mathf.Clamp01((tiny - 0.988f) * 83.4f);
                    Color deepCore = new Color(0.045f, 0.25f, 0.008f, 1f);
                    Color luminousSide = new Color(0.30f, 0.78f, 0.055f, 1f);
                    Color c = Color.Lerp(deepCore, luminousSide, sideBand * 0.92f);
                    float value = 0.94f + cloudy * 0.070f - dorsal * 0.11f + spot * 0.13f;
                    c *= value;
                    c.a = 1f;
                    pixels[y * width + x] = c;
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/SnakeAlbedo.asset");
            return texture;
        }

        private static void CreateSnakeCaustics(GameObject snake)
        {
            MeshFilter bodyFilter = null;
            foreach (MeshFilter filter in snake.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.gameObject.name.ToLowerInvariant().Contains("body"))
                {
                    bodyFilter = filter;
                    break;
                }
            }
            if (bodyFilter == null || bodyFilter.sharedMesh == null)
                return;

            Mesh source = bodyFilter.sharedMesh;
            Vector3[] sourceVertices = source.vertices;
            Vector2[] runtimeUv = source.uv2;
            if (runtimeUv == null || runtimeUv.Length != sourceVertices.Length)
            {
                Debug.LogWarning("Snake caustics skipped: SnakeRuntime UV2 is unavailable.");
                return;
            }

            const int samples = 88;
            var sums = new Vector3[samples];
            var counts = new int[samples];
            for (int i = 0; i < sourceVertices.Length; i++)
            {
                int bin = Mathf.Clamp(Mathf.RoundToInt(runtimeUv[i].x * (samples - 1)), 0, samples - 1);
                sums[bin] += bodyFilter.transform.TransformPoint(sourceVertices[i]);
                counts[bin]++;
            }

            var centers = new Vector3[samples];
            for (int i = 0; i < samples; i++)
            {
                if (counts[i] > 0)
                    centers[i] = sums[i] / counts[i];
                else
                {
                    int previous = i - 1;
                    while (previous >= 0 && counts[previous] == 0) previous--;
                    int next = i + 1;
                    while (next < samples && counts[next] == 0) next++;
                    if (previous >= 0 && next < samples)
                    {
                        float t = (i - previous) / (float)(next - previous);
                        centers[i] = Vector3.Lerp(sums[previous] / counts[previous], sums[next] / counts[next], t);
                    }
                    else if (previous >= 0)
                        centers[i] = sums[previous] / counts[previous];
                    else if (next < samples)
                        centers[i] = sums[next] / counts[next];
                }
            }

            var vertices = new Vector3[samples * 2];
            var uv = new Vector2[samples * 2];
            var triangles = new int[(samples - 1) * 6];
            for (int i = 0; i < samples; i++)
            {
                float u = i / (float)(samples - 1);
                Vector3 before = centers[Mathf.Max(0, i - 1)];
                Vector3 after = centers[Mathf.Min(samples - 1, i + 1)];
                Vector3 tangent = after - before;
                tangent.y = 0f;
                if (tangent.sqrMagnitude < 0.000001f)
                    tangent = Vector3.right;
                tangent.Normalize();
                Vector3 side = new Vector3(-tangent.z, 0f, tangent.x);

                float endFade = Mathf.Clamp01(Mathf.Min(u, 1f - u) / 0.055f);
                float halfWidth = 0.54f * Mathf.Sqrt(endFade);
                Vector3 left = centers[i] - side * halfWidth;
                Vector3 right = centers[i] + side * halfWidth;
                left.y = SurfaceHeight(left.x, left.z) + 0.018f;
                right.y = SurfaceHeight(right.x, right.z) + 0.018f;
                vertices[i * 2] = left;
                vertices[i * 2 + 1] = right;
                uv[i * 2] = new Vector2(u * 3.5f, 0f);
                uv[i * 2 + 1] = new Vector2(u * 3.5f, 1f);

                if (i < samples - 1)
                {
                    int t = i * 6;
                    int v = i * 2;
                    triangles[t] = v;
                    triangles[t + 1] = v + 1;
                    triangles[t + 2] = v + 2;
                    triangles[t + 3] = v + 1;
                    triangles[t + 4] = v + 3;
                    triangles[t + 5] = v + 2;
                }
            }

            var mesh = new Mesh
            {
                name = "Snake_Caustic_Projection",
                vertices = vertices,
                uv = uv,
                triangles = triangles
            };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, Generated + "/SnakeCausticMesh.asset");

            Texture2D texture = CreateCausticTexture();
            Shader shader = Shader.Find("HDRP/Unlit");
            var material = new Material(shader) { name = "SnakeCausticMaterial" };
            HDMaterial.SetSurfaceType(material, true);
            material.SetFloat("_BlendMode", 1f);
            material.SetFloat("_TransparentZWrite", 0f);
            material.SetColor("_UnlitColor", new Color(0.28f, 0.90f, 0.020f, 0.44f));
            material.SetTexture("_UnlitColorMap", texture);
            material.SetColor("_EmissiveColor", new Color(0.80f, 3.20f, 0.12f, 1f));
            material.SetTexture("_EmissiveColorMap", texture);
            material.SetFloat("_EmissiveExposureWeight", 0f);
            material.SetFloat("_AlbedoAffectEmissive", 1f);
            HDMaterial.ValidateMaterial(material);
            AssetDatabase.CreateAsset(material, Generated + "/SnakeCausticMaterial.mat");

            var go = new GameObject("Snake projected caustics - realtime approximation");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            Debug.Log($"CAUSTIC_BOUNDS: {mesh.bounds}");
        }

        private static Texture2D CreateCausticTexture()
        {
            const int width = 1024;
            const int height = 128;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, false)
            {
                name = "Snake_Caustic_Texture",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = y / (float)(height - 1);
                float edge = Mathf.Pow(Mathf.Sin(v * Mathf.PI), 1.35f);
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)(width - 1);
                    float broad = Fbm(u * 3.2f + 11.7f, v * 2.4f + 7.1f, 3);
                    float patches = Fbm(u * 8.0f + 3.5f, v * 4.0f + 19.4f, 3);
                    float alpha = edge * Mathf.Lerp(0.25f, 0.44f, broad) * Mathf.Lerp(0.88f, 1.12f, patches);
                    pixels[y * width + x] = new Color(0.78f, 1f, 0.18f, alpha);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/SnakeCausticTexture.asset");
            return texture;
        }

        private static void ConfigureNormalMapImporter(string path)
        {
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null || importer.textureType == TextureImporterType.NormalMap)
                return;
            importer.textureType = TextureImporterType.NormalMap;
            importer.sRGBTexture = false;
            importer.mipmapEnabled = true;
            importer.SaveAndReimport();
        }

        private static Texture2D CreateAppleDisplayAlbedo()
        {
            string path = Root + "/Textures/Apple_Albedo.png";
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                throw new InvalidOperationException("Apple albedo texture was not imported.");
            bool changed = importer.textureType != TextureImporterType.Default ||
                           !importer.sRGBTexture || !importer.isReadable || !importer.mipmapEnabled;
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = true;
            importer.isReadable = true;
            importer.mipmapEnabled = true;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.maxTextureSize = 2048;
            if (changed)
                importer.SaveAndReimport();

            Texture2D source = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Color[] sourcePixels = source.GetPixels();
            var texture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, true, false)
            {
                name = "Apple_Display_Albedo",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            var pixels = new Color[sourcePixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color s = sourcePixels[i];
                float liftedRed = Mathf.Lerp(s.r, Mathf.Sqrt(Mathf.Max(0f, s.r)), 0.50f);
                Color c = new Color(
                    Mathf.Clamp01(0.035f + liftedRed * 0.995f),
                    Mathf.Clamp01(s.g * 0.78f + liftedRed * 0.025f),
                    Mathf.Clamp01(s.b * 0.78f + liftedRed * 0.015f),
                    s.a);
                pixels[i] = c;
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/AppleDisplayAlbedo.asset");
            return texture;
        }

        private static Texture2D CreateAppleLeafAlbedo()
        {
            const int width = 512;
            const int height = 256;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true, false)
            {
                name = "Apple_Leaf_Subtle_Albedo",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = y / (float)(height - 1);
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)(width - 1);
                    float broad = Fbm(u * 3.4f + 8.2f, v * 3.4f + 21.7f, 4) - 0.5f;
                    float fine = Fbm(u * 18.0f + 43.1f, v * 18.0f + 5.6f, 2) - 0.5f;
                    float variation = broad * 0.20f + fine * 0.055f;
                    pixels[y * width + x] = new Color(
                        Mathf.Clamp01(0.20f * (1f + variation * 0.80f)),
                        Mathf.Clamp01(0.49f * (1f + variation)),
                        Mathf.Clamp01(0.070f * (1f + variation * 0.65f)),
                        1f);
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, Generated + "/AppleLeafAlbedo.asset");
            return texture;
        }

        private static void FitModelWidth(GameObject model, float targetWidth)
        {
            Bounds bounds = CombinedBounds(model);
            float width = Mathf.Max(bounds.size.x, bounds.size.z);
            if (width > 0.00001f)
                model.transform.localScale *= targetWidth / width;
        }

        private static void RestOnSurface(GameObject model, float surfaceY)
        {
            Bounds bounds = CombinedBounds(model);
            model.transform.position += Vector3.up * (surfaceY - bounds.min.y);
        }

        private static Bounds CombinedBounds(GameObject model)
        {
            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                return new Bounds(model.transform.position, Vector3.zero);
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);
            return bounds;
        }

        private static Material CreateLitMaterial(
            string name, Color color, float smoothness, float coat, Texture baseMap)
        {
            Shader shader = Shader.Find("HDRP/Lit");
            if (shader == null)
                throw new InvalidOperationException("HDRP/Lit shader was not found.");
            var material = new Material(shader) { name = name };
            material.SetColor("_BaseColor", color);
            if (baseMap != null)
                material.SetTexture("_BaseColorMap", baseMap);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_CoatMask", coat);
            HDMaterial.ValidateMaterial(material);
            AssetDatabase.CreateAsset(material, Generated + "/" + name + ".mat");
            return material;
        }

        private static void AssignMaterialsByName(
            GameObject root,
            Material snakeBody,
            Material eye,
            Material pupil,
            Material appleBody,
            Material appleStem,
            Material appleLeaf)
        {
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                string lower = renderer.gameObject.name.ToLowerInvariant();
                Material material = null;
                if (lower.Contains("pupil")) material = pupil;
                else if (lower.Contains("eye")) material = eye;
                else if (snakeBody != null && (lower.Contains("snake") || lower.Contains("body"))) material = snakeBody;
                else if (lower.Contains("stem")) material = appleStem;
                else if (lower.Contains("leaf")) material = appleLeaf;
                else if (appleBody != null && (lower.Contains("apple") || lower.Contains("body"))) material = appleBody;

                if (material != null)
                    renderer.sharedMaterial = material;
                if (snakeBody != null)
                    renderer.renderingLayerMask = 2u;
                if (lower.Contains("leaf"))
                    renderer.transform.localScale *= 1.45f;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            }
        }

        private static void CreateLighting()
        {
            var go = new GameObject("Warm Sun - soft shadows");
            go.transform.rotation = Quaternion.Euler(48f, 145f, 0f);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.lightUnit = LightUnit.Lux;
            light.intensity = 52000f;
            light.useColorTemperature = true;
            light.colorTemperature = 5100f;
            light.color = new Color(1f, 0.98f, 0.92f);
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 0.68f;
            light.shadowBias = 0.035f;
            light.shadowNormalBias = 0.35f;
            light.renderingLayerMask = -1;

            HDAdditionalLightData hd = go.GetComponent<HDAdditionalLightData>();
            if (hd == null)
                hd = go.AddComponent<HDAdditionalLightData>();
            hd.SetLightLayer(
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.Everything,
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.Everything);
            hd.angularDiameter = 14.0f;
            hd.shadowDimmer = 0.92f;
            hd.volumetricDimmer = 0f;
            RenderSettings.sun = light;

            var fillGo = new GameObject("Sky Fill - no shadow");
            fillGo.transform.rotation = Quaternion.Euler(26f, -35f, 0f);
            Light fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.lightUnit = LightUnit.Lux;
            fill.intensity = 36000f;
            fill.useColorTemperature = true;
            fill.colorTemperature = 7000f;
            fill.color = new Color(0.88f, 0.93f, 1f);
            fill.shadows = LightShadows.None;
            fill.renderingLayerMask = -1;
            HDAdditionalLightData fillHd = fillGo.GetComponent<HDAdditionalLightData>();
            if (fillHd == null)
                fillHd = fillGo.AddComponent<HDAdditionalLightData>();
            fillHd.SetLightLayer(
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.Everything,
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.Everything);
            fillHd.volumetricDimmer = 0f;

            var rimGo = new GameObject("Snake transmission rim - snake layer only");
            rimGo.transform.rotation = Quaternion.Euler(18f, -28f, 0f);
            Light rim = rimGo.AddComponent<Light>();
            rim.type = LightType.Directional;
            rim.lightUnit = LightUnit.Lux;
            rim.intensity = 22000f;
            rim.useColorTemperature = true;
            rim.colorTemperature = 4700f;
            rim.color = new Color(0.76f, 1f, 0.52f);
            rim.shadows = LightShadows.None;
            rim.renderingLayerMask = 2;
            HDAdditionalLightData rimHd = rimGo.GetComponent<HDAdditionalLightData>();
            if (rimHd == null)
                rimHd = rimGo.AddComponent<HDAdditionalLightData>();
            rimHd.SetLightLayer(
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.RenderingLayer2,
                UnityEngine.Rendering.HighDefinition.RenderingLayerMask.Everything);
            rimHd.volumetricDimmer = 0f;
        }

        private static void CreateVolume(DiffusionProfileSettings snakeDiffusion)
        {
            var go = new GameObject("Global LookDev Volume");
            Volume volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 100f;

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "LookDevVolume";
            AssetDatabase.CreateAsset(profile, Generated + "/LookDevVolume.asset");
            volume.sharedProfile = profile;

            DiffusionProfileList diffusionProfiles = profile.Add<DiffusionProfileList>(true);
            diffusionProfiles.diffusionProfiles.Override(new[] { snakeDiffusion });

            VisualEnvironment environment = profile.Add<VisualEnvironment>(true);
            environment.skyType.Override((int)SkyType.Gradient);
            environment.skyAmbientMode.Override(SkyAmbientMode.Dynamic);

            GradientSky sky = profile.Add<GradientSky>(true);
            sky.top.Override(new Color(0.075f, 0.055f, 0.035f));
            sky.middle.Override(new Color(0.38f, 0.255f, 0.135f));
            sky.bottom.Override(new Color(0.19f, 0.115f, 0.060f));
            sky.gradientDiffusion.Override(2.4f);
            sky.multiplier.Override(0.90f);

            Exposure exposure = profile.Add<Exposure>(true);
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(11.85f);
            exposure.compensation.Override(0f);

            Tonemapping tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            WhiteBalance whiteBalance = profile.Add<WhiteBalance>(true);
            whiteBalance.temperature.Override(2f);
            whiteBalance.tint.Override(1f);

            ColorAdjustments color = profile.Add<ColorAdjustments>(true);
            color.postExposure.Override(0.10f);
            color.contrast.Override(3f);
            color.saturation.Override(-10f);

            ScreenSpaceAmbientOcclusion ao = profile.Add<ScreenSpaceAmbientOcclusion>(true);
            ao.intensity.Override(0.46f);
            ao.directLightingStrength.Override(0.08f);
            ao.radius.Override(0.38f);
            ao.temporalAccumulation.Override(false);
            ao.blurSharpness.Override(0.35f);

            ScreenSpaceRefraction refraction = profile.Add<ScreenSpaceRefraction>(true);
            refraction.screenFadeDistance.Override(0.035f);

            Vignette vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.12f);
            vignette.smoothness.Override(0.42f);

            // VolumeProfile.Add creates managed component objects, but a profile built by an
            // editor script does not persist them automatically as nested assets.  Without
            // this step the live render looks correct while reopening the saved scene loses
            // exposure, ACES and diffusion profiles entirely.
            foreach (VolumeComponent component in profile.components)
            {
                component.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector;
                if (!AssetDatabase.Contains(component))
                    AssetDatabase.AddObjectToAsset(component, profile);
                EditorUtility.SetDirty(component);
            }
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
        }

        private static Camera CreateCamera()
        {
            var go = new GameObject("LookDev Camera");
            Camera camera = go.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 8.15f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.depth = 10f;
            camera.transform.position = new Vector3(0f, 17.0f, -2.55f);
            camera.transform.rotation = Quaternion.LookRotation(new Vector3(0f, -0.05f, 0.15f) - camera.transform.position, Vector3.up);

            HDAdditionalCameraData hd = go.GetComponent<HDAdditionalCameraData>();
            if (hd == null)
                hd = go.AddComponent<HDAdditionalCameraData>();
            hd.clearColorMode = HDAdditionalCameraData.ClearColorMode.Sky;
            hd.antialiasing = HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            hd.SMAAQuality = HDAdditionalCameraData.SMAAQualityLevel.High;
            hd.dithering = true;
            hd.stopNaNs = true;
            return camera;
        }

        private static void CreateScoreUI(Camera camera)
        {
            var canvasGo = new GameObject("HUD Canvas");
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            canvas.sortingOrder = 50;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();

            var textGo = new GameObject("Score");
            textGo.transform.SetParent(canvasGo.transform, false);
            RectTransform rect = textGo.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(48f, -52f);
            rect.sizeDelta = new Vector2(360f, 80f);

            Text text = textGo.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.text = "Счёт 8";
            text.fontSize = 37;
            text.fontStyle = FontStyle.Normal;
            text.alignment = TextAnchor.UpperLeft;
            text.color = Color.white;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;

            Outline outline = textGo.AddComponent<Outline>();
            outline.effectColor = new Color(0.12f, 0.075f, 0.035f, 0.75f);
            outline.effectDistance = new Vector2(1f, -1f);
        }

        private static void RenderMaterialCloseup(Camera camera, string filename)
        {
            Vector3 originalPosition = camera.transform.position;
            Quaternion originalRotation = camera.transform.rotation;
            float originalSize = camera.orthographicSize;
            GameObject hud = GameObject.Find("HUD Canvas");
            bool hudActive = hud != null && hud.activeSelf;
            if (hud != null)
                hud.SetActive(false);

            Vector3 target = new Vector3(-4.1f, 0.20f, -1.65f);
            camera.orthographicSize = 3.25f;
            camera.transform.position = target + new Vector3(0f, 17.0f, -2.70f);
            camera.transform.rotation = Quaternion.LookRotation(target - camera.transform.position, Vector3.up);
            RenderStill(camera, filename);

            camera.transform.position = originalPosition;
            camera.transform.rotation = originalRotation;
            camera.orthographicSize = originalSize;
            if (hud != null)
                hud.SetActive(hudActive);
        }

        private static void RenderRuntimeMaterialCloseup(Camera camera, string filename)
        {
            GameObject snake = GameObject.Find("Snake - approved Blender display mesh");
            Material runtimeMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                Generated + "/SnakeRuntimeBodyMaterial.mat");
            if (snake == null || runtimeMaterial == null)
                return;

            MeshRenderer bodyRenderer = null;
            foreach (MeshRenderer renderer in snake.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer.name.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bodyRenderer = renderer;
                    break;
                }
            }
            if (bodyRenderer == null)
                return;

            Material original = bodyRenderer.sharedMaterial;
            bodyRenderer.sharedMaterial = runtimeMaterial;
            RenderMaterialCloseup(camera, filename);
            bodyRenderer.sharedMaterial = original;
        }

        private static void RenderAppleCloseup(Camera camera, string filename)
        {
            Vector3 originalPosition = camera.transform.position;
            Quaternion originalRotation = camera.transform.rotation;
            float originalSize = camera.orthographicSize;
            GameObject hud = GameObject.Find("HUD Canvas");
            bool hudActive = hud != null && hud.activeSelf;
            if (hud != null)
                hud.SetActive(false);

            Vector3 target = new Vector3(1.9f, 0.48f, 3.35f);
            camera.orthographicSize = 1.38f;
            camera.transform.position = target + new Vector3(0f, 12.0f, -2.0f);
            camera.transform.rotation = Quaternion.LookRotation(target - camera.transform.position, Vector3.up);
            RenderStill(camera, filename);

            camera.transform.position = originalPosition;
            camera.transform.rotation = originalRotation;
            camera.orthographicSize = originalSize;
            if (hud != null)
                hud.SetActive(hudActive);
        }

        private static void RenderStill(Camera camera, string filename)
        {
            const int width = 1920;
            const int height = 1080;
            string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Captures", filename);

            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf)
            {
                name = "LookDev_Still_RT",
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            rt.Create();
            camera.targetTexture = rt;

            camera.Render();
            camera.Render();

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var screenshot = new Texture2D(width, height, TextureFormat.RGB24, false, false);
            screenshot.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            screenshot.Apply(false, false);
            File.WriteAllBytes(path, screenshot.EncodeToPNG());

            RenderTexture.active = previous;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(screenshot);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            Debug.Log("LOOKDEV_SCREENSHOT: " + path);
        }

        private static List<Vector2> BuildTrailPoints()
        {
            var points = new List<Vector2>();
            Vector2 center = new Vector2(-4.0f, -1.55f);
            for (int i = 0; i <= 62; i++)
            {
                float t = i / 62f;
                float angle = Mathf.Lerp(-38f, 264f, t) * Mathf.Deg2Rad;
                float radiusX = Mathf.Lerp(3.15f, 2.72f, t);
                float radiusZ = Mathf.Lerp(2.70f, 2.38f, t);
                float wobble = Mathf.Sin(t * Mathf.PI * 2.2f) * 0.11f;
                points.Add(center + new Vector2(Mathf.Cos(angle) * (radiusX + wobble), Mathf.Sin(angle) * (radiusZ + wobble)));
            }
            return points;
        }

        private static float DistanceToTrail(Vector2 point)
        {
            float min = float.MaxValue;
            for (int i = 0; i < Trail.Count - 1; i++)
            {
                Vector2 a = Trail[i];
                Vector2 b = Trail[i + 1];
                Vector2 ab = b - a;
                float denominator = Vector2.Dot(ab, ab);
                float t = denominator > 0.000001f ? Mathf.Clamp01(Vector2.Dot(point - a, ab) / denominator) : 0f;
                min = Mathf.Min(min, Vector2.Distance(point, a + ab * t));
            }
            return min;
        }

        private static float RoughTrailDistance(float x, float z)
        {
            float distance = DistanceToTrail(new Vector2(x, z));
            float brokenEdge = (Fbm(x * 2.7f + 31.2f, z * 2.7f + 6.8f, 3) - 0.5f) * 0.13f;
            float grains = (Fbm(x * 7.5f + 9.1f, z * 7.5f + 23.5f, 2) - 0.5f) * 0.045f;
            return Mathf.Max(0f, distance + brokenEdge + grains);
        }

        private static float Fbm(float x, float y, int octaves)
        {
            float sum = 0f;
            float amplitude = 0.5f;
            float total = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += Mathf.PerlinNoise(x, y) * amplitude;
                total += amplitude;
                x = x * 2.03f + 17.13f;
                y = y * 2.03f + 9.37f;
                amplitude *= 0.5f;
            }
            return sum / total;
        }

        private static float Hash01(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0x00FFFFFF) / 16777215f;
            }
        }

        private static float Square(float value) => value * value;
    }
}
