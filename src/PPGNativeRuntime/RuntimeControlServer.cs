using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PPGNativeRuntime
{
    internal sealed class RuntimeWorkItem
    {
        public string Raw;
        public string Response;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
    }

    internal sealed class RuntimeControlServer : IDisposable
    {
        private readonly int _port;
        private readonly string _token;
        private readonly RuntimeCommands _commands;
        private readonly ConcurrentQueue<RuntimeWorkItem> _pending = new ConcurrentQueue<RuntimeWorkItem>();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;

        internal RuntimeControlServer(int port, string token, RuntimeCommands commands)
        {
            _port = port;
            _token = token;
            _commands = commands;
        }

        internal void Start()
        {
            if (_running) return;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "PPGRuntime.Control" };
            _acceptThread.Start();
            RuntimeLog.Write("control server listening on 127.0.0.1:" + _port);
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
                catch (Exception ex) { RuntimeLog.Write("control accept failed: " + ex.Message); }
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
                        string rejection = CheckToken(line);
                        if (rejection != null)
                        {
                            writer.WriteLine(Error(null, rejection));
                            continue;
                        }
                        var item = new RuntimeWorkItem { Raw = line };
                        _pending.Enqueue(item);
                        if (!item.Done.Wait(TimeSpan.FromSeconds(30))) item.Response = Error(null, "Timed out waiting for the game main thread.");
                        writer.WriteLine(item.Response ?? Error(null, "No response was produced."));
                    }
                }
            }
        }

        private string CheckToken(string line)
        {
            try
            {
                var request = JObject.Parse(line);
                return string.Equals(request.Value<string>("token"), _token, StringComparison.Ordinal) ? null : "Invalid runtime token.";
            }
            catch
            {
                return "Malformed request JSON.";
            }
        }

        internal void Pump()
        {
            for (var i = 0; i < 8; i++)
            {
                if (!_pending.TryDequeue(out var item)) return;
                string id = null;
                try
                {
                    var request = JObject.Parse(item.Raw);
                    id = request["id"]?.ToString();
                    var command = request.Value<string>("command");
                    var args = request["args"] as JObject ?? new JObject();
                    var result = _commands.Execute(command, args);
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

        private static string Error(string id, string message)
        {
            return new JObject { ["id"] = id ?? string.Empty, ["ok"] = false, ["error"] = message ?? "Unknown runtime error." }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            _listener = null;
            while (_pending.TryDequeue(out var item))
            {
                item.Response = Error(null, "Runtime is shutting down.");
                item.Done.Set();
            }
        }
    }
}
