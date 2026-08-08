using System;
using System.IO;
using System.Reflection;
using SoftBodySnake.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Creates the production-facing playable scene from the approved lookdev
    /// scene. The lookdev scene remains immutable; this copy receives the FEM
    /// runtime skin, gameplay session, apple spawning, HUD, bounds and trail.
    /// </summary>
    public static class ProductionSceneBuilder
    {
        private const string Root = "Assets/SoftBodySnake";
        private const string Generated = Root + "/Generated";
        private const string LookDevScene = Root + "/Scenes/VisualSliceLookDev.unity";
        private const string GameScene = Root + "/Scenes/Game.unity";
        private const string RuntimeTemplate = Root + "/Models/SnakeRuntimeTemplate.fbx";

        private const float FieldWidth = 32f;
        private const float FieldDepth = 18f;
        private static readonly Vector2 ArenaMinimum = new Vector2(-13.9f, -7.65f);
        private static readonly Vector2 ArenaMaximum = new Vector2(13.9f, 7.65f);

        [MenuItem("Soft Body Snake/Build Production Game Scene")]
        public static void BuildProductionScene()
        {
            VisualSliceBuilder.EnsureRuntimeSandAssets();
            RequireAsset(LookDevScene, "Build HDRP LookDev first (Soft Body Snake/Build HDRP LookDev).");
            RequireAsset(RuntimeTemplate, "The approved Blender runtime template is missing.");
            RequireAsset(VisualSliceBuilder.RuntimeSandMaterialPath, "The clean runtime sand material is missing.");
            RequireAsset(VisualSliceBuilder.RuntimeSandMeshPath, "The clean runtime sand mesh is missing.");
            RequireAsset(Generated + "/SnakeRuntimeBodyMaterial.mat", "The generated runtime snake material is missing.");
            RequireAsset(Generated + "/SnakeShellMaterial.mat", "The generated snake shell material is missing.");
            RequireAsset(Generated + "/SnakeCausticMaterial.mat", "The generated snake caustic material is missing.");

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

            Camera camera = GameObject.Find("LookDev Camera")?.GetComponent<Camera>();
            if (camera == null)
                throw new InvalidOperationException("LookDev Camera was not found in the copied scene.");
            camera.name = "Gameplay Camera";
            camera.tag = "MainCamera";
            // The authored field is 32x18. At the reference 16:9 aspect an
            // orthographic size of 9 keeps the complete sand board and border
            // in frame instead of cropping its top/bottom edge.
            camera.orthographicSize = 9f;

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
            collider.sharedMesh = mesh;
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
            // Python-parity movement profile on the current Unity geometry. Keep
            // the authored mesh proportions, but use the reference timestep,
            // speed, damping, steering and soft-material response.
            controller.Settings.density = 73.6f;
            controller.Settings.femStiffness = 3929f;
            controller.Settings.velocityDamping = 0.42f;
            controller.Settings.longitudinalFiberStiffness = 0.72f;
            controller.Settings.transverseFiberStiffness = 0.15f;
            controller.Settings.longitudinalConstraintIterations = 2;
            controller.Settings.projectiveIterations = 4;
            controller.Settings.substeps = 1;
            controller.Settings.maxSubstepDisplacement = 0.20f;
            controller.Settings.maxVelocity = 7.5f;
            controller.Settings.targetSpeed = 4f;
            controller.Settings.driveGain = 28f;
            controller.Settings.maxPropulsionAcceleration = 65f;
            controller.Settings.maxSteeringAcceleration = 95f;
            controller.Settings.targetDeadZone = 0.25f;
            controller.Settings.tangentialDrag = 0.65f;
            controller.Settings.lateralDrag = 2.8f;
            controller.Settings.speedGrowthPerSection = 0.004f;
            controller.Settings.maxSpeedGrowthScale = 1.35f;
            controller.Settings.propulsionLoadCompensation = 1f;
            controller.Settings.propulsionMassCompensation = 2.60f;
            controller.Settings.steeringMassCompensation = 1.50f;
            controller.Settings.radiusGrowthPerFood = 0.02f;
            controller.Settings.maximumRadiusScale = 1.5f;
            controller.Settings.radiusGrowthRate = 1.8f;
            controller.Settings.newSegmentInitialLengthScale = 1f;
            controller.Settings.collisionRadiusFactor = 0.86f;
            controller.Settings.selfContactStiffness = 0.72f;
            controller.Settings.selfContactNeighbourSkip = 3;
            controller.Settings.conjugateGradientIterations = 32;
            controller.SetDebugGrowthInputEnabled(false);
            controller.SetSandPlaneY(sandHeight);
            controller.SetInputCamera(camera);

            Material bodyMaterial = LoadRequiredMaterial("SnakeRuntimeBodyMaterial.mat");
            Material shellMaterial = LoadRequiredMaterial("SnakeShellMaterial.mat");
            Material causticMaterial = LoadRequiredMaterial("SnakeCausticMaterial.mat");
            Material eyeMaterial = AssetDatabase.LoadAssetAtPath<Material>(Generated + "/EyeMaterial.mat");
            Material pupilMaterial = AssetDatabase.LoadAssetAtPath<Material>(Generated + "/PupilMaterial.mat");

            MeshFilter bodyFilter = FindBodyFilter(root);
            ConfigureRenderer(bodyFilter.GetComponent<MeshRenderer>(), bodyMaterial, true);
            MeshFilter shellFilter = CreateApprovedArtShell(bodyFilter, shellMaterial);
            Transform[] faceParts = ConfigureApprovedFace(root, eyeMaterial, pupilMaterial);

            FemSnakeArtSkin artSkin = root.AddComponent<FemSnakeArtSkin>();
            artSkin.Configure(controller, bodyFilter, shellFilter, faceParts);
            if (!artSkin.ValidateSourceDirection())
            {
                throw new InvalidOperationException(
                    "Approved snake art direction is ambiguous or reversed. " +
                    "Face anchors must map to source u~0 (physical head/section 0), " +
                    "with the source tail endpoint mapping to u=1.");
            }
            CreateDynamicCaustics(root, controller, causticMaterial);

            // Initialise and render the exact rest state in the saved scene. Play mode will
            // take over on the next frame; no gameplay state or growth is baked in here.
            Vector2 target = new Vector2(initialPosition.x + 4f, initialPosition.z);
            controller.Simulate(1f / 60f, target, false);
            artSkin.UpdateSkinNow();
            foreach (FemSnakeCausticSkin caustic in root.GetComponentsInChildren<FemSnakeCausticSkin>(true))
                caustic.UpdateCausticsNow();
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

        private static MeshFilter FindBodyFilter(GameObject root)
        {
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.name.IndexOf("Runtime_Body", StringComparison.OrdinalIgnoreCase) >= 0)
                    return filter;
            }
            throw new InvalidOperationException("Snake_Runtime_Body was not found in the Blender template.");
        }

        private static MeshFilter CreateApprovedArtShell(MeshFilter bodyFilter, Material material)
        {
            GameObject shell = new GameObject("Runtime approved Blender transparent gel shell");
            shell.transform.SetParent(bodyFilter.transform.parent, false);
            shell.transform.localPosition = bodyFilter.transform.localPosition;
            shell.transform.localRotation = bodyFilter.transform.localRotation;
            shell.transform.localScale = bodyFilter.transform.localScale;
            MeshFilter filter = shell.AddComponent<MeshFilter>();
            filter.sharedMesh = bodyFilter.sharedMesh;
            MeshRenderer renderer = shell.AddComponent<MeshRenderer>();
            ConfigureRenderer(renderer, material, false);
            return filter;
        }

        private static void CreateDynamicCaustics(
            GameObject snakeRoot,
            FemSnakeController controller,
            Material material)
        {
            GameObject caustic = new GameObject("Runtime FEM projected caustics");
            caustic.transform.SetParent(snakeRoot.transform, false);
            MeshFilter filter = caustic.AddComponent<MeshFilter>();
            MeshRenderer renderer = caustic.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            renderer.renderingLayerMask = 1u;
            FemSnakeCausticSkin skin = caustic.AddComponent<FemSnakeCausticSkin>();
            skin.Configure(controller, filter);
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
