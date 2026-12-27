using BladeControl.Razer;
using BladeControl.Thermal;

namespace BladeControl.Runtime;

public sealed record RuntimeRazerModeState(
    RazerPerformanceMode Zone1PerformanceMode,
    RazerFanMode Zone1FanMode,
    RazerPerformanceMode Zone2PerformanceMode,
    RazerFanMode Zone2FanMode,
    IReadOnlyList<RazerExchangeTrace> Exchanges)
{
    public bool ZonesAgree =>
        Zone1PerformanceMode == Zone2PerformanceMode &&
        Zone1FanMode == Zone2FanMode;

    /// <summary>Both zones agree and hold Manual, in a performance mode we can name.</summary>
    /// <remarks>
    /// This is what an orphaned session looks like: fans held in Manual with nothing driving
    /// them. It is not specific to Balanced, because a session runs in whatever mode the user
    /// chose and leaves it there — a crash in Silent strands the fans exactly as thoroughly.
    /// </remarks>
    public bool IsOwnedManual => ZonesAgree &&
        Zone1FanMode == RazerFanMode.Manual &&
        Zone1PerformanceMode.IsKnown;

    /// <summary>At least one fan is in Manual, and both performance modes can be named.</summary>
    /// <remarks>
    /// What a service finds at its start when the one before it did not give both fans back.
    /// A handover can stop after the first zone, so one fan alone is enough. An unknown mode is
    /// left out because it could not be written back.
    /// </remarks>
    public bool HasFanLeftInManual =>
        (Zone1FanMode == RazerFanMode.Manual || Zone2FanMode == RazerFanMode.Manual) &&
        Zone1PerformanceMode.IsKnown &&
        Zone2PerformanceMode.IsKnown;

    /// <summary>
    /// Whether a performance or fan mode is one that BladeControl cannot name. An answer without
    /// values never reads like that.
    /// </summary>
    public bool HasUnknownMode =>
        !Zone1PerformanceMode.IsKnown ||
        !Zone2PerformanceMode.IsKnown ||
        IsUnknown(Zone1FanMode) ||
        IsUnknown(Zone2FanMode);

    public bool IsBalancedManual => IsOwnedManual &&
        Zone1PerformanceMode == RazerPerformanceMode.Balanced;

    public bool IsAuto => ZonesAgree && Zone1FanMode == RazerFanMode.Auto;

    public bool IsKnownAuto => IsAuto && Zone1PerformanceMode.IsKnown;

    public override string ToString() =>
        $"Zone 1 {Zone1PerformanceMode} + {Zone1FanMode}; " +
        $"Zone 2 {Zone2PerformanceMode} + {Zone2FanMode}";

    private static bool IsUnknown(RazerFanMode mode) =>
        mode != RazerFanMode.Auto && mode != RazerFanMode.Manual;
}

public interface IRuntimeHardwareController : IFixedFanControlDevice
{
    event Action<RazerExchangeTrace>? ExchangeCompleted;

    /// <summary>Reads who has the fans, in both zones.</summary>
    /// <remarks>
    /// An answer without values comes back as Balanced and Auto. Whoever would act on that has to ask
    /// once more. All the other reads here do so themselves.
    /// </remarks>
    RuntimeRazerModeState ReadModeState();

    PerformanceState GetPerformanceState();

    PerformanceApplyResult ApplyPerformanceProfile(PerformanceProfile profile);

    FanControlState GetFanState();

    FanControlApplyResult ApplyFanProfile(FanControlProfile profile);

    /// <summary>
    /// The service ends. From now on all exchanges with the laptop share one short limit, so that
    /// they cannot use up the time that Windows gives it.
    /// </summary>
    void BeginTheEnd()
    {
    }
}

public sealed class RazerRuntimeHardwareController : IRuntimeHardwareController
{
    private readonly RazerClient _client;
    private readonly RazerThermalControlDevice _thermal;

    public RazerRuntimeHardwareController(RazerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _thermal = new RazerThermalControlDevice(client);
    }

    public event Action<RazerExchangeTrace>? ExchangeCompleted
    {
        add => _client.ExchangeCompleted += value;
        remove => _client.ExchangeCompleted -= value;
    }

    public RuntimeRazerModeState ReadModeState()
    {
        RazerModeReading zone1 =
            _client.GetPerformanceAndFanMode(RazerZone.Zone1, believeEmpty: true);
        RazerModeReading zone2 =
            _client.GetPerformanceAndFanMode(RazerZone.Zone2, believeEmpty: true);
        return new RuntimeRazerModeState(
            zone1.PerformanceMode,
            zone1.FanMode,
            zone2.PerformanceMode,
            zone2.FanMode,
            [zone1.Exchange, zone2.Exchange]);
    }

    public ThermalMachineState CaptureState() => _thermal.CaptureState();

    public ThermalFanModeObservation ReadFanModeObservation() =>
        _thermal.ReadFanModeObservation();

    public ThermalControlOperationResult EnterManualBaseline(FanRpm baseline) =>
        _thermal.EnterManualBaseline(baseline);

    public ThermalControlOperationResult SetBothFans(FanRpm target) =>
        _thermal.SetBothFans(target);

    public ThermalControlOperationResult SetFans(FanSpeeds speeds) => _thermal.SetFans(speeds);

    public ThermalControlOperationResult ReturnToFirmwareAuto() =>
        _client.HandOver(_thermal.ReturnToFirmwareAuto);

    public bool AnExchangeIsOut => _client.AnExchangeIsOut;

    public bool HandoverIsHeldUp => _client.HandoverIsHeldUp;

    public ThermalControlOperationResult FinishHandover() => _thermal.FinishHandover();

    public void BeginTheEnd() => _client.BeginTheEnd();

    public ThermalControlOperationResult RestorePerformance(ThermalMachineState originalState) =>
        _client.PutBack(() => _thermal.RestorePerformance(originalState));

    public PerformanceState GetPerformanceState() => _client.GetPerformanceState();

    public PerformanceApplyResult ApplyPerformanceProfile(PerformanceProfile profile) =>
        _client.ApplyPerformanceProfile(profile);

    public FanControlState GetFanState() => _client.GetFanControlState();

    public FanControlApplyResult ApplyFanProfile(FanControlProfile profile) =>
        profile.IsFixed
            ? _client.ApplyFanControlProfile(profile)
            : _client.HandOver(() => _client.ApplyFanControlProfile(profile));
}
