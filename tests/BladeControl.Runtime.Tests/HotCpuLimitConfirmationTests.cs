using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The heat of the processor has no say in which graphics limits count.
/// </summary>
/// <remarks>
/// A processor at 90 C or more is ordinary under load, and it can stay there for long. If the
/// second answer of the driver did not count meanwhile, the lowest limits would stay in force, and
/// a graphics card at an ordinary 77 C would end the session and lock the fans.
/// </remarks>
[TestClass]
public sealed class HotCpuLimitConfirmationTests
{
    private const double HotCpu = 92;

    /// <summary>Ordinary under the high limits. Under the low ones it ends the session.</summary>
    private const double WarmGpu = 78;

    private static readonly GpuThermalLimits High = FakeRuntimeTelemetry.BalancedGpuLimits;
    private static readonly GpuThermalLimits Low = FakeRuntimeTelemetry.ReferenceGpuLimits;

    /// <summary>Only the start itself needs a cool processor. Every later look finds it hot.</summary>
    [TestMethod]
    public async Task AfterAStartTheSecondAnswerCountsWhileTheCpuIsHot()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, High);
        rig.Telemetry.FixedCpuTemperature = HotCpu;
        await rig.RunFor(4.5);
        rig.AssertInForce(Low, looks: 1);

        await rig.RunUntilLooks(2);

        rig.AssertInForce(High, looks: 2);
        rig.Telemetry.FixedGpuTemperature = WarmGpu;
        await rig.RunFor(30);
        rig.AssertInForce(High, looks: 2);
    }

    /// <summary>
    /// The look right after a change from outside asks for what a start asks for. The later ones
    /// do not.
    /// </summary>
    [TestMethod]
    public async Task AfterAChangeFromOutsideTheSecondAnswerCountsWhileTheCpuIsHot()
    {
        await using Rig rig = await Rig.JustChangedOutsideToBalanced();
        rig.Telemetry.FixedCpuTemperature = HotCpu;
        await rig.RunFor(4.5);
        rig.AssertInForce(Low, looks: 3);

        await rig.RunUntilLooks(4);

        rig.AssertInForce(High, looks: 4);
        rig.Telemetry.FixedGpuTemperature = WarmGpu;
        await rig.RunFor(30);
        rig.AssertInForce(High, looks: 4);
    }

    /// <summary>
    /// The graphics card gets hot in that very look, or the low limits would have ended the session
    /// already. Heat is what the limits are for, and no reason to doubt them.
    /// </summary>
    [TestMethod]
    public async Task AHotGpuInTheLookDoesNotHoldBackTheSecondAnswerEither()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, High);
        rig.Telemetry.BeforeRead = _ =>
            rig.Telemetry.FixedGpuTemperature = rig.Telemetry.QualificationReads > 1 ? 82 : 45;

        await rig.RunUntilLooks(2);
        await rig.RunFor(30);

        rig.AssertInForce(High, looks: 2);
    }

    /// <summary>High, low, high: no two answers in a row agree.</summary>
    [TestMethod]
    public async Task OneAnswerAloneLoosensNothingWhileTheCpuIsHot()
    {
        await using Rig rig = await Rig.JustChangedOutsideToBalanced();
        rig.Telemetry.FixedCpuTemperature = HotCpu;
        rig.Telemetry.GpuThermalLimits = Low;
        await rig.RunUntilLooks(4);
        rig.AssertInForce(Low, looks: 4);

        rig.Telemetry.GpuThermalLimits = High;
        await rig.RunUntilLooks(5);
        rig.AssertInForce(Low, looks: 5);

        await rig.RunUntilLooks(6);
        rig.AssertInForce(High, looks: 6);
    }

    /// <summary>
    /// Only the look is spoiled. It loosens nothing, and the next good one does, hot as it is.
    /// </summary>
    [DataTestMethod]
    [DataRow("no CPU temperature")]
    [DataRow("an old CPU temperature")]
    [DataRow("no GPU temperature")]
    [DataRow("no GPU temperature, but limits")]
    [DataRow("an unsafe driver")]
    public async Task ALookThatCannotBeTrustedLoosensNothing(string wrong)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, High);
        rig.Telemetry.FixedCpuTemperature = HotCpu;
        int looksSeen = 1;
        rig.Telemetry.BeforeRead = _ =>
        {
            bool spoiled = looksSeen == 1 && rig.Telemetry.QualificationReads == 2;
            looksSeen = rig.Telemetry.QualificationReads;
            rig.Telemetry.MissingCpu = spoiled && wrong == "no CPU temperature";
            rig.Telemetry.CpuAge = TimeSpan.FromSeconds(
                spoiled && wrong == "an old CPU temperature" ? 3 : 0);
            rig.Telemetry.MissingGpu = spoiled && wrong == "no GPU temperature";
            rig.Telemetry.MissingGpuInSample =
                spoiled && wrong == "no GPU temperature, but limits";
            rig.Telemetry.CpuProviderProvenanceSafe = !spoiled || wrong != "an unsafe driver";
        };

        await rig.RunUntilLooks(2);
        rig.AssertInForce(Low, looks: 2);
        await rig.RunFor(4.5);
        rig.AssertInForce(Low, looks: 2);

        await rig.RunUntilLooks(3);
        rig.AssertInForce(High, looks: 3);
    }

    /// <summary>Its own limits answer its heat, before the graphics limits count and after.</summary>
    [DataTestMethod]
    [DataRow(1, 94.9, 3, false, DisplayName = "before, just below 95")]
    [DataRow(1, 95, 4.5, false, DisplayName = "before, at 95 nine times")]
    [DataRow(1, 95, 5, true, DisplayName = "before, at 95 ten times")]
    [DataRow(1, 100, 4.5, false, DisplayName = "before, at 100 nine times")]
    [DataRow(1, 100, 5, true, DisplayName = "before, at 100 ten times")]
    [DataRow(6, 94.9, 10, false, DisplayName = "after, just below 95")]
    [DataRow(6, 95, 4.5, false, DisplayName = "after, at 95 nine times")]
    [DataRow(6, 95, 5, true, DisplayName = "after, at 95 ten times")]
    [DataRow(6, 100, 4.5, false, DisplayName = "after, at 100 nine times")]
    [DataRow(6, 100, 5, true, DisplayName = "after, at 100 ten times")]
    public async Task ACpuAtItsOwnLimitsStillEndsTheSession(
        double hotFor,
        double celsius,
        double seconds,
        bool ends)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, High);
        rig.Telemetry.FixedCpuTemperature = HotCpu;
        await rig.RunFor(hotFor);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Telemetry.FixedCpuTemperature = celsius;
        await rig.RunFor(seconds);

        Assert.AreEqual(
            ends ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.Runtime.State);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly VirtualRuntimeClock _clock = new();
        private readonly StatefulPerformanceTransport _transport;

        private Rig(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            _transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.High);
            Telemetry = new FakeRuntimeTelemetry(_clock)
            {
                GpuThermalLimits = limits,
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(_transport)),
                new SharedTestOwnershipGate(),
                _clock);
        }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal static Rig Running(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            Rig rig = new(mode, limits);
            rig.Runtime.StartThermalControl();
            return rig;
        }

        /// <summary>
        /// Settled in Silent, then changed as a keyboard shortcut does. The third look has found
        /// the high limits for the first time.
        /// </summary>
        internal static async Task<Rig> JustChangedOutsideToBalanced()
        {
            Rig rig = Running(RazerPerformanceMode.Silent, Low);
            await rig.RunUntilLooks(2);
            rig._transport.Zone1Mode = RazerPerformanceMode.Balanced;
            rig._transport.Zone2Mode = RazerPerformanceMode.Balanced;
            rig.Telemetry.GpuThermalLimits = High;
            await rig.RunUntilLooks(3);
            rig.AssertInForce(Low, looks: 3);
            return rig;
        }

        /// <summary>Runs until the limits have been looked for this often, start included.</summary>
        internal async Task RunUntilLooks(int count)
        {
            for (int cycle = 0; cycle < 30 && Telemetry.QualificationReads < count; cycle++)
            {
                await RunFor(0.5);
            }

            Assert.AreEqual(count, Telemetry.QualificationReads, Runtime.State.ToString());
        }

        internal async Task RunFor(double seconds)
        {
            TimeSpan until = _clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (_clock.MonotonicNow < until && Runtime.State == RuntimeState.Running)
            {
                _clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }

        internal void AssertInForce(GpuThermalLimits expected, int looks)
        {
            RuntimeStatusDto status = RuntimeIpcDtoMapper.ToSummaryDto(Runtime.GetStatus());
            Assert.AreEqual("Running", status.State, status.EmergencyStatus);
            Assert.AreEqual(looks, Telemetry.QualificationReads);
            Assert.AreEqual(
                new HandoverLimits(
                    expected.CriticalCoolingCelsius,
                    expected.SustainedEmergencyCelsius,
                    expected.ImmediateEmergencyCelsius),
                status.GpuLimits);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}
