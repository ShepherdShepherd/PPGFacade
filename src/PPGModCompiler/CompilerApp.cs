using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using ModModels;
using Newtonsoft.Json;
using PPGModCompiler.Shared;
using WatsonTcp;

namespace PPGModCompiler;

internal sealed class CompilerApp : IDisposable
{
    private readonly int _gamePid;
    private readonly string _baseDir;
    private readonly string _gameRoot;
    private readonly CompilerSettings _settings;
    private readonly CompilerLogger _log;
    private readonly WorkerRunner _worker;
    private readonly BlockingCollection<Incoming> _queue = new(new ConcurrentQueue<Incoming>(), 8);
    private readonly ManualResetEventSlim _quit = new(false);
    private readonly HashSet<string> _allowedEndpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _allowedGate = new();

    private WatsonTcpServer? _server;
    private readonly List<Thread> _consumers = new();
    private Thread? _monitor;

    private sealed record Incoming(string IpPort, byte[] Data);

    public CompilerApp(int gamePid)
    {
        _gamePid = gamePid;
        _baseDir = AppContext.BaseDirectory.TrimEnd('\\');
        _gameRoot = Path.GetFullPath(Path.Combine(_baseDir, ".."));
        _settings = CompilerSettings.Load(Path.Combine(_baseDir, "config.json"), out var warning);
        _log = new CompilerLogger(_baseDir);
        if (!string.IsNullOrEmpty(warning)) _log.Warn(warning);
        _worker = new WorkerRunner(_settings, _log, _gameRoot);
    }

    public int Run()
    {
        try
        {
            _log.Info($"PPGFacade compiler starting (pid {Environment.ProcessId}, game pid {_gamePid})");
            _log.Info($"game root: {_gameRoot}");

            if (!File.Exists(Path.Combine(_gameRoot, "People Playground.exe")))
            {
                _log.Error("People Playground.exe not found; refusing to run");
                return 10;
            }

            if (!Directory.Exists(Path.Combine(_gameRoot, "Mods")) ||
                !Directory.Exists(Path.Combine(_gameRoot, "CompiledMods")) ||
                !Directory.Exists(Path.Combine(_gameRoot, "People Playground_Data", "Managed")))
            {
                _log.Error("game directory layout is incomplete; refusing to run");
                return 11;
            }

            if (!_settings.IsLoopbackHost())
            {
                _log.Error("Hostname must be a loopback address; refusing to listen publicly");
                return 12;
            }

            if (!File.Exists(_worker.WorkerPath))
            {
                _log.Error("worker executable missing: " + _worker.WorkerPath);
                return 13;
            }

            if (_settings.VerifyFileHashes && !IntegrityCheck.Verify(_baseDir, out var integrityError))
            {
                _log.Error("integrity check failed: " + integrityError);
                return 14;
            }

            string? gamePath = null;
            var expectedGamePath = Path.Combine(_gameRoot, "People Playground.exe");
            if (_gamePid > 0 && !TcpOwner.IsGameProcess(_gamePid, expectedGamePath, out gamePath, out var processDetail))
            {
                // A stale/incorrect PID must not stop the compiler: the connection-owner
                // check below still binds every compile request to a real game process.
                _log.Warn($"could not verify game pid {_gamePid} ({processDetail}); continuing with connection-owner validation");
            }
            else if (_gamePid > 0)
            {
                _log.Info("serving game process: " + gamePath);
            }
            _server = new WatsonTcpServer(_settings.Hostname, _settings.Port);
            _server.Settings.Logger += (severity, message) =>
            {
                if (severity is Severity.Warn or Severity.Error or Severity.Alert or Severity.Critical)
                {
                    _log.Warn("watson: " + message);
                }
            };

            _server.Callbacks.SyncRequestReceived = request =>
            {
                if (!AllowConnection(request.IpPort))
                {
                    return new SyncResponse(request, "denied");
                }

                return new SyncResponse(request, "ok");
            };

            _server.Events.ClientConnected += (_, e) => _log.Info("client connected: " + e.IpPort);
            _server.Events.ClientDisconnected += (_, e) => _log.Info("client disconnected: " + e.IpPort);
            _server.Events.MessageReceived += (_, e) => OnMessage(e.IpPort, e.Data);
            _server.Events.ExceptionEncountered += (_, e) => _log.Error("watson exception: " + e.Exception);

            _server.Start();
            _log.Info($"listening on {_settings.Hostname}:{_settings.Port}");

            for (var i = 0; i < _settings.MaxParallelCompilations; i++)
            {
                var consumer = new Thread(ConsumeLoop) { IsBackground = true, Name = "compile-consumer-" + i };
                _consumers.Add(consumer);
                consumer.Start();
            }

            if (_gamePid > 0 && _settings.ShutdownWhenGameNotFound)
            {
                _monitor = new Thread(MonitorGame) { IsBackground = true, Name = "game-monitor" };
                _monitor.Start();
            }

            _quit.Wait();
            _log.Info("shutdown requested");
            return 0;
        }
        catch (Exception ex)
        {
            _log.Error("fatal: " + ex);
            return 20;
        }
        finally
        {
            Shutdown();
        }
    }

