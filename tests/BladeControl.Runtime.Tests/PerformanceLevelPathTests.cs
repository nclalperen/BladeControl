using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Every level the policy lists has to work the whole way from an IPC request to the bytes on
/// the wire, and back again when a session ends.
/// </summary>
/// <remarks>
/// The levels were once opened in the packet policy alone. Each layer above it still refused
/// them, and the IPC test stopped at a fake controller that accepted anything, so nothing
/// showed that the feature could not be used. These run the production dispatcher, runtime and
/// Razer client; only the HID device is simulated.
/// </remarks>
[TestClass]
public sealed class PerformanceLevelPathTests
{
    public static IEnumerable<object[]> EveryPair() =>
        from cpu in PerformanceLevelPolicy.CpuLevels
        from gpu in PerformanceLevelPolicy.GpuLevels
        select new object[] { cpu.ToString(), gpu.ToString() };

    [DataTestMethod]
    [DynamicData(nameof(EveryPair), DynamicDataSourceType.Method)]
    public async Task EveryPairReachesTheControllerAndReadsBack(string cpu, string gpu)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);

        // A level already in force is not written again, so start from different ones.
        rig.Transport.CpuLevel = cpu == "Low"
            ? RazerCpuPerformanceLevel.Medium
            : RazerCpuPerformanceLevel.Low;
        rig.Transport.GpuLevel = gpu == "Low"
            ? RazerGpuPerformanceLevel.Medium
            : RazerGpuPerformanceLevel.Low;

        RuntimeIpcResponse response = await rig.Apply("Custom", cpu, gpu);

        Assert.IsTrue(response.Succeeded, response.Error);
        CollectionAssert.AreEqual(
            new[] { $"1:{ValueOf(cpu, cpu: true)}", $"2:{ValueOf(gpu, cpu: false)}" },
            rig.LevelWrites(),
            "Exactly one write per cluster, carrying the level that was asked for.");
        Assert.AreEqual(RazerPerformanceMode.Custom, rig.Transport.Zone1Mode);
        Assert.AreEqual(RazerPerformanceMode.Custom, rig.Transport.Zone2Mode);

        RuntimeIpcResponse state = await rig.Send(RuntimeIpcOperation.GetPerformanceState, null);
        using JsonDocument json = JsonDocument.Parse(
            RuntimeIpcDispatcher.SerializeResponse(state));
        JsonElement data = json.RootElement.GetProperty("Data");
        Assert.AreEqual(cpu, data.GetProperty("CpuLevel").GetString());
        Assert.AreEqual(gpu, data.GetProperty("GpuLevel").GetString());
    }

    /// <summary>Opening a level is no use if Dynamic then refuses to run in it.</summary>
    [DataTestMethod]
    [DynamicData(nameof(EveryPair), DynamicDataSourceType.Method)]
    public async Task DynamicRunsInEveryPairAndStoppingRestoresIt(string cpu, string gpu)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);
        Assert.IsTrue((await rig.Apply("Custom", cpu, gpu)).Succeeded);

        rig.Runtime.StartThermalControl();
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);

        // Moved by something else, so that stopping has something to restore.
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Low;
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;
        ThermalSessionResult? stopped = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(stopped!.Succeeded, stopped.Message);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(cpu, rig.Transport.CpuLevel.ToString());
        Assert.AreEqual(gpu, rig.Transport.GpuLevel.ToString());
    }

    /// <summary>
    /// A level nobody has run may move the GPU to a thermal target nobody has checked. Opening
    /// it must not open the thermal gate with it.
    /// </summary>
    [DataTestMethod]
    [DynamicData(nameof(EveryPair), DynamicDataSourceType.Method)]
    public async Task DynamicIsRefusedWhenALevelHasNoRecognisedLimits(string cpu, string gpu)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);
        Assert.IsTrue((await rig.Apply("Custom", cpu, gpu)).Succeeded);
        rig.Telemetry.GpuThermalLimits = null;
        int writes = rig.Transport.WriteCount;

        Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);

        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
    }

    /// <summary>The same, when the level is chosen while Dynamic is already running.</summary>
    [DataTestMethod]
    [DynamicData(nameof(EveryPair), DynamicDataSourceType.Method)]
    public async Task ChoosingALevelWithoutRecognisedLimitsHandsTheFansBack(string cpu, string gpu)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);
        rig.Runtime.StartThermalControl();
        rig.Telemetry.GpuThermalLimits = null;

        _ = await rig.Apply("Custom", cpu, gpu);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);

        // Reads are refused now, so the status has to name the level that stayed in force.
        Assert.IsFalse(
            (await rig.Send(RuntimeIpcOperation.GetPerformanceState, null)).Succeeded);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("Custom", status.PerformanceAfterEmergency!.Mode.Zone1PerformanceMode);
        Assert.AreEqual("Auto", status.PerformanceAfterEmergency.Mode.Zone1FanMode);
        Assert.AreEqual(cpu, status.PerformanceAfterEmergency.CpuLevel);
        Assert.AreEqual(gpu, status.PerformanceAfterEmergency.GpuLevel);
    }

    /// <summary>
    /// The handover starts with a read. When that fails the fans still go back, and the level
    /// named afterwards is the new one, not the one from the start of the session.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, DisplayName = "first read fails")]
    [DataRow(2, DisplayName = "both reads before the write fail")]
    public async Task AFailedReadAtTheHandoverStillNamesTheNewLevel(int failingReads)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom);
        rig.Runtime.StartThermalControl();
        rig.LoseTheLimitsAndThen(() =>
        {
            // A read gives up at its first failed call.
            for (int call = 1; call <= failingReads; call++)
            {
                rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + call);
            }
        });

        Assert.IsTrue((await rig.Apply("Custom", "Medium", "High")).Succeeded);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("EmergencyHandoff", status.State);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual("Auto", status.PerformanceAfterEmergency!.Mode.Zone1FanMode);
        Assert.AreEqual("Auto", status.PerformanceAfterEmergency.Mode.Zone2FanMode);
        Assert.AreEqual("Medium", status.PerformanceAfterEmergency.CpuLevel);
        Assert.AreEqual("High", status.PerformanceAfterEmergency.GpuLevel);
    }

    /// <summary>
    /// With the fans still in Manual the status must not say the laptop has them, nor carry an
    /// earlier read as the level in force. Reads are refused too, so the level stays unnamed.
    /// </summary>
    [TestMethod]
    public async Task AHandoverThatFailsNamesNoOldLevel()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom);
        rig.Runtime.StartThermalControl();
        rig.LoseTheLimitsAndThen(() => rig.Transport.AfterRequest = _ =>
            rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count));

        _ = await rig.Apply("Custom", "Medium", "High");

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("Faulted", status.State);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.IsNull(status.PerformanceAfterEmergency);

        rig.Transport.AfterRequest = null;
        rig.Transport.FailCallNumbers.Clear();
        Assert.AreEqual(RazerCpuPerformanceLevel.Medium, rig.Transport.CpuLevel);
        Assert.IsFalse(
            (await rig.Send(RuntimeIpcOperation.GetPerformanceState, null)).Succeeded);
    }

    /// <summary>
    /// A new stop can complete the handover later. Reads stay refused, so the status has to name
    /// the level then, and it is the one chosen last, which the stop must not undo.
    /// </summary>
    [TestMethod]
    public async Task AStopThatCompletesAFailedHandoverNamesTheLevelInForce()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom);
        rig.Runtime.StartThermalControl();
        rig.LoseTheLimitsAndThen(() => rig.Transport.AfterRequest = _ =>
            rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count));
        _ = await rig.Apply("Custom", "Medium", "High");
        Assert.AreEqual("Faulted", (await rig.Status()).State);

        rig.Transport.AfterRequest = null;
        rig.Transport.FailCallNumbers.Clear();
        ThermalSessionResult? stopped = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(stopped!.Succeeded, stopped.Message);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("EmergencyHandoff", status.State);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual(RazerCpuPerformanceLevel.Medium, rig.Transport.CpuLevel);
        Assert.AreEqual(RazerGpuPerformanceLevel.High, rig.Transport.GpuLevel);
        Assert.AreEqual("Custom", status.PerformanceAfterEmergency!.Mode.Zone1PerformanceMode);
        Assert.AreEqual("Auto", status.PerformanceAfterEmergency.Mode.Zone1FanMode);
        Assert.AreEqual("Medium", status.PerformanceAfterEmergency.CpuLevel);
        Assert.AreEqual("High", status.PerformanceAfterEmergency.GpuLevel);
        Assert.IsFalse((await rig.Apply("Silent", null, null)).Succeeded, "The lock stays.");
    }

    /// <summary>
    /// Nothing runs, and another program takes a fan in the middle of a change. The change is
    /// undone, and the laptop has both fans again.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "fan 1")]
    [DataRow(true, DisplayName = "both fans")]
    public async Task AChangeWithNothingRunningNeverPutsAFanIntoManual(bool both)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);
        rig.Transport.DisturbTheChangeTo(
            RazerPerformanceMode.Silent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: both);

        PerformanceApplyResult result =
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(4, rig.Transport.WriteCount);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual(RazerPerformanceMode.Balanced, rig.Transport.Zone1Mode);
        Assert.AreEqual(RazerPerformanceMode.Balanced, rig.Transport.Zone2Mode);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
    }

    /// <summary>Without a session this count is the only sign of a change for other clients.</summary>
    [TestMethod]
    public async Task EveryAttemptedChangeIsCountedInTheStatus()
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);
        Assert.AreEqual(0, (await rig.Status()).PerformanceApplyCount);
        Assert.IsNull((await rig.Status()).PerformanceAfterEmergency);

        Assert.IsTrue((await rig.Apply("Silent", null, null)).Succeeded);
        Assert.AreEqual(1, (await rig.Status()).PerformanceApplyCount);

        Assert.IsFalse((await rig.Apply("Custom", "Overclock", "Low")).Succeeded);
        Assert.AreEqual(1, (await rig.Status()).PerformanceApplyCount, "Nothing was attempted.");
    }

    [DataTestMethod]
    [DataRow("Overclock", "Low")]
    [DataRow("Low", "Overclock")]
    [DataRow("Turbo", "Low")]
    [DataRow(null, "Low")]
    [DataRow("Low", null)]
    public async Task ALevelOutsideThePolicyIsRefusedWithoutAWrite(string? cpu, string? gpu)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced);

        RuntimeIpcResponse response = await rig.Apply("Custom", cpu, gpu);

        Assert.IsFalse(response.Succeeded);
        StringAssert.Contains(response.Error, "is not one this build sends");
        Assert.AreEqual(0, rig.Transport.WriteCount);
    }

    /// <summary>Set by another tool, Overclock is reported as it is and not taken over.</summary>
    [TestMethod]
    public async Task OverclockIsReadButDynamicWillNotStartInIt()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Overclock;

        RuntimeIpcResponse state = await rig.Send(RuntimeIpcOperation.GetPerformanceState, null);
        StringAssert.Contains(RuntimeIpcDispatcher.SerializeResponse(state), "Overclock");

        Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);
        Assert.AreEqual(0, rig.Transport.WriteCount);
    }

    private static int ValueOf(string name, bool cpu) => name switch
    {
        "Low" => 0,
        "Medium" => 1,
        "High" => 2,
        "Boost" when cpu => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No protocol value.")
    };

    private sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;

        internal Rig(RazerPerformanceMode mode)
        {
            var clock = new VirtualRuntimeClock();
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(clock)
            {
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                clock);
            _dispatcher = new RuntimeIpcDispatcher(Runtime);
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        /// <summary>
        /// Makes the next change end the session, and acts on the temperature read that looks
        /// for the new limits, right before the fans are handed back.
        /// </summary>
        internal void LoseTheLimitsAndThen(Action action)
        {
            Telemetry.GpuThermalLimits = null;
            Telemetry.BeforeRead = _ =>
            {
                Telemetry.BeforeRead = null;
                action();
            };
        }

        internal Task<RuntimeIpcResponse> Apply(string mode, string? cpu, string? gpu) =>
            Send(
                RuntimeIpcOperation.ApplyPerformanceProfile,
                new ApplyPerformanceProfileRequest(mode, cpu, gpu));

        internal async Task<RuntimeIpcResponse> Send(RuntimeIpcOperation operation, object? payload) =>
            await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                RuntimeIpcDispatcher.ProtocolVersion,
                Guid.NewGuid(),
                operation,
                payload is null ? null : JsonSerializer.SerializeToElement(payload)));

        internal async Task<RuntimeStatusDto> Status() =>
            (RuntimeStatusDto)(await Send(RuntimeIpcOperation.GetRuntimeStatus, null)).Data!;

        internal string[] LevelWrites() => Transport.Requests
            .Where(packet =>
                packet.CommandId == RazerCommands.WriteBackPerformanceLevelCommandId)
            .Select(packet => $"{packet.Arguments[1]}:{packet.Arguments[2]}")
            .ToArray();

        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
        }
    }
}
