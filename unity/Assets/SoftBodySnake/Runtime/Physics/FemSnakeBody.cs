using System;
using System.Collections.Generic;
using UnityEngine;

namespace SoftBodySnake.Physics
{
    /// <summary>
    /// Planar corotational FEM strip solved with Projective Dynamics.
    ///
    /// Three material nodes form every cross-section and four triangular finite
    /// elements connect adjacent sections.  The visible 3D body may be skinned
    /// to the section centres later; the simulation itself remains on the sand
    /// plane, matching the original top-down game.
    /// </summary>
    public sealed class FemSnakeBody : IDisposable
    {
        public const int NodesPerSection = 3;

        /// <summary>
        /// Contact information collected during the most recent Step call.
        /// Arena limits are limits for section centres; the solver keeps the
        /// current body radius inside those limits. A head impact is reported
        /// only when the head is moving into a wall above the configured speed.
        /// </summary>
        public struct BoundaryContactReport
        {
            public bool AnyContact;
            public bool HeadContact;
            public bool HeadImpact;
            public bool HeadSelfContact;
            public bool HeadSelfImpact;
            public Vector2 HeadNormal;
            public Vector2 HeadSelfNormal;
            public Vector2 HeadForward;
            public Vector2 HeadTravelDirection;
            public Vector2 HeadSelfDirection;
            public float HeadImpactSpeed;
            public float HeadSelfImpactSpeed;
            public float HeadClosingSpeed;
            public float HeadSelfClosingSpeed;
            public bool HeadImpactIsDirect;
            public bool HeadSelfImpactIsDirect;
            public int Sequence;

            public void Clear(int sequence)
            {
                AnyContact = false;
                HeadContact = false;
                HeadImpact = false;
                HeadSelfContact = false;
                HeadSelfImpact = false;
                HeadNormal = Vector2.zero;
                HeadSelfNormal = Vector2.zero;
                HeadForward = Vector2.zero;
                HeadTravelDirection = Vector2.zero;
                HeadSelfDirection = Vector2.zero;
                HeadImpactSpeed = 0f;
                HeadSelfImpactSpeed = 0f;
                HeadClosingSpeed = 0f;
                HeadSelfClosingSpeed = 0f;
                HeadImpactIsDirect = false;
                HeadSelfImpactIsDirect = false;
                Sequence = sequence;
            }
        }

        private struct Element
        {
            public int a;
            public int b;
            public int c;
            public Vector2 gradA;
            public Vector2 gradB;
            public Vector2 gradC;
            public float baseWeight;
            public int segment;
        }

        private readonly FemSnakeSettings settings;
        private int sectionCount;
        private Vector2[] restPositions;
        private Vector2[] positions;
        private Vector2[] velocities;
        private float[] masses;
        private float[] inverseMasses;
        private float[] segmentLengthScales;
        private Element[] elements;
        private float[] elementWeights;
        private float[] systemDiagonal;

        private Vector2[] forces;
        private Vector2[] predicted;
        private Vector2[] candidate;
        private Vector2[] rhs;
        private Vector2[] cgResidual;
        private Vector2[] cgPreconditioned;
        private Vector2[] cgDirection;
        private Vector2[] cgApplied;
        private Vector2[] oldPositions;
        private Vector2[] sectionCenters;
        private Vector2[] sectionTangents;
        private Vector2[] sectionVelocities;
        private GpuProjectiveDynamicsSolver gpuProjectiveSolver;
        private GpuProjectiveDynamicsSolver.ElementData[] gpuElements;
        private bool gpuSolverUnavailable;
        private bool gpuSolverLogged;
        private bool gpuSubstepPending;
        private float gpuPendingSubstep;
        private int simulationRevision;
        private double simulatedTime;
        private float lastPropulsionAcceleration;
        private float lastSteeringAcceleration;

        private float currentRadiusScale = 1f;
        private float targetRadiusScale = 1f;
        private Vector2 lastDirection = Vector2.right;
        private float currentSubstep;
        private float inverseSubstepSquared;
        private float systemTimestep = -1f;
        private bool massSystemDirty = true;

        private bool arenaBoundsEnabled;
        private Vector2 arenaMinimum;
        private Vector2 arenaMaximum;
        private float arenaBodyMargin;
        private float arenaRestitution;
        private float arenaTangentialDamping;
        private float arenaHeadImpactSpeed = 1.2f;
        private int boundaryContactSequence;
        private BoundaryContactReport lastBoundaryContact;

        public FemSnakeBody(
            FemSnakeSettings settings,
            Vector2 origin,
            Vector2 initialDirection)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            settings.Validate();
            sectionCount = settings.initialSections;
            lastDirection = Normalise(initialDirection, Vector2.right);

            restPositions = MakeRestPositions(sectionCount);
            positions = new Vector2[sectionCount * NodesPerSection];
            velocities = new Vector2[positions.Length];
            segmentLengthScales = new float[sectionCount - 1];
            Array.Fill(segmentLengthScales, 1f);

            Vector2 across = Perpendicular(lastDirection);
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 material = restPositions[i];
                positions[i] = origin + lastDirection * material.x + across * material.y;
            }

