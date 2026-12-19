using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PPGNativeRuntime
{
    internal static class GameBuildProfile
    {
        private static readonly Lazy<string> Cached = new Lazy<string>(Compute);

        internal static string Id => Cached.Value;

        private static string Compute()
        {
            using var sha = SHA256.Create();
            Add(sha, "executable", Path.Combine(ModRuntime.GameRoot, "People Playground.exe"));
            var managed = Path.Combine(ModRuntime.GameRoot, "People Playground_Data", "Managed");
            foreach (var name in CompilerClient.ReferenceNames.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                Add(sha, "reference:" + name.ToLowerInvariant(), Path.Combine(managed, name));
            }
            foreach (var name in new[] { "UnityEngine.AssetBundleModule.dll", "UnityEngine.JsonSerializeModule.dll", "Unity.Postprocessing.Runtime.dll", "Ceras.dll" })
            {
                var path = Path.Combine(managed, name);
                if (File.Exists(path)) Add(sha, "optional-reference:" + name.ToLowerInvariant(), path);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToBase64String(sha.Hash);
        }

        private static void Add(HashAlgorithm sha, string name, string path)
        {
            var tag = Encoding.UTF8.GetBytes(name + "\0");
            sha.TransformBlock(tag, 0, tag.Length, null, 0);
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                var stamp = Encoding.UTF8.GetBytes(info.Length + "\0" + info.LastWriteTimeUtc.Ticks + "\0");
                sha.TransformBlock(stamp, 0, stamp.Length, null, 0);
                using var stream = File.OpenRead(path);
                var buffer = new byte[1024 * 128];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) sha.TransformBlock(buffer, 0, read, null, 0);
            }
            else
            {
                var missing = Encoding.UTF8.GetBytes("missing");
                sha.TransformBlock(missing, 0, missing.Length, null, 0);
            }
            var separator = Encoding.UTF8.GetBytes("\0");
            sha.TransformBlock(separator, 0, separator.Length, null, 0);
        }
    }
}
