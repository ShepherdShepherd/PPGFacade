using System;
using UnityEngine;

namespace AdvancedStrengthSystem
{
    /// <summary>
    /// Per-limb baseline. Kept on the limb so reloading a saved person never
    /// compounds an earlier health or damage multiplier change.
    /// </summary>
    [DisallowMultipleComponent]
    public class StrengthLimbState : MonoBehaviour
    {
        public int strengthLevel = -1;
        public bool initialized;
        public float baseInitialHealth = 1f;
        public float baseImpactDamageMultiplier = 1f;
        public float baseShotDamageMultiplier = 1f;
        public int appliedLevel = -1;
        [NonSerialized] private LimbBehaviour _limb;

        public void Capture()
        {
            if (initialized) return;
            _limb = GetComponent<LimbBehaviour>();
            if (_limb == null) return;
            baseInitialHealth = Mathf.Max(0.001f, _limb.InitialHealth);
            baseImpactDamageMultiplier = _limb.ImpactDamageMultiplier;
            baseShotDamageMultiplier = _limb.ShotDamageMultiplier;
            initialized = true;
        }

        public void RestoreNative()
        {
            if (!initialized) return;
            var limb = _limb != null ? _limb : (_limb = GetComponent<LimbBehaviour>());
            if (limb == null) return;
            var fraction = limb.InitialHealth > 0.001f ? Mathf.Clamp01(limb.Health / limb.InitialHealth) : 1f;
            limb.InitialHealth = baseInitialHealth;
            limb.Health = Mathf.Clamp(fraction * baseInitialHealth, 0f, baseInitialHealth);
            limb.ImpactDamageMultiplier = baseImpactDamageMultiplier;
            limb.ShotDamageMultiplier = baseShotDamageMultiplier;
            appliedLevel = -1;
            strengthLevel = -1;
        }

        private void OnDestroy()
        {
            if (initialized && appliedLevel >= 0) RestoreNative();
        }
    }
}
