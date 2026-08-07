using System;
using System.IO;
using SoftBodySnake.Gameplay;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Exercises the real production trail surface in edit mode. It validates a
    /// curved track, a perpendicular crossing, repeat-pass saturation, normals,
    /// displacement bounds, and restoration on ClearTrail.
    /// </summary>
    public static class TrailSurfaceValidation
    {
        private const string GameScene = "Assets/SoftBodySnake/Scenes/Game.unity";

        [MenuItem("Soft Body Snake/Validate Dynamic Sand Trail")]
        public static void RunBatch()
        {
            EditorSceneManager.OpenScene(GameScene, OpenSceneMode.Single);
            SnakeTrailField trail = UnityEngine.Object.FindAnyObjectByType<SnakeTrailField>();
            GameObject sand = GameObject.Find("Sand - physical macro relief and trail");
            Camera camera = Camera.main ?? UnityEngine.Object.FindAnyObjectByType<Camera>();
            Require(trail != null && sand != null && camera != null,
                "Production trail, sand, or camera is missing.");

            MeshFilter filter = sand.GetComponent<MeshFilter>();
            Require(filter != null && filter.sharedMesh != null, "Sand mesh is missing.");
            Vector3[] cleanVertices = filter.sharedMesh.vertices;
            Require(trail.InitialiseForEditorValidation(), "Dynamic sand surface did not initialise.");

            StampReferenceArc(trail);
            StampCrossing(trail, 1);
            trail.FlushForEditorValidation();

            Mesh deformed = filter.sharedMesh;
            Vector3[] firstPass = deformed.vertices;
            ValidateSurface(cleanVertices, firstPass, deformed.normals);
            RenderCloseup(camera, new Vector3(-4.1f, 0.20f, -1.65f), 3.25f,
                "dynamic_trail_closeup_validation.png");
            RenderCloseup(camera, new Vector3(3.0f, 0.18f, 0.0f), 1.55f,
                "dynamic_trail_crossing_validation.png");

            StampCrossing(trail, 4);
            trail.FlushForEditorValidation();
            Vector3[] repeatedPass = deformed.vertices;
            float repeatDelta = MaximumVertexDelta(firstPass, repeatedPass);
            int stamps = trail.RuntimeStampCount;
            Require(repeatDelta <= 0.00001f,
                "Repeated passes continue deepening the trail: delta=" + repeatDelta);

            trail.ClearTrail();
            Vector3[] cleared = deformed.vertices;
            float clearDelta = MaximumVertexDelta(cleanVertices, cleared);
            Require(clearDelta <= 0.00001f,
                "ClearTrail did not restore the clean sand surface: delta=" + clearDelta);

            Debug.Log(
                "DYNAMIC_TRAIL_METRICS vertices=" + deformed.vertexCount +
                " repeatDelta=" + repeatDelta.ToString("F7") +
                " clearDelta=" + clearDelta.ToString("F7") +
                " stamps=" + stamps);
            Debug.Log("SOFTBODY_SNAKE_DYNAMIC_TRAIL_VALIDATION_COMPLETE");
        }

        private static void StampReferenceArc(SnakeTrailField trail)
        {
            Vector2 center = new Vector2(-4.0f, -1.55f);
            const int count = 180;
            for (int index = 0; index <= count; index++)
            {
                float t = index / (float)count;
                float angle = Mathf.Lerp(-38f, 264f, t) * Mathf.Deg2Rad;
                float radiusX = Mathf.Lerp(3.15f, 2.72f, t);
                float radiusZ = Mathf.Lerp(2.70f, 2.38f, t);
                float wobble = Mathf.Sin(t * Mathf.PI * 2.2f) * 0.11f;
                Vector2 point = center + new Vector2(
                    Mathf.Cos(angle) * (radiusX + wobble),
                    Mathf.Sin(angle) * (radiusZ + wobble));
                trail.StampForEditorValidation(point, 0.46f);
            }
        }

        private static void StampCrossing(SnakeTrailField trail, int repeats)
        {
            for (int repeat = 0; repeat < repeats; repeat++)
            {
                for (int index = 0; index <= 80; index++)
                {
                    float t = index / 80f;
                    trail.StampForEditorValidation(new Vector2(Mathf.Lerp(0.8f, 5.2f, t), 0f), 0.44f);
                    trail.StampForEditorValidation(new Vector2(3f, Mathf.Lerp(-2.2f, 2.2f, t)), 0.44f);
                }
            }
        }

        private static void ValidateSurface(Vector3[] clean, Vector3[] deformed, Vector3[] normals)
        {
            Require(clean.Length == deformed.Length && normals.Length == deformed.Length,
                "Dynamic sand topology changed unexpectedly.");
            float minimumDelta = float.MaxValue;
            float maximumDelta = float.MinValue;
            int changed = 0;
            for (int index = 0; index < deformed.Length; index++)
            {
                Require(IsFinite(deformed[index]) && IsFinite(normals[index]),
                    "Dynamic trail produced a non-finite vertex or normal at " + index);
                float delta = deformed[index].y - clean[index].y;
                minimumDelta = Mathf.Min(minimumDelta, delta);
                maximumDelta = Mathf.Max(maximumDelta, delta);
                if (Mathf.Abs(delta) > 0.001f)
                    changed++;
            }

            Require(changed >= 1000, "Trail changed too few height-field vertices: " + changed);
            Require(minimumDelta >= -0.106f && minimumDelta <= -0.085f,
                "Groove depth escaped the authored range: " + minimumDelta);
            Require(maximumDelta >= 0.025f && maximumDelta <= 0.060f,
                "Raised shoulder escaped the authored range: " + maximumDelta);
            Debug.Log(
                "DYNAMIC_TRAIL_SURFACE changed=" + changed +
                " depth=" + minimumDelta.ToString("F4") +
                " shoulder=" + maximumDelta.ToString("F4"));
        }

        private static float MaximumVertexDelta(Vector3[] a, Vector3[] b)
        {
            Require(a.Length == b.Length, "Vertex arrays have different sizes.");
            float maximum = 0f;
            for (int index = 0; index < a.Length; index++)
                maximum = Mathf.Max(maximum, Vector3.Distance(a[index], b[index]));
            return maximum;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
        }

        private static void RenderCloseup(Camera camera, Vector3 target, float orthographicSize, string filename)
        {
            Vector3 originalPosition = camera.transform.position;
            Quaternion originalRotation = camera.transform.rotation;
            float originalSize = camera.orthographicSize;
            GameObject hud = GameObject.Find("HUD Canvas");
            bool hudActive = hud != null && hud.activeSelf;
            if (hud != null)
                hud.SetActive(false);

            camera.orthographicSize = orthographicSize;
            camera.transform.position = target + new Vector3(0f, 17f, -2.7f);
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
            Debug.Log("DYNAMIC_TRAIL_SCREENSHOT: " + path);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
