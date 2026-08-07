using System;
using UnityEngine;

namespace SoftBodySnake.Physics
{
    /// <summary>
    /// Parameters for the planar corotational FEM snake.
    /// Lengths are Unity world units; mass is derived from a circular 3D body,
    /// not from the area of the 2D simulation strip.
    /// </summary>
    [Serializable]
    public sealed class FemSnakeSettings
    {
        [Header("Topology")]
        [Min(2)] public int initialSections = 18;
        [Min(2)] public int maxSections = 96;
        [Min(0.02f)] public float segmentLength = 0.28f;
        [Min(0.01f)] public float baseRadius = 0.32f;

        [Header("Simulation timing")]
        [Tooltip("Fixed FEM step. The Python reference runs at 120 Hz.")]
        [Min(1e-5f)] public float physicsTimestep = 1f / 120f;
        [Tooltip("When enabled, the controller applies physicsTimestep to Unity's global fixed clock.")]
        public bool enforceFixedTimestep = true;

        [Header("Material")]
        [Tooltip("Volumetric density used by m = density * PI * r^2 * length.")]
        [Min(0.001f)] public float density = 73.6f;
        // These defaults are the Unity-world normalization of the Python
        // reference.  The production scene keeps its authored 18/.28/.32
        // geometry, so stiffness and density are scaled together rather than
        // copying the Python 2-D numbers literally.
        [Min(0.1f)] public float femStiffness = 3929f;
        [Min(0f)] public float velocityDamping = 0.42f;
        [Range(0f, 1f)] public float longitudinalFiberStiffness = 0.72f;
        [Tooltip("Keeps each three-node FEM row close to the biological tube diameter.")]
        [Range(0f, 1f)] public float transverseFiberStiffness = 0.15f;
        [Min(1)] public int longitudinalConstraintIterations = 2;

        [Header("Projective Dynamics")]
        [Range(1, 12)] public int projectiveIterations = 4;
        [Range(4, 80)] public int conjugateGradientIterations = 28;
        [Min(1e-8f)] public float conjugateGradientTolerance = 1e-5f;
        [Range(1, 8)] public int substeps = 1;
        [Min(0.01f)] public float maxSubstepDisplacement = 0.20f;
        [Min(0.1f)] public float maxVelocity = 7.5f;

        [Header("Movement")]
        [Min(0f)] public float targetSpeed = 4f;
        [Min(0f)] public float driveGain = 28f;
        [Min(0f)] public float maxPropulsionAcceleration = 65f;
        [Min(0f)] public float maxSteeringAcceleration = 95f;
        [Min(0f)] public float targetDeadZone = 0.25f;
        [Min(0f)] public float tangentialDrag = 0.65f;
        [Min(0f)] public float lateralDrag = 2.8f;

        [Header("Python parity growth speed")]
        [Min(0f)] public float speedGrowthPerSection = 0.004f;
        [Min(1f)] public float maxSpeedGrowthScale = 1.35f;
        [Min(0f)] public float propulsionLoadCompensation = 1f;
        [Tooltip("Compensates Unity's cylindrical row masses against the Python strip-mass solver for forward pull.")]
        [Min(0.1f)] public float propulsionMassCompensation = 2.60f;
        [Tooltip("Equivalent mass compensation for lateral steering; kept separate so speed tuning does not over-bend the body.")]
        [Min(0.1f)] public float steeringMassCompensation = 1.50f;

        [Header("Biological growth")]
        [Tooltip("Relative radius increase earned by one food item.")]
        [Min(0f)] public float radiusGrowthPerFood = 0.02f;
        [Min(1f)] public float maximumRadiusScale = 1.5f;
        [Min(0.01f)] public float radiusGrowthRate = 1.8f;
        [Range(0.02f, 1f)] public float newSegmentInitialLengthScale = 1f;
        [Min(0.01f)] public float longitudinalGrowthRate = 0.85f;

