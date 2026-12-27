using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>The rules of a running test: how strong the load may be, and when the test ends.</summary>
/// <remarks>
/// Plain logic, without a clock, a thread or a load of its own. Everything is judged against what
/// the service said when the load began.
/// </remarks>
internal sealed class StressRules
{
    /// <summary>For so long the service may be silent.</summary>
    internal static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(2);

    /// <summary>For so long there may be no new reading while Dynamic or Fixed reads twice a second.</summary>
    internal static readonly TimeSpan LongestWithoutReading = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The same while the laptop has the fans. The service reads only when asked then, and gives
    /// the same reading for 1.5 seconds, so new ones come about two seconds apart.
    /// </summary>
    internal static readonly TimeSpan LongestWithoutReadingInFirmware = TimeSpan.FromSeconds(4);

    /// <summary>A reading that took longer ends the test.</summary>
    internal static readonly TimeSpan TooSlowReading = TimeSpan.FromSeconds(1.5);

    /// <summary>A reading that took longer lowers the load.</summary>
    internal static readonly TimeSpan SlowReading = TimeSpan.FromSeconds(1);

    /// <summary>A reading that took longer lets the load no longer grow.</summary>
    internal static readonly TimeSpan UnhurriedReading = TimeSpan.FromSeconds(0.8);

    /// <summary>
    /// With so many failed looks at the mode in a row the test ends. They come five seconds apart.
    /// </summary>
    internal const int TooManyFailedLooks = 3;

    /// <summary>The owner beats twice a second.</summary>
    internal static readonly TimeSpan LongestOwnerSilence = TimeSpan.FromSeconds(3);

    /// <summary>The guard was away for longer than this: the laptop slept, or stood still.</summary>
    internal static readonly TimeSpan LongestStandstill = TimeSpan.FromSeconds(2);

    /// <summary>
    /// With no answer for this long, missing readings are the service's silence. New answers come
    /// at least twice a second otherwise.
    /// </summary>
    private static readonly TimeSpan SilenceExplainsMissingReadings = TimeSpan.FromSeconds(1);

    // Full strength takes 15 steps, and at least 20 and 30 seconds.
    private static readonly TimeSpan BetweenCpuSteps = TimeSpan.FromSeconds(20.0 / 15);
    private static readonly TimeSpan BetweenGpuSteps = TimeSpan.FromSeconds(30.0 / 15);

    private readonly StressRequest _request;
    private readonly ServiceWatch _watch;
    private readonly HandoverLimits? _gpuLimitsInFirmware;
    private readonly LoadClimb? _cpu;
    private readonly LoadClimb? _gpu;

    private readonly CoolingKind _cooling;
    private readonly PerformanceInForce? _performance;
    private readonly RuntimeStatusDto _statusAtStart;
    private long _eventCount;

    private enum Heat
    {
        /// <summary>The load may grow.</summary>
        None,

        /// <summary>It may stay as it is.</summary>
        Warm,

        /// <summary>It has to go down.</summary>
        Hot
    }

    /// <param name="request">What was asked for.</param>
    /// <param name="watch">What the service said so far. The start has been allowed by it.</param>
    /// <param name="gpuLimitsInFirmware">What the service said when asked for them, or null.</param>
    internal StressRules(
        StressRequest request,
        ServiceWatch watch,
        HandoverLimits? gpuLimitsInFirmware)
    {
        _request = request;
        _watch = watch;
        _gpuLimitsInFirmware = gpuLimitsInFirmware;
        _cpu = request.IncludesCpu ? new LoadClimb(request.Strength, BetweenCpuSteps) : null;
        _gpu = request.IncludesGpu ? new LoadClimb(request.Strength, BetweenGpuSteps) : null;
        _statusAtStart = watch.Last!.Status;
        _cooling = watch.Cooling;
        _performance = watch.Performance;
        _eventCount = _statusAtStart.TotalEventCount;
        RememberHighest(null);
    }

    internal int? CpuStrength => _cpu?.Strength;

    internal int? GpuStrength => _gpu?.Strength;

    internal int Strength => Math.Max(_cpu?.Strength ?? 0, _gpu?.Strength ?? 0);

    internal int HighestStrength => Math.Max(_cpu?.Highest ?? 0, _gpu?.Highest ?? 0);

    internal double? CpuHighest { get; private set; }

    internal double? GpuHighest { get; private set; }

    /// <summary>The limit that ended the test, when it ended for heat.</summary>
    internal double? LimitReached { get; private set; }

    internal StressHeldBackBy? HeldBackBy => _cpu?.HeldBackBy ?? _gpu?.HeldBackBy;

    /// <summary>With load on both, held back as soon as one is, and holding only when both are.</summary>
    internal StressPhase Phase
    {
        get
        {
            StressPhase first = (_cpu ?? _gpu)!.Phase;
            StressPhase second = (_gpu ?? _cpu)!.Phase;
            return first == second ? first
                : first == StressPhase.HeldBack || second == StressPhase.HeldBack
                    ? StressPhase.HeldBack
                    : StressPhase.Climbing;
        }
    }