            BuildTopology();
            ResizeScratchArrays();
            RefreshMassAndSystem(1f / 120f);
            TryInitialiseGpuSolver();
            lastBoundaryContact.Clear(boundaryContactSequence);
        }

        public int SectionCount => sectionCount;
        public int NodeCount => positions.Length;
        public int ElementCount => elements.Length;
        public FemSnakeSettings Settings => settings;
        public float CurrentRadiusScale => currentRadiusScale;
        public float TargetRadiusScale => targetRadiusScale;
        public float CurrentRadius => settings.baseRadius * currentRadiusScale;
        public float LastPropulsionAcceleration => lastPropulsionAcceleration;
        public float LastSteeringAcceleration => lastSteeringAcceleration;
        /// <summary>Python-compatible movement multiplier earned by growth.</summary>
        public float SpeedScale
        {
            get
            {
                int addedSections = Mathf.Max(0, sectionCount - settings.initialSections);
                return Mathf.Min(
                    settings.maxSpeedGrowthScale,
                    1f + addedSections * settings.speedGrowthPerSection);
            }
        }

        /// <summary>Current physical head tangent, pointing from the head into free space.</summary>
        public Vector2 HeadForward
        {
            get
            {
                UpdateSectionFrames();
                return sectionTangents[0];
            }
        }
        public float CurrentRestLength
        {
            get
            {
                float length = 0f;
                for (int i = 0; i < segmentLengthScales.Length; i++)
                    length += settings.segmentLength * segmentLengthScales[i];
                return length;
            }
        }
        public float CurrentCenterlineLength
        {
            get
            {
                float length = 0f;
                for (int section = 0; section < sectionCount - 1; section++)
                    length += Vector2.Distance(GetSectionCenter(section), GetSectionCenter(section + 1));
                return length;
            }
        }
        public IReadOnlyList<Vector2> Positions => positions;
        public IReadOnlyList<Vector2> Velocities => velocities;
        public IReadOnlyList<float> SegmentLengthScales => segmentLengthScales;
        public bool ArenaBoundsEnabled => arenaBoundsEnabled;
        public int SimulationRevision => simulationRevision;
        public double SimulatedTime => simulatedTime;
        public string ProjectiveSolverBackend => gpuProjectiveSolver != null && !gpuSolverUnavailable
            ? "GPU Compute Shader"
            : "CPU C# fallback";
        public bool UsesAsynchronousGpuPipeline => gpuProjectiveSolver != null && !gpuSolverUnavailable;
        public Vector2 ArenaMinimum => arenaMinimum;
        public Vector2 ArenaMaximum => arenaMaximum;
        public BoundaryContactReport LastBoundaryContact => lastBoundaryContact;

        public Vector2 HeadPosition
        {
            get
            {
                return (positions[0] + positions[1] + positions[2]) / NodesPerSection;
            }
        }

        public Vector2 HeadVelocity
        {
            get
            {
                return (velocities[0] + velocities[1] + velocities[2]) / NodesPerSection;
            }
        }

        /// <summary>Total material volume represented by the current biological rest state.</summary>
        public float CurrentVolume
        {
            get
            {
                float radius = settings.baseRadius * currentRadiusScale;
                return Mathf.PI * radius * radius * CurrentRestLength;
            }
        }

        public float TotalMass
        {
            get
            {
                float total = 0f;
                for (int i = 0; i < masses.Length; i++)
                    total += masses[i];
                return total;
            }
        }

        public Vector2 GetSectionCenter(int section)
        {
            if ((uint)section >= (uint)sectionCount)
                throw new ArgumentOutOfRangeException(nameof(section));
            int node = section * NodesPerSection;
            return (positions[node] + positions[node + 1] + positions[node + 2]) / NodesPerSection;
        }

        public Vector2 GetNodePosition(int section, int across)
        {
            if ((uint)section >= (uint)sectionCount)
                throw new ArgumentOutOfRangeException(nameof(section));
            if ((uint)across >= NodesPerSection)
                throw new ArgumentOutOfRangeException(nameof(across));
            return positions[section * NodesPerSection + across];
        }

        /// <summary>
        /// Current deformed half-width of a FEM cross-section.  The art skin uses
        /// this as its local tube radius, so physical compression and biological
        /// thickening remain visible in the approved Blender surface.
        /// </summary>
        public float GetSectionRadius(int section)
        {
            if ((uint)section >= (uint)sectionCount)
                throw new ArgumentOutOfRangeException(nameof(section));
            int node = section * NodesPerSection;
            return 0.5f * Vector2.Distance(positions[node], positions[node + 2]);
        }

        public void CopySectionCenters(Vector2[] destination)
        {
            if (destination == null || destination.Length < sectionCount)
                throw new ArgumentException("Destination is smaller than the section count.", nameof(destination));
            UpdateSectionFrames();
            Array.Copy(sectionCenters, destination, sectionCount);
        }

        public void CopySectionRadii(float[] destination)
        {
            if (destination == null || destination.Length < sectionCount)
                throw new ArgumentException("Destination is smaller than the section count.", nameof(destination));
            for (int section = 0; section < sectionCount; section++)
                destination[section] = GetSectionRadius(section);
        }

        /// <summary>
        /// Advances one Unity fixed frame using stable internal FEM substeps.
        /// The target only steers the powered head; all other nodes are passive.
        /// </summary>
        public void Step(float frameDt, Vector2 target, bool drive = true)
        {
            TryStep(frameDt, target, drive);
        }

        /// <summary>
        /// Attempts to submit a simulation step. The asynchronous GPU backend
        /// returns false while its previous result is still in flight, allowing
        /// the caller to retain and accumulate that elapsed time.
        /// </summary>
        public bool TryStep(float frameDt, Vector2 target, bool drive = true)
        {
            if (!(frameDt > 0f) || !float.IsFinite(frameDt))
                throw new ArgumentOutOfRangeException(nameof(frameDt));

            lastBoundaryContact.Clear(boundaryContactSequence);
            int substeps = Mathf.Max(1, settings.substeps);
            float dt = frameDt / substeps;
            bool accepted = false;
            for (int substep = 0; substep < substeps; substep++)
                accepted |= StepSubstep(dt, target, drive);
            return accepted;
        }

        /// <summary>
        /// Adds biological material at the tail and raises the target radius.
        /// The new segment starts short and grows its rest length continuously.
        /// </summary>
        public bool Grow()
        {
            ResetGpuPipeline();
            targetRadiusScale = Mathf.Min(
                settings.maximumRadiusScale,
                targetRadiusScale + settings.radiusGrowthPerFood);

            if (sectionCount >= settings.maxSections)
                return false;

            int oldSectionCount = sectionCount;
            Vector2 tailCenter = GetSectionCenter(oldSectionCount - 1);
            Vector2 previousCenter = GetSectionCenter(oldSectionCount - 2);
            Vector2 direction = Normalise(tailCenter - previousCenter, -lastDirection);
            int oldTailNode = (oldSectionCount - 1) * NodesPerSection;
            Vector2 across = Normalise(
                positions[oldTailNode + 2] - positions[oldTailNode],
                Perpendicular(direction));

            sectionCount++;
            Array.Resize(ref positions, sectionCount * NodesPerSection);
            Array.Resize(ref velocities, sectionCount * NodesPerSection);
            Array.Resize(ref segmentLengthScales, sectionCount - 1);
            float initialLengthScale = settings.newSegmentInitialLengthScale;
            segmentLengthScales[segmentLengthScales.Length - 1] = initialLengthScale;

            Vector2 newCenter = tailCenter + direction * (settings.segmentLength * initialLengthScale);
            float radius = settings.baseRadius * currentRadiusScale;
            int newNode = (sectionCount - 1) * NodesPerSection;
            positions[newNode] = newCenter - across * radius;
            positions[newNode + 1] = newCenter;
            positions[newNode + 2] = newCenter + across * radius;

            Vector2 inheritedVelocity = (
                velocities[oldTailNode] + velocities[oldTailNode + 1] + velocities[oldTailNode + 2]) /
                NodesPerSection;
            velocities[newNode] = inheritedVelocity;
            velocities[newNode + 1] = inheritedVelocity;
            velocities[newNode + 2] = inheritedVelocity;

            restPositions = MakeRestPositions(sectionCount);
            BuildTopology();
            ResizeScratchArrays();
            RefreshMassAndSystem(currentSubstep > 0f ? currentSubstep : 1f / 120f);
            ResolveSelfContacts();
            simulationRevision++;
            return true;
        }

        /// <summary>
        /// Restores the initial FEM topology and state while retaining configured
        /// arena limits. This lets a game restart the simulation without
        /// recreating the controller or its authored visual skin.
        /// </summary>
        public void Reset(Vector2 origin, Vector2 initialDirection)
        {
            ResetGpuPipeline();
            sectionCount = settings.initialSections;
            currentRadiusScale = 1f;
            targetRadiusScale = 1f;
            lastDirection = Normalise(initialDirection, Vector2.right);

            restPositions = MakeRestPositions(sectionCount);
            positions = new Vector2[sectionCount * NodesPerSection];
            velocities = new Vector2[positions.Length];
            segmentLengthScales = new float[sectionCount - 1];
            Array.Fill(segmentLengthScales, 1f);

            Vector2 across = Perpendicular(lastDirection);
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 material = restPositions[i];
                positions[i] = origin + lastDirection * material.x + across * material.y;
            }

            BuildTopology();
            ResizeScratchArrays();
            RefreshMassAndSystem(currentSubstep > 0f ? currentSubstep : 1f / 120f);
            boundaryContactSequence++;
            lastBoundaryContact.Clear(boundaryContactSequence);
            simulationRevision++;
        }

        /// <summary>
        /// Configures soft planar wall contacts. Bounds describe the playable
        /// centre region; the solver keeps the current body radius inside it.
        /// Slow contacts slide, while a fast head impact is reported through
        /// LastBoundaryContact for the gameplay layer.
        /// </summary>
        public void ConfigureArenaBounds(
            Vector2 minimum,
            Vector2 maximum,
            float bodyMargin = 0f,
            float restitution = 0.08f,
            float tangentialDamping = 0.92f,
            float headImpactSpeed = 1.2f)
        {
            if (!IsFinite(minimum) || !IsFinite(maximum) ||
                maximum.x <= minimum.x || maximum.y <= minimum.y)
                throw new ArgumentException("Arena bounds must be finite and have positive size.");

            arenaBoundsEnabled = true;
            arenaMinimum = minimum;
            arenaMaximum = maximum;
            arenaBodyMargin = Mathf.Max(0f, bodyMargin);
            // Match Python's soft wall response even when an older serialized
            // session still supplies the preview value 0.05.
            arenaRestitution = Mathf.Max(0.08f, Mathf.Clamp01(restitution));
            arenaTangentialDamping = Mathf.Clamp01(tangentialDamping);
            // The legacy caller (the game session) still passes 3.5 from an
            // older scene. Python's direct-impact threshold is the safety
            // floor for defeat events; a lower explicit test threshold remains
            // useful for deterministic validation.
            arenaHeadImpactSpeed = Mathf.Min(
                Mathf.Max(0f, headImpactSpeed),
                settings.defeatMinImpactSpeed);
            lastBoundaryContact.Clear(boundaryContactSequence);
        }

        public void ClearArenaBounds()
        {
            arenaBoundsEnabled = false;
            lastBoundaryContact.Clear(boundaryContactSequence);
        }

        public float ElasticEnergy()
        {
            float energy = 0f;
            for (int elementIndex = 0; elementIndex < elements.Length; elementIndex++)
            {
                Element element = elements[elementIndex];
                ComputeDeformation(element, positions, out float f00, out float f01, out float f10, out float f11);
                ComputeProjection(
                    element.segment,
                    f00,
                    f01,
                    f10,
                    f11,
                    out float p00,
                    out float p01,
                    out float p10,
                    out float p11);
                float d00 = f00 - p00;
                float d01 = f01 - p01;
                float d10 = f10 - p10;
                float d11 = f11 - p11;
                energy += 0.5f * elementWeights[elementIndex] *
                          (d00 * d00 + d01 * d01 + d10 * d10 + d11 * d11);
            }
            return energy;
        }

        public bool IsFinite()
        {
            for (int i = 0; i < positions.Length; i++)
            {
                if (!IsFinite(positions[i]) || !IsFinite(velocities[i]) ||
                    !float.IsFinite(masses[i]) || masses[i] <= 0f)
                    return false;
            }
            return true;
        }

        private bool StepSubstep(float dt, Vector2 target, bool drive)
        {
            TryInitialiseGpuSolver();
            bool canPipelineGpu = gpuProjectiveSolver != null && settings.substeps == 1;
            if (canPipelineGpu && gpuSubstepPending)
            {
                GpuProjectiveDynamicsSolver.CompletionStatus status;
                using (SoftBodySnake.Gameplay.SnakePerformanceMarkers.FemGpu.Auto())
                    status = gpuProjectiveSolver.TryComplete(candidate);
                if (status == GpuProjectiveDynamicsSolver.CompletionStatus.Pending)
                    return false;
                gpuSubstepPending = false;

                if (status == GpuProjectiveDynamicsSolver.CompletionStatus.Failed)
                {
                    DisableGpuSolver();
                    SolveProjectiveDynamicsOnCpu();
                    canPipelineGpu = false;
                }
                FinaliseSolvedSubstep(gpuPendingSubstep);
            }

            PrepareSubstepInputs(dt, target, drive);
            if (canPipelineGpu && TryBeginProjectiveDynamicsOnGpu(dt))
                return true;

            SolveProjectiveDynamicsOnCpu();
            FinaliseSolvedSubstep(dt);
            return true;
        }

        private void PrepareSubstepInputs(float dt, Vector2 target, bool drive)
        {
            currentSubstep = dt;
            inverseSubstepSquared = 1f / (dt * dt);
            if (UpdateGrowth(dt))
                massSystemDirty = true;
            if (massSystemDirty || Mathf.Abs(systemTimestep - dt) > 1e-8f)
                RefreshMassAndSystem(dt);
            UpdateSectionFrames();
            ComputeExternalForces(target, drive);

            Array.Copy(positions, oldPositions, positions.Length);
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 acceleration = forces[i] * inverseMasses[i];
                Vector2 displacement = dt * velocities[i] + dt * dt * acceleration;
                displacement = Vector2.ClampMagnitude(displacement, settings.maxSubstepDisplacement);
                predicted[i] = positions[i] + displacement;
                candidate[i] = predicted[i];
            }
        }

        private void SolveProjectiveDynamicsOnCpu()
        {
            for (int iteration = 0; iteration < settings.projectiveIterations; iteration++)
            {
                BuildProjectiveRightHandSide(candidate, predicted, rhs);
                SolveSystem(rhs, candidate);
            }
        }

        private void FinaliseSolvedSubstep(float dt)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 movement = candidate[i] - oldPositions[i];
                positions[i] = oldPositions[i] +
                               Vector2.ClampMagnitude(movement, settings.maxSubstepDisplacement);
            }

            ResolveLongitudinalFibres(dt);
            ResolveTransverseFibres();
            ResolveSelfContacts();

            if (!ArePositionsFinite())
            {
                Array.Copy(oldPositions, positions, positions.Length);
                Array.Clear(velocities, 0, velocities.Length);
                return;
            }

            float damping = Mathf.Exp(-settings.velocityDamping * dt);
            for (int i = 0; i < positions.Length; i++)
            {
                velocities[i] = (positions[i] - oldPositions[i]) / dt * damping;
                velocities[i] = Vector2.ClampMagnitude(velocities[i], settings.maxVelocity);
            }

            // Resolve walls after the unconstrained velocity is known. This
            // preserves the incoming head speed for impact reporting and lets
            // the contact response damp the next frame instead of being
            // overwritten by the velocity-from-position update above.
            ResolveArenaBounds();
            simulationRevision++;
            simulatedTime += dt;
        }

        private void TryInitialiseGpuSolver()
        {
            if (gpuSolverUnavailable || gpuProjectiveSolver != null)
                return;
            if (!GpuProjectiveDynamicsSolver.TryCreate(out gpuProjectiveSolver))
                gpuSolverUnavailable = true;
        }

        private bool TryBeginProjectiveDynamicsOnGpu(float dt)
        {
            TryInitialiseGpuSolver();
            if (gpuProjectiveSolver == null)
                return false;

            if (gpuElements == null || gpuElements.Length != elements.Length)
                gpuElements = new GpuProjectiveDynamicsSolver.ElementData[elements.Length];
            for (int i = 0; i < elements.Length; i++)
            {
                Element element = elements[i];
                gpuElements[i] = new GpuProjectiveDynamicsSolver.ElementData
                {
                    a = element.a,
                    b = element.b,
                    c = element.c,
                    segment = element.segment,
                    gradA = element.gradA,
                    gradB = element.gradB,
                    gradC = element.gradC,
                    weight = elementWeights[i]
                };
            }

            bool submitted;
            using (SoftBodySnake.Gameplay.SnakePerformanceMarkers.FemGpu.Auto())
            {
                submitted = gpuProjectiveSolver.BeginSolve(
                    predicted,
                    masses,
                    systemDiagonal,
                    gpuElements,
                    segmentLengthScales,
                    settings.projectiveIterations,
                    settings.conjugateGradientIterations,
                    settings.conjugateGradientTolerance,
                    inverseSubstepSquared,
                    currentRadiusScale,
                    candidate);
            }
            if (submitted)
            {
                gpuSubstepPending = true;
                gpuPendingSubstep = dt;
                if (!gpuSolverLogged)
                {
                    gpuSolverLogged = true;
                    Debug.Log($"GPU_FEM_ACTIVE nodes={positions.Length} elements={elements.Length} " +
                              $"pdIterations={settings.projectiveIterations} cgIterations={settings.conjugateGradientIterations}");
                }
                return true;
            }

            DisableGpuSolver();
            return false;
        }

        private void DisableGpuSolver()
        {
            gpuProjectiveSolver?.Dispose();
            gpuProjectiveSolver = null;
            gpuSubstepPending = false;
            gpuSolverUnavailable = true;
        }

        private void ResetGpuPipeline()
        {
            gpuProjectiveSolver?.Dispose();
            gpuProjectiveSolver = null;
            gpuSubstepPending = false;
            gpuSolverUnavailable = false;
        }

        public void Dispose()
        {
            gpuProjectiveSolver?.Dispose();
            gpuProjectiveSolver = null;
            gpuSubstepPending = false;
        }

        private bool UpdateGrowth(float dt)
        {
            bool changed = false;
            float radialBlend = 1f - Mathf.Exp(-settings.radiusGrowthRate * dt);
            float nextRadiusScale = Mathf.Lerp(currentRadiusScale, targetRadiusScale, radialBlend);
            if (nextRadiusScale != currentRadiusScale)
            {
                currentRadiusScale = nextRadiusScale;
                changed = true;
            }

            float longitudinalBlend = 1f - Mathf.Exp(-settings.longitudinalGrowthRate * dt);
            for (int i = 0; i < segmentLengthScales.Length; i++)
            {
                float nextScale = Mathf.Lerp(segmentLengthScales[i], 1f, longitudinalBlend);
                if (nextScale == segmentLengthScales[i])
                    continue;
                segmentLengthScales[i] = nextScale;
                changed = true;
            }
            return changed;
        }

        private void ComputeExternalForces(Vector2 target, bool drive)
        {
            Array.Clear(forces, 0, forces.Length);
            lastPropulsionAcceleration = 0f;
            lastSteeringAcceleration = 0f;
            for (int section = 0; section < sectionCount; section++)
            {
                Vector2 tangent = sectionTangents[section];
                Vector2 normal = Perpendicular(tangent);
                Vector2 velocity = sectionVelocities[section];
                float tangentSpeed = Vector2.Dot(velocity, tangent);
                float normalSpeed = Vector2.Dot(velocity, normal);
                Vector2 dragAcceleration =
                    -settings.tangentialDrag * tangentSpeed * tangent -
                    settings.lateralDrag * normalSpeed * normal;

                int node = section * NodesPerSection;
                for (int across = 0; across < NodesPerSection; across++)
                    forces[node + across] += masses[node + across] * dragAcceleration;
            }

            if (!drive)
                return;

            Vector2 forward = sectionTangents[0];
            Vector2 normalToForward = Perpendicular(forward);
            lastDirection = forward;
            Vector2 toTarget = target - HeadPosition;
            Vector2 desired = toTarget.sqrMagnitude >= settings.targetDeadZone * settings.targetDeadZone
                ? Normalise(toTarget, forward)
                : forward;
            float dot = Mathf.Clamp(Vector2.Dot(forward, desired), -1f, 1f);
            float cross = forward.x * desired.y - forward.y * desired.x;
            float steeringAngle = Mathf.Atan2(cross, dot);
            float forwardSpeed = Vector2.Dot(HeadVelocity, forward);

            float lengthRatio = sectionCount / Mathf.Max(1f, settings.initialSections);
            float loadCompensation =
                (1f + (lengthRatio - 1f) * settings.propulsionLoadCompensation) *
                currentRadiusScale;
            float speedScale = SpeedScale;
            float desiredSpeed = settings.targetSpeed * speedScale;
            float propulsion = Mathf.Clamp(
                (desiredSpeed - forwardSpeed) * settings.driveGain * loadCompensation *
                settings.propulsionMassCompensation,
                0f,
                settings.maxPropulsionAcceleration * loadCompensation * speedScale *
                settings.propulsionMassCompensation);
            float steering = steeringAngle / Mathf.PI * settings.maxSteeringAcceleration *
                             settings.steeringMassCompensation;
            lastPropulsionAcceleration = propulsion;
            lastSteeringAcceleration = steering;
            Vector2 acceleration = forward * propulsion + normalToForward * steering;

            for (int across = 0; across < NodesPerSection; across++)
                forces[across] += masses[across] * acceleration;
        }

        private void UpdateSectionFrames()
        {
            for (int section = 0; section < sectionCount; section++)
            {
                int node = section * NodesPerSection;
                sectionCenters[section] =
                    (positions[node] + positions[node + 1] + positions[node + 2]) / NodesPerSection;
                sectionVelocities[section] =
                    (velocities[node] + velocities[node + 1] + velocities[node + 2]) / NodesPerSection;
            }

            if (sectionCount == 2)
            {
                Vector2 tangent = Normalise(sectionCenters[0] - sectionCenters[1], lastDirection);
                sectionTangents[0] = tangent;
                sectionTangents[1] = tangent;
                return;
            }

            sectionTangents[0] = Normalise(sectionCenters[0] - sectionCenters[1], lastDirection);
            for (int section = 1; section < sectionCount - 1; section++)
            {
                sectionTangents[section] = Normalise(
                    sectionCenters[section - 1] - sectionCenters[section + 1],
                    lastDirection);
            }
            sectionTangents[sectionCount - 1] = Normalise(
                sectionCenters[sectionCount - 2] - sectionCenters[sectionCount - 1],
                lastDirection);
        }

        private void BuildProjectiveRightHandSide(
            Vector2[] current,
            Vector2[] inertialTarget,
            Vector2[] destination)
        {
            for (int i = 0; i < destination.Length; i++)
                destination[i] = masses[i] * inverseSubstepSquared * inertialTarget[i];

            for (int elementIndex = 0; elementIndex < elements.Length; elementIndex++)
            {
                Element element = elements[elementIndex];
                ComputeDeformation(element, current, out float f00, out float f01, out float f10, out float f11);
                ComputeProjection(
                    element.segment,
                    f00,
                    f01,
                    f10,
                    f11,
                    out float p00,
                    out float p01,
                    out float p10,
                    out float p11);

                float weight = elementWeights[elementIndex];
                destination[element.a] += weight * MultiplyProjection(p00, p01, p10, p11, element.gradA);
                destination[element.b] += weight * MultiplyProjection(p00, p01, p10, p11, element.gradB);
                destination[element.c] += weight * MultiplyProjection(p00, p01, p10, p11, element.gradC);
            }
        }

        private void SolveSystem(Vector2[] systemRightHandSide, Vector2[] solution)
        {
            ApplySystem(solution, cgApplied);
            float residualSquared = 0f;
            float rhsSquared = 0f;
            for (int i = 0; i < solution.Length; i++)
            {
                cgResidual[i] = systemRightHandSide[i] - cgApplied[i];
                cgPreconditioned[i] = cgResidual[i] / systemDiagonal[i];
                cgDirection[i] = cgPreconditioned[i];
                residualSquared += Vector2.Dot(cgResidual[i], cgResidual[i]);
                rhsSquared += Vector2.Dot(systemRightHandSide[i], systemRightHandSide[i]);
            }

            float rz = Dot(cgResidual, cgPreconditioned);
            float toleranceSquared = settings.conjugateGradientTolerance *
                                     settings.conjugateGradientTolerance *
                                     Mathf.Max(1f, rhsSquared);
            if (residualSquared <= toleranceSquared || Mathf.Abs(rz) < 1e-20f)
                return;

            for (int iteration = 0; iteration < settings.conjugateGradientIterations; iteration++)
            {
                ApplySystem(cgDirection, cgApplied);
                float denominator = Dot(cgDirection, cgApplied);
                if (Mathf.Abs(denominator) < 1e-20f)
                    break;
                float alpha = rz / denominator;
                residualSquared = 0f;
                for (int i = 0; i < solution.Length; i++)
                {
                    solution[i] += alpha * cgDirection[i];
                    cgResidual[i] -= alpha * cgApplied[i];
                    residualSquared += Vector2.Dot(cgResidual[i], cgResidual[i]);
                }
                if (residualSquared <= toleranceSquared)
                    break;

                for (int i = 0; i < solution.Length; i++)
                    cgPreconditioned[i] = cgResidual[i] / systemDiagonal[i];
                float nextRz = Dot(cgResidual, cgPreconditioned);
                float beta = nextRz / rz;
                for (int i = 0; i < solution.Length; i++)
                    cgDirection[i] = cgPreconditioned[i] + beta * cgDirection[i];
                rz = nextRz;
            }
        }

        private void ApplySystem(Vector2[] source, Vector2[] destination)
        {
            for (int i = 0; i < destination.Length; i++)
                destination[i] = masses[i] * inverseSubstepSquared * source[i];

            for (int elementIndex = 0; elementIndex < elements.Length; elementIndex++)
            {
                Element element = elements[elementIndex];
                float weight = elementWeights[elementIndex];
                ApplyElementRow(element.a, element.gradA, element, weight, source, destination);
                ApplyElementRow(element.b, element.gradB, element, weight, source, destination);
                ApplyElementRow(element.c, element.gradC, element, weight, source, destination);
            }
        }

        private static void ApplyElementRow(
            int node,
            Vector2 gradient,
            Element element,
            float weight,
            Vector2[] source,
            Vector2[] destination)
        {
            Vector2 value =
                Vector2.Dot(gradient, element.gradA) * source[element.a] +
                Vector2.Dot(gradient, element.gradB) * source[element.b] +
                Vector2.Dot(gradient, element.gradC) * source[element.c];
            destination[node] += weight * value;
        }

        private void ResolveLongitudinalFibres(float dt)
        {
            float stiffness = settings.longitudinalFiberStiffness;
            for (int iteration = 0; iteration < settings.longitudinalConstraintIterations; iteration++)
            {
                int firstParity = iteration & 1;
                for (int parityPass = 0; parityPass < 2; parityPass++)
                {
                    int parity = (firstParity + parityPass) & 1;
                    for (int segment = parity; segment < sectionCount - 1; segment += 2)
                    {
                        int firstNode = segment * NodesPerSection;
                        int secondNode = firstNode + NodesPerSection;
                        Vector2 first = RowCentre(positions, firstNode);
                        Vector2 second = RowCentre(positions, secondNode);
                        Vector2 delta = first - second;
                        float length = delta.magnitude;
                        if (length < 1e-7f)
                            continue;

                        float targetLength = settings.segmentLength * segmentLengthScales[segment];
                        float constraint = length - targetLength;
                        float firstInverseMass = 1f / RowMass(firstNode);
                        float secondInverseMass = 1f / RowMass(secondNode);
                        float denominator = firstInverseMass + secondInverseMass;
                        if (denominator <= 0f)
                            continue;

                        float lambda = -constraint / denominator * stiffness;
                        Vector2 normal = delta / length;
                        Vector2 firstCorrection = firstInverseMass * lambda * normal;
                        Vector2 secondCorrection = -secondInverseMass * lambda * normal;
                        for (int across = 0; across < NodesPerSection; across++)
                        {
                            positions[firstNode + across] += firstCorrection;
                            positions[secondNode + across] += secondCorrection;
                        }
                    }
                }
            }
        }

        private void ResolveTransverseFibres()
        {
            float stiffness = settings.transverseFiberStiffness;
            float targetDiameter = 2f * settings.baseRadius * currentRadiusScale;
            for (int iteration = 0; iteration < settings.longitudinalConstraintIterations; iteration++)
            {
                for (int section = 0; section < sectionCount; section++)
                {
                    int firstNode = section * NodesPerSection;
                    int secondNode = firstNode + 2;
                    Vector2 delta = positions[firstNode] - positions[secondNode];
                    float length = delta.magnitude;
                    if (length < 1e-7f)
                        continue;

                    float constraint = length - targetDiameter;
                    float firstInverseMass = inverseMasses[firstNode];
                    float secondInverseMass = inverseMasses[secondNode];
                    float denominator = firstInverseMass + secondInverseMass;
                    if (denominator <= 0f)
                        continue;

                    float lambda = -constraint / denominator * stiffness;
                    Vector2 normal = delta / length;
                    positions[firstNode] += firstInverseMass * lambda * normal;
                    positions[secondNode] -= secondInverseMass * lambda * normal;
                }
            }
        }

        private void ResolveSelfContacts()
        {
            if (settings.selfContactIterations <= 0)
                return;

            float radius = settings.baseRadius * currentRadiusScale * settings.collisionRadiusFactor;
            float diameter = 2f * radius;
            for (int iteration = 0; iteration < settings.selfContactIterations; iteration++)
            {
                UpdateSectionFrames();
                for (int first = 0; first < sectionCount; first++)
                {
                    // Python ignores section index differences <= neighbour_skip;
                    // the first eligible remote section is therefore skip + 2.
                    for (int second = first + settings.selfContactNeighbourSkip + 2;
                         second < sectionCount;
                         second++)
                    {
                        Vector2 delta = sectionCenters[first] - sectionCenters[second];
                        float distance = delta.magnitude;
                        if (distance >= diameter)
                            continue;
                        Vector2 normal = distance > 1e-7f
                            ? delta / distance
                            : Normalise(Perpendicular(lastDirection), Vector2.up);
                        float penetration = diameter - distance;
                        int firstNode = first * NodesPerSection;
                        int secondNode = second * NodesPerSection;

                        if (first == 0)
                        {
                            Vector2 relativeVelocity = RowCentre(velocities, firstNode) -
                                                         RowCentre(velocities, secondNode);
                            float impactSpeed = Mathf.Max(0f, -Vector2.Dot(relativeVelocity, normal));
                            Vector2 headVelocity = RowCentre(velocities, firstNode);
                            Vector2 towardRemote = -normal;
                            Vector2 travel = Normalise(headVelocity, sectionTangents[0]);
                            bool direct =
                                Vector2.Dot(sectionTangents[0], towardRemote) >= settings.defeatDirectCosine &&
                                Vector2.Dot(travel, towardRemote) >= settings.defeatDirectCosine &&
                                distance <= 2f * settings.baseRadius * currentRadiusScale *
                                    settings.defeatBodyDistanceFactor;
                            lastBoundaryContact.HeadSelfContact = true;
                            lastBoundaryContact.HeadSelfDirection = towardRemote;
                            lastBoundaryContact.HeadSelfClosingSpeed = Mathf.Max(
                                lastBoundaryContact.HeadSelfClosingSpeed, impactSpeed);
                            if (impactSpeed >= lastBoundaryContact.HeadSelfImpactSpeed)
                            {
                                lastBoundaryContact.HeadSelfNormal = normal;
                                lastBoundaryContact.HeadSelfImpactSpeed = impactSpeed;
                            }
                            if (direct && impactSpeed >= arenaHeadImpactSpeed &&
                                !lastBoundaryContact.HeadSelfImpact)
                            {
                                lastBoundaryContact.HeadSelfImpact = true;
                                lastBoundaryContact.HeadSelfImpactIsDirect = true;
                                boundaryContactSequence++;
                                lastBoundaryContact.Sequence = boundaryContactSequence;
                            }
                        }

                        float firstInverseMass = 1f / RowMass(firstNode);
                        float secondInverseMass = 1f / RowMass(secondNode);
                        float sum = firstInverseMass + secondInverseMass;
                        if (sum <= 0f)
                            continue;
                        Vector2 firstCorrection = normal * penetration * settings.selfContactStiffness *
                                                  (firstInverseMass / sum);
                        Vector2 secondCorrection = -normal * penetration * settings.selfContactStiffness *
                                                   (secondInverseMass / sum);
                        for (int across = 0; across < NodesPerSection; across++)
                        {
                            positions[firstNode + across] += firstCorrection;
                            positions[secondNode + across] += secondCorrection;
                        }
                    }
                }
            }
        }

        private void ResolveArenaBounds()
        {
            if (!arenaBoundsEnabled)
                return;

            float radius = settings.baseRadius * currentRadiusScale;
            float margin = Mathf.Max(arenaBodyMargin, radius * settings.collisionRadiusFactor);
            float minX = arenaMinimum.x + margin;
            float maxX = arenaMaximum.x - margin;
            float minY = arenaMinimum.y + margin;
            float maxY = arenaMaximum.y - margin;
            if (maxX < minX || maxY < minY)
                return;

            for (int section = 0; section < sectionCount; section++)
            {
                int node = section * NodesPerSection;
                Vector2 centre = RowCentre(positions, node);
                Vector2 rowVelocity = RowCentre(velocities, node);
                Vector2 correction = Vector2.zero;
                Vector2 normal = Vector2.zero;

                if (centre.x < minX)
                {
                    correction.x = minX - centre.x;
                    normal += Vector2.right;
                }
                else if (centre.x > maxX)
                {
                    correction.x = maxX - centre.x;
                    normal += Vector2.left;
                }
                if (centre.y < minY)
                {
                    correction.y = minY - centre.y;
                    normal += Vector2.up;
                }
                else if (centre.y > maxY)
                {
                    correction.y = maxY - centre.y;
                    normal += Vector2.down;
                }

                // The position solver clamps a fast crossing exactly onto the
                // wall before this pass. Treat an outward velocity at that edge
                // as a contact as well; otherwise the impact would be invisible
                // because the strict position comparisons above are false.
                const float edgeTolerance = 1e-4f;
                if (normal.sqrMagnitude <= 1e-12f)
                {
                    if (centre.x >= maxX - edgeTolerance && rowVelocity.x > 0f)
                        normal = Vector2.left;
                    else if (centre.x <= minX + edgeTolerance && rowVelocity.x < 0f)
                        normal = Vector2.right;
                    else if (centre.y >= maxY - edgeTolerance && rowVelocity.y > 0f)
                        normal = Vector2.down;
                    else if (centre.y <= minY + edgeTolerance && rowVelocity.y < 0f)
                        normal = Vector2.up;
                }

                if (normal.sqrMagnitude <= 1e-12f)
                    continue;

                normal.Normalize();
                float normalVelocity = Vector2.Dot(rowVelocity, normal);
                float impactSpeed = Mathf.Max(0f, -normalVelocity);
                Vector2 tangent = new Vector2(-normal.y, normal.x);

                for (int across = 0; across < NodesPerSection; across++)
                    positions[node + across] += correction;

                float outwardVelocity = Mathf.Min(0f, normalVelocity);
                float tangentVelocity = Vector2.Dot(rowVelocity, tangent) * arenaTangentialDamping;
                Vector2 resolvedVelocity = normal * (-outwardVelocity * arenaRestitution) +
                                            tangent * tangentVelocity;
                Vector2 velocityDelta = resolvedVelocity - rowVelocity;
                for (int across = 0; across < NodesPerSection; across++)
                    velocities[node + across] += velocityDelta;

                lastBoundaryContact.AnyContact = true;
                if (section != 0)
                    continue;

                lastBoundaryContact.HeadContact = true;
                if (impactSpeed < lastBoundaryContact.HeadImpactSpeed)
                    continue;

                lastBoundaryContact.HeadNormal = normal;
                lastBoundaryContact.HeadImpactSpeed = impactSpeed;
                lastBoundaryContact.HeadClosingSpeed = impactSpeed;
                Vector2 outward = -normal;
                Vector2 headForward = sectionTangents[0];
                Vector2 travel = Normalise(rowVelocity, headForward);
                Vector2 nose = centre + headForward * (2f * CurrentRadius * 0.52f);
                bool nearWall =
                    (outward.x < -0.5f && nose.x <= arenaMinimum.x + settings.defeatWallTolerance) ||
                    (outward.x > 0.5f && nose.x >= arenaMaximum.x - settings.defeatWallTolerance) ||
                    (outward.y < -0.5f && nose.y <= arenaMinimum.y + settings.defeatWallTolerance) ||
                    (outward.y > 0.5f && nose.y >= arenaMaximum.y - settings.defeatWallTolerance);
                bool direct = nearWall &&
                              Vector2.Dot(headForward, outward) >= settings.defeatDirectCosine &&
                              Vector2.Dot(travel, outward) >= settings.defeatDirectCosine;
                lastBoundaryContact.HeadForward = headForward;
                lastBoundaryContact.HeadTravelDirection = travel;
                if (direct && impactSpeed >= arenaHeadImpactSpeed)
                {
                    lastBoundaryContact.HeadImpact = true;
                    lastBoundaryContact.HeadImpactIsDirect = true;
                    boundaryContactSequence++;
                    lastBoundaryContact.Sequence = boundaryContactSequence;
                }
            }
        }

        private void RefreshMassAndSystem(float dt)
        {
            inverseSubstepSquared = 1f / (dt * dt);
            Array.Clear(masses, 0, masses.Length);
            float radius = settings.baseRadius * currentRadiusScale;
            float crossSectionArea = Mathf.PI * radius * radius;
            const float outerWeight = 0.25f;
            const float middleWeight = 0.50f;

            for (int segment = 0; segment < segmentLengthScales.Length; segment++)
            {
                float segmentMass = settings.density * crossSectionArea * settings.segmentLength *
                                    segmentLengthScales[segment];
                int firstNode = segment * NodesPerSection;
                int secondNode = firstNode + NodesPerSection;
                AddRowMass(firstNode, segmentMass * 0.5f, outerWeight, middleWeight);
                AddRowMass(secondNode, segmentMass * 0.5f, outerWeight, middleWeight);
            }

            for (int i = 0; i < masses.Length; i++)
            {
                masses[i] = Mathf.Max(masses[i], 1e-7f);
                inverseMasses[i] = 1f / masses[i];
                systemDiagonal[i] = masses[i] * inverseSubstepSquared;
            }

            float radialVolumeScale = currentRadiusScale * currentRadiusScale;
            for (int elementIndex = 0; elementIndex < elements.Length; elementIndex++)
            {
                Element element = elements[elementIndex];
                float volumeScale = radialVolumeScale * segmentLengthScales[element.segment];
                float weight = element.baseWeight * volumeScale;
                elementWeights[elementIndex] = weight;
                systemDiagonal[element.a] += weight * Vector2.Dot(element.gradA, element.gradA);
                systemDiagonal[element.b] += weight * Vector2.Dot(element.gradB, element.gradB);
                systemDiagonal[element.c] += weight * Vector2.Dot(element.gradC, element.gradC);
            }
            systemTimestep = dt;
            massSystemDirty = false;
        }

        private void AddRowMass(int firstNode, float rowMass, float outerWeight, float middleWeight)
        {
            masses[firstNode] += rowMass * outerWeight;
            masses[firstNode + 1] += rowMass * middleWeight;
            masses[firstNode + 2] += rowMass * outerWeight;
        }

        private void BuildTopology()
        {
            var built = new List<Element>((sectionCount - 1) * 4);
            for (int segment = 0; segment < sectionCount - 1; segment++)
            {
                for (int band = 0; band < 2; band++)
                {
                    int a = segment * NodesPerSection + band;
                    int b = a + 1;
                    int c = (segment + 1) * NodesPerSection + band;
                    int d = c + 1;
                    if (((segment + band) & 1) == 0)
                    {
                        built.Add(CreateElement(a, c, d, segment));
                        built.Add(CreateElement(a, d, b, segment));
                    }
                    else
                    {
                        built.Add(CreateElement(a, c, b, segment));
                        built.Add(CreateElement(b, c, d, segment));
                    }
                }
            }
            elements = built.ToArray();
            elementWeights = new float[elements.Length];
        }

        private Element CreateElement(int a, int b, int c, int segment)
        {
            Vector2 first = restPositions[a];
            Vector2 edgeOne = restPositions[b] - first;
            Vector2 edgeTwo = restPositions[c] - first;
            float determinant = edgeOne.x * edgeTwo.y - edgeTwo.x * edgeOne.y;
            float area = Mathf.Abs(determinant) * 0.5f;
            if (area < 1e-9f)
                throw new InvalidOperationException("Degenerate FEM rest triangle.");

            float inverseDeterminant = 1f / determinant;
            Vector2 gradB = new Vector2(edgeTwo.y, -edgeTwo.x) * inverseDeterminant;
            Vector2 gradC = new Vector2(-edgeOne.y, edgeOne.x) * inverseDeterminant;
            Vector2 gradA = -gradB - gradC;
            return new Element
            {
                a = a,
                b = b,
                c = c,
                gradA = gradA,
                gradB = gradB,
                gradC = gradC,
                baseWeight = settings.femStiffness * area,
                segment = segment
            };
        }

        private Vector2[] MakeRestPositions(int sections)
        {
            var result = new Vector2[sections * NodesPerSection];
            for (int section = 0; section < sections; section++)
            {
                float longitudinal = -section * settings.segmentLength;
                int node = section * NodesPerSection;
                result[node] = new Vector2(longitudinal, -settings.baseRadius);
                result[node + 1] = new Vector2(longitudinal, 0f);
                result[node + 2] = new Vector2(longitudinal, settings.baseRadius);
            }
            return result;
        }

        private void ResizeScratchArrays()
        {
            int nodes = positions.Length;
            masses = new float[nodes];
            inverseMasses = new float[nodes];
            systemDiagonal = new float[nodes];
            forces = new Vector2[nodes];
            predicted = new Vector2[nodes];
            candidate = new Vector2[nodes];
            rhs = new Vector2[nodes];
            cgResidual = new Vector2[nodes];
            cgPreconditioned = new Vector2[nodes];
            cgDirection = new Vector2[nodes];
            cgApplied = new Vector2[nodes];
            oldPositions = new Vector2[nodes];
            sectionCenters = new Vector2[sectionCount];
            sectionTangents = new Vector2[sectionCount];
            sectionVelocities = new Vector2[sectionCount];
        }

        private void ComputeProjection(
            int segment,
            float f00,
            float f01,
            float f10,
            float f11,
            out float p00,
            out float p01,
            out float p10,
            out float p11)
        {
            float longitudinalScale = segmentLengthScales[segment];
            float transverseScale = currentRadiusScale;
            float covariance00 = f00 * longitudinalScale;
            float covariance01 = f01 * transverseScale;
            float covariance10 = f10 * longitudinalScale;
            float covariance11 = f11 * transverseScale;
            float polarX = covariance00 + covariance11;
            float polarY = covariance10 - covariance01;
            float inverseLength = 1f / Mathf.Sqrt(Mathf.Max(polarX * polarX + polarY * polarY, 1e-16f));
            float cosine = polarX * inverseLength;
            float sine = polarY * inverseLength;

            p00 = cosine * longitudinalScale;
            p01 = -sine * transverseScale;
            p10 = sine * longitudinalScale;
            p11 = cosine * transverseScale;
        }

        private static void ComputeDeformation(
            Element element,
            Vector2[] current,
            out float f00,
            out float f01,
            out float f10,
            out float f11)
        {
            Vector2 first = current[element.a];
            Vector2 second = current[element.b];
            Vector2 third = current[element.c];
            f00 = first.x * element.gradA.x + second.x * element.gradB.x + third.x * element.gradC.x;
            f01 = first.x * element.gradA.y + second.x * element.gradB.y + third.x * element.gradC.y;
            f10 = first.y * element.gradA.x + second.y * element.gradB.x + third.y * element.gradC.x;
            f11 = first.y * element.gradA.y + second.y * element.gradB.y + third.y * element.gradC.y;
        }

        private static Vector2 MultiplyProjection(
            float p00,
            float p01,
            float p10,
            float p11,
            Vector2 gradient)
        {
            return new Vector2(
                p00 * gradient.x + p01 * gradient.y,
                p10 * gradient.x + p11 * gradient.y);
        }

        private float RowMass(int firstNode)
        {
            return masses[firstNode] + masses[firstNode + 1] + masses[firstNode + 2];
        }

        private static Vector2 RowCentre(Vector2[] values, int firstNode)
        {
            return (values[firstNode] + values[firstNode + 1] + values[firstNode + 2]) /
                   NodesPerSection;
        }

        private bool ArePositionsFinite()
        {
            for (int i = 0; i < positions.Length; i++)
            {
                if (!IsFinite(positions[i]))
                    return false;
            }
            return true;
        }

        private static bool IsFinite(Vector2 value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y);
        }

        private static float Dot(Vector2[] first, Vector2[] second)
        {
            float result = 0f;
            for (int i = 0; i < first.Length; i++)
                result += Vector2.Dot(first[i], second[i]);
            return result;
        }

        private static Vector2 Normalise(Vector2 value, Vector2 fallback)
        {
            float squared = value.sqrMagnitude;
            return squared > 1e-12f ? value / Mathf.Sqrt(squared) : fallback.normalized;
        }

        private static Vector2 Perpendicular(Vector2 value)
        {
            return new Vector2(-value.y, value.x);
        }
    }
}
