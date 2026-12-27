using System.Diagnostics;

namespace BladeControl.Razer;

/// <summary>
/// Both zones' performance and fan mode, read as a pair, with the moment the second response
/// arrived.
/// </summary>
/// <remarks>
/// <para>Two GET 0x0D82 exchanges and nothing else. This is what "does BladeControl still own
/// the fans" actually needs; fan state (0x0D81) and performance levels (0x0D87) answer
/// different questions and are read separately when those questions are being asked.</para>
/// <para><see cref="CompletedTimestamp"/> is a raw <see cref="Stopwatch"/> timestamp taken
/// immediately after the second response, not when the enclosing operation finished. An
/// observation that reports itself fresher than it is would let a stale reading satisfy a
/// watchdog deadline, so the stamp is placed at the read, never at the return.</para>
/// </remarks>
public sealed record RazerOwnershipObservation(
    RazerPerformanceMode Zone1PerformanceMode,
    RazerFanMode Zone1FanMode,
    RazerPerformanceMode Zone2PerformanceMode,
    RazerFanMode Zone2FanMode,
    long CompletedTimestamp,
    IReadOnlyList<RazerExchangeTrace> Exchanges)
{
    public bool ZonesAgree =>
        Zone1PerformanceMode == Zone2PerformanceMode && Zone1FanMode == Zone2FanMode;

    /// <summary>Both zones agree and hold Manual, in whatever performance mode.</summary>
    /// <remarks>
    /// Ownership is about the fan mode. A session runs in the performance mode the user chose
    /// and preserves it, so a machine held in Silent + Manual is owned exactly as much as one
    /// in Balanced + Manual. The mode still has to be one this build can name, because losing
    /// track of it would mean not being able to write it back.
    /// </remarks>
    public bool IsOwnedManual => ZonesAgree &&
        Zone1FanMode == RazerFanMode.Manual &&
        Zone1PerformanceMode.IsKnown;

    public bool IsBalancedManual => IsOwnedManual &&
        Zone1PerformanceMode == RazerPerformanceMode.Balanced;

    public bool IsAuto => ZonesAgree && Zone1FanMode == RazerFanMode.Auto;

    /// <summary>Both zones agree and hold Auto, in a performance mode we can name.</summary>
    public bool IsKnownAuto => IsAuto && Zone1PerformanceMode.IsKnown;

    /// <summary>How long ago the second 0x0D82 response arrived.</summary>
    public TimeSpan Age => Stopwatch.GetElapsedTime(CompletedTimestamp);

    public string Describe() =>
        $"zone 1 {Zone1PerformanceMode} / {Zone1FanMode}, " +
        $"zone 2 {Zone2PerformanceMode} / {Zone2FanMode}";
}

/// <summary>
/// The firmware-reported fan state of both zones after a target write.
/// </summary>
/// <remarks>
/// 0x0D81 returns what firmware reports for the fan, which is the commanded target echoed
/// back. It is not a tachometer reading and no part of this system treats it as one.
/// </remarks>
public sealed record RazerFanStateObservation(
    int Zone1FirmwareReportedRpm,
    int Zone2FirmwareReportedRpm,
    IReadOnlyList<RazerExchangeTrace> Exchanges);

/// <summary>Outcome of a thermal fan-target write, with the reads that justified it.</summary>
public sealed record ThermalFanTargetResult(
    bool Succeeded,
    bool AnyWriteAttempted,
    bool AutoRecoveryAttempted,
    bool AutoActive,
    string Message,
    RazerOwnershipObservation? OwnershipAfterWrite,
    FanControlState? RecoveredState,
    IReadOnlyList<RazerExchangeTrace> Exchanges)
{
    /// <summary>
    /// True when the laptop already had both fans before the write, so nothing was written.
    /// </summary>
    /// <remarks><see cref="OwnershipAfterWrite"/> is then what was read instead of a write.</remarks>
    public bool FansWereInAuto { get; init; }

    /// <summary>
    /// The modes that were read before and after a write that failed, whatever made it fail. Empty
    /// when it worked, or when the laptop did not answer.
    /// </summary>
    public IReadOnlyList<RazerPerformanceReading> ModesAroundTheFailure { get; init; } = [];

    /// <summary>
    /// True when the write failed only because the service ends and there was no time left for its next
    /// exchange, and nothing had gone wrong before.
    /// </summary>
    public bool FailedForLackOfTime { get; init; }
}

