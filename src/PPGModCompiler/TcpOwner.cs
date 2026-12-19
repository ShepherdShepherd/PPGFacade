using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace PPGModCompiler;

/// <summary>
/// Resolves the process that owns the loopback TCP connection used by the game.
/// The compiler is started with the game's PID as its only argument; a connection
/// is only served when its owning PID matches, so another local program cannot
/// drive the compiler as a confused deputy.
/// </summary>
internal static class TcpOwner
{
    private const int ErrorInsufficientBuffer = 122;
    private const int MibTcpStateEstablished = 5;

    public static bool TryGetOwningPid(string ipPort, int serverPort, out int pid)
    {
        pid = 0;
        if (!TryParseEndpoint(ipPort, out var address, out var clientPort)) return false;

        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (Query(address.AddressFamily, clientPort, serverPort, out pid)) return true;
            Thread.Sleep(40);
        }

        return false;
    }

    private static bool TryParseEndpoint(string ipPort, out IPAddress address, out int port)
    {
        address = IPAddress.None;
        port = 0;
        if (string.IsNullOrWhiteSpace(ipPort)) return false;

        string host;
        string portText;
        if (ipPort[0] == '[')
        {
            var end = ipPort.IndexOf(']');
            if (end < 0) return false;
            host = ipPort.Substring(1, end - 1);
            var colon = ipPort.IndexOf(':', end);
            if (colon < 0) return false;
            portText = ipPort.Substring(colon + 1);
        }
        else
        {
            var colon = ipPort.LastIndexOf(':');
            if (colon <= 0) return false;
            host = ipPort.Substring(0, colon);
            portText = ipPort.Substring(colon + 1);
        }

        if (!IPAddress.TryParse(host, out var parsed)) return false;
        if (!int.TryParse(portText, out port) || port is < 1 or > 65535) return false;
        address = parsed;
        return true;
    }

    private static bool Query(AddressFamily family, int clientPort, int serverPort, out int pid)
    {
        pid = 0;
        var af = family == AddressFamily.InterNetworkV6 ? 23 : 2;
        var buffer = IntPtr.Zero;
        try
        {
            var size = 0;
            var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 5, 0);
            if (result != ErrorInsufficientBuffer || size <= 0) return false;

            buffer = Marshal.AllocHGlobal(size);
            result = GetExtendedTcpTable(buffer, ref size, false, af, 5, 0);
            if (result != 0) return false;

            var count = Marshal.ReadInt32(buffer);
            var rowSize = family == AddressFamily.InterNetworkV6 ? 56 : 24;
            var row = IntPtr.Add(buffer, 4);

            for (var i = 0; i < count; i++, row = IntPtr.Add(row, rowSize))
            {
                var state = Marshal.ReadInt32(row);
                if (state != MibTcpStateEstablished) continue;

                int localPort;
                int remotePort;
                uint owner;
                if (family == AddressFamily.InterNetworkV6)
                {
                    localPort = ReadPort(Marshal.ReadInt32(row, 24));
                    remotePort = ReadPort(Marshal.ReadInt32(row, 48));
                    owner = (uint)Marshal.ReadInt32(row, 52);
                }
                else
                {
                    localPort = ReadPort(Marshal.ReadInt32(row, 8));
                    remotePort = ReadPort(Marshal.ReadInt32(row, 16));
                    owner = (uint)Marshal.ReadInt32(row, 20);
                }

                if (localPort == clientPort && remotePort == serverPort)
                {
                    pid = unchecked((int)owner);
                    return pid > 0;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
    }

    private static int ReadPort(int raw)
    {
        return (ushort)IPAddress.NetworkToHostOrder((short)(raw & 0xFFFF));
    }

    public static bool IsGameProcess(int pid, out string? path)
    {
        return IsGameProcess(pid, null, out path, out _);
    }

    public static bool IsGameProcess(int pid, string? expectedPath, out string? path, out string detail)
    {
        path = null;
        detail = string.Empty;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                detail = "process has exited";
                return false;
            }

            try
            {
                path = process.MainModule?.FileName;
            }
            catch (Exception ex)
            {
                detail = "MainModule failed: " + ex.Message;
                path = null;
            }

            var name = string.Empty;
            try
            {
                name = process.ProcessName;
            }
            catch (Exception ex)
            {
                detail += " ProcessName failed: " + ex.Message;
            }

            if (!string.IsNullOrEmpty(path))
            {
                if (expectedPath != null &&
                    !string.Equals(Path.GetFullPath(path), Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase))
                {
                    detail = $"path mismatch: {path} != {expectedPath}";
                    return false;
                }

                return path.EndsWith("People Playground.exe", StringComparison.OrdinalIgnoreCase);
            }

            detail += $" name={name}";
            return name.Equals("People Playground", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr tcpTable, ref int size, bool order, int af, int tableClass, uint reserved);
}
