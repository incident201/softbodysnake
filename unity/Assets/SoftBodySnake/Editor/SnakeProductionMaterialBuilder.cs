using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Owns the production-only snake materials. These assets are intentionally
    /// independent from VisualSliceBuilder and can be rebuilt without touching
    /// the retired lookdev snake.
    /// </summary>
    public static class SnakeProductionMaterialBuilder
    {
        public const string MaterialFolder = "Assets/SoftBodySnake/Materials/Production";
        public const string CoreMaterialPath = MaterialFolder + "/SnakeGelCoreMaterial.mat";
        public const string VariationTexturePath = MaterialFolder + "/SnakeGelInternalVariation.png";
        public const string CoreAlbedoTexturePath = MaterialFolder + "/SnakeGelCoreAlbedo.png";
        public const string EdgeScatterTexturePath = MaterialFolder + "/SnakeGelEdgeScatter.png";
        public const string ThicknessTexturePath = MaterialFolder + "/SnakeGelOpticalThickness.png";
        private const int TextureSize = 256;

        [MenuItem("Soft Body Snake/Materials/Rebuild Production Snake Gel")]
        public static void RebuildFromMenu()
        {
            EnsureProductionAssets(true);
            Selection.activeObject = AssetDatabase.LoadAssetAtPath<Material>(CoreMaterialPath);
        }

        public static void RunBatch()
        {
            EnsureProductionAssets(true);
            Debug.Log("SOFTBODY_SNAKE_GEL_MATERIALS_COMPLETE");
        }

        public static void EnsureProductionAssets(bool forceTexture = false)
        {
            EnsureFolder("Assets/SoftBodySnake/Materials");
            EnsureFolder(MaterialFolder);

            if (forceTexture ||
                AssetDatabase.LoadAssetAtPath<Texture2D>(VariationTexturePath) == null ||
                AssetDatabase.LoadAssetAtPath<Texture2D>(CoreAlbedoTexturePath) == null ||
                AssetDatabase.LoadAssetAtPath<Texture2D>(EdgeScatterTexturePath) == null ||
                AssetDatabase.LoadAssetAtPath<Texture2D>(ThicknessTexturePath) == null)
                CreateVariationTexture();

            Shader coreShader = Shader.Find("HDRP/Lit");
            if (coreShader == null)
                throw new InvalidOperationException("HDRP/Lit was not found for the production gel core.");

            Texture2D coreAlbedo = AssetDatabase.LoadAssetAtPath<Texture2D>(CoreAlbedoTexturePath);
            Texture2D edgeScatter = AssetDatabase.LoadAssetAtPath<Texture2D>(EdgeScatterTexturePath);
            Material core = LoadOrCreate(CoreMaterialPath, coreShader, "SnakeGelCoreMaterial");
            core.SetMaterialType(MaterialId.LitStandard);
            HDMaterial.SetSurfaceType(core, true);
            core.SetColor("_BaseColor", Color.white);
            core.SetTexture("_BaseColorMap", coreAlbedo);
            core.SetTexture("_MainTex", coreAlbedo);
            core.SetFloat("_UVBase", 3f);
            core.SetColor("_UVMappingMask", new Color(0f, 0f, 0f, 1f));
            core.SetFloat("_Metallic", 0f);
            core.SetFloat("_Smoothness", 0.965f);
            core.SetFloat("_CoatMask", 0.025f);
            core.SetFloat("_TransmissionEnable", 0f);
            core.SetFloat("_SubsurfaceMask", 0f);
            core.SetFloat("_BlendMode", 0f);
            core.SetFloat("_TransparentDepthPrepassEnable", 1f);
            core.SetFloat("_TransparentDepthPostpassEnable", 0f);
            core.SetFloat("_TransparentBackfaceEnable", 1f);
            core.SetFloat("_TransparentWritingMotionVec", 1f);
            core.SetFloat("_EnableBlendModePreserveSpecularLighting", 1f);
            core.SetFloat("_ReceivesSSRTransparent", 1f);
            // Keep the visible surface in HDRP's normal transparent Forward
            // path. Recursive Rendering is an independent replacement pass in
            // HDRP and therefore cannot share the same object with ray-traced
            // coloured shadows. The FEM-updated UV4 channel carries our stable
            // circular optical-depth approximation instead.
            core.SetFloat("_RayTracing", 0f);
            core.SetFloat("_RayTracingTexFilteringScale", 0.10f);
            core.SetFloat("_RefractionModel", 2f); // Sphere
            core.SetFloat("_Ior", 1.31f);
            // The refracted background is warm orange sand. Selective green
            // transmission prevents it from turning the gel brown while the
            // fairly short attenuation distance keeps the result gummy rather
            // than clear glass.
            core.SetColor("_TransmittanceColor", new Color(0.38f, 0.94f, 0.14f, 1f));
            core.SetFloat("_ATDistance", 0.50f);
            core.SetTexture("_ThicknessMap", null);
            core.SetFloat("_Thickness", 0.55f);
            core.SetVector("_ThicknessRemap", new Vector4(0f, 1f, 0f, 0f));
            core.SetFloat("_DoubleSidedEnable", 1f);
            core.SetFloat("_DoubleSidedNormalMode", 0f);
            core.SetFloat("_CullMode", 0f);
            core.SetFloat("_CullModeForward", 0f);
            core.SetFloat("_TransparentCullMode", 0f);
            core.doubleSidedGI = true;
            // Do not inject light into the material. Direct, transmitted and
            // shadow rays must all remain energy-conserving DXR lighting.
            core.SetTexture("_EmissiveColorMap", edgeScatter);
            core.SetColor("_EmissiveColorLDR", Color.black);
            core.SetFloat("_UseEmissiveIntensity", 0f);
            core.SetFloat("_EmissiveIntensityUnit", 0f);
            core.SetFloat("_EmissiveIntensity", 0f);
            core.SetColor("_EmissiveColor", Color.black);
            core.SetFloat("_EmissiveExposureWeight", 0f);
            core.SetFloat("_AlbedoAffectEmissive", 0f);
            core.SetFloat("_TransparentSortPriority", 0f);
            core.renderQueue = 3000;
            core.enableInstancing = false;
            HDMaterial.ValidateMaterial(core);
            // HDRP validation can rebuild keyword/property state. Re-assert the
            // production optical-depth channel afterwards so the player samples
            // Mesh.uv4 (TEXCOORD3), not the template mesh's ordinary surface UV.
            core.SetFloat("_UVBase", 3f);
            core.SetColor("_UVMappingMask", new Color(0f, 0f, 0f, 1f));
            core.SetFloat("_UVEmissive", 3f);
            core.SetColor("_UVMappingMaskEmissive", new Color(0f, 0f, 0f, 1f));
            core.SetFloat("_RayTracing", 0f);
            core.SetFloat("_RefractionModel", 2f);
            core.SetFloat("_DoubleSidedEnable", 1f);
            core.SetShaderPassEnabled("RayTracingPrepass", false);
            core.renderQueue = 3000;
            EditorUtility.SetDirty(core);

            AssetDatabase.SaveAssets();
        }

        private static Material LoadOrCreate(string path, Shader shader, string name)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(material, path);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
            }
            return material;
        }

        private static void CreateVariationTexture()
        {
            var pixels = new Color[TextureSize * TextureSize];
            var dark = new float[pixels.Length];
            var light = new float[pixels.Length];
            var random = new System.Random(0x51A6E1);

            AddSpecks(dark, random, 22, 1.2f, 2.6f, 0.55f, 1.0f);
            AddSpecks(light, random, 13, 1.0f, 2.0f, 0.35f, 0.78f);

            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    float u = x / (float)TextureSize;
                    float v = y / (float)TextureSize;
                    float broad = PeriodicValueNoise(u, v, 4, 0x2B7);
                    broad = Mathf.Lerp(broad, PeriodicValueNoise(u, v, 7, 0x7C1), 0.28f);
                    float medium = PeriodicValueNoise(u, v, 13, 0xA13);
                    medium = Mathf.Lerp(medium, PeriodicValueNoise(u, v, 19, 0xD45), 0.32f);
                    int index = y * TextureSize + x;
                    pixels[index] = new Color(
                        Mathf.Clamp01(broad),
                        Mathf.Clamp01(medium),
                        Mathf.Clamp01(dark[index]),
                        Mathf.Clamp01(light[index]));
                }
            }

            var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true, true)
            {
                name = "SnakeGelInternalVariation",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2
            };
            texture.SetPixels(pixels);
            texture.Apply(true, false);

            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string absolutePath = Path.Combine(projectRoot, VariationTexturePath);
            File.WriteAllBytes(absolutePath, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(VariationTexturePath, ImportAssetOptions.ForceSynchronousImport);

            if (AssetImporter.GetAtPath(VariationTexturePath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.mipmapEnabled = true;
                importer.mipMapsPreserveCoverage = false;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 2;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            CreateCoreAlbedoTexture(pixels, projectRoot);
            CreateEdgeScatterTexture(pixels, projectRoot);
            CreateThicknessTexture(pixels, projectRoot);
        }

        private static void CreateCoreAlbedoTexture(Color[] variation, string projectRoot)
        {
            var albedoPixels = new Color[variation.Length];
            // Alpha is a pre-integrated Beer-Lambert-like scattered fraction
            // for a circular chord. It deliberately leaves only a soft trace
            // of the refracted sand: gummy gel is translucent, not clear glass.
            Color edge = new Color(0.50f, 0.91f, 0.13f, 1f);
            Color core = new Color(0.17f, 0.52f, 0.045f, 1f);
            for (int y = 0; y < TextureSize; y++)
            {
                float ndotv = y / (float)(TextureSize - 1);
                float opticalDepth = Mathf.Pow(ndotv, 0.72f);
                for (int x = 0; x < TextureSize; x++)
                {
                    int index = y * TextureSize + x;
                    Color data = variation[index];
                    Color color = Color.Lerp(edge, core, opticalDepth);
                    float density = 1f + (data.r * 2f - 1f) * 0.08f +
                                    (data.g * 2f - 1f) * 0.035f;
                    color *= density * (1f - data.b * 0.10f);
                    color = Color.Lerp(color, edge * 1.05f, data.a * 0.065f);
                    // Alpha represents the scattered (non-ballistic) fraction;
                    // the remaining fraction uses the same DXR transmittance in
                    // camera and colored-shadow rays. The thick centre scatters
                    // more, but never becomes an opaque shadow caster.
                    float opticalPath = 0.96f + 0.72f * ndotv;
                    float absorptionDensity = 1f + (data.r * 2f - 1f) * 0.08f +
                                              (data.g * 2f - 1f) * 0.035f +
                                              data.b * 0.08f;
                    color.a = Mathf.Clamp01(1f - Mathf.Exp(-opticalPath * absorptionDensity));
                    albedoPixels[index] = color;
                }
            }

            var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true, false)
            {
                name = "SnakeGelCoreAlbedo",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2
            };
            texture.SetPixels(albedoPixels);
            texture.Apply(true, false);
            string absolutePath = Path.Combine(projectRoot, CoreAlbedoTexturePath);
            File.WriteAllBytes(absolutePath, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(CoreAlbedoTexturePath, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(CoreAlbedoTexturePath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.mipmapEnabled = true;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 2;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }
        }

        private static void CreateEdgeScatterTexture(Color[] variation, string projectRoot)
        {
            var scatterPixels = new Color[variation.Length];
            for (int y = 0; y < TextureSize; y++)
            {
                float ndotv = y / (float)(TextureSize - 1);
                float edgeScatter = 0.42f + 0.58f * Mathf.Pow(1f - ndotv, 1.10f);
                for (int x = 0; x < TextureSize; x++)
                {
                    int index = y * TextureSize + x;
                    Color data = variation[index];
                    float softVariation = 0.94f + data.r * 0.08f + data.g * 0.025f;
                    float value = Mathf.Clamp01(edgeScatter * softVariation);
                    scatterPixels[index] = new Color(value, value, value, 1f);
                }
            }

            var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGB24, true, true)
            {
                name = "SnakeGelEdgeScatter",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2
            };
            texture.SetPixels(scatterPixels);
            texture.Apply(true, false);
            string absolutePath = Path.Combine(projectRoot, EdgeScatterTexturePath);
            File.WriteAllBytes(absolutePath, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(EdgeScatterTexturePath, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(EdgeScatterTexturePath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.None;
                importer.mipmapEnabled = true;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 2;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }
        }

        private static void CreateThicknessTexture(Color[] variation, string projectRoot)
        {
            var thicknessPixels = new Color[variation.Length];
            for (int y = 0; y < TextureSize; y++)
            {
                // For a circular cross-section viewed from above, the chord
                // through the gel is 2R*NdotV. UV4.y is the deformed NdotV.
                float ndotv = y / (float)(TextureSize - 1);
                for (int x = 0; x < TextureSize; x++)
                {
                    int index = y * TextureSize + x;
                    Color data = variation[index];
                    float density = 0.95f + data.r * 0.08f + data.g * 0.025f + data.b * 0.04f;
                    float value = Mathf.Clamp01(ndotv * density);
                    thicknessPixels[index] = new Color(value, value, value, 1f);
                }
            }

            var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGB24, true, true)
            {
                name = "SnakeGelOpticalThickness",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2
            };
            texture.SetPixels(thicknessPixels);
            texture.Apply(true, false);
            string absolutePath = Path.Combine(projectRoot, ThicknessTexturePath);
            File.WriteAllBytes(absolutePath, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(ThicknessTexturePath, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(ThicknessTexturePath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.None;
                importer.mipmapEnabled = true;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 2;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }
        }

        private static void AddSpecks(
            float[] destination,
            System.Random random,
            int count,
            float minimumRadius,
            float maximumRadius,
            float minimumStrength,
            float maximumStrength)
        {
            for (int speck = 0; speck < count; speck++)
            {
                float cx = (float)random.NextDouble() * TextureSize;
                float cy = (float)random.NextDouble() * TextureSize;
                float radius = Mathf.Lerp(minimumRadius, maximumRadius, (float)random.NextDouble());
                float strength = Mathf.Lerp(minimumStrength, maximumStrength, (float)random.NextDouble());
                int reach = Mathf.CeilToInt(radius * 3f);
                for (int oy = -reach; oy <= reach; oy++)
                {
                    for (int ox = -reach; ox <= reach; ox++)
                    {
                        float distanceSquared = ox * ox + oy * oy;
                        float contribution = strength * Mathf.Exp(-distanceSquared / (2f * radius * radius));
                        int x = PositiveModulo(Mathf.RoundToInt(cx) + ox, TextureSize);
                        int y = PositiveModulo(Mathf.RoundToInt(cy) + oy, TextureSize);
                        int index = y * TextureSize + x;
                        destination[index] = Mathf.Max(destination[index], contribution);
                    }
                }
            }
        }

        private static float PeriodicValueNoise(float u, float v, int cells, int seed)
        {
            float px = u * cells;
            float py = v * cells;
            int x0 = Mathf.FloorToInt(px);
            int y0 = Mathf.FloorToInt(py);
            int x1 = (x0 + 1) % cells;
            int y1 = (y0 + 1) % cells;
            x0 = PositiveModulo(x0, cells);
            y0 = PositiveModulo(y0, cells);
            float tx = Smooth(px - Mathf.Floor(px));
            float ty = Smooth(py - Mathf.Floor(py));
            float a = Mathf.Lerp(Hash01(x0, y0, seed), Hash01(x1, y0, seed), tx);
            float b = Mathf.Lerp(Hash01(x0, y1, seed), Hash01(x1, y1, seed), tx);
            return Mathf.Lerp(a, b, ty);
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint value = (uint)x * 0x1f1f1f1fu ^ (uint)y * 0x6d2b79f5u ^ (uint)seed;
                value ^= value >> 16;
                value *= 0x7feb352d;
                value ^= value >> 15;
                value *= 0x846ca68b;
                value ^= value >> 16;
                return (value & 0x00ffffff) / 16777215f;
            }
        }

        private static float Smooth(float value) => value * value * (3f - 2f * value);

        private static int PositiveModulo(int value, int modulus)
        {
            int result = value % modulus;
            return result < 0 ? result + modulus : result;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;
            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
                throw new InvalidOperationException("Invalid asset folder: " + path);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
