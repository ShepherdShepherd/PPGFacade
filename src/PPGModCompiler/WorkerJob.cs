using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PPGModCompiler;

/// <summary>
/// A Windows job object with hard CPU, memory and process-count limits. The worker
/// process is placed inside it so a pathological or malicious source can only burn
/// the resources we allow, and is killed as soon as the job handle is closed.
/// </summary>
internal sealed class WorkerJob : IDisposable
{
    private IntPtr _handle;

    private WorkerJob(IntPtr handle) => _handle = handle;

    public static WorkerJob? Create(int cpuSeconds, long memoryBytes, out string? error)
    {
        error = null;
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            error = "CreateJobObject failed: " + Marshal.GetLastWin32Error();
            return null;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags =
            JobObjectLimitFlags.KillOnJobClose |
            JobObjectLimitFlags.DieOnUnhandledException |
            JobObjectLimitFlags.ProcessTime |
            JobObjectLimitFlags.JobMemory |
            JobObjectLimitFlags.ProcessMemory |
            JobObjectLimitFlags.ActiveProcess;

        info.BasicLimitInformation.PerProcessUserTimeLimit = cpuSeconds * 10_000_000L;
        // Some Windows builds reject JOB_OBJECT_LIMIT_JOB_MEMORY unless a process
        // limit is supplied as well, so cap both.
        info.ProcessMemoryLimit = new UIntPtr((ulong)memoryBytes);
        info.JobMemoryLimit = new UIntPtr((ulong)memoryBytes);
        info.BasicLimitInformation.ActiveProcessLimit = 1;

        var length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var pointer = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            if (!SetInformationJobObject(handle, JobObjectInfoType.ExtendedLimitInformation, pointer, (uint)length))
            {
                error = "SetInformationJobObject failed: " + Marshal.GetLastWin32Error();
                CloseHandle(handle);
                return null;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        return new WorkerJob(handle);
    }

    public bool Assign(Process process, out string? error)
    {
        error = null;
        if (_handle == IntPtr.Zero)
        {
            error = "job handle is closed";
            return false;
        }

        try
        {
            if (!AssignProcessToJobObject(_handle, process.Handle))
            {
                error = "AssignProcessToJobObject failed: " + Marshal.GetLastWin32Error();
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void Terminate()
    {
        if (_handle != IntPtr.Zero)
        {
            TerminateJobObject(_handle, 1);
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public JobObjectLimitFlags LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private enum JobObjectInfoType
    {
        ExtendedLimitInformation = 9
    }

    [Flags]
    private enum JobObjectLimitFlags : uint
    {
        ProcessTime = 0x00000002,
        ActiveProcess = 0x00000008,
        JobMemory = 0x00000100,
        ProcessMemory = 0x00000200,
        DieOnUnhandledException = 0x00000400,
        KillOnJobClose = 0x00002000
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, JobObjectInfoType infoType, IntPtr info, uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
