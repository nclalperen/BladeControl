using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// One foreign answer to "back to the laptop", for one fan or for both, changes nothing about how a
/// handover ends, wherever it comes from. Every case runs first without one.
/// </summary>
/// <remarks>These drive the production Razer client over a simulated HID device.</remarks>
[TestClass]
public sealed class ForeignOrderTests
{
    private const string Balanced = "Balanced";
    private const string Silent = "Silent";
    private const string CustomHigh = "Custom with High";

    private static readonly string[] Moments =
    [
        "Stop of Dynamic",
        "Stop of Fixed",
        "Firmware during Fixed",
        "emergency of Dynamic",
        "emergency of Fixed",
        "failed fan write of Dynamic",
        "failed fan write of Fixed",
        "failed start of Dynamic",
        "failed start of Fixed",
        "start of the service",
        "start of the service with only fan 1 in Manual",
        "start of the service with only fan 2 in Manual",
        "end of the service with Dynamic",
        "end of the service with Fixed",
        "after waking with Dynamic",
        "after waking with Fixed"
    ];

    public static IEnumerable<object[]> Cases =>
        from moment in Moments
        from mode in new[] { Balanced, Silent, CustomHigh }
        select new object[] { moment, mode };

    [DataTestMethod]
    [DynamicData(nameof(Cases))]
    public async Task AForeignAnswerToGivingBackChangesNothing(string moment, string mode)
    {
        (string undisturbed, List<string> orders) = await Run(moment, mode, _ => { });
        Assert.IsFalse(undisturbed.Contains("and Manual", StringComparison.Ordinal), undisturbed);
        int afterBoth = orders.FindIndex(order => IsAutoFor(order, fan: 2)) + 1;
        Assert.IsTrue(afterBoth >= 2, "Both fans get their order.");
        string first = orders.First(order => IsAutoFor(order, fan: 1));
        string second = orders[afterBoth - 1];

        var differences = new List<string>();
        foreach ((bool fan1, bool fan2) in new[] { (true, false), (false, true), (true, true) })
        {
            foreach (bool arrives in new[] { true, false })
            {
                (string outcome, List<string> sent) = await Run(
                    moment,
                    mode,
                    rig => rig.DisturbGivingBack(fan1, fan2, arrives));

                // A fan that the laptop had anyway needs no second order.
                List<string> expected = [.. orders];
                if (!arrives && fan2 && !moment.Contains("only fan 1", StringComparison.Ordinal))
                {
                    expected.Insert(afterBoth, second);
                }

                if (!arrives && fan1 && !moment.Contains("only fan 2", StringComparison.Ordinal))
                {
                    expected.Insert(afterBoth, first);
                }

                if (outcome != undisturbed || !sent.SequenceEqual(expected))
                {
                    differences.Add(
                        $"fan 1 {fan1}, fan 2 {fan2}, arrives {arrives}: {outcome}; " +
                        $"orders: {string.Join(" ", sent)}");
                }
            }
        }

        Assert.AreEqual(
            0,
            differences.Count,
            $"Undisturbed: {undisturbed}; orders: {string.Join(" ", orders)}\n" +
            string.Join("\n", differences));
    }

    /// <summary>
    /// Fan 1 did not get its order, and the look at it gets only foreign answers. Nothing is sent on
    /// a guess. It ends and locks as every handover that was not confirmed, only with fan 2 back at
    /// the laptop, and a Stop tries again.
    /// </summary>
    [DataTestMethod]
    [DataRow("Stop of Dynamic", RuntimeState.Faulted, 0)]
    [DataRow("Stop of Fixed", RuntimeState.Faulted, 0)]
    [DataRow("Firmware during Fixed", RuntimeState.Stopped, 0)]
    [DataRow("emergency of Dynamic", RuntimeState.Faulted, 1)]
    [DataRow("emergency of Fixed", RuntimeState.Faulted, 1)]
    [DataRow("failed fan write of Dynamic", RuntimeState.Faulted, 1)]
    [DataRow("failed fan write of Fixed", RuntimeState.Faulted, 1)]
    public async Task ALookThatCannotTellEndsAsAHandoverThatWasNotConfirmed(
        string moment,
        RuntimeState state,
        int locks)
    {
        await using Rig rig = await Rig.Before(moment, Silent);
        int calls = rig.Transport.Requests.Count;
        rig.DisturbGivingBack(fan1: true, fan2: false, arrives: false, blindLook: true);

        _ = await rig.Act(moment);

        Assert.AreEqual(state, rig.Runtime.State);
        Assert.AreEqual(locks, rig.SavedLocks);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        List<string> orders = rig.OrdersSince(calls);
        Assert.AreEqual(1, orders.Count(order => IsAutoFor(order, fan: 1)));
        Assert.AreEqual(1, orders.Count(order => IsAutoFor(order, fan: 2)));
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.IsTrue(status.StopWouldHandOver);
        Assert.IsFalse(status.FixedProtection.IsWatching);

        rig.Transport.AfterRequest = null;
        _ = await rig.Runtime.StopThermalControlAsync();

        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual(RazerPerformanceMode.Silent, rig.Transport.Zone1Mode);
        Assert.AreEqual(RazerPerformanceMode.Silent, rig.Transport.Zone2Mode);
    }

