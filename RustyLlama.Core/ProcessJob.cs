using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace RustyLlama;

// Windows closes this handle on app termination, including a crash, killing owned model processes.
internal sealed class ProcessJob : IDisposable
{
    private readonly SafeFileHandle handle;
    public ProcessJob()
    {
        handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new Win32Exception();
        var info = new ExtendedLimit { BasicLimitInformation = new BasicLimit { LimitFlags = 0x2000 } };
        if (!SetInformationJobObject(handle, 9, ref info, Marshal.SizeOf<ExtendedLimit>())) { handle.Dispose(); throw new Win32Exception(); }
    }
    public void Add(Process process)
    {
        if (!AssignProcessToJobObject(handle, process.Handle)) throw new Win32Exception();
    }
    private bool TryActive(out uint active)
    {
        active=0;
        if(handle.IsClosed||handle.IsInvalid)return false;
        if(!QueryInformationJobObject(handle,1,out var info,Marshal.SizeOf<BasicAccounting>(),out _))return false;
        active=info.ActiveProcesses;return true;
    }
    /// <summary>Retain the actual job handle through termination and prove no attached processes remain.
    /// Root process exit or merely closing KILL_ON_JOB_CLOSE is not sufficient for managed lease transfer.</summary>
    internal async Task<bool> TerminateAndWaitEmptyAsync(TimeSpan timeout)
    {
        try
        {
            if(!TryActive(out uint active))return false;
            if(active==0)return true;
            if(!TerminateJobObject(handle,1))return TryActive(out active)&&active==0;
            var clock=Stopwatch.StartNew();
            do
            {
                if(!TryActive(out active))return false;
                if(active==0)return true;
                await Task.Delay(50).ConfigureAwait(false);
            }while(clock.Elapsed<timeout);
            return TryActive(out active)&&active==0;
        }
        catch(Exception){return false;}
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicAccounting
    {
        public long TotalUserTime,TotalKernelTime,ThisPeriodTotalUserTime,ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount,TotalProcesses,ActiveProcesses,TotalTerminatedProcesses;
    }
    public void Dispose() => handle.Dispose();
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimit
    {
        public BasicLimit BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimit info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool QueryInformationJobObject(SafeFileHandle job,int infoClass,out BasicAccounting info,int size,out int written);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool TerminateJobObject(SafeFileHandle job,uint exitCode);
}
