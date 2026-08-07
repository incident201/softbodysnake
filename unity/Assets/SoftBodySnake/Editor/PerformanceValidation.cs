using System;
using System.Diagnostics;
using SoftBodySnake.Gameplay;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    public static class PerformanceValidation
    {
        private readonly struct FeelMetrics
        {
            public readonly float Distance;
            public readonly float SteadySpeed;
            public readonly float Heading;
            public readonly float Bend;
            public readonly double Milliseconds;

            public FeelMetrics(float distance, float steadySpeed, float heading, float bend, double milliseconds)
            {
                Distance = distance;
                SteadySpeed = steadySpeed;
                Heading = heading;
                Bend = bend;
                Milliseconds = milliseconds;
            }
        }

        [MenuItem("Soft Body Snake/Validate 60 Hz Performance Profile")]
        public static void RunBatch()
        {
            FeelMetrics baseline = Measure(1f / 120f);
            FeelMetrics production = Measure(RuntimePerformancePolicy.FemTimestep);

            RequireRelative(production.Distance, baseline.Distance, 0.12f, "60 Hz travel distance drifted.");
            RequireRelative(production.SteadySpeed, baseline.SteadySpeed, 0.12f, "60 Hz steady speed drifted.");
            Require(Mathf.Abs(production.Heading - baseline.Heading) <= 10f,
                $"60 Hz heading drifted: {production.Heading:F2} vs {baseline.Heading:F2} degrees.");
            Require(Mathf.Abs(production.Bend - baseline.Bend) <= 12f,
                $"60 Hz body bend drifted: {production.Bend:F2} vs {baseline.Bend:F2} degrees.");

            ValidateGrowthAndContacts(RuntimePerformancePolicy.FemTimestep);
            UnityEngine.Debug.Log(
                $"FEM_60HZ_METRICS baseline120=[distance={baseline.Distance:F3},speed={baseline.SteadySpeed:F3}," +
                $"heading={baseline.Heading:F1},bend={baseline.Bend:F1},cpuMs={baseline.Milliseconds:F1}] " +
                $"production60=[distance={production.Distance:F3},speed={production.SteadySpeed:F3}," +
                $"heading={production.Heading:F1},bend={production.Bend:F1},cpuMs={production.Milliseconds:F1}]");
            UnityEngine.Debug.Log("SOFTBODY_SNAKE_60HZ_PERFORMANCE_VALIDATION_COMPLETE");
        }

        private static FeelMetrics Measure(float timestep)
        {
            FemSnakeSettings straightSettings = Settings(timestep);
            var straight = new FemSnakeBody(straightSettings, Vector2.zero, Vector2.right);
            Vector2 initial = straight.HeadPosition;
            int frames = Mathf.RoundToInt(3f / timestep);
            int averagingFrames = Mathf.RoundToInt(1f / timestep);
            float steadySpeed = 0f;
            var timer = Stopwatch.StartNew();
            for (int frame = 0; frame < frames; frame++)
            {
                straight.Step(timestep, straight.HeadPosition + Vector2.right * 20f, true);
                Require(straight.IsFinite(), $"Straight 60 Hz body became non-finite at frame {frame}.");
                if (frame >= frames - averagingFrames)
                    steadySpeed += Vector2.Dot(straight.HeadVelocity, straight.HeadForward);
            }
            steadySpeed /= averagingFrames;
            float distance = straight.HeadPosition.x - initial.x;

            FemSnakeSettings turnSettings = Settings(timestep);
            var turning = new FemSnakeBody(turnSettings, Vector2.zero, Vector2.right);
            float heading = 0f;
            float bend = 0f;
            for (int frame = 0; frame < frames; frame++)
            {
                turning.Step(timestep, turning.HeadPosition + Vector2.up * 8f, true);
                Require(turning.IsFinite(), $"Turning 60 Hz body became non-finite at frame {frame}.");
                Vector2 headForward = turning.HeadForward;
                Vector2 tailForward = (
                    turning.GetSectionCenter(turning.SectionCount - 2) -
                    turning.GetSectionCenter(turning.SectionCount - 1)).normalized;
                heading = Mathf.Max(heading, Vector2.Angle(Vector2.right, headForward));
                bend = Mathf.Max(bend, Vector2.Angle(headForward, tailForward));
            }
            timer.Stop();
            return new FeelMetrics(distance, steadySpeed, heading, bend, timer.Elapsed.TotalMilliseconds);
        }

        private static void ValidateGrowthAndContacts(float timestep)
        {
            FemSnakeSettings settings = Settings(timestep);
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            Require(body.Grow(), "60 Hz growth could not add a section.");
            body.ConfigureArenaBounds(
                new Vector2(-2.5f, -2.5f),
                new Vector2(2.5f, 2.5f),
                restitution: 0.08f,
                tangentialDamping: 0.92f,
                headImpactSpeed: 0.25f);
            bool contact = false;
            int frames = Mathf.RoundToInt(3f / timestep);
            for (int frame = 0; frame < frames; frame++)
            {
                body.Step(timestep, new Vector2(8f, 0f), true);
                Require(body.IsFinite(), $"60 Hz growth/contact body became non-finite at frame {frame}.");
                contact |= body.LastBoundaryContact.HeadContact;
            }
            Require(contact, "60 Hz body did not report the arena wall contact.");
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

        private static void RequireRelative(float actual, float expected, float tolerance, string message)
        {
            float scale = Mathf.Max(1e-5f, Mathf.Abs(expected));
            Require(Mathf.Abs(actual - expected) / scale <= tolerance,
                $"{message} Actual={actual:F4}, expected={expected:F4}.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
