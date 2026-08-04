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

        [Header("Material")]
        [Tooltip("Volumetric density used by m = density * PI * r^2 * length.")]
        [Min(0.001f)] public float density = 1.0f;
        [Min(0.1f)] public float femStiffness = 480f;
        [Min(0f)] public float velocityDamping = 1.25f;
        [Range(0f, 1f)] public float longitudinalFiberStiffness = 0.82f;
        [Tooltip("Keeps each three-node FEM row close to the biological tube diameter.")]
        [Range(0f, 1f)] public float transverseFiberStiffness = 0.88f;
        [Min(1)] public int longitudinalConstraintIterations = 3;

        [Header("Projective Dynamics")]
        [Range(1, 12)] public int projectiveIterations = 5;
        [Range(4, 80)] public int conjugateGradientIterations = 28;
        [Min(1e-8f)] public float conjugateGradientTolerance = 1e-5f;
        [Range(1, 8)] public int substeps = 3;
        [Min(0.01f)] public float maxSubstepDisplacement = 0.18f;
        [Min(0.1f)] public float maxVelocity = 12f;

        [Header("Movement")]
        [Min(0f)] public float targetSpeed = 2.5f;
        [Min(0f)] public float driveGain = 18f;
        [Min(0f)] public float maxPropulsionAcceleration = 28f;
        [Min(0f)] public float maxSteeringAcceleration = 42f;
        [Min(0f)] public float targetDeadZone = 0.08f;
        [Min(0f)] public float tangentialDrag = 0.55f;
        [Min(0f)] public float lateralDrag = 3.2f;

        [Header("Biological growth")]
        [Tooltip("Relative radius increase earned by one food item.")]
        [Min(0f)] public float radiusGrowthPerFood = 0.012f;
        [Min(1f)] public float maximumRadiusScale = 1.45f;
        [Min(0.01f)] public float radiusGrowthRate = 0.55f;
        [Range(0.02f, 0.40f)] public float newSegmentInitialLengthScale = 0.08f;
        [Min(0.01f)] public float longitudinalGrowthRate = 0.85f;

        [Header("Collision")]
        [Range(0.5f, 1.2f)] public float collisionRadiusFactor = 0.92f;
        [Range(0f, 1f)] public float selfContactStiffness = 0.70f;
        [Range(0, 8)] public int selfContactIterations = 2;
        [Range(1, 8)] public int selfContactNeighbourSkip = 3;

        public void Validate()
        {
            initialSections = Mathf.Max(2, initialSections);
            maxSections = Mathf.Max(initialSections, maxSections);
            segmentLength = Mathf.Max(0.02f, segmentLength);
            baseRadius = Mathf.Max(0.01f, baseRadius);
            density = Mathf.Max(0.001f, density);
            femStiffness = Mathf.Max(0.1f, femStiffness);
            projectiveIterations = Mathf.Max(1, projectiveIterations);
            conjugateGradientIterations = Mathf.Max(4, conjugateGradientIterations);
            substeps = Mathf.Max(1, substeps);
            newSegmentInitialLengthScale = Mathf.Clamp(newSegmentInitialLengthScale, 0.02f, 0.40f);
            maximumRadiusScale = Mathf.Max(1f, maximumRadiusScale);
        }
    }
}
