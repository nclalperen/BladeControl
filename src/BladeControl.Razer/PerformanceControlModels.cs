namespace BladeControl.Razer;

public sealed class PerformanceProfile
{
    private PerformanceProfile(
        RazerPerformanceMode performanceMode,
        RazerCpuPerformanceLevel? cpuLevel,
        RazerGpuPerformanceLevel? gpuLevel)
    {
        PerformanceMode = performanceMode;
        CpuLevel = cpuLevel;
        GpuLevel = gpuLevel;
    }

    public static PerformanceProfile Balanced { get; } = new(
        RazerPerformanceMode.Balanced,
        null,
        null);

    public static PerformanceProfile Silent { get; } = new(
        RazerPerformanceMode.Silent,
        null,
        null);

    public static PerformanceProfile Custom(
        RazerCpuPerformanceLevel cpuLevel,
        RazerGpuPerformanceLevel gpuLevel) => new(
            RazerPerformanceMode.Custom,
            cpuLevel,
            gpuLevel);

    public RazerPerformanceMode PerformanceMode { get; }

    public RazerFanMode FanMode => RazerFanMode.Auto;

    public RazerCpuPerformanceLevel? CpuLevel { get; }

    public RazerGpuPerformanceLevel? GpuLevel { get; }

    public bool IsCustom => PerformanceMode == RazerPerformanceMode.Custom;

    public override string ToString() => IsCustom
        ? $"Custom / Auto / CPU {CpuLevel} / GPU {GpuLevel}"
        : $"{PerformanceMode} / Auto";
}

public sealed class PerformanceState
{
    internal PerformanceState(RazerStatusSnapshot snapshot)
    {
        Snapshot = snapshot;
    }

    internal RazerStatusSnapshot Snapshot { get; }

    public RazerDeviceInfo Device => Snapshot.Device;

    public RazerFanReading Fan1 => Snapshot.Fan1;

    public RazerFanReading Fan2 => Snapshot.Fan2;

    public RazerModeReading Zone1Mode => Snapshot.Zone1Mode;

    public RazerModeReading Zone2Mode => Snapshot.Zone2Mode;

    public RazerCpuPerformanceLevel CpuPerformanceLevel =>
        Snapshot.CpuPerformanceLevel;

    public RazerGpuPerformanceLevel GpuPerformanceLevel =>
        Snapshot.GpuPerformanceLevel;

    public IReadOnlyList<RazerExchangeTrace> Exchanges => Snapshot.Exchanges;

    public bool ZonesAgree =>
        Zone1Mode.PerformanceMode == Zone2Mode.PerformanceMode &&
        Zone1Mode.FanMode == Zone2Mode.FanMode;
}

public enum PerformanceApplyOperationKind
{
    SetModeZone1,
    SetModeZone2,
    SetCpuLevel,
    SetGpuLevel
}

public sealed class PerformanceApplyOperation
{
    internal PerformanceApplyOperation(
        PerformanceApplyOperationKind kind,
        RazerPerformanceMode? performanceMode = null,
        RazerCpuPerformanceLevel? cpuLevel = null,
        RazerGpuPerformanceLevel? gpuLevel = null,
        RazerFanMode? fanMode = null)
    {
        Kind = kind;
        PerformanceMode = performanceMode;
        CpuLevel = cpuLevel;
        GpuLevel = gpuLevel;
        FanMode = fanMode;
    }

    /// <summary>The fan mode written alongside the performance mode, and left as it was.</summary>
    /// <remarks>
    /// <c>0x0D02</c> carries performance mode and fan mode in one write, so changing one means
    /// restating the other. Performance Control used to restate it as Auto unconditionally,
    /// which made every performance change silently hand the fans back to firmware — the exact
    /// mirror of the bug fan control had in the other direction.
    /// </remarks>
    public RazerFanMode? FanMode { get; }

    public PerformanceApplyOperationKind Kind { get; }

    public string Description => Kind switch
    {
        PerformanceApplyOperationKind.SetModeZone1 =>
            $"SET Zone 1 {PerformanceMode} + {FanMode}",
        PerformanceApplyOperationKind.SetModeZone2 =>
            $"SET Zone 2 {PerformanceMode} + {FanMode}",
        PerformanceApplyOperationKind.SetCpuLevel => $"SET CPU {CpuLevel}",
        PerformanceApplyOperationKind.SetGpuLevel => $"SET GPU {GpuLevel}",
        _ => Kind.ToString()
    };

    internal RazerPerformanceMode? PerformanceMode { get; }

    internal RazerCpuPerformanceLevel? CpuLevel { get; }

    internal RazerGpuPerformanceLevel? GpuLevel { get; }
}

public sealed class PerformanceApplyPlan
{
    internal PerformanceApplyPlan(IReadOnlyList<PerformanceApplyOperation> operations)
    {
        Operations = operations.ToArray();
    }

    public IReadOnlyList<PerformanceApplyOperation> Operations { get; }

    public bool IsNoOp => Operations.Count == 0;
}

public sealed record PerformanceOperationResult(
    PerformanceApplyOperation Operation,
    bool Succeeded,
    RazerExchangeTrace? Exchange,
    string? FailureReason);

public sealed record PerformanceVerificationResult(bool Succeeded, string Message);

public enum PerformanceApplyOutcome
{
    Applied,
    NoChangesRequired,
    Failed,
    Restored,
    RestorationFailed,

    /// <summary>Not tried, because of the state the laptop is in. Nothing was written.</summary>
    Refused
}

