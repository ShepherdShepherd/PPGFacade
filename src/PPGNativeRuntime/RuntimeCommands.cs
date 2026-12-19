using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGNativeRuntime
{
    internal sealed class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    internal sealed class RuntimeCommands
    {
        private readonly Dictionary<int, UnityEngine.Object> _objects = new Dictionary<int, UnityEngine.Object>();
        private static readonly JsonSerializer Serializer = JsonSerializer.CreateDefault();

        public JObject Execute(string command, JObject args)
        {
            if (string.IsNullOrWhiteSpace(command)) throw new CommandException("Missing command.");
            args = args ?? new JObject();
            switch (command.Trim().ToLowerInvariant())
            {
                case "ping":
                case "runtime.info":
                    return new JObject
                    {
                        ["pong"] = true,
                ["runtime"] = "PPGFacade Runtime",
                ["version"] = "0.1.0-beta.1",
                        ["unity"] = Application.unityVersion,
                        ["frame"] = Time.frameCount,
                        ["mainThread"] = Thread.CurrentThread.ManagedThreadId,
                        ["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name
                    };
                case "help":
                    return Help();
                case "mods.list":
                    return ListMods();
                case "mods.status":
                    return ListMods(args.Value<string>("name"));
                case "mods.reload":
                    return ReloadMod(args);
                case "mods.enable":
                    return ChangeMod(args, ModRuntime.RequestEnable);
                case "mods.disable":
                    return ChangeMod(args, ModRuntime.RequestDisable);
                case "mods.trust":
                case "mods.consent":
                    return TrustList();
                case "mods.allow":
                case "mods.approve":
                    return TrustModCommand(args);
                case "mods.revoke":
                case "mods.forget-consent":
                    return ForgetTrustCommand(args);
                case "items.list":
                    return ListItems();
                case "items.types":
                    return ItemTypes();
                case "item.components":
                    return Components(args);
                case "item.serialization":
                    return Serialization(args);
                case "item.inspect":
                    return Inspect(args);
                case "item.spawn":
                case "item.spawn-mod":
                    return SpawnCatalogItem(args);
                case "liquids.verify-ultra":
                    return VerifyUltraLiquidMix();
                case "objects.find":
                    return FindObjects(args);
                case "objects.all":
                    return FindAllObjects(args);
                case "call":
                    return Call(args);
                case "console.tail":
                    return ConsoleTail(args);
                case "ui.click":
                    return ClickUi(args);
                case "settings.reject-shady":
                    return RejectShadySetting(args);
                default:
                    throw new CommandException("Unknown command '" + command + "'. Run help for the command list.");
            }
        }

        private static JObject Help()
        {
            return JObject.FromObject(new
            {
                description = "Loopback developer bridge for agent-assisted People Playground mod debugging.",
                commands = new Dictionary<string, string>
                {
                    ["ping"] = "Check that the runtime is alive.",
                    ["mods.list"] = "List mods owned by our runtime with phase, generation, active, message.",
                    ["mods.status"] = "args: {name} - status for one mod.",
                    ["mods.reload"] = "args: {name} - force compile a new generation and replace selection menu.",
                    ["mods.enable"] = "args: {name} - enable a compiled inactive mod.",
                    ["mods.disable"] = "args: {name} - disable an active mod.",
                    ["mods.trust"] = "List remembered Trust decisions and their exact mod content fingerprints.",
                    ["mods.allow"] = "args: {name} - developer shortcut: trust this suspicious content without a dialog, save, and recompile.",
                    ["mods.revoke"] = "args: {name} - forget remembered Trust so the next compile shows the suspicious warning again.",
                    ["items.list"] = "List active PhysicalBehaviour items with stable scene ids.",
                    ["items.types"] = "Group active items by component type.",
                    ["item.components"] = "args: {id} - list components on an item.",
                    ["item.serialization"] = "args: {id} - read the game's ObjectState serialization snapshot for an item.",
                    ["item.inspect"] = "args: {id} - describe reflected fields and properties.",
                    ["item.spawn"] = "args: {name, x, y, catalog?} - spawn by native catalog name through the real Spawn path.",
                    ["call"] = "args: {id or type, method, arguments[]} - invoke a method on an item or static type.",
                    ["objects.find"] = "args: {type} - find active Unity objects/components and register ids for call.",
                    ["console.tail"] = "args: {lines?} - recent runtime log lines."
                    ,["ui.click"] = "args: {text} - invoke the active Unity Button labelled with this text."
                    ,["settings.reject-shady"] = "args: {enabled?} - inspect or invoke the native Reject suspicious mods choice."
                }
            });
        }

        private JObject ListMods(string only = null)
        {
            var list = new JArray();
            var matches = new JArray();
            foreach (var mod in ModRuntime.Snapshot)
            {
                var row = new JObject
                {
                    ["name"] = mod.Manifest.Name,
                    ["directory"] = mod.Directory.Name,
                    ["author"] = mod.Manifest.Author,
                    ["active"] = mod.Manifest.Active,
                    ["phase"] = mod.Phase.ToString(),
                    ["status"] = mod.Phase == ModPhase.Loaded && mod.Manifest.Active ? "ACTIVE" : mod.Phase == ModPhase.Suspicious ? "SUSPICIOUS" : mod.Phase == ModPhase.Disabled ? "INACTIVE" : mod.Phase == ModPhase.Failed ? "ERROR" : "COMPILING",
                    ["message"] = mod.Phase == ModPhase.Suspicious ? mod.ConsentMessage : mod.Message,
                    ["generation"] = mod.Generation,
                    ["entryPoint"] = mod.Manifest.EntryPoint,
                    ["trusted"] = ModRuntime.IsTrusted(mod),
                    ["suspicious"] = mod.Phase == ModPhase.Suspicious,
                    ["trustFingerprint"] = mod.ConsentFingerprint ?? string.Empty,
                    ["trustStore"] = ModRuntime.TrustStorePath
                };
                if (!string.IsNullOrWhiteSpace(only) && (string.Equals(only, mod.Directory.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(only, mod.Manifest.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add(row);
                }
                list.Add(row);
            }
            return new JObject { ["count"] = list.Count, ["mods"] = only == null ? list : matches };
        }

        private static ManagedMod FindMod(JObject args)
        {
            var name = args.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name)) throw new CommandException("This command requires args.name.");
            var matches = ModRuntime.Snapshot.Where(m => string.Equals(m.Directory.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(m.Manifest.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) throw new CommandException("No runtime mod matches '" + name + "'.");
            if (matches.Length > 1) throw new CommandException("Mod name is ambiguous; use the directory name.");
            return matches[0];
        }

        private JObject ReloadMod(JObject args)
        {
            var mod = FindMod(args);
            if (!ModRuntime.RequestHotReload(mod)) throw new CommandException("Mod is busy or cannot be reloaded in its current phase.");
            return new JObject { ["accepted"] = true, ["directory"] = mod.Directory.Name, ["generation"] = mod.Generation, ["nextGeneration"] = mod.Generation + 1 };
        }

        private JObject TrustList()
        {
            var entries = new JArray();
            foreach (var record in ModRuntime.TrustedRecords)
            {
                entries.Add(new JObject
                {
                    ["directory"] = record.Directory, ["name"] = record.Name,
                    ["fingerprint"] = record.Fingerprint,
                    ["trustedUtc"] = record.TrustedUtc, ["warning"] = record.Warning
                });
            }
            return new JObject { ["store"] = ModRuntime.TrustStorePath, ["count"] = entries.Count, ["entries"] = entries };
        }

        private JObject TrustModCommand(JObject args)
        {
            var mod = FindMod(args);
            if (!ModRuntime.TrustMod(mod))
                throw new CommandException("Mod is not awaiting Trust, or RejectShadyCode is disabled.");
            return new JObject
            {
                ["name"] = mod.Manifest.Name, ["directory"] = mod.Directory.Name, ["trusted"] = true,
                ["phase"] = mod.Phase.ToString(), ["fingerprint"] = mod.ConsentFingerprint ?? string.Empty
            };
        }

        private JObject ForgetTrustCommand(JObject args)
        {
            var mod = FindMod(args);
            var forgotten = ModRuntime.ForgetTrust(mod);
            return new JObject { ["name"] = mod.Manifest.Name, ["directory"] = mod.Directory.Name, ["forgotten"] = forgotten };
        }

        private JObject ChangeMod(JObject args, Action<ManagedMod> action)
        {
            var mod = FindMod(args);
            action(mod);
            return new JObject { ["directory"] = mod.Directory.Name, ["active"] = mod.Manifest.Active, ["phase"] = mod.Phase.ToString(), ["message"] = mod.Message };
        }

        private JObject Inspect(JObject args)
        {
            var obj = Resolve(RequiredId(args));
            return new JObject
            {
                ["id"] = obj.GetInstanceID(),
                ["name"] = obj.name,
                ["type"] = obj.GetType().FullName,
                ["value"] = ToToken(ValueDescriber.Describe(obj))
            };
        }

        private JObject ConsoleTail(JObject args)
        {
            var count = Math.Max(1, Math.Min(500, args.Value<int?>("lines") ?? 80));
            return new JObject { ["lines"] = new JArray(RuntimeLog.ReadTail(count)) };
        }

        private static JObject ClickUi(JObject args)
        {
            var expected = args.Value<string>("text")?.Trim();
            if (string.IsNullOrWhiteSpace(expected)) throw new CommandException("ui.click requires args.text.");
            foreach (var button in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Button>())
            {
                var label = button.GetComponentInChildren<TMPro.TMP_Text>();
                if (label == null || !string.Equals(label.text.Trim(), expected, StringComparison.OrdinalIgnoreCase)) continue;
                button.onClick.Invoke();
                return new JObject { ["clicked"] = expected, ["object"] = button.name };
            }
            throw new CommandException("No active button labelled '" + expected + "'.");
        }

        private JObject RejectShadySetting(JObject args)
        {
            var requested = args.Value<bool?>("enabled");
            if (requested.HasValue && !ShadyCodeSettingsUi.TrySelect(requested.Value))
                throw new CommandException("The native Reject suspicious mods choice is not available. Open Settings first.");
            return new JObject
            {
                ["nativePreference"] = UserPreferenceManager.Current.RejectShadyCode,
                ["configuredForNextStart"] = CompilerClient.ReadConfiguredRejectShadyCode(),
                ["activeCompilerPolicy"] = CompilerClient.RejectShadyCodeEnabled
            };
        }

        private JObject SpawnCatalogItem(JObject args)
        {
            var name = args.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name)) throw new CommandException("item.spawn requires args.name.");
            var catalog = CatalogBehaviour.Main;
            if (catalog == null) throw new CommandException("Native catalog is not ready; enter a map first.");
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var dictionary = (IDictionary)typeof(CatalogBehaviour).GetField("spawnableByName", flags).GetValue(catalog);
            var asset = dictionary[name] as SpawnableAsset;
            if (asset == null && catalog.Catalog != null) asset = catalog.Catalog.Items.FirstOrDefault(i => i != null && string.Equals(i.name, name, StringComparison.OrdinalIgnoreCase));
            if (asset == null) throw new CommandException("No native spawnable named '" + name + "'.");
            var x = args.Value<float?>("x") ?? 0f;
            var y = args.Value<float?>("y") ?? 0f;
            var positionField = typeof(Global).GetField("MousePosition", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (positionField != null) positionField.SetValue(null, new Vector3(x, y, 0f));
            typeof(CatalogBehaviour).GetMethod("SetItem", flags)?.Invoke(catalog, new object[] { asset });
            var spawn = typeof(CatalogBehaviour).GetMethod("Spawn", flags, null, new[] { typeof(SpawnableAsset), typeof(bool) }, null);
            spawn.Invoke(catalog, new object[] { asset, false });
            return new JObject
            {
                ["spawned"] = asset.name,
                ["catalogAsset"] = true,
                ["modificationHook"] = asset.InstantiateOverride != null,
                ["position"] = new JObject { ["x"] = x, ["y"] = y }
            };
        }

        private JObject ListItems()
        {
            var items = UnityEngine.Object.FindObjectsOfType<PhysicalBehaviour>();
            var list = new JArray();
            foreach (var item in items.OrderBy(i => i.GetInstanceID()))
            {
                if (item == null) continue;
                Register(item.gameObject);
                list.Add(Brief(item.gameObject));
            }
            return new JObject { ["count"] = list.Count, ["items"] = list };
        }

        private JObject ItemTypes()
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in UnityEngine.Object.FindObjectsOfType<PhysicalBehaviour>())
            {
                if (item == null) continue;
                foreach (var component in item.GetComponents<Component>())
                {
                    if (component == null) continue;
                    var name = component.GetType().FullName;
                    counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
                }
            }
            return JObject.FromObject(counts.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value));
        }

        private JObject Components(JObject args)
        {
            var item = ResolveGameObject(RequiredId(args));
            var list = new JArray();
            foreach (var component in item.GetComponents<Component>())
            {
                if (component == null) continue;
                list.Add(new JObject { ["type"] = component.GetType().FullName, ["id"] = component.GetInstanceID(), ["name"] = component.name });
            }
            return new JObject { ["id"] = item.GetInstanceID(), ["name"] = item.name, ["components"] = list };
        }

        private JObject Serialization(JObject args)
        {
            var item = ResolveGameObject(RequiredId(args));
            var result = Brief(item);
            result["serialization"] = new JObject();
            try
            {
                var instructions = item.GetComponent<SerialiseInstructions>();
                if (instructions == null)
                {
                    result["serialization"] = new JObject { ["available"] = false, ["reason"] = "The item has no SerialiseInstructions component." };
                }
                else
                {
                    var state = instructions.GetCurrentState(Vector3.zero);
                    result["serialization"] = ValueDescriber.Describe(state) as JObject ?? new JObject { ["value"] = ValueDescriber.ToToken(ValueDescriber.Describe(state)) };
                    result["serialization"]["available"] = true;
                    result["serialization"]["source"] = "SerialiseInstructions.GetCurrentState(Vector3.zero)";
                }
            }
            catch (Exception ex)
            {
                result["serialization"] = new JObject { ["available"] = false, ["error"] = ex.GetType().Name + ": " + ex.Message };
            }
            return result;
        }

        private JObject Call(JObject args)
        {
            var methodName = args.Value<string>("method");
            if (string.IsNullOrWhiteSpace(methodName)) throw new CommandException("call requires args.method.");
            var arguments = args["arguments"] as JArray ?? new JArray();
            object target = null;
            Type type;
            if (args["type"] != null && args["type"].Type != JTokenType.Null)
            {
                type = ResolveType(args.Value<string>("type"));
            }
            else
            {
                target = Resolve(RequiredId(args));
                type = target.GetType();
            }

            var flags = BindingFlags.Public | BindingFlags.NonPublic | (target == null ? BindingFlags.Static : BindingFlags.Instance);
            var candidates = type.GetMethods(flags).Where(m => m.Name == methodName && !m.ContainsGenericParameters).ToList();
            if (candidates.Count == 0) throw new CommandException("No method '" + methodName + "' was found on " + type.FullName + ".");

            var failures = new List<string>();
            foreach (var method in candidates)
            {
                var parameters = method.GetParameters();
                if (arguments.Count > parameters.Length) continue;
                if (parameters.Any(p => p.ParameterType.IsByRef || p.IsDefined(typeof(ParamArrayAttribute), false))) continue;
                var values = new object[parameters.Length];
                var converted = true;
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (i >= arguments.Count)
                    {
                        if (!parameters[i].IsOptional) { converted = false; break; }
                        values[i] = Type.Missing;
                        continue;
                    }
                    try { values[i] = ConvertArgument(arguments[i], parameters[i].ParameterType); }
                    catch (Exception ex) { failures.Add(parameters[i].ParameterType.Name + ": " + ex.Message); converted = false; break; }
                }
                if (!converted) continue;
                try
                {
                    var value = method.Invoke(target, values);
                    return new JObject
                    {
                        ["declaringType"] = method.DeclaringType?.FullName,
                        ["method"] = method.ToString(),
                        ["returnType"] = method.ReturnType.FullName,
                        ["value"] = ToToken(ValueDescriber.Describe(value))
                    };
                }
                catch (TargetInvocationException ex)
                {
                    var inner = ex.InnerException ?? ex;
                    throw new CommandException("Invocation threw " + inner.GetType().FullName + ": " + inner.Message);
                }
            }
            throw new CommandException("No overload of '" + methodName + "' matched " + arguments.Count + " argument(s). " + string.Join("; ", failures.Distinct().Take(4)));
        }

        private static object ConvertArgument(JToken token, Type type)
        {
            if (token == null || token.Type == JTokenType.Null)
            {
                if (type.IsValueType) throw new ArgumentException("null cannot be converted to " + type.Name);
                return null;
            }
            if (type == typeof(JToken) || type == typeof(JObject) || type == typeof(JArray)) return token;
            if (type == typeof(object)) return token.Type == JTokenType.Integer ? token.Value<long>() : token.ToObject<object>(Serializer);
            var nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null) type = nullable;
            if (type == typeof(Guid) && token.Type == JTokenType.String) return Guid.Parse(token.Value<string>());
            if (type.IsEnum && token.Type == JTokenType.String) return Enum.Parse(type, token.Value<string>(), true);
            return token.ToObject(type, Serializer);
        }

        private static JToken ToToken(object value)
        {
            if (value == null) return JValue.CreateNull();
            if (value is JToken token) return token;
            return JToken.FromObject(value);
        }

        private Type ResolveType(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new CommandException("Missing type name.");
            var direct = Type.GetType(name, false);
            if (direct != null) return direct;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type found = null;
                try { found = assembly.GetType(name, false); } catch { }
                if (found != null) return found;
            }
            throw new CommandException("Type '" + name + "' was not found in loaded assemblies.");
        }

        private Type FindLoadedType(string fullName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var type = assembly.GetType(fullName, false);
                    if (type != null) return type;
                }
                catch { }
            }
            return null;
        }

        private static int RequiredId(JObject args)
        {
            var token = args["id"];
            if (token == null || token.Type == JTokenType.Null) throw new CommandException("Missing numeric args.id from items.list.");
            try { return token.Value<int>(); }
            catch { throw new CommandException("args.id must be an integer scene id."); }
        }

        private UnityEngine.Object Resolve(int id)
        {
            if (!_objects.TryGetValue(id, out var obj) || obj == null) throw new CommandException("Unknown or destroyed item id " + id + ". Run items.list again.");
            return obj;
        }

        private GameObject ResolveGameObject(int id)
        {
            var target = Resolve(id);
            var gameObject = target as GameObject;
            if (gameObject == null && target is Component component) gameObject = component.gameObject;
            if (gameObject == null) throw new CommandException("Object " + id + " is not a GameObject or component.");
            return gameObject;
        }

        private JObject VerifyUltraLiquidMix()
        {
            try { return VerifyUltraLiquidMixCore(); }
            catch (TargetInvocationException ex) { throw new CommandException("liquid verification failed: " + (ex.InnerException ?? ex)); }
        }

        private JObject VerifyUltraLiquidMixCore()
        {
            var mix = LiquidMixingController.MixInstructions.FirstOrDefault(m => m?.TargetLiquid != null &&
                m.TargetLiquid.GetType().FullName == "Mod.UltraRegenSyringe+UltraRegenSerum");
            if (mix == null) throw new CommandException("Ultra liquid mix rule is not present.");
            var target = mix.TargetLiquid;
            if (mix.SourceLiquids == null || mix.SourceLiquids.Length != 2 || mix.SourceLiquids.Any(s => s == null))
                throw new CommandException("Ultra liquid mix sources are incomplete.");
            var template = Resources.FindObjectsOfTypeAll<LiquidCanisterBehaviour>().FirstOrDefault(c => c != null && c.Text != null);
            var containerObject = template != null ? UnityEngine.Object.Instantiate(template.gameObject) : new GameObject("PPG Ultra Liquid Mix Verification");
            try
            {
                var canister = template != null ? containerObject.GetComponent<LiquidCanisterBehaviour>() : containerObject.AddComponent<LiquidCanisterBehaviour>();
                canister.enabled = false;
                if (canister.Text == null) canister.Text = containerObject.AddComponent<TMPro.TextMeshPro>();
                var container = (BloodContainer)canister;
                container.AddLiquid(mix.SourceLiquids[0], 1f);
                container.AddLiquid(mix.SourceLiquids[1], 1f);
                var before = container.GetAmount(target);
                var update = typeof(BloodContainer).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
                if (update == null) throw new CommandException("Native BloodContainer.Update could not be resolved.");
                // Update only runs mixing after its accumulator exceeds one second. The control command runs
                // synchronously between frames (deltaTime may advance by zero), so age this test container by
                // setting that accumulator instead of bypassing the native mixing branch.
                var timer = typeof(BloodContainer).GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic);
                if (timer == null) throw new CommandException("Native BloodContainer timer could not be resolved.");
                timer.SetValue(container, 1.01f);
                update.Invoke(container, null);
                var after = container.GetAmount(target);
                return new JObject
                {
                    ["rule"] = "Mod.UltraRegenSyringe+UltraRegenSerum",
                    ["sources"] = new JArray(mix.SourceLiquids.Select(s => (string)Liquid.GetIdentity(s) ?? s.GetType().FullName)),
                    ["targetInRegistry"] = Liquid.HasID(Liquid.GetIdentity(target) ?? string.Empty),
                    ["targetInLiquidSet"] = Liquid.HasLiquid(target),
                    ["before"] = before,
                    ["after"] = after,
                    ["mixed"] = after > before && container.GetAmount(target) > 0f
                };
            }
            finally { UnityEngine.Object.Destroy(containerObject); }
        }

        private JObject FindObjects(JObject args)
        {
            var typeName = args.Value<string>("type");
            if (string.IsNullOrWhiteSpace(typeName)) throw new CommandException("objects.find requires args.type.");
            var type = ResolveType(typeName);
            var found = UnityEngine.Object.FindObjectsOfType(type);
            var list = new JArray();
            foreach (var obj in found)
            {
                if (obj == null) continue;
                list.Add(new JObject
                {
                    ["id"] = Register(obj),
                    ["name"] = obj.name,
                    ["type"] = obj.GetType().FullName,
                    ["enabled"] = ValueDescriber.ToToken(obj is Behaviour behaviour ? (object)behaviour.enabled : null),
                    ["activeInHierarchy"] = ValueDescriber.ToToken(obj is Component component ? (object)component.gameObject.activeInHierarchy : obj is GameObject go ? (object)go.activeInHierarchy : null)
                });
            }
            return new JObject { ["type"] = type.FullName, ["count"] = list.Count, ["objects"] = list };
        }

        private JObject FindAllObjects(JObject args)
        {
            var typeName = args.Value<string>("type");
            if (string.IsNullOrWhiteSpace(typeName)) throw new CommandException("objects.all requires args.type.");
            var type = ResolveType(typeName);
            var found = Resources.FindObjectsOfTypeAll(type);
            var list = new JArray();
            foreach (var obj in found)
            {
                if (obj == null) continue;
                var component = obj as Component;
                list.Add(new JObject
                {
                    ["id"] = Register(obj),
                    ["name"] = obj.name,
                    ["type"] = obj.GetType().FullName,
                    ["enabled"] = component is Behaviour behaviour ? behaviour.enabled : null,
                    ["activeSelf"] = component != null ? component.gameObject.activeSelf : obj is GameObject go ? go.activeSelf : null
                });
            }
            return new JObject { ["type"] = type.FullName, ["count"] = list.Count, ["objects"] = list };
        }

        private int Register(UnityEngine.Object obj)
        {
            var id = obj.GetInstanceID();
            _objects[id] = obj;
            return id;
        }

        private JObject Brief(GameObject item)
        {
            var transform = item.transform;
            var position = transform.position;
            return new JObject
            {
                ["id"] = item.GetInstanceID(),
                ["name"] = item.name,
                ["type"] = item.GetType().FullName,
                ["position"] = new JObject { ["x"] = position.x, ["y"] = position.y, ["z"] = position.z },
                ["childCount"] = transform.childCount
            };
        }
    }
}
