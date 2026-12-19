using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PPGNativeRuntime
{
    internal static class RuntimeLog
    {
        private static readonly object Gate = new object();
        private static string _path;

        public static void Initialise(string runtimeDirectory)
        {
            var logs = Path.Combine(Path.GetFullPath(Path.Combine(runtimeDirectory, "..")), "logs");
            Directory.CreateDirectory(logs);
            _path = Path.Combine(logs, "runtime.log");
        }

        public static void Write(string message)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
            try { UnityEngine.Debug.Log("[PPGNativeRuntime] " + message); }
            catch { }
            if (_path == null) return;
            lock (Gate) File.AppendAllText(_path, line + Environment.NewLine);
        }

        internal static string[] ReadTail(int count)
        {
            if (_path == null || !File.Exists(_path)) return Array.Empty<string>();
            lock (Gate)
            {
                var lines = File.ReadAllLines(_path);
                return lines.Skip(Math.Max(0, lines.Length - count)).ToArray();
            }
        }
    }

    internal sealed class ModManifest
    {
        public string Name { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string ModVersion { get; set; }
        public string GameVersion { get; set; }
        public string EntryPoint { get; set; }
        public string[] Scripts { get; set; } = Array.Empty<string>();
        public string[] Tags { get; set; } = Array.Empty<string>();
        public bool Active { get; set; }
        public string ThumbnailPath { get; set; }
        public string CreatorUGCIdentity { get; set; }
        public string UGCIdentity { get; set; }
    }

    internal enum ModPhase
    {
        Disabled,
        Queued,
        Compiling,
        Loading,
        Loaded,
        Suspicious,
        Failed
    }

    internal sealed class ManagedMod
    {
        public bool IsDevelopment;
        public DirectoryInfo Directory;
        public ModManifest Manifest;
        public ModPhase Phase;
        public string Message = string.Empty;
        public UnityEngine.GameObject Instance;
        public System.Reflection.Assembly Assembly;
        public System.Type EntryType;
        public int Generation;
        public bool PendingReload;
        public bool MainExecuted;
        public bool OnLoadExecuted;
        public string ConsentMessage = string.Empty;
        public string ConsentFingerprint = string.Empty;
        public ModSchemaKind Schema;
        public string SchemaEvidence = string.Empty;
        public bool IsEnabled => Phase != ModPhase.Disabled;
        public bool SchemaSupported => Schema == ModSchemaKind.LegacyCSharp;
    }
}
