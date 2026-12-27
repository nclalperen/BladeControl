using BladeControl.Razer;
using BladeControl.Telemetry;

namespace BladeControl.Thermal;

public interface IThermalClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemThermalClock : IThermalClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public enum ThermalTraceKind
{
    Telemetry,
    Decision,
    Protocol,
    State
}

public sealed record ThermalTraceEntry(
    ThermalTraceKind Kind,
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    RazerExchangeTrace? Exchange = null);

public sealed record ThermalSessionResult(
    ThermalControllerStateKind State,
    bool Succeeded,
    string Message,
    ThermalMachineState? OriginalState,
    ThermalMachineState? FinalState,
    IReadOnlyList<ThermalDecision> Decisions,
    IReadOnlyList<ThermalTraceEntry> Trace)
{
    /// <summary>
    /// True when this stop had nothing to do: both fans had been read in Auto before it, no later
    /// read took that back, and no earlier handover is open. Whatever ended the session is still
    /// the reason then.
    /// </summary>
    public bool NothingToHandOver { get; init; }
}

/// <summary>What kind of thing went wrong, so that nobody has to read it out of a text.</summary>
public enum ThermalTroubleKind
{
    /// <summary>The temperature limits of the running session decided it.</summary>
    Heat,

    /// <summary>A reading was too old when it was judged.</summary>
    OldReading,

    /// <summary>A reading, or the limits that come with one, was missing or impossible.</summary>
    Reading,

    /// <summary>The laptop did not answer, or not as it should.</summary>
    LaptopAnswer,

    /// <summary>
    /// The laptop was not asked, because the service ends and the time for that was used up.
    /// </summary>
    NoTimeLeft,

    /// <summary>Both fans were found in Auto, so something else has them.</summary>
    FansInAuto,

    /// <summary>An error of BladeControl's own.</summary>
    OwnError
}

/// <param name="LastRead">What the laptop was read in afterwards, if that is known already.</param>
public sealed record ThermalTrouble(
    ThermalTroubleKind Kind,
    string Reason,
    ThermalMachineState? LastRead = null)
{
    /// <summary>
    /// The reads of the laptop that belong to the trouble. They show whether something else has
    /// changed the mode. Empty when there was none.
    /// </summary>
    public IReadOnlyList<RazerPerformanceReading> Reads { get; init; } = [];

    /// <summary>The kind of an exchange with the laptop that failed.</summary>
    public static ThermalTroubleKind KindOf(Exception exception) =>
        exception is CallNotBackException { IsForLackOfTime: true }
            ? ThermalTroubleKind.NoTimeLeft
            : ThermalTroubleKind.LaptopAnswer;
}

public sealed class ThermalPreflightException : Exception
{
    public ThermalPreflightException(string message)
        : base(message)
    {
    }
}

public sealed class ThermalRuntimeController
{
    private const int DefaultHistoryCapacity = 4096;

    private readonly ITelemetryProvider _telemetry;
    private readonly IThermalControlDevice _control;

    /// <summary>The same laptop, when this controller watches Fixed. Null for Dynamic.</summary>
    private readonly IFixedFanControlDevice? _fixedControl;
    private readonly FixedFanWatch? _fixedFans;
    private readonly IThermalClock _clock;
    private readonly ThermalDecisionEngine _engine;
    private readonly Func<RazerPerformanceMode, GpuThermalLimits>? _startingGpuLimits;
    private readonly Action<ThermalTrouble>? _troubleFound;

    private readonly List<ThermalMachineState> _restorationCaptures = [];
    private readonly Queue<ThermalDecision> _decisions = [];
    private readonly Queue<ThermalTraceEntry> _trace = [];
    private readonly int _historyCapacity;
    private long _telemetrySequence;
    private long _protocolSequence;
    private bool _autoAttempted;
    private bool _restoreAttempted;

    /// <summary>
    /// True when putting the performance state back wrote something and nothing was read after it,
    /// or when the read before it no longer showed what the handover had confirmed.
    /// </summary>
    private bool _confirmationTakenBack;

    /// <summary>
    /// True when both fans were read in Auto at the end: something else had taken them, or a start
    /// that failed gave them back.
    /// </summary>
    private bool _endedWithFansInAuto;

    /// <summary>True when taking the fans failed, and its answer says that nothing was written.</summary>
    private bool _entryWroteNothing;

