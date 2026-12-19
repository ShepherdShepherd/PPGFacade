using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Doorstop
{
    public static class Entrypoint
    {
        private static int _started;

        public static void Start()
        {
            var directory = Path.GetDirectoryName(typeof(Entrypoint).Assembly.Location);
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => Resolve(directory, args.Name);
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            StartIfReady(directory);
        }

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs e)
        {
            if (e.LoadedAssembly.GetName().Name == "Assembly-CSharp")
            {
                StartIfReady(Path.GetDirectoryName(typeof(Entrypoint).Assembly.Location));
            }
        }

        private static void StartIfReady(string directory)
        {
            if (AppDomain.CurrentDomain.GetAssemblies().All(a => a.GetName().Name != "Assembly-CSharp")) return;
            if (System.Threading.Interlocked.Exchange(ref _started, 1) != 0) return;
            try
            {
                var runtime = Assembly.LoadFrom(Path.Combine(directory, "PPGNativeRuntime.dll"));
                runtime.GetType("PPGNativeRuntime.RuntimeEntry", true).GetMethod("Initialize").Invoke(null, null);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(directory, "bootstrap-error.log"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine);
            }
        }

        private static Assembly Resolve(string directory, string name)
        {
            try
            {
                var file = Path.Combine(directory, new AssemblyName(name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
