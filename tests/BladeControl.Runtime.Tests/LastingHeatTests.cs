using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A processor that touches its limit for a moment ends nothing. Heat that lasts still gives the fans
/// back to the laptop at once. It locks Dynamic, unless the switch for that is off, but not Fixed.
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

    /// <summary>
    /// What comes after it: a lock for Dynamic, and nothing for Fixed or with the switch off.
    /// </summary>
    [DataTestMethod]
    [DataRow(100.0, 50.0, 10)]
    [DataRow(50.0, 77.0, 3)]
    [DataRow(50.0, 79.0, 1)]
    public async Task HeatLocksDynamicAndNotFixed(double cpu, double gpu, int readings)
    {
        await using Rig rig = Rig.On(Kind);
        await rig.Read(cpu, gpu, readings);
        Kind.AssertEndedByHeat(rig.Runtime);

        // A Stop has nothing left to do and changes nothing.
        _ = await rig.Runtime.StopThermalControlAsync();
        Kind.AssertEndedByHeat(rig.Runtime);

        await rig.AssertLockedOnlyWhereHeatLocks();
    }

    /// <summary>
    /// That is a fault for all. A Stop that works opens no lock, and there is one only where heat
    /// locks.
    /// </summary>
    [DataTestMethod]
    [DataRow(100.0, 50.0, 10)]
    [DataRow(50.0, 79.0, 1)]
    public async Task HeatWithoutAConfirmedHandoverIsAFaultUntilAStopWorks(
        double cpu,
        double gpu,
        int readings)
    {
        await using Rig rig = Rig.On(Kind);
        rig.TheHandoverWorks = false;

        await rig.Read(cpu, gpu, readings);

        AssertIsAFault();
        Assert.IsFalse((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
        AssertIsAFault();

        rig.TheHandoverWorks = true;
        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);

        Kind.AssertEndedByHeat(rig.Runtime);
        await rig.AssertLockedOnlyWhereHeatLocks();

        void AssertIsAFault()
        {
            RuntimeStatus status = rig.Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Faulted, status.State);
            Assert.IsTrue(status.StopWouldHandOver);
            Assert.IsFalse(rig.Runtime.TriesByItself, "The laptop did not sleep.");
            Assert.IsNotNull(status.LastFailureReason);
            Assert.AreEqual(Kind.HeatLocks, status.EmergencyStatus is not null);
            Assert.AreEqual(Kind.HeatLocks, rig.IsSaved);
            Assert.AreEqual(Kind.IsFixed ? "Emergency" : null, status.FixedProtection.EndedBecause);
            Assert.AreEqual(Kind.HeatLocks ? null : "Emergency", Kind.EndedBecause(rig.Runtime));
        }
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
            Runtime = _parts.CreateRuntime(
                emergencyLock: _lock,
                heatLocksDynamic: kind.HeatLocksDynamic);
        }

        internal BladeRuntime Runtime { get; }

        internal bool IsSaved => _lock.Reason is not null;

        internal bool TheHandoverWorks
        {
            set => _parts.Hardware.AutoSucceeds = value;
        }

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
            _kind.AssertEndedByHeat(Runtime);
            if (!_kind.HeatLocks)
            {
                Assert.IsNull(_lock.Reason);
                string line = Runtime.GetStatus().RecentEvents
                    .OfType<SessionStoppedEvent>()
                    .Single()
                    .Message;
                StringAssert.StartsWith(line, _kind.HeatEndedIt);
                StringAssert.Contains(line, reason);
            }
            else
            {
                StringAssert.Contains(Runtime.GetStatus().EmergencyStatus, reason);
                StringAssert.Contains(_lock.Reason, reason);
            }
        }

        /// <summary>For this service and for the next one, once the laptop is cool again.</summary>
        internal async Task AssertLockedOnlyWhereHeatLocks()
        {
            (_parts.Telemetry.FixedCpuTemperature, _parts.Telemetry.FixedGpuTemperature) = (50, 45);
            Assert.AreEqual(_kind.HeatLocks, IsSaved);
            if (_kind.HeatLocks)
            {
                Assert.ThrowsException<RuntimeOwnershipException>(
                    () => SessionKind.Fixed.Start(Runtime));
                Assert.ThrowsException<RuntimeOwnershipException>(
                    () => SessionKind.Dynamic.Start(Runtime));
                return;
            }

            SessionKind.Fixed.Start(Runtime);
            RuntimeStatus status = Runtime.GetStatus();
            Assert.IsTrue(status.FixedProtection.IsWatching);
            Assert.IsNull(status.FixedProtection.EndedBecause, "The old ending is over.");
            Assert.IsNull(status.DynamicEnding, "The old ending is over.");
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsTrue(Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded, "Firmware.");
            SessionKind.Dynamic.Start(Runtime);
            Assert.AreEqual(RuntimeState.Running, Runtime.State);
            _ = await Runtime.StopThermalControlAsync();
            Assert.IsNull(_lock.Reason);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }

    private protected sealed class SavedLock : IEmergencyLock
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

    /// <summary>The runtime is built here as the service builds it: nobody mentions the switch.</summary>
    [TestMethod]
    public async Task WithoutTheParameterHeatLocksDynamic()
    {
        RuntimeLifecycleTests.RuntimeRig parts = new();
        (parts.Telemetry.FixedCpuTemperature, parts.Telemetry.FixedGpuTemperature) = (60, 50);
        SavedLock saved = new();
        await using BladeRuntime runtime = new(
            parts.Telemetry,
            parts.Telemetry,
            parts.Hardware,
            new SharedTestOwnershipGate(),
            parts.Clock,
            emergencyLock: saved);
        runtime.StartThermalControl();
        parts.Telemetry.FixedCpuTemperature = 100;

        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 10);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
        StringAssert.Contains(saved.Reason, "CPU Package temperature held at or above 95 C");
        parts.Telemetry.FixedCpuTemperature = 50;
        Assert.ThrowsException<RuntimeOwnershipException>(runtime.StartThermalControl);
    }
}

