using System.Text;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

/// <summary>
/// Generates the managed API surface that is compiled into every mod.
/// The source defines a new global ModAPI, which shadows the game's metadata type,
/// and forwards through an extern alias to the original implementation.
/// NativeAccess is the only generated code allowed to use reflection.
/// </summary>
internal static class SafeApiSource
{
    public const string Marker = "<ppg-native-api>";
    public const string ProviderMarkerPrefix = "<ppg-provider:";

    public static string Build(bool includeModificationCompat = false) =>
        Template.Replace("@@MODIFICATION_COMPAT@@", includeModificationCompat
            ? "public class Modification : SpawnableModification { }\n"
            : string.Empty);

    /// <summary>Only the helper providers requested by the demand matcher, never a shadow ModAPI.</summary>
    public static string BuildSupport(bool includeLegacyLoader, bool legacyModificationType)
    {
        var source = Template;
        var modApiStart = source.IndexOf("public static class ModAPI", StringComparison.Ordinal);
        var bridgeStart = source.IndexOf("public static class LegacyBackgroundItemLoaderCompat", modApiStart, StringComparison.Ordinal);
        var placeholder = source.IndexOf("@@MODIFICATION_COMPAT@@", bridgeStart, StringComparison.Ordinal);
        if (modApiStart < 0 || bridgeStart < 0 || placeholder < 0) throw new InvalidOperationException("Native API template sections changed.");
        var bridge = source.Substring(bridgeStart, placeholder - bridgeStart);
        source = source.Remove(modApiStart, bridgeStart - modApiStart);
        if (!includeLegacyLoader) source = source.Replace(bridge, string.Empty);
        if (legacyModificationType) source = source.Replace("SpawnableModification", "Modification");
        return source.Replace("@@MODIFICATION_COMPAT@@", string.Empty);
    }

