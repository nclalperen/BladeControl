using System.Diagnostics;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A clock that only moves when it is told to.
/// </summary>
/// <remarks>
/// Time is lost in two ways. <see cref="Advance"/> is work that takes long: the beat of the
/// service goes on. <see cref="Pause"/> is a laptop that stands still: nothing beats, and both
/// clocks are further on afterwards.
/// </remarks>
internal sealed class VirtualRuntimeClock : IRuntimeClock
{
    private readonly DateTimeOffset _origin =
        new(2026, 8, 17, 0, 0, 0, TimeSpan.Zero);
    private readonly object _sync = new();
    private readonly List<Beat> _beats = [];
    private TimeSpan _awake;
    private TimeSpan _asleep;
    private TimeSpan? _awakeLeft;

    internal List<TimeSpan> Delays { get; } = [];

    public DateTimeOffset UtcNow
    {
        get
        {
            BeforeTimeOfDay?.Invoke();
            return _origin + MonotonicNow + ClockChange;
        }
    }

    public TimeSpan MonotonicNow { get; private set; }

    /// <summary>By how much the time of day was set forward.</summary>
    internal TimeSpan ClockChange { get; set; }

    /// <summary>Runs before the control loop waits for its next cycle.</summary>
    internal Action? BeforeDelay { get; set; }

    /// <summary>Runs whenever somebody asks for the time of day. It may throw.</summary>
    internal Action? BeforeTimeOfDay { get; set; }

    /// <summary>The next question for the time of day fails, and only that one.</summary>
    internal void FailNextTimeOfDay() => BeforeTimeOfDay = () =>
    {
        BeforeTimeOfDay = null;
        throw new InvalidOperationException("injected clock error");
    };

    /// <summary>How many beats are being kept up.</summary>
    internal int BeatsRunning
    {
        get
        {
            lock (_sync)
            {
                return _beats.Count;
            }
        }
    }

    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        BeforeDelay?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (delay > TimeSpan.Zero)
        {
            Delays.Add(delay);
            Move(delay, isWork: false);
        }

        return ValueTask.CompletedTask;
    }

    public IDisposable StartBeat(TimeSpan interval, Action beat)
    {
        var started = new Beat(this, interval, beat) { Due = MonotonicNow + interval };
        lock (_sync)
        {
            _beats.Add(started);
        }

        beat();
        return started;
    }

    internal void Advance(TimeSpan duration) => Move(duration, isWork: true);

    /// <summary>Everything stands still. The first beat afterwards comes a little late.</summary>
    internal void Pause(TimeSpan duration)
    {
        lock (_sync)
        {
            MonotonicNow += duration;
            foreach (Beat beat in _beats.Where(item => item.Due <= MonotonicNow))
            {
                beat.Due = MonotonicNow + beat.Interval;
            }
        }
    }

    /// <summary>From now on the laptop is awake for a moment and then stands still, in turns.</summary>
    internal void Nap(TimeSpan awake, TimeSpan asleep)
    {
        _awake = awake;
        _asleep = asleep;
        _awakeLeft = awake;
    }

    /// <param name="isWork">
    /// Work goes on where it stopped after a pause. A wait is over once its time has passed.
    /// </param>
    private void Move(TimeSpan duration, bool isWork)
    {
        lock (_sync)
        {
            TimeSpan until = MonotonicNow + duration;
            while (_awakeLeft is { } left && MonotonicNow + left < until)
            {
                BeatUntil(MonotonicNow + left);
                Pause(_asleep);
                _awakeLeft = _awake;
                if (isWork)
                {
                    until += _asleep;
                }
            }

            if (until <= MonotonicNow)
            {
                return;
            }

            _awakeLeft -= until - MonotonicNow;
            BeatUntil(until);
        }
    }

    private void BeatUntil(TimeSpan until)
    {
        while (_beats.Where(beat => beat.Due <= until).MinBy(beat => beat.Due) is { } next)
        {
            MonotonicNow = next.Due;
            next.Due += next.Interval;
            next.Action();
        }

        MonotonicNow = until;
    }

    private sealed class Beat(VirtualRuntimeClock clock, TimeSpan interval, Action action)
        : IDisposable
    {
        internal TimeSpan Interval { get; } = interval;

        internal Action Action { get; } = action;

        internal TimeSpan Due { get; set; }

        public void Dispose()
        {
            lock (clock._sync)
            {
                clock._beats.Remove(this);
            }
        }
    }
}

