using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// One odd answer, whichever question gets it, changes nothing about what BladeControl does. Odd is
/// an answer to the request of another program, or an empty one. Every case runs first without
/// one, and then once for each of its questions.
/// </summary>
/// <remarks>These drive the production Razer client over a simulated HID device.</remarks>
public abstract class OddAnswerCases
{
    private protected const string Balanced = "Balanced";
    private protected const string Silent = "Silent";
    private protected const string CustomHigh = "Custom with High";

    private protected abstract SessionKind Kind { get; }

    public static IEnumerable<object[]> Cases =>
        from moment in new[]
        {
            "start of the service",
            "start of the service with both fans in Manual",
            "start of the service with fan 1 in Manual",
            "start of the service with fan 2 in Manual",
            "start",
            "regular check",
            "change from outside",
            "change of the mode",
            "change to Custom",
            "fan write",
            "handover"
        }
        from mode in new[] { Balanced, Silent, CustomHigh }
        select new object[] { moment, mode };

    [DataTestMethod]
    [DynamicData(nameof(Cases))]
    public Task OneOddAnswerAnywhereChangesNothing(string moment, string mode) =>
        AssertOneOddAnswerChangesNothing(moment, mode);

    private protected async Task AssertOneOddAnswerChangesNothing(string moment, string mode)
    {
        (string undisturbed, int[] questions) = await Undisturbed(moment, mode);
        var differences = new List<string>();
        foreach (int question in questions)
        {
            foreach (bool foreign in new[] { true, false })
            {
                (string outcome, _) = await Run(moment, mode, rig =>
                    (foreign
                        ? rig.Transport.ForeignAnswerCallNumbers
                        : rig.Transport.EmptyAnswerCallNumbers)
                    .Add(rig.Transport.Requests.Count + question));
                if (outcome != undisturbed)
                {
                    differences.Add(
                        $"{(foreign ? "foreign" : "empty")} answer to call {question}: {outcome}");
                }
            }
        }

        Assert.AreEqual(
            0,
            differences.Count,
            $"Undisturbed: {undisturbed}\n{string.Join("\n", differences)}");
    }

    /// <summary>Three in a row are a failed read, with the same end and the same lock.</summary>
    [DataTestMethod]
    [DynamicData(nameof(Cases))]
    public async Task OnlyForeignAnswersAreAFailedRead(string moment, string mode)
    {
        (_, int[] questions) = await Undisturbed(moment, mode);
        var differences = new List<string>();
        foreach (int question in questions)
        {
            (string failed, _) = await Run(moment, mode, rig =>
                rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + question));
            (string foreign, _) = await Run(moment, mode, rig =>
                rig.Transport.ForeignAnswerCallNumbers.UnionWith(Enumerable.Range(
                    rig.Transport.Requests.Count + question,
                    3)));
            if (foreign != failed)
            {
                differences.Add($"call {question}: {foreign}\n  and not: {failed}");
            }
        }

