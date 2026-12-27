using System.Text.Json;
using BladeControl.Hardware.Windows.Telemetry;
using BladeControl.Hardware.Windows.Telemetry.Nvml;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using BladeControl.Telemetry;
using Microsoft.Extensions.Logging;

namespace BladeControl.Service.Tests;

/// <summary>
/// A sensor that never answers: the laptop gets its fans back, and the service goes on answering.
/// </summary>
/// <remarks>
/// The sensor session, the runtime and its dispatcher are the real ones. Only the two drivers, the
/// laptop and the clock are pretend ones. The clock moves only while somebody waits, so nothing here
/// depends on how fast it runs. A sensor that hangs is let go at the end of each test, and whatever
/// could wait for it for ever has a limit of its own.
/// </remarks>
[TestClass]
public sealed class StuckSensorTests
{
    private const int LongestTest = 120_000;
    private const string Cpu = "CPU reading";
    private const string Gpu = "GPU reading";
    private const string Limits = "question for the GPU limits";

    /// <summary>How long .NET waits for the end of the service: see RuntimeHostBuilder.</summary>
    private static readonly TimeSpan ShutdownTime = TimeSpan.FromSeconds(25);

    /// <param name="later">
    /// Whether it hangs only once the limits from the start are confirmed. Before that, each question
    /// for them comes with a reading of both sensors. Later the driver is asked for them alone.
    /// </param>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow("Dynamic", Cpu)]
    [DataRow("Dynamic", Gpu)]
    [DataRow("Dynamic", Limits)]
    [DataRow("Dynamic", Limits, true)]
    [DataRow("Fixed", Cpu)]
    [DataRow("Fixed", Gpu)]
    [DataRow("Fixed", Limits)]
    [DataRow("Fixed", Limits, true)]
    public async Task TheLaptopGetsItsFansBackAndEveryRequestIsAnswered(
        string session,
        string what,
        bool later = false)
    {
        await using var rig = new Rig();
        await rig.Start(session);
        Task<RuntimeIpcResponse>? askedMeanwhile = null;
        rig.SensorOf(what).Hangs = () =>
            askedMeanwhile = rig.Ask(RuntimeIpcOperation.GetRuntimeStatus);
        rig.HangInTheLoop(what, later ? TimeSpan.FromSeconds(7) : TimeSpan.Zero);

        await Until(() => rig.Runtime.State == RuntimeState.EmergencyHandoff);

        TimeSpan took = rig.Clock.MonotonicNow - rig.SensorOf(what).HangsSince!.Value;
        var atMost = TimeSpan.FromSeconds(later ? 6 : what == Gpu ? 2.5 : 3.5);
        Assert.IsTrue(took <= atMost, $"It took {took}.");
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
        Assert.AreEqual(1, rig.Hardware.AutoAttempts, "An order is sent once.");

        Assert.IsTrue((await askedMeanwhile!).Succeeded);
        var status = (RuntimeStatusDto)Answered(await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));
        Assert.IsTrue(((StopThermalControlResultDto)Answered(
            await rig.Ask(RuntimeIpcOperation.StopThermalControl))).Succeeded);
        RuntimeIpcResponse firmware = await rig.Ask(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Auto", null, null));
        StringAssert.EndsWith(firmware.Error, "while runtime state is EmergencyHandoff.");
        Assert.IsTrue(rig.SensorOf(what).IsHanging, "All this while the sensor still hangs.");

        StringAssert.Contains(status.EmergencyStatus, what);
        string line = later
            ? $"The {Gpu} was not started: the {Limits} before it has not come back."
            : $"The {what} did not come back within {(what == Limits ? 3 : 2)} seconds.";
        Assert.IsTrue(
            rig.Runtime.GetStatus().RecentEvents.Any(item =>
                item.Message.Contains(line, StringComparison.Ordinal)),
            line);
    }

