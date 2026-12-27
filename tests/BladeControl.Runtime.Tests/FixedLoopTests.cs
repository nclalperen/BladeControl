using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The service runs the control loop of a watched Fixed: one loop at a time, and never none while
/// Fixed is watched, whatever is pressed and whenever.
/// </summary>
/// <remarks>
/// Every press goes the way of the app and the command line. The loop is the real one. Between two
/// cycles it waits until the test lets it go on, so nothing here depends on how fast it runs.
/// </remarks>
[TestClass]
public sealed class FixedLoopTests
{
    private const string FixedIsOn =
        "A standalone fixed fan profile owns Manual mode. Apply Auto before starting thermal control.";

    private const string DynamicIsOn =
        "Direct profile/diagnostic operation rejected while runtime state is Running.";

    [ClassCleanup]
    public static void WriteWhatPassed() => ClockCause.WritePassed();

    // --- One press after the other -------------------------------------------------------------

    [TestMethod]
    public async Task EveryPressWorksInTurnWithoutWaiting()
    {
        await using Rig rig = new();

        AssertApplied(await rig.PressFixed(2000, 2600));
        await rig.AssertFixedIsWatched(2000, 2600);

        AssertApplied(await rig.PressFixed(2500, 3100));
        await rig.AssertFixedIsWatched(2500, 3100);

        AssertApplied(await rig.PressFirmware());
        await rig.AssertNothingIsOn();

        Assert.AreEqual("Running", ((RuntimeStatusDto)Answered(await rig.PressDynamic())).State);
        Assert.AreEqual(1, rig.Loops);

        Assert.IsTrue(((StopThermalControlResultDto)Answered(await rig.PressStop())).Succeeded);
        await rig.AssertNothingIsOn();

        AssertApplied(await rig.PressFixed(2000, 2600));
        await rig.AssertFixedIsWatched(2000, 2600);

        await rig.AssertTheLoopProtects();
        Assert.AreEqual(1, rig.MostLoops, "Never two at a time.");
    }

    [TestMethod]
    public async Task DynamicOverAFixedIsRefusedAndFixedGoesOn()
    {
        await using Rig rig = await Rig.WithFixed();

        RuntimeIpcResponse response = await rig.PressDynamic();

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(FixedIsOn, response.Error);
        Assert.AreEqual(1, rig.LoopsStarted, "The same loop goes on.");
        await rig.AssertFixedIsWatched(2000, 2600);
        await rig.AssertTheLoopProtects();
    }

    [DataTestMethod]
    [DataRow("Fixed", DynamicIsOn)]
    [DataRow("Firmware", DynamicIsOn)]
    [DataRow("Dynamic", "Thermal control is already running.")]
    public async Task APressOverDynamicIsRefusedAndDynamicGoesOn(string press, string error)
    {
        await using Rig rig = new();
        _ = Answered(await rig.PressDynamic());

        RuntimeIpcResponse response = await rig.Press(press);

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(error, response.Error);
        Assert.AreEqual(1, rig.LoopsStarted, "The same loop goes on.");
        Assert.AreEqual(1, rig.Loops);
        Assert.AreEqual("Running", (await rig.Status()).State);
        await rig.Ready();
        int reads = rig.Telemetry.ControlReads;
        await rig.Cycle();
        rig.Look();
        try
        {
            Assert.IsTrue(rig.Telemetry.ControlReads > reads);
        }
        catch (AssertFailedException failure)
        {
            await rig.Report(nameof(APressOverDynamicIsRefusedAndDynamicGoesOn), failure, hot: false);
            throw;
        }
    }