public sealed partial class RazerClient
{
    private const string SecondQuestionFailed = " The second question failed.";

    /// <summary>
    /// Reads both zones' performance and fan mode: two GET 0x0D82 exchanges.
    /// </summary>
    internal RazerOwnershipObservation ReadOwnershipObservation()
    {
        RazerModeReading zone1 = GetPerformanceAndFanMode(RazerZone.Zone1, believeEmpty: true);
        RazerModeReading zone2 = GetPerformanceAndFanMode(RazerZone.Zone2, believeEmpty: true);

        // Stamped here, between the second response and anything else, so the age this
        // observation reports is the age of the read rather than of the operation.
        long completed = Stopwatch.GetTimestamp();
        return new RazerOwnershipObservation(
            zone1.PerformanceMode,
            zone1.FanMode,
            zone2.PerformanceMode,
            zone2.FanMode,
            completed,
            [zone1.Exchange, zone2.Exchange]);
    }

    /// <summary>Reads both zones' firmware-reported fan state: two GET 0x0D81 exchanges.</summary>
    internal RazerFanStateObservation ReadFanStateObservation()
    {
        RazerFanReading fan1 = GetFanRpm(RazerZone.Zone1);
        RazerFanReading fan2 = GetFanRpm(RazerZone.Zone2);
        return new RazerFanStateObservation(
            fan1.FirmwareReportedRpm,
            fan2.FirmwareReportedRpm,
            [fan1.Exchange, fan2.Exchange]);
    }

    /// <summary>
    /// Applies a dynamic thermal fan target using only the exchanges the operation consumes.
    /// </summary>
    /// <remarks>
    /// <para>This used to call the generic six-GET <c>ReadCompleteStatus</c> helper twice — once
    /// as a precondition and once as verification — for a total of sixteen HID exchanges per
    /// target change. Ten of those reads fed no predicate: the precondition only ever checked
    /// ownership, and CPU/GPU performance levels (0x0D87) have no bearing on whether a fan
    /// target was written. On a 500 ms control period with roughly 390 ms already spent
    /// acquiring telemetry, that surplus was the direct cause of the observed cycle
    /// overruns.</para>
    /// <para>The sequence is now exactly what is validated:</para>
    /// <code>
    /// 0x0D82 Z1, Z2   precondition: ownership still Manual, zones agree, mode known
    /// 0x0D01 Z1, Z2   the write, echo-validated as before
    /// 0x0D81 Z1, Z2   verification: firmware-reported fan state equals the commanded target
    /// 0x0D82 Z1, Z2   verification: ownership still held, zones still agree
    /// </code>
    /// <para>Nothing is weakened. Every check that existed still runs against a read that was
    /// actually taken; the reads that were dropped were the ones nothing looked at. Failure
    /// still routes to <c>AttemptEmergencyAuto</c>, which keeps its full state read because a
    /// recovery genuinely needs the complete picture.</para>
    /// <para>If the precondition finds both fans in Auto, nothing is written and the result says
    /// so. Any other state that is not owned throws.</para>
    /// <para>Verification reads fan state before ownership deliberately: it puts the 0x0D82
    /// pair last, so the ownership observation this returns is the freshest thing in the
    /// operation.</para>
    /// <para>A pair of reads that would stop or fail the operation is asked for once more, and only
    /// the second answer counts: the laptop sometimes gives an empty one, which reads as Balanced
    /// and Auto or as 0 RPM. A read that fails is not repeated here, and a write never is. If the
    /// second question fails, the first answer counts, except that it never says who else has the
    /// fans. The reason then says so.</para>
    /// <para>A single question whose answer belongs to another request is asked again by
    /// <see cref="Ask"/>, at most <see cref="MoreTriesInOneFanWrite"/> times in one write. The
    /// handover after a failed one has its own limit.</para>
    /// </remarks>
    internal ThermalFanTargetResult ApplyThermalFanTarget(FanRpm target)
    {
        if (!target.IsValid || target.Value < 3000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(target),
                target,
                "Thermal Control V1 fan targets must be 3000..5000 RPM in 100-RPM increments.");
        }

