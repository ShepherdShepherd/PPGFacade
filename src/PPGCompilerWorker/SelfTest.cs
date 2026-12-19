using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

internal static class SelfTest
{
    public static int Run()
    {
        try
        {
            var gameRoot = FindGameRoot();
            if (gameRoot == null)
            {
                Console.Error.WriteLine("selftest: game root not found");
                return 3;
            }

            var managed = Path.Combine(gameRoot, "People Playground_Data", "Managed");
            var required = new[] { "mscorlib.dll", "System.dll", "netstandard.dll", "Assembly-CSharp.dll", "UnityEngine.CoreModule.dll", "UnityEngine.AudioModule.dll" };
            foreach (var name in required)
            {
                if (!File.Exists(Path.Combine(managed, name)))
                {
                    Console.Error.WriteLine("selftest: missing reference " + name);
                    return 3;
                }
            }

            var dir = Path.Combine(Path.GetTempPath(), "ppgmc-selftest-" + Guid.NewGuid().ToString("N"));
            var srcDir = Path.Combine(dir, "src");
            Directory.CreateDirectory(srcDir);
            var sourcePath = Path.Combine(srcDir, "probe.cs");
            File.WriteAllText(sourcePath, "namespace Probe { public static class P { public static int Add(int a, int b) => a + b; } }");
            var apiProbePath = Path.Combine(srcDir, "api-probe.cs");
            File.WriteAllText(apiProbePath, """
using System;
using UnityEngine;
using PPGModCompiler.Api;
public class ApiProbe : MonoBehaviour
{
    private static void OnDeath(object sender, PersonBehaviour person) { }
    private void Exercise(GameObject target)
    {
        var spawnable = ModAPI.FindSpawnable("Rod");
        var category = ModAPI.FindCategory("Entities");
        var sprite = ModAPI.LoadSprite("sprites/x.png");
        var texture = ModAPI.LoadTexture("sprites/x.png");
        var sound = ModAPI.LoadSound("sfx/x.wav");
        var cartridge = ModAPI.FindCartridge("9mm");
        var properties = ModAPI.FindPhysicalProperties("Metal");
        var material = ModAPI.FindMaterial("Wood");
        var effect = ModAPI.CreateParticleEffect("Smoke", Vector2.zero);
        ModAPI.Register(new Modification { OriginalItem = spawnable, NameOverride = "Probe" });
        ModAPI.Register<ApiProbe>();
        ModAPI.RegisterInput("Probe", "probe.unique", KeyCode.F8);
        ModAPI.RegisterCategory("Probe", "Probe category", sprite);
        ModAPI.Notify("ready");
        var created = ModAPI.CreatePhysicalObject("Probe", sprite);
        var light = ModAPI.CreateLight(null, Color.white);
        ModAPI.KeepExtraObjects();
        ModAPI.RegisterLiquid("probe", null);
        string path = "probe.json";
        object state = ModAPI.DeserialiseJSON<object>(in path);
        ModAPI.SerialiseJSON(in state, in path);
        ModAPI.DeleteJSON(in path);
        ModAPI.OnDeath += OnDeath;
        ModAPI.OnDeath -= OnDeath;
        float value = NativeAccess.GetField<float>(target, "privateField");
        NativeAccess.SetField(target, "privateField", value);
        object boxed = NativeAccess.GetField(target, "privateField");
        NativeAccess.SetField(target, "privateField", boxed);
        float staticValue = NativeAccess.GetStaticField<float>(typeof(ApiProbe), "privateStatic");
        NativeAccess.SetStaticField(typeof(ApiProbe), "privateStatic", staticValue);
        NativeAccess.Call(target, "PrivateVoid", 1, true);
        object result = NativeAccess.Call<object>(target, "PrivateReference", 1);
        int number = NativeAccess.Call<int>(target, "PrivateValue", 1);
        NativeAccess.CallStatic(typeof(ApiProbe), "PrivateStaticVoid");
        int staticNumber = NativeAccess.CallStatic<int>(typeof(ApiProbe), "PrivateStaticValue");
    }
}
""");

            var job = new CompileJob
            {
                OutputPath = Path.Combine(dir, "out", "probe.dll"),
                ResultPath = Path.Combine(dir, "result.json"),
                AssemblyName = "PPGCompilerSelfTest",
                DisplayRoot = gameRoot,
                RejectShadyCode = true,
                Sources = new List<JobSource>
                {
                    new() { Path = sourcePath, OriginalPath = sourcePath },
                    new() { Path = apiProbePath, OriginalPath = apiProbePath }
                },
                References = new List<string>
                {
                    Path.Combine(managed, "mscorlib.dll"),
                    Path.Combine(managed, "System.dll"),
                    Path.Combine(managed, "netstandard.dll"),
                    Path.Combine(managed, "Assembly-CSharp.dll"),
                    Path.Combine(managed, "UnityEngine.CoreModule.dll"),
                    Path.Combine(managed, "UnityEngine.AudioModule.dll")
                }
            };

            Directory.CreateDirectory(Path.GetDirectoryName(job.OutputPath)!);
            var result = Program.Compile(job);
            if (!result.Ok || !File.Exists(job.OutputPath))
            {
                Console.Error.WriteLine("selftest: compile failed: " + (result.Message ?? result.Error));
                return 4;
            }

            var check = PeVerifier.Verify(job.OutputPath, job.AssemblyName, 8L * 1024 * 1024, true);
            if (!check.Ok)
            {
                Console.Error.WriteLine("selftest: PE check failed: " + check.Error);
                return 5;
            }

            try { Directory.Delete(dir, true); } catch { }
            Console.WriteLine("worker selftest OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("selftest: " + ex);
            return 6;
        }
    }

    internal static string? FindGameRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && current != null; i++)
        {
            if (File.Exists(Path.Combine(current.FullName, "People Playground_Data", "Managed", "mscorlib.dll")) &&
                File.Exists(Path.Combine(current.FullName, "People Playground.exe")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }
}
