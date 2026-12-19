using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace PPGNativeRuntime
{
    public static class RuntimeEntry
    {
        private static Harmony _harmony;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void UnityBoot()
        {
            RuntimeLog.Write("Unity runtime initialize callback reached; starting ModRuntime.");
            ModRuntime.EnsureStarted();
        }

        public static void Initialize()
        {
            if (_harmony != null) return;
            RuntimeLog.Initialise(Path.GetDirectoryName(typeof(RuntimeEntry).Assembly.Location));
            _harmony = new Harmony("ppg.native.runtime.2");
            var global = GameReflection.FindType("Global");
            var awake = global == null ? null : AccessTools.Method(global, "Awake");
            var update = global == null ? null : AccessTools.Method(global, "Update");
            if (update != null) PatchCompat(update, nameof(NativeUiHooks.StartRuntime));
            else RuntimeLog.Write("bootstrap hook unavailable: Global.Update");
#if !LEGACY127
            PatchCompat(AccessTools.Method(typeof(ModListUiBehaviour), "Awake"), nameof(NativeUiHooks.Awake));
            PatchCompat(AccessTools.Method(typeof(ModListUiBehaviour), "UpdateUi"), nameof(NativeUiHooks.UpdateUi));
#endif
            var populate = AccessTools.Method(typeof(CatalogBehaviour), "Populate");
            if (populate != null) PatchCompat(populate, nameof(NativeUiHooks.CatalogPopulated));
            else RuntimeLog.Write("lifecycle hook unavailable: CatalogBehaviour.Populate");
            var warning = GameReflection.FindType("SteamWarningDialog");
            var warningUpdate = warning == null ? null : AccessTools.Method(warning, "Update");
            if (warningUpdate != null) PatchCompat(warningUpdate, nameof(NativeUiHooks.StartRuntime));
            var settingsGenerator = GameReflection.FindType("SettingsGeneratorBehaviour");
            var generateSettings = settingsGenerator == null ? null : AccessTools.Method(settingsGenerator, "Generate");
            if (generateSettings != null) PatchCompat(generateSettings, nameof(NativeUiHooks.SettingsGenerated));
            else RuntimeLog.Write("settings hook unavailable: SettingsGeneratorBehaviour.Generate");
            var preferenceManager = GameReflection.FindType("UserPreferenceManager");
            var loadPreferences = preferenceManager == null ? null : AccessTools.Method(preferenceManager, "Load");
            if (loadPreferences != null) PatchCompat(loadPreferences, nameof(NativeUiHooks.PreferencesLoaded));
            else RuntimeLog.Write("settings refresh hook unavailable: UserPreferenceManager.Load");
#if DEBUG_STEAM_BYPASS
            SteamBypassDebug.Install(_harmony);
#endif
            RuntimeLog.Write("runtime hooks installed.");
        }

        internal static void PatchCompat(MethodBase target, string postfixName, Type postfixType = null)
        {
            postfixType = postfixType ?? typeof(NativeUiHooks);
            var postfixMethod = postfixType.GetMethod(postfixName, BindingFlags.Static | BindingFlags.Public);
            if (postfixMethod == null) throw new MissingMethodException(typeof(NativeUiHooks).FullName, postfixName);
            foreach (var candidate in typeof(Harmony).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => m.Name == "Patch" && m.GetParameters().Length >= 3 && m.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(MethodBase))))
            {
                var parameters = candidate.GetParameters();
                var args = new object[parameters.Length];
                args[0] = target;
                var postfixIndex = Array.FindIndex(parameters, p => p.Name == "postfix");
                if (postfixIndex < 0) postfixIndex = 2;
                args[postfixIndex] = new HarmonyMethod(postfixMethod);
                try
                {
                    candidate.Invoke(_harmony, args);
                    RuntimeLog.Write("harmony patch installed for " + target.DeclaringType + "." + target.Name + " via " + parameters.Length + " parameter overload.");
                    return;
                }
                catch (TargetInvocationException) when (candidate != typeof(Harmony).GetMethods().Last())
                {
                    // Try the next Harmony generation's overload instead of assuming 2.9 signatures.
                }
            }
            throw new MissingMethodException("No compatible Harmony.Patch overload found for " + target);
        }

    }

    public static class NativeUiHooks
    {
        public static void StartRuntime()
        {
            try
            {
                ModRuntime.EnsureStarted();
            }
            catch (Exception ex) { RuntimeLog.Write("main-thread bootstrap failed: " + ex); }
        }
#if !LEGACY127
        public static void Awake(ModListUiBehaviour __instance)
        {
            ModRuntime.EnsureStarted();
        }

        public static void UpdateUi(ModListUiBehaviour __instance)
        {
            NativeModsPanel.Attach(__instance);
        }
#endif

        public static void CatalogPopulated()
        {
            ModRuntime.EnsureStarted();
            ModRuntime.OnNativeCatalogPopulated();
        }

        public static void SettingsGenerated(SettingsGeneratorBehaviour __instance)
        {
            try
            {
                ShadyCodeSettingsUi.Inject(__instance);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("settings UI injection failed: " + ex);
            }
        }

        public static void PreferencesLoaded()
        {
            try
            {
                ShadyCodeSettingsUi.RefreshAfterPreferencesLoaded();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("settings UI refresh failed: " + ex);
            }
        }
    }
}