    /// <summary>
    /// The CPU reading before it is too old by then. The app names the first sensor in the reason.
    /// </summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task TheReasonNamesTheSensorThatHangsFirst()
    {
        await using var rig = new Rig();
        await rig.Start("Dynamic");
        rig.HangInTheLoop(Gpu);

        await Until(() => rig.Runtime.State == RuntimeState.EmergencyHandoff);

        StringAssert.StartsWith(
            rig.Runtime.GetStatus().EmergencyStatus,
            "Emergency firmware handoff required: GPU core temperature is unavailable: " +
            "The GPU reading did not come back within 2 seconds. CPU Package temperature is stale");
    }

    /// <summary>The question makes both temperatures of the same look too old.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task TheReasonNamesTheQuestionForTheLimitsBeforeTheTemperatures()
    {
        await using var rig = new Rig();
        await rig.Start("Dynamic");
        rig.HangInTheLoop(Limits);

        await Until(() => rig.Runtime.State == RuntimeState.EmergencyHandoff);

        string reason = rig.Runtime.GetStatus().EmergencyStatus!;
        int question = reason.IndexOf(
            "The question for the GPU limits did not come back within 3 seconds.",
            StringComparison.Ordinal);
        int temperature = reason.IndexOf(
            "CPU Package temperature is stale",
            StringComparison.Ordinal);
        Assert.IsTrue(question >= 0 && question < temperature, reason);
    }

    /// <summary>
    /// Slow is not stuck. One answer after 2.3 seconds ended nothing before the sensors had a limit,
    /// except for a CPU reading in an ordinary cycle, and it ends nothing now.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Limits, "look after a change of the mode")]
    [DataRow(Limits, "look that confirms the limits")]
    [DataRow(Limits, "regular check in Custom")]
    [DataRow(Cpu, "look after a change of the mode")]
    [DataRow(Cpu, "look that confirms the limits")]
    [DataRow(Cpu, "ordinary cycle")]
    [DataRow(Gpu, "look after a change of the mode")]
    [DataRow(Gpu, "look that confirms the limits")]
    public async Task OneSlowAnswerDoesNotLock(string what, string where)
    {
        await using var rig = new Rig();
        PretendSensor sensor = rig.SensorOf(what);
        sensor.ComesBackAfter = TimeSpan.FromSeconds(2.3);
        await rig.Start("Dynamic");
        Task<RuntimeIpcResponse>? change = null;
        switch (where)
        {
            case "look after a change of the mode":
                rig.InTheLoop(TimeSpan.FromSeconds(2), () =>
                {
                    // The loop's wait passes while the sensor begins to be slow. So the next cycle
                    // is due by then and follows the change at once.
                    TimeSpan now = rig.Clock.MonotonicNow;
                    var isSlow = new ManualResetEvent(false);
                    sensor.Hangs = () =>
                    {
                        _ = isSlow.Set();
                        _ = SpinWait.SpinUntil(() => rig.Clock.MonotonicNow > now, LongestRealWait);
                    };

                    // The pretend laptop does not follow the order by itself.
                    rig.Hardware.SetMode(RazerPerformanceMode.Silent, RazerFanMode.Manual);
                    sensor.HangIn = what;
                    change = rig.Ask(
                        RuntimeIpcOperation.ApplyPerformanceProfile,
                        new ApplyPerformanceProfileRequest("Silent", null, null));
                    _ = isSlow.WaitOne(LongestRealWait);
                });
                break;
            case "look that confirms the limits":
                // The reading of the cycle is over when the regular check asks the laptop, and the
                // first of these checks is the one that confirms.
                rig.InTheLoop(TimeSpan.FromSeconds(2), () =>
                    rig.Hardware.ExchangeCompleted += _ =>
                        sensor.HangIn = sensor.HangsSince is null ? what : null);
                break;
            default:
                rig.HangInTheLoop(what, TimeSpan.FromSeconds(what == Limits ? 7 : 2));
                break;
        }

        await Until(() =>
            rig.Runtime.State != RuntimeState.Running ||
            rig.Clock.MonotonicNow > sensor.HangsSince + TimeSpan.FromSeconds(15));

        Assert.AreEqual(
            RuntimeState.Running,
            rig.Runtime.State,
            rig.Runtime.GetStatus().EmergencyStatus);
        Assert.AreEqual(0, rig.Hardware.AutoAttempts);
        Assert.IsFalse(sensor.IsHanging);
        if (change is not null)
        {
            Assert.IsTrue((await change).Succeeded);
        }
    }

