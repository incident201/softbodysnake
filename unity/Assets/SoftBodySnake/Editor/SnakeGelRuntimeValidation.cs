using System;
using SoftBodySnake.Gameplay;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Material-focused validation for the real Game scene. It uses
    /// the production FemSnakeController/FemSnakeArtSkin graph and never opens or
    /// modifies VisualSliceLookDev.
    /// </summary>
    public static class SnakeGelRuntimeValidation
    {
        private const string GameScene = "Assets/SoftBodySnake/Scenes/Game.unity";

        [MenuItem("Soft Body Snake/Materials/Validate Runtime Gel")]
        public static void RunBatch()
        {
            Scene scene = EditorSceneManager.OpenScene(GameScene, OpenSceneMode.Single);
            Require(scene.IsValid(), "Game scene could not be opened.");

            FemSnakeController controller = UnityEngine.Object.FindAnyObjectByType<FemSnakeController>();
            FemSnakeArtSkin skin = UnityEngine.Object.FindAnyObjectByType<FemSnakeArtSkin>();
            Camera camera = Camera.main ?? UnityEngine.Object.FindAnyObjectByType<Camera>();
            Require(controller != null && skin != null && camera != null,
                "Production FEM snake or gameplay camera is missing.");

            Material core = AssetDatabase.LoadAssetAtPath<Material>(
                SnakeProductionMaterialBuilder.CoreMaterialPath);
            Texture2D variation = AssetDatabase.LoadAssetAtPath<Texture2D>(
                SnakeProductionMaterialBuilder.VariationTexturePath);
            Texture2D coreAlbedo = AssetDatabase.LoadAssetAtPath<Texture2D>(
                SnakeProductionMaterialBuilder.CoreAlbedoTexturePath);
            Require(core != null && variation != null && coreAlbedo != null,
                "Production gel assets are incomplete.");
            Require(core.shader != null && core.shader.name == "HDRP/Lit",
                "Core material does not use the production HDRP/Lit PBR path.");
            Require(core.GetTexture("_BaseColorMap") == coreAlbedo,
                "Core variation albedo binding is stale.");
            Require(Mathf.RoundToInt(core.GetFloat("_UVBase")) == 3,
                "Core is not sampling the FEM-updated optical-depth UV channel.");
            Require(variation.mipmapCount > 1 && variation.filterMode == FilterMode.Trilinear,
                "Internal variation must use mipmaps and trilinear filtering.");
            Require(core.passCount > 0, "Snake Gel Core has no compiled render passes.");
            Require(core.HasProperty("_RayTracing") && core.GetFloat("_RayTracing") < 0.5f &&
                    Mathf.RoundToInt(core.GetFloat("_RefractionModel")) == 2,
                "Snake Gel Core is not configured for Forward spherical refraction.");

            MeshRenderer coreRenderer = null;
            foreach (MeshRenderer renderer in controller.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer.sharedMaterial == core)
                    coreRenderer = renderer;
            }
            Require(coreRenderer != null,
                "Game snake is not using the continuous production gel core.");
            Require(coreRenderer.motionVectorGenerationMode == MotionVectorGenerationMode.Object,
                "Core optical-depth renderer must use object motion vectors.");

            // Drive the actual production controller through a long turn. This exercises
            // the deformed runtime normals/tangents/UVs before the final capture.
            Vector2 initialTarget = new Vector2(
                controller.transform.position.x + 4f,
                controller.transform.position.z);
            controller.Simulate(RuntimePerformancePolicy.FemTimestep, initialTarget, false);
            skin.UpdateSkinNow();
            for (int frame = 0; frame < 360; frame++)
            {
                float turn = Mathf.SmoothStep(0f, 1f, frame / 359f);
                float angle = Mathf.Lerp(-12f, 245f, turn) * Mathf.Deg2Rad;
                Vector2 target = controller.Body.HeadPosition +
                                 new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 4.3f;
                controller.Simulate(RuntimePerformancePolicy.FemTimestep, target, true);
                controller.Simulate(RuntimePerformancePolicy.FemTimestep, target, true);
                skin.UpdateSkinNow();
            }

            ValidateRuntimeMesh(skin.RuntimeCoreMesh, "core");
            Require(skin.RuntimeCoreMesh.uv4.Length == skin.RuntimeCoreMesh.vertexCount,
                "Runtime core optical-depth UV4 was not generated from deformed normals.");
            Debug.Log(
                "SNAKE_GEL_RUNTIME_METRICS " +
                "shader=" + core.shader.name +
                " vertices=" + skin.RuntimeCoreMesh.vertexCount +
                " uv=" + skin.RuntimeCoreMesh.uv.Length +
                " tangents=" + skin.RuntimeCoreMesh.tangents.Length +
                " mips=" + variation.mipmapCount +
                " smoothness=" + core.GetFloat("_Smoothness").ToString("F2") +
                " coat=" + core.GetFloat("_CoatMask").ToString("F2") +
                " opticalUv4=" + skin.RuntimeCoreMesh.uv4.Length +
                " ior=" + core.GetFloat("_Ior").ToString("F2"));
            Debug.Log("SOFTBODY_SNAKE_GEL_RUNTIME_VALIDATION_COMPLETE");
        }

        private static void ValidateRuntimeMesh(Mesh mesh, string label)
        {
            Require(mesh != null && mesh.vertexCount > 0, "Runtime " + label + " mesh is missing.");
            int count = mesh.vertexCount;
            Require(mesh.normals.Length == count, "Runtime " + label + " normals were not preserved.");
            Require(mesh.tangents.Length == count, "Runtime " + label + " tangents were not preserved.");
            Require(mesh.uv.Length == count, "Runtime " + label + " optical UVs were not preserved.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
