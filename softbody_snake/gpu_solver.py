"""CUDA implementation of the Projective Dynamics FEM local/global solve."""

from __future__ import annotations

import numpy as np
from numpy.typing import NDArray

try:
    import cupy as cp
except ImportError as error:  # pragma: no cover - this build targets one CUDA machine.
    raise RuntimeError(
        "SoftBody Snake requires cupy-cuda13x[ctk] and an NVIDIA CUDA GPU"
    ) from error


_ASSEMBLE_COROTATIONAL_RHS = cp.RawKernel(
    r"""
    extern "C" __global__
    void assemble_corotational_rhs(
        const float* positions,
        const int* triangles,
        const float* gradients,
        const float* weights,
        const float width_scale,
        const int element_count,
        float* rhs)
    {
        const int element = blockDim.x * blockIdx.x + threadIdx.x;
        if (element >= element_count) return;

        float f00 = 0.0f, f01 = 0.0f;
        float f10 = 0.0f, f11 = 0.0f;
        #pragma unroll
        for (int local = 0; local < 3; ++local) {
            const int node = triangles[element * 3 + local];
            const float px = positions[node * 2];
            const float py = positions[node * 2 + 1];
            const float gx = gradients[(element * 3 + local) * 2];
            const float gy = gradients[(element * 3 + local) * 2 + 1];
            f00 += px * gx;
            f01 += px * gy;
            f10 += py * gx;
            f11 += py * gy;
        }

        // Closest proper 2D rotation of F A^T, computed analytically.  This
        // replaces thousands of tiny SVD calls while remaining the exact polar
        // projection used by the corotational finite element.
        const float covariance00 = f00;
        const float covariance01 = f01 * width_scale;
        const float covariance10 = f10;
        const float covariance11 = f11 * width_scale;
        const float polar_x = covariance00 + covariance11;
        const float polar_y = covariance10 - covariance01;
        const float inverse_length = rsqrtf(
            fmaxf(polar_x * polar_x + polar_y * polar_y, 1.0e-16f)
        );
        const float cosine = polar_x * inverse_length;
        const float sine = polar_y * inverse_length;
        const float weight = weights[element];

        #pragma unroll
        for (int local = 0; local < 3; ++local) {
            const int node = triangles[element * 3 + local];
            const float gx = gradients[(element * 3 + local) * 2];
            const float gy = gradients[(element * 3 + local) * 2 + 1];
            const float projected_x = gx * cosine - gy * sine * width_scale;
            const float projected_y = gx * sine + gy * cosine * width_scale;
            atomicAdd(&rhs[node * 2], weight * projected_x);
            atomicAdd(&rhs[node * 2 + 1], weight * projected_y);
        }
    }
    """,
    "assemble_corotational_rhs",
)


class CudaProjectiveDynamics:
    """Keeps the FEM system and every local/global iteration in GPU memory."""

    def __init__(
        self,
        system_matrix: NDArray[np.float64],
        triangles: NDArray[np.int32],
        gradients: NDArray[np.float64],
        weights: NDArray[np.float64],
        masses: NDArray[np.float64],
        dt: float,
    ) -> None:
        if cp.cuda.runtime.getDeviceCount() != 1:
            raise RuntimeError("This build expects exactly one NVIDIA CUDA device")
        properties = cp.cuda.runtime.getDeviceProperties(0)
        name = properties["name"]
        self.device_name = name.decode() if isinstance(name, bytes) else str(name)
        self.backend_name = f"CUDA/CuPy: {self.device_name}"

        with cp.cuda.Device(0):
            system_gpu = cp.asarray(system_matrix, dtype=cp.float32)
            # The scalar FEM matrix is small (<= 360 x 360) and constant between
            # growth events.  Inverting it once lets every PD global step become
            # one fast cuBLAS matrix multiplication.
            self._inverse = cp.linalg.inv(system_gpu)
            self._triangles = cp.asarray(triangles, dtype=cp.int32)
            self._gradients = cp.asarray(gradients, dtype=cp.float32)
            self._weights = cp.asarray(weights, dtype=cp.float32)
            self._mass_scale = cp.asarray(masses / (dt * dt), dtype=cp.float32)[:, None]
            self._element_count = int(len(triangles))
            self._node_count = int(len(masses))

    def solve(
        self,
        predicted: NDArray[np.float64],
        width_scale: float,
        iterations: int,
    ) -> NDArray[np.float64]:
        with cp.cuda.Device(0):
            candidate = cp.asarray(predicted, dtype=cp.float32)
            inertial_rhs = self._mass_scale * candidate
            threads = 128
            blocks = (self._element_count + threads - 1) // threads
            for _ in range(iterations):
                rhs = inertial_rhs.copy()
                _ASSEMBLE_COROTATIONAL_RHS(
                    (blocks,),
                    (threads,),
                    (
                        candidate,
                        self._triangles,
                        self._gradients,
                        self._weights,
                        np.float32(width_scale),
                        np.int32(self._element_count),
                        rhs,
                    ),
                )
                candidate = self._inverse @ rhs
            return cp.asnumpy(candidate).astype(np.float64, copy=False)
