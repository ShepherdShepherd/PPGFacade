using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace PPGNativeRuntime
{
    /// <summary>
    /// Restores the original 1.27 RejectShadyCode setting UI using the game's own
    /// settings template and radio buttons. The native preference stays in sync
    /// with ppgModCompiler/runtime.json, which is authoritative for our compiler.
    /// </summary>
    internal static class ShadyCodeSettingsUi
    {
        private const string Title = "Reject suspicious mods (PPGFacade)";
        private const string Description =
            "When enabled, the game will reject mods with suspicious code. Takes effect after restart. \n" +
            "<color=#F55><b>It is recommended to keep this enabled. Mods that ask you to disable this setting should be reported.";
        private const string PreferenceField = "RejectShadyCode";
        private static readonly HashSet<int> AttachedButtons = new HashSet<int>();
        private static SettingsGeneratorBehaviour _generator;

        internal static void Inject(SettingsGeneratorBehaviour generator)
        {
            if (generator == null || generator.Container == null) return;
            _generator = generator;
            var preferences = UserPreferenceManager.Current;
            if (preferences == null) return;

            // The native control edits the saved policy; it becomes active next start.
            preferences.RejectShadyCode = CompilerClient.ReadConfiguredRejectShadyCode();
            var buttons = FindButtons(generator);
            if (buttons.Length == 0)
            {
                var row = CreateNativeRow(generator);
                if (row == null) return;
                buttons = row.GetComponentsInChildren<SettingButtonBehaviour>(true).Where(IsSettingButton).ToArray();
                if (generator.SettingsTabsController != null)
                {
                    generator.SettingsTabsController.Settings = generator.Container.GetComponentsInChildren<SettingTemplateBehaviour>();
                    generator.SettingsTabsController.SetCategory(SettingCategory.General);
                }
                RuntimeLog.Write("settings UI injected native RejectShadyCode row with " + buttons.Length + " choices");
            }
            else
            {
                RuntimeLog.Write("settings UI found native RejectShadyCode row with " + buttons.Length + " choices");
            }

            foreach (var button in buttons)
            {
                var id = button.GetInstanceID();
                if (AttachedButtons.Add(id))
                {
                    var captured = button;
                    // Own the click: legacy native listeners enforce a game-only stack guard
                    // and otherwise leave runtime.json out of sync with the game preference.
                    button.Button.onClick.RemoveAllListeners();
                    button.Button.onClick.AddListener(() => PersistChoice(captured));
                }
                button.SetChecked();
            }
        }

        internal static void RefreshAfterPreferencesLoaded()
        {
            if (_generator != null) Inject(_generator);
        }

        internal static bool TrySelect(bool enabled)
        {
            var button = Resources.FindObjectsOfTypeAll<SettingButtonBehaviour>()
                .Where(candidate => IsSettingButton(candidate) && candidate.isActiveAndEnabled &&
                                    candidate.Value is bool value && value == enabled)
                .FirstOrDefault();
            if (button == null) return false;
            button.Button.onClick.Invoke();
            return true;
        }

        private static SettingButtonBehaviour[] FindButtons(SettingsGeneratorBehaviour generator) =>
            generator.Container.GetComponentsInChildren<SettingButtonBehaviour>(true).Where(IsSettingButton).ToArray();

        private static bool IsSettingButton(SettingButtonBehaviour button) =>
            button != null && string.Equals(button.Key, PreferenceField, StringComparison.Ordinal) && button.Value is bool;

        private static void PersistChoice(SettingButtonBehaviour button)
        {
            if (button == null || button.Value is not bool enabled) return;
            var previous = UserPreferenceManager.Current.RejectShadyCode;
            UserPreferenceManager.Current.RejectShadyCode = enabled;
            if (!CompilerClient.TryPersistRejectShadyCode(enabled))
            {
                UserPreferenceManager.Current.RejectShadyCode = previous;
            }
            else
            {
                UserPreferenceManager.Save();
            }
            foreach (var choice in button.transform.parent.GetComponentsInChildren<SettingButtonBehaviour>(true).Where(IsSettingButton))
                choice.SetChecked();
        }

        private static SettingTemplateBehaviour CreateNativeRow(SettingsGeneratorBehaviour generator)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var createSetting = typeof(SettingsGeneratorBehaviour).GetMethod("CreateNewSetting", flags);
            var createButton = typeof(SettingsGeneratorBehaviour).GetMethod("CreateRadioButton", flags);
            if (createSetting == null || createButton == null)
            {
                RuntimeLog.Write("settings UI injection unavailable: native generator methods not found");
                return null;
            }
            var field = typeof(Preferences).GetField(PreferenceField, BindingFlags.Instance | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(bool))
            {
                RuntimeLog.Write("settings UI injection unavailable: Preferences.RejectShadyCode field not found");
                return null;
            }

            var attribute = new SettingAttribute(SettingCategory.General, Title, Description);
            var row = (SettingTemplateBehaviour)createSetting.Invoke(generator, new object[] { attribute });
            createButton.Invoke(generator, new object[] { field, row, true, "Enabled" });
            createButton.Invoke(generator, new object[] { field, row, false, "Disabled" });
            return row;
        }
    }
}
