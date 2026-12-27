using System.Globalization;
using System.Reflection;
using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Stress;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Stress.Tests;

/// <summary>
/// The guard's questions, answered by the service's own dispatcher and runtime. Only the laptop
/// and the clock are pretended.
/// </summary>
/// <remarks>
/// One clock for everything, and one thing after the other: a question is answered before the
/// guard goes on, and the control loop runs while the guard waits.
/// </remarks>
internal sealed class RealServiceWorld : IAsyncDisposable
{
    private static readonly TimeSpan ControlPeriod = BladeRuntime.DefaultControlPeriod;

    private readonly ManualClock _clock = new();
    private readonly LaptopClock _laptopClock;
    private readonly RuntimeIpcDispatcher _dispatcher;
    private readonly PretendOwner _owner = new();
    private readonly List<(TimeSpan At, Action Act)> _plan = [];
    private readonly TimeSpan _began;
    private TimeSpan _nextCycle;

    /// <summary>The service runs, and it cools the way that is asked for.</summary>
    internal RealServiceWorld(string cooling, Action<PretendHardware>? before = null)
    {
        _laptopClock = new LaptopClock(_clock);
        Sensors = new PretendSensors(_laptopClock);
        Runtime = new BladeRuntime(Sensors, Sensors, Hardware, new OpenGate(), _laptopClock);
        _dispatcher = new RuntimeIpcDispatcher(
            Runtime,
            () => new
            {
                GpuLimits = HandoverLimits.From(Runtime.QualifyThermalOwnership().GpuThermalLimits)
            });
        Service = new AnswersAtOnce(new StressService(new DirectClient(_dispatcher), _clock));
        before?.Invoke(Hardware);
        Assert.IsTrue(Runtime.InitializeHost());
        if (cooling == "Dynamic")
        {
            Runtime.StartThermalControl();
        }
        else if (cooling == "Fixed")
        {
            FanControlApplyResult result = Runtime.ApplyFanProfile(
                FanControlProfile.Fixed(new FanRpm(3500), new FanRpm(3500)));
            Assert.IsTrue(result.Succeeded, result.Verification.Message);
        }

        _began = _laptopClock.MonotonicNow;
        _nextCycle = _began;
        Pass(ControlPeriod);
    }

    internal BladeRuntime Runtime { get; }

    internal PretendHardware Hardware { get; } = new();

    internal PretendSensors Sensors { get; }

    internal IStressService Service { get; }

    /// <summary>Whether Dynamic or a watched Fixed is on.</summary>
    internal bool HasALoop => Runtime.State == RuntimeState.Running ||
        Runtime.GetStatus().FixedProtection.IsWatching;

    private TimeSpan Now => _laptopClock.MonotonicNow - _began;

    /// <summary>Does something at a time, counted in seconds from the start of the service.</summary>
    internal void At(double seconds, Action act) => _plan.Add((TimeSpan.FromSeconds(seconds), act));

    internal StressEnded RunToTheEnd()
    {
        using var load = new TestLoad(_clock, () => Now);
        var guard = new StressGuard(new StressSurroundings(
            Service,
            _owner,
            new PretendMachine(),
            new PretendTurn(),
            new PretendProcess(),
            _clock,
            Pass));

        StressResult result = guard.Run(
            new StressRequest(StressLoadKind.Cpu, TimeSpan.FromMinutes(1)),
            load,
            gpu: null);

        Assert.IsNull(result.Refused, $"It did not start: {result.Refused}");
        return result.Ended!;
    }

    /// <summary>Lets time pass, with the control cycles that fall into it.</summary>
    internal void Pass(TimeSpan time)
    {
        _laptopClock.Pass(time);
        _owner.PassTime(Now);
        foreach ((_, Action act) in _plan.Where(item => item.At <= Now).ToArray())
        {
            act();
        }

        _ = _plan.RemoveAll(item => item.At <= Now);
        if (_laptopClock.MonotonicNow >= _nextCycle && HasALoop)
        {
            _nextCycle = _laptopClock.MonotonicNow + ControlPeriod;
            Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _dispatcher.DisposeAsync();
        await Runtime.DisposeAsync();
    }

    /// <summary>Goes the way of the pipe, with the same JSON, and leaves out the pipe.</summary>
    private sealed class DirectClient(RuntimeIpcDispatcher dispatcher) : IRuntimeIpcClient
    {
        public async Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            RuntimeIpcResponse response = await dispatcher.DispatchAsync(
                new RuntimeIpcRequest(
                    RuntimeIpcDispatcher.ProtocolVersion,
                    Guid.NewGuid(),
                    operation,
                    Payload: null),
                cancellationToken);
            return JsonSerializer.Deserialize<RuntimeIpcResponse>(
                RuntimeIpcDispatcher.SerializeResponse(response))!;
        }
    }

