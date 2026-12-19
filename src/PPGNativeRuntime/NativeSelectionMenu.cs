namespace PPGNativeRuntime
{
    internal static class NativeSelectionMenu
    {
        internal static void RebuildAfterReload(ManagedMod mod)
        {
            LegacyRegistrationBridge.TryFlush();
            RuntimeLog.Write("selection menu regenerated for generation " + mod.Generation + " of " + mod.Manifest.Name + ".");
        }
    }
}
