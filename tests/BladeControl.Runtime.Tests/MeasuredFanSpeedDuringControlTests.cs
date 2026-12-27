using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The real fan speed is read while Dynamic or Fixed is on, and cooling does not notice: whatever
/// the laptop answers, the session goes on, and no cycle begins later.
/// </summary>
/// <remarks>
/// These drive the production Razer client over a simulated HID device, with a simulated clock.
/// </remarks>
public abstract class MeasuredFanSpeedDuringControlCases
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Period = BladeRuntime.DefaultControlPeriod;

    private static readonly FanSpeed Nothing = new(WhyNot: "NotReadYet");

    private protected abstract SessionKind Kind { get; }

    [TestMethod]
    public async Task TheStatusHasTheRealSpeedAndNotTheChosenOne()
    {
        await using Rig rig = new(Kind);
        Assert.AreEqual(Nothing, rig.Runtime.GetStatus().FanSpeed);

        await rig.RunCycles(5);

        // The fifth cycle began two seconds after the first one, and asked fan 2.
        Assert.AreEqual(new FanSpeed(3800, 3700, 2), rig.Runtime.GetStatus().FanSpeed);
    }

    // --- A failure stays without consequence ---------------------------------------------------

    [DataTestMethod]
    [DataRow("an exception")]
    [DataRow("another number")]
    [DataRow("another command")]
    [DataRow("another fan")]
    [DataRow("a wrong checksum")]
    [DataRow("no success")]
    [DataRow("nothing")]
    public async Task AFailedReadingLeavesTheSessionRunningAndTheNextCheckGood(string fault)
    {
        await using Rig good = new(Kind);
        await good.RunCycles(14);
        await using Rig rig = new(Kind);
        rig.Transport.AnswerFanSpeed = request => rig.BadAnswer(request, fault);

        await rig.RunCycles(14);

        Assert.AreEqual(3, rig.Transport.FanSpeedRequests.Count, "Then the reading pauses.");
        Assert.AreEqual("ReadFailed", rig.Runtime.GetStatus().FanSpeed?.WhyNot);
        rig.AssertRunsUndisturbed();
        CollectionAssert.AreEqual(
            good.Events.Select(item => item.Kind).ToArray(),
            rig.Events.Select(item => item.Kind).ToArray(),
            "The event list is that of good readings.");
    }

    [TestMethod]
    public async Task AnAnswerThatComesLateLeavesTheSessionRunningToo()
    {
        await using Rig rig = new(Kind);
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            return rig.Transport.GoodFanSpeedAnswer(request);
        };

        await rig.RunCycles(14);

        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "Then the reading pauses.");
        rig.AssertRunsUndisturbed();
    }

    /// <summary>The counterpart: the regular check has not become more patient.</summary>
    [TestMethod]
    public async Task TheSameFailureInTheRegularCheckStillLocks()
    {
        await using Rig rig = new(Kind);
        await rig.RunCycles(9);
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);

        await rig.RunCycles(4);

        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.EmergencyHandoff, status.State);
        StringAssert.Contains(status.EmergencyStatus, "Razer watchdog read failed");
        Assert.AreEqual(1, rig.Lock.Saved.Count);

        // From here on a look is refused, and so nobody reads the fans.
        int asked = rig.Transport.FanSpeedRequests.Count;
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.ThrowsException<RuntimeOwnershipException>(
            () => rig.Runtime.LookAtPerformanceState());
        Assert.AreEqual(asked, rig.Transport.FanSpeedRequests.Count);
    }

    // --- Only when there is time ---------------------------------------------------------------

    /// <summary>A cycle has 500 ms. A reading needs 60 of them, whatever it really takes.</summary>
    [DataTestMethod]
    [DataRow(400, 1)]
    [DataRow(440, 1)]
    [DataRow(441, 0)]
    [DataRow(460, 0)]
    [DataRow(600, 0)]
    public async Task WithoutSpareTimeNothingIsAsked(int cycleTakes, int asked)
    {
        await using Rig rig = new(Kind);
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(cycleTakes);

        await rig.RunCycles(1);

        Assert.AreEqual(asked, rig.Transport.FanSpeedRequests.Count);
    }

    [DataTestMethod]
    [DataRow(400, 31, true)]
    [DataRow(440, 60, true)]
    [DataRow(480, 31, false)]
    public async Task TheStartTimesOfTheCyclesAreTheSameWithAndWithoutTheReading(
        int cycleTakes,
        int readingTakes,
        bool reads)
    {
        await using Rig rig = new(Kind);
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(cycleTakes);
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Clock.Advance(TimeSpan.FromMilliseconds(readingTakes));
            return rig.Transport.GoodFanSpeedAnswer(request);
        };
        List<TimeSpan> starts = [];
        rig.Telemetry.BeforeRead = _ => starts.Add(rig.Clock.MonotonicNow);
        TimeSpan first = rig.Clock.MonotonicNow;

        await rig.RunCycles(8);

        CollectionAssert.AreEqual(
            Enumerable.Range(0, 8).Select(cycle => first + (cycle * Period)).ToArray(),
            starts);
        Assert.AreEqual(reads ? 2 : 0, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task AtMostOneFanIsAskedInTwoSeconds()
    {
        await using Rig rig = new(Kind);
        rig.RememberWhenAFanIsAsked();

        await rig.RunCycles(80);

        Assert.AreEqual(20, rig.AskedAt.Count);
        for (int index = 1; index < rig.AskedAt.Count; index++)
        {
            Assert.IsTrue(rig.AskedAt[index] - rig.AskedAt[index - 1] >= TimeSpan.FromSeconds(2));
        }

        CollectionAssert.AreEqual(
            Enumerable.Range(0, 20).Select(index => (index % 2) + 1).ToArray(),
            rig.Transport.FanSpeedRequests.Select(request => (int)request.Arguments[1]).ToArray(),
            "The fans take turns.");
    }

    [TestMethod]
    public async Task ThreeFailuresPauseTheReading()
    {
        await using Rig rig = new(Kind);
        rig.RememberWhenAFanIsAsked();
        Func<RazerPacket, byte[]> remember = rig.Transport.AnswerFanSpeed!;
        rig.Transport.AnswerFanSpeed = request =>
        {
            _ = remember(request);
            throw new IOException("injected");
        };

        await rig.RunCycles(120);

        TimeSpan first = rig.AskedAt[0];
        CollectionAssert.AreEqual(
            new double[] { 0, 2, 4, 34, 36, 38 },
            rig.AskedAt.Select(at => (at - first).TotalSeconds).ToArray());
        rig.AssertRunsUndisturbed();
    }

    /// <summary>
    /// Somebody asks while the cycle runs. The turn after it is theirs, and the reading is left
    /// out instead of waiting behind them.
    /// </summary>
    [TestMethod]
    public async Task AWaitingQuestionGoesFirst()
    {
        await using Rig rig = new(Kind);

        // Once before, so that the question below waits for nothing but its turn.
        _ = rig.Runtime.GetPerformanceState();
        using var cycleIsOver = new ManualResetEventSlim();
        bool wasLetGo = false;
        Exception? failure = null;
        var question = new Thread(() =>
        {
            try
            {
                _ = rig.Runtime.GetPerformanceState();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true
        };

        // The question keeps the gate until the loop has gone past the reading.
        rig.Transport.AfterRequest = _ =>
        {
            if (Thread.CurrentThread == question)
            {
                wasLetGo |= cycleIsOver.Wait(Limit);
            }
        };
        rig.Telemetry.DuringRead = _ =>
        {
            question.Start();
            Assert.IsTrue(SpinWait.SpinUntil(
                () => question.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                Limit));
        };

        await rig.RunCycles(1).WaitAsync(Limit);
        int asked = rig.Transport.FanSpeedRequests.Count;
        cycleIsOver.Set();

        Assert.IsTrue(question.Join(Limit));
        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(wasLetGo);
        Assert.AreEqual(0, asked);
        rig.Telemetry.DuringRead = null;
        await rig.RunCycles(1);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "The next cycle asks.");
    }

    /// <summary>While one of them is on, the loop reads. A look of the app adds nothing.</summary>
    [TestMethod]
    public async Task NothingIsAskedByALookWhileFanControlIsOn()
    {
        await using Rig rig = new(Kind);

        _ = rig.Runtime.LookAtPerformanceState();

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>In a fault as after a lock, the look itself is refused.</summary>
    [TestMethod]
    public async Task InAFaultNothingIsAsked()
    {
        await using Rig rig = new(Kind);
        rig.Transport.FailWriteNumbers.UnionWith(
            Enumerable.Range(rig.Transport.WriteCount + 1, 20));
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);

        Assert.ThrowsException<InvalidOperationException>(
            () => rig.Runtime.LookAtPerformanceState());

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task OnceTheLoopIsToEndNothingIsAsked()
    {
        await using Rig rig = new(Kind);
        using var end = new CancellationTokenSource();
        rig.Telemetry.DuringRead = _ => end.Cancel();

        await rig.Runtime.RunScheduledAsync(end.Token);

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    // --- After a sleep -------------------------------------------------------------------------

    [TestMethod]
    public async Task AfterASleepTheOldNumberIsGoneInTheFirstStatus()
    {
        await using Rig rig = await Rig.WithASpeed(Kind);

        rig.Clock.Pause(TimeSpan.FromMinutes(2));

        Assert.AreEqual(Nothing, rig.Runtime.GetStatus().FanSpeed);
    }

    /// <summary>
    /// Whether the steady clock counts a sleep was never measured. Here it did not, and only the
    /// time of day shows it.
    /// </summary>
    [TestMethod]
    public async Task ASleepThatTheSteadyClockDidNotCountDropsItToo()
    {
        await using Rig rig = await Rig.WithASpeed(Kind);

        rig.Clock.ClockChange = TimeSpan.FromMinutes(2);

        Assert.AreEqual(Nothing, rig.Runtime.GetStatus().FanSpeed);
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "BladeControl works for a second")]
    [DataRow(true, DisplayName = "BladeControl gets no turn for a second")]
    public async Task ABusySecondDropsNothing(bool standsStill)
    {
        await using Rig rig = await Rig.WithASpeed(Kind);
        double? age = rig.Runtime.GetStatus().FanSpeed?.AgeSeconds;

        if (standsStill)
        {
            rig.Clock.Pause(TimeSpan.FromSeconds(1));
        }
        else
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.AreEqual(
            new FanSpeed(3800, 3700, age + 1),
            rig.Runtime.GetStatus().FanSpeed);
    }

    [TestMethod]
    public async Task AfterAPauseNothingIsAskedForFifteenSeconds()
    {
        await using Rig rig = await Rig.WithASpeed(Kind);
        rig.RememberWhenAFanIsAsked();
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        TimeSpan awakeAgain = rig.Clock.MonotonicNow;

        await rig.RunCycles(40);

        Assert.IsTrue(rig.AskedAt.Count > 0, "Then it goes on.");
        TimeSpan waited = rig.AskedAt[0] - awakeAgain;
        Assert.IsTrue(
            waited >= TimeSpan.FromSeconds(15) && waited < TimeSpan.FromSeconds(17),
            $"{waited}");
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests[^rig.AskedAt.Count].Arguments[1]);
    }

    // --- Probes of the check -------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(5, true)]
    [DataRow(5, false)]
    [DataRow(60, true)]
    public async Task ProbeAVeryLongExchangeEndsNothing(int seconds, bool fails)
    {
        await using Rig rig = new(Kind);
        List<TimeSpan> starts = [];
        rig.Telemetry.BeforeRead = _ => starts.Add(rig.Clock.MonotonicNow);
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(seconds));
            return fails
                ? throw new IOException("injected")
                : rig.Transport.GoodFanSpeedAnswer(request);
        };

        await rig.RunCycles(200);

        rig.AssertRunsUndisturbed();
        Console.WriteLine($"Longest gap {starts.Zip(starts.Skip(1), (a, b) => b - a).Max()}, " +
            $"asked {rig.Transport.FanSpeedRequests.Count}, {rig.Runtime.GetStatus().FanSpeed}, " +
            $"{rig.Runtime.GetStatus().SchedulerHealth}");
    }

    /// <summary>An answer that always takes 80 ms: what does the status say?</summary>
    [TestMethod]
    public async Task ProbeAlwaysTooSlowGivesNoReason()
    {
        await using Rig rig = await Rig.WithASpeed(Kind);
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Clock.Advance(TimeSpan.FromMilliseconds(80));
            return rig.Transport.GoodFanSpeedAnswer(request);
        };

        await rig.RunCycles(400);

        FanSpeed? speed = rig.Runtime.GetStatus().FanSpeed;
        Assert.IsTrue(rig.Transport.FanSpeedRequests.Count >= 6);
        Assert.IsTrue(speed?.AgeSeconds > 190, $"{speed}");
        Assert.IsNull(speed.WhyNot, $"{speed}");
    }

    [TestMethod]
    public async Task ProbeTooSlowFromTheStartSaysNotReadYet()
    {
        await using Rig rig = new(Kind);
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Clock.Advance(TimeSpan.FromMilliseconds(80));
            return rig.Transport.GoodFanSpeedAnswer(request);
        };

        await rig.RunCycles(400);

        Assert.IsTrue(rig.Transport.FanSpeedRequests.Count >= 6);
        Assert.AreEqual(Nothing, rig.Runtime.GetStatus().FanSpeed);
    }

    /// <summary>Many threads ask while the loop runs and every second reading fails.</summary>
    [TestMethod]
    public async Task ProbeManyAskersWhileReadingsFail()
    {
        await using Rig rig = new(Kind);
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(400);
        int inside = 0;
        int overlaps = 0;
        int readings = 0;
        rig.Transport.AfterRequest = request =>
        {
            if (Interlocked.Increment(ref inside) != 1)
            {
                _ = Interlocked.Increment(ref overlaps);
            }

            _ = Thread.Yield();
            _ = Interlocked.Decrement(ref inside);
        };
        rig.Transport.AnswerFanSpeed = request =>
        {
            if (Interlocked.Increment(ref inside) != 1)
            {
                _ = Interlocked.Increment(ref overlaps);
            }

            _ = Thread.Yield();
            _ = Interlocked.Decrement(ref inside);
            return ++readings % 2 == 0
                ? throw new IOException("injected")
                : rig.Transport.GoodFanSpeedAnswer(request);
        };
        using var end = new CancellationTokenSource();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        Task[] askers = Enumerable.Range(0, 6).Select(index => Task.Run(() =>
        {
            while (!end.IsCancellationRequested)
            {
                try
                {
                    _ = (index % 3) switch
                    {
                        0 => (object)rig.Runtime.GetStatus(),
                        1 => rig.Runtime.LookAtPerformanceState(),
                        _ => rig.Runtime.GetFanState()
                    };
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                }

                Thread.Sleep(20 + (7 * index));
            }
        })).ToArray();

        await Task.Run(() => rig.RunCycles(20000)).WaitAsync(TimeSpan.FromMinutes(2));
        await end.CancelAsync();
        await Task.WhenAll(askers).WaitAsync(Limit);

        Assert.AreEqual(0, failures.Count, failures.FirstOrDefault()?.ToString());
        Assert.AreEqual(0, overlaps);
        Assert.IsTrue(readings > 0);
        rig.AssertRunsUndisturbed();
        Console.WriteLine($"{readings} readings.");
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly SessionKind _kind;

        internal Rig(SessionKind kind)
        {
            _kind = kind;
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = FakeRuntimeTelemetry.BalancedGpuLimits,
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock,
                emergencyLock: Lock);
            kind.Start(Runtime);
            Runtime.EventPublished += Events.Add;
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; } = new(
            RazerPerformanceMode.Balanced,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SavedLock Lock { get; } = new();

        /// <summary>Everything since the start was over.</summary>
        internal List<RuntimeEvent> Events { get; } = [];

        internal List<TimeSpan> AskedAt { get; } = [];

        internal static async Task<Rig> WithASpeed(SessionKind kind)
        {
            Rig rig = new(kind);
            await rig.RunCycles(6);
            FanSpeed? speed = rig.Runtime.GetStatus().FanSpeed;
            Assert.AreEqual(3800, speed?.Fan1Rpm);
            Assert.AreEqual(3700, speed?.Fan2Rpm);
            return rig;
        }

        internal Task RunCycles(int count) =>
            Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: count).AsTask();

        internal void RememberWhenAFanIsAsked() => Transport.AnswerFanSpeed = request =>
        {
            AskedAt.Add(Clock.MonotonicNow);
            return Transport.GoodFanSpeedAnswer(request);
        };

        internal byte[] BadAnswer(RazerPacket request, string fault)
        {
            byte[] good = Transport.GoodFanSpeedAnswer(request);
            switch (fault)
            {
                case "an exception":
                    throw new IOException("injected");
                case "a wrong checksum":
                    good[89] ^= 0xFF;
                    return good;
                case "nothing":
                    return new byte[good.Length];
                default:
                    byte[] arguments = request.Arguments.ToArray();
                    if (fault == "another fan")
                    {
                        arguments[1] ^= 0x03;
                    }

                    return RazerPacketCodec.EncodeHidFeatureReport(
                        ScriptedRazerTransport.CreateResponse(
                            request,
                            status: fault == "no success"
                                ? (byte)RazerResponseStatus.Failure
                                : (byte)RazerResponseStatus.Success,
                            transactionId: fault == "another number"
                                ? (byte)(request.TransactionId ^ 0x40)
                                : null,
                            commandId: fault == "another command"
                                ? RazerCommands.GetFanRpmCommandId
                                : null,
                            arguments: arguments));
            }
        }

        /// <summary>Still on, with nothing saved or said, and the regular check goes on.</summary>
        internal void AssertRunsUndisturbed()
        {
            Assert.AreEqual(RuntimeState.Running, _kind.StateOf(Runtime));
            RuntimeStatus status = Runtime.GetStatus();
            Assert.IsNull(status.LastFailureReason);
            Assert.IsNull(status.EmergencyStatus);
            Assert.AreEqual(0, Lock.Saved.Count);
            Assert.IsTrue(Events.OfType<RazerWatchdogCheckEvent>().Any());
            Assert.IsFalse(
                Events.OfType<ProtocolExchangeEvent>()
                    .Any(item => item.Exchange.CommandId == 0x88),
                "The reading leaves no line.");
            Assert.IsFalse(Events.Any(item => item is EmergencyHandoffEvent or
                OwnershipLostEvent or
                SessionStoppedEvent));
        }

        public async ValueTask DisposeAsync()
        {
            Transport.AfterRequest = null;
            Telemetry.DuringRead = null;
            await Runtime.DisposeAsync();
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
public sealed class MeasuredFanSpeedDuringControlTests : MeasuredFanSpeedDuringControlCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedMeasuredFanSpeedDuringControlTests : MeasuredFanSpeedDuringControlCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
