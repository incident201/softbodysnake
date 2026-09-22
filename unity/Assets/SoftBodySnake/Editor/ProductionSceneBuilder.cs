using System;
using System.IO;
using System.Reflection;
using SoftBodySnake.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Creates the production-facing playable scene. The retired lookdev scene
    /// still supplies the authored environment, but production snake materials
    /// are owned independently by SnakeProductionMaterialBuilder.
    /// </summary>
    public static class ProductionSceneBuilder
    {
        private const string Root = "Assets/SoftBodySnake";
        private const string Generated = Root + "/Generated";
        private const string LookDevScene = Root + "/Scenes/VisualSliceLookDev.unity";
        private const string GameScene = Root + "/Scenes/Game.unity";
        private const string RuntimeTemplate = Root + "/Models/SnakeRuntimeTemplate.fbx";
        private const string ProductionVolume =
            "Assets/SoftBodySnake/Materials/Production/ProductionGameVolume.asset";

        private const float FieldWidth = 32f;
        private const float FieldDepth = 18f;
        private static readonly Vector2 ArenaMinimum = new Vector2(-13.9f, -7.65f);
        private static readonly Vector2 ArenaMaximum = new Vector2(13.9f, 7.65f);

        [MenuItem("Soft Body Snake/Build Production Game Scene")]
        public static void BuildProductionScene()
        {
            SnakeProductionMaterialBuilder.EnsureProductionAssets(true);
            VisualSliceBuilder.EnsureRuntimeSandAssets();
            RequireAsset(LookDevScene, "Build HDRP LookDev first (Soft Body Snake/Build HDRP LookDev).");
            RequireAsset(RuntimeTemplate, "The approved Blender runtime template is missing.");
            RequireAsset(VisualSliceBuilder.RuntimeSandMaterialPath, "The clean runtime sand material is missing.");
            RequireAsset(VisualSliceBuilder.RuntimeSandMeshPath, "The clean runtime sand mesh is missing.");
            RequireAsset(SnakeProductionMaterialBuilder.CoreMaterialPath,
                "The production SnakeGelCore material is missing.");

            // Copying the diagnostic scene keeps VisualSliceLookDev immutable while making
            // the production scene reproducible from the same authored lighting/materials.
            string existingSceneMeta = ReadExistingSceneMeta();
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(GameScene) != null)
                AssetDatabase.DeleteAsset(GameScene);
            if (!AssetDatabase.CopyAsset(LookDevScene, GameScene))
                throw new InvalidOperationException("Could not copy LookDev scene to " + GameScene);
            RestoreSceneMeta(existingSceneMeta);
            AssetDatabase.ImportAsset(GameScene, ImportAssetOptions.ForceSynchronousImport);

            Scene scene = EditorSceneManager.OpenScene(GameScene, OpenSceneMode.Single);
            DisableStaticSnakeObjects();
            ConfigureRuntimeSandSurface();
            ConfigureProductionLighting();
            ConfigureProductionVolume();

            Camera camera = GameObject.Find("LookDev Camera")?.GetComponent<Camera>();
            if (camera == null)
                throw new InvalidOperationException("LookDev Camera was not found in the copied scene.");
            camera.name = "Gameplay Camera";
            camera.tag = "MainCamera";
            // The authored field is 32x18. At the reference 16:9 aspect an
            // orthographic size of 9 keeps the complete sand board and border
            // in frame instead of cropping its top/bottom edge.
            camera.orthographicSize = 9f;
            ConfigureRayTracingCamera(camera);

            FemSnakeController controller = CreateRuntimeSnake(camera);
            GameObject apple = GameObject.Find("Apple - approved downloaded Blender mesh");
            if (apple == null)
                throw new InvalidOperationException("The approved apple object was not found.");
            apple.SetActive(true);
            ConfigureObjectMotionVectors(apple);

            Text scoreText = GameObject.Find("Score")?.GetComponent<Text>();
            if (scoreText != null)
                scoreText.text = "Счёт 0";

            Transform arenaBounds = CreateArenaBounds();
            Transform trailField = CreateTrailField();
            GameObject foundation = new GameObject("Game Foundation - visual and FEM handoff");

            // Runtime gameplay wiring lives in the production scene, while the
            // approved visual scene remains an immutable lookdev reference.
            SnakeHud hud = EnsureHud(GameObject.Find("HUD Canvas"));
            SnakeTrailField trail = trailField.gameObject.AddComponent<SnakeTrailField>();
            trail.Configure(controller);

            AppleSpawner appleSpawner = foundation.AddComponent<AppleSpawner>();
            appleSpawner.Configure(controller, apple.transform, ArenaMinimum, ArenaMaximum, false);
            appleSpawner.SpawnApple();

            SnakeGameSession session = foundation.AddComponent<SnakeGameSession>();
            session.Configure(controller, appleSpawner, hud, trail);
            session.ConfigureArenaBounds(ArenaMinimum, ArenaMaximum);

            ProductionSceneMarker marker = foundation.AddComponent<ProductionSceneMarker>();
            marker.Configure(controller, apple, camera, arenaBounds, trailField, scoreText);

            // Keep the copied scene as the only build entry. Diagnostic scenes remain
            // available in Assets/SoftBodySnake/Scenes but never launch in a player build.
            ConfigureBuildSettings();
            EditorSceneManager.MarkSceneDirty(scene);
            AssetDatabase.SaveAssets();
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException("Could not save production scene " + GameScene);
            AssetDatabase.Refresh();

            Debug.Log(
                "SOFTBODY_SNAKE_PRODUCTION_SCENE_COMPLETE: " + GameScene +
                " (diagnostics remain VisualSliceLookDev and FEMMotionPreview)");
        }

        private static void RequireAsset(string path, string message)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) == null)
                throw new InvalidOperationException(message + " Missing: " + path);
        }

        private static void ConfigureRuntimeSandSurface()
        {
            GameObject sand = GameObject.Find("Sand - physical macro relief and trail");
            if (sand == null)
                throw new InvalidOperationException("The authored sand surface was not found in the copied scene.");

            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(VisualSliceBuilder.RuntimeSandMeshPath);
            Material material = AssetDatabase.LoadAssetAtPath<Material>(VisualSliceBuilder.RuntimeSandMaterialPath);
            MeshFilter filter = sand.GetComponent<MeshFilter>();
            MeshRenderer renderer = sand.GetComponent<MeshRenderer>();
            MeshCollider collider = sand.GetComponent<MeshCollider>();
            if (mesh == null || material == null || filter == null || renderer == null || collider == null)
                throw new InvalidOperationException("The production sand height field is incomplete.");

            filter.sharedMesh = mesh;
            renderer.sharedMaterial = material;
            // SnakeTrailField instantiates this mesh and continuously deforms its
            // vertices. Keeping it Static leaves the original flat sand in the
            // RTAS above the depressed raster surface, so every trail pixel
            // falsely self-shadows as an opaque brown band.
            renderer.rayTracingMode =
                UnityEngine.Experimental.Rendering.RayTracingMode.DynamicGeometry;
            collider.sharedMesh = mesh;
            // Runtime sand is a separate material from VisualSlice sand. This
            // tint is calibrated against the actual Release player, whose old
            // output was RGB ~234/195/133 versus ~200/142/69 in the target.
            material.SetColor("_BaseColor", new Color(0.78f, 0.80f, 0.86f, 1f));
            HDMaterial.ValidateMaterial(material);
            EditorUtility.SetDirty(material);
        }

        private static void ConfigureProductionLighting()
        {
            Light key = GameObject.Find("Warm Sun - soft shadows")?.GetComponent<Light>();
            Light fill = GameObject.Find("Sky Fill - no shadow")?.GetComponent<Light>();
            Light rim = GameObject.Find("Snake transmission rim - snake layer only")?.GetComponent<Light>();
            if (key == null || fill == null || rim == null)
                throw new InvalidOperationException("The copied production lighting rig is incomplete.");

            // The inherited diagnostic rig used a fill at 69% of the key plus a
            // 42% rim. That ratio erases nearly all form in the gameplay camera.
            key.transform.rotation = Quaternion.Euler(42f, 138f, 0f);
            key.intensity = 62000f;
            key.shadowStrength = 1f;
            HDAdditionalLightData keyHd = key.GetComponent<HDAdditionalLightData>();
            if (keyHd != null)
            {
                keyHd.angularDiameter = 7.0f;
                keyHd.includeForRayTracing = true;
                keyHd.useScreenSpaceShadows = true;
                keyHd.useRayTracedShadows = true;
                keyHd.colorShadow = true;
                keyHd.numRayTracingSamples = 4;
                // A temporal shadow filter cannot correctly reproject a shadow
                // cast by the CPU-deformed FEM mesh onto static sand. It uses
                // the sand velocity and leaves old shadows behind as a trail.
                keyHd.filterTracedShadow = false;
                keyHd.filterSizeTraced = 0;
            }

            fill.transform.rotation = Quaternion.Euler(30f, -42f, 0f);
            fill.intensity = 18000f;
            HDAdditionalLightData fillHd = fill.GetComponent<HDAdditionalLightData>();
            if (fillHd != null)
            {
                fillHd.includeForRayTracing = true;
                fillHd.useRayTracedShadows = false;
            }

            rim.transform.rotation = Quaternion.Euler(24f, -58f, 0f);
            rim.intensity = 9000f;
            rim.color = new Color(0.82f, 1f, 0.62f);
            HDAdditionalLightData rimHd = rim.GetComponent<HDAdditionalLightData>();
            if (rimHd != null)
            {
                rimHd.includeForRayTracing = true;
                rimHd.useRayTracedShadows = false;
            }
        }

        private static void ConfigureProductionVolume()
        {
            Volume volume = GameObject.Find("Global LookDev Volume")?.GetComponent<Volume>();
            if (volume == null || volume.sharedProfile == null)
                throw new InvalidOperationException("The copied production Volume is missing.");

            // Do not mutate LookDevVolume.asset: VisualSlice is an immutable
            // diagnostic dependency. Game owns a separate color pipeline.
            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProductionVolume) == null)
            {
                if (!AssetDatabase.CopyAsset(
                        AssetDatabase.GetAssetPath(volume.sharedProfile),
                        ProductionVolume))
                    throw new InvalidOperationException("Could not create the production Volume profile.");
                AssetDatabase.ImportAsset(ProductionVolume, ImportAssetOptions.ForceSynchronousImport);
            }

            VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProductionVolume);
            if (profile == null)
                throw new InvalidOperationException("Production Volume profile could not be loaded.");

            if (profile.TryGet(out Exposure exposure))
            {
                exposure.mode.Override(ExposureMode.Fixed);
                exposure.fixedExposure.Override(12.20f);
                exposure.compensation.Override(0f);
                EditorUtility.SetDirty(exposure);
            }
            if (profile.TryGet(out ColorAdjustments color))
            {
                color.postExposure.Override(0f);
                color.contrast.Override(6f);
                color.saturation.Override(0f);
                color.colorFilter.Override(Color.white);
                EditorUtility.SetDirty(color);
            }
            if (profile.TryGet(out WhiteBalance whiteBalance))
            {
                whiteBalance.temperature.Override(2f);
                whiteBalance.tint.Override(0f);
                EditorUtility.SetDirty(whiteBalance);
            }

            RecursiveRendering recursive = profile.TryGet(out RecursiveRendering existingRecursive)
                ? existingRecursive
                : profile.Add<RecursiveRendering>(true);
            // Recursive Rendering replaces the ordinary Lit surface with an
            // independent pass; HDRP cannot apply its ray-traced shadows to the
            // same object. Keep the component disabled and use Forward Lit
            // refraction plus the shared RTAS for physically coherent shadows.
            recursive.enable.Override(false);
            recursive.layerMask.Override(-1);
            recursive.maxDepth.Override(4);
            recursive.rayLength.Override(40f);
            recursive.minSmoothness.Override(0.80f);
            recursive.ambientProbeDimmer.Override(0.65f);
            EditorUtility.SetDirty(recursive);

            RayTracingSettings raySettings = profile.TryGet(out RayTracingSettings existingRaySettings)
                ? existingRaySettings
                : profile.Add<RayTracingSettings>(true);
            raySettings.rayBias.Override(0.001f);
            raySettings.extendShadowCulling.Override(true);
            raySettings.extendCameraCulling.Override(true);
            raySettings.directionalShadowRayLength.Override(40f);
            raySettings.buildMode.Override(RTASBuildMode.Automatic);
            raySettings.cullingMode.Override(RTASCullingMode.ExtendedFrustum);
            EditorUtility.SetDirty(raySettings);

            volume.sharedProfile = profile;
            EditorUtility.SetDirty(profile);
            EditorUtility.SetDirty(volume);
        }

        private static void ConfigureRayTracingCamera(Camera camera)
        {
            HDAdditionalCameraData hdCamera = camera.GetComponent<HDAdditionalCameraData>();
            if (hdCamera == null)
                hdCamera = camera.gameObject.AddComponent<HDAdditionalCameraData>();

            hdCamera.customRenderingSettings = true;
            hdCamera.renderingPathCustomFrameSettings.SetEnabled(FrameSettingsField.RayTracing, true);
            hdCamera.renderingPathCustomFrameSettings.SetEnabled(FrameSettingsField.ScreenSpaceShadows, true);
            // HDRP gates Lit IOR, absorption and transmittance behind Refraction.
            hdCamera.renderingPathCustomFrameSettings.SetEnabled(FrameSettingsField.Refraction, true);
            FrameSettingsOverrideMask mask = hdCamera.renderingPathCustomFrameSettingsOverrideMask;
            mask.mask[(uint)FrameSettingsField.RayTracing] = true;
            mask.mask[(uint)FrameSettingsField.ScreenSpaceShadows] = true;
            mask.mask[(uint)FrameSettingsField.Refraction] = true;
            hdCamera.renderingPathCustomFrameSettingsOverrideMask = mask;
            EditorUtility.SetDirty(hdCamera);
        }

        private static string ReadExistingSceneMeta()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string metaPath = Path.Combine(projectRoot, GameScene + ".meta");
            return File.Exists(metaPath) ? File.ReadAllText(metaPath) : null;
        }

        private static void RestoreSceneMeta(string meta)
        {
            if (string.IsNullOrEmpty(meta))
                return;
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string metaPath = Path.Combine(projectRoot, GameScene + ".meta");
            File.WriteAllText(metaPath, meta, new System.Text.UTF8Encoding(false));
        }

        private static void DisableStaticSnakeObjects()
        {
            string[] names =
            {
                "Snake - approved Blender display mesh",
                "Snake transparent refractive gel shell",
                "Snake projected caustics - realtime approximation"
            };
            foreach (string name in names)
            {
                GameObject objectToDisable = GameObject.Find(name);
                if (objectToDisable != null)
                    objectToDisable.SetActive(false);
            }
        }

        private static FemSnakeController CreateRuntimeSnake(Camera camera)
        {
            EnsureRuntimeTemplateReadable();
            GameObject runtimePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RuntimeTemplate);
            if (runtimePrefab == null)
                throw new InvalidOperationException("SnakeRuntimeTemplate.fbx was not imported.");

            Vector3 initialPosition = new Vector3(-4.8f, 0f, 1.25f);
            float sandHeight = SampleLookDevSurface(initialPosition.x, initialPosition.z);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(runtimePrefab);
            root.name = "Snake Runtime - approved Blender FEM art skin";
            root.transform.position = initialPosition;
            root.transform.rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);

            FemSnakeController controller = root.AddComponent<FemSnakeController>();
            // The dense Blender surface is independent of FEM resolution. The
            // 12-row material strip below is the scaled Python physics reference.
            controller.Settings.ApplyPythonDynamicsProfile();
            controller.Settings.conjugateGradientIterations = 32;
            controller.SetDebugGrowthInputEnabled(false);
            controller.SetSandPlaneY(sandHeight);
            controller.SetInputCamera(camera);

            Material coreMaterial = LoadRequiredMaterialAtPath(
                SnakeProductionMaterialBuilder.CoreMaterialPath,
                "production SnakeGelCore");
            Material eyeMaterial = AssetDatabase.LoadAssetAtPath<Material>(Generated + "/EyeMaterial.mat");
            Material pupilMaterial = AssetDatabase.LoadAssetAtPath<Material>(Generated + "/PupilMaterial.mat");

            MeshFilter bodyFilter = FindBodyFilter(root);
            // DXR colored shadows use the refractive material's transmittance,
            // so the deforming gel can cast a green, thickness-dependent shadow
            // without the old projected decal approximation.
            ConfigureRenderer(bodyFilter.GetComponent<MeshRenderer>(), coreMaterial, true);
            Transform[] faceParts = ConfigureApprovedFace(root, eyeMaterial, pupilMaterial);

            FemSnakeArtSkin artSkin = root.AddComponent<FemSnakeArtSkin>();
            // One continuous surface owns colour, optical depth, refraction,
            // wet specular and the RT shadow. A second coincident shell made a
            // clearly visible glass tube boundary and is intentionally absent.
            artSkin.Configure(controller, bodyFilter, null, faceParts, camera);
            if (!artSkin.ValidateSourceDirection())
            {
                throw new InvalidOperationException(
                    "Approved snake art direction is ambiguous or reversed. " +
                    "Face anchors must map to source u~0 (physical head/section 0), " +
                    "with the source tail endpoint mapping to u=1.");
            }
            // Initialise and render the exact rest state in the saved scene. Play mode will
            // take over on the next frame; no gameplay state or growth is baked in here.
            Vector2 target = new Vector2(initialPosition.x + 4f, initialPosition.z);
            controller.Simulate(RuntimePerformancePolicy.FemTimestep, target, false);
            artSkin.UpdateSkinNow();
            return controller;
        }

        private static Material LoadRequiredMaterial(string fileName)
        {
            string path = Generated + "/" + fileName;
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
                throw new InvalidOperationException("Missing generated material: " + path);
            return material;
        }

        private static Material LoadRequiredMaterialAtPath(string path, string description)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
                throw new InvalidOperationException("Missing " + description + " material: " + path);
            return material;
        }

        private static MeshFilter FindBodyFilter(GameObject root)
        {
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.name.IndexOf("Runtime_Body", StringComparison.OrdinalIgnoreCase) >= 0)
                    return filter;
            }
            throw new InvalidOperationException("Snake_Runtime_Body was not found in the Blender template.");
        }

        private static Transform[] ConfigureApprovedFace(
            GameObject root,
            Material eyeMaterial,
            Material pupilMaterial)
        {
            var parts = new System.Collections.Generic.List<Transform>(4);
            foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                string lower = renderer.name.ToLowerInvariant();
                if (lower.Contains("pupil"))
                {
                    ConfigureRenderer(renderer, pupilMaterial, true);
                    parts.Add(renderer.transform);
                }
                else if (lower.Contains("eye"))
                {
                    ConfigureRenderer(renderer, eyeMaterial, true);
                    parts.Add(renderer.transform);
                }
            }
            if (parts.Count != 4)
                throw new InvalidOperationException("Expected four approved face meshes, found " + parts.Count + ".");
            return parts.ToArray();
        }

        private static void ConfigureRenderer(MeshRenderer renderer, Material material, bool castsShadow)
        {
            if (renderer == null)
                throw new InvalidOperationException("The approved Blender mesh has no MeshRenderer.");
            if (material != null)
                renderer.sharedMaterial = material;
            renderer.shadowCastingMode = castsShadow ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            renderer.renderingLayerMask = 2u;
            renderer.rayTracingMode = UnityEngine.Experimental.Rendering.RayTracingMode.DynamicGeometry;
        }

        private static void ConfigureObjectMotionVectors(GameObject root)
        {
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
        }

        private static Transform CreateArenaBounds()
        {
            GameObject arena = new GameObject("Arena Bounds - integration anchor");
            BoxCollider bounds = arena.AddComponent<BoxCollider>();
            bounds.isTrigger = true;
            bounds.center = new Vector3(0f, -0.02f, 0f);
            bounds.size = new Vector3(28.2f, 0.20f, 15.7f);
            return arena.transform;
        }

        private static Transform CreateTrailField()
        {
            GameObject trail = new GameObject("Trail Field - integration anchor");
            trail.transform.position = new Vector3(-FieldWidth * 0.5f, 0f, -FieldDepth * 0.5f);
            trail.transform.localScale = new Vector3(FieldWidth, 1f, FieldDepth);
            return trail.transform;
        }

        private static SnakeHud EnsureHud(GameObject canvasObject)
        {
            if (canvasObject == null)
                return null;

            SnakeHud hud = canvasObject.GetComponent<SnakeHud>();
            if (hud == null)
                hud = canvasObject.AddComponent<SnakeHud>();

            // The lookdev scene only needs the score label. The production
            // slice also reserves a centered state label so pause/game-over is
            // visible without adding a gameplay-specific canvas at runtime.
            if (canvasObject.transform.Find("Status") == null)
            {
                GameObject statusObject = new GameObject("Status");
                statusObject.transform.SetParent(canvasObject.transform, false);
                RectTransform rect = statusObject.AddComponent<RectTransform>();
                rect.anchorMin = new Vector2(0.5f, 0.5f);
                rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0f, -16f);
                rect.sizeDelta = new Vector2(640f, 96f);

                Text status = statusObject.AddComponent<Text>();
                Text score = canvasObject.transform.Find("Score")?.GetComponent<Text>();
                status.font = score != null
                    ? score.font
                    : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                status.fontSize = 36;
                status.alignment = TextAnchor.MiddleCenter;
                status.color = Color.white;
                status.horizontalOverflow = HorizontalWrapMode.Overflow;
                status.verticalOverflow = VerticalWrapMode.Overflow;
                Outline outline = statusObject.AddComponent<Outline>();
                outline.effectColor = new Color(0.12f, 0.075f, 0.035f, 0.75f);
                outline.effectDistance = new Vector2(1f, -1f);
                status.enabled = false;
            }
            return hud;
        }

        private static void ConfigureBuildSettings()
        {
            EditorBuildSettingsScene gameScene = new EditorBuildSettingsScene(GameScene, true)
            {
                guid = AssetDatabase.GUIDFromAssetPath(GameScene)
            };
            // Clear first so Unity does not retain the GUID from the temporary
            // CopyAsset scene that existed before the stable .meta was restored.
            EditorBuildSettings.scenes = Array.Empty<EditorBuildSettingsScene>();
            EditorBuildSettings.scenes = new[]
            {
                gameScene
            };
            Debug.Log("PRODUCTION_SCENE_GUID asset=" + AssetDatabase.AssetPathToGUID(GameScene) +
                      " build=" + EditorBuildSettings.scenes[0].guid);
            SerializedObject projectSettings = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            SerializedProperty defaultScene = projectSettings.FindProperty("templateDefaultScene");
            if (defaultScene != null)
                defaultScene.stringValue = GameScene;
            projectSettings.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void EnsureRuntimeTemplateReadable()
        {
            AssetDatabase.ImportAsset(RuntimeTemplate, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(RuntimeTemplate) is ModelImporter importer && !importer.isReadable)
            {
                importer.isReadable = true;
                importer.SaveAndReimport();
            }
        }

        private static float SampleLookDevSurface(float x, float z)
        {
            MethodInfo method = typeof(VisualSliceBuilder).GetMethod(
                "SurfaceHeight",
                BindingFlags.Static | BindingFlags.NonPublic,
                null,
                new[] { typeof(float), typeof(float) },
                null);
            if (method == null)
                return 0f;
            return (float)method.Invoke(null, new object[] { x, z });
        }
    }
}
