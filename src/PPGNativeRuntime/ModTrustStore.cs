using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace PPGNativeRuntime
{
    internal sealed class ModTrustRecord
    {
        public string Directory { get; set; }
        public string Name { get; set; }
        public string Fingerprint { get; set; }
        public string TrustedUtc { get; set; }
        public string Warning { get; set; }
    }

    /// <summary>Persists explicit Trust decisions bound to exact compilable mod content.</summary>
    internal sealed class ModTrustStore
    {
        private static readonly Lazy<string> ToolchainIdentity = new Lazy<string>(ComputeToolchainIdentity);
        private sealed class Document
        {
            public int Version { get; set; } = 1;
            public List<ModTrustRecord> Entries { get; set; } = new List<ModTrustRecord>();
        }

        private readonly string _path;
        private List<ModTrustRecord> _entries = new List<ModTrustRecord>();

        internal ModTrustStore(string path)
        {
            _path = path;
            Load();
        }

        internal static string Fingerprint(ManagedMod mod)
        {
            var root = Path.GetFullPath(mod.Directory.FullName).TrimEnd(new[] { '\\', '/' });
            using (var sha = SHA256.Create())
            {
                var identity = string.Join("\n", new[]
                {
                    "mod-trust-v2", mod.Directory.Name, mod.Manifest.Name ?? string.Empty,
                    mod.Manifest.Author ?? string.Empty, mod.Manifest.EntryPoint ?? string.Empty,
                    string.Join("|", mod.Manifest.Scripts ?? Array.Empty<string>())
                });
                Add(sha, "identity", Encoding.UTF8.GetBytes(identity));
                Add(sha, "toolchain", Encoding.UTF8.GetBytes(ToolchainIdentity.Value));
                var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path.Substring(root.Length + 1), StringComparer.OrdinalIgnoreCase);
                foreach (var file in files) Add(sha, file.Substring(root.Length + 1), File.ReadAllBytes(file));
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }

        private static void Add(HashAlgorithm sha, string name, byte[] bytes)
        {
            var tag = Encoding.UTF8.GetBytes(name + "\0" + bytes.Length + "\0");
            sha.TransformBlock(tag, 0, tag.Length, null, 0);
            if (bytes.Length > 0) sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }

        private static string ComputeToolchainIdentity()
        {
            using var sha = SHA256.Create();
            var root = Path.Combine(ModRuntime.GameRoot, "ppgModCompiler");
            foreach (var relative in new[]
            {
                "PPGModCompiler.dll", "PPGModCompiler.exe", "worker/PPGCompilerWorker.dll", "worker/PPGCompilerWorker.exe",
                "runtime/PPGNativeRuntime.dll"
            })
            {
                var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Add(sha, relative, File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>());
            }
            var targetApi = Path.Combine(ModRuntime.GameRoot, "People Playground_Data", "Managed", "Assembly-CSharp.dll");
            Add(sha, "target-api", File.Exists(targetApi) ? File.ReadAllBytes(targetApi) : Array.Empty<byte>());
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToBase64String(sha.Hash);
        }

        internal bool IsTrusted(string directory, string fingerprint) =>
            _entries.Any(entry => string.Equals(entry.Directory, directory, StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal));

        internal ModTrustRecord Remember(ManagedMod mod, string fingerprint, string warning)
        {
            var directory = mod.Directory.Name;
            _entries.RemoveAll(entry => string.Equals(entry.Directory, directory, StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal));
            var record = new ModTrustRecord
            {
                Directory = directory,
                Name = mod.Manifest.Name,
                Fingerprint = fingerprint,
                TrustedUtc = DateTime.UtcNow.ToString("o"),
                Warning = warning ?? string.Empty
            };
            _entries.Add(record);
            Save();
            return record;
        }

        internal bool Forget(ManagedMod mod)
        {
            var removed = _entries.RemoveAll(entry => string.Equals(entry.Directory, mod.Directory.Name, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) Save();
            return removed;
        }

        internal IReadOnlyList<ModTrustRecord> Snapshot => _entries.Select(entry => new ModTrustRecord
        {
            Directory = entry.Directory, Name = entry.Name, Fingerprint = entry.Fingerprint,
            TrustedUtc = entry.TrustedUtc, Warning = entry.Warning
        }).ToArray();

        internal string PathForLog => _path;

        private void Load()
        {
            if (!File.Exists(_path)) return;
            try
            {
                var document = JsonConvert.DeserializeObject<Document>(File.ReadAllText(_path));
                if (document?.Entries != null) _entries = document.Entries.Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Directory) && !string.IsNullOrWhiteSpace(entry.Fingerprint)).ToList();
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("trust store could not be read; starting with no remembered decisions: " + ex.Message);
                _entries = new List<ModTrustRecord>();
            }
        }

        private void Save()
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(new Document { Version = 1, Entries = _entries }, Formatting.Indented));
            File.Copy(temp, _path, true);
            File.Delete(temp);
        }
    }
}
