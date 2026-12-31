using System.Net.Sockets;
using System.Text;
using System.Text.Json;

var parts = args.ToList();
if (parts.Count == 0) { Usage(); return 2; }
if (parts[0].Equals("skill", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("skills", StringComparison.OrdinalIgnoreCase))
    return SkillCommands.Run(parts.Skip(1).ToList(), AppContext.BaseDirectory);
string command;
var payload = new Dictionary<string, object?>();
switch (parts[0].ToLowerInvariant())
{
    case "ping": command = "runtime.info"; break;
    case "mods": command = "mods.list"; if (parts.Count > 1) payload["name"] = parts[1]; break;
    case "status": command = parts.Count > 1 ? "mods.status" : "mods.list"; if (parts.Count > 1) payload["name"] = parts[1]; break;
    case "reload": command = "mods.reload"; payload["name"] = string.Join(" ", parts.Skip(1)); break;
    case "enable": command = "mods.enable"; payload["name"] = string.Join(" ", parts.Skip(1)); break;
    case "disable": command = "mods.disable"; payload["name"] = string.Join(" ", parts.Skip(1)); break;
    case "items": command = "items.list"; break;
    case "find": command = "objects.find"; payload["type"] = parts.Count > 1 ? parts[1] : ""; break;
    case "components": command = "item.components"; payload["id"] = ParseId(parts, 1); break;
    case "inspect": command = "item.inspect"; payload["id"] = ParseId(parts, 1); break;
    case "serialize": command = "item.serialization"; payload["id"] = ParseId(parts, 1); break;
    case "call":
        command = "call"; payload["id"] = ParseId(parts, 1); payload["method"] = parts.Count > 2 ? parts[2] : ""; payload["arguments"] = JsonSerializer.Deserialize<JsonElement>(parts.Count > 3 ? parts[3] : "[]"); break;
    case "call-static":
        command = "call"; payload["type"] = parts.Count > 1 ? parts[1] : ""; payload["method"] = parts.Count > 2 ? parts[2] : ""; payload["arguments"] = JsonSerializer.Deserialize<JsonElement>(parts.Count > 3 ? parts[3] : "[]"); break;
    case "spawn":
        if (parts.Count < 2) { Console.Error.WriteLine("usage: ppgdev spawn <catalog item name> [x y]"); return 2; }
        var coords = parts.Count >= 4 ? parts.GetRange(parts.Count - 2, 2) : new List<string> { "0", "0" };
        command = "item.spawn"; payload["name"] = string.Join(" ", parts.Skip(1).Take(parts.Count - 1 - coords.Count)); payload["x"] = float.Parse(coords[0]); payload["y"] = float.Parse(coords[1]); break;
    case "click": command = "ui.click"; payload["text"] = string.Join(" ", parts.Skip(1)); break;
    case "tail": command = "console.tail"; payload["lines"] = parts.Count > 1 ? int.Parse(parts[1]) : 80; break;
    case "raw": command = parts.Count > 1 ? parts[1] : ""; if (parts.Count > 2) payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(parts[2]) ?? payload; break;
    default: Console.Error.WriteLine("Unknown command: " + parts[0]); Usage(); return 2;
}

var context = FindContext(AppContext.BaseDirectory);
if (context == null) { Console.Error.WriteLine("Cannot find ppgModCompiler\\runtime.token. Run ppgdev from the game folder or its ppgModCompiler\\devkit directory while the game is running."); return 3; }
var tokenPath = Path.Combine(context, "runtime.token");
if (!File.Exists(tokenPath)) { Console.Error.WriteLine("Runtime token not found: " + tokenPath); return 3; }
var token = File.ReadAllText(tokenPath).Trim();
var port = ReadPort(Path.Combine(context, "runtime.json"));
var request = new Dictionary<string, object?> { ["id"] = "cli", ["command"] = command, ["args"] = payload, ["token"] = token };
try
{
    using var client = new TcpClient("127.0.0.1", port);
    using var stream = client.GetStream();
    using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, true) { AutoFlush = true, NewLine = "\n" };
    using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, true);
    writer.WriteLine(JsonSerializer.Serialize(request));
    var line = reader.ReadLine();
    if (line == null) { Console.Error.WriteLine("Runtime closed the connection."); return 4; }
    using var doc = JsonDocument.Parse(line);
    var root = doc.RootElement;
    if (root.TryGetProperty("ok", out var ok) && ok.GetBoolean())
    {
        if (root.TryGetProperty("result", out var result)) Console.WriteLine(result.GetRawText());
        return 0;
    }
    Console.Error.WriteLine(root.TryGetProperty("error", out var error) ? error.GetString() : line);
    return 1;
}
catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 5; }

static int ParseId(List<string> parts, int index) => int.Parse(parts.Count > index ? parts[index] : "0");
static int ReadPort(string path)
{
    try { using var doc = JsonDocument.Parse(File.ReadAllText(path)); if (doc.RootElement.TryGetProperty("ControlPort", out var p)) return p.GetInt32(); } catch { }
    return 32514;
}
static string? FindContext(string start)
{
    foreach (var root in new[] { Directory.GetCurrentDirectory(), start })
    {
        var dir = new DirectoryInfo(root);
        for (var i = 0; i < 5 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "runtime.token")) && File.Exists(Path.Combine(dir.FullName, "PPGNativeRuntime.dll"))) return dir.FullName;
            var nested = Path.Combine(dir.FullName, "ppgModCompiler");
            if (File.Exists(Path.Combine(nested, "runtime.token")) && Directory.Exists(Path.Combine(nested, "runtime"))) return nested;
        }
    }
    return null;
}
static void Usage() => Console.Error.WriteLine("usage: ppgdev ping | mods [name] | reload <name> | enable <name> | disable <name> | items | find <Type> | components <id> | inspect <id> | serialize <id> | call <id> <method> [json-array] | call-static <Type> <method> [json-array] | spawn <name> <x> <y> | tail [lines] | raw <command> [json-object] | skill list | skill show <name> [reference]");
