using BladeControl.UI.Services;

namespace BladeControl.UI.Stress;

/// <summary>
/// A stress test that is only told, for the design preview, the tests and the pictures. It puts no load
/// on anything and starts no process.
/// </summary>
/// <remarks>It has no clock. Each <see cref="StressBeat"/> moves it on by half a second.</remarks>
public sealed class MadeUpStressTest : IStressTestChild
{
    private const double SecondsOfABeat = 0.5;
    private const double SecondsOfAStep = 1.5;
    private const double SecondsToStop = 1;
    private const double HeldBackFrom = 13.5;
    private const double ClimbingAgainFrom = 28.5;
    private const double HoldingFrom = 39;

    private static readonly int[] s_firstClimb = [7, 13, 20, 27, 33, 40, 47, 53, 60];
    private static readonly int[] s_secondClimb = [53, 60, 67, 73, 80, 87, 93];

    private StressGo? _go;
    private double _seconds;
    private string? _stoppedFor;
    private double _stoppedAt;
    private bool _hasEnded;
    private bool _isGone;
    private int _highestStrength;
    private double? _cpuHighest;
    private double? _gpuHighest;
    private StressState? _said;

    public event Action<StressMessage>? Received;

    public event Action? Gone;

    /// <summary>The version it says it has.</summary>
    public string Version { get; init; } = AppVersion.Own.Whole;

    /// <summary>What it says is never possible here. It refuses that, as a real one does.</summary>
    public IReadOnlyList<StressNeverHere> NeverHere { get; init; } = [];

    /// <summary>When set, it does not start, for this reason.</summary>
    public StressRefused? Refusal { get; init; }

    /// <summary>
    /// When set, it ends like this after <see cref="EndsAfterSeconds"/>. With a load that is not
    /// confirmed gone the process stays, until it is killed.
    /// </summary>
    public StressEnded? EndsWith { get; init; }

    /// <summary>When <see cref="EndsWith"/> comes.</summary>
    public double EndsAfterSeconds { get; init; }

    /// <summary>It never says that it is there.</summary>
    public bool HoldsHello { get; init; }

    /// <summary>False for a process that Windows cannot end.</summary>
    public bool DiesWhenKilled { get; init; } = true;

    public bool TryBegin()
    {
        if (!HoldsHello)
        {
            Received?.Invoke(new StressHello(StressTest.Protocol, Version, NeverHere));
        }

        return true;
    }

    public void Send(StressOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (_isGone || _hasEnded)
        {
            return;
        }

        switch (order)
        {
            case StressGo go when _go is null:
                Begin(go);
                break;
            case StressBeat when _go is not null:
                _seconds += SecondsOfABeat;
                GoOn();
                break;
            case StressStop stop when _go is not null && _stoppedFor is null:
                _stoppedFor = stop.Why;
                _stoppedAt = _seconds;
                Say(Now());
                break;
        }
    }

    public void Kill()
    {
        if (DiesWhenKilled)
        {
            Vanish();
        }
    }

    public void Dispose() => _isGone = true;

    private void Begin(StressGo go)
    {
        _go = go;
        if ((Refusal ?? WhyNever(go.Load)) is { } refusal)
        {
            _hasEnded = true;
            Received?.Invoke(refusal);
            Vanish();
            return;
        }

        Say(Now());
    }

    /// <summary>Both together need each of them, as with a real one.</summary>
    private StressRefused? WhyNever(string load) =>
        NeverHere.FirstOrDefault(never => never.Load == load || load == StressLoad.Both) is { } found
            ? new StressRefused(found.Reason, null, null, null)
            : null;

    private void GoOn()
    {
        if (_stoppedFor is { } why && _seconds >= _stoppedAt + SecondsToStop)
        {
            End(Ended(ReasonOf(why)));
        }
        else if (EndsWith is { } ended && _seconds >= EndsAfterSeconds)
        {
            End(ended);
        }
        else if (_go is { } go && _seconds >= go.Seconds)
        {
            End(Ended(StressEndReason.TimeOver));
        }
        else if (Now() is var now && (_seconds % 1 == 0 || IsNews(now)))
        {
            Say(now);
        }
    }