        [Header("Collision")]
        [Range(0.5f, 1.2f)] public float collisionRadiusFactor = 0.86f;
        [Range(0f, 1f)] public float selfContactStiffness = 0.72f;
        [Range(0, 8)] public int selfContactIterations = 2;
        [Range(1, 8)] public int selfContactNeighbourSkip = 3;

        [Header("Direct impact filter")]
        [Range(0f, 1f)] public float defeatDirectCosine = 0.82f;
        [Min(0f)] public float defeatMinImpactSpeed = 1.2f;
        [Min(0f)] public float defeatBodyDistanceFactor = 0.98f;
        [Min(0f)] public float defeatWallTolerance = 0.075f;

        public void Validate()
        {
            initialSections = Mathf.Max(2, initialSections);
            maxSections = Mathf.Max(initialSections, maxSections);
            segmentLength = Mathf.Max(0.02f, segmentLength);
            baseRadius = Mathf.Max(0.01f, baseRadius);
            physicsTimestep = Mathf.Max(1e-5f, physicsTimestep);
            density = Mathf.Max(0.001f, density);
            femStiffness = Mathf.Max(0.1f, femStiffness);
            projectiveIterations = Mathf.Max(1, projectiveIterations);
            conjugateGradientIterations = Mathf.Max(4, conjugateGradientIterations);
            substeps = Mathf.Max(1, substeps);
            newSegmentInitialLengthScale = Mathf.Clamp(newSegmentInitialLengthScale, 0.02f, 1f);
            maximumRadiusScale = Mathf.Max(1f, maximumRadiusScale);
            maxSpeedGrowthScale = Mathf.Max(1f, maxSpeedGrowthScale);
            propulsionLoadCompensation = Mathf.Max(0f, propulsionLoadCompensation);
            propulsionMassCompensation = Mathf.Max(0.1f, propulsionMassCompensation);
            steeringMassCompensation = Mathf.Max(0.1f, steeringMassCompensation);
            speedGrowthPerSection = Mathf.Max(0f, speedGrowthPerSection);
            defeatDirectCosine = Mathf.Clamp01(defeatDirectCosine);
            defeatMinImpactSpeed = Mathf.Max(0f, defeatMinImpactSpeed);
            defeatBodyDistanceFactor = Mathf.Max(0f, defeatBodyDistanceFactor);
            defeatWallTolerance = Mathf.Max(0f, defeatWallTolerance);
        }

        /// <summary>
        /// Re-applies the Python movement profile to scenes that still contain
        /// preview-era serialized overrides. Authored geometry, density and FEM
        /// material stiffness are intentionally left untouched.
        /// </summary>
        public void ApplyPythonDynamicsProfile()
        {
            physicsTimestep = 1f / 120f;
            enforceFixedTimestep = true;
            substeps = 1;
            velocityDamping = 0.42f;
            projectiveIterations = 4;
            maxSubstepDisplacement = 0.20f;
            maxVelocity = 7.5f;
            targetSpeed = 4f;
            driveGain = 28f;
            maxPropulsionAcceleration = 65f;
            maxSteeringAcceleration = 95f;
            targetDeadZone = 0.25f;
            tangentialDrag = 0.65f;
            lateralDrag = 2.8f;
            speedGrowthPerSection = 0.004f;
            maxSpeedGrowthScale = 1.35f;
            propulsionLoadCompensation = 1f;
            propulsionMassCompensation = 2.60f;
            steeringMassCompensation = 1.50f;
            longitudinalFiberStiffness = 0.72f;
            transverseFiberStiffness = 0.15f;
            longitudinalConstraintIterations = 2;
            radiusGrowthPerFood = 0.02f;
            maximumRadiusScale = 1.5f;
            radiusGrowthRate = 1.8f;
            newSegmentInitialLengthScale = 1f;
            collisionRadiusFactor = 0.86f;
            selfContactStiffness = 0.72f;
            defeatDirectCosine = 0.82f;
            defeatMinImpactSpeed = 1.2f;
            defeatBodyDistanceFactor = 0.98f;
            defeatWallTolerance = 0.075f;
        }
    }
}
