using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The laptop sometimes gives an empty answer: the question comes back as a success, without
/// values. It reads as Balanced and Auto, or as 0 RPM. One of them ends neither Dynamic nor Fixed,
/// because BladeControl asks once more. What the laptop then says again is believed.
/// </summary>
/// <remarks>These drive the production Razer client over a simulated HID device.</remarks>
public abstract class AskOnceMoreCases
{
    private const string Balanced = "Balanced";
    private const string Silent = "Silent";

    private protected abstract SessionKind Kind { get; }

    // --- One empty answer ----------------------------------------------------------------------

    /// <summary>The check is two calls, and two more when it asks again.</summary>
    [DataTestMethod]
    [DataRow(Balanced, new[] { 1 }, DisplayName = "Balanced, first half")]
    [DataRow(Balanced, new[] { 2 }, DisplayName = "Balanced, second half")]
    [DataRow(Balanced, new[] { 1, 2 }, DisplayName = "Balanced, both halves")]
    [DataRow(Silent, new[] { 1 }, DisplayName = "Silent, first half")]
    [DataRow(Silent, new[] { 2 }, DisplayName = "Silent, second half")]
    [DataRow(Silent, new[] { 1, 2 }, DisplayName = "Silent, both halves")]
    public async Task OneEmptyAnswerInTheRegularCheckChangesNothing(string mode, int[] emptyCalls)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, mode);
        int calls = rig.Transport.Requests.Count;
        int writes = rig.Transport.WriteCount;
        rig.AnswerEmpty(emptyCalls);

        await rig.RunFor(1);

        rig.AssertGoesOn();
        Assert.AreEqual(calls + 4, rig.Transport.Requests.Count, "Asked once more, at once.");
        Assert.AreEqual(writes, rig.Transport.WriteCount, "No order was sent.");
        RazerWatchdogCheckEvent check = rig.Events.OfType<RazerWatchdogCheckEvent>().Last();
        Assert.IsTrue(check.State.IsOwnedManual);
        StringAssert.Contains(check.Message, "asked again after: Zone 1 ");
        await rig.RunFor(20);
        rig.AssertGoesOn();
        Assert.AreEqual(writes, rig.Transport.WriteCount);
    }

    /// <summary>
    /// Calls 1 and 2 read the modes, 3 and 4 write, 5 and 6 read the speeds, 7 and 8 the modes.
    /// </summary>
    [DataTestMethod]
    [DataRow(Balanced, new[] { 1 }, DisplayName = "Balanced, before, first half")]
    [DataRow(Balanced, new[] { 2 }, DisplayName = "Balanced, before, second half")]
    [DataRow(Balanced, new[] { 1, 2 }, DisplayName = "Balanced, before, both halves")]
    [DataRow(Balanced, new[] { 5 }, DisplayName = "Balanced, 0 RPM for fan 1")]
    [DataRow(Balanced, new[] { 6 }, DisplayName = "Balanced, 0 RPM for fan 2")]
    [DataRow(Balanced, new[] { 7 }, DisplayName = "Balanced, after, first half")]
    [DataRow(Balanced, new[] { 8 }, DisplayName = "Balanced, after, second half")]
    [DataRow(Balanced, new[] { 7, 8 }, DisplayName = "Balanced, after, both halves")]
    [DataRow(Silent, new[] { 1 }, DisplayName = "Silent, before, first half")]
    [DataRow(Silent, new[] { 2 }, DisplayName = "Silent, before, second half")]
    [DataRow(Silent, new[] { 1, 2 }, DisplayName = "Silent, before, both halves")]
    [DataRow(Silent, new[] { 5 }, DisplayName = "Silent, 0 RPM for fan 1")]
    [DataRow(Silent, new[] { 6 }, DisplayName = "Silent, 0 RPM for fan 2")]
    [DataRow(Silent, new[] { 7 }, DisplayName = "Silent, after, first half")]
    [DataRow(Silent, new[] { 8 }, DisplayName = "Silent, after, second half")]
    [DataRow(Silent, new[] { 7, 8 }, DisplayName = "Silent, after, both halves")]
    public async Task OneEmptyAnswerAroundAFanWriteChangesNothing(string mode, int[] emptyCalls)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, mode);
        int calls = rig.Transport.Requests.Count;
        int writes = rig.Transport.WriteCount;
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AnswerEmpty(emptyCalls);

        await rig.RunFor(0.5);

        rig.AssertGoesOn();
        Assert.AreEqual(calls + 10, rig.Transport.Requests.Count, "Asked once more, at once.");
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount, "Each order was sent once.");
        CollectionAssert.AreEqual(
            new[] { RazerZone.Zone1, RazerZone.Zone2 },
            rig.Transport.WriteRequests
                .Skip(writes)
                .Where(packet => packet.CommandId == RazerCommands.SetFanRpmCommandId)
                .Select(packet => (RazerZone)packet.Arguments[1])
                .ToArray());
        rig.Cpu = 50;
        await rig.RunFor(20);
        rig.AssertGoesOn();
    }

    // --- The second answer says the same, or there is none ---------------------------------------

    /// <summary>Something else really has the fans: a fault, no lock, and nothing is written.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "found by the regular check")]
    [DataRow(true, DisplayName = "found by a fan write")]
    public async Task FansThatAreReallyTakenEndItAsBefore(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, byFanWrite ? 2 : 4.5, Balanced);
        int writes = rig.Transport.WriteCount;
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;

        await rig.RunFor(1);

        rig.AssertTakenByOtherSoftware(writes);
    }

    [TestMethod]
    public async Task TwoEmptyAnswersInARowEndItAsOneDidBefore()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        int writes = rig.Transport.WriteCount;
        rig.AnswerEmpty(1, 2, 3, 4);

        await rig.RunFor(1);

        rig.AssertTakenByOtherSoftware(writes);
    }

    [TestMethod]
    public async Task HalvesThatReallyDifferLockAsBefore()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        string found = new RuntimeRazerModeState(
            RazerPerformanceMode.Balanced,
            RazerFanMode.Manual,
            RazerPerformanceMode.Balanced,
            RazerFanMode.Auto,
            []).ToString();

        await rig.RunFor(1);

        rig.AssertLocked($"Razer watchdog found mismatched or unsafe state: {found}.");
    }

    /// <summary>From call 5 on, the reads after the write say that it did not last.</summary>
    [DataTestMethod]
    [DataRow("one fan in Auto")]
    [DataRow("both fans in Auto")]
    [DataRow("other speeds")]
    public async Task AFanWriteThatReallyFailsLocksAsBefore(string trouble)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        int writes = rig.Transport.WriteCount;
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AtCall(5, () =>
        {
            if (trouble == "other speeds")
            {
                rig.Transport.Fan1Rpm = 2500;
                return;
            }

            rig.Transport.Zone2FanMode = RazerFanMode.Auto;
            if (trouble == "both fans in Auto")
            {
                rig.Transport.Zone1FanMode = RazerFanMode.Auto;
            }
        });

        await rig.RunFor(0.5);

        rig.AssertLocked("");
        Assert.AreEqual(
            2,
            rig.Transport.WriteRequests
                .Skip(writes)
                .Count(packet => packet.CommandId == RazerCommands.SetFanRpmCommandId),
            "Each order was sent once.");
    }

    [TestMethod]
    public async Task ASecondQuestionThatFailsIsAFailedRead()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.AnswerEmpty(1);
        rig.AtCall(3, rig.FailThisCall);

        await rig.RunFor(1);

        rig.AssertLocked("Razer watchdog read failed");
    }

    /// <summary>
    /// The laptop has taken nothing, so an order has to give it the fans, also when both halves
    /// were empty and read as Auto. In Silent the first answer looks like a change from outside,
    /// and that locks nothing.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, Silent, new[] { 1 }, DisplayName = "check, Silent, first half")]
    [DataRow(false, Silent, new[] { 2 }, DisplayName = "check, Silent, second half")]
    [DataRow(false, Silent, new[] { 1, 2 }, DisplayName = "check, Silent, both halves")]
    [DataRow(false, Balanced, new[] { 1, 2 }, DisplayName = "check, Balanced, both halves")]
    [DataRow(true, Silent, new[] { 1 }, DisplayName = "write, Silent, first half")]
    [DataRow(true, Silent, new[] { 2 }, DisplayName = "write, Silent, second half")]
    [DataRow(true, Silent, new[] { 1, 2 }, DisplayName = "write, Silent, both halves")]
    [DataRow(true, Balanced, new[] { 1, 2 }, DisplayName = "write, Balanced, both halves")]
    public async Task AnEmptyAnswerAndThenNoneGivesTheFansBack(
        bool beforeFanWrite,
        string mode,
        int[] emptyCalls)
    {
        await using Rig rig = await Rig.RunningFor(Kind, beforeFanWrite ? 2 : 4.5, mode);
        int writes = rig.Transport.WriteCount;
        rig.Cpu = beforeFanWrite ? Kind.CpuForAFanWrite : 50;
        rig.AnswerEmpty(emptyCalls);
        rig.AtCall(3, rig.FailThisCall);

        await rig.RunFor(1);

        rig.AssertGivenBackByAnOrder(writes);
        Assert.AreEqual(0, rig.SpeedWritesSince(writes));
        if (mode == Silent)
        {
            rig.AssertEndedByAChangeFromOutside(beforeFanWrite
                ? "and the second question failed"
                : "The answer before it was: Zone 1 ");
        }
        else
        {
            rig.AssertLocked(beforeFanWrite ? string.Empty : "The answer before it was: Zone 1 ");
        }
    }

    /// <summary>The first answer counts then, so it ends as it did with one question.</summary>
    [DataTestMethod]
    [DataRow(Balanced, 5, 7, DisplayName = "Balanced, 0 RPM")]
    [DataRow(Silent, 5, 7, DisplayName = "Silent, 0 RPM")]
    [DataRow(Balanced, 7, 9, DisplayName = "Balanced, first half")]
    [DataRow(Silent, 7, 9, DisplayName = "Silent, first half")]
    [DataRow(Silent, 8, 9, DisplayName = "Silent, second half")]
    public async Task AnEmptyAnswerAfterAFanWriteAndThenNoneEndsItAsBefore(
        string mode,
        int emptyCall,
        int failingCall)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, mode);
        int writes = rig.Transport.WriteCount;
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AnswerEmpty(emptyCall);
        rig.AtCall(failingCall, rig.FailThisCall);

        await rig.RunFor(0.5);

        rig.AssertGivenBackByAnOrder(writes);
        Assert.AreEqual(2, rig.SpeedWritesSince(writes), "Each order was sent once.");
        if (mode == Silent && emptyCall != 5)
        {
            rig.AssertEndedByAChangeFromOutside("Fan ownership was lost during the target write");
        }
        else
        {
            rig.AssertLocked(string.Empty);
        }
    }

    /// <summary>
    /// Something else really has the fans, or has changed the mode, and then a question fails. The
    /// reason says that it was the second one.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, "fans", DisplayName = "check, fans taken")]
    [DataRow(true, "fans", DisplayName = "write, fans taken")]
    [DataRow(false, "fans and mode", DisplayName = "check, fans taken and mode changed")]
    [DataRow(true, "fans and mode", DisplayName = "write, fans taken and mode changed")]
    [DataRow(true, "mode", DisplayName = "write, mode changed")]
    public async Task AChangeFromOutsideAndThenAFailingQuestion(bool afterFanWrite, string change)
    {
        await using Rig rig = await Rig.RunningFor(Kind, afterFanWrite ? 2 : 4.5, Balanced);
        int writes = rig.Transport.WriteCount;
        int calls = rig.Transport.Requests.Count;
        int changeCall = afterFanWrite ? 7 : 1;
        rig.Cpu = afterFanWrite ? Kind.CpuForAFanWrite : 50;
        rig.Transport.FailCallNumbers.Add(calls + changeCall + 2);
        rig.AtCall(changeCall, () =>
        {
            if (change.Contains("fans", StringComparison.Ordinal))
            {
                rig.Transport.Zone1FanMode = RazerFanMode.Auto;
                rig.Transport.Zone2FanMode = RazerFanMode.Auto;
            }

            if (change.Contains("mode", StringComparison.Ordinal))
            {
                rig.Transport.Zone1Mode = RazerPerformanceMode.Silent;
                rig.Transport.Zone2Mode = RazerPerformanceMode.Silent;
            }
        });

        await rig.RunFor(1);

        string reason = afterFanWrite ? "The second question failed." : "It was the second question.";
        Assert.AreEqual(afterFanWrite ? 2 : 0, rig.SpeedWritesSince(writes));
        if (change == "fans")
        {
            rig.AssertLocked(reason);
            return;
        }

        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.AreEqual("OutsideChange", Kind.EndedBecause(rig.Runtime));
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsFalse(status.StopWouldHandOver);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        StringAssert.Contains(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            reason);
    }

    /// <summary>An answer that is refused is not asked for again. The handover comes next.</summary>
    [TestMethod]
    public async Task ARefusedAnswerInTheRegularCheckStillEndsItAtOnce()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        int calls = rig.Transport.Requests.Count;
        rig.AtCall(1, rig.FailThisCall);

        await rig.RunFor(1);

        rig.AssertLocked("Razer watchdog read failed");
        Assert.AreEqual(
            RazerCommands.GetFanRpmCommandId,
            rig.Transport.Requests[calls + 1].CommandId,
            "The read of the handover, and not a second question.");
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly SessionKind _kind;
        private readonly SavedLock _lock = new();

        private Rig(SessionKind kind, RazerPerformanceMode mode)
        {
            _kind = kind;
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = mode == RazerPerformanceMode.Balanced
                    ? FakeRuntimeTelemetry.BalancedGpuLimits
                    : FakeRuntimeTelemetry.ReferenceGpuLimits,
                FixedGpuTemperature = 45,
                BeforeRead = _ => Telemetry!.FixedCpuTemperature = Cpu
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock,
                emergencyLock: _lock);
            Runtime.EventPublished += Events.Add;
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal List<RuntimeEvent> Events { get; } = [];

        internal double Cpu { get; set; } = 50;

        internal static async Task<Rig> RunningFor(SessionKind kind, double seconds, string mode)
        {
            Rig rig = new(
                kind,
                mode == Balanced ? RazerPerformanceMode.Balanced : RazerPerformanceMode.Silent);
            kind.Start(rig.Runtime);
            await rig.RunFor(seconds);
            Assert.AreEqual(RuntimeState.Running, kind.StateOf(rig.Runtime), rig.Describe());
            return rig;
        }

        /// <summary>Gives empty answers to calls counted from now. The next one is 1.</summary>
        internal void AnswerEmpty(params int[] calls) => Transport.EmptyAnswerCallNumbers.UnionWith(
            calls.Select(call => Transport.Requests.Count + call));

        /// <summary>Acts in one call to the laptop, counted from now. The next one is 1.</summary>
        internal void AtCall(int number, Action action)
        {
            int target = Transport.Requests.Count + number;
            Transport.AfterRequest = _ =>
            {
                if (Transport.Requests.Count == target)
                {
                    action();
                }
            };
        }

        internal void FailThisCall() => Transport.FailCallNumbers.Add(Transport.Requests.Count);

        /// <summary>Runs the control loop across a stretch of virtual time.</summary>
        internal async Task RunFor(double seconds)
        {
            TimeSpan until = Clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (Clock.MonotonicNow < until && _kind.StateOf(Runtime) == RuntimeState.Running)
            {
                Clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }

        internal void AssertGoesOn()
        {
            Assert.AreEqual(RuntimeState.Running, _kind.StateOf(Runtime), Describe());
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone2FanMode);
            Assert.AreEqual(0, _lock.Saved.Count);
            Assert.IsNull(Runtime.GetStatus().EmergencyStatus);
            Assert.IsNull(Runtime.GetStatus().LastFailureReason);
            Assert.IsFalse(Events.Any(item =>
                item is EmergencyHandoffEvent or OwnershipLostEvent or SessionStoppedEvent));
        }

        internal void AssertTakenByOtherSoftware(int writes)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Faulted, status.State, Describe());
            StringAssert.StartsWith(
                status.LastFailureReason,
                "External ownership change detected: ");
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsFalse(status.StopWouldHandOver);
            Assert.AreEqual(1, Events.OfType<OwnershipLostEvent>().Count());
            Assert.AreEqual(0, Events.OfType<EmergencyHandoffEvent>().Count());
            Assert.AreEqual(0, _lock.Saved.Count);
            Assert.AreEqual(writes, Transport.WriteCount);
        }

        internal int SpeedWritesSince(int writes) => Transport.WriteRequests
            .Skip(writes)
            .Count(packet => packet.CommandId == RazerCommands.SetFanRpmCommandId);

        /// <summary>Auto was ordered for both zones, and it arrived.</summary>
        internal void AssertGivenBackByAnOrder(int writes)
        {
            CollectionAssert.AreEquivalent(
                new[] { RazerZone.Zone1, RazerZone.Zone2 },
                Transport.WriteRequests
                    .Skip(writes)
                    .Where(packet =>
                        packet.CommandId ==
                            RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
                        packet.Arguments[3] == RazerFanMode.Auto.Value)
                    .Select(packet => (RazerZone)packet.Arguments[1])
                    .Distinct()
                    .ToArray());
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
        }

        internal void AssertEndedByAChangeFromOutside(string reason)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, Describe());
            Assert.AreEqual("OutsideChange", _kind.EndedBecause(Runtime));
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsNull(status.LastFailureReason);
            Assert.IsFalse(status.StopWouldHandOver);
            Assert.AreEqual(0, _lock.Saved.Count);
            Assert.IsFalse(Events.Any(item => item is EmergencyHandoffEvent or OwnershipLostEvent));
            StringAssert.Contains(Events.OfType<SessionStoppedEvent>().Single().Message, reason);
            Assert.AreEqual(RazerPerformanceMode.Silent, Transport.Zone1Mode);
            Assert.AreEqual(RazerPerformanceMode.Silent, Transport.Zone2Mode);
        }

        internal void AssertLocked(string reason)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.EmergencyHandoff, status.State, Describe());
            StringAssert.Contains(status.EmergencyStatus, reason);
            Assert.AreEqual(1, _lock.Saved.Count);
            StringAssert.Contains(_lock.Saved[0], reason);
            Assert.AreEqual(1, Events.OfType<EmergencyHandoffEvent>().Count());
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        private string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            return $"{status.State}; {status.FixedProtection}; {status.DynamicEnding}; " +
                $"emergency: {status.EmergencyStatus ?? "none"}; " +
                $"failure: {status.LastFailureReason ?? "none"}";
        }
    }

    private sealed class SavedLock : IEmergencyLock
    {
        internal List<string> Saved { get; } = [];

        public string? Read() => null;

        public void Save(string reason) => Saved.Add(reason);
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class AskOnceMoreTests : AskOnceMoreCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedAskOnceMoreTests : AskOnceMoreCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
