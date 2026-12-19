using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace PPGNativeRuntime
{
    /// <summary>Polls only development mods and requests a debounced rebuild after source changes.</summary>
    internal sealed class DevModWatcher
    {
        private const float PollIntervalSeconds = 0.25f;
        private const float SettleSeconds = 0.65f;
        private static readonly string[] IgnoredDirectories = { "bin", "obj", ".git", ".vs" };

        private sealed class Entry
        {
            public string TriggeredSignature;
            public string PendingSignature;
            public float PendingSince;
        }

        private readonly string _directory;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private float _nextPoll;
        private bool _loggedFirstPoll;

        internal DevModWatcher(string directory, IEnumerable<ManagedMod> initialMods)
        {
            _directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(_directory);
            foreach (var mod in initialMods)
                _entries[Normalize(mod.Directory.FullName)] = new Entry { TriggeredSignature = Signature(mod.Directory.FullName) };
            RuntimeLog.Write("dev watcher active for " + _directory + " (" + _entries.Count + " mod(s))");
        }

        internal void Poll()
        {
            var now = Time.realtimeSinceStartup;
            if (now < _nextPoll) return;
            _nextPoll = now + PollIntervalSeconds;
            if (!_loggedFirstPoll)
            {
                _loggedFirstPoll = true;
                RuntimeLog.Write("dev watcher first poll at " + now + " for " + _entries.Count + " tracked mod(s)");
            }
            try
            {
                Directory.CreateDirectory(_directory);
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var directory in Directory.GetDirectories(_directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (!File.Exists(Path.Combine(directory, "mod.json"))) continue;
                    var key = Normalize(directory);
                    present.Add(key);
                    var signature = Signature(directory);
                    if (signature.Length == 0) continue;
                    if (!_entries.TryGetValue(key, out var entry))
                    {
                        _entries[key] = new Entry { TriggeredSignature = signature };
                        var discovered = ModRuntime.DiscoverDevelopmentMod(key);
                        if (discovered != null)
                        {
                            RuntimeLog.Write("dev watcher discovered " + discovered.Manifest.Name);
                            ModRuntime.QueueDevelopmentMod(discovered);
                        }
                        continue;
                    }
                    if (signature == entry.TriggeredSignature)
                    {
                        entry.PendingSignature = null;
                        continue;
                    }
                    if (signature != entry.PendingSignature)
                    {
                        entry.PendingSignature = signature;
                        entry.PendingSince = now;
                        RuntimeLog.Write("dev watcher saw source change for " + Path.GetFileName(directory));
                        continue;
                    }
                    if (now - entry.PendingSince < SettleSeconds) continue;
                    if (ModRuntime.RequestDevelopmentReload(key)) entry.TriggeredSignature = signature;
                    entry.PendingSignature = null;
                }
                foreach (var path in _entries.Keys.Where(path => !present.Contains(path)).ToArray())
                {
                    _entries.Remove(path);
                    ModRuntime.RemoveDevelopmentMod(path);
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("dev watcher poll failed: " + ex.Message);
            }
        }

        internal void MarkSelfWrite(string directory)
        {
            if (_entries.TryGetValue(Normalize(directory), out var entry))
            {
                entry.TriggeredSignature = Signature(directory);
                entry.PendingSignature = null;
            }
        }

        private static string Signature(string directory)
        {
            try
            {
                var root = Path.GetFullPath(directory);
                var builder = new StringBuilder();
                foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(IsWatchedFile)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    var info = new FileInfo(path);
                    builder.Append(path.Substring(root.Length + 1)).Append('|')
                        .Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                }
                return builder.ToString();
            }
            catch (Exception ex)
            {
                if (!_signatureFailureLogged)
                {
                    _signatureFailureLogged = true;
                    RuntimeLog.Write("dev watcher signature unavailable: " + ex);
                }
                return string.Empty;
            }
        }

        private static bool _signatureFailureLogged;

        private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(new[] { '\\', '/' });

        private static bool IsWatchedFile(string path)
        {
            var relative = path.Replace('\\', '/');
            var parts = relative.Split(new[] { '/' }, StringSplitOptions.None);
            for (var i = 0; i < parts.Length - 1; i++)
                if (IgnoredDirectories.Contains(parts[i], StringComparer.OrdinalIgnoreCase)) return false;
            return string.Equals(Path.GetFileName(path), "mod.json", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        }
    }
}
