using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Stress.Cpu;

/// <summary>What the processor load needs from Windows.</summary>
internal interface ICpuPlatform
{
    /// <summary>The physical cores, or null when Windows does not say.</summary>
    IReadOnlyList<CpuCore>? ReadCores();

    /// <summary>Tells Windows not to slow this process down to save power.</summary>
    bool KeepFullSpeed();

    /// <summary>Gives the calling thread the lowest priority.</summary>
    void LowerPriority();

    /// <summary>Asks Windows whether the calling thread has the lowest priority.</summary>
    bool HasLowestPriority();

    /// <summary>Keeps the calling thread on one logical processor.</summary>
    bool Pin(CpuPlace place);

    /// <summary>Makes the pauses of one thread. They end at once when <paramref name="stop"/> is set.</summary>
    ICpuPause CreatePause(WaitHandle stop);
}

/// <summary>The pauses of one thread.</summary>
internal interface ICpuPause : IDisposable
{
    /// <summary>Waits this long, or until the load is told to stop. Creates nothing.</summary>
    void Wait(TimeSpan time);
}

/// <summary>Asks and tells the real Windows. None of it needs administrator rights.</summary>
internal sealed class WindowsCpuPlatform : ICpuPlatform
{
    public IReadOnlyList<CpuCore>? ReadCores()
    {
        // The answer is laid out differently in a 32-bit process.
        if (!Environment.Is64BitProcess)
        {
            return null;
        }

        uint length = 0;
        if (CpuNativeMethods.GetLogicalProcessorInformationEx(
                CpuNativeMethods.RelationProcessorCore, null, ref length)
            || Marshal.GetLastPInvokeError() != CpuNativeMethods.ErrorInsufficientBuffer)
        {
            return null;
        }

        var answer = new byte[length];
        return CpuNativeMethods.GetLogicalProcessorInformationEx(
            CpuNativeMethods.RelationProcessorCore, answer, ref length)
            ? CpuPlaces.Read(answer.AsSpan(0, (int)length))
            : null;
    }

    public bool KeepFullSpeed()
    {
        // Named in the mask and not in the state: switched off, whatever Windows would choose.
        var state = new ProcessPowerThrottlingState
        {
            Version = CpuNativeMethods.PowerThrottlingVersion,
            ControlMask = CpuNativeMethods.PowerThrottlingExecutionSpeed,
            StateMask = 0
        };
        return CpuNativeMethods.SetProcessInformation(
            CpuNativeMethods.GetCurrentProcess(),
            CpuNativeMethods.ProcessPowerThrottling,
            ref state,
            (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
    }

    public void LowerPriority() => Thread.CurrentThread.Priority = ThreadPriority.Lowest;

    // Not Thread.Priority: that may only repeat what was asked for.
    public bool HasLowestPriority() =>
        CpuNativeMethods.GetThreadPriority(CpuNativeMethods.GetCurrentThread())
            == CpuNativeMethods.ThreadPriorityLowest;

    public bool Pin(CpuPlace place)
    {
        var affinity = new GroupAffinity
        {
            Mask = (nuint)(1UL << place.Processor),
            Group = place.Group
        };
        return CpuNativeMethods.SetThreadGroupAffinity(
            CpuNativeMethods.GetCurrentThread(), ref affinity, IntPtr.Zero);
    }

    public ICpuPause CreatePause(WaitHandle stop) => new WindowsCpuPause(stop);
}

/// <summary>Pauses with a timer that is exact by itself.</summary>
/// <remarks>
/// An ordinary wait ends up to 16 ms late, which is longer than the work in a round at low
/// strength. The other cure, a finer clock for the whole process, is not needed with this timer.
/// </remarks>
internal sealed class WindowsCpuPause : ICpuPause
{
    // If the timer should ever stay silent, the thread still looks at the permission again.
    private static readonly TimeSpan Reserve = TimeSpan.FromMilliseconds(100);

    private readonly EventWaitHandle _timer;
    private readonly WaitHandle[] _either;

    internal WindowsCpuPause(WaitHandle stop)
    {
        SafeWaitHandle handle = CpuNativeMethods.CreateWaitableTimerExW(
            IntPtr.Zero,
            IntPtr.Zero,
            CpuNativeMethods.CreateWaitableTimerHighResolution,
            CpuNativeMethods.TimerModifyState | CpuNativeMethods.Synchronize);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        _timer = new EventWaitHandle(false, EventResetMode.AutoReset);
        _timer.SafeWaitHandle.Dispose();
        _timer.SafeWaitHandle = handle;
        _either = [stop, _timer];
    }

    public void Wait(TimeSpan time)
    {
        // Negative: from now on, in units of 100 ns.
        long due = -time.Ticks;
        if (!CpuNativeMethods.SetWaitableTimer(
                _timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, resume: false))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        _ = WaitHandle.WaitAny(_either, time + Reserve);
    }

    public void Dispose() => _timer.Dispose();
}
