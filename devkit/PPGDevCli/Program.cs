using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PpgDevCli;

internal static class Program
{
    private const int DefaultPort = 32514;
    private const string SteamLaunchUri = "steam://rungameid/1118200";

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private static async Task<int> Main(string[] rawArgs)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var list = rawArgs.ToList();
        var port = DefaultPort;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == "--port" && i + 1 < list.Count && int.TryParse(list[i + 1], out var parsed))
            {
                port = parsed;
                list.RemoveRange(i, 2);
                i--;
            }
        }
        if (port is < 1 or > 65535)
        {
            await Console.Error.WriteLineAsync("Invalid --port value.");
            return 64;
        }

        if (list.Count == 0 || list[0].Equals("console", StringComparison.OrdinalIgnoreCase))
        {
            return await InteractiveAsync(port);
        }

        if (list[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            return await WatchAsync(port, list.Skip(1).ToList());
        }

        if (list[0] is "help" or "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        var command = ParseCommand(list, out var args);
        if (command == null)
        {
            PrintUsage();
            return 64;
        }

        var response = await QueryAsync(port, command, args, 30000);
        if (!response.Ok)
        {
            await Console.Error.WriteLineAsync(response.Error ?? "Developer runtime returned an error.");
            return 1;
        }
        Console.WriteLine(response.Result?.ToJsonString(Pretty) ?? "null");
        return 0;
    }

    private static async Task<int> InteractiveAsync(int port)
    {
        Console.WriteLine("PPG Developer Console — connected on demand to 127.0.0.1:" + port);
        Console.WriteLine("Type help for commands, clear to clear the screen, exit to quit.");
        while (true)
        {
            Console.Write("ppgdev> ");
            var line = await Console.In.ReadLineAsync();
            if (line == null) break;
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line is "exit" or "quit") break;
            if (line == "clear") { Console.Clear(); continue; }
            if (line is "help" or "?") { PrintUsage(); continue; }
            string command;
            JsonObject args;
            try
            {
                var parts = SplitLine(line);
                if (parts[0] is "items" or "types" or "mods" or "ping")
                {
                    command = shortCommand(parts[0]);
                    args = new JsonObject();
                }
                else if (parts[0] is "components" or "serialize" or "reload")
                {
                    command = parts[0] switch { "components" => "item.components", "serialize" => "item.serialization", _ => "runtime.restart" };
                    args = new JsonObject();
                    if (parts.Count > 1)
                    {
                        if (command == "runtime.restart") args["delayMs"] = int.Parse(parts[1]);
                        else args["id"] = int.Parse(parts[1]);
                    }
                }
                else if (parts[0] == "find")
                {
                    command = "objects.find";
                    args = new JsonObject { ["type"] = parts[1] };
                }
                else if (parts[0] == "call" || parts[0] == "call-static")
                {
                    command = "call";
                    args = BuildCall(parts, parts[0] == "call-static");
                }
                else
                {
                    var built = BuildGeneric(parts);
                    command = built.Item1;
                    args = built.Item2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Command syntax error: " + ex.Message);
                continue;
            }
            var response = await QueryAsync(port, command, args, 30000);
            if (response.Ok) Console.WriteLine(response.Result?.ToJsonString(Pretty) ?? "null");
            else Console.Error.WriteLine("error: " + (response.Error ?? "unknown error"));
        }
        return 0;
    }

    private static string shortCommand(string verb) => verb switch
    {
        "items" => "items.list",
        "types" => "items.types",
        "mods" => "mods.list",
        _ => verb
    };

    private static string? ParseCommand(List<string> parts, out JsonObject args)
    {
        args = new JsonObject();
        if (parts.Count == 0) return null;
        try
        {
            var verb = parts[0].ToLowerInvariant();
            if (verb is "items" or "types" or "mods" or "ping") return shortCommand(verb);
            if (verb == "components" || verb == "serialize" || verb == "serialization")
            {
                if (parts.Count < 2 || !int.TryParse(parts[1], out var id)) throw new ArgumentException("Expected a numeric item id.");
                args["id"] = id;
                return verb == "components" ? "item.components" : "item.serialization";
            }
            if (verb is "call" or "call-static")
            {
                args = BuildCall(parts, verb == "call-static");
                return "call";
            }
            if (verb is "reload" or "restart")
            {
                args["delayMs"] = parts.Count > 1 ? int.Parse(parts[1]) : 750;
                return "runtime.restart";
            }
            if (verb == "find")
            {
                if (parts.Count < 2) throw new ArgumentException("usage: find <UnityTypeName>");
                args["type"] = parts[1];
                return "objects.find";
            }
            if (verb == "raw")
            {
                if (parts.Count < 2) throw new ArgumentException("usage: raw <command> [json-object-arguments]");
                if (parts.Count > 2)
                {
                    var parsed = JsonNode.Parse(string.Join(" ", parts.Skip(2))) as JsonObject ?? throw new ArgumentException("raw args must be a JSON object.");
                    args = parsed;
                }
                return parts[1];
            }
            return BuildGeneric(parts).Item1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Command syntax error: " + ex.Message);
            return null;
        }
    }

    private static JsonObject BuildCall(List<string> parts, bool isStatic)
    {
        int methodIndex;
        if (isStatic)
        {
            if (parts.Count < 3) throw new ArgumentException("usage: call-static <FullTypeName> <method> [json-arguments]");
            methodIndex = 2;
        }
        else
        {
            if (parts.Count < 3) throw new ArgumentException("usage: call <id> <method> [json-arguments]");
            methodIndex = 2;
        }
        var result = new JsonObject();
        if (isStatic) result["type"] = parts[1];
        else
        {
            if (!int.TryParse(parts[1], out var id)) throw new ArgumentException("call target must be a numeric item id.");
            result["id"] = id;
        }
        result["method"] = parts[methodIndex];
        var argumentText = parts.Count > methodIndex + 1 ? string.Join(" ", parts.Skip(methodIndex + 1)) : "[]";
        result["arguments"] = ParseJsonArray(argumentText);
        return result;
    }

    // Windows PowerShell removes unescaped double quotes when passing a token
    // like '["Wood"]' or '[true, "text"]' to a native executable. Accept both
    // strict JSON and those common shell-relaxed arrays for agent ergonomics.
    private static JsonArray ParseJsonArray(string text)
    {
        text = text.Trim();
        try
        {
            if (JsonNode.Parse(text) is JsonArray strict) return strict;
        }
        catch (JsonException) { }
        if (!text.StartsWith('[') || !text.EndsWith(']')) throw new ArgumentException("method arguments must be a JSON array, for example [1, true, \"text\"]");
        var inner = text[1..^1];
        var array = new JsonArray();
        foreach (var part in SplitTopLevel(inner))
        {
            var token = part.Trim();
            if (token.Length == 0) continue;
            try
            {
                array.Add(JsonNode.Parse(token));
            }
            catch (JsonException)
            {
                if (token.Length >= 2 && ((token[0] == '"' && token[^1] == '"') || (token[0] == '\'' && token[^1] == '\'')))
                    token = token[1..^1];
                array.Add(JsonValue.Create(token));
            }
        }
        return array;
    }

    private static List<string> SplitTopLevel(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        int depth = 0;
        char quote = '\0';
        foreach (var c in text)
        {
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; current.Append(c); continue; }
            if (c is '[' or '{') depth++;
            if (c is ']' or '}') depth--;
            if (c == ',' && depth == 0) { result.Add(current.ToString()); current.Clear(); continue; }
            current.Append(c);
        }
        result.Add(current.ToString());
        return result;
    }

    private static Tuple<string, JsonObject> BuildGeneric(List<string> parts)
    {
        if (parts.Count == 0) throw new ArgumentException("empty command");
        var args = new JsonObject();
        if (parts.Count > 1)
        {
            var parsed = JsonNode.Parse(string.Join(" ", parts.Skip(1))) as JsonObject ?? throw new ArgumentException("arguments must be a JSON object.");
            args = parsed;
        }
        return Tuple.Create(parts[0], args);
    }

    private static async Task<(bool Ok, JsonNode? Result, string? Error)> QueryAsync(int port, string command, JsonObject args, int timeoutMs)
    {
        var id = Guid.NewGuid().ToString("N");
        var request = new JsonObject { ["id"] = id, ["command"] = command, ["args"] = args };
        using var client = new TcpClient { NoDelay = true };
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            await using var stream = client.GetStream();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, true) { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, true);
            await writer.WriteLineAsync(request.ToJsonString());
            var line = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line)) return (false, null, "Developer runtime closed the connection without a response.");
            var response = JsonNode.Parse(line)?.AsObject();
            if (response == null) return (false, null, "Developer runtime returned invalid JSON.");
            if (response["ok"]?.GetValue<bool>() == true) return (true, response["result"]?.DeepClone(), null);
            return (false, null, response["error"]?.GetValue<string>() ?? "Developer runtime returned an error.");
        }
        catch (OperationCanceledException)
        {
            return (false, null, "Timed out talking to the developer runtime on 127.0.0.1:" + port + ".");
        }
        catch (SocketException ex)
        {
            return (false, null, "Cannot reach the developer runtime on 127.0.0.1:" + port + " (" + ex.SocketErrorCode + "). Is People Playground running with the runtime plugin?");
        }
        catch (IOException ex)
        {
            return (false, null, "Developer runtime connection failed: " + ex.Message);
        }
    }

    private static async Task<int> WatchAsync(int port, List<string> options)
    {
        if (options.Count == 0 || options[0].StartsWith("--"))
        {
            Console.Error.WriteLine("usage: ppgdev watch <mod-directory> [--no-relaunch] [--debounce <ms>] [--ready-timeout <seconds>]");
            return 64;
        }
        var directory = Path.GetFullPath(options[0]);
        if (!Directory.Exists(directory))
        {
            Console.Error.WriteLine("Directory not found: " + directory);
            return 2;
        }
        bool relaunch = !options.Contains("--no-relaunch");
        int debounceMs = 650;
        int readyTimeout = 180;
        for (int i = 1; i < options.Count; i++)
        {
            if (options[i] == "--debounce" && i + 1 < options.Count) debounceMs = int.Parse(options[++i]);
            if (options[i] == "--ready-timeout" && i + 1 < options.Count) readyTimeout = int.Parse(options[++i]);
        }

        using var changed = new ManualResetEventSlim(false);
        using var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            Filter = "*.*",
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
        };
        bool interesting(string path)
        {
            var ext = Path.GetExtension(path);
            var lower = path.ToLowerInvariant();
            return lower.EndsWith("mod.json") || (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !lower.Contains("\\bin\\") && !lower.Contains("\\obj\\"));
        }
        FileSystemEventHandler handler = (_, e) => { if (interesting(e.FullPath)) changed.Set(); };
        RenamedEventHandler rename = (_, e) => { if (interesting(e.FullPath) || interesting(e.OldFullPath)) changed.Set(); };
        watcher.Changed += handler;
        watcher.Created += handler;
        watcher.Deleted += handler;
        watcher.Renamed += rename;
        watcher.Error += (_, e) => Console.Error.WriteLine("[watch] watcher error: " + e.GetException().Message);
        watcher.EnableRaisingEvents = true;

        Console.WriteLine("[watch] monitoring " + directory);
        Console.WriteLine("[watch] runtime port " + port + "; runtime reloading is restart-based." + (relaunch ? " Steam relaunch is enabled." : " Relaunch is disabled."));
        Console.WriteLine("[watch] waiting for source changes...");

        while (true)
        {
            changed.Wait();
            changed.Reset();
            Thread.Sleep(debounceMs);
            changed.Reset();
            Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] source change detected; requesting a fresh runtime...");

            var restart = await QueryAsync(port, "runtime.restart", new JsonObject { ["delayMs"] = 650 }, 10000);
            if (restart.Ok) Console.WriteLine("[watch] runtime accepted restart: " + restart.Result?.ToJsonString());
            else Console.WriteLine("[watch] restart request: " + restart.Error);
            if (!relaunch)
            {
                Console.WriteLine("[watch] relaunch disabled; start the game manually, then keep editing.");
                continue;
            }

            var exitDeadline = DateTime.UtcNow.AddSeconds(25);
            var running = Process.GetProcessesByName("People Playground");
            while (running.Length > 0 && DateTime.UtcNow < exitDeadline)
            {
                await Task.Delay(500);
                foreach (var p in running) p.Dispose();
                running = Process.GetProcessesByName("People Playground");
            }
            foreach (var p in running) p.Dispose();

            try
            {
                Process.Start(new ProcessStartInfo { FileName = SteamLaunchUri, UseShellExecute = true });
                Console.WriteLine("[watch] requested People Playground relaunch through Steam.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[watch] could not launch Steam URI: " + ex.Message);
                continue;
            }

            var readyDeadline = DateTime.UtcNow.AddSeconds(readyTimeout);
            bool ready = false;
            while (DateTime.UtcNow < readyDeadline)
            {
                await Task.Delay(1000);
                var ping = await QueryAsync(port, "ping", new JsonObject(), 1500);
                if (ping.Ok)
                {
                    ready = true;
                    Console.WriteLine("[watch] fresh runtime is ready: " + ping.Result?.ToJsonString(JsonSerializerOptions.Default));
                    break;
                }
            }
            if (!ready) Console.Error.WriteLine("[watch] runtime did not come back within " + readyTimeout + " seconds. The game may have failed to start; edit a source file to retry.");
            else Console.WriteLine("[watch] waiting for source changes...");
        }
    }

    private static List<string> SplitLine(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        int depth = 0;
        foreach (var c in text)
        {
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; current.Append(c); continue; }
            if (c is '[' or '{') depth++;
            if (c is ']' or '}') depth = Math.Max(0, depth - 1);
            if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
PPG Developer Console 2.0 — agent-facing commands for the running game
  ppgdev [--port 32514]                      interactive console
  ppgdev ping                                runtime, Unity and scene health
  ppgdev mods                                native mod list and loaded assemblies
  ppgdev items                               active PhysicalBehaviour items and ids
  ppgdev types                               active item component types
  ppgdev components <id>                     components on one item
  ppgdev serialize <id>                      live game ObjectState serialization snapshot
  ppgdev call <id> <method> [json-args]       invoke an instance method on an item
  ppgdev call-static <FullTypeName> <method> [json-args]
  ppgdev find <UnityTypeName>                 find live components/objects and register ids
  ppgdev reload [delayMs]                     quit the game for a fresh compile/load
  ppgdev raw <command> [json-object]          send an arbitrary runtime command
  ppgdev watch <mod-dir> [--no-relaunch]      on source changes: reload -> relaunch via Steam -> wait for runtime
Options:
  --port N            loopback runtime port (default 32514)
  --debounce ms       watch debounce (default 650 ms)
  --ready-timeout s   seconds to wait for the fresh runtime (default 180)
Examples:
  ppgdev items
  ppgdev serialize 12345
  ppgdev call 12345 Ignite
  ppgdev call 12345 SetSomething [true, 3]
  ppgdev call-static PhysicalBehaviour FindPhysicalProperties ["Wood"]
""");
    }
}
