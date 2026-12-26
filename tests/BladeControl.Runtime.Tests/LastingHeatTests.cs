using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A processor that touches its limit for a moment ends nothing. Heat that lasts still gives the fans
/// back to the laptop.
/// </summary>
public abstract class LastingHeatCases
{
    /// <summary>
    /// 47 seconds of a real laptop at about 10 percent load, CPU and GPU. Seven readings have the CPU
    /// at 90 C or more and four at 95 C or more, never two of those in a row. The last one is 100 C.
    /// </summary>
    private static readonly (double Cpu, double Gpu)[] Recorded =
    [
        (73, 59), (73, 59), (84, 58), (74, 59), (82, 59), (73, 59), (73, 59), (73, 59),
        (73, 58), (73, 58), (73, 58), (73, 58), (71, 58), (73, 58), (73, 58), (71, 58),
        (84, 58), (82, 58), (80, 58), (71, 58), (75, 58), (73, 58), (84, 58), (78, 58),
        (71, 58), (71, 58), (76, 58), (79, 58), (79, 58), (70, 58), (77, 58), (70, 58),
        (71, 58), (70, 58), (73, 58), (70, 58), (79, 58), (70, 58), (70, 58), (81, 57),
        (70, 58), (70, 58), (70, 58), (71, 58), (70, 58), (75, 58), (71, 58), (79, 58),
        (71, 58), (77, 58), (74, 58), (82, 58), (86, 58), (93, 58), (95, 58), (90, 58),
        (87, 58), (97, 58), (91, 58), (97, 58), (73, 58), (73, 58), (73, 58), (70, 58),
        (70, 58), (71, 58), (70, 58), (71, 58), (71, 58), (82, 58), (71, 58), (77, 58),
        (70, 58), (71, 57), (70, 57), (69, 57), (76, 57), (70, 57), (77, 57), (69, 57),
        (70, 57), (70, 57), (74, 58), (80, 56), (69, 57), (69, 56), (70, 56), (88, 56),
        (77, 56), (83, 56), (70, 56), (70, 56), (100, 56)
    ];

    private protected abstract SessionKind Kind { get; }

    [TestMethod]
    public async Task ARecordedLoadWithShortJumpsRaisesTheFansAndEndsNothing()
    {
        Assert.AreEqual(93, Recorded.Length);
        await using Rig rig = Rig.On(Kind);

        foreach ((double cpu, double gpu) in Recorded)
        {
            await rig.Read(cpu, gpu);
            rig.AssertStillOn($"{cpu} C");
        }

        Assert.IsTrue(rig.FansWereRaised, "Heat still raises the fans.");
        await rig.Read(70, 56);
        rig.AssertStillOn("after the last one");
    }

    [DataTestMethod]
    [DataRow(95.0)]
    [DataRow(97.0)]
    [DataRow(100.0)]
    [DataRow(105.0)]
    public async Task OnlyTenHotReadingsInARowGiveTheFansBack(double cpu)
    {
        await using Rig rig = Rig.On(Kind);

        for (int reading = 1; reading <= 9; reading++)
        {
            await rig.Read(cpu);
            Assert.IsTrue(rig.FansWereRaised, "The first one already asks for full speed.");
            rig.AssertStillOn($"reading {reading}");
        }

        await rig.Read(cpu);

        rig.AssertHandedOver("CPU Package temperature held at or above 95 C for 10 consecutive");
    }

    [TestMethod]
    public async Task OneCoolerReadingStartsTheCountAgain()
    {
        await using Rig rig = Rig.On(Kind);
        await rig.Read(100, times: 9);
        await rig.Read(94.9);
        await rig.Read(95, times: 9);
        rig.AssertStillOn("nine in a row for the second time");

        await rig.Read(95);

        rig.AssertHandedOver("CPU Package temperature held at or above 95 C for 10 consecutive");
    }

    /// <summary>The graphics card does not jump like that, so its limits stay as strict as before.</summary>
    [DataTestMethod]
    [DataRow(77.0, 3, "GPU core temperature held at or above")]
    [DataRow(78.9, 3, "GPU core temperature held at or above")]
    [DataRow(79.0, 1, "GPU core temperature reached")]
    public async Task TheGraphicsCardKeepsItsOwnNumbers(double gpu, int readings, string reason)
    {
        await using Rig rig = Rig.On(Kind);
        for (int reading = 1; reading < readings; reading++)
        {
            await rig.Read(50, gpu);
            rig.AssertStillOn($"reading {reading}");
        }

        await rig.Read(50, gpu);

        rig.AssertHandedOver(reason);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeLifecycleTests.RuntimeRig _parts = new();
        private readonly SavedLock _lock = new();
        private readonly SessionKind _kind;

        private Rig(SessionKind kind)
        {
            _kind = kind;
            (_parts.Telemetry.FixedCpuTemperature, _parts.Telemetry.FixedGpuTemperature) = (60, 50);
            Runtime = _parts.CreateRuntime(emergencyLock: _lock);
        }

        internal BladeRuntime Runtime { get; }

        internal bool FansWereRaised =>
            _parts.Hardware.Operations.Contains($"Set {FanRpm.MaximumValue}");

        internal static Rig On(SessionKind kind)
        {
            Rig rig = new(kind);
            kind.Start(rig.Runtime);
            return rig;
        }

        internal async Task Read(double cpu, double gpu = 50, int times = 1)
        {
            (_parts.Telemetry.FixedCpuTemperature, _parts.Telemetry.FixedGpuTemperature) = (cpu, gpu);
            await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: times);
        }

        internal void AssertStillOn(string when)
        {
            Assert.AreEqual(RuntimeState.Running, _kind.StateOf(Runtime), when);
            Assert.AreEqual(0, _parts.Hardware.AutoAttempts, when);
            Assert.IsNull(Runtime.GetStatus().EmergencyStatus, when);
            Assert.IsNull(_lock.Reason, when);
        }

        /// <summary>The laptop has the fans after this very cycle.</summary>
        internal void AssertHandedOver(string reason)
        {
            Assert.AreEqual(1, _parts.Hardware.AutoAttempts);
            Assert.IsTrue(_parts.Hardware.ModeState.IsKnownAuto);
            Assert.AreEqual(RuntimeState.EmergencyHandoff, Runtime.State);
            StringAssert.Contains(Runtime.GetStatus().EmergencyStatus, reason);
            StringAssert.Contains(_lock.Reason, reason);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }

    private sealed class SavedLock : IEmergencyLock
    {
        internal string? Reason { get; private set; }

        public string? Read() => Reason;

        public void Save(string reason) => Reason = reason;
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class LastingHeatTests : LastingHeatCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedLastingHeatTests : LastingHeatCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
