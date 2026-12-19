using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace PPGNativeRuntime
{
    internal sealed class CompilationCache
    {
        private sealed class Record
        {
            public string Fingerprint;
            public string DllPath;
            public string DllHash;
            public string AdapterSha256;
        }

        private readonly string _gameRoot;
        private readonly string _cacheDirectory;

        internal CompilationCache(string gameRoot)
        {
            _gameRoot = gameRoot;
            _cacheDirectory = Path.Combine(Path.GetDirectoryName(typeof(CompilationCache).Assembly.Location), "..", "cache");
        }

        internal string Fingerprint(ManagedMod mod)
        {
            using (var sha = SHA256.Create())
            {
                var compileInputs = string.Join("\n", new[]
                {
                    "cache-v4-symbol-facade",
                    mod.Manifest.Name ?? string.Empty,
                    mod.Manifest.Author ?? string.Empty,
                    mod.Manifest.EntryPoint ?? string.Empty,
                    mod.Manifest.CreatorUGCIdentity ?? string.Empty,
                    string.Join("|", mod.Manifest.Scripts ?? Array.Empty<string>())
                });
                Add(sha, "compile-inputs", Encoding.UTF8.GetBytes(compileInputs));
                Add(sha, "game-build", Encoding.UTF8.GetBytes(GameBuildProfile.Id));
                var settings = Path.Combine(_gameRoot, "ppgModCompiler", "runtime.json");
                Add(sha, "settings", File.Exists(settings) ? File.ReadAllBytes(settings) : Array.Empty<byte>());
                foreach (var component in new[] { "PPGModCompiler.dll", "PPGModCompiler.exe", "worker\\PPGCompilerWorker.exe", "worker\\PPGCompilerWorker.dll", "runtime\\PPGNativeRuntime.dll" })
                {
                    var path = Path.Combine(_gameRoot, "ppgModCompiler", component);
                    Add(sha, component, File.Exists(path) ? Sha256(path) : Array.Empty<byte>());
                }
                var root = Path.GetFullPath(mod.Directory.FullName).TrimEnd(new[] { '\\' });
                var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path.Substring(root.Length + 1), StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    Add(sha, file.Substring(root.Length + 1), File.ReadAllBytes(file));
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }

        internal bool TryUse(ManagedMod mod, string fingerprint, out string dllPath, out string adapterSha256)
        {
            dllPath = null;
            adapterSha256 = null;
            try
            {
                var record = JsonConvert.DeserializeObject<Record>(File.ReadAllText(RecordPath(mod)));
                if (record == null || record.Fingerprint != fingerprint || !File.Exists(record.DllPath) ||
                    !IsSha256(record.AdapterSha256)) return false;
                var info = new FileInfo(record.DllPath);
                using (var sha = SHA256.Create())
                {
                    if (info.Length == 0 || Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(record.DllPath))) != record.DllHash) return false;
                }
                dllPath = record.DllPath;
                adapterSha256 = record.AdapterSha256;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal void Store(ManagedMod mod, string fingerprint, string dllPath, string adapterSha256)
        {
            try
            {
                if (!IsSha256(adapterSha256)) throw new InvalidDataException("Compiler adapter identity is missing or invalid.");
                Directory.CreateDirectory(_cacheDirectory);
                string dllHash;
                using (var sha = SHA256.Create()) dllHash = Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(dllPath)));
                var record = new Record
                {
                    Fingerprint = fingerprint,
                    DllPath = Path.GetFullPath(dllPath),
                    DllHash = dllHash,
                    AdapterSha256 = adapterSha256
                };
                File.WriteAllText(RecordPath(mod), JsonConvert.SerializeObject(record));
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("cache write failed " + mod.Manifest.Name + ": " + ex.Message);
            }
        }

        private string RecordPath(ManagedMod mod)
        {
            using (var sha = SHA256.Create())
            {
                var name = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(mod.Directory.FullName.ToUpperInvariant()))).Replace('/', '_').Replace('+', '-').TrimEnd(new[] { '=' });
                return Path.Combine(_cacheDirectory, name + ".json");
            }
        }

        private static bool IsSha256(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
            foreach (var c in value)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        private static void Add(HashAlgorithm sha, string name, byte[] data)
        {
            var tag = Encoding.UTF8.GetBytes(name + "\0" + data.Length + "\0");
            sha.TransformBlock(tag, 0, tag.Length, null, 0);
            if (data.Length > 0) sha.TransformBlock(data, 0, data.Length, null, 0);
        }

        private static byte[] Sha256(string path)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(File.ReadAllBytes(path));
        }
    }
}
