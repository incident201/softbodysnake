using System;
using SoftBodySnake.Physics;
using UnityEditor;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    public static class FemSnakeValidation
    {
        [MenuItem("Soft Body Snake/Validate FEM Core")]
        public static void RunBatch()
        {
            ValidateRigidRestStateAndMass();
            ValidateGrowthMassAndLength();
            ValidateDrivenTurnStability();
            Debug.Log("SOFTBODY_SNAKE_FEM_VALIDATION_COMPLETE");
        }

        private static void ValidateRigidRestStateAndMass()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, new Vector2(3.4f, -1.2f), new Vector2(0.6f, 0.8f));
            Require(body.IsFinite(), "Initial FEM state is not finite.");
            Require(body.ElasticEnergy() < 1e-4f,
                $"Rigidly transformed rest state has elastic energy {body.ElasticEnergy():G9}.");
            RequireRelative(body.TotalMass, settings.density * body.CurrentVolume, 2e-5f,
                "Initial mass does not match density times volume.");

            Vector2 initialHead = body.HeadPosition;
            for (int frame = 0; frame < 180; frame++)
                body.Step(1f / 60f, initialHead, false);
            Require(body.IsFinite(), "Passive rest-state simulation produced a non-finite value.");
            Require(Vector2.Distance(body.HeadPosition, initialHead) < 2e-3f,
                "Passive rest state drifted visibly.");
        }

        private static void ValidateGrowthMassAndLength()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            int oldNodes = body.NodeCount;
            int oldElements = body.ElementCount;
            float oldMass = body.TotalMass;
            Require(body.Grow(), "Growth unexpectedly hit the topology cap.");
            Require(body.NodeCount == oldNodes + FemSnakeBody.NodesPerSection,
                "Growth did not add exactly one FEM row.");
            Require(body.ElementCount == oldElements + 4,
                "Growth did not add exactly four FEM triangles.");
            Require(body.TotalMass > oldMass, "The newly introduced material has no mass.");

            float initialNewScale = body.SegmentLengthScales[body.SegmentLengthScales.Count - 1];
            Require(Mathf.Abs(initialNewScale - settings.newSegmentInitialLengthScale) < 1e-5f,
                "New segment did not start from the configured short biological rest length.");

            for (int frame = 0; frame < 420; frame++)
            {
                body.Step(1f / 60f, body.HeadPosition, false);
                Require(body.IsFinite(), $"Growth became non-finite at frame {frame}.");
                RequireRelative(body.TotalMass, settings.density * body.CurrentVolume, 3e-5f,
                    $"Mass/volume mismatch during growth at frame {frame}.");
            }

            float finalNewScale = body.SegmentLengthScales[body.SegmentLengthScales.Count - 1];
            Require(finalNewScale > 0.995f, "The new segment did not reach its full rest length.");
            Require(body.CurrentRadiusScale > 1f, "Eating did not thicken the body.");
            RequireRelative(body.TotalMass, settings.density * body.CurrentVolume, 3e-5f,
                "Final grown mass does not match density times volume.");
            RequireMaximumStretch(body, settings, 1.10f);
        }

        private static void ValidateDrivenTurnStability()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            float maximumSpeed = 0f;
            float maximumEnergy = 0f;
            for (int frame = 0; frame < 600; frame++)
            {
                float angle = Mathf.Lerp(0f, Mathf.PI * 1.65f, frame / 599f);
                Vector2 target = body.HeadPosition + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 4f;
                body.Step(1f / 60f, target, true);
                Require(body.IsFinite(), $"Driven FEM state became non-finite at frame {frame}.");
                maximumSpeed = Mathf.Max(maximumSpeed, body.HeadVelocity.magnitude);
                maximumEnergy = Mathf.Max(maximumEnergy, body.ElasticEnergy());
            }

            Require(maximumSpeed > settings.targetSpeed * 0.35f,
                "Head propulsion did not produce meaningful movement.");
            Require(maximumSpeed <= settings.maxVelocity * 1.001f,
                "Velocity limiter failed during steering.");
            Require(float.IsFinite(maximumEnergy), "Elastic energy became non-finite.");
            RequireMaximumStretch(body, settings, 1.12f);
        }

        private static void RequireMaximumStretch(
            FemSnakeBody body,
            FemSnakeSettings settings,
            float maximumRatio)
        {
            for (int segment = 0; segment < body.SectionCount - 1; segment++)
            {
                float length = Vector2.Distance(
                    body.GetSectionCenter(segment),
                    body.GetSectionCenter(segment + 1));
                float restLength = settings.segmentLength * body.SegmentLengthScales[segment];
                Require(length <= restLength * maximumRatio + 1e-5f,
                    $"Segment {segment} stretched to {length / restLength:P1} of biological rest length.");
            }
        }

        private static FemSnakeSettings TestSettings()
        {
            return new FemSnakeSettings
            {
                initialSections = 9,
                maxSections = 24,
                segmentLength = 0.28f,
                baseRadius = 0.32f,
                density = 1.15f,
                femStiffness = 460f,
                projectiveIterations = 5,
                conjugateGradientIterations = 30,
                conjugateGradientTolerance = 8e-6f,
                substeps = 3,
                longitudinalConstraintIterations = 3,
                longitudinalFiberStiffness = 0.84f,
                selfContactIterations = 2,
                targetSpeed = 2.35f,
                maxVelocity = 11f,
                radiusGrowthPerFood = 0.018f,
                radiusGrowthRate = 0.85f,
                longitudinalGrowthRate = 1.25f
            };
        }

        private static void RequireRelative(float actual, float expected, float tolerance, string message)
        {
            float scale = Mathf.Max(1e-6f, Mathf.Abs(expected));
            Require(Mathf.Abs(actual - expected) / scale <= tolerance,
                $"{message} Actual={actual:G9}, expected={expected:G9}.");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