    private StressLimits Limits => StressLimits.From(
        _watch.Last!.Status.CpuLimits ?? _statusAtStart.CpuLimits!,
        _watch.Last.Status.GpuLimits ??
            (_cooling == CoolingKind.Firmware ? _gpuLimitsInFirmware : null),
        _cooling == CoolingKind.Fixed);

    /// <summary>Lets a new reading change the strength. To be called once for each.</summary>
    /// <param name="gpuOwnReading">What the guard's own thermometer says, or null.</param>
    internal void Regulate(TimeSpan now, double? gpuOwnReading)
    {
        StressLimits limits = Limits;
        Heat cpu = Judge(_watch.CpuCelsius!.Value, limits.Cpu);
        Heat gpu = Judge(Warmest(gpuOwnReading)!.Value, limits.Gpu);

        // Both are judged by what the other did before this reading.
        bool gpuCannotGive = _gpu is not { Strength: > 0 };
        bool cpuCannotGive = _cpu is not { Strength: > 0 };
        Regulate(
            _cpu, cpu, StressHeldBackBy.CpuHeat,
            gpu, StressHeldBackBy.GpuHeat, _gpu is null, gpuCannotGive, now);
        Regulate(
            _gpu, gpu, StressHeldBackBy.GpuHeat,
            cpu, StressHeldBackBy.CpuHeat, _cpu is null, cpuCannotGive, now);
    }

    /// <summary>
    /// Regulates one load. Its own chip counts first. The other chip counts too, because both
    /// share their cooling: its heat lowers this load when it has no load of its own to give.
    /// </summary>
    private void Regulate(
        LoadClimb? load,
        Heat own,
        StressHeldBackBy ownHeat,
        Heat other,
        StressHeldBackBy otherHeat,
        bool otherHasNoLoad,
        bool otherCannotGive,
        TimeSpan now)
    {
        if (load is null)
        {
            return;
        }

        if (own == Heat.Hot)
        {
            load.Ease(ownHeat);
        }
        else if (other == Heat.Hot && otherCannotGive)
        {
            load.Ease(otherHeat);
        }
        else if (_watch.ReadingTook > SlowReading)
        {
            load.Ease(StressHeldBackBy.SlowReading);
        }
        else if (own == Heat.Warm)
        {
            load.Hold(ownHeat);
        }
        else if (other == Heat.Hot || (other == Heat.Warm && otherHasNoLoad))
        {
            load.Hold(otherHeat);
        }
        else if (_watch.ReadingTook > UnhurriedReading)
        {
            load.Hold(StressHeldBackBy.SlowReading);
        }
        else
        {
            load.Calm(now, fansFollow: _cooling is CoolingKind.Dynamic or CoolingKind.Fixed);
        }
    }

    /// <summary>What the service's answers say against going on, or null.</summary>
    /// <remarks>
    /// To be asked at every look and not only after an answer: that no answer comes is one of the
    /// reasons.
    /// </remarks>
    /// <param name="gpuOwnReading">What the guard's own thermometer says, or null.</param>
    internal StressEndReason? JudgeService(TimeSpan now, double? gpuOwnReading)
    {
        RememberHighest(gpuOwnReading);
        return JudgeState() ?? JudgeHeat(gpuOwnReading) ?? JudgeReadings(now);
    }

    /// <summary>What it means that nobody could read the mode, or null.</summary>
    /// <remarks>
    /// The service ends nothing when something else changes the mode or a level, so without these
    /// looks a test would go on in another mode.
    /// </remarks>
    /// <param name="failedInARow">How many looks have failed since the last good one.</param>
    internal static StressEndReason? JudgeLooks(int failedInARow) =>
        failedInARow >= TooManyFailedLooks ? StressEndReason.NoContact : null;

    /// <summary>What the owner's signs say against going on, or null.</summary>
    /// <param name="silentFor">The time since the last sign of life.</param>
    internal static StressEndReason? JudgeOwner(OwnerSignals owner, TimeSpan silentFor) => owner switch
    {
        { Stop: StressStopRequest.User } => StressEndReason.StoppedByUser,
        { Stop: StressStopRequest.Hidden } => StressEndReason.Hidden,
        { Stop: StressStopRequest.ModeChange } => StressEndReason.ModeChanged,
        { Stop: StressStopRequest.SignOut } => StressEndReason.SignOut,
        { SentSomethingUnknown: true } or { Stop: not null } => StressEndReason.BadOrder,
        { IsGone: true } => StressEndReason.OwnerSilent,
        _ => silentFor >= LongestOwnerSilence ? StressEndReason.OwnerSilent : null
    };

    /// <summary>What Windows says against going on, or null.</summary>
    internal static StressEndReason? JudgeMachine(MachineSignals machine) => machine switch
    {
        { Sleeps: true } => StressEndReason.Sleep,
        { SigningOut: true } => StressEndReason.SignOut,
        { Locked: true } => StressEndReason.Locked,
        { OnBattery: true } => StressEndReason.OnBattery,
        _ => null
    };

