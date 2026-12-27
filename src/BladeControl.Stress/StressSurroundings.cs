using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Everything the guard sees and hears besides the load itself.</summary>
/// <param name="Wait">
/// Lets the given time pass between two looks of the guard. A test moves its clock here.
/// </param>
public sealed record StressSurroundings(
    IStressService Service,
    IStressOwner Owner,
    IMachineSignals Machine,
    IOneStressTest OneTest,
    IStressProcess Process,
    TimeProvider Clock,
    Action<TimeSpan> Wait)
{
    /// <summary>A second look at the graphics card. The higher temperature counts.</summary>
    public IGpuThermometer? GpuThermometer { get; init; }
}

/// <summary>What the guard asks the service. It only reads.</summary>
/// <remarks>
/// Every question returns its task at once, however long the answer takes. The guard never asks a
/// second one before the first has ended, because the service answers one at a time.
/// </remarks>
public interface IStressService
{
    /// <summary>Asks for the state and the temperatures. Fails without a good answer.</summary>
    Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Asks for the performance mode and its levels, which the status does not name. Null when the
    /// service refuses. May take long: it waits for a control cycle and then for the laptop.
    /// </summary>
    Task<PerformanceInForce?> LookAtPerformanceAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Asks for the limits that Dynamic would have for the graphics card. The status only has them
    /// while Dynamic or a watched Fixed runs. Null when they are not known.
    /// </summary>
    Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken);
}

/// <summary>One good answer of the service.</summary>
/// <param name="Reading">Null when the service has no temperatures to give.</param>
public sealed record ServiceAnswer(RuntimeStatusDto Status, ServiceReading? Reading);

/// <summary>Temperatures, and how long it took to read them.</summary>
/// <remarks>The same reading may come several times. Its timestamps tell.</remarks>
public sealed record ServiceReading(ThermalTelemetrySampleDto Sample, TimeSpan Took);

/// <summary>The performance mode and its levels, in the service's words.</summary>
public sealed record PerformanceInForce(string Mode, string CpuLevel, string GpuLevel)
{
    internal bool IsCpuBoost => Mode == "Custom" && CpuLevel == "Boost";
}

/// <summary>The one who ordered the test: the app or the command line.</summary>
public interface IStressOwner
{
    /// <summary>What was heard of the owner so far. Returns at once.</summary>
    OwnerSignals Read();

    /// <summary>Tells the owner how the test stands. Returns at once.</summary>
    void Say(StressState state);
}

/// <summary>What was heard of the owner since the order.</summary>
/// <param name="Beats">How many signs of life. The guard only sees whether it grows.</param>
/// <param name="Stop">Why it wants the test to end, or null.</param>
/// <param name="SentSomethingUnknown">Whether a line was not understood.</param>
/// <param name="IsGone">Whether the way to it is closed.</param>
public readonly record struct OwnerSignals(
    long Beats,
    StressStopRequest? Stop = null,
    bool SentSomethingUnknown = false,
    bool IsGone = false);

/// <summary>What Windows says about the laptop.</summary>
public interface IMachineSignals
{
    /// <summary>The newest that is known. Returns at once.</summary>
    MachineSignals Read();
}

/// <param name="OnBattery">Not on mains, or not known.</param>
/// <param name="Sleeps">Windows said that the laptop goes to sleep. Stays true.</param>
/// <param name="Locked">Windows is locked, or another user is at the screen.</param>
/// <param name="SigningOut">The user signs out, or Windows ends.</param>
/// <param name="GraphicsRescueOff">
/// Whether Windows would not free a graphics card that hangs. Not known refuses load on it as well.
/// Only counts before the start.
/// </param>
public readonly record struct MachineSignals(
    bool OnBattery = false,
    bool Sleeps = false,
    bool Locked = false,
    bool SigningOut = false,
    bool? GraphicsRescueOff = null);

/// <summary>Sees to it that only one test runs on the laptop, whoever started it.</summary>
public interface IOneStressTest
{
    /// <summary>Takes the turn, or returns null when another test has it. Returns at once.</summary>
    IDisposable? TryTake();
}

/// <summary>The process that the load lives in.</summary>
public interface IStressProcess
{
    /// <summary>
    /// Ends this process, because the load in it does not stop. Tells the owner first if that is
    /// possible at once.
    /// </summary>
    void EndNow(StressEnded end);
}

/// <summary>The temperature of the graphics card, read without the service.</summary>
public interface IGpuThermometer
{
    /// <summary>
    /// The newest value, or null when there is none. Returns at once, so it is read elsewhere.
    /// </summary>
    double? Celsius { get; }
}
