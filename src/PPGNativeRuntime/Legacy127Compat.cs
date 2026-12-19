#if LEGACY127
using System;

namespace PPGNativeRuntime
{
    // 1.27 keeps the shared compiler facade and owned registration bridge, but
    // has no 1.28-only modern ModListUiBehaviour prefab adapter.
    internal static class NativeModsPanel
    {
        internal static ManagedMod LastSelected { get; private set; }
        internal static void RefreshAll() { }
        internal static void AttachToActivePage() { }
    }

}
#endif