    [TestMethod]
    public async Task AnInvalidPressLeavesTheLoopAlone()
    {
        await using Rig rig = await Rig.WithFixed();

        RuntimeIpcResponse response = await rig.Ask(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Fixed", 2000, null));

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(1, rig.LoopsStarted);
        await rig.AssertFixedIsWatched(2000, 2600);
    }

    [TestMethod]
    public async Task ARefusedFixedStartsNoLoop()
    {
        await using Rig rig = new();
        rig.Cpu = 91;

        JsonElement answer = JsonOf(Answered(await rig.PressFixed(2000, 2600)));

        Assert.IsFalse(answer.GetProperty("Succeeded").GetBoolean());
        Assert.AreEqual("Refused", answer.GetProperty("Outcome").GetString());
        await rig.AssertNothingIsOn();
        Assert.AreEqual(0, rig.LoopsStarted);
        rig.Cpu = 50;
        AssertApplied(await rig.PressFixed(2000, 2600));
        await rig.AssertFixedIsWatched(2000, 2600);
    }

    /// <summary>
    /// Fixed is still on then, both when Firmware throws before it writes and when the laptop does
    /// not take what it writes. So somebody has to go on looking.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "it throws before it writes")]
    [DataRow(true, DisplayName = "both fans stay in Manual")]
    public async Task AFirmwareThatFailsLeavesFixedWithALoop(bool writes)
    {
        await using Rig rig = await Rig.WithFixed();
        if (writes)
        {
            int before = rig.Transport.WriteCount;
            rig.Transport.FailWriteNumbers.UnionWith([before + 1, before + 2]);
        }
        else
        {
            rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);
        }

        RuntimeIpcResponse response = await rig.PressFirmware();

        Assert.IsFalse(
            response.Succeeded && JsonOf(response.Data!).GetProperty("Succeeded").GetBoolean());
        rig.Transport.FailWriteNumbers.Clear();
        rig.Transport.FailCallNumbers.Clear();
        await rig.AssertFixedIsWatched(2000, 2600);
        await rig.AssertTheLoopProtects();
        Assert.AreEqual(1, rig.MostLoops);
    }

    // --- A press while a cycle runs ------------------------------------------------------------

