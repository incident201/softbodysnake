using Unity.Profiling;
using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    internal static class SnakePerformanceMarkers
    {
        public const string FemTotalName = "SoftBodySnake.FEM.Total";
        public const string FemGpuName = "SoftBodySnake.FEM.GPUDispatchAndReadback";
        public const string ArtSkinName = "SoftBodySnake.ArtSkin";
        public const string TrailRecordName = "SoftBodySnake.Trail.Record";
        public const string TrailFlushName = "SoftBodySnake.Trail.Flush";

        public static readonly ProfilerMarker FemTotal = new ProfilerMarker(FemTotalName);
        public static readonly ProfilerMarker FemGpu = new ProfilerMarker(FemGpuName);
        public static readonly ProfilerMarker ArtSkin = new ProfilerMarker(ArtSkinName);
        public static readonly ProfilerMarker TrailRecord = new ProfilerMarker(TrailRecordName);
        public static readonly ProfilerMarker TrailFlush = new ProfilerMarker(TrailFlushName);
    }

#if DEVELOPMENT_BUILD || UNITY_EDITOR
    /// <summary>
    /// Lightweight in-player diagnosis. Development players report subsystem
    /// timings without requiring ConnectWithProfiler or an attached Editor.
    /// </summary>
    [DefaultExecutionOrder(32000)]
    internal sealed class RuntimePerformanceTelemetry : MonoBehaviour
    {
        private const float ReportInterval = 2f;

        private ProfilerRecorder femTotal;
        private ProfilerRecorder femGpu;
        private ProfilerRecorder artSkin;
        private ProfilerRecorder trailRecord;
        private ProfilerRecorder trailFlush;
        private float elapsed;
        private int frames;
        private double femTotalNs;
        private double femGpuNs;
        private double artSkinNs;
        private double trailRecordNs;
        private double trailFlushNs;
        private float maximumFrameMs;
        private FemSnakeController observedController;
        private int previousSimulationRevision;
        private double previousSimulatedTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindAnyObjectByType<RuntimePerformanceTelemetry>() != null)
                return;
            var owner = new GameObject("Runtime Performance Telemetry");
            DontDestroyOnLoad(owner);
            owner.AddComponent<RuntimePerformanceTelemetry>();
        }

        private void OnEnable()
        {
            femTotal = Start(SnakePerformanceMarkers.FemTotalName);
            femGpu = Start(SnakePerformanceMarkers.FemGpuName);
            artSkin = Start(SnakePerformanceMarkers.ArtSkinName);
            trailRecord = Start(SnakePerformanceMarkers.TrailRecordName);
            trailFlush = Start(SnakePerformanceMarkers.TrailFlushName);
        }

        private void Update()
        {
            float frameTime = Time.unscaledDeltaTime;
            elapsed += frameTime;
            frames++;
            maximumFrameMs = Mathf.Max(maximumFrameMs, frameTime * 1000f);
            femTotalNs += Value(femTotal);
            femGpuNs += Value(femGpu);
            artSkinNs += Value(artSkin);
            trailRecordNs += Value(trailRecord);
            trailFlushNs += Value(trailFlush);
            if (observedController == null)
            {
                observedController = FindAnyObjectByType<FemSnakeController>();
                if (observedController != null && observedController.Body != null)
                {
                    previousSimulationRevision = observedController.Body.SimulationRevision;
                    previousSimulatedTime = observedController.Body.SimulatedTime;
                }
            }
            if (elapsed < ReportInterval)
                return;

            float fps = frames / Mathf.Max(elapsed, 1e-5f);
            float simulationHz = 0f;
            double simulationRate = 0.0;
            if (observedController != null && observedController.Body != null)
            {
                simulationHz = (observedController.Body.SimulationRevision - previousSimulationRevision) /
                               Mathf.Max(elapsed, 1e-5f);
                simulationRate = (observedController.Body.SimulatedTime - previousSimulatedTime) /
                                 Mathf.Max(elapsed, 1e-5f);
                previousSimulationRevision = observedController.Body.SimulationRevision;
                previousSimulatedTime = observedController.Body.SimulatedTime;
            }
            Debug.Log(
                $"PERF_ACTIVE fps={fps:F1} frameAvgMs={elapsed * 1000f / frames:F2} " +
                $"frameMaxMs={maximumFrameMs:F2} simHz={simulationHz:F1} simRate={simulationRate:F2}x " +
                $"femMs={Milliseconds(femTotalNs):F3} " +
                $"gpuFemSyncMs={Milliseconds(femGpuNs):F3} artSkinMs={Milliseconds(artSkinNs):F3} " +
                $"trailRecordMs={Milliseconds(trailRecordNs):F3} trailFlushMs={Milliseconds(trailFlushNs):F3}");
            ResetSamples();
        }

        private static ProfilerRecorder Start(string marker)
        {
            return ProfilerRecorder.StartNew(ProfilerCategory.Scripts, marker, 1);
        }

        private static long Value(ProfilerRecorder recorder)
        {
            return recorder.Valid ? recorder.LastValue : 0L;
        }

        private double Milliseconds(double nanoseconds)
        {
            return frames > 0 ? nanoseconds / frames / 1_000_000.0 : 0.0;
        }

        private void ResetSamples()
        {
            elapsed = 0f;
            frames = 0;
            femTotalNs = 0.0;
            femGpuNs = 0.0;
            artSkinNs = 0.0;
            trailRecordNs = 0.0;
            trailFlushNs = 0.0;
            maximumFrameMs = 0f;
        }

        private void OnDisable()
        {
            femTotal.Dispose();
            femGpu.Dispose();
            artSkin.Dispose();
            trailRecord.Dispose();
            trailFlush.Dispose();
        }
    }
#endif
}
