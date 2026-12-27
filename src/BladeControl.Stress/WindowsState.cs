using System.Runtime.InteropServices;

namespace BladeControl.Stress;

/// <summary>What the signals ask Windows, or a stand-in for it.</summary>
internal interface IWindowsState
{
    /// <summary>Whether the laptop is on mains, or null when Windows does not say.</summary>
    bool? IsOnMains();

    /// <summary>
    /// Whether this user is at the screen and Windows is not locked, or null when Windows does not
    /// say.
    /// </summary>
    bool? IsUserThere();

    /// <summary>Whether the user signs out or Windows ends.</summary>
    bool IsEnding();

    /// <summary>
    /// Asks to be called before the laptop sleeps or hibernates, until this process ends.
    /// </summary>
    void ListenForSleep(Action goesToSleep);

    /// <summary>Asks to be called when the user signs out or Windows ends.</summary>
    void ListenForEnd(Action ends);
}

/// <summary>Asks the real Windows. None of it changes a setting or keeps the laptop awake.</summary>
internal sealed class WindowsState : IWindowsState
{
    private const byte OnMains = 1;
    private const byte OnBattery = 0;

    private const int CurrentSession = -1;
    private const int SessionInfoEx = 25;
    private const int SessionActive = 0;
    private const int SessionUnlocked = 1;
    private const int SessionLocked = 0;

    // WTSINFOEXW: the level, then what belongs to it, which begins on an 8-byte boundary with the
    // session, its state and its flags.
    private const int StateOffset = 12;
    private const int FlagsOffset = 16;
    private const int LeastBytes = 20;

    private const int ShuttingDown = 0x2000;

    private const uint DeviceNotifyCallback = 2;
    private const uint GoingToSleep = 4;
    private const uint ConsoleCloses = 2;

    /// <summary>So long the end is held up, which lets the guard stop the load and say so.</summary>
    private static readonly TimeSpan HoldsUpTheEnd = TimeSpan.FromSeconds(1);

    /// <summary>
    /// What Windows calls, kept until the process ends. A call to a function that is gone would end
    /// the process.
    /// </summary>
    private static readonly List<Delegate> Kept = [];

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint NotifyCallback(nint context, uint type, nint setting);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool ConsoleHandler(uint signal);

    public bool? IsOnMains() => !GetSystemPowerStatus(out PowerStatus status)
        ? null
        : status.AcLine switch
        {
            OnMains => true,
            OnBattery => false,
            _ => null
        };

    public bool? IsUserThere()
    {
        if (!WTSQuerySessionInformationW(
                IntPtr.Zero, CurrentSession, SessionInfoEx, out nint answer, out uint bytes))
        {
            return null;
        }

        try
        {
            if (bytes < LeastBytes || Marshal.ReadInt32(answer) != 1)
            {
                return null;
            }

            if (Marshal.ReadInt32(answer, StateOffset) != SessionActive)
            {
                return false;
            }

            return Marshal.ReadInt32(answer, FlagsOffset) switch
            {
                SessionUnlocked => true,
                SessionLocked => false,
                _ => null
            };
        }
        finally
        {
            WTSFreeMemory(answer);
        }
    }

    public bool IsEnding() => GetSystemMetrics(ShuttingDown) != 0;

    /// <remarks>
    /// When Windows refuses, a sleep is still noticed: the guard sees that it stood still.
    /// </remarks>
    public void ListenForSleep(Action goesToSleep)
    {
        NotifyCallback callback = (_, type, _) =>
        {
            if (type == GoingToSleep)
            {
                goesToSleep();
            }

            return 0;
        };
        Keep(callback);

        // DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS: the function, and a context that is not needed.
        nint recipient = Marshal.AllocHGlobal(2 * nint.Size);
        Marshal.WriteIntPtr(recipient, Marshal.GetFunctionPointerForDelegate(callback));
        Marshal.WriteIntPtr(recipient, nint.Size, 0);
        _ = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, recipient, out _);
    }

    public void ListenForEnd(Action ends)
    {
        ConsoleHandler handler = signal =>
        {
            if (signal >= ConsoleCloses)
            {
                ends();
                Thread.Sleep(HoldsUpTheEnd);
            }

            // Windows ends the process then.
            return false;
        };
        Keep(handler);
        _ = SetConsoleCtrlHandler(handler, add: true);
    }

    private static void Keep(Delegate called)
    {
        lock (Kept)
        {
            Kept.Add(called);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(
        ConsoleHandler handler,
        [MarshalAs(UnmanagedType.Bool)] bool add);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(
        nint server,
        int session,
        int question,
        out nint answer,
        out uint bytes);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(nint memory);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerRegisterSuspendResumeNotification(
        uint flags,
        nint recipient,
        out nint registrationHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        internal byte AcLine;
        internal byte BatteryFlag;
        internal byte BatteryPercent;
        internal byte SystemStatus;
        internal int BatteryLifeTime;
        internal int BatteryFullLifeTime;
    }
}
