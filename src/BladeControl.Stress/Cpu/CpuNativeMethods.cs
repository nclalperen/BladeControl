using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Stress.Cpu;

internal static class CpuNativeMethods
{
    internal const int RelationProcessorCore = 0;
    internal const int ErrorInsufficientBuffer = 122;
    internal const int ThreadPriorityLowest = -2;
    internal const int ProcessPowerThrottling = 4;
    internal const uint PowerThrottlingVersion = 1;
    internal const uint PowerThrottlingExecutionSpeed = 0x1;
    internal const uint CreateWaitableTimerHighResolution = 0x00000002;
    internal const uint TimerModifyState = 0x0002;
    internal const uint Synchronize = 0x00100000;

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetLogicalProcessorInformationEx(
        int relationshipType,
        [Out] byte[]? buffer,
        ref uint returnedLength);

    // These two return fixed stand-ins that need no closing.
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int GetThreadPriority(IntPtr thread);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetThreadGroupAffinity(
        IntPtr thread,
        ref GroupAffinity affinity,
        IntPtr previousAffinity);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetProcessInformation(
        IntPtr process,
        int informationClass,
        ref ProcessPowerThrottlingState information,
        uint informationSize);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern SafeWaitHandle CreateWaitableTimerExW(
        IntPtr attributes,
        IntPtr name,
        uint flags,
        uint desiredAccess);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWaitableTimer(
        SafeWaitHandle timer,
        ref long dueTime,
        int period,
        IntPtr completionRoutine,
        IntPtr completionArgument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);
}

// Six reserved bytes follow, which have to be 0.
[StructLayout(LayoutKind.Sequential, Size = 16)]
internal struct GroupAffinity
{
    internal nuint Mask;
    internal ushort Group;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessPowerThrottlingState
{
    internal uint Version;
    internal uint ControlMask;
    internal uint StateMask;
}
