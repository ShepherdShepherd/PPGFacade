using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGDevRuntime
{
    internal sealed class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    /// <summary>Main-thread command implementation. Never call this from a socket thread.</summary>
    internal sealed class CommandRouter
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
                ["runtime"] = "PPGFacade Developer Runtime",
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
                case "items.list":
                    return ListItems();
                case "items.types":
                    return ItemTypes();
                case "item.components":
                    return Components(args);
                case "item.serialization":
                    return Serialization(args);
                case "objects.find":
                    return FindObjects(args);
                case "call":
                    return Call(args);
                case "runtime.restart":
                case "reload":
                    return ScheduleRestart(args);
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
                    ["mods.list"] = "List mods known to the native manager and loaded mod assemblies.",
                    ["items.list"] = "List active PhysicalBehaviour items with stable scene ids.",
                    ["items.types"] = "Group active items by component type.",
                    ["item.components"] = "args: {id} - list components on an item.",
                    ["item.serialization"] = "args: {id} - read the game's ObjectState serialization snapshot for an item.",
                    ["call"] = "args: {id or type, method, arguments[]} - invoke a method on an item or static type.",
                    ["objects.find"] = "args: {type} - find active Unity objects/components and register ids for call.",
                    ["runtime.restart"] = "args: {delayMs} - quit the game so the external watcher can start a fresh runtime with rebuilt mods."
                }
            });
        }

        private JObject ListMods()
        {
            var native = new JArray();
            try
            {
                var loader = FindLoadedType("ModLoader");
                var field = loader?.GetField("LoadedMods", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (field?.GetValue(null) is IEnumerable mods)
                {
                    foreach (var mod in mods)
                    {
                        if (mod == null) continue;
                        var t = mod.GetType();
                        native.Add(new JObject
                        {
                            ["name"] = t.GetField("Name")?.GetValue(mod) as string,
                            ["author"] = t.GetField("Author")?.GetValue(mod) as string,
                            ["active"] = ValueDescriber.ToToken(t.GetField("Active")?.GetValue(mod)),
                            ["hasErrors"] = ValueDescriber.ToToken(t.GetField("HasErrors")?.GetValue(mod)),
                            ["errors"] = t.GetField("Errors")?.GetValue(mod) as string,
                            ["location"] = t.GetField("MetaLocation")?.GetValue(mod) as string,
                            ["assemblyName"] = t.GetField("AssemblyName")?.GetValue(mod) as string
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                native.Add(new JObject { ["error"] = ex.Message });
            }

            var assemblies = new JArray();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.GetName().Name))
            {
                var name = assembly.GetName().Name ?? string.Empty;
                if (name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft", StringComparison.Ordinal) ||
                    name.StartsWith("Unity", StringComparison.Ordinal) || name.StartsWith("BepInEx", StringComparison.Ordinal) ||
                    name.StartsWith("Mono", StringComparison.Ordinal) || name.StartsWith("netstandard", StringComparison.Ordinal) ||
                    name == "mscorlib" || name == "PPGDevRuntime") continue;
                assemblies.Add(new JObject { ["name"] = name, ["version"] = assembly.GetName().Version?.ToString() });
            }
            return new JObject { ["nativeMods"] = native, ["assemblies"] = assemblies };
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

        private static JObject ScheduleRestart(JObject args)
        {
            int delay = args["delayMs"]?.Value<int?>() ?? 750;
            delay = Math.Max(100, Math.Min(10000, delay));
            if (Plugin.Instance == null) throw new CommandException("Runtime plugin is not active.");
            Plugin.Instance.ScheduleRestart(delay);
            return new JObject { ["scheduled"] = true, ["delayMs"] = delay, ["reason"] = "Cooperative restart for native recompile and reload." };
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