    /// <summary>
    /// The CPU reading before it is over two seconds old by then, and one such reading has always
    /// been enough.
    /// </summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task OneSlowGpuReadingInAnOrdinaryCycleStillLocks()
    {
        await using var rig = new Rig();
        rig.GpuSensor.ComesBackAfter = TimeSpan.FromSeconds(2.3);
        await rig.Start("Dynamic");
        rig.HangInTheLoop(Gpu, TimeSpan.FromSeconds(2));

        await Until(() => rig.Runtime.State == RuntimeState.EmergencyHandoff);

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
        StringAssert.Contains(
            rig.Runtime.GetStatus().EmergencyStatus,
            "CPU Package temperature is stale");
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow("Dynamic", Cpu)]
    [DataRow("Dynamic", Gpu)]
    [DataRow("Fixed", Cpu)]
    [DataRow("Fixed", Gpu)]
    public async Task TheEndOfTheServiceInTheMiddleOfAStuckReadingIsInTime(
        string session,
        string what)
    {
        await using var rig = new Rig();
        await rig.Start(session);
        var ended = new TaskCompletionSource<Task>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        rig.SensorOf(what).Hangs = () => ended.SetResult(Task.Run(rig.EndTheService));
        rig.HangInTheLoop(what);

        await (await InTime(ended.Task)).WaitAsync(LongestRealWait);

        TimeSpan took = rig.Clock.MonotonicNow - rig.SensorOf(what).HangsSince!.Value;
        Assert.IsTrue(took < ShutdownTime, $"It took {took}.");
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
        Assert.IsTrue(rig.SensorOf(what).IsHanging);
        Assert.AreEqual(what == Cpu ? 0 : 1, rig.CpuDriver.TimesClosed, "CPU sensor");
        Assert.AreEqual(what == Gpu ? 0 : 1, rig.GpuDriver.TimesClosed, "GPU sensor");
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow("closing of the CPU sensor")]
    [DataRow("closing of the GPU sensor")]
    public async Task ASensorThatHangsWhenItIsClosedDoesNotHoldUpTheEnd(string what)
    {
        await using var rig = new Rig();
        await rig.Start("Dynamic");
        rig.SensorOf(what).HangIn = what;

        await InTime(Task.Run(rig.EndTheService));

        TimeSpan took = rig.Clock.MonotonicNow - rig.SensorOf(what).HangsSince!.Value;
        Assert.IsTrue(took < TimeSpan.FromSeconds(3), $"It took {took}.");
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
    }

