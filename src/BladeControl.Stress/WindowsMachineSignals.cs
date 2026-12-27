namespace BladeControl.Stress;

/// <summary>Hears of battery, sleep, a locked Windows and a sign-out.</summary>
/// <remarks>
/// A thread of its own asks Windows once a second, so the guard never waits for an answer. What is
/// not known, or no longer new, speaks against a test.
/// </remarks>
public sealed class WindowsMachineSignals : IMachineSignals, IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    /// <summary>An answer older than this says nothing any more.</summary>
    internal static readonly TimeSpan CountsFor = TimeSpan.FromSeconds(3);

    private readonly IWindowsState _windows;
    private readonly TimeProvider _clock;
    private readonly bool? _graphicsRescueOff;

    // Never disposed: the thread may still wait for it.
    private readonly ManualResetEvent _end = new(false);

    private volatile Look? _newest;
    private volatile bool _sleeps;
    private volatile bool _ends;

    internal WindowsMachineSignals(
        IWindowsState windows,
        TimeProvider clock,
        bool? graphicsRescueOff)
    {
        _windows = windows;
        _clock = clock;
        _graphicsRescueOff = graphicsRescueOff;
        windows.ListenForSleep(() => _sleeps = true);
        windows.ListenForEnd(() => _ends = true);
        LookNow();
    }

    /// <param name="graphicsRescueOff">
    /// Whether Windows would not free a graphics card that hangs, or null when it is not known.
    /// </param>
    public static WindowsMachineSignals Start(bool? graphicsRescueOff)
    {
        var signals = new WindowsMachineSignals(
            new WindowsState(), TimeProvider.System, graphicsRescueOff);
        new Thread(signals.KeepLooking)
        {
            IsBackground = true,
            Name = "BladeControl Windows signals"
        }.Start();
        return signals;
    }

    /// <inheritdoc/>
    public MachineSignals Read()
    {
        Look? look = _newest is { } newest && _clock.GetElapsedTime(newest.At) < CountsFor
            ? newest
            : null;
        return new MachineSignals(
            OnBattery: look?.IsOnMains != true,
            Sleeps: _sleeps,
            Locked: look?.IsUserThere != true,
            SigningOut: _ends,
            GraphicsRescueOff: _graphicsRescueOff);
    }

    public void Dispose() => _end.Set();

    /// <summary>Asks Windows once. What it does not answer stays unknown.</summary>
    internal void LookNow()
    {
        // The time before the questions: an answer is as old as its question.
        long at = _clock.GetTimestamp();
        _newest = new Look(at, Ask(_windows.IsOnMains), Ask(_windows.IsUserThere));
        if (Ask(() => _windows.IsEnding()) == true)
        {
            _ends = true;
        }
    }

    private void KeepLooking()
    {
        while (!_end.WaitOne(Interval))
        {
            LookNow();
        }
    }

    private static bool? Ask(Func<bool?> question)
    {
        try
        {
            return question();
        }
        catch (Exception)
        {
            // Out of the thread it would end the process.
            return null;
        }
    }

    private sealed record Look(long At, bool? IsOnMains, bool? IsUserThere);
}
