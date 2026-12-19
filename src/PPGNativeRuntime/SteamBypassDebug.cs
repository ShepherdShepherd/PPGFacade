#if DEBUG_STEAM_BYPASS
using System;
using HarmonyLib;
using UnityEngine;

namespace PPGNativeRuntime
{
    /// <summary>Debug-only UI override. This file is not compiled into Release builds.</summary>
    internal static class SteamBypassDebug
    {
        internal static void Install(Harmony harmony)
        {
            var awake = AccessTools.Method(typeof(ExistIfSteam), "Awake");
            if (awake != null) RuntimeEntry.PatchCompat(awake, nameof(OverrideSteamGate), typeof(SteamBypassDebug));
            foreach (var gate in Resources.FindObjectsOfTypeAll<ExistIfSteam>())
            {
                if (gate != null && gate.gameObject.scene.IsValid()) OverrideSteamGate(gate);
            }
            RuntimeLog.Write("DEBUG ONLY: Steam UI gating bypass active (not present in Release builds).");
        }

        public static void OverrideSteamGate(ExistIfSteam __instance)
        {
            if (__instance == null) return;
            if (__instance.Behaviour == ExistIfSteam.ShowBehaviour.SteamIsInitialised)
                __instance.gameObject.SetActive(true);
            else if (__instance.Behaviour == ExistIfSteam.ShowBehaviour.SteamIsNotInitialised)
                __instance.gameObject.SetActive(false);
        }
    }
}
#endif