    private sealed class AnswersAtOnce(IStressService service) : IStressService
    {
        public Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken) =>
            Finish(service.AskAsync(cancellationToken));

        public Task<PerformanceInForce?> LookAtPerformanceAsync(
            CancellationToken cancellationToken) =>
            Finish(service.LookAtPerformanceAsync(cancellationToken));

        public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken) =>
            Finish(service.AskGpuLimitsAsync(cancellationToken));

        /// <summary>Waits without throwing what the question may have failed with.</summary>
        private static Task<T> Finish<T>(Task<T> question)
        {
            _ = Task.WaitAny(question);
            return question;
        }
    }

    private sealed class OpenGate : IRuntimeOwnershipGate, IRuntimeOwnershipLease
    {
        public IRuntimeOwnershipLease? TryAcquire() => this;

        public void Dispose()
        {
        }
    }
}

/// <summary>The service's clock over the one of the guard. It beats while time passes.</summary>
internal sealed class LaptopClock(ManualClock clock) : IRuntimeClock
{
    private readonly List<Beat> _beats = [];

    public DateTimeOffset UtcNow => clock.GetUtcNow();

    public TimeSpan MonotonicNow => TimeSpan.FromTicks(clock.GetTimestamp());

    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Pass(delay);
        return ValueTask.CompletedTask;
    }

    public IDisposable StartBeat(TimeSpan interval, Action beat)
    {
        var started = new Beat(this, interval, beat) { Due = MonotonicNow + interval };
        _beats.Add(started);
        beat();
        return started;
    }

    internal void Pass(TimeSpan time)
    {
        TimeSpan until = MonotonicNow + time;
        while (_beats.Where(beat => beat.Due <= until).MinBy(beat => beat.Due) is { } next)
        {
            clock.Advance(next.Due - MonotonicNow);
            next.Due += next.Interval;
            next.Action();
        }

        clock.Advance(until - MonotonicNow);
    }

    private sealed class Beat(LaptopClock clock, TimeSpan interval, Action action) : IDisposable
    {
        internal TimeSpan Interval { get; } = interval;

        internal Action Action { get; } = action;

        internal TimeSpan Due { get; set; }

        public void Dispose() => clock._beats.Remove(this);
    }
}

/// <summary>Two sensors that take their time, and a driver that names its limits.</summary>
internal sealed class PretendSensors(LaptopClock clock) : IControlTelemetryProvider, ITelemetryProvider
{
    internal double CpuCelsius { get; set; } = 61;

    internal double GpuCelsius { get; set; } = 51;

    internal TimeSpan ReadingTakes { get; set; } = TimeSpan.FromSeconds(0.4);

    public string Name => "Pretend sensors";

    public TelemetryCapabilities Capabilities { get; } = new()
    {
        RazerHidAvailable = true,
        NvmlAvailable = true,
        SelectedGpu = new TelemetryGpuIdentity("Pretend GPU", "GPU-pretend", "00000000:01:00.0"),
        GpuTemperatureSupported = true,
        GpuThermalLimits = LimitsInBalanced(),
        PawnIoAvailable = true,
        CpuPackageTemperatureAvailable = true
    };

    public TimeSpan LastCpuAcquisitionDuration => ReadingTakes;

    public TimeSpan LastGpuAcquisitionDuration => TimeSpan.Zero;

    public ThermalTelemetrySample GetControlSample()
    {
        clock.Pass(ReadingTakes);
        DateTimeOffset now = clock.UtcNow;
        return new ThermalTelemetrySample(
            now,
            TelemetryMetric<double>.Available(
                CpuCelsius,
                now,
                TelemetrySources.CpuPackageTemperature),
            TelemetryMetric<double>.Available(GpuCelsius, now, TelemetrySources.GpuTemperature));
    }

    public TelemetrySnapshot GetSnapshot() => GetControlSample().ToDiagnosticSnapshot();

    public ThermalOwnershipQualification QualifyThermalOwnership() =>
        ThermalOwnershipQualifier.Evaluate(clock.UtcNow, true, Capabilities, GetControlSample());

    public GpuThermalLimits? ReadGpuThermalLimits() => Capabilities.GpuThermalLimits;

    public void Dispose()
    {
    }

    private static GpuThermalLimits LimitsInBalanced()
    {
        Assert.IsTrue(GpuThermalLimits.TryCreate(
            87,
            89,
            92,
            GpuThermalLimitSource.NvmlTemperatureLimitSpecificationsCorroborated,
            out GpuThermalLimits? limits,
            out _));
        return limits!;
    }
}

/// <summary>A laptop that does what is asked of it.</summary>
internal sealed class PretendHardware : IRuntimeHardwareController
{
    private static readonly RazerDeviceInfo Device = new("pretend", 0x1532, 0x029F, 0, 0, 91);