        Assert.AreEqual(0, differences.Count, string.Join("\n", differences));
    }

    [TestMethod]
    public async Task AForeignAnswerHasItsOwnLineAndSaysSo()
    {
        await using Rig rig = new(Kind, Balanced);
        rig.StartUp();
        await rig.RunFor(4.5);
        int calls = rig.Transport.Requests.Count;
        int lines = rig.Events.OfType<ProtocolExchangeEvent>().Count();
        rig.Transport.ForeignAnswerCallNumbers.Add(calls + 1);

        await rig.RunFor(1);

        ProtocolExchangeEvent[] added =
            rig.Events.OfType<ProtocolExchangeEvent>().Skip(lines).ToArray();
        Assert.AreEqual(calls + 3, rig.Transport.Requests.Count, "The first one was asked twice.");
        Assert.AreEqual(3, added.Length);
        StringAssert.Contains(added[0].Message, "The answer belongs to another request");
        Assert.IsFalse(added[1].Message.Contains("another request", StringComparison.Ordinal));
        Assert.IsFalse(added[2].Message.Contains("another request", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheReasonNamesTheForeignAnswers()
    {
        await using Rig rig = new(Kind, Balanced);
        rig.StartUp();
        await rig.RunFor(4.5);
        rig.Transport.ForeignAnswerCallNumbers.UnionWith(
            Enumerable.Range(rig.Transport.Requests.Count + 1, 3));

        await rig.RunFor(1);

        string? reason = rig.Runtime.GetStatus().EmergencyStatus;
        StringAssert.Contains(reason, "Razer watchdog read failed");
        StringAssert.Contains(reason, "answer to another request, asked 3 times");
        Assert.AreEqual(1, rig.SavedLocks);
    }

    private async Task<(string Outcome, int[] Questions)> Undisturbed(string moment, string mode)
    {
        (string outcome, int[] questions) = await Run(moment, mode, _ => { });
        Assert.AreNotEqual(0, questions.Length);
        StringAssert.Contains(outcome, "locks: 0; ended: 0;", "The case itself is sound.");
        StringAssert.Contains(outcome, "failure: none", "The case itself is sound.");
        return (outcome, questions);
    }

    /// <summary>Plays one case, and disturbs it from the moment that it is about.</summary>
    private async Task<(string Outcome, int[] Questions)> Run(
        string moment,
        string mode,
        Action<Rig> disturb)
    {
        await using Rig rig = new(Kind, mode);
        bool atServiceStart = moment.StartsWith("start of the service", StringComparison.Ordinal);
        if (!atServiceStart)
        {
            Assert.IsTrue(rig.Runtime.InitializeHost());
        }

        if (!atServiceStart && moment != "start")
        {
            Kind.Start(rig.Runtime);
            await rig.RunFor(moment == "regular check" ? 4.5 : 2);
        }

        int calls = rig.Transport.Requests.Count;
        disturb(rig);
        string answer = "done";
        try
        {
            answer = await Act(rig, moment);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            answer = exception.GetType().Name;
        }

        return (
            $"{answer}; {rig.Describe()}",
            rig.Transport.Requests
                .Skip(calls)
                .Select((packet, index) => (packet.CommandId, Call: index + 1))
                .Where(item => IsQuestion(item.CommandId))
                .Select(item => item.Call)
                .ToArray());
    }

    private async Task<string> Act(Rig rig, string moment)
    {
        switch (moment)
        {
            case "start of the service":
                return rig.Runtime.InitializeHost().ToString();
            case "start of the service with both fans in Manual":
                rig.Transport.Zone1FanMode = RazerFanMode.Manual;
                rig.Transport.Zone2FanMode = RazerFanMode.Manual;
                return rig.Runtime.InitializeHost().ToString();
            case "start of the service with fan 1 in Manual":
                rig.Transport.Zone1FanMode = RazerFanMode.Manual;
                return rig.Runtime.InitializeHost().ToString();
            case "start of the service with fan 2 in Manual":
                rig.Transport.Zone2FanMode = RazerFanMode.Manual;
                return rig.Runtime.InitializeHost().ToString();
            case "start":
                Kind.Start(rig.Runtime);
                await rig.RunFor(1);
                return "started";
            case "regular check":
                await rig.RunFor(6);
                return "ran";
            case "change from outside":
                RazerPerformanceMode other = rig.Transport.Zone1Mode == RazerPerformanceMode.Silent
                    ? RazerPerformanceMode.Balanced
                    : RazerPerformanceMode.Silent;
                rig.Transport.Zone1Mode = other;
                rig.Transport.Zone2Mode = other;
                await rig.RunFor(12);
                return "ran";
            case "change of the mode":
                return await Change(
                    rig,
                    rig.Transport.Zone1Mode == RazerPerformanceMode.Silent
                        ? PerformanceProfile.Balanced
                        : PerformanceProfile.Silent);
            case "change to Custom":
                return await Change(rig, PerformanceProfile.Custom(
                    RazerCpuPerformanceLevel.Medium,
                    RazerGpuPerformanceLevel.High));
            case "fan write":
                rig.Cpu = Kind.CpuForAFanWrite;
                await rig.RunFor(0.5);
                rig.Cpu = 50;
                return "ran";
            case "new speed":
                bool taken = rig.Runtime.ApplyFanProfile(
                    FanControlProfile.Fixed(new FanRpm(2600), new FanRpm(2700))).Succeeded;
                await rig.RunFor(1);
                return taken.ToString();
            case "handover":
                if (Kind.IsFixed)
                {
                    return rig.Runtime.ApplyFanProfile(FanControlProfile.Auto)
                        .Succeeded.ToString();
                }

                ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
                return $"stopped, {result is not null}";
            default:
                throw new AssertFailedException($"Unknown moment: {moment}.");
        }
    }

    private static async Task<string> Change(Rig rig, PerformanceProfile profile)
    {
        bool succeeded = rig.Runtime.ApplyPerformanceProfile(profile).Succeeded;
        await rig.RunFor(2);
        return succeeded.ToString();
    }

    private static bool IsQuestion(byte commandId) => commandId is
        RazerCommands.GetFanRpmCommandId or
        RazerCommands.GetPerformanceAndFanModeCommandId or
        RazerCommands.GetPerformanceBoostLevelCommandId;

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly SessionKind _kind;
        private readonly SavedLock _lock = new();

        internal Rig(SessionKind kind, string mode)
        {
            _kind = kind;
            Transport = mode == CustomHigh
                ? new StatefulPerformanceTransport(
                    RazerPerformanceMode.Custom,
                    RazerCpuPerformanceLevel.High,
                    RazerGpuPerformanceLevel.High)
                : new StatefulPerformanceTransport(
                    mode == Silent ? RazerPerformanceMode.Silent : RazerPerformanceMode.Balanced,
                    RazerCpuPerformanceLevel.Low,
                    RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = LimitsNow,
                FixedGpuTemperature = 45,
                BeforeRead = _ =>
                {
                    Telemetry!.FixedCpuTemperature = Cpu;
                    Telemetry.GpuThermalLimits = LimitsNow;
                }
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(
                    Transport,
                    new SequentialTransactionIdSource(),
                    new RecordingFanObservationDelay())),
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

        internal int SavedLocks => _lock.Saved.Count;

        /// <summary>What the driver names for the mode that the laptop is in.</summary>
        private GpuThermalLimits LimitsNow =>
            Transport.Zone1Mode == RazerPerformanceMode.Balanced ||
            (Transport.Zone1Mode == RazerPerformanceMode.Custom &&
                Transport.GpuLevel == RazerGpuPerformanceLevel.High)
                ? FakeRuntimeTelemetry.BalancedGpuLimits
                : FakeRuntimeTelemetry.ReferenceGpuLimits;

        internal void StartUp()
        {
            Assert.IsTrue(Runtime.InitializeHost());
            _kind.Start(Runtime);
        }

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

        /// <summary>
        /// Everything that must not depend on an odd answer: the state, the lock, the laptop and
        /// every order in its place. The reasons are left out, because they name the answer.
        /// </summary>
        internal string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            int ended = Events.Count(item => item is EmergencyHandoffEvent or OwnershipLostEvent);
            string orders = string.Join(" ", Transport.WriteRequests.Select(packet =>
                $"{packet.CommandId:X2}:{Convert.ToHexString(packet.Arguments[..4])}"));
            return $"{_kind.StateOf(Runtime)}; locks: {SavedLocks}; ended: {ended}; " +
                $"because: {_kind.EndedBecause(Runtime) ?? "none"}; " +
                $"emergency: {status.EmergencyStatus is not null}; " +
                $"failure: {(status.LastFailureReason is null ? "none" : "some")}; " +
                $"open handover: {status.StopWouldHandOver}; " +
                $"laptop: {Transport.Zone1Mode} {Transport.Zone1FanMode}, " +
                $"{Transport.Zone2Mode} {Transport.Zone2FanMode}, " +
                $"{Transport.CpuLevel}, {Transport.GpuLevel}, " +
                $"{Transport.Fan1Rpm}/{Transport.Fan2Rpm}; orders: {orders}";
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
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
public sealed class OddAnswerTests : OddAnswerCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    /// <summary>
    /// Two handovers and the putting back of the mode are at least four looks at the whole state.
    /// One handover with its putting back is asked again twelve times at most, and four in a look.
    /// </summary>
    [DataTestMethod]
    [DataRow(12, true, DisplayName = "twelve times")]
    [DataRow(13, false, DisplayName = "not a thirteenth time")]
    public void AHandoverAsksAgainTwelveTimesInAll(int foreignAnswers, bool succeeds)
    {
        using var laptop = new StatefulPerformanceTransport(
            RazerPerformanceMode.Silent,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);
        var delay = new RecordingFanObservationDelay();
        var hardware = new RazerRuntimeHardwareController(new RazerClient(
            laptop,
            new SequentialTransactionIdSource(),
            delay));
        ThermalMachineState original = hardware.CaptureState();
        laptop.Zone1Mode = RazerPerformanceMode.Balanced;
        laptop.Zone2Mode = RazerPerformanceMode.Balanced;
        laptop.Zone1FanMode = RazerFanMode.Manual;
        laptop.Zone2FanMode = RazerFanMode.Manual;
        int question = 0;
        int left = foreignAnswers;
        bool isRepeat = false;
        laptop.AfterRequest = packet =>
        {
            if (isRepeat || packet.CommandId is not (
                RazerCommands.GetFanRpmCommandId or
                RazerCommands.GetPerformanceAndFanModeCommandId or
                RazerCommands.GetPerformanceBoostLevelCommandId))
            {
                isRepeat = false;
                return;
            }

            // Every look begins with the speed of fan 1.
            bool isFirst = packet.CommandId == RazerCommands.GetFanRpmCommandId &&
                packet.Arguments[1] == (byte)RazerZone.Zone1;
            question = isFirst ? 1 : question + 1;
            if (question <= 4 && left > 0)
            {
                left--;
                isRepeat = true;
                laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
            }
        };

        ThermalControlOperationResult auto = hardware.ReturnToFirmwareAuto();
        Assert.IsTrue(auto.Succeeded, auto.Message);
        Assert.AreEqual(8, delay.Waits.Count, "Two looks, four in each.");
        ThermalControlOperationResult restore = hardware.RestorePerformance(original);

        Assert.AreEqual(succeeds, restore.Succeeded, restore.Message);
        Assert.AreEqual(12, delay.Waits.Count);
        Assert.AreEqual(0, left);
    }

    /// <summary>
    /// The service last knew Balanced and Auto, and something else has chosen Silent since. An
    /// empty answer fits what was known, so it is believed. The two zones then differ: the change
    /// is refused, and the next one works.
    /// </summary>
    [DataTestMethod]
    [DataRow(3, DisplayName = "zone 1")]
    [DataRow(4, DisplayName = "zone 2")]
    public async Task AnEmptyAnswerIsBelievedWhereItFitsWhatWasKnown(int emptyCall)
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Transport.Zone1Mode = RazerPerformanceMode.Silent;
        rig.Transport.Zone2Mode = RazerPerformanceMode.Silent;
        PerformanceProfile custom = PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Medium,
            RazerGpuPerformanceLevel.High);
        int calls = rig.Transport.Requests.Count;
        rig.Transport.EmptyAnswerCallNumbers.Add(calls + emptyCall);

        Assert.ThrowsException<PerformanceStateException>(
            () => rig.Runtime.ApplyPerformanceProfile(custom));

        Assert.AreEqual(calls + 6, rig.Transport.Requests.Count, "Not asked once more.");
        Assert.AreEqual(0, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.SavedLocks);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsNull(status.LastFailureReason);
        Assert.IsTrue(rig.Runtime.ApplyPerformanceProfile(custom).Succeeded);
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedOddAnswerTests : OddAnswerCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;

    [DataTestMethod]
    [DataRow(Balanced)]
    [DataRow(Silent)]
    [DataRow(CustomHigh)]
    public Task OneOddAnswerWhileANewSpeedIsChosenChangesNothing(string mode) =>
        AssertOneOddAnswerChangesNothing("new speed", mode);
}
