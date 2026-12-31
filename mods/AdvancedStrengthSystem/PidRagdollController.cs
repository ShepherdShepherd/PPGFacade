using System;
using System.Collections.Generic;
using UnityEngine;

namespace AdvancedStrengthSystem
{
    /// <summary>
    /// Replaces the native P-only ragdoll motor output. Native joint motors are
    /// kept disabled; PID outputs torque directly. IK targets are optional and
    /// ignored unless enableIk is explicitly turned on.
    /// </summary>
    [DisallowMultipleComponent]
    public class PidRagdollController : MonoBehaviour
    {
        [Header("PID drive")]
        public bool enablePid = true;
        public bool requireConsciousness = true;
        // Gains are angular-acceleration gains: output = inertia * PID(angle, omega).
        public float jointKp = 80f;
        public float jointKi = 10f;
        public float jointKd = 20f;
        public float jointMaxAngularAcceleration = 400f;
        public float uprightKp = 80f;
        public float uprightKi = 8f;
        public float uprightKd = 20f;
        public float uprightMaxAngularAcceleration = 240f;

        [Header("IK (reserved, disabled)")]
        public bool enableIk = false;

        private sealed class AxisPid
        {
            public float Integral;

            public float Compute(float error, float velocity, float kp, float ki, float kd, float dt, float limit)
            {
                if (ki > 0.0001f)
                    Integral = Mathf.Clamp(Integral + error * dt, -limit / ki, limit / ki);
                else
                    Integral = 0f;
                var output = kp * error + ki * Integral - kd * velocity;
                if (Mathf.Abs(output) > limit)
                {
                    if (Mathf.Sign(error) == Mathf.Sign(output)) Integral -= error * dt;
                    output = Mathf.Clamp(output, -limit, limit);
                }
                return output;
            }

            public void Reset()
            {
                Integral = 0f;
            }
        }

        private sealed class NativeLimbState
        {
            public bool UseMotor;
            public bool Enabled;
            public float FakeUprightForce;
        }

        [NonSerialized] private PersonBehaviour _person;
        [NonSerialized] private StrengthLevel _strength;
        [NonSerialized] private Dictionary<LimbBehaviour, AxisPid> _jointPids;
        [NonSerialized] private Dictionary<LimbBehaviour, NativeLimbState> _native;
        [NonSerialized] private Dictionary<LimbBehaviour, float> _ikTargets;
        [NonSerialized] private List<LimbBehaviour> _uprightLimbs;
        [NonSerialized] private AxisPid _uprightPid;
        [NonSerialized] private bool _running;

        private void Awake()
        {
            Initialize();
        }

        private void OnEnable()
        {
            Initialize();
        }

        private void Initialize()
        {
            if (_jointPids != null) return;
            _person = GetComponent<PersonBehaviour>();
            _strength = GetComponent<StrengthLevel>();
            _jointPids = new Dictionary<LimbBehaviour, AxisPid>();
            _native = new Dictionary<LimbBehaviour, NativeLimbState>();
            _ikTargets = new Dictionary<LimbBehaviour, float>();
            _uprightLimbs = new List<LimbBehaviour>();
            _uprightPid = new AxisPid();
            _running = true;
            if (_person == null || _person.Limbs == null) return;
            foreach (var limb in _person.Limbs)
            {
                if (limb == null || limb.PhysicalBehaviour == null || limb.PhysicalBehaviour.rigidbody == null) continue;
                if (limb.Joint != null && limb.HasJoint)
                {
                    _jointPids[limb] = new AxisPid();
                    _native[limb] = new NativeLimbState { UseMotor = limb.Joint.useMotor, Enabled = limb.Joint.enabled, FakeUprightForce = limb.FakeUprightForce };
                }
                else
                {
                    _uprightLimbs.Add(limb);
                }
            }
            if (_uprightLimbs.Count == 0 && _person.Limbs.Length > 0)
            {
                LimbBehaviour heaviest = null;
                var mass = float.MinValue;
                foreach (var limb in _person.Limbs)
                {
                    if (limb == null || limb.PhysicalBehaviour == null || limb.PhysicalBehaviour.rigidbody == null) continue;
                    if (limb.PhysicalBehaviour.rigidbody.mass > mass) { mass = limb.PhysicalBehaviour.rigidbody.mass; heaviest = limb; }
                }
                if (heaviest != null) _uprightLimbs.Add(heaviest);
            }
        }

        /// <summary>Used only when an external IK component is explicitly enabled.</summary>
        public void SetIkJointTarget(LimbBehaviour limb, float targetJointAngle)
        {
            if (!enableIk || limb == null) return;
            _ikTargets[limb] = targetJointAngle;
        }

        public void ClearIkJointTargets()
        {
            _ikTargets.Clear();
        }

        public void SetPidEnabled(bool enabled)
        {
            enablePid = enabled;
            _uprightPid.Reset();
            foreach (var pid in _jointPids.Values) pid.Reset();
            if (!enabled) RestoreNativeState();
        }

