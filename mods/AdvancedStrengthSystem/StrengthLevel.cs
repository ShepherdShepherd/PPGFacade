using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace AdvancedStrengthSystem
{
    /// <summary>
    /// Authoritative, serializable strength for one human. The level is copied
    /// to every limb and controls both tissue toughness and PID rigidity.
    /// </summary>
    [DisallowMultipleComponent]
    public class StrengthLevel : MonoBehaviour
    {
        public const int MinLevel = 0;
        public const int MaxLevel = 10;
        public const int DefaultLevel = 1;
        private const string MenuPrefix = "advancedStrength.";

        [Range(MinLevel, MaxLevel)]
        public int strengthLevel = DefaultLevel;
        [Min(0f)] public float healthPerLevel = 0.5f;
        [Min(0f)] public float impactSofteningPerLevel = 0.35f;
        [Min(0f)] public float shotSofteningPerLevel = 0.25f;

        [NonSerialized] private PersonBehaviour _person;
        [NonSerialized] private bool _ready;
        [NonSerialized] private bool _detached;

        public float RigidityScale
        {
            get { return 1f + Mathf.Clamp(strengthLevel, MinLevel, MaxLevel) * 0.25f; }
        }

        public float HealthScaleFor(int level)
        {
            return 1f + Mathf.Clamp(level, MinLevel, MaxLevel) * Mathf.Max(0f, healthPerLevel);
        }

        private void Awake()
        {
            Sanitize();
            _person = GetComponent<PersonBehaviour>();
        }

        private void OnEnable()
        {
            StartCoroutine(ApplyAfterStart());
        }

        private System.Collections.IEnumerator ApplyAfterStart()
        {
            yield return null;
            if (_detached) yield break;
            _ready = true;
            RegisterContextMenu();
            ApplyToHuman();
        }

        private void OnValidate()
        {
            Sanitize();
        }

        private void Sanitize()
        {
            strengthLevel = Mathf.Clamp(strengthLevel, MinLevel, MaxLevel);
            healthPerLevel = Mathf.Max(0f, healthPerLevel);
            impactSofteningPerLevel = Mathf.Max(0f, impactSofteningPerLevel);
            shotSofteningPerLevel = Mathf.Max(0f, shotSofteningPerLevel);
        }

        public void SetStrengthLevel(int level)
        {
            level = Mathf.Clamp(level, MinLevel, MaxLevel);
            if (level == strengthLevel) return;
            strengthLevel = level;
            ApplyToHuman();
            Debug.Log("[AdvancedStrength] " + (_person != null ? _person.name : name) + " strength=" + level);
        }

        public void ChangeStrengthLevel(int delta)
        {
            SetStrengthLevel(strengthLevel + delta);
        }

        public string DescribeState()
        {
            var alive = 0;
            var total = 0;
            var initialHealth = 0f;
            var impact = 0f;
            var shot = 0f;
            if (_person != null && _person.Limbs != null)
            {
                foreach (var limb in _person.Limbs)
                {
                    if (limb == null) continue;
                    total++;
                    if (limb.IsConsideredAlive) alive++;
                    initialHealth += limb.InitialHealth;
                    impact += limb.ImpactDamageMultiplier;
                    shot += limb.ShotDamageMultiplier;
                }
            }
            if (total == 0) return "level=" + strengthLevel + " rigid=" + RigidityScale.ToString("0.00") + " limbs=0";
            return "level=" + strengthLevel + " rigid=" + RigidityScale.ToString("0.00") +
                " limbs=" + total + " alive=" + alive +
                " avgMaxHealth=" + (initialHealth / total).ToString("0.00") +
                " avgImpactMul=" + (impact / total).ToString("0.000") +
                " avgShotMul=" + (shot / total).ToString("0.000");
        }

        public void ApplyToHuman()
        {
            if (!_ready || _detached) return;
            if (_person == null) _person = GetComponent<PersonBehaviour>();
            if (_person == null || _person.Limbs == null) return;
            var healthScale = HealthScaleFor(strengthLevel);
            var impactScale = 1f + Mathf.Max(0, strengthLevel) * impactSofteningPerLevel;
            var shotScale = 1f + Mathf.Max(0, strengthLevel) * shotSofteningPerLevel;

            foreach (var limb in _person.Limbs)
            {
                if (limb == null) continue;
                var state = limb.GetComponent<StrengthLimbState>();
                if (state == null) state = limb.gameObject.AddComponent<StrengthLimbState>();
                state.Capture();
                if (!state.initialized) continue;

                var previousScale = state.appliedLevel >= 0 ? HealthScaleFor(state.appliedLevel) : 1f;
                var damageTaken = Mathf.Max(0f, state.baseInitialHealth * previousScale - limb.Health);
                limb.InitialHealth = state.baseInitialHealth * healthScale;
                limb.Health = Mathf.Clamp(limb.InitialHealth - damageTaken, 0f, limb.InitialHealth);
                limb.ImpactDamageMultiplier = state.baseImpactDamageMultiplier / impactScale;
                limb.ShotDamageMultiplier = state.baseShotDamageMultiplier / shotScale;
                state.strengthLevel = strengthLevel;
                state.appliedLevel = strengthLevel;
            }
        }

        private void RegisterContextMenu()
        {
            if (_person == null || _person.Limbs == null) return;
            foreach (var limb in _person.Limbs)
            {
                if (limb == null || limb.PhysicalBehaviour == null) continue;
                var options = limb.PhysicalBehaviour.ContextMenuOptions;
                if (options == null) continue;
                options.Buttons.RemoveAll(button => button.Identity != null && button.Identity.StartsWith(MenuPrefix, StringComparison.Ordinal));
                options.Buttons.Add(new ContextMenuButton(
                    MenuPrefix + "increase",
                    () => "+ Strength (" + strengthLevel + ")",
                    "Increase this human's strength level. Higher strength is more rigid and takes less damage.",
                    (UnityAction)(() => ChangeStrengthLevel(1))));
                options.Buttons.Add(new ContextMenuButton(
                    MenuPrefix + "decrease",
                    () => "- Strength (" + strengthLevel + ")",
                    "Decrease this human's strength level.",
                    (UnityAction)(() => ChangeStrengthLevel(-1))));
            }
        }

        private void RemoveContextMenu()
        {
            if (_person == null || _person.Limbs == null) return;
            foreach (var limb in _person.Limbs)
            {
                if (limb == null || limb.PhysicalBehaviour == null || limb.PhysicalBehaviour.ContextMenuOptions == null) continue;
                limb.PhysicalBehaviour.ContextMenuOptions.Buttons.RemoveAll(button => button.Identity != null && button.Identity.StartsWith(MenuPrefix, StringComparison.Ordinal));
            }
        }

        public void RestoreNative()
        {
            if (_person == null) return;
            if (_person.Limbs == null) return;
            foreach (var limb in _person.Limbs)
            {
                if (limb == null) continue;
                var state = limb.GetComponent<StrengthLimbState>();
                if (state != null) state.RestoreNative();
            }
        }

        public void Detach()
        {
            if (_detached) return;
            _detached = true;
            _ready = false;
            RemoveContextMenu();
            RestoreNative();
            StopAllCoroutines();
            if (_person != null && _person.Limbs != null)
            {
                foreach (var limb in _person.Limbs)
                {
                    if (limb == null) continue;
                    var state = limb.GetComponent<StrengthLimbState>();
                    if (state != null) Destroy(state);
                }
            }
            enabled = false;
            Destroy(this);
        }

        private void OnDestroy()
        {
            if (_detached) return;
            RemoveContextMenu();
            RestoreNative();
        }
    }
}