internal sealed class FakeRuntimeTelemetry : IControlTelemetryProvider, ITelemetryProvider
{
    private readonly VirtualRuntimeClock _clock;
    private long _sample;

    internal FakeRuntimeTelemetry(VirtualRuntimeClock clock)
    {
        _clock = clock;
    }

    internal int ControlReads { get; private set; }

    internal int CpuReads { get; private set; }

    internal int GpuReads { get; private set; }

    internal int DiagnosticReads { get; private set; }

    internal TimeSpan WorkDuration { get; set; }

    /// <summary>
    /// Split of <see cref="WorkDuration"/> between the two providers, so a test can model a
    /// cycle where one of them dominates. Defaults keep the whole cost on the CPU read, which
    /// is what the reference machine does.
    /// </summary>
    internal double CpuShareOfWork { get; set; } = 1.0;

    public TimeSpan LastCpuAcquisitionDuration { get; private set; }

    public TimeSpan LastGpuAcquisitionDuration { get; private set; }

    internal bool MissingCpu { get; set; }

    internal bool MissingGpu { get; set; }

    /// <summary>
    /// The reading of its own fails, and the driver names the limits all the same.
    /// </summary>
    internal bool MissingGpuInSample { get; set; }

    /// <summary>How old the CPU temperature is when it is read.</summary>
    internal TimeSpan CpuAge { get; set; }

    /// <summary>How old the GPU temperature is when it is read.</summary>
    internal TimeSpan GpuAge { get; set; }

    internal bool CpuProviderProvenanceSafe { get; set; } = true;

    internal bool GpuSelectionDeterministic { get; set; } = true;

    internal bool RazerHidAvailable { get; set; } = true;

    internal int QualificationReads { get; private set; }

    /// <summary>How often only the limits were asked for, without a qualification.</summary>
    internal int LimitQuestions { get; private set; }

    /// <summary>Takes the place of the driver's answer to that question.</summary>
    internal Func<GpuThermalLimits?>? AnswerLimitQuestion { get; set; }

    internal double? FixedCpuTemperature { get; set; }

    internal double? FixedGpuTemperature { get; set; }

    internal Action<long>? BeforeRead { get; set; }

    /// <summary>Runs while the sensors are being read.</summary>
    internal Action<long>? DuringRead { get; set; }

    /// <summary>
    /// True to give a reading the time at which it began, as the real session does. Otherwise it
    /// carries the time at which it was finished, and can never be old.
    /// </summary>
    internal bool StampsBeforeReading { get; set; }

    public string Name => "fake runtime telemetry";

    public TelemetryCapabilities Capabilities => CreateCapabilities();

    /// <summary>
    /// Reference RTX 4090 Laptop limits by default: max operating 75 C, hardware slowdown
    /// 77 C, hardware shutdown 80 C. Set to null to model a GPU that cannot report limits.
    /// </summary>
    /// <remarks>
    /// What the driver would answer if asked now. As in production, setting it changes nothing
    /// the runtime can see until something qualifies: exposing it live is what once hid a
    /// session that never asked again.
    /// </remarks>
    internal GpuThermalLimits? GpuThermalLimits { get; set; } = ReferenceGpuLimits;

    /// <summary>What discovery concluded, carried alongside the result in either direction.</summary>
    internal string GpuThermalLimitDiagnostic { get; set; } =
        "max operating 75 C, hardware slowdown 77 C, hardware shutdown 80 C";

    /// <summary>A name with a validated signature lets the runtime know the part's modes.</summary>
    internal string GpuName { get; set; } = "Fake GPU";

    private GpuThermalLimits? _discoveredLimits;
    private string _discoveredDiagnostic = "not discovered yet";

    internal static GpuThermalLimits ReferenceGpuLimits { get; } = Build(75, 77, 80);

    /// <summary>What the same part derives in Balanced.</summary>
    internal static GpuThermalLimits BalancedGpuLimits { get; } = Build(87, 89, 92);