public sealed class PerformanceRestorationResult
{
    internal PerformanceRestorationResult(
        bool succeeded,
        PerformanceApplyPlan? plan,
        IReadOnlyList<PerformanceOperationResult> operations,
        PerformanceState? finalState,
        string message)
    {
        Succeeded = succeeded;
        Plan = plan;
        Operations = operations.ToArray();
        FinalState = finalState;
        Message = message;
    }

    public bool Succeeded { get; }

    public PerformanceApplyPlan? Plan { get; }

    public IReadOnlyList<PerformanceOperationResult> Operations { get; }

    public PerformanceState? FinalState { get; }

    public string Message { get; }
}

public sealed class PerformanceApplyResult
{
    internal PerformanceApplyResult(
        PerformanceState initialState,
        PerformanceProfile requestedProfile,
        PerformanceApplyPlan plan,
        IReadOnlyList<PerformanceOperationResult> operations,
        PerformanceState? finalState,
        PerformanceVerificationResult verification,
        PerformanceApplyOutcome outcome,
        PerformanceRestorationResult? restoration)
    {
        InitialState = initialState;
        RequestedProfile = requestedProfile;
        Plan = plan;
        Operations = operations.ToArray();
        FinalState = finalState;
        Verification = verification;
        Outcome = outcome;
        Restoration = restoration;
    }

    /// <summary>The answer to a change that was refused before anything was written.</summary>
    /// <param name="state">What the laptop is on, and stays on.</param>
    /// <param name="requestedProfile">What was asked for.</param>
    /// <param name="reason">One sentence for the person who asked.</param>
    public static PerformanceApplyResult Refuse(
        PerformanceState state,
        PerformanceProfile requestedProfile,
        string reason)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(requestedProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new PerformanceApplyResult(
            state,
            requestedProfile,
            new PerformanceApplyPlan([]),
            [],
            finalState: null,
            new PerformanceVerificationResult(false, reason),
            PerformanceApplyOutcome.Refused,
            restoration: null);
    }

    public PerformanceState InitialState { get; }

    public PerformanceProfile RequestedProfile { get; }

    public PerformanceApplyPlan Plan { get; }

    public IReadOnlyList<PerformanceOperationResult> Operations { get; }

    public PerformanceOperationResult? FailedOperation =>
        Operations.FirstOrDefault(operation => !operation.Succeeded);

    public PerformanceState? FinalState { get; }

    public PerformanceState LastVerifiedState =>
        Restoration?.FinalState ?? FinalState ?? InitialState;

    public PerformanceVerificationResult Verification { get; }

    public PerformanceApplyOutcome Outcome { get; }

    public PerformanceRestorationResult? Restoration { get; }

    public bool Succeeded =>
        Outcome is PerformanceApplyOutcome.Applied or
            PerformanceApplyOutcome.NoChangesRequired;
}

public sealed class PerformanceCapabilityException : Exception
{
    internal PerformanceCapabilityException(string message)
        : base(message)
    {
    }
}

public sealed class PerformanceStateException : Exception
{
    internal PerformanceStateException(string message, RazerPerformanceReading? observed = null)
        : base(message)
    {
        Observed = observed;
    }

    /// <summary>The state that was refused, when it was read before the first write.</summary>
    internal RazerPerformanceReading? Observed { get; }
}

/// <summary>
/// The performance modes that one read found, with the levels when it asked for them.
/// </summary>
public sealed record RazerPerformanceReading(
    RazerPerformanceMode Zone1Mode,
    RazerPerformanceMode Zone2Mode,
    RazerCpuPerformanceLevel? CpuLevel = null,
    RazerGpuPerformanceLevel? GpuLevel = null)
{
    internal static RazerPerformanceReading Of(PerformanceState state) => new(
        state.Zone1Mode.PerformanceMode,
        state.Zone2Mode.PerformanceMode,
        state.CpuPerformanceLevel,
        state.GpuPerformanceLevel);

    internal static RazerPerformanceReading Of(FanControlState state) => new(
        state.Zone1Mode.PerformanceMode,
        state.Zone2Mode.PerformanceMode,
        state.CpuPerformanceLevel,
        state.GpuPerformanceLevel);

    internal static RazerPerformanceReading Of(RazerOwnershipObservation observation) => new(
        observation.Zone1PerformanceMode,
        observation.Zone2PerformanceMode);
}

public sealed record PerformanceSelfTestStageResult(
    string Stage,
    PerformanceProfile Target,
    PerformanceApplyResult ApplyResult);

public sealed class PerformanceSelfTestResult
{
    internal PerformanceSelfTestResult(
        PerformanceState initialState,
        IReadOnlyList<PerformanceSelfTestStageResult> stages,
        bool succeeded,
        string message)
    {
        InitialState = initialState;
        Stages = stages.ToArray();
        Succeeded = succeeded;
        Message = message;
    }

    public PerformanceState InitialState { get; }

    public IReadOnlyList<PerformanceSelfTestStageResult> Stages { get; }

    public bool Succeeded { get; }

    public string Message { get; }

    public PerformanceState LastVerifiedState =>
        Stages.Count == 0
            ? InitialState
            : Stages[^1].ApplyResult.LastVerifiedState;
}

public sealed class PerformanceSelfTestPreconditionException : Exception
{
    internal PerformanceSelfTestPreconditionException(
        string message,
        PerformanceState initialState)
        : base(message)
    {
        InitialState = initialState;
    }

    public PerformanceState InitialState { get; }
}