    private static string ReasonOf(string why) => why switch
    {
        StressStopWhy.User => StressEndReason.StoppedByUser,
        StressStopWhy.Hidden => StressEndReason.Hidden,
        StressStopWhy.ModeChange => StressEndReason.ModeChanged,
        StressStopWhy.SignOut => StressEndReason.SignOut,
        _ => StressEndReason.BadOrder
    };

    private bool IsNews(StressState now) =>
        _said is not { } last || now.Phase != last.Phase || now.Strength != last.Strength;

    private void Say(StressState state)
    {
        _said = state;
        _highestStrength = Math.Max(_highestStrength, state.Strength);
        _cpuHighest = Higher(_cpuHighest, state.CpuCelsius);
        _gpuHighest = Higher(_gpuHighest, state.GpuCelsius);
        Received?.Invoke(state);
    }

    private static double? Higher(double? one, double? other) =>
        one is null || other > one ? other : one;

    private StressEnded Ended(string reason) => new(
        reason,
        (int)Math.Ceiling(_seconds),
        _highestStrength,
        _cpuHighest,
        _gpuHighest,
        null,
        LoadGone: true,
        null);

    private void End(StressEnded ended)
    {
        _hasEnded = true;
        Received?.Invoke(ended);
        if (ended.LoadGone)
        {
            Vanish();
        }
    }

    private void Vanish()
    {
        if (!_isGone)
        {
            _isGone = true;
            Gone?.Invoke();
        }
    }

    private StressState Now()
    {
        string load = _go?.Load ?? StressLoad.Cpu;
        bool heatsCpu = load != StressLoad.Gpu;
        bool heatsGpu = load != StressLoad.Cpu;
        (string phase, int strength, double hotCpu, double hotGpu, double cool) = Story();
        bool isHeldBack = phase == StressPhase.HeldBack;

        // With both, the graphics card keeps what it had while the processor eases off.
        int other = heatsCpu && (isHeldBack || _seconds >= ClimbingAgainFrom)
            ? Math.Max(strength, s_firstClimb[^1])
            : strength;
        int? cpuStrength = heatsCpu ? strength : null;
        int? gpuStrength = heatsGpu ? other : null;
        if (_stoppedFor is not null)
        {
            phase = StressPhase.Stopping;
            isHeldBack = false;
            cpuStrength = heatsCpu ? 0 : null;
            gpuStrength = heatsGpu ? 0 : null;
        }

        return new StressState(
            phase,
            Math.Max(cpuStrength ?? 0, gpuStrength ?? 0),
            cpuStrength,
            gpuStrength,
            _go?.Strength ?? 100,
            (int)Math.Ceiling(Math.Max(0, (_go?.Seconds ?? 0) - _seconds)),
            !isHeldBack ? null : heatsCpu ? StressHeldBy.CpuHeat : StressHeldBy.GpuHeat,
            heatsCpu ? hotCpu : cool,
            heatsGpu ? hotGpu : cool);
    }

    /// <summary>
    /// Where it stands after so many seconds, and how warm a chip is then: the CPU and the GPU under
    /// load, and one without.
    /// </summary>
    private (string Phase, int Strength, double HotCpu, double HotGpu, double Cool) Story() => _seconds switch
    {
        < HeldBackFrom =>
            (StressPhase.Climbing, Step(s_firstClimb, _seconds), Rising(62, 88), Rising(58, 74), Rising(55, 58)),
        < ClimbingAgainFrom => (StressPhase.HeldBack, 47, 88.0, 74.0, 60.0),
        < HoldingFrom =>
            (StressPhase.Climbing, Step(s_secondClimb, _seconds - ClimbingAgainFrom), 84.0, 71.0, 61.0),
        _ => (StressPhase.Holding, _go?.Strength ?? 100, 86.0, 73.0, 61.0)
    };

    private static int Step(int[] steps, double seconds) =>
        steps[Math.Min((int)(seconds / SecondsOfAStep), steps.Length - 1)];

    /// <summary>From one to the other while it climbs for the first time, in whole degrees.</summary>
    private double Rising(double from, double to) =>
        Math.Round(from + ((to - from) * Math.Min(1, _seconds / (HeldBackFrom - SecondsOfABeat))));
}
