using System;
using System.IO;
using SoftBodySnake.Gameplay;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Batch-safe Play Mode smoke test proving that the real FEM head drives the
    /// height-field trail through LateUpdate, rather than only through test stamps.
    /// </summary>
    [InitializeOnLoad]
    public static class TrailPlayModeValidation
    {
        private const string GameScene = "Assets/SoftBodySnake/Scenes/Game.unity";
        private const string RunningKey = "SoftBodySnake.TrailPlayModeValidation.Running";
        private const double CaptureAfterSeconds = 4.5;

        private static double enteredPlayModeAt;
        private static bool validationFinished;
        private static int exitCode;

        static TrailPlayModeValidation()
        {
            if (SessionState.GetBool(RunningKey, false))
                AttachCallbacks();
        }

        [MenuItem("Soft Body Snake/Validate Dynamic Trail In Play Mode")]
        public static void RunBatch()
        {
            SessionState.SetBool(RunningKey, true);
            validationFinished = false;
            exitCode = 0;
            enteredPlayModeAt = 0d;
            AttachCallbacks();
            EditorSceneManager.OpenScene(GameScene, OpenSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static void AttachCallbacks()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void DetachCallbacks()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.update -= OnEditorUpdate;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (!SessionState.GetBool(RunningKey, false))
                return;

            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                enteredPlayModeAt = EditorApplication.timeSinceStartup;
                return;
            }

            if (state != PlayModeStateChange.EnteredEditMode || !validationFinished)
                return;

            SessionState.SetBool(RunningKey, false);
            DetachCallbacks();
            Debug.Log("SOFTBODY_SNAKE_TRAIL_PLAYMODE_VALIDATION_COMPLETE exitCode=" + exitCode);
            if (Application.isBatchMode)
                EditorApplication.Exit(exitCode);
        }

        private static void OnEditorUpdate()
        {
            if (!SessionState.GetBool(RunningKey, false) || !EditorApplication.isPlaying ||
                enteredPlayModeAt <= 0d ||
                EditorApplication.timeSinceStartup - enteredPlayModeAt < CaptureAfterSeconds)
                return;

            try
            {
                ValidateAndCapture();
            }
            catch (Exception exception)
            {
                exitCode = 1;
                Debug.LogException(exception);
            }
            finally
            {
                validationFinished = true;
                EditorApplication.isPlaying = false;
            }
        }

        private static void ValidateAndCapture()
        {
            SnakeTrailField trail = UnityEngine.Object.FindAnyObjectByType<SnakeTrailField>();
            FemSnakeController controller = UnityEngine.Object.FindAnyObjectByType<FemSnakeController>();
            GameObject sand = GameObject.Find("Sand - physical macro relief and trail");
            Camera camera = Camera.main ?? UnityEngine.Object.FindAnyObjectByType<Camera>();
            Require(trail != null && controller != null && controller.Body != null && sand != null && camera != null,
                "Play Mode trail graph is incomplete.");
            Require(trail.RuntimeStampCount >= 25,
                "The moving FEM body did not record enough trail stamps: " + trail.RuntimeStampCount);

            MeshFilter filter = sand.GetComponent<MeshFilter>();
            Mesh cleanMesh = AssetDatabase.LoadAssetAtPath<Mesh>(VisualSliceBuilder.RuntimeSandMeshPath);
            Require(filter != null && filter.sharedMesh != null && cleanMesh != null,
                "Runtime or clean sand mesh is missing.");
            Require(filter.sharedMesh.name == "Sand_Runtime_Deformable_HeightField",
                "Play Mode did not replace the production mesh with a deformable instance.");

            Vector3[] clean = cleanMesh.vertices;
            Vector3[] deformed = filter.sharedMesh.vertices;
            Require(clean.Length == deformed.Length, "Runtime trail changed sand topology.");
            int changed = 0;
            float minimum = 0f;
            float maximum = 0f;
            for (int index = 0; index < clean.Length; index++)
            {
                Vector3 vertex = deformed[index];
                Require(float.IsFinite(vertex.x) && float.IsFinite(vertex.y) && float.IsFinite(vertex.z),
                    "Runtime trail produced a non-finite vertex at " + index);
                float delta = vertex.y - clean[index].y;
                minimum = Mathf.Min(minimum, delta);
                maximum = Mathf.Max(maximum, delta);
                if (Mathf.Abs(delta) > 0.001f)
                    changed++;
            }
            Require(changed >= 100, "Moving snake left no meaningful height-field trail: " + changed);
            Require(minimum >= -0.106f && minimum <= -0.080f,
                "Runtime groove depth is outside its bounded range: " + minimum);
            Require(maximum >= 0.020f && maximum <= 0.060f,
                "Runtime shoulder height is outside its bounded range: " + maximum);

            float minimumBodyCoverage = 1f;
            for (int section = 0; section < controller.Body.SectionCount; section++)
            {
                minimumBodyCoverage = Mathf.Min(
                    minimumBodyCoverage,
                    trail.ContactCoverageForEditorValidation(
                        controller.Body.GetSectionCenter(section),
                        controller.Body.GetVisualSectionRadius(section)));
            }
            int tailSection = controller.Body.SectionCount - 1;
            float tailCoverage = trail.ContactCoverageForEditorValidation(
                controller.Body.GetSectionCenter(tailSection),
                controller.Body.GetVisualSectionRadius(tailSection));
            Require(minimumBodyCoverage >= 0.42f,
                "One or more drifting body sections are not recorded in the sand: " + minimumBodyCoverage);
            Require(tailCoverage >= 0.42f,
                "The FEM tail is not recording its own contact patch: " + tailCoverage);

            Vector2 head = controller.Body.HeadPosition;
            RenderCloseup(camera, new Vector3(head.x, 0.18f, head.y), 3.0f,
                "dynamic_trail_playmode_validation.png");
            Debug.Log(
                "TRAIL_PLAYMODE_METRICS stamps=" + trail.RuntimeStampCount +
                " changed=" + changed +
                " depth=" + minimum.ToString("F4") +
                " shoulder=" + maximum.ToString("F4") +
                " bodyCoverage=" + minimumBodyCoverage.ToString("F3") +
                " tailCoverage=" + tailCoverage.ToString("F3") +
                " head=" + head);
        }

        private static void RenderCloseup(Camera camera, Vector3 targetPoint, float orthographicSize, string filename)
        {
            GameObject hud = GameObject.Find("HUD Canvas");
            bool hudActive = hud != null && hud.activeSelf;
            if (hud != null)
                hud.SetActive(false);

            Vector3 originalPosition = camera.transform.position;
            Quaternion originalRotation = camera.transform.rotation;
            float originalSize = camera.orthographicSize;
            camera.orthographicSize = orthographicSize;
            camera.transform.position = targetPoint + new Vector3(0f, 17f, -2.7f);
            camera.transform.rotation = Quaternion.LookRotation(targetPoint - camera.transform.position, Vector3.up);

            const int width = 1920;
            const int height = 1080;
            string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Captures", filename);
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf)
            {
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

            camera.transform.position = originalPosition;
            camera.transform.rotation = originalRotation;
            camera.orthographicSize = originalSize;
            if (hud != null)
                hud.SetActive(hudActive);
            Debug.Log("TRAIL_PLAYMODE_SCREENSHOT: " + path);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
