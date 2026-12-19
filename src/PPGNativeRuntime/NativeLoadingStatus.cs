using System;
using System.Reflection;
using UnityEngine;

namespace PPGNativeRuntime
{
    internal static class NativeLoadingStatus
    {
        private static BackgroundItemLoaderStatusBehaviour _instance;
        private static bool _reported;
        private static string _title = "Loading mod";
        private static string _state = string.Empty;
        private static Sprite _thumbnail;
        internal static bool Available => _instance != null;

        internal static void Show(ManagedMod mod, string state)
        {
            _title = "Loading mod";
            _state = state ?? string.Empty;
#if LEGACY127
            _thumbnail = null;
#else
            _thumbnail = NativeUiAdapter.Instance.ThumbnailFor(mod);
#endif
            if (!Resolve()) return;
            BackgroundItemLoaderStatusBehaviour.Show(_title, _thumbnail);
            BackgroundItemLoaderStatusBehaviour.SetDisplayState(_state);
        }

        internal static void Refresh()
        {
            if (_instance == null) return;
            BackgroundItemLoaderStatusBehaviour.Show(_title, _thumbnail);
            BackgroundItemLoaderStatusBehaviour.SetDisplayState(_state);
        }

        internal static void Hide()
        {
            if (_instance != null) BackgroundItemLoaderStatusBehaviour.Hide();
        }

        private static bool Resolve()
        {
            if (_instance != null) return true;
            foreach (var candidate in Resources.FindObjectsOfTypeAll<BackgroundItemLoaderStatusBehaviour>())
            {
                if (candidate == null || !candidate.gameObject.scene.IsValid()) continue;
                try { candidate.gameObject.SetActive(true); } catch { }
                _instance = BackgroundItemLoaderStatusBehaviour.Instance;
                if (_instance == null)
                {
                    typeof(BackgroundItemLoaderStatusBehaviour).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(candidate, null);
                    _instance = BackgroundItemLoaderStatusBehaviour.Instance;
                }
                if (_instance != null)
                {
                    if (!_reported)
                    {
                        _reported = true;
                        RuntimeLog.Write("using native background loading status widget: " + candidate.name);
                    }
                    return true;
                }
            }
            return false;
        }
    }
}
