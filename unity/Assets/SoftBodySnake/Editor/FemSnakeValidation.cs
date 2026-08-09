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
            ValidatePhysicalAndVisualTailRadii();
            ValidateGrowthMassAndLength();
            ValidateDrivenTurnStability();
            ValidateArenaContactsAndReset();
            ValidatePythonDynamicsProfile();
            ValidatePythonFeelEnvelope();
            ValidateNoReversePropulsion();
            Debug.Log("SOFTBODY_SNAKE_FEM_VALIDATION_COMPLETE");
        }

        private static void ValidatePhysicalAndVisualTailRadii()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            int tail = body.SectionCount - 1;
            float headPhysical = body.GetSectionRadius(0);
            float tailPhysical = body.GetSectionRadius(tail);
            float headVisual = body.GetVisualSectionRadius(0);
            float tailVisual = body.GetVisualSectionRadius(tail);

            RequireRelative(
                tailPhysical / headPhysical,
                settings.tailTipRadiusScale,
                1e-5f,
                "Physical tail taper drifted from the Python FEM profile.");
            RequireRelative(
                tailVisual,
                headVisual,
                1e-5f,
                "Render control radii apply the physical tail taper twice.");
            Require(
                body.GetSectionCollisionRadius(tail) < body.GetSectionCollisionRadius(0) * 0.30f,
                "Tail collision radius still uses the full untapered body radius.");
        }

        private static void ValidateRigidRestStateAndMass()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, new Vector2(3.4f, -1.2f), new Vector2(0.6f, 0.8f));
            Require(body.IsFinite(), "Initial FEM state is not finite.");
            Require(body.ElasticEnergy() < 1e-4f,
                $"Rigidly transformed rest state has elastic energy {body.ElasticEnergy():G9}.");
            RequireRelative(body.TotalMass, settings.density * body.CurrentMaterialArea, 2e-5f,
                "Initial mass does not match density times FEM material area.");

            Vector2 initialHead = body.HeadPosition;
            for (int frame = 0; frame < 180; frame++)
                body.Step(settings.physicsTimestep, initialHead, false);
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
                "New segment did not start from the configured biological rest length.");

            for (int frame = 0; frame < 420; frame++)
            {
                body.Step(settings.physicsTimestep, body.HeadPosition, false);
                Require(body.IsFinite(), $"Growth became non-finite at frame {frame}.");
                RequireRelative(body.TotalMass, settings.density * body.CurrentMaterialArea, 3e-5f,
                    $"Mass/area mismatch during growth at frame {frame}.");
            }

            float finalNewScale = body.SegmentLengthScales[body.SegmentLengthScales.Count - 1];
            Require(finalNewScale > 0.995f, "The new segment did not reach its full rest length.");
            Require(body.CurrentRadiusScale > 1f, "Eating did not thicken the body.");
            RequireRelative(body.TotalMass, settings.density * body.CurrentMaterialArea, 3e-5f,
                "Final grown mass does not match density times FEM material area.");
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
                body.Step(settings.physicsTimestep, target, true);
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

        private static void ValidateArenaContactsAndReset()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            body.ConfigureArenaBounds(
                new Vector2(-2.5f, -2.5f),
                new Vector2(2.5f, 2.5f),
                bodyMargin: 0f,
                restitution: 0f,
                tangentialDamping: 0.90f,
                headImpactSpeed: 0.25f);

            bool headImpact = false;
            bool headContact = false;
            for (int frame = 0; frame < 240; frame++)
            {
                body.Step(settings.physicsTimestep, new Vector2(8f, 0f), true);
                headImpact |= body.LastBoundaryContact.HeadImpact;
                headContact |= body.LastBoundaryContact.HeadContact;
            }

            Require(body.IsFinite(), "Arena contact simulation became non-finite.");
            Require(headContact,
                "Driven head never reported contact with the configured arena wall.");
            Require(headImpact,
                "Fast head-wall contact was not reported as an impact.");
            Require(body.HeadPosition.x <= 2.5f - body.CurrentRadius * settings.collisionRadiusFactor + 1e-3f,
                "Head crossed the playable arena limit.");

            body.Grow();
            Require(body.SectionCount == settings.initialSections + 1,
                "Reset precondition growth did not add a section.");
            body.Reset(new Vector2(1.2f, -0.7f), Vector2.up);
            Require(body.SectionCount == settings.initialSections,
                "Reset did not restore the initial FEM topology.");
            RequireRelative(body.CurrentRadiusScale, 1f, 1e-5f,
                "Reset did not restore the base biological radius.");
            Require(Vector2.Distance(body.HeadPosition, new Vector2(1.2f, -0.7f)) < 1e-5f,
                "Reset did not restore the requested origin.");
            Require(body.ArenaBoundsEnabled,
                "Reset unexpectedly removed configured arena bounds.");
        }

        private static void ValidatePythonDynamicsProfile()
        {
            FemSnakeSettings settings = TestSettings();
            Require(Mathf.Abs(settings.physicsTimestep - 1f / 120f) < 1e-7f,
                "FEM timestep is not the Python 120 Hz step.");
            Require(settings.substeps == 1, "Python parity requires one FEM substep per fixed tick.");
            Require(Mathf.Abs(settings.longitudinalFiberStiffness - 0.72f) < 1e-5f,
                "Longitudinal flexibility drifted from the Python profile.");
            Require(settings.longitudinalConstraintIterations == 2,
                "Longitudinal constraint iterations drifted from the Python profile.");
            Require(Mathf.Abs(settings.targetSpeed - 4f) < 1e-5f &&
                    Mathf.Abs(settings.maxVelocity - 7.5f) < 1e-5f,
                "Movement speed limits are not Python-normalized.");

            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            body.Step(settings.physicsTimestep, body.HeadPosition + Vector2.right * 4f, true);
            Require(body.SpeedScale >= 0.99999f && body.SpeedScale <= 1.00001f,
                "Initial speed growth scale is not one.");
            Require(body.LastPropulsionAcceleration >= -1e-5f,
                "Propulsion produced a reverse acceleration at rest.");
            Require(body.Grow(), "Speed-growth validation could not add a section.");
            Require(Mathf.Abs(body.SpeedScale - 1.004f) < 1e-5f,
                $"Speed growth scale is {body.SpeedScale:G9}, expected 1.004.");
        }

        private static void ValidateNoReversePropulsion()
        {
            FemSnakeSettings settings = TestSettings();
            var body = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            Vector2 behind = body.HeadPosition - Vector2.right * 8f;
            for (int frame = 0; frame < 240; frame++)
            {
                body.Step(settings.physicsTimestep, behind, true);
                Require(body.IsFinite(), $"Reverse-target simulation became non-finite at frame {frame}.");
                Require(body.LastPropulsionAcceleration >= -1e-5f,
                    $"Reverse propulsion detected at frame {frame}: {body.LastPropulsionAcceleration:G9}.");
            }
        }

        private static void ValidatePythonFeelEnvelope()
        {
            FemSnakeSettings settings = TestSettings();
            var straightBody = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            Vector2 initialHead = straightBody.HeadPosition;
            float steadyForwardSpeed = 0f;
            const int straightFrames = 360;
            const int averagingFrames = 120;
            for (int frame = 0; frame < straightFrames; frame++)
            {
                Vector2 target = straightBody.HeadPosition + Vector2.right * 20f;
                straightBody.Step(settings.physicsTimestep, target, true);
                if (frame >= straightFrames - averagingFrames)
                    steadyForwardSpeed += Vector2.Dot(straightBody.HeadVelocity, straightBody.HeadForward);
            }
            steadyForwardSpeed /= averagingFrames;
            float forwardDistance = straightBody.HeadPosition.x - initialHead.x;

            var turningBody = new FemSnakeBody(settings, Vector2.zero, Vector2.right);
            float maximumHeadingDeflection = 0f;
            float maximumBodyBend = 0f;
            for (int frame = 0; frame < 360; frame++)
            {
                Vector2 target = turningBody.HeadPosition + Vector2.up * 8f;
                turningBody.Step(settings.physicsTimestep, target, true);
                Vector2 headForward = turningBody.HeadForward;
                Vector2 tailForward = (
                    turningBody.GetSectionCenter(turningBody.SectionCount - 2) -
                    turningBody.GetSectionCenter(turningBody.SectionCount - 1)).normalized;
                maximumHeadingDeflection = Mathf.Max(
                    maximumHeadingDeflection,
                    Vector2.Angle(Vector2.right, headForward));
                maximumBodyBend = Mathf.Max(
                    maximumBodyBend,
                    Vector2.Angle(headForward, tailForward));
            }

            Debug.Log(
                $"PYTHON_FEEL_METRICS steadySpeed={steadyForwardSpeed:F3} " +
                $"distance3s={forwardDistance:F3} headingDeflection={maximumHeadingDeflection:F1} " +
                $"bodyBend={maximumBodyBend:F1}");

            // CPU reference run of the Python solver, converted with the
            // scene's 0.025 world-units-per-pixel scale: speed=2.710,
            // distance3s=7.160, heading=90.4 degrees, bend=76.5 degrees.
            // The envelope allows presentation/topology differences without
            // accepting the visibly slow and rigid preview-era dynamics.
            Require(steadyForwardSpeed >= 2.45f,
                $"Steady speed is too slow: {steadyForwardSpeed:F3}; Python reference is 2.710.");
            Require(steadyForwardSpeed <= settings.maxVelocity * 1.001f,
                "Steady speed exceeded the configured velocity limiter.");
            Require(forwardDistance >= 6.45f,
                $"Three-second forward travel is too short: {forwardDistance:F3}; Python reference is 7.160.");
            Require(maximumHeadingDeflection >= 75f,
                $"Steering is too sluggish: maximum heading deflection {maximumHeadingDeflection:F1} degrees.");
            Require(maximumBodyBend >= 60f,
                $"Body is too rigid: maximum head-to-tail bend {maximumBodyBend:F1} degrees.");
            RequireMaximumStretch(turningBody, settings, 1.12f);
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
            var settings = new FemSnakeSettings { maxSections = 48 };
            settings.ApplyPythonDynamicsProfile();
            settings.conjugateGradientIterations = 30;
            settings.conjugateGradientTolerance = 8e-6f;
            settings.Validate();
            return settings;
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
