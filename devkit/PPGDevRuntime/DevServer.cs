using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PPGDevRuntime
{
    internal sealed class WorkItem
    {
        public string Raw;
        public string Response;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
    }

    /// <summary>Loopback, newline-delimited JSON bridge. Socket threads only marshal work to Update().</summary>
    internal sealed class DevServer : IDisposable
    {
        private readonly int _port;
        private readonly CommandRouter _router;
        private readonly ConcurrentQueue<WorkItem> _pending = new ConcurrentQueue<WorkItem>();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        public DevServer(int port, CommandRouter router)
        {
            _port = port;
            _router = router;
        }

        public int Port => _port;
        public bool IsRunning => _running;

        public void Start()
        {
            if (_running) return;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "PPGDevRuntime.Accept" };
            _acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch (SocketException)
                {
                    if (_running) Thread.Sleep(50);
                }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (Plugin.Instance != null) Plugin.Instance.Log("bridge accept failed: " + ex.Message);
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.NoDelay = true;
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 16384, true))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 16384, true) { AutoFlush = true, NewLine = "\n" })
                {
                    string line;
                    while (_running && (line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        var item = new WorkItem { Raw = line };
                        _pending.Enqueue(item);
                        if (!item.Done.Wait(TimeSpan.FromSeconds(20)))
                        {
                            item.Response = Error(null, "Timed out waiting for the Unity main thread.");
                        }
                        writer.WriteLine(item.Response ?? Error(null, "No response was produced."));
                    }
                }
            }
        }

        public void Pump()
        {
            for (int i = 0; i < 8; i++)
            {
                if (!_pending.TryDequeue(out var item)) return;
                string id = null;
                try
                {
                    var request = JObject.Parse(item.Raw);
                    id = request["id"]?.ToString();
                    var command = request.Value<string>("command");
                    var args = request["args"] as JObject ?? new JObject();
                    var result = _router.Execute(command, args);
                    item.Response = new JObject { ["id"] = id ?? string.Empty, ["ok"] = true, ["result"] = result ?? new JObject() }.ToString(Newtonsoft.Json.Formatting.None);
                }
                catch (Exception ex)
                {
                    item.Response = Error(id, ex.Message);
                }
                finally
                {
                    item.Done.Set();
                }
            }
        }

        public string ExecuteDirect(string command, JObject args, out bool ok)
        {
            try
            {
                var result = _router.Execute(command, args);
                ok = true;
                return new JObject { ["ok"] = true, ["result"] = result ?? new JObject() }.ToString(Newtonsoft.Json.Formatting.Indented);
            }
            catch (Exception ex)
            {
                ok = false;
                return new JObject { ["ok"] = false, ["error"] = ex.Message }.ToString(Newtonsoft.Json.Formatting.Indented);
            }
        }

        private static string Error(string id, string message)
        {
            return new JObject { ["id"] = id ?? string.Empty, ["ok"] = false, ["error"] = message ?? "Unknown developer runtime error." }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            _listener = null;
            while (_pending.TryDequeue(out var item))
            {
                item.Response = Error(null, "Developer runtime is shutting down.");
                item.Done.Set();
            }
        }
    }
}