    private void OnMessage(string ipPort, byte[] data)
    {
        try
        {
            if (!AllowConnection(ipPort))
            {
                _log.Warn("dropped message from unverified endpoint " + ipPort);
                return;
            }

            if (data.Length > _settings.MaxMessageBytes)
            {
                _log.Warn($"dropped oversized message ({data.Length} bytes) from {ipPort}");
                return;
            }

            if (!_queue.TryAdd(new Incoming(ipPort, data)))
            {
                _log.Warn("compile queue is full; dropping request");
            }
        }
        catch (Exception ex)
        {
            _log.Error("OnMessage: " + ex.Message);
        }
    }

    private bool AllowConnection(string ipPort)
    {
        if (_gamePid <= 0) return true;

        lock (_allowedGate)
        {
            if (_allowedEndpoints.Contains(ipPort)) return true;
        }

        if (TcpOwner.TryGetOwningPid(ipPort, _settings.Port, out var pid) && pid > 0)
        {
            var expectedGame = Path.Combine(_gameRoot, "People Playground.exe");
            if (pid == _gamePid)
            {
                lock (_allowedGate) _allowedEndpoints.Add(ipPort);
                return true;
            }

            // The PID passed on the command line can be stale (launcher/relaunch).
            // Accept a connection only when its owner really is this game's executable.
            if (TcpOwner.IsGameProcess(pid, expectedGame, out _, out _))
            {
                _log.Warn($"connection owner pid {pid} differs from announced pid {_gamePid}; accepting verified game process");
                lock (_allowedGate) _allowedEndpoints.Add(ipPort);
                return true;
            }
        }

        _log.Warn($"connection {ipPort} does not belong to game pid {_gamePid}");
        return false;
    }

    private void ConsumeLoop()
    {
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                if (_quit.IsSet) break;
                try
                {
                    Handle(item);
                }
                catch (Exception ex)
                {
                    _log.Error("handle failed: " + ex);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("consumer stopped: " + ex.Message);
        }
    }

