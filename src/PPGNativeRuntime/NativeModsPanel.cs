using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace PPGNativeRuntime
{
    internal static class NativeModsPanel
    {
        private static ModListUiBehaviour _owner;
        private static readonly Dictionary<ManagedMod, ModEntryUiBehaviour> Rows = new Dictionary<ManagedMod, ModEntryUiBehaviour>();
        private static readonly Color ErrorColor = new Color(1f, 0.137f, 0.137f);
        private static readonly Color WarningColor = new Color(1f, 0.58f, 0.137f);
        internal static ManagedMod LastSelected { get; private set; }

        internal static void Attach(ModListUiBehaviour owner)
        {
            if (owner == null) return;
            if (_owner != owner)
            {
                Rows.Clear();
                _owner = owner;
            }
            var mods = ModRuntime.Snapshot;
            foreach (var stale in Rows.Keys.Where(mod => !mods.Contains(mod)).ToArray())
            {
                if (Rows[stale] != null) UnityEngine.Object.Destroy(Rows[stale].gameObject);
                Rows.Remove(stale);
            }
            foreach (var mod in mods)
            {
                if (!Rows.TryGetValue(mod, out var row) || row == null)
                {
                    row = UnityEngine.Object.Instantiate(owner.ModEntryPrefab, owner.Container).GetComponent<ModEntryUiBehaviour>();
                    row.enabled = false;
                    row.gameObject.SetActive(true);
                    if (NativeUiAdapter.DefaultThumbnail == null) NativeUiAdapter.DefaultThumbnail = row.Thumbnail.sprite;
                    Rows[mod] = row;
                }
                Render(row, mod);
            }
            if (owner.NoModsFoundText != null && Rows.Count > 0) owner.NoModsFoundText.enabled = false;
        }

        internal static void RefreshAll()
        {
            if (_owner == null) return;
            try { Attach(_owner); }
            catch (Exception ex) { RuntimeLog.Write("UI refresh failed: " + ex.GetType().Name + ": " + ex.Message); }
        }

        internal static void AttachToActivePage()
        {
            var owner = UnityEngine.Object.FindObjectOfType<ModListUiBehaviour>();
            if (owner != null) Attach(owner);
        }

        private static void Render(ModEntryUiBehaviour row, ManagedMod mod)
        {
            row.Mod = NativeUiAdapter.Instance.ViewFor(mod);
            row.Thumbnail.sprite = NativeUiAdapter.Instance.GetThumbnail(row.Mod);
            row.TitleText.text = mod.Manifest.Name;
            row.SubtitleText.text = string.IsNullOrWhiteSpace(mod.Manifest.Author) ? string.Empty : "by " + mod.Manifest.Author;
            row.DescriptionText.text = mod.Phase == ModPhase.Suspicious
                ? Clip("This mod contains potentially harmful code. You may accept this risk, but you might regret it.\n" + mod.ConsentMessage, 760)
                : mod.Phase == ModPhase.Failed && !string.IsNullOrWhiteSpace(mod.Message)
                ? Clip(mod.Message, 420)
                : Clip(mod.Manifest.Description ?? string.Empty, 420);
            row.DescriptionText.color = mod.Phase == ModPhase.Suspicious ? Color.yellow : mod.Phase == ModPhase.Failed ? ErrorColor : Color.white;
            row.StatusText.text = Status(mod);
            row.StatusText.color = StatusColor(mod);
            row.SelectButton.onClick.RemoveAllListeners();
            var canToggle = mod.Phase is not (ModPhase.Failed or ModPhase.Suspicious or ModPhase.Queued or ModPhase.Compiling or ModPhase.Loading);
            row.SelectButton.interactable = canToggle;
            if (canToggle) row.SelectButton.onClick.AddListener(() => Toggle(mod));
            foreach (Transform child in row.ButtonContainer) UnityEngine.Object.Destroy(child.gameObject);
            if (mod.Phase == ModPhase.Suspicious)
            {
                AddButton(row, "Trust", () => ModRuntime.RequestTrust(mod));
                AddButton(row, "Recompile", () => ModRuntime.RequestReload(mod));
            }
            else if (mod.Phase == ModPhase.Failed)
                AddButton(row, "Recompile", () => ModRuntime.RequestReload(mod));
            else if (mod.Phase == ModPhase.Disabled)
                AddButton(row, "Enable", () => ModRuntime.RequestEnable(mod));
            else if (mod.Phase == ModPhase.Loaded)
                AddButton(row, "Disable", () => ModRuntime.RequestDisable(mod));
        }

        private static void AddButton(ModEntryUiBehaviour row, string label, UnityAction action)
        {
            var buttonObject = UnityEngine.Object.Instantiate(row.ButtonPrefab, row.ButtonContainer);
            var button = buttonObject.GetComponent<Button>();
            button.onClick.RemoveAllListeners();
            var text = buttonObject.GetComponentInChildren<TMP_Text>();
            if (text != null) text.text = label;
            button.onClick.AddListener(action);
        }

        private static void Toggle(ManagedMod mod)
        {
            LastSelected = mod;
            if (mod.Manifest.Active)
                ModRuntime.RequestDisable(mod);
            else
                ModRuntime.RequestEnable(mod);
        }

        private static string Status(ManagedMod mod) => mod.Phase switch
        {
            ModPhase.Loaded => "ACTIVE",
            ModPhase.Failed => "ERROR",
            ModPhase.Disabled => "INACTIVE",
            ModPhase.Compiling => "COMPILING",
            ModPhase.Loading => "COMPILING",
            ModPhase.Queued => "COMPILING",
            ModPhase.Suspicious => "SUSPECT",
            _ => mod.Phase.ToString().ToUpperInvariant()
        };

        private static Color StatusColor(ManagedMod mod) => mod.Phase switch
        {
            ModPhase.Loaded => new Color(0.351f, 1f, 0.137f),
            ModPhase.Failed => ErrorColor,
            ModPhase.Suspicious => Color.yellow,
            ModPhase.Disabled => Color.gray,
            _ => WarningColor
        };

        private static string Clip(string value, int limit)
        {
            var singleLine = value.Replace("\r", string.Empty).Replace("\n", " ");
            return singleLine.Length > limit ? singleLine.Substring(0, limit) + "…" : singleLine;
        }
    }
}
