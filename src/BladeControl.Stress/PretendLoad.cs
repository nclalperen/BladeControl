namespace BladeControl.Stress;

/// <summary>Does everything that a load promises, and no work.</summary>
/// <remarks>For a dry run, in which the guard checks and watches as always.</remarks>
public sealed class PretendLoad : IStressLoad
{
    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private readonly LoadPermission _permission;
    private bool _started;
    private long _workDone;
    private long _lastWorkAt;

    public PretendLoad(TimeProvider clock)
    {
        _clock = clock;
        _permission = new LoadPermission(clock);
    }

    /// <summary>The strength that a real load would have now.</summary>
    internal int Strength => _permission.Strength;

    /// <summary>Each look counts as one piece of work while there is a strength.</summary>
    public StressLoadReport Report
    {
        get
        {
            lock (_sync)
            {
                if (_permission.Strength > 0)
                {
                    _workDone++;
                    _lastWorkAt = _clock.GetTimestamp();
                }

                return new StressLoadReport(
                    _workDone == 0 ? null : _clock.GetElapsedTime(_lastWorkAt),
                    _workDone,
                    Fault: null);
            }
        }
    }

    public string? WhyNotPossible() => null;

    public void Start(TimeSpan deadline)
    {
        _permission.Start(deadline);
        _started = true;
    }

    public void Allow(int strength) => _permission.Allow(strength);

    public void RequestStop() => _permission.RequestStop();

    public bool WaitUntilGone(TimeSpan atMost) => !_started || _permission.IsOver;

    public void Dispose() => RequestStop();
}
