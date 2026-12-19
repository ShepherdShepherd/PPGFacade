using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace PPGNativeRuntime
{
    internal sealed class NativeUiAdapter : IModLoader
    {
        internal static readonly NativeUiAdapter Instance = new NativeUiAdapter();
        private readonly Dictionary<ManagedMod, Mod> _views = new Dictionary<ManagedMod, Mod>();
        private readonly Dictionary<Mod, ManagedMod> _owners = new Dictionary<Mod, ManagedMod>();
        private readonly Dictionary<ManagedMod, Sprite> _thumbnails = new Dictionary<ManagedMod, Sprite>();
        internal static Sprite DefaultThumbnail;

        private NativeUiAdapter() { }

        internal Mod ViewFor(ManagedMod mod)
        {
            if (_views.TryGetValue(mod, out var view)) return view;
            var info = new NativeModInfo(mod);
            view = new Mod(info, this, null, new FileInfo(Path.Combine(mod.Directory.FullName, "mod.json")));
            _views[mod] = view;
            _owners[view] = mod;
            return view;
        }

        internal IModInfo InfoFor(ManagedMod mod) => ViewFor(mod).Info;

        public IEnumerable<Mod> GetMods() => ModRuntime.Snapshot.Select(ViewFor).ToArray();

        public bool IsEnabled(Mod mod) => _owners.TryGetValue(mod, out var entry) && entry.Manifest.Active && entry.Phase == ModPhase.Loaded;

        public void Enable(Mod mod)
        {
            if (_owners.TryGetValue(mod, out var entry)) ModRuntime.RequestEnable(entry);
        }

        public void Disable(Mod mod)
        {
            if (_owners.TryGetValue(mod, out var entry)) ModRuntime.RequestDisable(entry);
        }

        public void Reload(Mod mod)
        {
            if (_owners.TryGetValue(mod, out var entry)) ModRuntime.RequestReload(entry);
        }

        public void Unload(Mod mod)
        {
            if (_owners.TryGetValue(mod, out var entry)) ModRuntime.RequestDisable(entry);
        }

        public bool HasModWithId(string id)
        {
            foreach (var entry in ModRuntime.Snapshot)
            {
                if (string.Equals(entry.Directory.Name, id, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public bool TryGetModById(string id, out Mod mod)
        {
            foreach (var entry in ModRuntime.Snapshot)
            {
                if (string.Equals(entry.Directory.Name, id, StringComparison.OrdinalIgnoreCase))
                {
                    mod = ViewFor(entry);
                    return true;
                }
            }
            mod = null;
            return false;
        }

        public Task<bool> TryLoadAsync(IModSource source, DirectoryInfo directory) => Task.FromResult(false);

        public Sprite GetThumbnail(Mod mod)
        {
            if (!_owners.TryGetValue(mod, out var entry)) return DefaultThumbnail;
            if (_thumbnails.TryGetValue(entry, out var cached)) return cached ?? DefaultThumbnail;
            Sprite thumbnail = null;
            try
            {
                var relative = entry.Manifest.ThumbnailPath;
                if (!string.IsNullOrWhiteSpace(relative))
                {
                    var path = Path.GetFullPath(Path.Combine(entry.Directory.FullName, relative));
                    if (File.Exists(path))
                    {
                        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                        if (texture.LoadImage(File.ReadAllBytes(path)))
                        {
                            texture.name = "PPGThumbnail:" + entry.Manifest.Name;
                            thumbnail = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
                        }
                        else
                        {
                            UnityEngine.Object.Destroy(texture);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("thumbnail failed " + entry.Manifest.Name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
            _thumbnails[entry] = thumbnail;
            return thumbnail ?? DefaultThumbnail;
        }

        internal Sprite ThumbnailFor(ManagedMod mod) => GetThumbnail(ViewFor(mod));

        public void OnLoadMap(Map map) { }

        public void OnUpdate() { }

        public void Dispose() { }

        public void OnCreateModEntryUi(Mod mod, ModEntryUiBehaviour component)
        {
        }

        private sealed class NativeModInfo : IModInfo
        {
            private readonly ManagedMod _mod;

            internal NativeModInfo(ManagedMod mod) { _mod = mod; }

            public string Name => _mod.Manifest.Name;
            public string Identifier => _mod.Directory.Name;
            public string[] Authors => string.IsNullOrWhiteSpace(_mod.Manifest.Author) ? Array.Empty<string>() : new[] { _mod.Manifest.Author };
            public string Summary => _mod.Manifest.Description ?? string.Empty;
            public string Version => _mod.Manifest.ModVersion ?? string.Empty;
            public string GameVersion => _mod.Manifest.GameVersion ?? string.Empty;
            public string[] Tags => _mod.Manifest.Tags ?? Array.Empty<string>();
            public string[] Dependencies => Array.Empty<string>();
            public string[] LoadBefore => Array.Empty<string>();
            public string[] LoadAfter => Array.Empty<string>();
        }
    }
}