    /// <summary>
    /// The laptop has been asleep, and the second missing reading in a row ends Fixed without a
    /// lock. In the middle of that reading somebody presses.
    /// </summary>
    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("Firmware")]
    [DataRow("Dynamic")]
    [DataRow("Stop")]
    public async Task APressDuringTheCycleThatEndsFixedAfterAPauseWorks(string press)
    {
        await using Rig rig = await Rig.WithFixed();

        // The limits of the graphics card are confirmed by then, so no look at them comes between.
        await rig.Cycle(12);
        rig.Time.Pause(TimeSpan.FromMinutes(2));
        rig.Cpu = null;
        await rig.Cycle();
        Assert.IsTrue((await rig.Protection()).IsWatching, "The next reading decides.");

        RuntimeIpcResponse response = await rig.PressDuringACycle(press, then: () => rig.Cpu = 50);

        Assert.IsTrue(response.Succeeded, response.Error);
        Assert.AreEqual(
            1,
            rig.Runtime.GetStatus().RecentEvents.OfType<SessionStoppedEvent>().Count(item =>
                item.Message.StartsWith(
                    "BladeControl was interrupted for 2 min. Fixed ended",
                    StringComparison.Ordinal)),
            "The cycle was not cut, and it ended Fixed.");
        Assert.AreEqual(1, rig.MostLoops);
        switch (press)
        {
            case "Fixed":
                AssertApplied(response);
                await rig.AssertFixedIsWatched(2000, 2600);
                await rig.AssertTheLoopProtects();
                break;
            case "Dynamic":
                Assert.AreEqual("Running", (await rig.Status()).State);
                Assert.AreEqual(1, rig.Loops);
                break;
            default:
                await rig.AssertNothingIsOn();
                break;
        }
    }

    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task APressDuringTheCycleThatEndsFixedForHeatIsRefused(string press)
    {
        await using Rig rig = await Rig.WithFixed();
        for (int time = 0; time < 2; time++)
        {
            rig.Cpu = 91;
            await rig.Cycle(12);
            rig.Cpu = 50;
            await rig.Cycle(80);
        }

        // The eleventh hot reading is the first one five seconds after the first.
        rig.Cpu = 91;
        await rig.Cycle(10);
        Assert.IsTrue((await rig.Protection()).IsWatching);

        RuntimeIpcResponse response = await rig.PressDuringACycle(press, then: () => { });

        if (press == "Fixed")
        {
            JsonElement answer = JsonOf(Answered(response));
            Assert.AreEqual("Refused", answer.GetProperty("Outcome").GetString());
        }
        else
        {
            Assert.IsFalse(response.Succeeded);
        }

        await rig.AssertNothingIsOn();
        FixedProtection protection = await rig.Protection();
        Assert.AreEqual("Heat", protection.EndedBecause);
        Assert.IsNotNull(protection.EndedAt);

        rig.Cpu = 50;
        _ = Answered(await rig.PressDynamic());
        Assert.AreEqual("Running", (await rig.Status()).State);
        Assert.AreEqual(1, rig.Loops);
        Assert.IsNull((await rig.Protection()).EndedBecause);
        Assert.AreEqual(1, rig.MostLoops);
    }

    /// <summary>
    /// The cycle ends Fixed by an emergency, or because it finds that other software has the fans.
    /// Whatever is pressed meanwhile gets its turn after that, starts nothing and opens nothing.
    /// </summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", "Fixed")]
    [DataRow("EmergencyHandoff", "Firmware")]
    [DataRow("EmergencyHandoff", "Dynamic")]
    [DataRow("EmergencyHandoff", "Stop")]
    [DataRow("Faulted", "Fixed")]
    [DataRow("Faulted", "Firmware")]
    [DataRow("Faulted", "Dynamic")]
    [DataRow("Faulted", "Stop")]
    public async Task APressDuringTheCycleThatEndsFixedInTroubleStartsNothing(
        string state,
        string press)
    {
        await using Rig rig = await Rig.WithFixed();
        if (state == "Faulted")
        {
            // The reads before the fans are raised find it.
            rig.Transport.Zone1FanMode = RazerFanMode.Auto;
            rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        }

        // The second reading without a value is an emergency.
        rig.Cpu = state == "Faulted" ? 91 : null;
        if (state != "Faulted")
        {
            await rig.Cycle();
        }

        int writes = rig.Transport.WriteCount;

        // All is well again by the time the press gets its turn, so no reading refuses it.
        RuntimeIpcResponse response = await rig.PressDuringACycle(press, then: () => rig.Cpu = 50);

        const string FansAreTaken = "External ownership change detected: ";
        Assert.AreEqual(press == "Stop", response.Succeeded, response.Error);
        if (state == "Faulted" && press is ("Fixed" or "Firmware"))
        {
            StringAssert.StartsWith(response.Error, FansAreTaken);
        }
        else if (press != "Stop")
        {
            StringAssert.EndsWith(response.Error, $"while runtime state is {state}.");
        }

        await rig.AssertNoLoopIsLeft();
        Assert.AreEqual(1, rig.LoopsStarted);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(state, status.State);
        Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
        Assert.IsFalse(status.StopWouldHandOver);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        if (state == "Faulted")
        {
            Assert.AreEqual(writes, rig.Transport.WriteCount, "The fans are not ours any more.");
            StringAssert.StartsWith(status.LastFailureReason, FansAreTaken);
        }
    }

    /// <summary>
    /// A mode change can end Fixed between two cycles. Its loop only notices with the next one, and
    /// must not stand in the way until then.
    /// </summary>
    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task ALoopThatHasNotNoticedTheEndOfFixedIsNotInTheWay(string press)
    {
        await using Rig rig = await Rig.WithFixed();
        await rig.EndFixedBetweenTwoCycles();
        Assert.AreEqual(1, rig.Loops);

        _ = Answered(await rig.Press(press));

        Assert.AreEqual(1, rig.Loops);
        Assert.AreEqual(1, rig.MostLoops);
        Assert.AreEqual(2, rig.LoopsStarted);
        if (press == "Fixed")
        {
            await rig.AssertFixedIsWatched(2000, 2600);
            await rig.AssertTheLoopProtects();
        }
        else
        {
            Assert.AreEqual("Running", (await rig.Status()).State);
        }
    }

    // --- A loop that finds nothing to do -------------------------------------------------------

    /// <summary>
    /// Fixed ends before its loop got going, and the laptop has not confirmed that it has the
    /// fans. Whoever then waits for that loop has to reach the runtime all the same.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "Stop")]
    [DataRow(true, DisplayName = "the end of the service")]
    public async Task ALoopWithNothingToDoDoesNotStopAStop(bool serviceEnds)
    {
        await using Rig rig = new();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.HoldTheNextLoop = hold.Task;
        AssertApplied(await rig.PressFixed(2000, 2600));
        Assert.AreEqual(1, rig.LoopsStarted);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 1);
        Assert.IsFalse((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
        Assert.AreEqual("Faulted", (await rig.Status()).State);

        if (serviceEnds)
        {
            Task end = rig.Dispatcher.DisposeAsync().AsTask();
            hold.SetResult();
            await end;
        }
        else
        {
            Task<RuntimeIpcResponse> stop = rig.PressStop();
            hold.SetResult();
            Assert.IsTrue(((StopThermalControlResultDto)Answered(await stop)).Succeeded);
        }

        await rig.AssertNothingIsOn();
    }

    [TestMethod]
    public async Task ALoopWithNothingToDoDoesNotStopANewFixed()
    {
        await using Rig rig = new();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.HoldTheNextLoop = hold.Task;
        AssertApplied(await rig.PressFixed(2000, 2600));
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        Task<RuntimeIpcResponse> press = rig.PressFixed(2500, 3100);
        hold.SetResult();

        AssertApplied(await press);
        await rig.AssertFixedIsWatched(2500, 3100);
        Assert.AreEqual(1, rig.MostLoops);
    }

    // --- The end of the service, and BladeControl's own waiting --------------------------------

    [TestMethod]
    public async Task TheEndOfTheServiceEndsTheLoopAndGivesTheFansBack()
    {
        await using Rig rig = await Rig.WithFixed();
        rig.ServiceStops.Cancel();

        await rig.Dispatcher.DisposeAsync();

        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
    }

    /// <summary>
    /// A new speed can take some seconds, and no cycle runs meanwhile. That is no pause of the
    /// laptop: nothing ends and nothing is locked, and the next reading protects as before.
    /// </summary>
    [TestMethod]
    public async Task ANewSpeedThatTakesFiveSecondsEndsNothing()
    {
        await using Rig rig = await Rig.WithFixed();
        rig.Transport.AfterRequest = packet =>
        {
            rig.Transport.AfterRequest = null;
            rig.Time.Advance(TimeSpan.FromSeconds(5));
        };

        AssertApplied(await rig.PressFixed(2500, 3100));

        await rig.Cycle(20);
        await rig.AssertFixedIsWatched(2500, 3100);
        Assert.IsNull((await rig.Status()).LastFailureReason);
        await rig.AssertTheLoopProtects();
    }

    // --- What the app is told ------------------------------------------------------------------

    /// <summary>The field is in every status, also before Fixed was ever chosen.</summary>
    [TestMethod]
    public async Task EveryStatusSaysWhatIsDoneForFixed()
    {
        await using Rig rig = new();
        var off = new FixedProtection(false);
        Assert.AreEqual(off, (await rig.Status()).FixedProtection);
        Assert.AreEqual(
            off,
            ((RuntimeStatusDto)Answered(await rig.PressDynamic())).FixedProtection);
        Assert.AreEqual(
            off,
            ((StopThermalControlResultDto)Answered(await rig.PressStop()))
                .FinalStatus.FixedProtection);

        AssertApplied(await rig.PressFixed(2000, 2600));
        await rig.Ready();
        rig.Gpu = 88;
        await rig.Cycle();

        var raised = new FixedProtection(true, 2000, 2600, 5000, "GPU");
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(raised, status.FixedProtection);
        Assert.AreEqual("Stopped", status.State);
        Assert.AreEqual("Fan/Fixed", status.CurrentProfile);
        Assert.AreEqual(2600, status.CurrentEffectiveFanTargetRpm);
        Assert.IsNotNull(status.GpuLimits);
        Assert.IsNotNull(status.PerformanceChange);
        Assert.AreEqual(
            raised,
            ((RuntimeEventBatchDto)Answered(await rig.Ask(
                RuntimeIpcOperation.GetRuntimeEvents,
                new GetRuntimeEventsRequest(0)))).Status.FixedProtection);
    }

    [TestMethod]
    public async Task TheFieldTravelsUnderItsNames()
    {
        await using Rig rig = await Rig.WithFixed();
        rig.Cpu = 91;
        await rig.Cycle();

        string sent = RuntimeIpcDispatcher.SerializeResponse(
            await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));

        using JsonDocument document = JsonDocument.Parse(sent);
        Assert.AreEqual(
            "{\"IsWatching\":true,\"ChosenFan1Rpm\":2000,\"ChosenFan2Rpm\":2600," +
            "\"RaisedToRpm\":5000,\"RaisedBecause\":\"CPU\",\"EndedAt\":null," +
            "\"EndedBecause\":null}",
            document.RootElement.GetProperty("Data").GetProperty("FixedProtection").GetRawText());
    }

    // --- Helpers -------------------------------------------------------------------------------

    internal static object Answered(RuntimeIpcResponse response)
    {
        Assert.IsTrue(response.Succeeded, response.Error);
        return response.Data!;
    }

    internal static JsonElement JsonOf(object data) => JsonSerializer.SerializeToElement(data);

    internal static void AssertApplied(RuntimeIpcResponse response)
    {
        JsonElement answer = JsonOf(Answered(response));
        Assert.IsTrue(
            answer.GetProperty("Succeeded").GetBoolean(),
            answer.GetProperty("Message").GetString());
    }

    /// <summary>The laptop in Balanced behind the service, with the loop on a lead.</summary>
    internal sealed class Rig : IAsyncDisposable
    {
        private readonly ClockCause _record = new();
        private readonly StepClock _clock;
        private int _loops;
        private int _mostLoops;
        private int _loopsStarted;
        private object? _lastPress;
        private int _look;
        private int _fan1AtLook;
        private int _fan2AtLook;
        private int _stepsTakenBack;

        internal Rig()
        {
            _clock = new StepClock(Time, _record);
            Telemetry = new FakeRuntimeTelemetry(Time)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = FakeRuntimeTelemetry.BalancedGpuLimits,
                BeforeRead = _ =>
                {
                    Telemetry!.MissingCpu = Cpu is null;
                    Telemetry.FixedCpuTemperature = Cpu;
                    Telemetry.FixedGpuTemperature = Gpu;
                    _ = _record.Add(
                        Happening.Read,
                        Telemetry.MissingCpu ? -1 : Telemetry.FixedCpuTemperature ?? -1);
                }
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                _clock,
                emergencyLock: new SavedLock(SavedLocks));
            Dispatcher = new RuntimeIpcDispatcher(Runtime) { StartLoopTask = StartLoop };
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal VirtualRuntimeClock Time { get; } = new();

        internal StatefulPerformanceTransport Transport { get; } = new(
            RazerPerformanceMode.Balanced,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal RuntimeIpcDispatcher Dispatcher { get; }

        /// <summary>The service hands this one to every press.</summary>
        internal CancellationTokenSource ServiceStops { get; } = new();

        /// <summary>The emergencies that were saved for the next start of the service.</summary>
        internal List<string> SavedLocks { get; } = [];

        /// <summary>What the CPU sensor says from the next reading on. Null for nothing.</summary>
        internal double? Cpu { get; set; } = 50;

        internal double Gpu { get; set; } = 45;

        /// <summary>The next loop begins only once this is done.</summary>
        internal Task? HoldTheNextLoop { get; set; }

        /// <summary>How many loops there are now, from their start to their end.</summary>
        internal int Loops => Volatile.Read(ref _loops);

        internal int MostLoops => Volatile.Read(ref _mostLoops);

        internal int LoopsStarted => Volatile.Read(ref _loopsStarted);

        internal static async Task<Rig> WithFixed()
        {
            Rig rig = new();
            AssertApplied(await rig.PressFixed(2000, 2600));
            Assert.AreEqual(1, rig.Loops, "Fixed has a loop.");
            await rig.Ready();
            return rig;
        }

        internal Task<RuntimeIpcResponse> PressFixed(int fan1, int fan2) => Ask(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Fixed", fan1, fan2));

        internal Task<RuntimeIpcResponse> PressFirmware() => Ask(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Auto", null, null));

        internal Task<RuntimeIpcResponse> PressDynamic() => Ask(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"));

        internal Task<RuntimeIpcResponse> PressStop() =>
            Ask(RuntimeIpcOperation.StopThermalControl);

        internal Task<RuntimeIpcResponse> Press(string what) => what switch
        {
            "Fixed" => PressFixed(2000, 2600),
            "Firmware" => PressFirmware(),
            "Dynamic" => PressDynamic(),
            _ => PressStop()
        };

        internal Task<RuntimeIpcResponse> Ask(
            RuntimeIpcOperation operation,
            object? payload = null)
        {
            if (operation is RuntimeIpcOperation.ApplyFanProfile or
                RuntimeIpcOperation.StartThermalControl or
                RuntimeIpcOperation.StopThermalControl or
                RuntimeIpcOperation.ApplyPerformanceProfile)
            {
                _lastPress = payload ?? operation;
                _ = _record.Add(Happening.Press);
            }

            return Dispatcher.DispatchAsync(
                new RuntimeIpcRequest(
                    RuntimeIpcDispatcher.ProtocolVersion,
                    Guid.NewGuid(),
                    operation,
                    payload is null ? null : JsonSerializer.SerializeToElement(payload)),
                ServiceStops.Token).AsTask();
        }

        internal async Task<RuntimeStatusDto> Status() =>
            (RuntimeStatusDto)Answered(await Ask(RuntimeIpcOperation.GetRuntimeStatus));

        internal async Task<FixedProtection> Protection()
        {
            FixedProtection? protection = (await Status()).FixedProtection;
            Assert.IsNotNull(protection);
            return protection;
        }

        /// <summary>The first cycle comes at once. After it the loop waits.</summary>
        internal Task Ready() => Until(() => _clock.IsWaiting || Loops == 0);

        /// <summary>Lets the loop run so many cycles, or fewer if it ends.</summary>
        internal async Task Cycle(int count = 1)
        {
            await Ready();
            Assert.AreEqual(1, Loops, "There is a loop to run.");
            int waits = _clock.Waits;
            _ = _record.Add(Happening.Count, waits);
            _clock.Step(count);
            await Until(() => _clock.Waits >= waits + count || Loops == 0);
            _stepsTakenBack = _clock.TakeBackSteps();
        }

        /// <summary>Presses while a cycle reads the sensors, and lets that cycle end afterwards.</summary>
        /// <param name="then">What has changed by the time the press gets its turn.</param>
        internal async Task<RuntimeIpcResponse> PressDuringACycle(string press, Action then)
        {
            await Ready();
            using var reads = new ManualResetEventSlim();
            using var goOn = new ManualResetEventSlim();
            Telemetry.DuringRead = _ =>
            {
                Telemetry.DuringRead = null;
                reads.Set();
                Assert.IsTrue(goOn.Wait(TimeSpan.FromSeconds(30)));
            };
            _clock.Step(1);
            Assert.IsTrue(reads.Wait(TimeSpan.FromSeconds(30)), "The cycle reads.");

            // Dynamic waits for its turn on the thread that asks.
            Task<RuntimeIpcResponse> pressed = Task.Run(() => Press(press));
            await Task.Delay(50);
            Assert.IsFalse(pressed.IsCompleted, "It waits for the cycle.");
            then();
            goOn.Set();
            return await pressed;
        }

        /// <summary>
        /// Presses while BladeControl tries by itself to hand the fans over, and lets that try end
        /// afterwards.
        /// </summary>
        /// <param name="then">What has changed by the time the try goes on.</param>
        internal async Task<RuntimeIpcResponse> PressDuringATry(string press, Action then)
        {
            await Ready();
            using var tries = new ManualResetEventSlim();
            using var goOn = new ManualResetEventSlim();
            Action<RazerPacket>? asBefore = Transport.AfterRequest;
            Transport.AfterRequest = packet =>
            {
                Transport.AfterRequest = asBefore;
                asBefore?.Invoke(packet);
                tries.Set();
                Assert.IsTrue(goOn.Wait(TimeSpan.FromSeconds(30)));
            };
            _clock.Step(1);
            Assert.IsTrue(tries.Wait(TimeSpan.FromSeconds(30)), "BladeControl tries.");

            Task<RuntimeIpcResponse> pressed = Task.Run(() => Press(press));
            if (press == "Stop")
            {
                await Task.Delay(50);
                Assert.IsFalse(pressed.IsCompleted, "It waits for the try.");
            }
            else
            {
                // In a fault the others are refused at once.
                _ = await pressed.WaitAsync(TimeSpan.FromSeconds(30));
            }

            then();
            goOn.Set();
            return await pressed.WaitAsync(TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// A mode change shortly after a pause whose look at the sensors fails: Fixed ends without a
        /// lock, outside the loop.
        /// </summary>
        internal async Task EndFixedBetweenTwoCycles()
        {
            Time.Pause(TimeSpan.FromMinutes(2));
            await Cycle(2);
            Telemetry.DuringRead = _ =>
            {
                Telemetry.DuringRead = null;
                throw new IOException("injected sensor failure");
            };
            _ = Answered(await Ask(
                RuntimeIpcOperation.ApplyPerformanceProfile,
                new ApplyPerformanceProfileRequest("Silent", null, null)));
            Assert.AreEqual("Pause", (await Protection()).EndedBecause);
        }

        internal async Task AssertFixedIsWatched(int fan1, int fan2)
        {
            Assert.AreEqual(1, Loops, "One loop.");
            Assert.AreEqual(new FixedProtection(true, fan1, fan2), await Protection());
            AssertFansAre(fan1, fan2);
        }

        /// <summary>Fixed is on, and the next hot reading brings both fans to full speed.</summary>
        internal async Task AssertTheLoopProtects([CallerMemberName] string test = "")
        {
            _ = _record.Add(Happening.Heat);
            Cpu = 91;
            await Cycle();
            Look();
            try
            {
                AssertFansAre(5000, 5000);
                Assert.AreEqual(5000, (await Protection()).RaisedToRpm);
            }
            catch (AssertFailedException failure)
            {
                await Report(test, failure, hot: true);
                throw;
            }

            int press = _record.Last(Happening.Press, _look);
            (int read, int begun) = _record.LastCount(_look);
            ClockCause.KeepPassed(
                $"PASSED | clock={ClockCause.Clock} | test={test} | " +
                $"short={_record.HasShortWait(press, _look)} | gap={begun > read} | " +
                $"read={_record.HasRead(_record.Last(Happening.Heat, _look), _look, true, true)}");
        }

        /// <summary>
        /// The moment at which a test looks at the fans. The place in the record comes first: a cycle
        /// that ended before it has written its speeds by the time they are read here.
        /// </summary>
        internal void Look()
        {
            _look = _record.Add(Happening.Look);
            _fan1AtLook = Transport.Fan1Rpm;
            _fan2AtLook = Transport.Fan2Rpm;
        }

        /// <summary>One line about a look that failed, and about one more cycle after it.</summary>
        internal async Task Report(string test, AssertFailedException failure, bool hot)
        {
            int look = _look;
            string settled = "unknown";
            string later = "unknown";
            string verdictLater = "UNKNOWN";
            int press = _record.Last(Happening.Press, look);
            int from = _record.Last(hot ? Happening.Heat : Happening.Count, look);
            try
            {
                // What was under way at the look comes to its end first.
                await Until(() => Loops == 0 || IsAtRest());
                settled = $"{Transport.Fan1Rpm}/{Transport.Fan2Rpm}, " +
                    $"cycle read and ended={_record.HasRead(from, _record.Used, hot, ended: true)}";

                int steps = 0;
                bool whole = false;
                while (!whole && steps < 5 && Loops == 1)
                {
                    int before = _record.Used;
                    int ended = _record.CountOf(Happening.StepEndedWait);
                    _clock.Step(1);
                    steps++;
                    await Until(() => Loops == 0 ||
                        (_record.CountOf(Happening.StepEndedWait) > ended && IsAtRest()));
                    whole = _record.HasRead(before, _record.Used, hot, ended: true);
                }

                bool raised = Transport.Fan1Rpm == 5000 && Transport.Fan2Rpm == 5000;
                later = $"{Transport.Fan1Rpm}/{Transport.Fan2Rpm} after {steps} step(s), " +
                    $"cycle read and ended={whole}, loops={Loops}";
                verdictLater = !whole ? "NO-CYCLE" : !hot ? "RAN" : raised ? "RAISED" : "FAULT";
            }
            catch (Exception error)
            {
                later = $"{later}, {error.GetType().Name}: {error.Message}";
            }

            bool wasRead = _record.HasRead(from, look, hot, ended: false);
            bool wasEnded = _record.HasRead(from, look, hot, ended: true);
            bool wasRaised = _fan1AtLook == 5000 && _fan2AtLook == 5000;
            string verdict = !wasRead ? "NOT-READ"
                : !wasEnded ? "READ-NOT-ENDED"
                : !hot ? "READ-AND-ENDED"
                : wasRaised ? "FANS-RAISED"
                : "FAULT";
            (int read, int begun) = _record.LastCount(look);
            string line = string.Create(CultureInfo.InvariantCulture,
                $"FAILED | clock={ClockCause.Clock} | test={test} | verdict={verdict} | " +
                $"later={verdictLater} | gap={begun > read} | " +
                $"short={_record.HasShortWait(press, look)} | " +
                $"read={wasRead} | ended={wasEnded} | " +
                $"fans at the look={_fan1AtLook}/{_fan2AtLook} | " +
                $"waits since the press={_record.DescribeWaits(press, look)} | " +
                $"count read={read} with {begun} begun | steps not used={_stepsTakenBack} | " +
                $"at rest={settled} | one more cycle={later} | press={_lastPress} | " +
                $"message={failure.Message} | all={_record.DescribeAll(press, look + 1)}");
            ClockCause.Write(line.ReplaceLineEndings(" "));
        }

        private bool IsAtRest() => _record.OpenWaits() == 1 && _clock.IsWaiting;

        internal Task AssertNoLoopIsLeft() => Until(() => Loops == 0);

        internal async Task AssertNothingIsOn()
        {
            await AssertNoLoopIsLeft();
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            RuntimeStatusDto status = await Status();
            Assert.AreEqual("Stopped", status.State);
            Assert.AreEqual(false, status.FixedProtection?.IsWatching);
            Assert.IsNull(status.EmergencyStatus);
        }

        public async ValueTask DisposeAsync()
        {
            await Dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
            ServiceStops.Dispose();
        }

        private void AssertFansAre(int fan1, int fan2)
        {
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone2FanMode);
            Assert.AreEqual(fan1, Transport.Fan1Rpm);
            Assert.AreEqual(fan2, Transport.Fan2Rpm);
        }

        private Task StartLoop(Func<Task> work)
        {
            int number = Interlocked.Increment(ref _loopsStarted);
            int now = Interlocked.Increment(ref _loops);
            if (now > MostLoops)
            {
                Volatile.Write(ref _mostLoops, now);
            }

            Task? hold = HoldTheNextLoop;
            HoldTheNextLoop = null;
            return Task.Run(async () =>
            {
                ClockCause.IsLoop(number);
                _ = _record.Add(Happening.LoopBegan);
                try
                {
                    if (hold is not null)
                    {
                        await hold;
                    }

                    await work();
                }
                finally
                {
                    _ = _record.Add(Happening.LoopEnded);
                    _ = Interlocked.Decrement(ref _loops);
                }
            });
        }

        private static async Task Until(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), "Waited too long for the loop.");
                await Task.Yield();
            }
        }
    }

    private sealed class SavedLock(List<string> saved) : IEmergencyLock
    {
        public string? Read() => null;

        public void Save(string reason) => saved.Add(reason);
    }

    /// <summary>
    /// The virtual clock, on which a loop waits for its next cycle until the test lets it go on.
    /// </summary>
    internal sealed class StepClock(VirtualRuntimeClock time, ClockCause record) : IRuntimeClock
    {
        private readonly SemaphoreSlim _steps = new(0);
        private int _waiting;
        private int _waits;

        public DateTimeOffset UtcNow => time.UtcNow;

        public TimeSpan MonotonicNow => time.MonotonicNow;

        internal bool IsWaiting => Volatile.Read(ref _waiting) > 0;

        /// <summary>How often a loop has waited so far.</summary>
        internal int Waits => Volatile.Read(ref _waits);

        internal void Step(int count) => _steps.Release(count);

        /// <summary>For a loop that ended before it had used them up.</summary>
        internal int TakeBackSteps()
        {
            int count = 0;
            while (_steps.Wait(0))
            {
                count++;
            }

            return count;
        }

        public async ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            double length = delay.TotalMilliseconds;
            _ = record.Add(Happening.Wait, length);
#if REPAIRED_CLOCK
            if (delay == FanSpeedReader.BetweenTries)
            {
                await time.DelayAsync(delay, cancellationToken);
                _ = record.Add(Happening.WaitEndedAlone, length);
                return;
            }

            // In this order: whoever sees that the loop waits also finds this wait counted.
            Interlocked.Increment(ref _waits);
            Interlocked.Increment(ref _waiting);
#else
            Interlocked.Increment(ref _waiting);
            Interlocked.Increment(ref _waits);
#endif
            try
            {
                await _steps.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _ = record.Add(Happening.WaitCancelled, length);
                throw;
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }

            _ = record.Add(Happening.StepEndedWait, length);

            // A wait is over once its time has passed, also when the laptop slept meanwhile.
            await time.DelayAsync(delay, CancellationToken.None);
        }

        public IDisposable StartBeat(TimeSpan interval, Action beat) =>
            time.StartBeat(interval, beat);
    }
}
