using System;
using System.Collections.Generic;
using System.Diagnostics;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Deterministic parity check shared with tools/handling_benchmark.py:
    /// settle while travelling right, then command a constant 90-degree turn.
    /// </summary>
    public static class HandlingBenchmark
    {
        private const float PythonTime30 = 0.2083333f;
        private const float PythonTime60 = 0.575f;
        private const float PythonTime90 = 2.2166667f;
        private const float PythonRadius = 6.78565f;
        private const float PythonMeanSpeed = 2.77778f;

        private readonly struct Metrics
        {
            public readonly float Time30;
            public readonly float Time60;
            public readonly float Time90;
            public readonly float Radius;
            public readonly float MeanSpeed;
            public readonly double StepMilliseconds;

            public Metrics(float time30, float time60, float time90, float radius, float meanSpeed,
                double stepMilliseconds)
            {
                Time30 = time30;
                Time60 = time60;
                Time90 = time90;
                Radius = radius;
                MeanSpeed = meanSpeed;
                StepMilliseconds = stepMilliseconds;
            }
        }

        [MenuItem("Soft Body Snake/Benchmark Python-Like Handling")]
        public static void RunBatch()
        {
            Metrics sixty = Measure(Settings(1f / 60f));
            Metrics production = Measure(Settings(1f / 120f));
            Log("unity-sync-60", 60, sixty);
            Log("unity-production-120", 120, production);

            RequireRelative(production.Time30, PythonTime30, 0.05f, "30-degree response drifted.");
            RequireRelative(production.Time60, PythonTime60, 0.05f, "60-degree response drifted.");
            RequireRelative(production.Time90, PythonTime90, 0.05f, "90-degree response drifted.");
            RequireRelative(production.Radius, PythonRadius, 0.05f, "Turn radius drifted.");
            RequireRelative(production.MeanSpeed, PythonMeanSpeed, 0.05f, "Turn speed drifted.");
            UnityEngine.Debug.Log("HANDLING_BENCHMARK_COMPLETE");
        }

        private static FemSnakeSettings Settings(float timestep)
        {
            var settings = new FemSnakeSettings();
            settings.ApplyPythonDynamicsProfile();
            settings.physicsTimestep = timestep;
            settings.conjugateGradientIterations = 32;
            settings.Validate();
            return settings;
        }

        private static Metrics Measure(FemSnakeSettings settings)
        {
            using var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            float dt = settings.physicsTimestep;
            for (int step = 0; step < Mathf.RoundToInt(2f / dt); step++)
                body.Step(dt, body.HeadPosition + Vector2.right * 20f, true);

            Vector2 initialForward = body.HeadForward;
            var points = new List<Vector2>(Mathf.RoundToInt(4f / dt));
            var headings = new List<float>(points.Capacity);
            float time30 = float.NaN;
            float time60 = float.NaN;
            float time90 = float.NaN;
            float speedSum = 0f;
            int measuredSteps = 0;
            var timer = Stopwatch.StartNew();

            for (int step = 0; step < Mathf.RoundToInt(4f / dt); step++)
            {
                body.Step(dt, body.HeadPosition + Vector2.up * 20f, true);
                measuredSteps++;
                float elapsed = (step + 1) * dt;
                float heading = SignedAngle(initialForward, body.HeadForward);
                points.Add(body.HeadPosition);
                headings.Add(heading);
                speedSum += body.HeadVelocity.magnitude;
                if (float.IsNaN(time30) && heading >= 30f)
                    time30 = elapsed;
                if (float.IsNaN(time60) && heading >= 60f)
                    time60 = elapsed;
                if (float.IsNaN(time90) && heading >= 90f)
                {
                    time90 = elapsed;
                    break;
                }
            }
            timer.Stop();

            return new Metrics(
                time30,
                time60,
                time90,
                FitTurnRadius(points, headings, 10f, 80f),
                speedSum / Mathf.Max(1, measuredSteps),
                timer.Elapsed.TotalMilliseconds / Mathf.Max(1, measuredSteps));
        }

        private static void Log(string label, int hz, Metrics metrics)
        {
            UnityEngine.Debug.Log(
                $"HANDLING_METRICS variant={label} hz={hz} " +
                $"t30={metrics.Time30:F4} t60={metrics.Time60:F4} t90={metrics.Time90:F4} " +
                $"radius={metrics.Radius:F4} meanSpeed={metrics.MeanSpeed:F4} " +
                $"cpuStepMs={metrics.StepMilliseconds:F4}");
        }

        private static float SignedAngle(Vector2 from, Vector2 to)
        {
            return Mathf.Atan2(from.x * to.y - from.y * to.x, Vector2.Dot(from, to)) * Mathf.Rad2Deg;
        }

        private static float FitTurnRadius(IReadOnlyList<Vector2> points, IReadOnlyList<float> headings,
            float minimumHeading, float maximumHeading)
        {
            double sxx = 0, syy = 0, sxy = 0, sx = 0, sy = 0, sxz = 0, syz = 0, sz = 0;
            int count = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (headings[i] < minimumHeading || headings[i] > maximumHeading)
                    continue;
                double x = points[i].x;
                double y = points[i].y;
                double z = x * x + y * y;
                sxx += 4 * x * x;
                syy += 4 * y * y;
                sxy += 4 * x * y;
                sx += 2 * x;
                sy += 2 * y;
                sxz += 2 * x * z;
                syz += 2 * y * z;
                sz += z;
                count++;
            }
            if (count < 3)
                return float.NaN;

            double[,] matrix =
            {
                { sxx, sxy, sx, sxz },
                { sxy, syy, sy, syz },
                { sx, sy, count, sz }
            };
            if (!SolveThreeByThree(matrix, out double centerX, out double centerY, out double constant))
                return float.NaN;
            return (float)Math.Sqrt(Math.Max(0, constant + centerX * centerX + centerY * centerY));
        }

        private static bool SolveThreeByThree(double[,] matrix, out double x, out double y, out double z)
        {
            for (int column = 0; column < 3; column++)
            {
                int pivot = column;
                for (int row = column + 1; row < 3; row++)
                    if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column]))
                        pivot = row;
                if (Math.Abs(matrix[pivot, column]) < 1e-12)
                {
                    x = y = z = 0;
                    return false;
                }
                if (pivot != column)
                    for (int entry = column; entry < 4; entry++)
                        (matrix[column, entry], matrix[pivot, entry]) =
                            (matrix[pivot, entry], matrix[column, entry]);
                double inversePivot = 1 / matrix[column, column];
                for (int entry = column; entry < 4; entry++)
                    matrix[column, entry] *= inversePivot;
                for (int row = 0; row < 3; row++)
                {
                    if (row == column)
                        continue;
                    double factor = matrix[row, column];
                    for (int entry = column; entry < 4; entry++)
                        matrix[row, entry] -= factor * matrix[column, entry];
                }
            }
            x = matrix[0, 3];
            y = matrix[1, 3];
            z = matrix[2, 3];
            return true;
        }

        private static void RequireRelative(float actual, float expected, float tolerance, string message)
        {
            float scale = Mathf.Max(1e-5f, Mathf.Abs(expected));
            if (Mathf.Abs(actual - expected) / scale > tolerance)
                throw new InvalidOperationException($"{message} Actual={actual:F4}, expected={expected:F4}.");
        }
    }
}