    private RazerFanMode _fanMode = RazerFanMode.Auto;
    private int _fan1 = 2000;
    private int _fan2 = 2000;

    /// <summary>Nothing listens to single exchanges here.</summary>
    public event Action<RazerExchangeTrace>? ExchangeCompleted
    {
        add { }
        remove { }
    }

    internal RazerPerformanceMode Mode { get; set; } = RazerPerformanceMode.Balanced;

    internal RazerCpuPerformanceLevel CpuLevel { get; set; } = RazerCpuPerformanceLevel.Medium;

    internal RazerGpuPerformanceLevel GpuLevel { get; set; } = RazerGpuPerformanceLevel.High;

    /// <summary>How often the mode and the levels were read for somebody who asked.</summary>
    internal int Looks { get; private set; }

    public RuntimeRazerModeState ReadModeState() => new(Mode, _fanMode, Mode, _fanMode, []);

    public ThermalFanModeObservation ReadFanModeObservation() =>
        new(Mode, _fanMode, Mode, _fanMode, []);

    /// <summary>These fans turn at once as fast as they were asked to.</summary>
    public int ReadMeasuredFanSpeed(RazerZone zone) => zone == RazerZone.Zone1 ? _fan1 : _fan2;

    public ThermalMachineState CaptureState() =>
        new(Device, Mode, Mode, _fanMode, _fanMode, CpuLevel, GpuLevel, _fan1, _fan2, []);

    public ThermalControlOperationResult EnterManualBaseline(FanRpm baseline)
    {
        _fanMode = RazerFanMode.Manual;
        (_fan1, _fan2) = (baseline.Value, baseline.Value);
        return Done();
    }

    public ThermalControlOperationResult SetBothFans(FanRpm target) =>
        SetFans(new FanSpeeds(target, target));

    public ThermalControlOperationResult SetFans(FanSpeeds speeds)
    {
        (_fan1, _fan2) = (speeds.Fan1.Value, speeds.Fan2.Value);
        return Done();
    }

    public ThermalControlOperationResult ReturnToFirmwareAuto()
    {
        _fanMode = RazerFanMode.Auto;
        return Done();
    }

    public ThermalControlOperationResult RestorePerformance(ThermalMachineState originalState)
    {
        (Mode, CpuLevel, GpuLevel) = (
            originalState.Zone1PerformanceMode,
            originalState.CpuLevel,
            originalState.GpuLevel);
        return Done();
    }

    public PerformanceState GetPerformanceState()
    {
        Looks++;
        return ReadState();
    }

    public FanControlState GetFanState() => Create<FanControlState>(ReadState(), null, null, null);

    public FanControlApplyResult ApplyFanProfile(FanControlProfile profile)
    {
        FanControlState before = GetFanState();
        _fanMode = profile.IsFixed ? RazerFanMode.Manual : RazerFanMode.Auto;
        if (profile.IsFixed)
        {
            (_fan1, _fan2) = (profile.Fan1Rpm!.Value.Value, profile.Fan2Rpm!.Value.Value);
        }

        return Create<FanControlApplyResult>(
            before,
            profile,
            Create<FanControlPlan>([Array.Empty<FanControlOperation>()]),
            Array.Empty<FanControlOperationResult>(),
            GetFanState(),
            Array.Empty<RazerExchangeTrace>(),
            new FanControlVerification(true, "Done."),
            FanControlApplyOutcome.Applied,
            null);
    }

    public PerformanceApplyResult ApplyPerformanceProfile(PerformanceProfile profile) =>
        throw new NotSupportedException("No test here changes the mode through BladeControl.");

    /// <summary>The single exchanges are left out: nobody here looks at them.</summary>
    private PerformanceState ReadState() => Create<PerformanceState>(Create<RazerStatusSnapshot>(
        Device,
        new RazerFanReading(RazerZone.Zone1, _fan1, null!),
        new RazerFanReading(RazerZone.Zone2, _fan2, null!),
        new RazerModeReading(RazerZone.Zone1, Mode, _fanMode, null!),
        new RazerModeReading(RazerZone.Zone2, Mode, _fanMode, null!),
        CpuLevel,
        GpuLevel,
        null,
        null));

    private ThermalControlOperationResult Done() => new(
        Succeeded: true,
        AnyWriteAttempted: true,
        AutoRecoveryAttempted: false,
        AutoActive: _fanMode == RazerFanMode.Auto,
        "Done.",
        CaptureState(),
        []);

    /// <summary>
    /// Only the Razer library itself can make these, and it opens itself only to its own tests.
    /// </summary>
    private static T Create<T>(params object?[] values) => (T)Activator.CreateInstance(
        typeof(T),
        BindingFlags.Instance | BindingFlags.NonPublic,
        binder: null,
        values,
        CultureInfo.InvariantCulture)!;
}
