using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace SoftBodySnake.Physics
{
    /// <summary>
    /// GPU implementation of the local/global Projective Dynamics loop.
    /// One thread group owns the complete snake, which lets all CG reductions
    /// stay in group shared memory and avoids a dispatch per CG iteration.
    /// </summary>
    internal sealed class GpuProjectiveDynamicsSolver : IDisposable
    {
        internal enum CompletionStatus
        {
            Pending,
            Completed,
            Failed
        }

        internal const int MaximumNodes = 512;

        [StructLayout(LayoutKind.Sequential)]
        internal struct ElementData
        {
            public int a;
            public int b;
            public int c;
            public int segment;
            public Vector2 gradA;
            public Vector2 gradB;
            public Vector2 gradC;
            public float weight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdjacencyData
        {
            public int element;
            public int localNode;

            public AdjacencyData(int element, int localNode)
            {
                this.element = element;
                this.localNode = localNode;
            }
        }

        private const string ShaderResource = "FemProjectiveDynamics";
        private const string KernelName = "SolveProjectiveDynamics";

        private readonly ComputeShader shader;
        private readonly int kernel;

        private ComputeBuffer predictedBuffer;
        private ComputeBuffer massesBuffer;
        private ComputeBuffer diagonalBuffer;
        private ComputeBuffer elementsBuffer;
        private ComputeBuffer adjacencyOffsetsBuffer;
        private ComputeBuffer adjacencyBuffer;
        private ComputeBuffer segmentScalesBuffer;
        private ComputeBuffer outputBuffer;

        private int allocatedNodes;
        private int allocatedElements;
        private int allocatedSegments;
        private int topologyHash;
        private bool disposed;
        private bool solvePending;
        private AsyncGPUReadbackRequest readbackRequest;

        private GpuProjectiveDynamicsSolver(ComputeShader shader)
        {
            this.shader = shader;
            kernel = shader.FindKernel(KernelName);
        }

        public static bool TryCreate(out GpuProjectiveDynamicsSolver solver)
        {
            solver = null;
            if (!Application.isPlaying || !SystemInfo.supportsComputeShaders)
                return false;

            ComputeShader shader = Resources.Load<ComputeShader>(ShaderResource);
            if (shader == null)
            {
                Debug.LogWarning($"GPU FEM disabled: Resources/{ShaderResource}.compute was not found.");
                return false;
            }

            solver = new GpuProjectiveDynamicsSolver(shader);
            return true;
        }

        public bool BeginSolve(
            Vector2[] predicted,
            float[] masses,
            float[] diagonal,
            ElementData[] elements,
            float[] segmentScales,
            int projectiveIterations,
            int conjugateGradientIterations,
            float conjugateGradientTolerance,
            float inverseTimestepSquared,
            float transverseScale,
            Vector2[] destination)
        {
            if (disposed || solvePending || predicted == null || destination == null)
                return false;

            int nodeCount = predicted.Length;
            if (nodeCount == 0 || nodeCount > MaximumNodes || destination.Length != nodeCount ||
                masses.Length != nodeCount || diagonal.Length != nodeCount || elements.Length == 0 ||
                segmentScales.Length == 0)
                return false;

            try
            {
                EnsureBuffers(nodeCount, elements, segmentScales.Length);

                predictedBuffer.SetData(predicted);
                massesBuffer.SetData(masses);
                diagonalBuffer.SetData(diagonal);
                elementsBuffer.SetData(elements);
                segmentScalesBuffer.SetData(segmentScales);

                shader.SetInt("_NodeCount", nodeCount);
                shader.SetInt("_ProjectiveIterations", Mathf.Max(1, projectiveIterations));
                shader.SetInt("_ConjugateGradientIterations", Mathf.Max(1, conjugateGradientIterations));
                shader.SetFloat("_ConjugateGradientTolerance", Mathf.Max(1e-8f, conjugateGradientTolerance));
                shader.SetFloat("_InverseTimestepSquared", inverseTimestepSquared);
                shader.SetFloat("_TransverseScale", transverseScale);
                shader.SetBuffer(kernel, "_Predicted", predictedBuffer);
                shader.SetBuffer(kernel, "_Masses", massesBuffer);
                shader.SetBuffer(kernel, "_Diagonal", diagonalBuffer);
                shader.SetBuffer(kernel, "_Elements", elementsBuffer);
                shader.SetBuffer(kernel, "_AdjacencyOffsets", adjacencyOffsetsBuffer);
                shader.SetBuffer(kernel, "_Adjacency", adjacencyBuffer);
                shader.SetBuffer(kernel, "_SegmentScales", segmentScalesBuffer);
                shader.SetBuffer(kernel, "_Output", outputBuffer);

                shader.Dispatch(kernel, 1, 1, 1);
                readbackRequest = AsyncGPUReadback.Request(outputBuffer);
                solvePending = true;
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"GPU FEM solve failed; falling back to CPU. {exception.Message}");
                Dispose();
                return false;
            }
        }

        public CompletionStatus TryComplete(Vector2[] destination)
        {
            if (disposed || !solvePending || destination == null || destination.Length != allocatedNodes)
                return CompletionStatus.Failed;
            if (!readbackRequest.done)
                return CompletionStatus.Pending;

            solvePending = false;
            if (readbackRequest.hasError)
                return CompletionStatus.Failed;

            try
            {
                var data = readbackRequest.GetData<Vector2>();
                if (data.Length < destination.Length)
                    return CompletionStatus.Failed;
                for (int i = 0; i < destination.Length; i++)
                    destination[i] = data[i];
                return AllFinite(destination)
                    ? CompletionStatus.Completed
                    : CompletionStatus.Failed;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"GPU FEM async readback failed; falling back to CPU. {exception.Message}");
                return CompletionStatus.Failed;
            }
        }

        private void EnsureBuffers(int nodeCount, ElementData[] elements, int segmentCount)
        {
            int nextTopologyHash = unchecked(nodeCount * 397 ^ elements.Length);
            for (int i = 0; i < elements.Length; i++)
            {
                nextTopologyHash = unchecked(nextTopologyHash * 31 + elements[i].a);
                nextTopologyHash = unchecked(nextTopologyHash * 31 + elements[i].b);
                nextTopologyHash = unchecked(nextTopologyHash * 31 + elements[i].c);
            }

            bool layoutChanged = allocatedNodes != nodeCount ||
                                 allocatedElements != elements.Length ||
                                 allocatedSegments != segmentCount;
            if (layoutChanged)
            {
                ReleaseBuffers();
                predictedBuffer = Structured(nodeCount, sizeof(float) * 2);
                massesBuffer = Structured(nodeCount, sizeof(float));
                diagonalBuffer = Structured(nodeCount, sizeof(float));
                elementsBuffer = Structured(elements.Length, Marshal.SizeOf<ElementData>());
                adjacencyOffsetsBuffer = Structured(nodeCount + 1, sizeof(int));
                adjacencyBuffer = Structured(elements.Length * 3, sizeof(int) * 2);
                segmentScalesBuffer = Structured(segmentCount, sizeof(float));
                outputBuffer = Structured(nodeCount, sizeof(float) * 2);
                allocatedNodes = nodeCount;
                allocatedElements = elements.Length;
                allocatedSegments = segmentCount;
                topologyHash = 0;
            }

            if (topologyHash == nextTopologyHash)
                return;

            var perNode = new List<AdjacencyData>[nodeCount];
            for (int node = 0; node < nodeCount; node++)
                perNode[node] = new List<AdjacencyData>(6);
            for (int element = 0; element < elements.Length; element++)
            {
                perNode[elements[element].a].Add(new AdjacencyData(element, 0));
                perNode[elements[element].b].Add(new AdjacencyData(element, 1));
                perNode[elements[element].c].Add(new AdjacencyData(element, 2));
            }

            var offsets = new int[nodeCount + 1];
            var adjacency = new AdjacencyData[elements.Length * 3];
            int cursor = 0;
            for (int node = 0; node < nodeCount; node++)
            {
                offsets[node] = cursor;
                List<AdjacencyData> entries = perNode[node];
                for (int entry = 0; entry < entries.Count; entry++)
                    adjacency[cursor++] = entries[entry];
            }
            offsets[nodeCount] = cursor;

            adjacencyOffsetsBuffer.SetData(offsets);
            adjacencyBuffer.SetData(adjacency);
            topologyHash = nextTopologyHash;
        }

        private static ComputeBuffer Structured(int count, int stride)
        {
            return new ComputeBuffer(count, stride, ComputeBufferType.Structured);
        }

        private static bool AllFinite(Vector2[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (!float.IsFinite(values[i].x) || !float.IsFinite(values[i].y))
                    return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            if (solvePending)
            {
                readbackRequest.WaitForCompletion();
                solvePending = false;
            }
            disposed = true;
            ReleaseBuffers();
        }

        private void ReleaseBuffers()
        {
            predictedBuffer?.Release();
            massesBuffer?.Release();
            diagonalBuffer?.Release();
            elementsBuffer?.Release();
            adjacencyOffsetsBuffer?.Release();
            adjacencyBuffer?.Release();
            segmentScalesBuffer?.Release();
            outputBuffer?.Release();
            predictedBuffer = null;
            massesBuffer = null;
            diagonalBuffer = null;
            elementsBuffer = null;
            adjacencyOffsetsBuffer = null;
            adjacencyBuffer = null;
            segmentScalesBuffer = null;
            outputBuffer = null;
            allocatedNodes = 0;
            allocatedElements = 0;
            allocatedSegments = 0;
            topologyHash = 0;
        }
    }
}