    /// <summary>
    /// A crash has left the fans in Manual. The service opens the sensors before it looks at them.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(true, false, DisplayName = "CPU")]
    [DataRow(false, true, DisplayName = "GPU")]
    [DataRow(true, true, DisplayName = "both")]
    public async Task ASensorThatHangsWhenItIsOpenedDoesNotKeepTheFansInManual(bool cpu, bool gpu)
    {
        await using var rig = new Rig(open: false);
        rig.Hardware.SetMode(RazerPerformanceMode.Silent, RazerFanMode.Manual);
        rig.CpuSensor.HangIn = cpu ? "opening of the CPU sensor" : null;
        rig.GpuSensor.HangIn = gpu ? "opening of the GPU sensor" : null;

        await rig.Open();

        Assert.IsTrue(rig.Runtime.InitializeHost());
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
        Assert.IsTrue(
            rig.Clock.MonotonicNow < ShutdownTime,
            $"It took {rig.Clock.MonotonicNow}.");
        TelemetryCapabilities found = rig.Session.Capabilities;
        Assert.AreEqual(!gpu, found.NvmlAvailable, "The other sensor is there.");
        Assert.AreEqual(!cpu, found.PawnIoAvailable, "The other sensor is there.");
        string diagnostics = string.Join('\n', found.Diagnostics);
        if (cpu)
        {
            StringAssert.Contains(
                diagnostics,
                "The opening of the CPU sensor did not come back within 15 seconds.");
        }

        if (gpu)
        {
            StringAssert.Contains(
                diagnostics,
                $"The opening of the GPU sensor did not come back within {(cpu ? 5 : 15)} seconds.");
        }

        RuntimeIpcResponse start = await rig.Ask(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"));
        Assert.IsFalse(start.Succeeded, "Without a sensor nothing takes the fans.");
        const string CpuReason = "CPU Package temperature is unavailable: LibreHardwareMonitor " +
            "failed: The CPU sensor did not open within 15 seconds when the service started. " +
            "Restart Windows.";
        string gpuReason = "GPU core temperature is unavailable: The GPU sensor did not open " +
            $"within {(cpu ? 5 : 15)} seconds when the service started. Restart Windows.";
        Assert.AreEqual(cpu, start.Error!.Contains(CpuReason, StringComparison.Ordinal), start.Error);
        Assert.AreEqual(gpu, start.Error.Contains(gpuReason, StringComparison.Ordinal), start.Error);
        Assert.AreEqual((cpu ? 1 : 0) + (gpu ? 1 : 0), rig.Session.SensorsNotOpened.Count);

        // It still opens later. Nobody uses it any more, so it has to be closed again.
        rig.LetGo();
        await Until(() =>
            rig.CpuDriver.TimesClosed == (cpu ? 1 : 0) &&
            rig.GpuDriver.TimesClosed == (gpu ? 1 : 0));
        Assert.AreEqual(!gpu, rig.Session.Capabilities.NvmlAvailable);
    }

    /// <summary>Nobody knows anything bad about the driver then, so nobody may say so.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ACheckOfThePawnIoDriverThatHangsIsNamedAsTheReason()
    {
        await using var rig = new Rig(open: false);
        rig.CpuSensor.HangIn = "check of the PawnIO driver";

        await rig.Open();

        Assert.IsTrue(rig.Runtime.InitializeHost());
        RuntimeIpcResponse start = await rig.Ask(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"));
        Assert.IsFalse(start.Succeeded);
        StringAssert.Contains(
            start.Error,
            "CPU Package temperature is unavailable: LibreHardwareMonitor failed: The check of the " +
            "PawnIO driver did not finish within 15 seconds when the service started. Restart Windows.");
        Assert.IsFalse(start.Error!.Contains("policy", StringComparison.Ordinal), start.Error);

        JsonElement report = JsonSerializer.SerializeToElement(await InTime(Task.Run(() =>
            RuntimeWindowsHost.CreateDoctorReport(rig.Session, rig.Runtime))));
        Assert.AreEqual(JsonValueKind.Null, report.GetProperty("PawnIoProvenance").ValueKind);
        Assert.IsFalse(report.GetProperty("CpuProviderProvenanceSafe").GetBoolean());
    }

    [TestMethod]
    public void SensorsThatDidNotOpenMakeOneWarning()
    {
        var log = new LineLogger();

        RuntimeWindowsHost.WarnOfSensorsNotOpened([], log);
        Assert.AreEqual(0, log.Lines.Count);

        RuntimeWindowsHost.WarnOfSensorsNotOpened(["No CPU.", "No GPU."], log);
        Assert.AreEqual(
            "Warning: Dynamic and Fixed will be refused: No CPU. No GPU.",
            log.Lines.Single());
    }

    /// <summary>
    /// Fans that a crash left in Manual are given back only after the warning, so it must not keep
    /// the service from starting.
    /// </summary>
    [TestMethod]
    public void AnEventLogThatIsFullDoesNotKeepTheServiceFromStarting()
    {
        var log = new LineLogger { IsFull = true };

        RuntimeWindowsHost.WarnOfSensorsNotOpened(["No CPU."], log);

        Assert.AreEqual(1, log.Tries);
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Cpu)]
    [DataRow(Gpu)]
    public async Task AReadingThatComesBackInTimeCounts(string what)
    {
        await using var rig = new Rig();
        rig.SensorOf(what).HangIn = what;
        rig.SensorOf(what).ComesBackAfter = TimeSpan.FromSeconds(1.9);

        ThermalTelemetrySample sample = await rig.Read();

        Assert.IsNotNull(rig.SensorOf(what).HangsSince, "It was slow.");
        Assert.AreEqual(50d, sample.CpuPackageTemperatureCelsius.Value);
        Assert.AreEqual(45d, sample.GpuTemperatureCelsius.Value);
        Assert.IsTrue(TelemetryHealthEvaluator
            .EvaluateForControlLoop(sample.ToDiagnosticSnapshot(), rig.Clock.UtcNow).IsHealthy);
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Cpu)]
    [DataRow(Gpu)]
    public async Task ASensorThatComesBackLaterIsReadAgain(string what)
    {
        await using var rig = new Rig();
        rig.SensorOf(what).HangIn = what;

        ThermalTelemetrySample given = await rig.Read();

        Assert.IsNull(TemperatureOf(given, what).Value);
        StringAssert.Contains(
            TemperatureOf(given, what).Diagnostic,
            $"The {what} did not come back within 2 seconds");
        ThermalTelemetrySample refused = await rig.Read();
        Assert.IsFalse(TemperatureOf(refused, what).HasValue, "The one before is still out.");

        rig.LetGo();

        ThermalTelemetrySample? again = null;
        for (int look = 0; look < 1000 && again is null; look++)
        {
            ThermalTelemetrySample sample = await rig.Read();
            again = TemperatureOf(sample, what).HasValue ? sample : null;
            await Task.Delay(10);
        }

        Assert.IsNotNull(again);
        Assert.IsNull(TemperatureOf(given, what).Value, "The late answer went nowhere.");
    }