    private static async Task<(string Outcome, List<string> Orders)> Run(
        string moment,
        string mode,
        Action<Rig> disturb)
    {
        await using Rig rig = await Rig.Before(moment, mode);
        int calls = rig.Transport.Requests.Count;
        disturb(rig);
        string answer = await rig.Act(moment);
        return ($"{answer}; {rig.Describe()}", rig.OrdersSince(calls));
    }

    private static bool IsAutoFor(string order, int fan) =>
        order.StartsWith($"02:010{fan}", StringComparison.Ordinal) &&
        order.EndsWith("00", StringComparison.Ordinal);

    private sealed class Rig : IAsyncDisposable
    {
        private readonly SavedLock _lock = new();
        private readonly VirtualRuntimeClock _clock = new();
        private readonly SessionKind _kind;

        private Rig(SessionKind kind, string mode)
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
            Telemetry = new FakeRuntimeTelemetry(_clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = mode == Silent
                    ? FakeRuntimeTelemetry.ReferenceGpuLimits
                    : FakeRuntimeTelemetry.BalancedGpuLimits,
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45,
                StampsBeforeReading = true
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(
                    Transport,
                    new SequentialTransactionIdSource(),
                    new RecordingFanObservationDelay())),
                new SharedTestOwnershipGate(),
                _clock,
                emergencyLock: _lock);
        }

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal int SavedLocks => _lock.Saved.Count;

        /// <summary>Everything up to the moment that a case is about.</summary>
        internal static async Task<Rig> Before(string moment, string mode)
        {
            Rig rig = new(
                moment.Contains("Fixed", StringComparison.Ordinal)
                    ? SessionKind.Fixed
                    : SessionKind.Dynamic,
                mode);
            if (moment.StartsWith("start of the service", StringComparison.Ordinal))
            {
                rig.Transport.Zone1FanMode =
                    moment.Contains("only fan 2", StringComparison.Ordinal)
                        ? RazerFanMode.Auto
                        : RazerFanMode.Manual;
                rig.Transport.Zone2FanMode =
                    moment.Contains("only fan 1", StringComparison.Ordinal)
                        ? RazerFanMode.Auto
                        : RazerFanMode.Manual;
                return rig;
            }

            Assert.IsTrue(rig.Runtime.InitializeHost());
            if (moment.StartsWith("failed start", StringComparison.Ordinal))
            {
                return rig;
            }

            rig._kind.Start(rig.Runtime);
            await rig.RunFor(2);
            if (moment.StartsWith("after waking", StringComparison.Ordinal))
            {
                await rig.EndWithoutAnAnswer();
            }

            return rig;
        }

        internal async Task<string> Act(string moment)
        {
            if (moment.StartsWith("Stop", StringComparison.Ordinal))
            {
                ThermalSessionResult? result = await Runtime.StopThermalControlAsync();
                return $"stopped, {result?.Succeeded}";
            }

            if (moment.StartsWith("Firmware", StringComparison.Ordinal))
            {
                return Runtime.ApplyFanProfile(FanControlProfile.Auto).Outcome.ToString();
            }

            if (moment.StartsWith("emergency", StringComparison.Ordinal))
            {
                Telemetry.MissingCpu = true;
                await RunFor(5);
                return "ran";
            }

            if (moment.StartsWith("failed fan write", StringComparison.Ordinal))
            {
                FailTheNextSpeed();
                Telemetry.FixedCpuTemperature = _kind.CpuForAFanWrite;
                await RunFor(20);
                return "ran";
            }

            if (moment.StartsWith("failed start", StringComparison.Ordinal))
            {
                FailTheNextSpeed();
                if (_kind.IsFixed)
                {
                    return Runtime.ApplyFanProfile(SessionKind.Fixed2000).Outcome.ToString();
                }

                try
                {
                    Runtime.StartThermalControl();
                    return "started";
                }
                catch (InvalidOperationException exception)
                {
                    return exception.GetType().Name;
                }
            }

            if (moment.StartsWith("start of the service", StringComparison.Ordinal))
            {
                return Runtime.InitializeHost().ToString();
            }

            if (moment.StartsWith("end of the service", StringComparison.Ordinal))
            {
                await new RuntimeIpcDispatcher(Runtime).DisposeAsync();
                return "ended";
            }

            Assert.IsTrue(Runtime.TriesByItself);
            await Runtime.HandOverByItselfAsync(CancellationToken.None);
            return "tried";
        }

        /// <summary>The first order with Auto for a fan gets a foreign answer.</summary>
        /// <param name="blindLook">Whether the look at fan 1 gets nothing but foreign ones.</param>
        internal void DisturbGivingBack(
            bool fan1,
            bool fan2,
            bool arrives,
            bool blindLook = false)
        {
            var seen = new HashSet<byte>();
            int looks = 0;
            Transport.AfterRequest = packet =>
            {
                byte fan = packet.Arguments[1];
                if (packet.CommandId == RazerCommands.GetPerformanceAndFanModeCommandId &&
                    blindLook && fan == 1 && seen.Count == 2 && ++looks <= 3)
                {
                    Transport.ForeignAnswerCallNumbers.Add(Transport.Requests.Count);
                }

                if (packet.CommandId != RazerCommands.WriteBackPerformanceAndFanModeCommandId ||
                    packet.Arguments[3] != RazerFanMode.Auto.Value ||
                    !seen.Add(fan) ||
                    !(fan == 1 ? fan1 : fan2))
                {
                    return;
                }

                Transport.ForeignAnswerCallNumbers.Add(Transport.Requests.Count);
                if (!arrives)
                {
                    Transport.IgnoreWriteNumbers.Add(Transport.WriteCount + 1);
                }
            };
        }

        /// <summary>Every order since then, each as its command and its first four bytes.</summary>
        internal List<string> OrdersSince(int calls) => Transport.Requests
            .Skip(calls)
            .Where(packet => packet.CommandId is
                RazerCommands.SetFanRpmCommandId or
                RazerCommands.WriteBackPerformanceAndFanModeCommandId or
                RazerCommands.WriteBackPerformanceLevelCommandId)
            .Select(packet =>
                $"{packet.CommandId:X2}:{Convert.ToHexString(packet.Arguments[..4])}")
            .ToList();

        /// <summary>How it ended, with the reasons, which do not name the foreign answer.</summary>
        internal string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            int stops = status.RecentEvents.Count(item => item is SessionStoppedEvent);
            return $"{Runtime.State}; locks: {SavedLocks}; stops: {stops}; " +
                $"watching: {status.FixedProtection.IsWatching}; " +
                $"because: {_kind.EndedBecause(Runtime) ?? "none"}; " +
                $"emergency: {status.EmergencyStatus ?? "none"}; " +
                $"failure: {status.LastFailureReason ?? "none"}; " +
                $"open handover: {status.StopWouldHandOver}; " +
                $"laptop: {Transport.Zone1Mode} and {Transport.Zone1FanMode}, " +
                $"{Transport.Zone2Mode} and {Transport.Zone2FanMode}, " +
                $"{Transport.CpuLevel}, {Transport.GpuLevel}, " +
                $"{Transport.Fan1Rpm}/{Transport.Fan2Rpm}";
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        /// <summary>
        /// The laptop sleeps for two minutes during a reading and does not answer when it wakes.
        /// Afterwards it answers again.
        /// </summary>
        private async Task EndWithoutAnAnswer()
        {
            Telemetry.DuringRead = _ =>
            {
                Telemetry.DuringRead = null;
                _clock.Pause(TimeSpan.FromMinutes(2));
                Transport.AfterRequest = _ =>
                    Transport.FailCallNumbers.Add(Transport.Requests.Count);
            };
            await RunFor(200);
            Assert.AreEqual(RuntimeState.Faulted, Runtime.State);
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
        }

        /// <summary>Keeps what already watches the orders.</summary>
        private void FailTheNextSpeed()
        {
            Action<RazerPacket>? others = Transport.AfterRequest;
            bool failed = false;
            Transport.AfterRequest = packet =>
            {
                others?.Invoke(packet);
                if (!failed && packet.CommandId == RazerCommands.SetFanRpmCommandId)
                {
                    failed = true;
                    Transport.FailCallNumbers.Add(Transport.Requests.Count);
                }
            };
        }

        /// <summary>Runs the control loop across a stretch of virtual time.</summary>
        private async Task RunFor(double seconds)
        {
            TimeSpan until = _clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (_clock.MonotonicNow < until && _kind.StateOf(Runtime) == RuntimeState.Running)
            {
                _clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }
    }

    private sealed class SavedLock : IEmergencyLock
    {
        internal List<string> Saved { get; } = [];

        public string? Read() => null;

        public void Save(string reason) => Saved.Add(reason);
    }
}