    private void Handle(Incoming item)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(item.Data);
        }
        catch (Exception ex)
        {
            _log.Warn("message is not valid UTF-8: " + ex.Message);
            return;
        }

        if (text == ModModels.Constants.QuitMessage || text.Trim() == "quit")
        {
            _quit.Set();
            return;
        }

        if (!text.TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            // WatsonTcp handshake chatter ("hoe is het nou ...") is not a compile request.
            return;
        }

        ModCompileInstructions instructions;
        try
        {
            var serializerSettings = new JsonSerializerSettings
            {
                MaxDepth = 32,
                TypeNameHandling = TypeNameHandling.None,
                DateParseHandling = DateParseHandling.None,
                MissingMemberHandling = MissingMemberHandling.Ignore,
                FloatParseHandling = FloatParseHandling.Double
            };

            instructions = JsonConvert.DeserializeObject<ModCompileInstructions>(text, serializerSettings);
        }
        catch (Exception ex)
        {
            _log.Warn("malformed compile request: " + ex.Message);
            return;
        }

        var started = Stopwatch.StartNew();
        if (!RequestValidator.Validate(instructions, _gameRoot, _settings, out var request, out var error))
        {
            _log.Warn($"rejected request {instructions.ID}: {error}");
            Reply(item.IpPort, instructions.ID, CompilationState.Error, error, suspicious: false);
            Audit(null, instructions, started, false, false, error);
            return;
        }

        _log.Info($"compiling {Path.GetFileName(request.OutputPath)} ({request.Sources.Count} files, {request.TotalBytes} bytes, shady-check={request.RejectShadyCode})");
        var outcome = _worker.Run(request);

        if (outcome.Ok)
        {
            foreach (var binding in outcome.Bindings) _log.Info("contract " + binding.Contract + " -> " + binding.Implementation + " (" + binding.Evidence + ")");
            Reply(item.IpPort, instructions.ID, CompilationState.Success, "adapter-sha256:" + outcome.AdapterSha256, suspicious: false);
            _log.Info($"success {Path.GetFileName(request.OutputPath)} in {started.ElapsedMilliseconds} ms");
        }
        else
        {
            var message = outcome.Message ?? outcome.Error ?? "Compilation failed.";
            Reply(item.IpPort, instructions.ID, CompilationState.Error, message, outcome.Suspicious);
            _log.Warn($"failed {Path.GetFileName(request.OutputPath)}: {Truncate(message, 500)}");
        }

        Audit(request, instructions, started, outcome.Ok, outcome.Suspicious, outcome.Message ?? outcome.Error);
    }

    private void Reply(string ipPort, int id, CompilationState state, string message, bool suspicious)
    {
        try
        {
            var reply = new CompilerReply
            {
                ID = id,
                State = state,
                Message = message ?? string.Empty,
                Suspicious = suspicious
            };

            var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(reply));
            if (_server != null && !_server.Send(ipPort, bytes))
            {
                _log.Warn("failed to send reply to " + ipPort);
            }
        }
        catch (Exception ex)
        {
            _log.Error("reply failed: " + ex.Message);
        }
    }

    private void Audit(ValidatedRequest? request, ModCompileInstructions instructions, Stopwatch started, bool ok, bool suspicious, string? message)
    {
        try
        {
            _log.Audit(new
            {
                time = DateTimeOffset.Now,
                id = instructions.ID,
                output = request?.OutputPath ?? instructions.OutputFileName,
                sources = request?.Sources.Count ?? instructions.Paths?.Length ?? 0,
                bytes = request?.TotalBytes ?? 0,
                rejectShadyCode = request?.RejectShadyCode ?? instructions.RejectShadyCode,
                ok,
                suspicious,
                elapsedMs = started.ElapsedMilliseconds,
                message = Truncate(message ?? string.Empty, 1000)
            });
        }
        catch
        {
        }
    }

    private void MonitorGame()
    {
        while (!_quit.IsSet)
        {
            try
            {
                using var process = Process.GetProcessById(_gamePid);
                if (process.HasExited)
                {
                    _log.Info("game process exited; shutting down");
                    _quit.Set();
                    return;
                }
            }
            catch
            {
                _log.Info("game process no longer exists; shutting down");
                _quit.Set();
                return;
            }

            _quit.Wait(1000);
        }
    }

    private void Shutdown()
    {
        try { _queue.CompleteAdding(); } catch { }
        foreach (var consumer in _consumers)
        {
            try { consumer.Join(TimeSpan.FromSeconds(30)); } catch { }
        }
        try { _server?.Stop(); } catch { }
        try { _server?.Dispose(); } catch { }
        _server = null;
        try { _quit.Dispose(); } catch { }
    }

    public void Dispose() => Shutdown();

    private static string Truncate(string value, int max)
    {
        return value.Length <= max ? value : value.Substring(0, max) + "...";
    }
}