    internal static GpuThermalLimits Build(double maxOperating, double slowdown, double shutdown)
    {
        _ = GpuThermalLimits.TryCreate(
            maxOperating,
            slowdown,
            shutdown,
            GpuThermalLimitSource.NvmlTemperatureLimitSpecificationsCorroborated,
            out GpuThermalLimits? limits,
            out _);
        return limits!;
    }

    public ThermalTelemetrySample GetControlSample()
    {
        long sample = ++_sample;
        BeforeRead?.Invoke(sample);
        DateTimeOffset began = _clock.UtcNow;
        DuringRead?.Invoke(sample);
        ControlReads++;
        CpuReads++;
        GpuReads++;
        LastCpuAcquisitionDuration = WorkDuration * CpuShareOfWork;
        LastGpuAcquisitionDuration = WorkDuration - LastCpuAcquisitionDuration;
        _clock.Advance(WorkDuration);
        DateTimeOffset stamp = StampsBeforeReading ? began : _clock.UtcNow;
        double cpuValue = FixedCpuTemperature ?? (55 + ((sample / 120) % 20));
        double gpuValue = FixedGpuTemperature ?? (50 + ((sample / 180) % 18));
        TelemetryMetric<double> cpu = MissingCpu
            ? TelemetryMetric<double>.Missing(
                stamp,
                TelemetrySources.CpuPackageTemperature,
                "injected CPU loss")
            : TelemetryMetric<double>.Available(
                cpuValue,
                stamp - CpuAge,
                TelemetrySources.CpuPackageTemperature);
        TelemetryMetric<double> gpu = MissingGpu || MissingGpuInSample
            ? TelemetryMetric<double>.Missing(
                stamp,
                TelemetrySources.GpuTemperature,
                "injected GPU loss")
            : TelemetryMetric<double>.Available(
                gpuValue,
                stamp - GpuAge,
                TelemetrySources.GpuTemperature);
        return new ThermalTelemetrySample(stamp, cpu, gpu);
    }

    public TelemetrySnapshot GetSnapshot()
    {
        DiagnosticReads++;
        return GetControlSample().ToDiagnosticSnapshot();
    }

    public ThermalOwnershipQualification QualifyThermalOwnership()
    {
        QualificationReads++;
        ThermalTelemetrySample sample = GetControlSample();

        // The real provider reads the temperature twice: for the sample, and again, up to three
        // times, for the limits that rest on it. A missing GPU here stands for a failure of both,
        // which leaves no limits, whatever the driver enforces.
        _discoveredLimits = MissingGpu ? null : GpuThermalLimits;
        _discoveredDiagnostic = MissingGpu
            ? "GPU temperature for thermal limit anchoring: injected GPU loss"
            : GpuThermalLimitDiagnostic;
        return ThermalOwnershipQualifier.Evaluate(
            _clock.UtcNow,
            CpuProviderProvenanceSafe,
            CreateCapabilities(),
            sample);
    }

    public GpuThermalLimits? ReadGpuThermalLimits()
    {
        LimitQuestions++;
        return AnswerLimitQuestion is { } answer
            ? answer()
            : MissingGpu ? null : GpuThermalLimits;
    }

    public void Dispose()
    {
    }

    private TelemetryCapabilities CreateCapabilities() => new()
    {
        RazerHidAvailable = RazerHidAvailable,
        NvmlAvailable = GpuSelectionDeterministic,
        SelectedGpu = GpuSelectionDeterministic
            ? new TelemetryGpuIdentity(GpuName, "GPU-fake", "00000000:01:00.0")
            : null,
        GpuTemperatureSupported = !MissingGpu,
        GpuThermalLimits = _discoveredLimits,
        GpuThermalLimitDiagnostic = _discoveredDiagnostic,
        PawnIoAvailable = CpuProviderProvenanceSafe,
        CpuPackageTemperatureAvailable = !MissingCpu,
        GpuSelectionAmbiguous = false
    };
}

internal sealed class FakeRuntimeHardware : IRuntimeHardwareController
{
    private static readonly RazerDeviceInfo Device = new(
        "fake",
        0x1532,
        0x029F,
        0,
        0,
        91);

