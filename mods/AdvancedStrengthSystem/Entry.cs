using System.Collections.Generic;
using UnityEngine;

namespace AdvancedStrengthSystem
{
    /// <summary>
    /// Finds people as they appear and attaches the serialized gameplay data.
    /// The host is a MonoBehaviour supplied by PPGFacade, so normal Update runs.
    /// </summary>
    public class Entry : MonoBehaviour
    {
        private const float ScanInterval = 0.25f;
        private static bool _shuttingDown;
        private float _nextScan;

        public static void OnLoad()
        {
            _shuttingDown = false;
            Debug.Log("[AdvancedStrength] loaded");
        }

        public static void OnUnload()
        {
            _shuttingDown = true;
            ShutdownAll();
            Debug.Log("[AdvancedStrength] unloaded; native ragdoll motors restored");
        }

        private void OnDestroy()
        {
            if (!_shuttingDown) ShutdownAll();
        }

        private void Update()
        {
            if (_shuttingDown || Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + ScanInterval;

            foreach (var person in FindObjectsOfType<PersonBehaviour>())
            {
                if (person == null || person.GetComponent<StrengthLevel>() != null) continue;
                var strength = person.gameObject.AddComponent<StrengthLevel>();
                strength.strengthLevel = StrengthLevel.DefaultLevel;
                person.gameObject.AddComponent<PidRagdollController>();
                Debug.Log("[AdvancedStrength] attached to " + person.name);
            }
        }

        private static void ShutdownAll()
        {
            foreach (var controller in FindObjectsOfType<PidRagdollController>())
                if (controller != null) controller.Shutdown();
            foreach (var strength in FindObjectsOfType<StrengthLevel>())
                if (strength != null) strength.Detach();
        }
    }
}