        public string DescribeState()
        {
            var joints = _jointPids != null ? _jointPids.Count : 0;
            var motorsOff = 0;
            if (_jointPids != null)
                foreach (var limb in _jointPids.Keys)
                    if (limb != null && limb.Joint != null && !limb.Joint.useMotor) motorsOff++;
            var upright = "";
            if (_uprightLimbs != null)
            {
                foreach (var limb in _uprightLimbs)
                {
                    if (limb == null) continue;
                    if (upright.Length > 0) upright += ",";
                    var body = limb.PhysicalBehaviour != null ? limb.PhysicalBehaviour.rigidbody : null;
                    upright += limb.name + ":" + limb.transform.eulerAngles.z.ToString("0.0") +
                        ",omega=" + (body != null ? body.angularVelocity.ToString("0.00") : "null") +
                        ",mass=" + (body != null ? body.mass.ToString("0.000") : "null") +
                        ",inertia=" + (body != null ? body.inertia.ToString("0.000000") : "null");
                }
            }
            return "running=" + _running + " pid=" + enablePid + " ik=" + enableIk +
                " strength=" + (_strength != null ? _strength.strengthLevel : -1) +
                " rigidity=" + (_strength != null ? _strength.RigidityScale : 1f).ToString("0.00") +
                " joints=" + joints + " motorsDisabled=" + motorsOff +
                " consciousness=" + (_person != null ? _person.Consciousness.ToString("0.00") : "null") +
                " drive=" + DriveFor().ToString("0.00") + " timeScale=" + Time.timeScale.ToString("0.00") +
                " upright=" + upright;
        }

        private void FixedUpdate()
        {
            if (!_running || _person == null) return;
            if (!enablePid)
            {
                RestoreNativeState();
                return;
            }
            var rigidity = _strength != null ? _strength.RigidityScale : 1f;
            var dt = Time.fixedDeltaTime;
            var jointAccelerationLimit = jointMaxAngularAcceleration * rigidity;
            var uprightAccelerationLimit = uprightMaxAngularAcceleration * rigidity;

            foreach (var pair in _jointPids)
            {
                var limb = pair.Key;
                if (limb == null || limb.Joint == null) continue;
                var joint = limb.Joint;
                var body = limb.PhysicalBehaviour != null ? limb.PhysicalBehaviour.rigidbody : null;
                var saved = _native[limb];
                // Even a limp or broken limb must not fall back to native torque.
                joint.useMotor = false;
                limb.FakeUprightForce = 0f;
                var pid = pair.Value;
                if (body == null || body.bodyType != RigidbodyType2D.Dynamic || limb.Broken || limb.Frozen || !limb.IsConsideredAlive)
                {
                    pid.Reset();
                    continue;
                }
                var drive = DriveFor();
                var target = enableIk && _ikTargets.TryGetValue(limb, out var ikTarget)
                    ? ikTarget : PoseTarget(limb, joint);
                var error = Mathf.Clamp(Mathf.DeltaAngle(joint.jointAngle, target), -120f, 120f) * Mathf.Deg2Rad;
                var other = joint.connectedBody;
                var velocity = (body.angularVelocity - (other != null ? other.angularVelocity : 0f)) * Mathf.Deg2Rad;
                var acceleration = pid.Compute(error, velocity, jointKp * rigidity, jointKi * rigidity, jointKd * rigidity, dt, jointAccelerationLimit) * drive;
                var childInertia = Mathf.Max(body.inertia, 0.00001f);
                var effectiveInertia = other != null && other.inertia > 0.00001f
                    ? 1f / (1f / childInertia + 1f / other.inertia) : childInertia;
                var torque = acceleration * effectiveInertia;
                if (Mathf.Abs(torque) > 0.0001f) body.AddTorque(torque, ForceMode2D.Force);
            }

            var uprightDrive = DriveFor();
            foreach (var limb in _uprightLimbs)
            {
                if (limb == null || limb.PhysicalBehaviour == null || limb.PhysicalBehaviour.rigidbody == null) continue;
                var body = limb.PhysicalBehaviour.rigidbody;
                if (body.bodyType != RigidbodyType2D.Dynamic || limb.Frozen || uprightDrive <= 0.001f)
                {
                    continue;
                }
                var error = Mathf.Clamp(Mathf.DeltaAngle(limb.transform.eulerAngles.z, 0f), -150f, 150f) * Mathf.Deg2Rad;
                var acceleration = _uprightPid.Compute(error, body.angularVelocity * Mathf.Deg2Rad, uprightKp * rigidity, uprightKi * rigidity, uprightKd * rigidity, dt, uprightAccelerationLimit) * uprightDrive;
                var torque = acceleration * Mathf.Max(body.inertia, 0.00001f);
                if (Mathf.Abs(torque) > 0.0001f) body.AddTorque(torque, ForceMode2D.Force);
            }
        }

        private float DriveFor()
        {
            if (!requireConsciousness) return 1f;
            return _person == null ? 0f : Mathf.Clamp01(_person.Consciousness);
        }

        private float PoseTarget(LimbBehaviour limb, HingeJoint2D joint)
        {
            var target = joint.referenceAngle;
            var pose = _person.ActivePose;
            if (pose == null || pose.AngleDictionary == null) return target;
            if (!pose.AngleDictionary.TryGetValue(limb, out var limbPose)) return target;
            return target + limbPose.EvaluateAngle(pose.AnimationSpeedMultiplier) * _person.AngleOffset;
        }

        private void RestoreNativeState()
        {
            foreach (var pair in _jointPids)
            {
                var limb = pair.Key;
                if (limb == null || limb.Joint == null || !_native.TryGetValue(limb, out var saved)) continue;
                limb.Joint.useMotor = saved.UseMotor;
                limb.Joint.enabled = saved.Enabled;
                limb.FakeUprightForce = saved.FakeUprightForce;
                pair.Value.Reset();
            }
            _uprightPid.Reset();
        }

        public void Shutdown()
        {
            if (!_running) return;
            RestoreNativeState();
            _running = false;
            enabled = false;
            Destroy(this);
        }

        private void OnDisable()
        {
            if (_running) RestoreNativeState();
        }

        private void OnDestroy()
        {
            if (_running) RestoreNativeState();
            _running = false;
        }
    }
}