    /// <param name="startingGpuLimits">
    /// The GPU limits a session begins with in a performance mode. A start is refused at or above
    /// the first of them. Null leaves that check out.
    /// </param>
    /// <param name="troubleFound">
    /// Told once what ends a cycle or a start, before the fans are handed over for it. Only a fan
    /// write that fails hands them over by itself, and is therefore told right after it. Trouble
    /// that a caller brings to <see cref="EmergencyHandoff"/> is not told: it is known already.
    /// </param>
    public ThermalRuntimeController(
        ITelemetryProvider telemetry,
        IThermalControlDevice control,
        ThermalProfile profile,
        ThermalPolicy? policy = null,
        IThermalClock? clock = null,
        int historyCapacity = DefaultHistoryCapacity,
        Func<RazerPerformanceMode, GpuThermalLimits>? startingGpuLimits = null,
        Action<ThermalTrouble>? troubleFound = null)
    {
        _startingGpuLimits = startingGpuLimits;
        _troubleFound = troubleFound;
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _control = control ?? throw new ArgumentNullException(nameof(control));
        _clock = clock ?? new SystemThermalClock();
        _engine = new ThermalDecisionEngine(profile, policy);
        if (historyCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(historyCapacity));
        }

        _historyCapacity = historyCapacity;
    }

    private ThermalRuntimeController(
        ITelemetryProvider telemetry,
        IFixedFanControlDevice control,
        FixedFanWatch fixedFans,
        ThermalPolicy policy,
        IThermalClock? clock,
        Action<ThermalTrouble>? troubleFound)
    {
        _telemetry = telemetry;
        _control = control;
        _fixedControl = control;
        _fixedFans = fixedFans;
        _engine = new ThermalDecisionEngine(fixedFans, policy);
        _clock = clock ?? new SystemThermalClock();
        _troubleFound = troubleFound;
        _historyCapacity = DefaultHistoryCapacity;
    }

    /// <summary>
    /// A controller for Fixed: it begins as already holding the fans, at the speeds the user
    /// chose.
    /// </summary>
    /// <remarks>
    /// <para>Fixed is written before this, so nothing is asked, read or written here, and
    /// <see cref="Start"/> is not called. From then on <see cref="RunCycle"/> raises both fans to
    /// 5000 RPM when it gets too hot and goes back to the chosen speeds when it is cooler; see
    /// <see cref="Fixed"/>. Readings, limits, emergencies and the handover are those of
    /// Dynamic.</para>
    /// <para>A performance state that BladeControl cannot write, such as CPU Overclock, is no
    /// reason to refuse. A handover keeps it, so there is nothing to put back.</para>
    /// </remarks>
    /// <param name="speeds">The speeds the user chose.</param>
    /// <param name="held">What the laptop was read in after they were written.</param>
    /// <param name="original">What ending Fixed puts back. Its fan mode does not matter.</param>
    /// <param name="policy">Must name the GPU limits.</param>
    /// <param name="troubleFound">As for Dynamic.</param>
    public static ThermalRuntimeController HoldFixed(
        ITelemetryProvider telemetry,
        IFixedFanControlDevice control,
        FanSpeeds speeds,
        ThermalMachineState held,
        ThermalMachineState original,
        ThermalPolicy policy,
        IThermalClock? clock = null,
        Action<ThermalTrouble>? troubleFound = null)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.GpuLimits is null)
        {
            throw new ArgumentException("Fixed cannot be watched without GPU limits.", nameof(policy));
        }

        if (!held.IsOwnedManual)
        {
            throw new ArgumentException(
                $"The fans are not held: {held.Describe()}.",
                nameof(held));
        }

        var controller = new ThermalRuntimeController(
            telemetry,
            control,
            new FixedFanWatch(speeds, FanSpeedReport.Of(held)),
            policy,
            clock,
            troubleFound)
        {
            OriginalState = InAuto(original),
            FinalState = held,
            State = ThermalControllerStateKind.Manual
        };
        controller._engine.InitializeBaseline(controller._clock.UtcNow);
        return controller;
    }

    /// <summary>What Fixed is doing, or null for Dynamic. Can be read from any thread.</summary>
    public FixedFanStatus? Fixed => _fixedFans?.Status;

    /// <summary>
    /// Has Fixed go on with new speeds of the user. The count of the times it was raised starts
    /// anew. Writes nothing.
    /// </summary>
    /// <param name="speeds">The new speeds.</param>
    /// <param name="held">
    /// While the fans are not raised, the new speeds have to be written before this call, and this
    /// is what the laptop was read in afterwards. While they are raised it has to be null: nothing
    /// may be written then, and the new speeds count as soon as it is cooler.
    /// </param>
    public void ChangeFixedSpeeds(FanSpeeds speeds, ThermalMachineState? held)
    {
        if (_fixedFans is null || State != ThermalControllerStateKind.Manual)
        {
            throw new InvalidOperationException("This controller does not hold the fans for Fixed.");
        }

        _engine.ChangeFixedSpeeds(speeds, held is null ? null : FanSpeedReport.Of(held));
        FinalState = held ?? FinalState;
    }

    public ThermalControllerStateKind State { get; private set; } =
        ThermalControllerStateKind.Created;

    /// <summary>What stopping the session puts back.</summary>
    /// <remarks>
    /// The state captured at the start, until the performance state is changed during the
    /// session; see <see cref="TryAdoptRestorationState"/>.
    /// </remarks>
    public ThermalMachineState? OriginalState { get; private set; }

    /// <summary>
    /// The stabilised capture, retained even when the start is later refused.
    /// </summary>
    /// <remarks>
    /// <see cref="OriginalState"/> is the restoration source for a session that ran.
    /// This is the forensic record: it survives a rejected start, so "why was this refused"
    /// can be answered from what was seen rather than from a later, different read.
    /// </remarks>
    public ThermalMachineState? CapturedRestorationState { get; private set; }

    /// <summary>
    /// Every capture the start attempt took, in order — A, then B, then C if needed.
    /// </summary>
    /// <remarks>
    /// Kept whole rather than collapsed to the accepted one. When stabilisation fails, the
    /// sequence <i>is</i> the finding: it shows what changed between reads, which a single
    /// surviving capture cannot.
    /// </remarks>
    public IReadOnlyList<ThermalMachineState> RestorationCaptures => _restorationCaptures;

    public ThermalMachineState? FinalState { get; private set; }

    /// <summary>
    /// The zone modes observed by the most recent successful fan write, or null when the last
    /// cycle wrote nothing.
    /// </summary>
    /// <remarks>
    /// Offered so a caller with its own ownership question can weigh this observation's age
    /// against its own deadline instead of issuing a second, near-identical 0x0D82 pair. It is
    /// an observation, not a conclusion: it carries when it was read, and says nothing about
    /// whether that is recent enough for any particular purpose.
    /// </remarks>
    public RazerOwnershipObservation? LastOwnershipObservation { get; private set; }

    /// <summary>
    /// True after a handover was tried and nothing read afterwards showed both fans in Auto.
    /// </summary>
    /// <remarks>
    /// False when other software took the fans: nothing was handed over then, and nothing may
    /// be written.
    /// </remarks>
    public bool HandoverUnconfirmed { get; private set; }

    /// <summary>
    /// What the last handover read before its first write, or null when there was none or that
    /// read failed.
    /// </summary>
    public RazerPerformanceReading? ReadBeforeTheHandover { get; private set; }

    /// <summary>
    /// Whether the last answer of the laptop was both fans in Auto and both zones in one mode.
    /// </summary>
    /// <remarks>
    /// Not the opposite of <see cref="HandoverUnconfirmed"/>. That is about the handover alone;
    /// here what comes after it counts too: a performance state that was put back halfway, or two
    /// different zones in the read before that. A laptop whose zones differ refuses every start
    /// and every change.
    /// </remarks>
    public bool LaptopHasTheFans => FinalState?.IsAuto == true && !_confirmationTakenBack;

    /// <summary>
    /// Whether it is certain that <see cref="Start"/> has written nothing so far: it did not get as
    /// far as taking the fans, or the answer to that says that no write was attempted.
    /// </summary>
    /// <remarks>
    /// An exception while the fans are being taken says nothing about that, so this is false then.
    /// </remarks>
    public bool StartWroteNothing =>
        State == ThermalControllerStateKind.Created || _entryWroteNothing;

    public IReadOnlyList<ThermalDecision> Decisions => _decisions.ToArray();

    public IReadOnlyList<ThermalTraceEntry> Trace => _trace.ToArray();

    /// <summary>
    /// Reads the restoration state until the machine reports the same one twice in a row, or
    /// gives up after three attempts.
    /// </summary>
    /// <remarks>
    /// <para><b>Why every start, not only visibly odd ones.</b> A capture is six sequential
    /// GETs with no atomic firmware snapshot behind it. A pair of agreeing zones proves the two
    /// zone reads matched each other; it proves nothing about whether the CPU and GPU level
    /// reads that followed belonged to the same moment. Requiring two consecutive identical
    /// fingerprints replaces "the first read looked internally consistent" with the stronger and
    /// far simpler invariant: <i>the state we intend to restore was observed twice in a
    /// row</i>.</para>
    /// <para><b>What instability does and does not prove.</b> Two differing captures establish
    /// that the restoration state was not persistent across the read window. They cannot
    /// distinguish a brief firmware transition from a read sequence that straddled one, and this
    /// code does not claim to. It refuses either way, because either way the captured state is
    /// not something to promise to put back.</para>
    /// <para>Bounded and unpaced: at most three captures, one right after the other. Only the client
    /// itself asks a question again, after a short wait, when its answer is odd. Start is a
    /// one-shot ownership transition, so twelve GETs on the normal path is a cost worth paying
    /// once; the 500 ms telemetry path is untouched by any of this.</para>
    /// </remarks>
    /// <returns>The stabilised capture: B when A and B agree, otherwise C.</returns>
    /// <exception cref="ThermalPreflightException">
    /// The state never settled, or settled on something asymmetric. No SET has been sent.
    /// </exception>
    private ThermalMachineState StabilizeRestorationState()
    {
        ThermalMachineState first = Capture("A");
        ThermalMachineState second = Capture("B");
        if (IsStable(first, second))
        {
            return second;
        }

        ThermalMachineState third = Capture("C");
        if (IsStable(second, third))
        {
            return third;
        }

        throw new ThermalPreflightException(
            "Original performance state did not stabilize safely. " +
            DescribeCaptures() +
            " No SET was sent.");
    }

    /// <summary>
    /// Two captures are usable only if they describe the same restoration state <i>and</i> that
    /// state is one restoration can express.
    /// </summary>
    /// <remarks>
    /// Both halves are load-bearing. A stable asymmetric reading is still unrestorable —
    /// restoration writes a single performance mode to both zones — so it must never be accepted
    /// merely because the machine reported it consistently.
    /// </remarks>
    private static bool IsStable(ThermalMachineState earlier, ThermalMachineState later)
    {
        ThermalRestorationFingerprint first = earlier.RestorationFingerprint;
        ThermalRestorationFingerprint second = later.RestorationFingerprint;
        return first == second && first.ZonesAgree && second.ZonesAgree;
    }

    private ThermalMachineState Capture(string label)
    {
        ThermalMachineState state = AskLaptop(_control.CaptureState);
        _restorationCaptures.Add(state);
        AddProtocolTrace(
            state.Exchanges,
            $"Restoration capture {label}: {state.Describe()}");
        return state;
    }

    /// <summary>Every capture taken, so a rejection carries the whole sequence.</summary>
    private string DescribeCaptures() => string.Join(
        " ",
        _restorationCaptures.Select((state, index) =>
            $"Capture {(char)('A' + index)}: {state.Describe()}."));

    public void Start()
    {
        if (State != ThermalControllerStateKind.Created)
        {
            throw new InvalidOperationException("Thermal runtime can only be started once.");
        }

        TelemetrySnapshot qualification;
        try
        {
            qualification = CollectTelemetry();
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            throw new ThermalPreflightException(
                $"Authoritative telemetry qualification failed: {exception.Message}. No SET was sent.");
        }

        TelemetryHealth health = TelemetryHealthEvaluator.Evaluate(qualification, _clock.UtcNow);
        if (!health.IsHealthy)
        {
            throw new ThermalPreflightException(
                $"{health.Reason} Thermal controller cannot safely enter Manual fan mode. " +
                "No SET was sent.");
        }

        // Steps 2-4: capture what will be restored when the session ends, and require the
        // machine to report it twice in a row before trusting it.
        OriginalState = StabilizeRestorationState();
        CapturedRestorationState = OriginalState;

        // Step 5: validate the stabilised capture as restoration data, before spending the
        // ownership read. A typed result rather than a caught exception: an unrestorable
        // capture is an expected prerequisite failure, and classifying it by exception type
        // would risk treating it as a poisoned runtime.
        if (!RazerThermalControlDevice.TryCreateRestorationProfile(
                OriginalState,
                out _,
                out string? restorationRejection))
        {
            throw new ThermalPreflightException(
                $"Original performance state cannot be restored safely: " +
                $"{restorationRejection}. No SET was sent.");
        }

        // A session begins with both fans at 3000 RPM and gives them full speed only with its
        // first cycle. A GPU that already needs full speed under the limits that count at first
        // could end the session within seconds, and that locks fan control. Those limits depend
        // on the mode, which is known only now.
        double gpuTemperature = qualification.GpuTemperatureCelsius.Value!.Value;
        RazerPerformanceMode startingMode = OriginalState.Zone1PerformanceMode;
        if (_startingGpuLimits?.Invoke(startingMode) is { } startingLimits &&
            gpuTemperature >= startingLimits.CriticalCoolingCelsius)
        {
            throw new ThermalPreflightException(
                $"GPU core temperature is {gpuTemperature:F1} C. With the limits that count now, " +
                $"a start in {startingMode} works below " +
                $"{startingLimits.CriticalCoolingCelsius:F0} C. No SET was sent.");
        }

        // Step 6: the single authoritative fan-ownership gate, and the last meaningful
        // operation before the first SET. A fresh two-GET firmware read (0x0D82 zone 1 and
        // zone 2).
        //
        // Authorising from a watchdog observation, a diagnostics snapshot, or the capture
        // above is how a machine sitting in firmware Auto gets told it is not in Auto. Nothing
        // may sit between this read and the SET below — not another validation, not a profile
        // construction — so the window between deciding and acting stays as small as the
        // protocol allows.
        ThermalFanModeObservation observed;
        try
        {
            observed = _control.ReadFanModeObservation();
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            throw new ThermalPreflightException(
                "Fan mode could not be read from firmware immediately before taking " +
                $"ownership: {exception.Message} No SET was sent.");
        }

        AddProtocolTrace(observed.Exchanges, "Fresh fan-mode qualification before ownership");

        // Step 7: the ownership decision.
        if (!observed.ZonesAgree)
        {
            throw new ThermalPreflightException(
                "Thermal control requires both zones to report the same mode; firmware " +
                $"reported {observed.Describe()}. No SET was sent.");
        }

        if (!observed.IsAuto)
        {
            throw new ThermalPreflightException(
                "Thermal control requires both zones in Auto; firmware reported " +
                $"{observed.Describe()}. No SET was sent.");
        }

        // The same two GETs also close the last gap in the restoration promise. Stabilization
        // established what to put back; between then and now the machine could have moved to a
        // different performance mode, and the session would restore a state that was already
        // stale when it was adopted.
        //
        // No extra read: 0x0D82 returns performance mode alongside fan mode, so this costs
        // nothing and adds nothing to the window between deciding and acting. CPU and GPU
        // levels are deliberately not rechecked here — 0x0D87 would be two more GETs after the
        // ownership decision, widening exactly the window this ordering exists to keep narrow.
        // They stay covered by the two-consecutive-fingerprint requirement.
        if (observed.Zone1PerformanceMode != OriginalState.Zone1PerformanceMode ||
            observed.Zone2PerformanceMode != OriginalState.Zone2PerformanceMode)
        {
            throw new ThermalPreflightException(
                "Performance state changed after restoration stabilization; ownership was " +
                "not taken. " +
                $"Stabilized: Z1 {OriginalState.Zone1PerformanceMode}, " +
                $"Z2 {OriginalState.Zone2PerformanceMode}. " +
                $"Final: Z1 {observed.Zone1PerformanceMode}, " +
                $"Z2 {observed.Zone2PerformanceMode}. No SET was sent.");
        }

        // Step 8.
        State = ThermalControllerStateKind.Ready;
        ThermalControlOperationResult entry = AskLaptop(() => _control.EnterManualBaseline(
            new FanRpm(ThermalCurve.MinimumDynamicRpm)));
        AddProtocolTrace(
            entry.Exchanges,
            "Enter Manual in the current performance mode and set 3000 RPM baseline");
        if (!entry.Succeeded || entry.FinalState?.IsOwnedManual != true)
        {
            State = entry.AutoActive
                ? ThermalControllerStateKind.EmergencyStopped
                : ThermalControllerStateKind.Stopped;
            _autoAttempted = entry.AutoRecoveryAttempted;
            // The recovery counts for itself: it also writes when the plan had nothing to write.
            _entryWroteNothing = !entry.AnyWriteAttempted && !entry.AutoRecoveryAttempted;
            _endedWithFansInAuto = entry.FinalState?.IsAuto == true;
            HandoverUnconfirmed = !_entryWroteNothing && !_endedWithFansInAuto;
            Found(
                ThermalTroubleKind.LaptopAnswer,
                entry.Message,
                entry.FinalState,
                entry.ModesAroundTheFailure);
            throw new InvalidOperationException(
                $"Manual baseline entry failed: {entry.Message}");
        }

        FinalState = entry.FinalState;
        _engine.InitializeBaseline(_clock.UtcNow);
        State = ThermalControllerStateKind.Manual;
        AddTrace(new ThermalTraceEntry(
            ThermalTraceKind.State,
            1,
            _clock.UtcNow,
            $"{FinalState.Zone1PerformanceMode} + Manual active; both fans have a 3000 RPM " +
            "firmware target."));
    }

    public ThermalDecision RunCycle()
    {
        if (State != ThermalControllerStateKind.Manual)
        {
            throw new InvalidOperationException("Thermal runtime is not in Manual control.");
        }

        TelemetrySnapshot? snapshot = null;
        ThermalDecision decision;
        LastOwnershipObservation = null;
        try
        {
            snapshot = CollectTelemetry();
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            decision = _engine.EvaluateProviderFailure(exception.Message, _clock.UtcNow);
            RecordDecision(decision);
            if (decision.EmergencyAuto)
            {
                Found(KindOf(decision.Health), decision.Health.Reason);
                EmergencyAutoAndRestore(decision.Reason);
            }

            return decision;
        }

        bool ownError = false;
        try
        {
            decision = _engine.Evaluate(snapshot, _clock.UtcNow);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            ownError = true;
            decision = _engine.EvaluateInternalFailure(exception.Message, _clock.UtcNow);
        }

        RecordDecision(decision);
        if (decision.EmergencyAuto)
        {
            Found(
                ownError ? ThermalTroubleKind.OwnError : KindOf(decision.Health),
                decision.Health.Reason);
            EmergencyAutoAndRestore(decision.Reason);
            return decision;
        }

        if (!decision.ShouldWrite)
        {
            // No write, no fresh observation. Leaving the previous one in place would let a
            // reading from an earlier cycle answer a later question.
            LastOwnershipObservation = null;
            return decision;
        }

        ThermalControlOperationResult apply;
        try
        {
            apply = decision.FixedWrite is { } speeds
                ? _fixedControl!.SetFans(speeds)
                : _control.SetBothFans(decision.EffectiveTarget);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            string threw = $"Fan target operation threw: {exception.Message}";
            Found(
                ThermalTrouble.KindOf(exception),
                threw,
                reads: exception is FanControlStateException state ? [state.Observed] : []);
            EmergencyAutoAndRestore(threw);
            return decision;
        }

        AddProtocolTrace(
            apply.Exchanges,
            decision.FixedWrite is { } written
                ? $"Set the fans to {written}"
                : $"Set both fans to {decision.EffectiveTarget.Value} RPM");
        if (apply.FansWereInAuto)
        {
            LastOwnershipObservation = apply.Ownership;
            Found(
                ThermalTroubleKind.FansInAuto,
                apply.Message,
                reads: apply.Ownership is { } found ? [RazerPerformanceReading.Of(found)] : []);
            AbandonAfterOwnershipLoss(apply.Message);
            return decision;
        }

        if (!apply.Succeeded)
        {
            string failed = $"Fan target operation failed: {apply.Message}";
            Found(
                apply.FailedForLackOfTime
                    ? ThermalTroubleKind.NoTimeLeft
                    : ThermalTroubleKind.LaptopAnswer,
                failed,
                reads: apply.ModesAroundTheFailure);
            _autoAttempted |= apply.AutoRecoveryAttempted;
            if (apply.AutoActive)
            {
                State = ThermalControllerStateKind.EmergencyStopped;
                FinalState = apply.FinalState;
                RestoreOriginalPerformanceOnce();
            }
            else
            {
                HandoverUnconfirmed = apply.AutoRecoveryAttempted;
                EmergencyAutoAndRestore(failed);
            }

            return decision;
        }

        // The scoped write reads ownership, not a whole machine state, so the last fully read
        // state stands. Every consumer of FinalState — stop, emergency handoff, restoration
        // comparison — is fed by a path that does read one.
        FinalState = apply.FinalState ?? FinalState;
        LastOwnershipObservation = apply.Ownership;
        _engine.RecordSuccessfulWrite(decision);
        return decision;
    }

    /// <summary>Whether <see cref="Stop"/> would hand the fans over if it were called now.</summary>
    public bool WouldHandOver(bool handOverAgain) =>
        State == ThermalControllerStateKind.Manual ||
        (handOverAgain &&
         (HandoverUnconfirmed || (TriesUntilTheLaptopHasTheFans && !LaptopHasTheFans)));

    /// <summary>
    /// From now on every new stop hands the fans over and puts the performance state back once
    /// more, until <see cref="LaptopHasTheFans"/>.
    /// </summary>
    /// <remarks>
    /// Without it a stop writes nothing once the handover itself was confirmed, even if the
    /// performance state was then put back in one zone only.
    /// </remarks>
    public void KeepTryingToHandOver() => TriesUntilTheLaptopHasTheFans = true;

    /// <summary>Whether <see cref="KeepTryingToHandOver"/> was asked for.</summary>
    public bool TriesUntilTheLaptopHasTheFans { get; private set; }

    /// <summary>Ends the session: fans to firmware first, then the performance state.</summary>
    /// <param name="handOverAgain">
    /// Whether an earlier handover that was not confirmed is tried once more. Only for a new
    /// request from outside. The controller never tries again by itself.
    /// </param>
    /// <param name="onlyWhatWasNotSent">
    /// Whether that is only to send what an exchange that did not come back had held up: see
    /// <see cref="IThermalControlDevice.FinishHandover"/>. The performance state is left as it is then,
    /// because nobody asked for this, and somebody may have chosen another one meanwhile.
    /// </param>
    public ThermalSessionResult Stop(bool handOverAgain = false, bool onlyWhatWasNotSent = false)
    {
        bool holdsFans = State == ThermalControllerStateKind.Manual;
        bool handsOver = WouldHandOver(handOverAgain);
        if (handsOver)
        {
            _autoAttempted = false;
            _restoreAttempted &= onlyWhatWasNotSent || !TriesUntilTheLaptopHasTheFans;
            ReturnToAutoOnce(
                holdsFans
                    ? "Normal stop: firmware handoff before performance restoration."
                    : "New stop: another firmware handoff after one that was not confirmed.",
                onlyWhatWasNotSent);
            if (!onlyWhatWasNotSent && FinalState?.IsKnownAuto == true)
            {
                RestoreOriginalPerformanceOnce();
            }
        }

        bool restored = OriginalState is not null && FinalState?.IsAuto == true &&
            NonTelemetryStateEquals(OriginalState, FinalState);
        if (State != ThermalControllerStateKind.EmergencyStopped || restored)
        {
            State = ThermalControllerStateKind.Stopped;
        }

        bool nothingToHandOver = !handsOver && !HandoverUnconfirmed &&
            (_endedWithFansInAuto || LaptopHasTheFans);
        return new ThermalSessionResult(
            State,
            restored,
            FinalState?.IsAuto == true && !LaptopHasTheFans
                ? "Both fans were read in Auto, but a later read did not confirm it."
                : restored
                    ? "Thermal session stopped; firmware Auto was established before the " +
                        $"performance state was restored to {OriginalState!.Zone1PerformanceMode}."
                    : FinalState?.IsAuto == true
                        ? "Thermal session stopped in Auto, but performance restoration was " +
                            "incomplete."
                        : nothingToHandOver
                            ? "Nothing was handed over, because BladeControl had already found " +
                                "both fans in Auto."
                            : "FAN AUTO RESTORATION FAILED",
            OriginalState,
            FinalState,
            _decisions.ToArray(),
            _trace.ToArray())
        {
            NothingToHandOver = nothingToHandOver
        };
    }

    public void EmergencyHandoff(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (State != ThermalControllerStateKind.Manual)
        {
            return;
        }

        EmergencyAutoAndRestore(reason);
    }

    /// <summary>
    /// Ends the session without a write, because both fans were read in Auto and so are not ours
    /// any more.
    /// </summary>
    public void AbandonAfterOwnershipLoss(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (State != ThermalControllerStateKind.Manual)
        {
            return;
        }

        _engine.MarkEmergencyStopped();
        _endedWithFansInAuto = true;
        State = ThermalControllerStateKind.EmergencyStopped;
        AddTrace(new ThermalTraceEntry(
            ThermalTraceKind.State,
            0,
            _clock.UtcNow,
            $"Manual ownership lost: {reason}. No further firmware write was attempted."));
    }

    /// <summary>Adopts GPU limits re-derived after a performance change.</summary>
    public void AdoptGpuThermalLimits(GpuThermalLimits limits) =>
        _engine.AdoptGpuThermalLimits(limits);

    /// <summary>
    /// Makes a performance state chosen during the session the one that stopping puts back.
    /// </summary>
    /// <remarks>
    /// <para>The session promises to leave the machine as the user had it, and a user who picks
    /// another mode halfway through has changed what that is. Restoring the state from the start
    /// undid their choice without saying so.</para>
    /// <para>Refused for a state restoration cannot write back, by the same rule that refuses a
    /// start in one. The earlier state then stands: a promise that throws when it is kept is
    /// worse than an old one.</para>
    /// </remarks>
    /// <returns>False with a reason when the state cannot be restored.</returns>
    public bool TryAdoptRestorationState(ThermalMachineState state, out string? rejection)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (State != ThermalControllerStateKind.Manual)
        {
            rejection = "no session holds the fans";
            return false;
        }

        if (!RazerThermalControlDevice.TryCreateRestorationProfile(state, out _, out rejection))
        {
            return false;
        }

        // Read while this session holds Manual, which is never something to put back.
        OriginalState = InAuto(state);
        return true;
    }

    private static ThermalMachineState InAuto(ThermalMachineState state) => state with
    {
        Zone1FanMode = RazerFanMode.Auto,
        Zone2FanMode = RazerFanMode.Auto
    };

    private TelemetrySnapshot CollectTelemetry()
    {
        TelemetrySnapshot snapshot = _telemetry.GetSnapshot();
        AddTrace(new ThermalTraceEntry(
            ThermalTraceKind.Telemetry,
            ++_telemetrySequence,
            snapshot.Timestamp,
            FormatSample(snapshot)));
        return snapshot;
    }

    private void RecordDecision(ThermalDecision decision)
    {
        AddDecision(decision);
        AddTrace(new ThermalTraceEntry(
            ThermalTraceKind.Decision,
            decision.Sequence,
            decision.Timestamp,
            decision.Reason));
    }

    private void EmergencyAutoAndRestore(string reason)
    {
        _engine.MarkEmergencyStopped();
        ReturnToAutoOnce($"Emergency firmware handoff: {reason}");
        State = ThermalControllerStateKind.EmergencyStopped;
        if (FinalState?.IsKnownAuto == true)
        {
            RestoreOriginalPerformanceOnce();
        }
    }

    private void ReturnToAutoOnce(string reason, bool onlyWhatWasNotSent = false)
    {
        if (_autoAttempted)
        {
            return;
        }

        _autoAttempted = true;
        HandoverUnconfirmed = true;
        ThermalControlOperationResult auto = onlyWhatWasNotSent
            ? _control.FinishHandover()
            : _control.ReturnToFirmwareAuto();
        AddProtocolTrace(auto.Exchanges, reason);
        ReadBeforeTheHandover = auto.BeforeTheFirstWrite;
        FinalState = auto.FinalState;
        HandoverUnconfirmed = FinalState?.IsAuto != true;
        _confirmationTakenBack = false;
        if (!auto.Succeeded || !auto.AutoActive)
        {
            State = ThermalControllerStateKind.EmergencyStopped;
            AddTrace(new ThermalTraceEntry(
                ThermalTraceKind.State,
                0,
                _clock.UtcNow,
                $"FAN AUTO RESTORATION FAILED: {auto.Message}. " +
                "Nothing more is written until a new stop is requested."));
        }
    }

    private void RestoreOriginalPerformanceOnce()
    {
        if (_restoreAttempted || OriginalState is null || FinalState?.IsAuto != true)
        {
            return;
        }

        _restoreAttempted = true;
        ThermalControlOperationResult restore;
        try
        {
            restore = _control.RestorePerformance(OriginalState);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            // That exception alone is an answer: the read worked and shows something else than
            // the Auto from before. After any other one that Auto is still the last answer.
            _confirmationTakenBack = exception is PerformanceStateException;
            AddRestorationFailure(exception.Message);
            return;
        }

        AddProtocolTrace(restore.Exchanges, "Restore captured performance state after Auto verification");

        // A restore that began in Auto, as it normally does, writes no other fan mode, also when
        // it undoes its own write. If it could not read the laptop back, the Auto from before it is
        // kept as the last state that was reported here. The next line says whether that
        // still counts as confirmed.
        FinalState = restore.FinalState ?? FinalState;
        _confirmationTakenBack = restore.AnyWriteAttempted && restore.FinalState is null;
        if (!restore.Succeeded)
        {
            AddRestorationFailure(restore.Message);
        }
    }

    /// <summary>Has the laptop asked something, and says so when it does not answer.</summary>
    private T AskLaptop<T>(Func<T> ask)
    {
        try
        {
            return ask();
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            Found(ThermalTroubleKind.LaptopAnswer, exception.Message);
            throw;
        }
    }

    private void Found(
        ThermalTroubleKind kind,
        string reason,
        ThermalMachineState? lastRead = null,
        IReadOnlyList<RazerPerformanceReading>? reads = null) =>
        _troubleFound?.Invoke(new ThermalTrouble(kind, reason, lastRead) { Reads = reads ?? [] });

    private static ThermalTroubleKind KindOf(TelemetryHealth health) => health.Kind switch
    {
        TelemetryHealthKind.Critical => ThermalTroubleKind.Heat,
        TelemetryHealthKind.Stale => ThermalTroubleKind.OldReading,
        _ => ThermalTroubleKind.Reading
    };

    private void AddRestorationFailure(string message) =>
        AddTrace(new ThermalTraceEntry(
            ThermalTraceKind.State,
            0,
            _clock.UtcNow,
            $"PERFORMANCE RESTORATION FAILED: {message}"));

    private void AddProtocolTrace(
        IEnumerable<RazerExchangeTrace> exchanges,
        string operation)
    {
        foreach (RazerExchangeTrace exchange in exchanges)
        {
            AddTrace(new ThermalTraceEntry(
                ThermalTraceKind.Protocol,
                ++_protocolSequence,
                _clock.UtcNow,
                operation,
                exchange));
        }
    }

    private void AddDecision(ThermalDecision decision)
    {
        if (_decisions.Count == _historyCapacity)
        {
            _decisions.Dequeue();
        }

        _decisions.Enqueue(decision);
    }

    private void AddTrace(ThermalTraceEntry entry)
    {
        if (_trace.Count == _historyCapacity)
        {
            _trace.Dequeue();
        }

        _trace.Enqueue(entry);
    }

    private static bool NonTelemetryStateEquals(
        ThermalMachineState expected,
        ThermalMachineState actual) =>
        expected.Zone1PerformanceMode == actual.Zone1PerformanceMode &&
        expected.Zone2PerformanceMode == actual.Zone2PerformanceMode &&
        expected.Zone1FanMode == actual.Zone1FanMode &&
        expected.Zone2FanMode == actual.Zone2FanMode &&
        expected.CpuLevel == actual.CpuLevel &&
        expected.GpuLevel == actual.GpuLevel;

    private static string FormatSample(TelemetrySnapshot snapshot) =>
        $"CPU {FormatTemperature(snapshot.CpuPackageTemperatureCelsius)}; " +
        $"GPU {FormatTemperature(snapshot.GpuTemperatureCelsius)}";

    private static string FormatTemperature(TelemetryMetric<double> metric) =>
        metric.IsValid && metric.Value.HasValue
            ? $"{metric.Value.Value:F1} C"
            : $"unavailable ({metric.Diagnostic})";

    private static bool IsRecoverable(Exception exception) =>
        exception is not OutOfMemoryException and
        not StackOverflowException and
        not AccessViolationException;
}
