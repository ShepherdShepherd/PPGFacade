using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGNativeRuntime
{
    internal sealed class RuntimeConsoleOverlay : MonoBehaviour
    {
        private RuntimeCommands _commands;
        private bool _visible;
        private string _input = string.Empty;
        private readonly List<string> _output = new List<string>();
        private readonly List<string> _history = new List<string>();
        private int _historyIndex;

        internal void Initialise(RuntimeCommands commands)
        {
            _commands = commands;
            _output.Add("PPGFacade console. F10 toggles. F11 reloads the last selected mod. Up/Down recalls commands.");
            _output.Add("mods | status <name> | reload <name|all> | enable <name> | disable <name>");
            _output.Add("allow <name> | trust | revoke <name> | spawn <name> | tail [lines] | click <label> | clear");
        }

        internal void Toggle() => _visible = !_visible;

        private void Update()
        {
            if (!_visible) return;
            RecallHistory();
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Submit();
        }

        private void OnGUI()
        {
            if (!_visible) return;
            GUI.depth = -1000;
            GUILayout.BeginArea(new Rect(20, 20, 960, 520), "PPGFacade Console [F10 close] [F11 reload selected]", GUI.skin.window);
            GUILayout.BeginScrollView(Vector2.zero, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            foreach (var line in _output.Skip(Math.Max(0, _output.Count - 22))) GUILayout.Label(line, GUILayout.ExpandWidth(true));
            GUILayout.EndScrollView();
            GUI.SetNextControlName("PPGNativeConsoleInput");
            _input = GUILayout.TextField(_input, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != "PPGNativeConsoleInput") GUI.FocusControl("PPGNativeConsoleInput");
            GUILayout.EndArea();
        }

        private void RecallHistory()
        {
            if (_history.Count == 0) return;
            if (Input.GetKeyDown(KeyCode.UpArrow)) _historyIndex = Math.Max(0, _historyIndex - 1);
            else if (Input.GetKeyDown(KeyCode.DownArrow)) _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
            else return;
            _input = _historyIndex >= _history.Count ? string.Empty : _history[_historyIndex];
        }

        private void Submit()
        {
            var line = _input.Trim();
            _input = string.Empty;
            if (line.Length == 0) return;
            if (_history.Count == 0 || _history[_history.Count - 1] != line)
            {
                _history.Add(line);
                if (_history.Count > 100) _history.RemoveAt(0);
            }
            _historyIndex = _history.Count;
            _output.Add("> " + line);
            try { _output.AddRange(Execute(line)); }
            catch (Exception ex) { _output.Add("error: " + ex.Message); }
            if (_output.Count > 400) _output.RemoveRange(0, _output.Count - 400);
        }

        private IEnumerable<string> Execute(string line)
        {
            var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var verb = parts[0].ToLowerInvariant();
            var name = string.Join(" ", parts.Skip(1));
            if (verb == "clear")
            {
                _output.Clear();
                return Array.Empty<string>();
            }
            if (verb == "help" || verb == "?")
                return new[] { "mods | status <name> | reload <name|all> | enable <name> | disable <name> | allow <name> | trust | revoke <name> | spawn <name> | tail [lines] | click <label> | clear" };
            if (verb == "mods" || verb == "list") return SummarizeMods(_commands.Execute("mods.list", new JObject()), false);
            if (verb == "status" || verb == "why" || verb == "show")
            {
                if (name.Length == 0) throw new CommandException("usage: status <name>");
                return SummarizeMods(_commands.Execute("mods.status", new JObject { ["name"] = name }), true);
            }
            if (verb == "reload")
            {
                if (name.Length == 0) throw new CommandException("usage: reload <name|all>");
                if (name.Equals("all", StringComparison.OrdinalIgnoreCase))
                    return ModRuntime.Snapshot.Where(m => m.Manifest.Active && m.Phase == ModPhase.Loaded).Select(RequestReload).ToArray();
                return Compact(_commands.Execute("mods.reload", new JObject { ["name"] = name }));
            }
            if (verb is "enable" or "disable")
            {
                if (name.Length == 0) throw new CommandException("usage: " + verb + " <name>");
                return Compact(_commands.Execute("mods." + verb, new JObject { ["name"] = name }));
            }
            if (verb is "allow" or "approve" or "trust-mod")
            {
                if (name.Length == 0) throw new CommandException("usage: " + verb + " <name>");
                return Compact(_commands.Execute("mods.allow", new JObject { ["name"] = name }));
            }
            if (verb is "revoke" or "forget")
            {
                if (name.Length == 0) throw new CommandException("usage: revoke <name>");
                return Compact(_commands.Execute("mods.revoke", new JObject { ["name"] = name }));
            }
            if (verb is "trust" or "consents")
            {
                var result = _commands.Execute("mods.trust", new JObject());
                var entries = result["entries"] as JArray ?? new JArray();
                var lines = new List<string> { "trust store " + result.Value<string>("store") + ": " + entries.Count + " trusted fingerprint(s)" };
                foreach (var entry in entries)
                    lines.Add(entry.Value<string>("name") + " [TRUSTED] " + entry.Value<string>("trustedUtc") + " fingerprint=" + Short(entry.Value<string>("fingerprint")));
                if (entries.Count == 0) lines.Add("No remembered Trust decisions.");
                return lines;
            }
            if (verb == "spawn")
            {
                if (name.Length == 0) throw new CommandException("usage: spawn <native catalog name>");
                return Compact(_commands.Execute("item.spawn", new JObject { ["name"] = name }));
            }
            if (verb == "tail")
            {
                var args = new JObject();
                if (parts.Length > 1 && int.TryParse(parts[1], out var count)) args["lines"] = count;
                return ((JArray)_commands.Execute("console.tail", args)["lines"]).Select(lineToken => lineToken.ToString()).ToArray();
            }
            if (verb == "click")
            {
                if (name.Length == 0) throw new CommandException("usage: click <label>");
                return Compact(_commands.Execute("ui.click", new JObject { ["text"] = name }));
            }
            return Compact(_commands.Execute(verb, new JObject()));
        }

        private static IEnumerable<string> SummarizeMods(JObject result, bool detail)
        {
            var lines = new List<string>();
            foreach (var row in (result["mods"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var name = row.Value<string>("name");
                var status = row.Value<string>("status");
                var phase = row.Value<string>("phase");
                var directory = row.Value<string>("directory");
                var generation = row.Value<int?>("generation") ?? 0;
                lines.Add(name + " [" + status + "] dir=" + directory + " phase=" + phase + " generation=" + generation);
                if (!detail) continue;
                var message = row.Value<string>("message");
                if (!string.IsNullOrWhiteSpace(message))
                    foreach (var part in message.Replace("\r", string.Empty).Split('\n')) lines.Add("  " + part);
                var fingerprint = row.Value<string>("trustFingerprint");
                if (!string.IsNullOrEmpty(fingerprint)) lines.Add("  trusted=" + row.Value<bool>("trusted") + " fingerprint=" + fingerprint);
            }
            if (lines.Count == 0) lines.Add("No matching runtime mod.");
            return lines;
        }

        private static string[] Compact(JObject result) =>
            result.ToString(Newtonsoft.Json.Formatting.None).Split('\n');

        private static string Short(string value) =>
            string.IsNullOrEmpty(value) ? "<none>" : value.Substring(0, Math.Min(12, value.Length));

        private static string RequestReload(ManagedMod mod) =>
            mod.Manifest.Name + ": " + (ModRuntime.RequestHotReload(mod) ? "reload accepted" : "busy");
    }
}