/// <summary>With Dynamic and the switch for its lock off.</summary>
[TestClass]
public sealed class SwitchedOffLastingHeatTests : LastingHeatCases
{
    private protected override SessionKind Kind => SessionKind.DynamicWithoutTheLock;

    /// <summary>Nothing is locked, but a start still needs a laptop that is cool enough.</summary>
    [TestMethod]
    public async Task ALaptopThatIsStillHotRefusesTheNextStart()
    {
        RuntimeLifecycleTests.RuntimeRig parts = new();
        (parts.Telemetry.FixedCpuTemperature, parts.Telemetry.FixedGpuTemperature) = (60, 50);
        await using BladeRuntime runtime = parts.CreateRuntime(heatLocksDynamic: false);
        runtime.StartThermalControl();
        parts.Telemetry.FixedCpuTemperature = 100;
        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 10);
        Kind.AssertEndedByHeat(runtime);
        int operations = parts.Hardware.Operations.Count;

        Assert.ThrowsException<ThermalPreflightException>(runtime.StartThermalControl);

        Assert.AreEqual(operations, parts.Hardware.Operations.Count, "Nothing was written.");
        Kind.AssertEndedByHeat(runtime);
        parts.Telemetry.FixedCpuTemperature = 50;
        runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, runtime.State);
        Assert.IsNull(runtime.GetStatus().DynamicEnding, "The old ending is over.");
    }

    /// <summary>Other trouble can have saved it, or a service from before the switch.</summary>
    [TestMethod]
    public async Task ASavedLockStillLocksTheNextStart()
    {
        const string Reason = "an emergency from before";
        RuntimeLifecycleTests.RuntimeRig parts = new();
        SavedLock saved = new();
        saved.Save(Reason);
        await using BladeRuntime next = parts.CreateRuntime(
            emergencyLock: saved,
            heatLocksDynamic: false);

        Assert.IsTrue(next.InitializeHost());

        Assert.AreEqual(RuntimeState.EmergencyHandoff, next.State);
        StringAssert.Contains(next.GetStatus().EmergencyStatus, Reason);
        Assert.ThrowsException<RuntimeOwnershipException>(() => SessionKind.Fixed.Start(next));
        Assert.ThrowsException<RuntimeOwnershipException>(() => Kind.Start(next));
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedLastingHeatTests : LastingHeatCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
