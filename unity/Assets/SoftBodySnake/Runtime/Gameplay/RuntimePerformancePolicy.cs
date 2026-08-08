using UnityEngine;
using UnityEngine.SceneManagement;

namespace SoftBodySnake.Gameplay
{
    /// <summary>
    /// Applies the production simulation cadence without changing FEM material,
    /// collision, solver iteration, rendering, or presentation settings.
    /// </summary>
    public static class RuntimePerformancePolicy
    {
        public const float FemTimestep = 1f / 60f;
        public const int FrameRateLimit = 60;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Initialise()
        {
            ApplyToLoadedScene();
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            SceneManager.sceneLoaded += HandleSceneLoaded;
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyToLoadedScene();
        }

        private static void ApplyToLoadedScene()
        {
            // A fixed 60 FPS presentation cap keeps rendering aligned with the
            // simulation cadence. vSync must be disabled for targetFrameRate to
            // control desktop frame pacing and for a VRR display to present each
            // completed frame immediately inside its adaptive-sync range.
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = FrameRateLimit;

            FemSnakeController[] controllers = Object.FindObjectsByType<FemSnakeController>(
                FindObjectsInactive.Include);
            for (int i = 0; i < controllers.Length; i++)
            {
                FemSnakeSettingsAccess.SetTimestep(controllers[i], FemTimestep);
            }
            Time.fixedDeltaTime = FemTimestep;
        }

        private static class FemSnakeSettingsAccess
        {
            public static void SetTimestep(FemSnakeController controller, float timestep)
            {
                if (controller == null || controller.Settings == null)
                    return;
                controller.Settings.physicsTimestep = timestep;
                controller.Settings.enforceFixedTimestep = true;
            }
        }
    }
}
