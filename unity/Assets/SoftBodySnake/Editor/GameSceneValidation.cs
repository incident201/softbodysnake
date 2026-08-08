using System;
using SoftBodySnake.Gameplay;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Deterministic editor-side smoke test for the production scene. Runtime
    /// FEM stepping and growth are covered by FemSnakeValidation; this check
    /// makes sure the saved Game scene contains the complete hand-off graph and
    /// does not rely on an interactive Unity window.
    /// </summary>
    public static class GameSceneValidation
    {
        private const string GameScene = "Assets/SoftBodySnake/Scenes/Game.unity";

        [MenuItem("Soft Body Snake/Validate Production Game Scene")]
        public static void RunBatch()
        {
            Scene scene = EditorSceneManager.OpenScene(GameScene, OpenSceneMode.Single);
            Require(scene.IsValid(), "Game.unity could not be opened.");

            ProductionSceneMarker marker = UnityEngine.Object.FindAnyObjectByType<ProductionSceneMarker>();
            FemSnakeController controller = UnityEngine.Object.FindAnyObjectByType<FemSnakeController>();
            SnakeGameSession session = UnityEngine.Object.FindAnyObjectByType<SnakeGameSession>();
            AppleSpawner spawner = UnityEngine.Object.FindAnyObjectByType<AppleSpawner>();
            SnakeTrailField trail = UnityEngine.Object.FindAnyObjectByType<SnakeTrailField>();
            SnakeHud hud = UnityEngine.Object.FindAnyObjectByType<SnakeHud>();

            Require(marker != null, "ProductionSceneMarker is missing from Game.unity.");
            Require(controller != null && session != null && spawner != null && trail != null && hud != null,
                "One or more production gameplay components are missing.");
            Require(marker.SnakeController == controller, "Marker/controller reference is stale.");
            Require(session.Snake == controller, "Game session is not bound to the FEM controller.");
            Require(session.AppleSpawner == spawner, "Game session is not bound to AppleSpawner.");
            Require(session.TrailField == trail, "Game session is not bound to SnakeTrailField.");
            Require(marker.Apple != null && marker.GameplayCamera != null, "Marker lost apple/camera references.");

            Canvas hudCanvas = hud.GetComponentInParent<Canvas>(true);
            Require(hudCanvas != null && hudCanvas.renderMode == RenderMode.ScreenSpaceOverlay,
                "HUD must render as Screen Space Overlay so DLSS/FSR never scales it.");
            Require(hudCanvas.worldCamera == null,
                "Overlay HUD must not retain a gameplay-camera reference.");

            ValidateTemporalRenderers(controller.GetComponentsInChildren<Renderer>(true), "snake");
            ValidateTemporalRenderers(marker.Apple.GetComponentsInChildren<Renderer>(true), "apple");
            Material shellMaterial = AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/SoftBodySnake/Generated/SnakeShellMaterial.mat");
            Require(shellMaterial != null && shellMaterial.HasProperty("_TransparentWritingMotionVec") &&
                    shellMaterial.GetFloat("_TransparentWritingMotionVec") > 0.5f,
                "The transparent snake shell must write motion vectors for temporal upscalers.");

            Require(trail.HasSandSurfaceBinding, "Trail is not bound to the production sand height field.");
            Require(!trail.UsesLegacyOverlayStrips,
                "Legacy transparent trail ribbons remain in the production scene.");
            Require(trail.transform.GetComponentsInChildren<MeshFilter>(true).Length == 0,
                "Trail must deform the shared sand surface instead of owning overlay meshes.");

            GameObject sand = GameObject.Find("Sand - physical macro relief and trail");
            MeshFilter sandFilter = sand != null ? sand.GetComponent<MeshFilter>() : null;
            MeshRenderer sandRenderer = sand != null ? sand.GetComponent<MeshRenderer>() : null;
            MeshCollider sandCollider = sand != null ? sand.GetComponent<MeshCollider>() : null;
            Mesh expectedSandMesh = AssetDatabase.LoadAssetAtPath<Mesh>(VisualSliceBuilder.RuntimeSandMeshPath);
            Material expectedSandMaterial =
                AssetDatabase.LoadAssetAtPath<Material>(VisualSliceBuilder.RuntimeSandMaterialPath);
            Require(sandFilter != null && sandRenderer != null && sandCollider != null,
                "Production sand surface is incomplete.");
            Require(sandFilter.sharedMesh == expectedSandMesh && sandCollider.sharedMesh == expectedSandMesh,
                "Production scene still uses the lookdev mesh with its baked static trail.");
            Require(sandRenderer.sharedMaterial == expectedSandMaterial,
                "Production scene still uses the lookdev sand textures with a baked static trail.");
            Require(expectedSandMesh != null && expectedSandMesh.vertexCount >= 50000,
                "Runtime sand height field is too coarse for a stable snake-width groove.");

            Require(EditorBuildSettings.scenes.Length == 1 &&
                    EditorBuildSettings.scenes[0].enabled &&
                    EditorBuildSettings.scenes[0].path == GameScene,
                "Build Settings must contain only the production Game scene.");
            string assetGuid = AssetDatabase.AssetPathToGUID(GameScene);
            string buildGuid = EditorBuildSettings.scenes[0].guid.ToString();
            Debug.Log("PRODUCTION_SCENE_GUID asset=" + assetGuid + " build=" + buildGuid);
            Require(string.Equals(assetGuid, buildGuid, StringComparison.OrdinalIgnoreCase),
                "Build Settings scene GUID does not match Game.unity.meta.");
            Require(controller.Settings != null, "FEM settings are missing from the runtime controller.");

            ValidateProjectMaterials();

            Debug.Log("SOFTBODY_SNAKE_GAME_SCENE_VALIDATION_COMPLETE");
        }

        private static void ValidateProjectMaterials()
        {
            string[] materialGuids = AssetDatabase.FindAssets("t:Material");
            int hdrpMaterials = 0;
            int legacyMaterials = 0;
            foreach (string guid in materialGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null || material.shader == null)
                    continue;

                string shaderName = material.shader.name;
                if (shaderName.StartsWith("HDRP/", StringComparison.Ordinal))
                {
                    hdrpMaterials++;
                    continue;
                }

                if (shaderName == "Standard" || shaderName.StartsWith("Legacy Shaders/", StringComparison.Ordinal) ||
                    shaderName.StartsWith("Unlit/", StringComparison.Ordinal))
                {
                    legacyMaterials++;
                    Debug.LogWarning("Legacy material remains in the project: " + path + " (" + shaderName + ")");
                }
            }

            Require(legacyMaterials == 0,
                "Legacy Standard/Unlit materials were found. Do not mass-convert generated HDRP materials; inspect the listed assets first.");
            Debug.Log("HDRP_MATERIAL_AUDIT_COMPLETE hdrp=" + hdrpMaterials + " legacy=" + legacyMaterials +
                      " note=HDRP Wizard migration warning is informational for already-HDRP materials");
        }

        private static void ValidateTemporalRenderers(Renderer[] renderers, string owner)
        {
            Require(renderers != null && renderers.Length > 0, owner + " has no renderers.");
            for (int i = 0; i < renderers.Length; i++)
            {
                Require(renderers[i].motionVectorGenerationMode == MotionVectorGenerationMode.Object,
                    owner + " renderer does not use per-object motion vectors: " + renderers[i].name);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
