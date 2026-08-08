using UnityEngine;

namespace SoftBodySnake.Gameplay
{
    [DefaultExecutionOrder(100)]
    public sealed class FemSnakeFace : MonoBehaviour
    {
        [SerializeField] private FemSnakeSurface surface;
        [SerializeField] private Transform leftEye;
        [SerializeField] private Transform rightEye;
        [SerializeField] private Transform leftPupil;
        [SerializeField] private Transform rightPupil;
        private int lastFaceRevision = int.MinValue;

        private void LateUpdate()
        {
            UpdateFaceNow();
        }

        public void Configure(
            FemSnakeSurface owner,
            Transform firstEye,
            Transform secondEye,
            Transform firstPupil,
            Transform secondPupil)
        {
            surface = owner;
            leftEye = firstEye;
            rightEye = secondEye;
            leftPupil = firstPupil;
            rightPupil = secondPupil;
            UpdateFaceNow();
        }

        public void UpdateFaceNow()
        {
            if (surface == null || leftEye == null || rightEye == null ||
                leftPupil == null || rightPupil == null)
                return;
            if (lastFaceRevision == surface.SurfaceRevision)
                return;

            Vector3 forward = Vector3.ProjectOnPlane(surface.HeadForward, Vector3.up).normalized;
            if (forward.sqrMagnitude < 1e-8f)
                forward = Vector3.forward;
            Vector3 side = Vector3.Cross(Vector3.up, forward).normalized;
            float radius = surface.Radius;
            Vector3 head = surface.HeadPosition;
            Vector3 pupilOutward = (Vector3.up * 0.82f + forward * 0.58f).normalized;

            PositionEye(leftEye, leftPupil, head, forward, side, -1f, radius, pupilOutward);
            PositionEye(rightEye, rightPupil, head, forward, side, 1f, radius, pupilOutward);
            lastFaceRevision = surface.SurfaceRevision;
        }

        private static void PositionEye(
            Transform eye,
            Transform pupil,
            Vector3 head,
            Vector3 forward,
            Vector3 side,
            float sideSign,
            float radius,
            Vector3 pupilOutward)
        {
            Vector3 eyePosition = head +
                                  forward * (radius * 0.54f) +
                                  side * (sideSign * radius * 0.34f) +
                                  Vector3.up * (radius * 0.64f);
            eye.position = eyePosition;
            eye.localScale = Vector3.one * (radius * 0.72f);
            // A Unity sphere has a 0.5-unit radius.  The old 0.145 R offset left
            // almost the entire pupil buried inside the 0.36 R eye sphere.
            // Put its centre just outside the white surface while keeping a tiny
            // intersection so it reads as one assembled eye instead of floating.
            pupil.position = eyePosition + pupilOutward * (radius * 0.43f);
            pupil.localScale = Vector3.one * (radius * 0.31f);
        }
    }
}
