using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGDevRuntime
{
    [BepInPlugin(PluginGuid, "PPGFacade Developer Runtime", "0.1.0-beta.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "ppgmodcompiler.dev.runtime";
        public static Plugin Instance { get; private set; }

        private readonly ConcurrentQueue<string> _logs = new ConcurrentQueue<string>();
        private readonly List<string> _history = new List<string>();
        private DevServer _server;
        private CommandRouter _router;
        private ConfigEntry<bool> _enabled;
        private ConfigEntry<int> _port;
        private ConfigEntry<bool> _overlay;
        private string _input = string.Empty;
        private Vector2 _scroll;
        private Rect _window = new Rect(24f, 24f, 780f, 440f);
        private bool _consoleVisible;
        private bool _scrollToBottom;
        private GUIStyle _logStyle;

        public void Log(string message)
        {
            try { Logger.LogDebug(message); } catch { }
            _logs.Enqueue(message);
            while (_logs.Count > 600) _logs.TryDequeue(out _);
        }

        private void Awake()
        {
            Instance = this;
            _enabled = Config.Bind("Bridge", "Enabled", true, "Enable the loopback developer bridge.");
            _port = Config.Bind("Bridge", "Port", 32514, "Loopback TCP port. Never exposed beyond 127.0.0.1.");
            _overlay = Config.Bind("Console", "EnableOverlay", true, "Enable the in-game overlay toggled with F10.");
            _router = new CommandRouter();
            if (_enabled.Value)
            {
                try
                {
                    _server = new DevServer(_port.Value, _router);
                    _server.Start();
            Logger.LogInfo("PPGFacade Developer Runtime listening on 127.0.0.1:" + _port.Value + " (F10 opens the in-game console).");
                }
                catch (Exception ex)
                {
                    Logger.LogError("Could not start the developer bridge on 127.0.0.1:" + _port.Value + ": " + ex.Message);
                }
            }
            Application.logMessageReceived += OnLog;
        }

        private void OnDestroy()
        {
            Application.logMessageReceived -= OnLog;
            try { _server?.Dispose(); } catch { }
            if (ReferenceEquals(Instance, this)) Instance = null;
        }

        private void OnLog(string condition, string stackTrace, LogType type)
        {
            Log("[" + type + "] " + condition);
        }

        private void Update()
        {
            _server?.Pump();
            if (_overlay.Value && Input.GetKeyDown(KeyCode.F10))
            {
                _consoleVisible = !_consoleVisible;
                _scrollToBottom = true;
            }
            if (_consoleVisible && Input.GetKeyDown(KeyCode.Return))
            {
                SubmitConsole();
            }
        }

        private void SubmitConsole()
        {
            var text = (_input ?? string.Empty).Trim();
            _input = string.Empty;
            if (text.Length == 0) return;
            AddHistory("> " + text);
            if (text.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                _history.Clear();
                return;
            }
            try
            {
                var parsed = ParseLine(text);
                var command = parsed.Item1;
                var args = parsed.Item2;
                var output = _server.ExecuteDirect(command, args, out var ok);
                foreach (var line in output.Replace("\r", string.Empty).Split('\n')) AddHistory(line);
                if (!ok) Log("console command failed: " + text);
            }
            catch (Exception ex)
            {
                AddHistory("error: " + ex.Message);
            }
            _scrollToBottom = true;
        }

        private void AddHistory(string line)
        {
            _history.Add(line);
            while (_history.Count > 500) _history.RemoveAt(0);
        }

        private void OnGUI()
        {
            if (!_consoleVisible) return;
            if (_logStyle == null)
            {
                _logStyle = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 12, richText = false };
            }
            _window = GUILayout.Window(781144, _window, DrawConsole, "PPG Developer Console  —  F10 toggles  —  127.0.0.1:" + _port.Value);
        }

        private void DrawConsole(int id)
        {
            GUILayout.BeginVertical();
            if (_scrollToBottom)
            {
                _scroll.y = float.MaxValue;
                _scrollToBottom = false;
            }
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _history.Count; i++) GUILayout.Label(_history[i], _logStyle);
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            _input = GUILayout.TextField(_input, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Run", GUILayout.Width(64))) SubmitConsole();
            if (GUILayout.Button("Logs", GUILayout.Width(64)))
            {
                foreach (var entry in _logs) { if (_logs.TryDequeue(out var line)) AddHistory("[log] " + line); else break; }
                _scrollToBottom = true;
            }
            if (GUILayout.Button("Close", GUILayout.Width(64))) _consoleVisible = false;
            GUILayout.EndHorizontal();
            GUILayout.Label("Examples: items  |  types  |  serialize 12345  |  call 12345 Ignite  |  call --type PhysicalBehaviour FindPhysicalProperties \"Wood\"  |  reload", _logStyle);
            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        public void ScheduleRestart(int delayMs)
        {
            StartCoroutine(RestartAfter(delayMs));
        }

        private IEnumerator RestartAfter(int delayMs)
        {
            Logger.LogWarning("Developer runtime reload requested; quitting in " + delayMs + " ms for a fresh native compile/load.");
            yield return new WaitForSecondsRealtime(delayMs / 1000f);
            Application.Quit();
        }

        private static Tuple<string, JObject> ParseLine(string line)
        {
            var parts = Split(line);
            if (parts.Count == 0) throw new ArgumentException("Empty command.");
            var verb = parts[0].ToLowerInvariant();
            switch (verb)
            {
                case "ping": return Pair("ping");
                case "help": return Pair("help");
                case "items": return Pair("items.list");
                case "types": return Pair("items.types");
                case "mods": return Pair("mods.list");
                case "components":
                    return Pair("item.components", IdArgs(parts, 1));
                case "serialize":
                case "serialization":
                    return Pair("item.serialization", IdArgs(parts, 1));
                case "reload":
                case "restart":
                {
                    var args = new JObject();
                    if (parts.Count > 1) args["delayMs"] = int.Parse(parts[1]);
                    return Pair("runtime.restart", args);
                }
                case "call":
                {
                    if (parts.Count < 3) throw new ArgumentException("usage: call <id> <method> [json-arguments]  |  call --type <FullTypeName> <method> [json-arguments]");
                    var args = new JObject();
                    string method;
                    int argIndex;
                    if (parts[1] == "--type")
                    {
                        if (parts.Count < 4) throw new ArgumentException("usage: call --type <FullTypeName> <method> [json-arguments]");
                        args["type"] = parts[2];
                        method = parts[3];
                        argIndex = 4;
                    }
                    else
                    {
                        args["id"] = int.Parse(parts[1]);
                        method = parts[2];
                        argIndex = 3;
                    }
                    args["method"] = method;
                    if (parts.Count > argIndex)
                    {
                        var text = string.Join(" ", parts.GetRange(argIndex, parts.Count - argIndex));
                        args["arguments"] = JArray.Parse(text);
                    }
                    else args["arguments"] = new JArray();
                    return Pair("call", args);
                }
                default:
                {
                    if (verb.Contains("."))
                    {
                        var args = parts.Count > 1 ? JObject.Parse(string.Join(" ", parts.GetRange(1, parts.Count - 1))) : new JObject();
                        return Pair(verb, args);
                    }
                    throw new ArgumentException("Unknown console command '" + parts[0] + "'. Try help.");
                }
            }
        }

        private static Tuple<string, JObject> Pair(string command, JObject args = null) => Tuple.Create(command, args ?? new JObject());

        private static JObject IdArgs(List<string> parts, int index)
        {
            if (parts.Count <= index) throw new ArgumentException("This command needs a numeric item id. Run items first.");
            return new JObject { ["id"] = int.Parse(parts[index]) };
        }

        private static List<string> Split(string text)
        {
            var result = new List<string>();
            var current = new StringBuilder();
            char quote = '\0';
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    current.Append(c);
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') { quote = c; current.Append(c); continue; }
                if (c == '[' || c == '{') depth++;
                if (c == ']' || c == '}') depth = Math.Max(0, depth - 1);
                if (char.IsWhiteSpace(c) && depth == 0)
                {
                    if (current.Length > 0) { result.Add(current.ToString()); current.Length = 0; }
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) result.Add(current.ToString());
            return result;
        }
    }
}