    private ThermalMachineState _state = Machine(
        RazerPerformanceMode.Custom,
        RazerFanMode.Auto,
        RazerCpuPerformanceLevel.Medium,
        RazerGpuPerformanceLevel.Low,
        2000);
    private byte _transactionId;

    public event Action<RazerExchangeTrace>? ExchangeCompleted;

    internal List<string> Operations { get; } = [];

    internal int ModeReads { get; private set; }

    internal int AutoAttempts { get; private set; }

    internal int FanWrites { get; private set; }

    internal int PerformanceApplies { get; private set; }

    internal bool AutoSucceeds { get; set; } = true;

    internal bool RestoreSucceeds { get; set; } = true;

    /// <summary>
    /// When false, the Manual baseline SET fails. Lets a test distinguish a genuine control
    /// failure — which must still Fault — from a prerequisite that was simply not met.
    /// </summary>
    internal bool FanApplySucceeds { get; set; } = true;

    internal PerformanceProfile? LastPerformanceProfile { get; private set; }

    internal RuntimeRazerModeState ModeState => new(
        _state.Zone1PerformanceMode,
        _state.Zone1FanMode,
        _state.Zone2PerformanceMode,
        _state.Zone2FanMode,
        []);

    internal void SetMode(
        RazerPerformanceMode zone1Performance,
        RazerFanMode zone1Fan,
        RazerPerformanceMode? zone2Performance = null,
        RazerFanMode? zone2Fan = null)
    {
        _state = _state with
        {
            Zone1PerformanceMode = zone1Performance,
            Zone1FanMode = zone1Fan,
            Zone2PerformanceMode = zone2Performance ?? zone1Performance,
            Zone2FanMode = zone2Fan ?? zone1Fan
        };
    }

    internal void SetPerformanceLevels(
        RazerCpuPerformanceLevel cpu,
        RazerGpuPerformanceLevel gpu)
    {
        _state = _state with { CpuLevel = cpu, GpuLevel = gpu };
    }

    internal void SetFanRpm(int fan1Rpm, int fan2Rpm)
    {
        _state = _state with
        {
            FirmwareReportedFan1Rpm = fan1Rpm,
            FirmwareReportedFan2Rpm = fan2Rpm
        };
    }

    internal void EmitExchanges(int count)
    {
        for (int index = 0; index < count; index++)
        {
            Emit(0x0D, 0x81);
        }
    }

    /// <summary>
    /// Overrides what the fresh pre-ownership read reports, so a test can make the cached
    /// picture and the live firmware disagree — which is the whole point of reading fresh.
    /// </summary>
    internal ThermalFanModeObservation? FreshFanModeOverride { get; set; }

    internal int FanModeObservations { get; private set; }

    public ThermalFanModeObservation ReadFanModeObservation()
    {
        Operations.Add("ReadFanMode");
        FanModeObservations++;
        if (FreshFanModeOverride is { } forced)
        {
            return forced;
        }

        // Two GET 0x0D82 exchanges, matching the production read exactly.
        RazerExchangeTrace zone1 = Emit(0x0D, 0x82);
        RazerExchangeTrace zone2 = Emit(0x0D, 0x82);
        return new ThermalFanModeObservation(
            _state.Zone1PerformanceMode,
            _state.Zone1FanMode,
            _state.Zone2PerformanceMode,
            _state.Zone2FanMode,
            [zone1, zone2]);
    }

    public RuntimeRazerModeState ReadModeState()
    {
        ModeReads++;
        RazerExchangeTrace first = Emit(0x0D, 0x82);
        RazerExchangeTrace second = Emit(0x0D, 0x82);
        RuntimeRazerModeState state = ModeState;
        return state with { Exchanges = [first, second] };
    }

    public ThermalMachineState CaptureState()
    {
        Operations.Add("Capture");
        EmitExchanges(6);
        return _state;
    }

    public ThermalControlOperationResult EnterManualBaseline(FanRpm baseline)
    {
        Operations.Add($"Enter {baseline.Value}");
        FanWrites++;
        if (!FanApplySucceeds)
        {
            // The SET was attempted and firmware refused it: state is unchanged and this is a
            // genuine control failure, not an unmet prerequisite.
            return Result(false, _state, "injected fan apply failure");
        }

        // Preserves the performance mode, as the real path does. A fake that forced Balanced
        // here would enter Manual in a mode the session did not qualify in, which the watchdog
        // now correctly treats as the machine having moved underneath it.
        _state = Machine(
            _state.Zone1PerformanceMode,
            RazerFanMode.Manual,
            _state.CpuLevel,
            _state.GpuLevel,
            baseline.Value);
        return Result(true, _state);
    }