    /// <summary>What it means that the guard could not look for some time, or null.</summary>
    /// <param name="sinceLastPermission">
    /// The time since the guard allowed load the last time. The permission itself has run out by
    /// then, so there is no load any more.
    /// </param>
    internal static StressEndReason? JudgeStandstill(TimeSpan sinceLastPermission) =>
        sinceLastPermission > LongestStandstill ? StressEndReason.Sleep
        : sinceLastPermission >= LoadPermission.Lasts ? StressEndReason.GuardLate
        : null;

    private StressEndReason? JudgeState()
    {
        RuntimeStatusDto status = _watch.Last!.Status;
        CoolingKind cooling = _watch.Cooling;
        if (cooling == CoolingKind.Emergency)
        {
            return StressEndReason.Emergency;
        }

        if (cooling == CoolingKind.Fault)
        {
            return StressEndReason.Fault;
        }

        // The count only falls when the service was started anew.
        if (status.TotalEventCount < _eventCount)
        {
            return StressEndReason.NoContact;
        }

        _eventCount = status.TotalEventCount;
        if (cooling != _cooling)
        {
            return JudgeOtherCooling(status, cooling);
        }

        if (cooling == CoolingKind.Dynamic && status.SessionId != _statusAtStart.SessionId)
        {
            return StressEndReason.NoContact;
        }

        // A new speed of the same Fixed is no change.
        return status.PerformanceApplyCount != _statusAtStart.PerformanceApplyCount ||
            status.CurrentProfile != _statusAtStart.CurrentProfile ||
            _watch.Performance != _performance
                ? StressEndReason.ModeChanged
                : null;
    }

    private StressEndReason JudgeOtherCooling(RuntimeStatusDto status, CoolingKind now)
    {
        bool hadFans = _cooling is CoolingKind.Dynamic or CoolingKind.Fixed;
        bool somethingElseBegan =
            now is CoolingKind.Starting or CoolingKind.Dynamic or CoolingKind.Fixed;
        if (!hadFans || somethingElseBegan)
        {
            return StressEndReason.ModeChanged;
        }

        // Heat that ends Fixed locks nothing, so the state does not show it.
        string? because = _cooling == CoolingKind.Fixed
            ? status.FixedProtection?.EndedBecause
            : status.DynamicEnding?.EndedBecause;
        return because switch
        {
            FixedProtection.Emergency => StressEndReason.Emergency,
            FixedProtection.OutsideChange => StressEndReason.ModeChanged,
            _ => StressEndReason.FanControlEnded
        };
    }

    private StressEndReason? JudgeHeat(double? gpuOwnReading)
    {
        StressLimits limits = Limits;
        if (_watch.CpuCelsius >= limits.Cpu.StopFrom)
        {
            LimitReached = limits.Cpu.StopFrom;
            return StressEndReason.CpuHeat;
        }

        if (Warmest(gpuOwnReading) >= limits.Gpu.StopFrom)
        {
            LimitReached = limits.Gpu.StopFrom;
            return StressEndReason.GpuHeat;
        }

        return null;
    }

    private StressEndReason? JudgeReadings(TimeSpan now)
    {
        if (!_watch.HasBothTemperatures)
        {
            return StressEndReason.NoReadings;
        }

        if (_watch.ReadingTook > TooSlowReading)
        {
            return StressEndReason.SlowReadings;
        }

        TimeSpan silence = now - _watch.LastAnswerAt!.Value;
        if (silence >= LongestSilence)
        {
            return StressEndReason.NoContact;
        }

        TimeSpan longest = _cooling == CoolingKind.Firmware
            ? LongestWithoutReadingInFirmware
            : LongestWithoutReading;
        return now - _watch.LastReadingAt!.Value < longest ? null
            : silence >= SilenceExplainsMissingReadings ? StressEndReason.NoContact
            : StressEndReason.NoReadings;
    }

    private static Heat Judge(double celsius, ChipLimits limits) =>
        celsius >= limits.EaseFrom ? Heat.Hot
        : celsius >= limits.ClimbBelow ? Heat.Warm
        : Heat.None;

    /// <summary>
    /// The higher of the service's temperature and the guard's own. One that no chip can have does
    /// not count.
    /// </summary>
    private double? Warmest(double? gpuOwnReading) =>
        ServiceWatch.Plausible(gpuOwnReading) is { } own && !(_watch.GpuCelsius >= own)
            ? own
            : _watch.GpuCelsius;

    private void RememberHighest(double? gpuOwnReading)
    {
        CpuHighest = Higher(CpuHighest, _watch.CpuCelsius);
        GpuHighest = Higher(GpuHighest, Warmest(gpuOwnReading));

        static double? Higher(double? first, double? second) =>
            first is null || second > first ? second : first;
    }
}