    private const string Template = """
extern alias PPGOriginal;

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

/// <summary>
/// Compiler-owned override of the game's static ModAPI surface.
/// The name intentionally shadows Assembly-CSharp::ModAPI at compile time.
/// </summary>
public static class ModAPI
{
    public const float PixelSize = 0.02857143f;
    public static ModMetaData Metadata { get { return PPGOriginal::ModAPI.Metadata; } }
    public static ModDebugDrawer Draw { get { return PPGOriginal::ModAPI.Draw; } }

    public static SpawnableAsset FindSpawnable(string name) { return PPGOriginal::ModAPI.FindSpawnable(name); }
    public static Category FindCategory(string name) { return PPGOriginal::ModAPI.FindCategory(name); }
    public static Sprite LoadSprite(string path, float scale = 1f, bool pixelated = true) { return PPGOriginal::ModAPI.LoadSprite(path, scale, pixelated); }
    public static Texture2D LoadTexture(string path, bool pixelated = true) { return PPGOriginal::ModAPI.LoadTexture(path, pixelated); }
    public static AudioClip LoadSound(string path) { return PPGOriginal::ModAPI.LoadSound(path); }
    public static Cartridge FindCartridge(string name) { return PPGOriginal::ModAPI.FindCartridge(name); }
    public static PhysicalProperties FindPhysicalProperties(string name) { return PPGOriginal::ModAPI.FindPhysicalProperties(name); }
    public static Material FindMaterial(string name) { return PPGOriginal::ModAPI.FindMaterial(name); }
    public static GameObject CreateParticleEffect(string name, Vector2 position) { return PPGOriginal::ModAPI.CreateParticleEffect(name, position); }
    public static void Register(SpawnableModification spawnableModification) { global::PPGNativeRuntime.CompatRuntimeApi.RegisterModification(spawnableModification); }
    public static void Register<T>() where T : MonoBehaviour { global::PPGNativeRuntime.CompatRuntimeApi.RegisterBackground(typeof(T)); }
    public static void RegisterTool<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour { global::PPGNativeRuntime.CompatRuntimeApi.RegisterTool<T>(name, description, icon, parent); }
    public static void RegisterPower<T>(string name, string description, Sprite icon, string parent = "") where T : ToolBehaviour { global::PPGNativeRuntime.CompatRuntimeApi.RegisterPower<T>(name, description, icon, parent); }
    public static void RegisterInput(string name, string uniqueId, KeyCode defaultKey) { PPGOriginal::ModAPI.RegisterInput(name, uniqueId, defaultKey); }
    public static void RegisterCategory(string name, string description, Sprite icon) { PPGOriginal::ModAPI.RegisterCategory(name, description, icon); }
    public static void Notify(object message) { PPGOriginal::ModAPI.Notify(message); }
    public static GameObject CreatePhysicalObject(string name, Sprite sprite) { return PPGOriginal::ModAPI.CreatePhysicalObject(name, sprite); }
    public static LightSprite CreateLight(Transform parent, Color color, float radius = 5f, float brightness = 1.5f) { return PPGOriginal::ModAPI.CreateLight(parent, color, radius, brightness); }
    public static void KeepExtraObjects() { PPGOriginal::ModAPI.KeepExtraObjects(); }
    public static void RegisterLiquid(string id, Liquid liquidInstance) { global::PPGNativeRuntime.CompatRuntimeApi.RegisterLiquid(id, liquidInstance); }
    public static T DeserialiseJSON<T>(in string path) { return PPGOriginal::ModAPI.DeserialiseJSON<T>(in path); }
    public static void SerialiseJSON(in object value, in string path) { PPGOriginal::ModAPI.SerialiseJSON(in value, in path); }
    public static void DeleteJSON(in string path) { PPGOriginal::ModAPI.DeleteJSON(in path); }

    public static event EventHandler<WireBehaviour> OnWireCreated { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnWireCreated", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnWireCreated", value); } }
    public static event EventHandler<PinBehaviour> OnPinCreated { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnPinCreated", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnPinCreated", value); } }
    public static event EventHandler<LinkDeviceBehaviour> OnLinkCreated { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnLinkCreated", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnLinkCreated", value); } }
    public static event EventHandler<WireBehaviour> OnWireDestroyed { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnWireDestroyed", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnWireDestroyed", value); } }
    public static event EventHandler<PinBehaviour> OnPinDestroyed { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnPinDestroyed", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnPinDestroyed", value); } }
    public static event EventHandler<LinkDeviceBehaviour> OnLinkDestroyed { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnLinkDestroyed", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnLinkDestroyed", value); } }
    public static event EventHandler<UserSpawnEventArgs> OnItemSpawned { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnItemSpawned", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnItemSpawned", value); } }
    public static event EventHandler<UserSpawnEventArgs> OnBeforeItemSpawned { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnBeforeItemSpawned", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnBeforeItemSpawned", value); } }
    public static event EventHandler<UserSpawnEventArgs> OnItemRemoved { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnItemRemoved", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnItemRemoved", value); } }
    public static event EventHandler<PhysicalBehaviour> OnItemSelected { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnItemSelected", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnItemSelected", value); } }
    public static event EventHandler<PhysicalBehaviour> OnItemDeselected { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnItemDeselected", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnItemDeselected", value); } }
    public static event EventHandler<PhysicalBehaviour> OnItemActivated { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnItemActivated", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnItemActivated", value); } }
    public static event EventHandler<FirearmBehaviour> OnGunShot { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnGunShot", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnGunShot", value); } }
    public static event EventHandler<PersonBehaviour> OnDeath { add { global::PPGNativeRuntime.CompatRuntimeApi.SubscribeEvent("OnDeath", value); } remove { global::PPGNativeRuntime.CompatRuntimeApi.UnsubscribeEvent("OnDeath", value); } }
}

public static class LegacyBackgroundItemLoaderCompat
{
    public static System.Threading.Tasks.Task<(ModCompilationResult result, ModScript script)> CompileMod(this BackgroundItemLoader loader, ModMetaData mod)
    {
        return global::PPGNativeRuntime.CompatRuntimeApi.CompileMod(loader, mod);
    }

    public static void ProcessModCompilationResult(this BackgroundItemLoader loader, (ModCompilationResult result, ModScript script) tuple, ModMetaData mod)
    {
        global::PPGNativeRuntime.CompatRuntimeApi.ProcessModCompilationResult(loader, tuple, mod);
    }
}

@@MODIFICATION_COMPAT@@
namespace PPGModCompiler.Api
{
    /// <summary>
    /// Typed access to private fields and non-virtual methods declared by the
    /// game's own assembly. Forbidden members are rejected, as are members whose
    /// types belong to IO, reflection, networking, diagnostics or interop.
    /// </summary>
    public static class NativeAccess
    {
        private static readonly Assembly GameAssembly = typeof(PPGOriginal::ModAPI).Assembly;
        private static readonly string[] ForbiddenTypePrefixes = new string[]
        {
            "System.IO", "System.Reflection", "System.Runtime.InteropServices", "System.Net",
            "System.Diagnostics", "System.Security", "System.Runtime.Serialization", "System.Xml",
            "Microsoft.Win32", "Steamworks", "Facepunch"
        };
        private static readonly string[] ForbiddenNames = new string[]
        {
            "ModLoader", "IModLoader", "EmptyModLoader", "ModLoaderRegistry", "ModdingApi", "LuaMod",
            "ModSteamSource", "ModFolderSource", "ModificationManager", "ModExtraMetadataLoader", "ModWorkshop"
        };

        public static object GetField(object instance, string fieldName)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            FieldInfo field = FindInstanceField(instance.GetType(), fieldName);
            return field.GetValue(instance);
        }

        public static T GetField<T>(object instance, string fieldName)
        {
            object value = GetField(instance, fieldName);
            return value == null ? default(T) : (T)value;
        }

        public static void SetField(object instance, string fieldName, object value)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            if (instance.GetType().IsValueType) throw new InvalidOperationException("SetField cannot mutate a boxed value type.");
            FieldInfo field = FindInstanceField(instance.GetType(), fieldName);
            ValidateValue(field, value);
            field.SetValue(instance, value);
        }

        public static void SetField<T>(object instance, string fieldName, T value)
        {
            SetField(instance, fieldName, (object)value);
        }

        public static object GetStaticField(Type gameType, string fieldName)
        {
            FieldInfo field = FindStaticField(gameType, fieldName);
            return field.GetValue(null);
        }

        public static T GetStaticField<T>(Type gameType, string fieldName)
        {
            object value = GetStaticField(gameType, fieldName);
            return value == null ? default(T) : (T)value;
        }

        public static void SetStaticField(Type gameType, string fieldName, object value)
        {
            FieldInfo field = FindStaticField(gameType, fieldName);
            ValidateValue(field, value);
            field.SetValue(null, value);
        }

        public static void SetStaticField<T>(Type gameType, string fieldName, T value)
        {
            SetStaticField(gameType, fieldName, (object)value);
        }

        public static void Call(object instance, string methodName, params object[] arguments)
        {
            InvokeMethod(FindInstanceMethod(instance, methodName, arguments), instance, arguments);
        }

        public static T Call<T>(object instance, string methodName, params object[] arguments)
        {
            object value = InvokeMethod(FindInstanceMethod(instance, methodName, arguments), instance, arguments);
            return value == null ? default(T) : (T)value;
        }

        public static void CallStatic(Type gameType, string methodName, params object[] arguments)
        {
            InvokeMethod(FindStaticMethod(gameType, methodName, arguments), null, arguments);
        }

        public static T CallStatic<T>(Type gameType, string methodName, params object[] arguments)
        {
            object value = InvokeMethod(FindStaticMethod(gameType, methodName, arguments), null, arguments);
            return value == null ? default(T) : (T)value;
        }

        private static FieldInfo FindInstanceField(Type type, string fieldName)
        {
            EnsureGameType(type);
            ValidateMemberName(fieldName);
            Type current = type;
            while (current != null && current != typeof(object))
            {
                EnsureGameType(current);
                FieldInfo field = current.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null) { ValidateField(field); return field; }
                current = current.BaseType;
            }
            throw new MissingFieldException(type.FullName, fieldName);
        }

        private static FieldInfo FindStaticField(Type type, string fieldName)
        {
            EnsureGameType(type);
            ValidateMemberName(fieldName);
            Type current = type;
            while (current != null && current != typeof(object))
            {
                EnsureGameType(current);
                FieldInfo field = current.GetField(fieldName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null) { ValidateField(field); return field; }
                current = current.BaseType;
            }
            throw new MissingFieldException(type.FullName, fieldName);
        }

        private static void ValidateField(FieldInfo field)
        {
            if (!field.IsPrivate) throw new InvalidOperationException("NativeAccess only exposes private fields: " + field.DeclaringType.FullName + "." + field.Name);
            EnsureGameType(field.DeclaringType);
            ValidateMemberName(field.Name);
            ValidateMemberType(field.FieldType);
        }

        private static void ValidateValue(FieldInfo field, object value)
        {
            if (value == null)
            {
                if (field.FieldType.IsValueType) throw new ArgumentException("A null value cannot be assigned to a value-type field.", "value");
                return;
            }
            if (!field.FieldType.IsInstanceOfType(value)) throw new ArgumentException("The value is not assignable to " + field.FieldType.FullName + ".", "value");
        }

        private static MethodInfo FindInstanceMethod(object instance, string methodName, object[] arguments)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            return LocateMethod(instance.GetType(), methodName, arguments, BindingFlags.Instance);
        }

        private static MethodInfo FindStaticMethod(Type gameType, string methodName, object[] arguments)
        {
            return LocateMethod(gameType, methodName, arguments, BindingFlags.Static);
        }

        private static MethodInfo LocateMethod(Type type, string methodName, object[] arguments, BindingFlags scope)
        {
            EnsureGameType(type);
            ValidateMemberName(methodName);
            object[] actual = arguments ?? new object[0];
            Type current = type;
            while (current != null && current != typeof(object))
            {
                EnsureGameType(current);
                foreach (MethodInfo method in current.GetMethods(scope | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.Name != methodName || !method.IsPrivate || method.ContainsGenericParameters) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != actual.Length) continue;
                    bool match = true;
                    for (int i = 0; i < parameters.Length; i++)
                    {
                        object value = actual[i];
                        if (value == null)
                        {
                            if (parameters[i].ParameterType.IsValueType) { match = false; break; }
                        }
                        else if (!parameters[i].ParameterType.IsInstanceOfType(value)) { match = false; break; }
                    }
                    if (!match) continue;
                    ValidateMethod(method);
                    return method;
                }
                current = current.BaseType;
            }
            throw new MissingMethodException(type.FullName, methodName);
        }

        private static void ValidateMethod(MethodInfo method)
        {
            if (!method.IsPrivate) throw new InvalidOperationException("NativeAccess only exposes private methods: " + method.DeclaringType.FullName + "." + method.Name);
            EnsureGameType(method.DeclaringType);
            ValidateMemberName(method.Name);
            ValidateMemberType(method.ReturnType);
            foreach (ParameterInfo parameter in method.GetParameters()) ValidateMemberType(parameter.ParameterType);
        }

        private static object InvokeMethod(MethodInfo method, object instance, object[] arguments)
        {
            return method.Invoke(instance, arguments ?? new object[0]);
        }

        private static void ValidateMemberType(Type type)
        {
            if (type == null || type.FullName == null) throw new InvalidOperationException("Unsupported member type.");
            if (type.IsByRef) type = type.GetElementType();
            string fullName = type.FullName;
            if (IsForbiddenName(fullName)) throw new InvalidOperationException("Access to this member type is forbidden: " + fullName);
            for (int i = 0; i < ForbiddenTypePrefixes.Length; i++)
            {
                string prefix = ForbiddenTypePrefixes[i];
                if (fullName.Equals(prefix, StringComparison.Ordinal) || fullName.StartsWith(prefix + ".", StringComparison.Ordinal)) throw new InvalidOperationException("Access to this member type is forbidden: " + fullName);
            }
            if (type.IsArray) ValidateMemberType(type.GetElementType());
        }

        private static void EnsureGameType(Type type)
        {
            if (type == null) throw new ArgumentNullException("type");
            if (type.FullName == null || IsForbiddenName(type.FullName) || type.Assembly != GameAssembly)
            {
                throw new InvalidOperationException("NativeAccess only accepts game classes from Assembly-CSharp (Steam and loader types are forbidden): " + (type.FullName ?? "<unknown>"));
            }
        }

        private static bool IsForbiddenName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string shortName = name.Substring(name.LastIndexOfAny(new char[] { '.', '+' }) + 1);
            if (shortName.StartsWith("Steam", StringComparison.Ordinal) && !shortName.StartsWith("SteamEngine", StringComparison.Ordinal)) return true;
            for (int i = 0; i < ForbiddenNames.Length; i++) if (name.IndexOf(ForbiddenNames[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("steamengine", StringComparison.OrdinalIgnoreCase) < 0) return true;
            return name.StartsWith("Modding.", StringComparison.Ordinal) || name.StartsWith("LegacyMods.", StringComparison.Ordinal);
        }

        private static void ValidateMemberName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) throw new ArgumentException("Invalid member name.", "name");
        }
    }

    /// <summary>Old CatalogBehaviour.PerformMod entry point, mapped to the current catalog.</summary>
    public static class ModdingCompat
    {
        public static void PerformMod(SpawnableAsset asset, GameObject instance) => PerformAfterSpawn(asset, instance);
        public static void PerformMod(string assetName, GameObject instance) => PerformAfterSpawn(assetName, instance);
        public static void PerformBeforeSpawn(string assetName, GameObject instance)
        {
            var asset = ModAPI.FindSpawnable(assetName);
            if (asset != null) PerformBeforeSpawn(asset, instance);
        }
        public static void PerformAfterSpawn(string assetName, GameObject instance)
        {
            var asset = ModAPI.FindSpawnable(assetName);
            if (asset != null) PerformAfterSpawn(asset, instance);
        }
        public static void PerformBeforeSpawn(SpawnableAsset asset, GameObject instance) => InvokeSpawnMap("beforeSpawnByAsset", asset, instance);
        public static void PerformAfterSpawn(SpawnableAsset asset, GameObject instance) => InvokeSpawnMap("afterSpawnByAsset", asset, instance);
        private static void InvokeSpawnMap(string fieldName, SpawnableAsset asset, GameObject instance)
        {
            if (asset == null || instance == null) return;
            try
            {
                var catalog = typeof(PPGOriginal::ModAPI).Assembly.GetType("CatalogBehaviour", true);
                var mainField = catalog.GetField("Main", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                var main = mainField != null ? mainField.GetValue(null) : catalog.GetProperty("Main", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                if (main == null) return;
                var field = catalog.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field?.GetValue(main) is not Dictionary<SpawnableAsset, Action<GameObject>> callbacks) return;
                if (callbacks.TryGetValue(asset, out var callback) && callback != null) callback(instance);
            }
            catch (Exception ex)
            {
                Debug.LogError("ModdingCompat " + fieldName + " failed: " + ex);
            }
        }
    }

    /// <summary>Read-only file access confined to the current mod directory.</summary>
    public static class SafeFiles
    {
        public static byte[] ReadAllBytes(string path) { return File.ReadAllBytes(Resolve(path)); }
        public static string ReadAllText(string path) { return File.ReadAllText(Resolve(path)); }
        public static bool Exists(string path) { try { return File.Exists(Resolve(path)); } catch { return false; } }

        private static string Resolve(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path", "path");
            ModMetaData metadata = ModAPI.Metadata;
            string root = metadata == null ? null : metadata.MetaLocation;
            if (string.IsNullOrEmpty(root)) throw new InvalidOperationException("The mod directory is unavailable.");
            string rootFull = Path.GetFullPath(root).TrimEnd('\\', '/');
            string full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(rootFull, path));
            if (!full.Equals(rootFull, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(rootFull + "\\", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Only files inside the mod directory can be read: " + path);
            }
            return full;
        }
    }

    /// <summary>Audit hook used by the legacy source compatibility patcher.</summary>
    public static class Safety
    {
        public static void LogBlocked(string feature)
        {
            UnityEngine.Debug.LogWarning("[PPGModCompiler] Blocked unsafe call: " + feature);
        }
    }
}
""";
}
