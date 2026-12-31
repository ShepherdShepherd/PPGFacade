using System;
using UnityEngine;

namespace AdvancedStrengthSystem
{
    /// <summary>
    /// Optional analytic two-bone IK adapter. It is intentionally not attached
    /// by Entry and does nothing unless ikEnabled is set and a controller has
    /// enableIk enabled. The default mod therefore runs PID posture only.
    /// </summary>
    [DisallowMultipleComponent]
    public class TwoBoneIk : MonoBehaviour
    {
        public bool ikEnabled = false;
        public PidRagdollController controller;
        public LimbBehaviour upperLimb;
        public LimbBehaviour lowerLimb;
        public LimbBehaviour tipLimb;
        public Transform target;
        [Range(-1f, 1f)] public float bendDirection = 1f;
        [Range(0f, 1f)] public float weight = 1f;

        private void LateUpdate()
        {
            if (!ikEnabled || controller == null || !controller.enableIk || target == null || upperLimb == null || lowerLimb == null || tipLimb == null) return;
            if (upperLimb.Joint == null || lowerLimb.Joint == null) return;
            var a = (Vector2)upperLimb.transform.position;
            var b = (Vector2)lowerLimb.transform.position;
            var c = (Vector2)tipLimb.transform.position;
            var l1 = Vector2.Distance(a, b);
            var l2 = Vector2.Distance(b, c);
            if (l1 < 0.0001f || l2 < 0.0001f || !TwoBoneIkMath.TrySolve(a, (Vector2)target.position, l1, l2, bendDirection, out var elbow))
                return;
            var upperAngle = Mathf.Atan2(elbow.y - a.y, elbow.x - a.x) * Mathf.Rad2Deg;
            var lowerAngle = Mathf.Atan2(target.position.y - elbow.y, target.position.x - elbow.x) * Mathf.Rad2Deg;
            var parentAngle = upperLimb.Joint.connectedBody != null
                ? upperLimb.Joint.connectedBody.transform.eulerAngles.z : 0f;
            var upperTarget = upperLimb.Joint.referenceAngle + Mathf.DeltaAngle(parentAngle, upperAngle);
            var lowerTarget = lowerLimb.Joint.referenceAngle + Mathf.DeltaAngle(upperAngle, lowerAngle);
            var blend = Mathf.Clamp01(weight);
            controller.SetIkJointTarget(upperLimb, Mathf.LerpAngle(upperLimb.Joint.referenceAngle, upperTarget, blend));
            controller.SetIkJointTarget(lowerLimb, Mathf.LerpAngle(lowerLimb.Joint.referenceAngle, lowerTarget, blend));
        }

        private void OnDisable()
        {
            if (controller != null) controller.ClearIkJointTargets();
        }
    }

    public static class TwoBoneIkMath
    {
        /// <summary>Analytic elbow position; negative bend flips the elbow side.</summary>
        public static bool TrySolve(Vector2 root, Vector2 target, float upperLength, float lowerLength, float bendDirection, out Vector2 elbow)
        {
            elbow = root;
            var delta = target - root;
            var distance = delta.magnitude;
            if (distance < 0.0001f || upperLength <= 0f || lowerLength <= 0f) return false;
            var reach = Mathf.Clamp(distance, Mathf.Abs(upperLength - lowerLength) + 0.0001f, upperLength + lowerLength - 0.0001f);
            var direction = delta / distance;
            var along = (upperLength * upperLength - lowerLength * lowerLength + reach * reach) / (2f * reach);
            var heightSq = upperLength * upperLength - along * along;
            if (heightSq < 0f) heightSq = 0f;
            var perpendicular = new Vector2(-direction.y, direction.x) * Mathf.Sqrt(heightSq) * (bendDirection < 0f ? -1f : 1f);
            elbow = root + direction * along + perpendicular;
            return true;
        }
    }
}
