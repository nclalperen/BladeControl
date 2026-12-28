namespace BladeControl.UI.Stress;

/// <summary>What the app tells the child process that makes the load.</summary>
public abstract record StressOrder;

/// <summary>Start the load. Sent once, and only after the right <see cref="StressHello"/>.</summary>
/// <param name="Load">One of <see cref="StressLoad"/>.</param>
/// <param name="Seconds">How long.</param>
/// <param name="Strength">The highest strength allowed, in percent.</param>
/// <param name="DryRun">Judge everything, but make no load.</param>
public sealed record StressGo(string Load, int Seconds, int Strength, bool DryRun) : StressOrder;

/// <summary>The app is still there. Without it the child ends the test.</summary>
public sealed record StressBeat : StressOrder;

/// <param name="Why">One of <see cref="StressStopWhy"/>.</param>
public sealed record StressStop(string Why) : StressOrder;

/// <summary>What the child process says.</summary>
public abstract record StressMessage;

/// <summary>The first line. The child makes no load before it was told to.</summary>
/// <param name="Protocol">Which form the messages have.</param>
/// <param name="Version">Which build the child is, commit included.</param>
/// <param name="NeverHere">What cannot run, on this laptop or in this version. Empty when all is possible.</param>
public sealed record StressHello(
    int Protocol,
    string Version,
    IReadOnlyList<StressNeverHere> NeverHere) : StressMessage;

/// <param name="Load">"Cpu" or "Gpu". Without one of them, both together are not possible either.</param>
/// <param name="Reason">One of <see cref="StressRefusal"/>.</param>
public sealed record StressNeverHere(string Load, string Reason);

/// <summary>The test does not start.</summary>
/// <param name="Reason">One of <see cref="StressRefusal"/>.</param>
/// <param name="Celsius">What was read, when it is too warm to start.</param>
/// <param name="BelowCelsius">What it has to be below, when it is too warm to start.</param>
/// <param name="Detail">For Diagnostics. Never the sentence that is shown.</param>
public sealed record StressRefused(
    string Reason,
    double? Celsius,
    double? BelowCelsius,
    string? Detail) : StressMessage;

/// <summary>How the test stands. It comes with every change and at least once a second.</summary>
/// <param name="Phase">One of <see cref="StressPhase"/>.</param>
/// <param name="Strength">In percent. With both chips the higher of the two.</param>
/// <param name="CpuStrength">Null when the CPU is not under load.</param>
/// <param name="GpuStrength">Null when the GPU is not under load.</param>
/// <param name="WantedStrength">The highest strength allowed.</param>
/// <param name="SecondsLeft">Whole seconds, rounded up.</param>
/// <param name="HeldBackBy">One of <see cref="StressHeldBy"/>, or null.</param>
/// <param name="CpuCelsius">The newest reading, or null.</param>
/// <param name="GpuCelsius">The newest reading, or null.</param>
public sealed record StressState(
    string Phase,
    int Strength,
    int? CpuStrength,
    int? GpuStrength,
    int WantedStrength,
    int SecondsLeft,
    string? HeldBackBy,
    double? CpuCelsius,
    double? GpuCelsius) : StressMessage;

/// <summary>The last line of a test that had started.</summary>
/// <param name="Reason">One of <see cref="StressEndReason"/>.</param>
/// <param name="SecondsRun">Until the load was gone.</param>
/// <param name="HighestStrength">In percent.</param>
/// <param name="CpuHighest">The highest reading, or null.</param>
/// <param name="GpuHighest">The highest reading, or null.</param>
/// <param name="LimitCelsius">The number that was reached, when heat ended it.</param>
/// <param name="LoadGone">False when the load did not confirm that it has stopped.</param>
/// <param name="Detail">For Diagnostics. Never the sentence that is shown.</param>
public sealed record StressEnded(
    string Reason,
    int SecondsRun,
    int HighestStrength,
    double? CpuHighest,
    double? GpuHighest,
    double? LimitCelsius,
    bool LoadGone,
    string? Detail) : StressMessage;

/// <summary>What is put under load.</summary>
public static class StressLoad
{
    public const string Cpu = "Cpu";
    public const string Gpu = "Gpu";
    public const string Both = "Both";
}

public static class StressPhase
{
    public const string Climbing = "Climbing";
    public const string Holding = "Holding";
    public const string HeldBack = "HeldBack";
    public const string Stopping = "Stopping";
}

/// <summary>What keeps the load below the wanted strength. That is ordinary.</summary>
public static class StressHeldBy
{
    public const string CpuHeat = "CpuHeat";
    public const string GpuHeat = "GpuHeat";
    public const string SlowReading = "SlowReading";
}

/// <summary>Why a test ended.</summary>
public static class StressEndReason
{
    public const string TimeOver = "TimeOver";
    public const string StoppedByUser = "StoppedByUser";
    public const string CpuHeat = "CpuHeat";
    public const string GpuHeat = "GpuHeat";
    public const string Emergency = "Emergency";
    public const string Fault = "Fault";
    public const string FanControlEnded = "FanControlEnded";
    public const string ModeChanged = "ModeChanged";
    public const string NoContact = "NoContact";
    public const string NoReadings = "NoReadings";
    public const string SlowReadings = "SlowReadings";
    public const string OnBattery = "OnBattery";
    public const string Sleep = "Sleep";
    public const string Locked = "Locked";
    public const string SignOut = "SignOut";
    public const string OwnerSilent = "OwnerSilent";
    public const string Hidden = "Hidden";
    public const string GuardLate = "GuardLate";
    public const string LoadStuck = "LoadStuck";
    public const string LoadFault = "LoadFault";
    public const string BadOrder = "BadOrder";

    /// <summary>Said by the app alone: the process is gone, and did not say why.</summary>
    public const string ProcessLost = "ProcessLost";
}

/// <summary>Why a test does not start.</summary>
public static class StressRefusal
{
    public const string ServiceMissing = "ServiceMissing";
    public const string ServiceTooOld = "ServiceTooOld";
    public const string Emergency = "Emergency";
    public const string Fault = "Fault";
    public const string Busy = "Busy";
    public const string FixedUnwatched = "FixedUnwatched";
    public const string NoReadings = "NoReadings";
    public const string CpuTooWarm = "CpuTooWarm";
    public const string GpuTooWarm = "GpuTooWarm";
    public const string OnBattery = "OnBattery";
    public const string AlreadyRunning = "AlreadyRunning";
    public const string NoSuitableProcessor = "NoSuitableProcessor";
    public const string NoSuitableGraphicsCard = "NoSuitableGraphicsCard";
    public const string GraphicsRescueOff = "GraphicsRescueOff";

    /// <summary>
    /// This version puts no load on a graphics card. The app knows it before any child says so.
    /// </summary>
    public const string GraphicsLoadOff = "GraphicsLoadOff";

    public const string CpuBoost = "CpuBoost";
    public const string Sleep = "Sleep";
    public const string Locked = "Locked";

    /// <summary>Said by the app alone.</summary>
    public const string ProgramMissing = "ProgramMissing";

    /// <summary>Said by the app alone.</summary>
    public const string OtherVersion = "OtherVersion";
}

/// <summary>Why the app stops a test.</summary>
public static class StressStopWhy
{
    public const string User = "User";
    public const string Hidden = "Hidden";
    public const string ModeChange = "ModeChange";
    public const string SignOut = "SignOut";
}