    /// <summary>One sample has two seconds in all, not two for each sensor.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ACpuThatHangsLeavesNoTimeForTheGpuInTheSameSample()
    {
        await using var rig = new Rig();
        rig.CpuSensor.HangIn = Cpu;

        ThermalTelemetrySample first = await rig.Read();

        Assert.IsTrue(rig.Clock.MonotonicNow < TimeSpan.FromSeconds(2.1));
        StringAssert.Contains(
            first.GpuTemperatureCelsius.Diagnostic,
            "The GPU reading was not started: the 2 seconds were used up before it");
        Assert.AreEqual(
            45d,
            (await rig.Read()).GpuTemperatureCelsius.Value,
            "In the next one the CPU is refused after a second, and the GPU has the other one.");
    }

    // --- The pretend laptop --------------------------------------------------------------------

    private static readonly TimeSpan LongestRealWait = TimeSpan.FromSeconds(20);

    private static TelemetryMetric<double> TemperatureOf(ThermalTelemetrySample sample, string what) =>
        what == Cpu ? sample.CpuPackageTemperatureCelsius : sample.GpuTemperatureCelsius;

    private static object Answered(RuntimeIpcResponse response)
    {
        Assert.IsTrue(response.Succeeded, response.Error);
        Assert.IsNotNull(response.Data);
        return response.Data;
    }

    private static async Task<T> InTime<T>(Task<T> task) => await task.WaitAsync(LongestRealWait);

    private static async Task InTime(Task task) => await task.WaitAsync(LongestRealWait);

