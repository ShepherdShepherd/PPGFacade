using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ModModels;
using Newtonsoft.Json;
using WatsonTcp;

internal sealed class FakeModMeta
{
    public string Name { get; set; } = "Mod";
    public string Author { get; set; } = "";
    public string EntryPoint { get; set; } = "Mod.Mod";
    public string[] Scripts { get; set; } = Array.Empty<string>();
    public string CreatorUGCIdentity { get; set; }
    public string AssemblyName { get; set; }
}

internal static class Program
{
    private static readonly string[] ReferenceNames =
    {
        "netstandard.dll", "mscorlib.dll", "UnityEngine.ParticleSystemModule.dll", "UnityEngine.AudioModule.dll",
        "UnityEngine.InputLegacyModule.dll", "UnityEngine.CoreModule.dll", "UnityEngine.TextRenderingModule.dll",
        "Unity.TextMeshPro.dll", "UnityEngine.UI.dll", "UnityEngine.VideoModule.dll", "UnityEngine.UIModule.dll",
        "UnityEngine.Physics2DModule.dll", "Newtonsoft.Json.dll", "UnityEngine.PhysicsModule.dll", "Assembly-CSharp.dll",
        "UnityEngine.SpriteMaskModule.dll", "UnityEngine.AnimationModule.dll", "System.Core.dll", "System.dll"
    };

    private static int Main(string[] args)
    {
        var options = Parse(args);
        if (options == null) return 64;

        var gameRoot = Path.GetFullPath(options.ContainsKey("root") ? options["root"] : ".");
        var port = options.ContainsKey("port") ? int.Parse(options["port"]) : 32513;
        var timeoutSeconds = options.ContainsKey("timeout") ? int.Parse(options["timeout"]) : 40;
        var rejectShady = !options.ContainsKey("trust") || options["trust"] != "1";

        ModCompileInstructions instructions;
        if (options.TryGetValue("raw", out var rawPath))
        {
            instructions = JsonConvert.DeserializeObject<ModCompileInstructions>(File.ReadAllText(rawPath));
        }
        else if (options.TryGetValue("mod", out var modJson))
        {
            instructions = FromMod(gameRoot, modJson, rejectShady, options.TryGetValue("tag", out var tag) ? tag : "");
        }
        else
        {
            Console.Error.WriteLine("usage: FakeGameClient --mod <mod.json> [--port N] [--root DIR] [--trust 1]");
            return 64;
        }

        var replies = new Dictionary<int, CompilerReply>();
        var gate = new object();
        var done = new ManualResetEventSlim(false);
        var client = new WatsonTcpClient("127.0.0.1", port);
        client.Callbacks.SyncRequestReceived = request => new SyncResponse(request, "snapt");
        client.Events.MessageReceived += (_, e) =>
        {
            var reply = JsonConvert.DeserializeObject<CompilerReply>(Encoding.UTF8.GetString(e.Data));
            lock (gate)
            {
                replies[reply.ID] = reply;
                done.Set();
            }
        };
        client.Connect();
        client.SendAndWait(1500, "hoe is het nou deel 1");
        client.Send(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(instructions)));

        if (!done.Wait(TimeSpan.FromSeconds(timeoutSeconds)))
        {
            Console.Error.WriteLine("timeout waiting for reply");
            return 3;
        }

        CompilerReply result;
        lock (gate) result = replies[instructions.ID];

        Console.WriteLine("ID=" + result.ID);
        Console.WriteLine("STATE=" + result.State);
        Console.WriteLine("SUSPICIOUS=" + result.Suspicious);
        Console.WriteLine("MESSAGE=" + result.Message);
        if (File.Exists(instructions.OutputFileName))
        {
            Console.WriteLine("OUTPUT=" + instructions.OutputFileName + " (" + new FileInfo(instructions.OutputFileName).Length + " bytes)");
        }

        return result.State == CompilationState.Success ? 0 : 2;
    }

    private static ModCompileInstructions FromMod(string gameRoot, string modJson, bool rejectShady, string tag)
    {
        var meta = JsonConvert.DeserializeObject<FakeModMeta>(File.ReadAllText(modJson));
        var location = Path.GetDirectoryName(Path.GetFullPath(modJson))!;
        var scripts = (meta.Scripts ?? Array.Empty<string>())
            .Select(s => Path.GetFullPath(Path.Combine(location, s)))
            .ToArray();

        var identity = string.IsNullOrWhiteSpace(meta.CreatorUGCIdentity) ? "local" : meta.CreatorUGCIdentity;
        var unique = Regex.Replace(meta.Author.Normalize() + "-" + meta.Name.Normalize() + "-" + identity.Normalize(), "[^a-zA-Z0-9 -]", "");
        if (tag.Any(c => !(char.IsLetterOrDigit(c) || c == '_' || c == '-'))) throw new ArgumentException("tag contains invalid characters");
        var output = Path.GetFullPath(Path.Combine(gameRoot, "CompiledMods", tag + unique + ".dll"));

        return new ModCompileInstructions
        {
            ID = scripts.Aggregate(17, (current, path) => unchecked(current * 31 + path.GetHashCode())),
            OutputFileName = output,
            Paths = scripts,
            AssemblyReferenceLocations = ReferenceNames.Select(n => Path.Combine(gameRoot, "People Playground_Data", "Managed", n)).ToArray(),
            MainClass = meta.EntryPoint,
            Directory = location,
            RejectShadyCode = rejectShady,
            FromWorkshop = false,
            AssemblyName = meta.AssemblyName
        };
    }

    private static Dictionary<string, string>? Parse(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) return null;
            var key = args[i].Substring(2);
            if (i + 1 >= args.Length) return null;
            result[key] = args[++i];
        }

        return result;
    }
}