        return WriteHeldFans(target, target, keepMode: false);
    }

    /// <summary>
    /// Sets each fan to its own speed while Fixed holds them, from 2000 RPM up.
    /// </summary>
    /// <remarks>
    /// The same exchanges and checks as <see cref="ApplyThermalFanTarget"/>, so it never takes
    /// fans that it finds in Auto. <see cref="ApplyFanControlProfile"/> does, and is for the
    /// moment when the user chooses Fixed. If the write fails, the handover keeps the performance
    /// mode: Fixed also works in states that could not be written back afterwards.
    /// </remarks>
    internal ThermalFanTargetResult ApplyFixedFanTargets(FanRpm fan1, FanRpm fan2)
    {
        if (!fan1.IsValid || !fan2.IsValid)
        {
            throw new ArgumentException("Both fan speeds must be valid FanRpm values.");
        }

        return WriteHeldFans(fan1, fan2, keepMode: true);
    }

    private ThermalFanTargetResult WriteHeldFans(FanRpm fan1, FanRpm fan2, bool keepMode) =>
        WithAtMost(
            MoreTriesInOneFanWrite,
            () => WriteHeldFansOnce(fan1, fan2, keepMode));

    private ThermalFanTargetResult WriteHeldFansOnce(FanRpm fan1, FanRpm fan2, bool keepMode)
    {
        var exchanges = new List<RazerExchangeTrace>(8);

        // --- Precondition: ownership only ---------------------------------------------------
        RazerOwnershipObservation before = ReadOwnershipObservation();
        exchanges.AddRange(before.Exchanges);
        if (!before.IsOwnedManual)
        {
            // One answer alone is not enough to leave the fans to something else. So Auto that
            // could not be asked about again is a failure too, and the caller hands them over.
            before = TryRead(ReadOwnershipObservation) ?? throw new FanControlStateException(
                "A fan target requires verified Manual fan mode in both zones, " +
                $"in a known performance mode; firmware reported {before.Describe()}, " +
                "and the second question failed. No SET was sent.",
                RazerPerformanceReading.Of(before));
            exchanges.AddRange(before.Exchanges);
        }

        if (before.IsKnownAuto)
        {
            // Not a failed write: something else has the fans, and they must be left to it.
            return new ThermalFanTargetResult(
                false,
                false,
                false,
                true,
                $"Both fans were already in Auto: {before.Describe()}. No SET was sent.",
                before,
                null,
                exchanges)
            {
                FansWereInAuto = true
            };
        }

        if (!before.IsOwnedManual)
        {
            throw new FanControlStateException(
                "A fan target requires verified Manual fan mode in both zones, " +
                $"in a known performance mode; firmware reported {before.Describe()}. " +
                "No SET was sent.",
                RazerPerformanceReading.Of(before));
        }

        RazerPerformanceMode? recoveryMode = keepMode ? before.Zone1PerformanceMode : null;

        // --- The write ------------------------------------------------------------------------
        FanControlOperation[] operations =
        [
            new(FanControlOperationKind.SetFan1Rpm, fan1),
            new(FanControlOperationKind.SetFan2Rpm, fan2)
        ];
        foreach (FanControlOperation operation in operations)
        {
            try
            {
                exchanges.Add(ExecuteFanOperation(operation));
            }
            catch (Exception exception) when (IsOperationalFailure(exception))
            {
                return Recover(
                    exchanges,
                    recoveryMode,
                    $"{operation.Description} failed: {exception.Message}") with
                {
                    FailedForLackOfTime = IsLackOfTime(exception)
                };
            }
        }

        // --- Verification: fan state, then ownership last -------------------------------------
        RazerFanStateObservation fanState;
        RazerOwnershipObservation after;
        string secondQuestion = string.Empty;
        bool sawAnotherSpeed = false;
        try
        {
            fanState = ReadFanStateObservation();
            exchanges.AddRange(fanState.Exchanges);
            if (fanState.Zone1FirmwareReportedRpm != fan1.Value ||
                fanState.Zone2FirmwareReportedRpm != fan2.Value)
            {
                sawAnotherSpeed = true;
                if (TryRead(ReadFanStateObservation) is { } secondFanState)
                {
                    fanState = secondFanState;
                    exchanges.AddRange(fanState.Exchanges);
                }
                else
                {
                    secondQuestion = SecondQuestionFailed;
                }
            }

            after = ReadOwnershipObservation();
            exchanges.AddRange(after.Exchanges);
            if (!after.IsOwnedManual ||
                after.Zone1PerformanceMode != before.Zone1PerformanceMode)
            {
                if (TryRead(ReadOwnershipObservation) is { } secondAfter)
                {
                    after = secondAfter;
                    exchanges.AddRange(after.Exchanges);
                }
                else
                {
                    secondQuestion = SecondQuestionFailed;
                }
            }
        }
        catch (Exception exception) when (IsOperationalFailure(exception))
        {
            return Recover(
                exchanges,
                recoveryMode,
                $"Thermal target readback failed: {exception.Message}{secondQuestion}") with
            {
                FailedForLackOfTime = IsLackOfTime(exception) && !sawAnotherSpeed
            };
        }

        if (!after.IsOwnedManual)
        {
            return Recover(
                exchanges,
                recoveryMode,
                "Fan ownership was lost during the target write; firmware reported " +
                $"{after.Describe()}.{secondQuestion}") with
            {
                ModesAroundTheFailure = Modes(before, after)
            };
        }

        // The mode is now the user's rather than a constant, so it has to be compared rather
        // than assumed. Checking IsBalancedManual at both ends used to pin the mode as a side
        // effect of pinning Balanced; with the mode preserved, that side effect is gone and
        // something changing the performance mode mid-write would otherwise pass unnoticed.
        if (after.Zone1PerformanceMode != before.Zone1PerformanceMode ||
            after.Zone2PerformanceMode != before.Zone2PerformanceMode)
        {
            return Recover(
                exchanges,
                recoveryMode,
                "The performance mode changed during the target write; firmware reported " +
                $"{before.Describe()} before and {after.Describe()} after.{secondQuestion}") with
            {
                ModesAroundTheFailure = Modes(before, after)
            };
        }

        if (fanState.Zone1FirmwareReportedRpm != fan1.Value ||
            fanState.Zone2FirmwareReportedRpm != fan2.Value)
        {
            return Recover(
                exchanges,
                recoveryMode,
                $"Exact thermal target validation failed: expected {fan1.Value}/{fan2.Value}, " +
                $"received {fanState.Zone1FirmwareReportedRpm}/" +
                $"{fanState.Zone2FirmwareReportedRpm}.{secondQuestion}") with
            {
                ModesAroundTheFailure = Modes(before, after)
            };
        }

        return new ThermalFanTargetResult(
            true,
            true,
            false,
            false,
            fan1 == fan2
                ? $"Firmware reported the exact {fan1.Value} RPM target for both fans."
                : $"Firmware reported the exact targets of {fan1.Value}/{fan2.Value} RPM.",
            after,
            null,
            exchanges);
    }

    /// <summary>Asks a second question. Null when it fails.</summary>
    private static T? TryRead<T>(Func<T> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (IsOperationalFailure(exception))
        {
            return null;
        }
    }

    private static bool IsLackOfTime(Exception exception) =>
        exception is CallNotBackException { IsForLackOfTime: true };

    private static RazerPerformanceReading[] Modes(
        RazerOwnershipObservation before,
        RazerOwnershipObservation after) =>
        [RazerPerformanceReading.Of(before), RazerPerformanceReading.Of(after)];

    /// <summary>
    /// Hands the fans back to firmware after a failed target write.
    /// </summary>
    /// <remarks>
    /// The recovery keeps its full state read. Narrow reads are right when the question is
    /// narrow; establishing that firmware has safely taken the fans back is not.
    /// </remarks>
    private ThermalFanTargetResult Recover(
        List<RazerExchangeTrace> exchanges,
        RazerPerformanceMode? mode,
        string message)
    {
        FanAutoRecoveryResult recovery = HandOver(() => AttemptEmergencyAuto(mode));
        exchanges.AddRange(recovery.Operations
            .Where(operation => operation.Exchange is not null)
            .Select(operation => operation.Exchange!));
        return new ThermalFanTargetResult(
            false,
            true,
            true,
            recovery.FinalState?.IsKnownAuto == true,
            message,
            null,
            recovery.FinalState,
            exchanges);
    }
}