    /// <summary>
    /// How old the post-write ownership observation claims to be. Zero models the real case,
    /// where the read happened microseconds ago.
    /// </summary>
    internal TimeSpan OwnershipObservationAge { get; set; } = TimeSpan.Zero;

    /// <summary>Replaces what the write reports observing, to model firmware moving.</summary>
    internal RazerOwnershipObservation? OwnershipObservationOverride { get; set; }

    public ThermalControlOperationResult SetBothFans(FanRpm target) =>
        SetFans(new FanSpeeds(target, target));

    public ThermalControlOperationResult SetFans(FanSpeeds speeds)
    {
        Operations.Add(speeds.Fan1 == speeds.Fan2
            ? $"Set {speeds.Fan1.Value}"
            : $"Set {speeds.Fan1.Value}/{speeds.Fan2.Value}");
        FanWrites++;
        _state = _state with
        {
            FirmwareReportedFan1Rpm = speeds.Fan1.Value,
            FirmwareReportedFan2Rpm = speeds.Fan2.Value
        };

        // A real scoped write reads ownership last and reports no full machine state.
        return Result(true, _state) with
        {
            FinalState = null,
            Ownership = OwnershipObservationOverride ?? new RazerOwnershipObservation(
                _state.Zone1PerformanceMode,
                _state.Zone1FanMode,
                _state.Zone2PerformanceMode,
                _state.Zone2FanMode,
                Stopwatch.GetTimestamp() -
                    (long)(OwnershipObservationAge.TotalSeconds * Stopwatch.Frequency),
                [])
        };
    }

    public ThermalControlOperationResult ReturnToFirmwareAuto()
    {
        Operations.Add("Auto");
        AutoAttempts++;
        if (!AutoSucceeds)
        {
            return Result(false, _state, "injected Auto failure");
        }

        // Preserves the performance mode, as the real path now does: handing the fans back to
        // firmware is not an occasion to change the user's mode. A fake that forced Balanced
        // here would let every recovery test pass whether or not the code under test preserved
        // anything.
        _state = Machine(
            _state.Zone1PerformanceMode,
            RazerFanMode.Auto,
            _state.CpuLevel,
            _state.GpuLevel,
            _state.FirmwareReportedFan1Rpm);
        return Result(true, _state);
    }

    public ThermalControlOperationResult RestorePerformance(ThermalMachineState originalState)
    {
        Operations.Add("Restore");
        if (!RestoreSucceeds)
        {
            return Result(false, _state, "injected restore failure");
        }

        _state = originalState;
        return Result(true, _state);
    }

    public PerformanceState GetPerformanceState() => CreatePerformanceState();

    public PerformanceApplyResult ApplyPerformanceProfile(PerformanceProfile profile)
    {
        PerformanceApplies++;
        LastPerformanceProfile = profile;
        PerformanceState state = CreatePerformanceState();
        return new PerformanceApplyResult(
            state,
            profile,
            new PerformanceApplyPlan([]),
            [],
            state,
            new PerformanceVerificationResult(true, "fake applied"),
            PerformanceApplyOutcome.Applied,
            null);
    }

    public FanControlState GetFanState() => new(CreatePerformanceState());

    /// <summary>What the fans really do. Without it they turn as fast as they were told to.</summary>
    internal Func<RazerZone, int>? AnswerMeasuredFanSpeed { get; set; }

    public int ReadMeasuredFanSpeed(RazerZone zone)
    {
        _ = Emit(0x0D, 0x88);
        return AnswerMeasuredFanSpeed is { } answer
            ? answer(zone)
            : zone == RazerZone.Zone1
                ? _state.FirmwareReportedFan1Rpm
                : _state.FirmwareReportedFan2Rpm;
    }

    public FanControlApplyResult ApplyFanProfile(FanControlProfile profile) =>
        ApplyFan(profile);