    private static async Task Until(Func<bool> isSo)
    {
        DateTime giveUpAt = DateTime.UtcNow + LongestRealWait;
        while (!isSo())
        {
            Assert.IsTrue(DateTime.UtcNow < giveUpAt, "It never came to that.");
            await Task.Delay(5);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private WindowsTelemetrySession? _session;
        private BladeRuntime? _runtime;
        private RuntimeIpcDispatcher? _dispatcher;
        private bool _hasEnded;

        internal Rig(bool open = true)
        {
            CpuSensor = new PretendSensor(Clock);
            GpuSensor = new PretendSensor(Clock);
            CpuDriver = new PretendCpuDriver(CpuSensor);
            GpuDriver = new PretendGpuDriver(GpuSensor);
            if (open)
            {
                Create();
                Assert.IsTrue(Runtime.InitializeHost());
            }
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal FakeRuntimeHardware Hardware { get; } = new();

        internal PretendSensor CpuSensor { get; }

        internal PretendSensor GpuSensor { get; }

        internal PretendCpuDriver CpuDriver { get; }

        internal PretendGpuDriver GpuDriver { get; }

        internal WindowsTelemetrySession Session => _session!;

        internal BladeRuntime Runtime => _runtime!;

        internal PretendSensor SensorOf(string what) =>
            what.Contains("CPU", StringComparison.Ordinal) ? CpuSensor : GpuSensor;

        /// <summary>
        /// The sensor hangs the next time the loop asks it for that. The loop runs on meanwhile, as
        /// fast as it can.
        /// </summary>
        internal void HangInTheLoop(string what, TimeSpan notBefore = default) =>
            InTheLoop(notBefore, () => SensorOf(what).HangIn = what);

        /// <summary>Does it once, between two cycles.</summary>
        internal void InTheLoop(TimeSpan notBefore, Action action) =>
            Clock.BeforeDelay = () =>
            {
                if (Clock.MonotonicNow >= notBefore)
                {
                    Clock.BeforeDelay = null;
                    action();
                }
            };

        /// <summary>On a thread of its own, so that a missing limit fails the test only.</summary>
        internal Task Open() => InTime(Task.Run(Create));

        internal Task<ThermalTelemetrySample> Read() =>
            InTime(Task.Run(() => Session.GetControlSample()));

        internal async Task Start(string session)
        {
            RuntimeIpcResponse response = session == "Dynamic"
                ? await Ask(
                    RuntimeIpcOperation.StartThermalControl,
                    new StartThermalControlRequest("default"))
                : await Ask(
                    RuntimeIpcOperation.ApplyFanProfile,
                    new ApplyFanProfileRequest("Fixed", 3000, 3000));
            Assert.IsTrue(response.Succeeded, response.Error);
        }

        internal Task<RuntimeIpcResponse> Ask(
            RuntimeIpcOperation operation,
            object? payload = null) => InTime(Task.Run(async () =>
                await _dispatcher!.DispatchAsync(new RuntimeIpcRequest(
                    RuntimeIpcDispatcher.ProtocolVersion,
                    Guid.NewGuid(),
                    operation,
                    payload is null ? null : JsonSerializer.SerializeToElement(payload)))));

        /// <summary>In the order of <see cref="RuntimeWindowsHost"/>.</summary>
        internal async Task EndTheService()
        {
            _hasEnded = true;
            await _dispatcher!.DisposeAsync();
            await _runtime!.DisposeAsync();
            _session!.Dispose();
        }

        internal void LetGo()
        {
            CpuSensor.LetGo();
            GpuSensor.LetGo();
        }

        public async ValueTask DisposeAsync()
        {
            LetGo();
            if (_dispatcher is not null && !_hasEnded)
            {
                await InTime(Task.Run(EndTheService));
            }
        }

        private void Create()
        {
            _session = WindowsTelemetrySession.Open(
                new RazerClient(new NoLaptop()),
                SafeProvenance,
                () => LibreHardwareMonitorCpuProvider.Open(CpuDriver),
                OpenGpu,
                new LimitedCall(CpuSensor),
                new LimitedCall(GpuSensor),
                () => Clock.UtcNow);
            _runtime = new BladeRuntime(
                _session,
                _session,
                Hardware,
                new InProcessRuntimeOwnershipGate(),
                Clock);
            _dispatcher = new RuntimeIpcDispatcher(_runtime);
        }

        private GpuOpening OpenGpu()
        {
            _ = NvmlTelemetryProvider.TryOpen(
                GpuDriver,
                null,
                out NvmlTelemetryProvider? provider,
                out bool ambiguous,
                out IReadOnlyList<TelemetryGpuIdentity> gpus,
                out string diagnostic);
            return new GpuOpening(provider, ambiguous, gpus, diagnostic);
        }

        private PawnIoProvenance SafeProvenance()
        {
            CpuSensor.Pass("check of the PawnIO driver");
            return new PawnIoProvenance(
                true,
                "test",
                "test",
                "Running",
                "test",
                "Valid",
                "test",
                "test",
                "test",
                "test",
                "test",
                true,
                []);
        }
    }

    private sealed class LineLogger : ILogger
    {
        internal List<string> Lines { get; } = [];

        internal bool IsFull { get; init; }

        internal int Tries { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Tries++;
            if (IsFull)
            {
                throw new InvalidOperationException("The event log is full.");
            }

            Lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    /// <summary>
    /// Whether and where a driver hangs, and the waiting for it. The clock moves only while a call
    /// that hangs is waited for, each time a little more than was asked for, as with a real one.
    /// </summary>
    private sealed class PretendSensor(VirtualRuntimeClock clock) : ICallWaiting
    {
        // Not disposed, because a call can still be using them at the end of a test.
        private readonly ManualResetEvent _hangs = new(false);
        private readonly ManualResetEvent _letGo = new(false);

        public TimeSpan Now => clock.MonotonicNow;

        /// <summary>The next call of this name hangs.</summary>
        internal string? HangIn { get; set; }

        /// <summary>Null for never.</summary>
        internal TimeSpan? ComesBackAfter { get; set; }

        /// <summary>Runs when it begins to hang.</summary>
        internal Action? Hangs { get; set; }

        internal TimeSpan? HangsSince { get; private set; }

        internal bool IsHanging => _hangs.WaitOne(0);

        public bool Wait(WaitHandle back, TimeSpan time)
        {
            if (WaitHandle.WaitAny([back, _hangs], LongestRealWait) == 0)
            {
                return true;
            }

            TimeSpan step = time + TimeSpan.FromMilliseconds(5);
            if (HangsSince + ComesBackAfter - Now is { } left && left > TimeSpan.Zero && left < step)
            {
                step = left;
            }

            clock.Advance(step);
            return back.WaitOne(0);
        }

        internal void Pass(string what)
        {
            if (HangIn != what)
            {
                return;
            }

            HangIn = null;
            Hangs?.Invoke();
            HangsSince = clock.MonotonicNow;
            if (ComesBackAfter is { } after)
            {
                ComeBackAt(after);
            }

            _ = _hangs.Set();
            _ = _letGo.WaitOne(TimeSpan.FromMilliseconds(LongestTest));
            _ = _hangs.Reset();
        }

        internal void LetGo() => _letGo.Set();

        /// <summary>
        /// Whoever moves the clock past that moment first waits until the call is really over, as it
        /// would be on a laptop. The call has a thread of its own.
        /// </summary>
        private void ComeBackAt(TimeSpan after)
        {
            Thread call = Thread.CurrentThread;
            int beats = 0;
            _ = clock.StartBeat(after, () =>
            {
                // The first beat comes at once.
                if (++beats == 2)
                {
                    LetGo();
                    _ = call.Join(LongestRealWait);
                }
            });
        }
    }

    private sealed class PretendCpuDriver(PretendSensor sensor) : ILibreHardwareMonitorBackend
    {
        private int _timesClosed;

        internal int TimesClosed => Volatile.Read(ref _timesClosed);

        public bool PawnIoInstalled => true;

        public string LibraryVersion => "test";

        public LibreHardwareMonitorConfiguration Configuration =>
            LibreHardwareMonitorConfiguration.CpuOnly;

        public void Open() => sensor.Pass("opening of the CPU sensor");

        public IReadOnlyList<CpuSensorReading> ReadSensors()
        {
            sensor.Pass(Cpu);
            return [new CpuSensorReading("Cpu", "Temperature", "CPU Package", 50)];
        }

        public void Dispose()
        {
            sensor.Pass("closing of the CPU sensor");
            _ = Interlocked.Increment(ref _timesClosed);
        }
    }

    /// <summary>The reference part at 45 C in Custom with the GPU on Low.</summary>
    private sealed class PretendGpuDriver(PretendSensor sensor) : INvmlApi
    {
        private int _timesClosed;

        internal int TimesClosed => Volatile.Read(ref _timesClosed);

        public NvmlResult Initialize()
        {
            sensor.Pass("opening of the GPU sensor");
            return NvmlResult.Success;
        }

        public NvmlResult Shutdown()
        {
            sensor.Pass("closing of the GPU sensor");
            _ = Interlocked.Increment(ref _timesClosed);
            return NvmlResult.Success;
        }

        public NvmlResult GetDevices(out IReadOnlyList<NvmlDevice> devices)
        {
            devices =
            [
                new NvmlDevice(
                    7,
                    new TelemetryGpuIdentity(
                        ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                        "GPU-test",
                        "00000000:01:00.0"))
            ];
            return NvmlResult.Success;
        }

        public NvmlResult GetTemperatureCurrent(NvmlDevice device, out double temperature)
        {
            temperature = 45;
            return NvmlResult.Success;
        }

        public NvmlResult GetTemperatureLegacy(NvmlDevice device, out double temperature) =>
            GetTemperatureCurrent(device, out temperature);

        public NvmlResult GetPowerWatts(NvmlDevice device, out double watts)
        {
            watts = 25;
            return NvmlResult.Success;
        }

        public NvmlResult GetPowerManagementLimitWatts(NvmlDevice device, out double watts)
        {
            watts = 150;
            return NvmlResult.Success;
        }

        /// <summary>Asked only for a reading, not for the limits.</summary>
        public NvmlResult GetUtilization(
            NvmlDevice device,
            out double gpuPercent,
            out double memoryPercent)
        {
            sensor.Pass(Gpu);
            gpuPercent = 1;
            memoryPercent = 1;
            return NvmlResult.Success;
        }

        public NvmlResult GetClockMegahertz(
            NvmlDevice device,
            NvmlClockType type,
            out double megahertz)
        {
            megahertz = 1000;
            return NvmlResult.Success;
        }

        public NvmlResult GetMemory(
            NvmlDevice device,
            out ulong usedBytes,
            out ulong totalBytes)
        {
            usedBytes = 1;
            totalBytes = 2;
            return NvmlResult.Success;
        }

        public NvmlResult GetThermalLimitSpecifications(
            NvmlDevice device,
            out NvmlFieldReading shutdown,
            out NvmlFieldReading slowdown,
            out NvmlFieldReading gpuMax)
        {
            shutdown = Field(NvmlFieldId.TemperatureShutdownTLimit, -5);
            slowdown = Field(NvmlFieldId.TemperatureSlowdownTLimit, -2);
            gpuMax = Field(NvmlFieldId.TemperatureGpuMaxTLimit, 0);
            return NvmlResult.Success;
        }

        /// <summary>Asked only for the limits.</summary>
        public NvmlResult GetMarginTemperature(NvmlDevice device, out int marginCelsius)
        {
            sensor.Pass(Limits);
            marginCelsius = 30;
            return NvmlResult.Success;
        }

        public NvmlResult GetTemperatureThreshold(
            NvmlDevice device,
            NvmlTemperatureThreshold threshold,
            out double celsius)
        {
            celsius = 100;
            return NvmlResult.Success;
        }

        public NvmlResult GetThermalSettings(
            NvmlDevice device,
            uint sensorIndex,
            out uint count,
            out IReadOnlyList<NvmlThermalSensor> sensors)
        {
            count = 0;
            sensors = [];
            return NvmlResult.NotSupported;
        }

        private static NvmlFieldReading Field(uint fieldId, long celsius) => new(
            fieldId,
            NvmlResult.Success,
            NvmlValueType.SignedInt,
            celsius,
            celsius);
    }

    /// <summary>The sensors never talk to the laptop. The runtime has a pretend one of its own.</summary>
    private sealed class NoLaptop : IRazerTransport
    {
        public RazerDeviceInfo DeviceInfo => throw new NotSupportedException();

        public RazerTransportResponse Exchange(RazerTransportRequest request) =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
