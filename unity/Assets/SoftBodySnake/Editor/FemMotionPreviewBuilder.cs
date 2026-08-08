using System;
using System.IO;
using System.Reflection;
using SoftBodySnake.Gameplay;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SoftBodySnake.Editor
{
    public static class FemMotionPreviewBuilder
    {
        private const string Root = "Assets/SoftBodySnake";
        private const string LookDevScene = Root + "/Scenes/VisualSliceLookDev.unity";
        private const string PreviewScene = Root + "/Scenes/FEMMotionPreview.unity";

        [MenuItem("Soft Body Snake/Build FEM Motion Preview")]
        public static void BuildAndRender()
        {
            Scene scene = EditorSceneManager.OpenScene(LookDevScene, OpenSceneMode.Single);
            DisableStaticSnake();

            Vector3 initialPosition = new Vector3(-4.8f, 0f, 1.25f);
            float sandHeight = SampleLookDevSurface(initialPosition.x, initialPosition.z);
            EnsureRuntimeTemplateReadable();
            GameObject runtimePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                Root + "/Models/SnakeRuntimeTemplate.fbx");
            if (runtimePrefab == null)
                throw new InvalidOperationException("SnakeRuntimeTemplate.fbx was not imported.");
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(runtimePrefab);
            root.name = "Runtime FEM Snake - approved Blender art skin";
            root.transform.position = initialPosition;
            root.transform.rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);

            FemSnakeController controller = root.AddComponent<FemSnakeController>();
            // The production defaults remain conservative.  This preview deliberately uses
            // a softer modulus and stronger lateral sand resistance so a commanded turn
            // visibly bends the passive body instead of rotating it like a rigid rod.
            controller.Settings.femStiffness = 145f;
            controller.Settings.maxSteeringAcceleration = 82f;
            controller.Settings.lateralDrag = 4.2f;
            controller.Settings.projectiveIterations = 5;
            controller.Settings.conjugateGradientIterations = 32;
            controller.SetSandPlaneY(sandHeight);

            Material bodyMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                Root + "/Generated/SnakeRuntimeBodyMaterial.mat");
            if (bodyMaterial == null)
                throw new InvalidOperationException("Build the lookdev scene before the FEM preview.");
            Material shellMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                Root + "/Generated/SnakeShellMaterial.mat");
            if (shellMaterial == null)
                throw new InvalidOperationException("The snake gel shell material was not found.");
            Material causticMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                Root + "/Generated/SnakeCausticMaterial.mat");
            if (causticMaterial == null)
                throw new InvalidOperationException("The approved snake caustic material was not found.");
            Material eyeMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Generated/EyeMaterial.mat");
            Material pupilMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Generated/PupilMaterial.mat");

            MeshFilter bodyFilter = FindBodyFilter(root);
            ConfigureRenderer(bodyFilter.GetComponent<MeshRenderer>(), bodyMaterial, true);
            MeshFilter shellFilter = CreateApprovedArtShell(bodyFilter, shellMaterial);
            Transform[] faceParts = ConfigureApprovedFace(root, eyeMaterial, pupilMaterial);
            FemSnakeArtSkin artSkin = root.AddComponent<FemSnakeArtSkin>();
            artSkin.Configure(controller, bodyFilter, shellFilter, faceParts);
            FemSnakeCausticSkin causticSkin = CreateDynamicCaustics(root, controller, causticMaterial);

            // Force construction in edit mode and settle the exact rest state.
            Vector2 initialTarget = new Vector2(initialPosition.x + 4f, initialPosition.z);
            controller.Simulate(RuntimePerformancePolicy.FemTimestep, initialTarget, false);
            artSkin.UpdateSkinNow();
            causticSkin.UpdateCausticsNow();

            EditorSceneManager.SaveScene(scene, PreviewScene);

            Camera camera = GameObject.Find("LookDev Camera")?.GetComponent<Camera>();
            if (camera == null)
                throw new InvalidOperationException("LookDev Camera was not found.");
            GameObject hud = GameObject.Find("HUD Canvas");
            if (hud != null)
                hud.SetActive(false);

            int[] captureFrames = { 0, 120, 240, 360, 480 };
            int captureIndex = 0;
            for (int frame = 0; frame <= captureFrames[captureFrames.Length - 1]; frame++)
            {
                if (frame == 170 || frame == 215 || frame == 260 || frame == 305)
                    controller.GrowOneSection();

                float progress = frame / (float)captureFrames[captureFrames.Length - 1];
                float turnProgress = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.80f, progress));
                float angle = Mathf.Lerp(-5f, 275f, turnProgress) * Mathf.Deg2Rad;
                Vector2 target = controller.Body.HeadPosition +
                                 new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 4.2f;
                controller.Simulate(RuntimePerformancePolicy.FemTimestep, target, true);
                controller.Simulate(RuntimePerformancePolicy.FemTimestep, target, true);
                artSkin.UpdateSkinNow();
                causticSkin.UpdateCausticsNow();

                if (captureIndex < captureFrames.Length && frame == captureFrames[captureIndex])
                {
                    LogBodyDiagnostics(controller.Body, frame);
                    FrameCamera(camera, controller.Body, sandHeight);
                    RenderStill(camera, $"fem_motion_{frame:000}.png");
                    captureIndex++;
                }
            }

            EditorSceneManager.SaveScene(scene, PreviewScene);
            Debug.Log(
                $"SOFTBODY_SNAKE_FEM_PREVIEW_COMPLETE sections={controller.Body.SectionCount} " +
                $"radiusScale={controller.Body.CurrentRadiusScale:F4} " +
                $"mass={controller.Body.TotalMass:F5} volume={controller.Body.CurrentVolume:F5}");
        }

        private static void LogBodyDiagnostics(FemSnakeBody body, int frame)
        {
            float minimumRadius = float.PositiveInfinity;
            float maximumRadius = 0f;
            for (int section = 0; section < body.SectionCount; section++)
            {
                float radius = body.GetSectionRadius(section);
                minimumRadius = Mathf.Min(minimumRadius, radius);
                maximumRadius = Mathf.Max(maximumRadius, radius);
            }
            Debug.Log(
                $"FEM_FRAME {frame:000}: sections={body.SectionCount} " +
                $"restLength={body.CurrentRestLength:F4} actualLength={body.CurrentCenterlineLength:F4} " +
                $"targetRadius={body.CurrentRadius:F4} radiusRange=[{minimumRadius:F4}, {maximumRadius:F4}] " +
                $"mass={body.TotalMass:F5} energy={body.ElasticEnergy():F5}");
        }

        private static void EnsureRuntimeTemplateReadable()
        {
            const string path = Root + "/Models/SnakeRuntimeTemplate.fbx";
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(path) is ModelImporter importer && !importer.isReadable)
            {
                importer.isReadable = true;
                importer.SaveAndReimport();
            }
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
            var shell = new GameObject("Runtime approved Blender transparent gel shell");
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

        private static FemSnakeCausticSkin CreateDynamicCaustics(
            GameObject snakeRoot,
            FemSnakeController controller,
            Material material)
        {
            var caustic = new GameObject("Runtime FEM projected caustics");
            caustic.transform.SetParent(snakeRoot.transform, false);
            MeshFilter filter = caustic.AddComponent<MeshFilter>();
            MeshRenderer renderer = caustic.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            FemSnakeCausticSkin skin = caustic.AddComponent<FemSnakeCausticSkin>();
            skin.Configure(controller, filter);
            return skin;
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
                throw new InvalidOperationException($"Expected four approved face meshes, found {parts.Count}.");
            return parts.ToArray();
        }

        private static void ConfigureRenderer(MeshRenderer renderer, Material material, bool castsShadow)
        {
            if (renderer == null)
                throw new InvalidOperationException("The approved Blender mesh has no MeshRenderer.");
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = castsShadow ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            renderer.renderingLayerMask = 2u;
        }

        private static void DisableStaticSnake()
        {
            GameObject snake = GameObject.Find("Snake - approved Blender display mesh");
            if (snake != null)
                snake.SetActive(false);
            GameObject caustic = GameObject.Find("Snake projected caustics - realtime approximation");
            if (caustic != null)
                caustic.SetActive(false);
            GameObject shell = GameObject.Find("Snake transparent refractive gel shell");
            if (shell != null)
                shell.SetActive(false);
        }

        private static float SampleLookDevSurface(float x, float z)
        {
            MethodInfo method = typeof(VisualSliceBuilder).GetMethod(
                "SurfaceHeight",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (method == null)
                return 0f;
            return (float)method.Invoke(null, new object[] { x, z });
        }

        private static void FrameCamera(Camera camera, FemSnakeBody body, float sandHeight)
        {
            Vector2 middle = body.GetSectionCenter(body.SectionCount / 2);
            Vector3 target = new Vector3(middle.x, sandHeight + 0.22f, middle.y);
            camera.orthographicSize = 3.65f;
            camera.transform.position = target + new Vector3(0f, 15.5f, -2.35f);
            camera.transform.rotation = Quaternion.LookRotation(target - camera.transform.position, Vector3.up);
        }

        private static void RenderStill(Camera camera, string filename)
        {
            const int width = 1920;
            const int height = 1080;
            string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Captures", filename);
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf)
            {
                name = "FEM_Motion_Preview_RT",
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            target.Create();
            camera.targetTexture = target;
            camera.Render();
            camera.Render();

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var screenshot = new Texture2D(width, height, TextureFormat.RGB24, false, false);
            screenshot.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            screenshot.Apply(false, false);
            File.WriteAllBytes(path, screenshot.EncodeToPNG());

            RenderTexture.active = previous;
            camera.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(screenshot);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            Debug.Log("FEM_MOTION_SCREENSHOT: " + path);
        }
    }
}
