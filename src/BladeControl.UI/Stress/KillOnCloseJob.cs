using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.UI.Stress;

/// <summary>Ends a process together with this one, whatever ends this one.</summary>
/// <remarks>
/// Windows ends everything in the job when its last handle closes. This is the only handle, and no
/// child inherits it.
/// </remarks>
internal sealed class KillOnCloseJob : IDisposable
{
    private const int ExtendedLimits = 9;
    private const uint KillOnClose = 0x2000;

    private readonly JobHandle _job;

    internal KillOnCloseJob()
    {
        _job = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (_job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var limits = new JobLimits { Flags = KillOnClose };
        if (!SetInformationJobObject(
                _job, ExtendedLimits, ref limits, (uint)Marshal.SizeOf<JobLimits>()))
        {
            int error = Marshal.GetLastPInvokeError();
            _job.Dispose();
            throw new Win32Exception(error);
        }
    }

    internal void Add(Process process)
    {
        if (!AssignProcessToJobObject(_job, process.SafeHandle))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    internal void EndAll()
    {
        if (!_job.IsClosed)
        {
            _ = TerminateJobObject(_job, 1);
        }
    }

    public void Dispose() => _job.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern JobHandle CreateJobObjectW(IntPtr attributes, IntPtr name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        JobHandle job,
        int informationClass,
        ref JobLimits information,
        uint length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(JobHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(JobHandle job, uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public JobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION. Everything but the flags stays 0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        internal long ProcessTime;
        internal long JobTime;
        internal uint Flags;
        internal nuint LeastWorkingSet;
        internal nuint MostWorkingSet;
        internal uint MostProcesses;
        internal nuint Affinity;
        internal uint PriorityClass;
        internal uint SchedulingClass;
        internal ulong Reads;
        internal ulong Writes;
        internal ulong Others;
        internal ulong BytesRead;
        internal ulong BytesWritten;
        internal ulong BytesOther;
        internal nuint ProcessMemory;
        internal nuint JobMemory;
        internal nuint PeakProcessMemory;
        internal nuint PeakJobMemory;
    }
}