    private FanControlApplyResult ApplyFan(FanControlProfile profile)
    {
        FanControlState initial = new(CreatePerformanceState());
        if (!FanApplySucceeds)
        {
            // Firmware refused the write and the state is unchanged: a real control failure,
            // as distinct from a prerequisite that was simply not met.
            return new FanControlApplyResult(
                initial,
                profile,
                new FanControlPlan([]),
                [],
                initial,
                [],
                new FanControlVerification(false, "injected fan apply failure"),
                FanControlApplyOutcome.Failed,
                null);
        }

        // Neither changes the performance mode, as on the real laptop.
        if (profile.IsFixed)
        {
            _state = Machine(
                _state.Zone1PerformanceMode,
                RazerFanMode.Manual,
                _state.CpuLevel,
                _state.GpuLevel,
                profile.Fan1Rpm!.Value.Value) with
            {
                FirmwareReportedFan2Rpm = profile.Fan2Rpm!.Value.Value
            };
        }
        else
        {
            _state = Machine(
                _state.Zone1PerformanceMode,
                RazerFanMode.Auto,
                _state.CpuLevel,
                _state.GpuLevel,
                _state.FirmwareReportedFan1Rpm);
        }

        FanControlState final = new(CreatePerformanceState());
        return new FanControlApplyResult(
            initial,
            profile,
            new FanControlPlan([]),
            [],
            final,
            [],
            new FanControlVerification(true, "fake applied"),
            FanControlApplyOutcome.Applied,
            null);
    }

    private PerformanceState CreatePerformanceState()
    {
        RazerFanReading fan1 = new(RazerZone.Zone1, _state.FirmwareReportedFan1Rpm, Trace());
        RazerFanReading fan2 = new(RazerZone.Zone2, _state.FirmwareReportedFan2Rpm, Trace());
        RazerModeReading mode1 = new(
            RazerZone.Zone1,
            _state.Zone1PerformanceMode,
            _state.Zone1FanMode,
            Trace());
        RazerModeReading mode2 = new(
            RazerZone.Zone2,
            _state.Zone2PerformanceMode,
            _state.Zone2FanMode,
            Trace());
        return new PerformanceState(new RazerStatusSnapshot(
            Device,
            fan1,
            fan2,
            mode1,
            mode2,
            _state.CpuLevel,
            _state.GpuLevel,
            Trace(),
            Trace()));
    }

    private RazerExchangeTrace Emit(byte commandClass, byte commandId)
    {
        RazerExchangeTrace trace = Trace(commandClass, commandId);
        ExchangeCompleted?.Invoke(trace);
        return trace;
    }

    private RazerExchangeTrace Trace(byte commandClass = 0x0D, byte commandId = 0x82)
    {
        _transactionId = _transactionId == 0xFF ? (byte)1 : (byte)(_transactionId + 1);
        return new RazerExchangeTrace(
            _transactionId,
            commandClass,
            commandId,
            new byte[91],
            new byte[91]);
    }

    private static ThermalControlOperationResult Result(
        bool success,
        ThermalMachineState state,
        string message = "ok") => new(
            success,
            true,
            false,
            state.IsBalancedAuto,
            message,
            state,
            []);

    internal static ThermalMachineState Machine(
        RazerPerformanceMode performance,
        RazerFanMode fan,
        RazerCpuPerformanceLevel cpu,
        RazerGpuPerformanceLevel gpu,
        int rpm = 3000) => new(
            Device,
            performance,
            performance,
            fan,
            fan,
            cpu,
            gpu,
            rpm,
            rpm,
            []);
}

internal sealed class SharedTestOwnershipGate : IRuntimeOwnershipGate
{
    private bool _leased;

    public IRuntimeOwnershipLease? TryAcquire()
    {
        if (_leased)
        {
            return null;
        }

        _leased = true;
        return new Lease(this);
    }

    public void Dispose()
    {
    }

    private sealed class Lease : IRuntimeOwnershipLease
    {
        private SharedTestOwnershipGate? _owner;

        internal Lease(SharedTestOwnershipGate owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            SharedTestOwnershipGate? owner = Interlocked.Exchange(ref _owner, null);
            if (owner is not null)
            {
                owner._leased = false;
            }
        }
    }
}
