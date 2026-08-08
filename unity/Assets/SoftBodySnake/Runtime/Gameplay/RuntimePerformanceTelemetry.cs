using System;
using Unity.Profiling;
using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    internal static class SnakePerformanceMarkers
    {
        public const string FemTotalName = "SoftBodySnake.FEM.Total";
        public const string PhysicsFrameName = "SoftBodySnake.FEM.Frame";
        public const string ArtSkinName = "SoftBodySnake.ArtSkin";
        public const string TrailRecordName = "SoftBodySnake.Trail.Record";
        public const string TrailFlushName = "SoftBodySnake.Trail.Flush";

        public static readonly ProfilerMarker FemTotal = new ProfilerMarker(FemTotalName);
        public static readonly ProfilerMarker PhysicsFrame = new ProfilerMarker(PhysicsFrameName);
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
        private ProfilerRecorder physicsFrame;
        private ProfilerRecorder artSkin;
        private ProfilerRecorder trailRecord;
        private ProfilerRecorder trailFlush;
        private float elapsed;
        private int frames;
        private double femTotalNs;
        private double physicsFrameNs;
        private double artSkinNs;
        private double trailRecordNs;
        private double trailFlushNs;
        private float maximumFrameMs;
        private FemSnakeController observedController;
        private FemSnakeArtSkin observedSkin;
        private int previousSimulationRevision;
        private double previousSimulatedTime;
        private long previousCatchUpLimitHits;
        private double previousDroppedSimulationTime;
        private int physicsSteps;
        private readonly int[] stepHistogram = new int[5];
        private readonly float[] frameTimes = new float[512];
        private int frameTimeSamples;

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
            physicsFrame = Start(SnakePerformanceMarkers.PhysicsFrameName);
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
            if (frameTimeSamples < frameTimes.Length)
                frameTimes[frameTimeSamples++] = frameTime * 1000f;
            femTotalNs += Value(femTotal);
            physicsFrameNs += Value(physicsFrame);
            artSkinNs += Value(artSkin);
            trailRecordNs += Value(trailRecord);
            trailFlushNs += Value(trailFlush);
            if (observedController == null)
            {
                observedController = FindAnyObjectByType<FemSnakeController>();
                if (observedController != null && observedController.Body != null)
                {
                    observedSkin = observedController.GetComponentInChildren<FemSnakeArtSkin>(true);
                    previousSimulationRevision = observedController.Body.SimulationRevision;
                    previousSimulatedTime = observedController.Body.SimulatedTime;
                    previousCatchUpLimitHits = observedController.CatchUpLimitHits;
                    previousDroppedSimulationTime = observedController.DroppedSimulationTime;
                }
            }
            if (observedController != null)
            {
                int steps = Mathf.Clamp(observedController.LastPhysicsSteps, 0, stepHistogram.Length - 1);
                physicsSteps += steps;
                stepHistogram[steps]++;
            }
            if (elapsed < ReportInterval)
                return;

            float fps = frames / Mathf.Max(elapsed, 1e-5f);
            float simulationHz = 0f;
            double simulationRate = 0.0;
            long catchUpLimitHits = 0;
            double droppedSimulationMs = 0.0;
            if (observedController != null && observedController.Body != null)
            {
                simulationHz = (observedController.Body.SimulationRevision - previousSimulationRevision) /
                               Mathf.Max(elapsed, 1e-5f);
                simulationRate = (observedController.Body.SimulatedTime - previousSimulatedTime) /
                                 Mathf.Max(elapsed, 1e-5f);
                previousSimulationRevision = observedController.Body.SimulationRevision;
                previousSimulatedTime = observedController.Body.SimulatedTime;
                catchUpLimitHits = observedController.CatchUpLimitHits - previousCatchUpLimitHits;
                droppedSimulationMs =
                    (observedController.DroppedSimulationTime - previousDroppedSimulationTime) * 1000.0;
                previousCatchUpLimitHits = observedController.CatchUpLimitHits;
                previousDroppedSimulationTime = observedController.DroppedSimulationTime;
            }
            Array.Sort(frameTimes, 0, frameTimeSamples);
            float p50 = Percentile(0.50f);
            float p95 = Percentile(0.95f);
            float p99 = Percentile(0.99f);
            double physicsStepMs = physicsSteps > 0
                ? femTotalNs / physicsSteps / 1_000_000.0
                : 0.0;
            Debug.Log(
                $"PERF_ACTIVE fps={fps:F1} frameP50Ms={p50:F2} frameP95Ms={p95:F2} " +
                $"frameP99Ms={p99:F2} frameMaxMs={maximumFrameMs:F2} " +
                $"simHz={simulationHz:F1} simRate={simulationRate:F2}x " +
                $"physicsStepMs={physicsStepMs:F3} " +
                $"physicsFrameMs={Milliseconds(physicsFrameNs):F3} " +
                $"stepsPerFrame={physicsSteps / Mathf.Max(1f, frames):F2} " +
                $"stepsHistogram=[{stepHistogram[0]},{stepHistogram[1]},{stepHistogram[2]}," +
                $"{stepHistogram[3]},{stepHistogram[4]}] catchUpLimitHits={catchUpLimitHits} " +
                $"droppedSimulationMs={droppedSimulationMs:F3} " +
                $"backlogSteps={(observedController != null ? observedController.SimulationBacklogSteps : 0f):F2} " +
                $"inputToPhysicsMs={(observedController != null ? observedController.LastInputToPhysicsMilliseconds : 0.0):F2} " +
                $"inputToSkinMs={(observedSkin != null ? observedSkin.LastInputToSkinMilliseconds : 0.0):F2} " +
                $"artSkinMs={Milliseconds(artSkinNs):F3} " +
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
            physicsFrameNs = 0.0;
            artSkinNs = 0.0;
            trailRecordNs = 0.0;
            trailFlushNs = 0.0;
            maximumFrameMs = 0f;
            physicsSteps = 0;
            Array.Clear(stepHistogram, 0, stepHistogram.Length);
            frameTimeSamples = 0;
        }

        private void OnDisable()
        {
            femTotal.Dispose();
            physicsFrame.Dispose();
            artSkin.Dispose();
            trailRecord.Dispose();
            trailFlush.Dispose();
        }

        private float Percentile(float percentile)
        {
            if (frameTimeSamples <= 0)
                return 0f;
            int index = Mathf.Clamp(
                Mathf.CeilToInt(percentile * frameTimeSamples) - 1,
                0,
                frameTimeSamples - 1);
            return frameTimes[index];
        }
    }
#endif
}
