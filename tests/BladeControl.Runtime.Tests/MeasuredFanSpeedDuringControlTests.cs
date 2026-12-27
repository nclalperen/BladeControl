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

    private static readonly TimeSpan BetweenTries = TimeSpan.FromMilliseconds(15);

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

    [DataTestMethod]
    [DataRow(80)]
    [DataRow(1000)]
    public async Task AnAnswerThatComesLateLeavesTheSessionRunningToo(int milliseconds)
    {
        await using Rig rig = new(Kind);
        rig.AnswerFansAfter(milliseconds);

        await rig.RunCycles(14);

        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "Then the reading pauses.");
        Assert.AreEqual(new FanSpeed(WhyNot: "TooSlow"), rig.Runtime.GetStatus().FanSpeed);
        rig.AssertRunsUndisturbed();
    }

    [TestMethod]
    public async Task AnAnswerThatComesLateLeavesTheOlderNumber()
    {
        await using Rig rig = await Rig.WithASpeed(Kind);
        rig.AnswerFansAfter(80);

        // The last one of these begins 4 s after the start, and asks.
        await rig.RunCycles(4);

        Assert.AreEqual(
            new FanSpeed(3800, 3700, 4.08, "TooSlow"),
            rig.Runtime.GetStatus().FanSpeed);
    }

    /// <summary>Not the exchange fails here, but what stands around it.</summary>
    [TestMethod]
    public async Task AnErrorBesideTheReadingLeavesTheSessionRunning()
    {
        await using Rig rig = new(Kind);
        await rig.RunCycles(4);

        // Two seconds after the first cycle the next reading is due. Nothing later in such a cycle
        // asks for the time of day, so the next one to do so is the reading.
        rig.Clock.Advance(Period);
        void BreakTheClock(RuntimeEvent item)
        {
            if (item is ThermalDecisionEvent)
            {
                rig.Clock.FailNextTimeOfDay();
            }
        }

        rig.Runtime.EventPublished += BreakTheClock;
        await rig.RunCycles(1);
        rig.Runtime.EventPublished -= BreakTheClock;

        Assert.IsNull(rig.Clock.BeforeTimeOfDay, "The error came.");
        await rig.RunCycles(10);
        Assert.IsTrue(rig.Transport.FanSpeedRequests.Count > 1, "The gate is free again.");
        rig.AssertRunsUndisturbed();
    }

    /// <summary>The service has ended between the cycle, or the look, and the reading.</summary>
    [TestMethod]
    public async Task WhenTheGateIsGoneNothingGetsOut()
    {
        await using Rig rig = new(Kind);
        await rig.Runtime.DisposeAsync();

        _ = rig.Runtime.TryReadFanSpeed(rig.Clock.MonotonicNow + Period);
        _ = rig.Runtime.TryReadFanSpeed(nextCycle: null);

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>
    /// The regular check gets an empty answer and asks once more. A fan reading that fails right
    /// beside it does not count as one of the two, and is not asked again itself.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, "an exception", DisplayName = "an exception in the cycle before")]
    [DataRow(true, "another number", DisplayName = "another number in the cycle before")]
    [DataRow(false, "an exception", DisplayName = "an exception right after it")]
    [DataRow(false, "another number", DisplayName = "another number right after it")]
    public async Task AFailedReadingBesideACheckThatAsksAgainChangesNothing(
        bool before,
        string fault)
    {
        await using Rig rig = new(Kind);

        // Nine cycles without spare time, so that no fan was asked yet. The check is due at 5 s.
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(460);
        await rig.RunCycles(9);
        rig.Telemetry.WorkDuration = TimeSpan.Zero;
        rig.Clock.Advance(TimeSpan.FromMilliseconds(before ? 40 : 540));
        int calls = rig.Transport.Requests.Count;
        rig.Transport.EmptyAnswerCallNumbers.UnionWith([calls + 1, calls + 2]);
        int callsBeforeTheReading = 0;
        rig.Transport.AnswerFanSpeed = request =>
        {
            callsBeforeTheReading = rig.Transport.Requests.Count - calls;
            return rig.BadAnswer(request, fault);
        };

        await rig.RunCycles(2);

        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "It is not asked again.");
        Assert.AreEqual(before ? 0 : 4, callsBeforeTheReading);
        Assert.AreEqual(calls + 4, rig.Transport.Requests.Count, "The check asked twice.");
        StringAssert.Contains(
            rig.Events.OfType<RazerWatchdogCheckEvent>().Single().Message,
            "asked again after: ");
        Assert.AreEqual("ReadFailed", rig.Runtime.GetStatus().FanSpeed?.WhyNot);
        rig.AssertRunsUndisturbed();

        await rig.RunCycles(12);
        Assert.AreEqual(2, rig.Events.OfType<RazerWatchdogCheckEvent>().Count());
        rig.AssertRunsUndisturbed();
    }

    /// <summary>
    /// The answer to the fan question comes after all, when nobody waits for it any more, and meets
    /// the next question of the regular check. That is asked again, and nothing ends.
    /// </summary>
    [DataTestMethod]
    [DataRow("an exception")]
    [DataRow("another number")]
    public async Task ALateFanAnswerInTheRegularCheckChangesNothing(string fault)
    {
        await using Rig rig = new(Kind);

        // As above: no fan was asked yet, and the check is due in the cycle after the reading.
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(460);
        await rig.RunCycles(9);
        rig.Telemetry.WorkDuration = TimeSpan.Zero;
        rig.Clock.Advance(TimeSpan.FromMilliseconds(40));
        int calls = rig.Transport.Requests.Count;
        int waits = rig.Delay.Waits.Count;
        int lines = rig.Events.OfType<ProtocolExchangeEvent>().Count();
        rig.Transport.AnswerFanSpeed = request =>
        {
            rig.Transport.LateAnswer = rig.Transport.GoodFanSpeedAnswer(request);
            return rig.BadAnswer(request, fault);
        };

        await rig.RunCycles(2);

        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
        Assert.IsNull(rig.Transport.LateAnswer, "The check got it.");
        Assert.AreEqual(calls + 3, rig.Transport.Requests.Count, "Fan 1 was asked about twice.");
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMilliseconds(10) },
            rig.Delay.Waits.Skip(waits).ToArray());
        CollectionAssert.AreEqual(
            new[] { true, false, false },
            rig.Events.OfType<ProtocolExchangeEvent>()
                .Skip(lines)
                .Select(item => item.Exchange.AnswersAnotherRequest)
                .ToArray());
        Assert.AreEqual("ReadFailed", rig.Runtime.GetStatus().FanSpeed?.WhyNot);
        rig.AssertRunsUndisturbed();

        rig.Transport.AnswerFanSpeed = null;
        await rig.RunCycles(12);
        Assert.AreEqual(2, rig.Events.OfType<RazerWatchdogCheckEvent>().Count());
        Assert.IsNull(rig.Runtime.GetStatus().FanSpeed?.WhyNot, "The fans are read again.");
        rig.AssertRunsUndisturbed();
    }

    /// <summary>
    /// The counterpart: beside the reading the regular check is no more patient than without it. A
    /// question of it that the laptop refuses ends the session, be it the first one or the second
    /// one after an empty answer.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "the first question")]
    [DataRow(true, DisplayName = "the second question, after an empty answer")]
    public async Task TheSameFailureInTheRegularCheckStillLocks(bool afterAnEmptyAnswer)
    {
        await using Rig rig = new(Kind);
        await rig.RunCycles(9);

        // A question is two calls.
        int calls = rig.Transport.Requests.Count;
        if (afterAnEmptyAnswer)
        {
            rig.Transport.EmptyAnswerCallNumbers.UnionWith([calls + 1, calls + 2]);
            calls += 2;
        }

        rig.Transport.FailCallNumbers.UnionWith([calls + 1, calls + 2]);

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

        // The look came before the lock, and only its reading after it.
        Assert.IsFalse(status.StopWouldHandOver);
        _ = rig.Runtime.TryReadFanSpeed(nextCycle: null);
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

    // --- When somebody else has the gate -------------------------------------------------------

    /// <summary>
    /// The status is asked for in step with the cycles, as the app does. Each question gets the gate
    /// the moment the cycle gives it back.
    /// </summary>
    [TestMethod]
    public async Task AStatusQuestionInEveryCycleDoesNotPushTheReadingOut()
    {
        await using Rig rig = new(Kind);
        WaitingStatus question = new(rig) { InEveryCycle = true };

        // By then there has to be a number. Without one, the other cycles say nothing more.
        await rig.RunCycles(8).WaitAsync(Limit);
        question.Finish();
        Assert.IsNotNull(
            question.Answers[^1].FanSpeed?.AgeSeconds,
            "No fan speed after 8 cycles: the status questions push the reading out.");

        await rig.RunCycles(72).WaitAsync(Limit);
        question.Finish();
        Assert.AreEqual(80, question.Answers.Count);

        // Each fan is asked 15 ms after its cycle. Two seconds later that is still 15 ms too early,
        // so a fan is asked every 2.5 s. The older half of a pair is then 5 s old when the next pair
        // begins, and up to 7.5 s when that is complete. The first pair is there after cycle 6.
        double?[] ages = question.Answers
            .Skip(6)
            .Select(item => item.FanSpeed?.AgeSeconds)
            .ToArray();
        Assert.IsTrue(ages.All(age => age <= 7.5), string.Join(", ", ages));
        rig.AssertRunsUndisturbed();
    }

    [TestMethod]
    public async Task ASecondTryReadsWhenAStatusQuestionHadTheGate()
    {
        await using Rig rig = new(Kind);
        rig.RememberWhenAFanIsAsked();
        TimeSpan start = rig.Clock.MonotonicNow;
        WaitingStatus question = new(rig);

        await rig.RunCycles(1);

        Assert.AreEqual(1, question.Answers.Count);
        Assert.AreEqual(BetweenTries, rig.AskedAt.Single() - start);
    }

    /// <summary>
    /// A try does not wait, not even for a few milliseconds. Whoever waits like that can go before
    /// those who stand in line.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "after a cycle")]
    [DataRow(false, DisplayName = "after a look")]
    public async Task ATryNeverWaitsForTheGate(bool afterCycle)
    {
        await using Rig rig = new(Kind);
        TimeSpan? nextCycle = afterCycle ? rig.Clock.MonotonicNow + Period : null;

        // Once before, so that the tries below find everything loaded.
        Assert.IsTrue(rig.Runtime.TryReadFanSpeed(nextCycle));
        int asked = rig.Transport.FanSpeedRequests.Count;
        using var hasIt = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        rig.Transport.AfterRequest = _ =>
        {
            hasIt.Set();
            mayGo.Wait(Limit);
        };
        Task question = Task.Run(rig.Runtime.GetPerformanceState);
        Assert.IsTrue(hasIt.Wait(Limit));

        bool isTrying = false;
        int refused = 0;
        Thread tries = new(() =>
        {
            Volatile.Write(ref isTrying, true);
            for (int count = 0; count < 10; count++)
            {
                refused += rig.Runtime.TryReadFanSpeed(nextCycle) ? 0 : 1;
            }

            Volatile.Write(ref isTrying, false);
        })
        {
            IsBackground = true
        };
        tries.Start();
        bool waited = false;
        while (tries.IsAlive)
        {
            waited |= Volatile.Read(ref isTrying) &&
                tries.ThreadState.HasFlag(ThreadState.WaitSleepJoin);
        }

        mayGo.Set();
        await question.WaitAsync(Limit);
        Assert.IsFalse(waited, "It waited for the gate.");
        Assert.AreEqual(10, refused);
        Assert.AreEqual(asked, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task WhoeverAlreadyWaitsGoesFirst()
    {
        await using Rig rig = new(Kind);
        _ = rig.Runtime.GetPerformanceState();
        List<int> askedBefore = [];
        Thread second = new(() => rig.Runtime.GetPerformanceState()) { IsBackground = true };
        rig.Transport.AfterRequest = _ =>
        {
            if (Thread.CurrentThread == second)
            {
                askedBefore.Add(rig.Transport.FanSpeedRequests.Count);
            }
        };
        WaitingStatus question = new(rig) { BehindIt = second };
        question.DuringWait = _ => Assert.IsTrue(second.Join(Limit));

        await rig.RunCycles(1);

        Assert.AreEqual(1, question.Answers.Count);
        CollectionAssert.AreEqual(new int[6], askedBefore, "Its six questions came first.");
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>After the third try the reading is left out, and the next cycle is on time.</summary>
    [TestMethod]
    public async Task WhenTheGateIsHeldForLongerNothingIsAsked()
    {
        await using Rig rig = new(Kind);
        TimeSpan start = rig.Clock.MonotonicNow;
        List<TimeSpan> cycles = [];
        rig.Telemetry.BeforeRead = _ => cycles.Add(rig.Clock.MonotonicNow - start);
        int waits = rig.Clock.Delays.Count;
        int asked = -1;
        WaitingStatus question = new(rig) { LetsGoAtWait = 3 };
        question.DuringWait = wait =>
        {
            if (wait == 3)
            {
                asked = rig.Transport.FanSpeedRequests.Count;
            }
        };

        await rig.RunCycles(2);

        Assert.AreEqual(1, question.Answers.Count);
        Assert.AreEqual(0, asked);
        CollectionAssert.AreEqual(
            new[] { BetweenTries, BetweenTries, Period - (2 * BetweenTries) },
            rig.Clock.Delays.Skip(waits).ToArray());
        CollectionAssert.AreEqual(new[] { TimeSpan.Zero, Period }, cycles);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "The next cycle asks.");
    }

    /// <summary>15 ms until the next try, and 60 for the reading.</summary>
    [DataTestMethod]
    [DataRow(425, 0, 1, 1)]
    [DataRow(426, 0, 0, 0, DisplayName = "No time for another try")]
    [DataRow(425, 1, 1, 0, DisplayName = "The wait took longer")]
    public async Task AnotherTryNeedsTime(int cycleTakes, int longer, int waits, int asked)
    {
        await using Rig rig = new(Kind);
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(cycleTakes);
        int before = rig.Clock.Delays.Count;
        WaitingStatus question = new(rig)
        {
            DuringWait = _ => rig.Clock.Advance(TimeSpan.FromMilliseconds(longer))
        };

        await rig.RunCycles(1);

        question.Finish();
        Assert.AreEqual(waits, rig.Clock.Delays.Count - before);
        Assert.AreEqual(asked, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task WhenNoReadingIsDueThereIsNoTryAndNoWait()
    {
        await using Rig rig = new(Kind);
        await rig.RunCycles(1);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
        rig.Clock.Advance(Period);
        int waits = rig.Clock.Delays.Count;
        WaitingStatus question = new(rig);

        await rig.RunCycles(1);

        question.Finish();
        Assert.AreEqual(1, question.Answers.Count);
        Assert.AreEqual(waits, rig.Clock.Delays.Count);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "Cancelled")]
    [DataRow(false, DisplayName = "An error of the clock")]
    public async Task TheEndOfTheWaitEndsNothingElse(bool cancelled)
    {
        await using Rig rig = new(Kind);
        using var end = new CancellationTokenSource();
        int waits = 0;
        WaitingStatus question = new(rig) { LetsGoAtWait = int.MaxValue };
        question.DuringWait = _ =>
        {
            waits++;
            if (!cancelled)
            {
                throw new InvalidOperationException("injected clock error");
            }

            end.Cancel();
        };

        await rig.Runtime.RunScheduledAsync(end.Token, maximumCycles: 1);

        // The question had the gate all the time.
        question.Finish();
        question.DuringWait = null;
        Assert.AreEqual(1, waits);
        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);

        // The session is still there, and a new loop goes on with it.
        await rig.RunCycles(14);
        Assert.IsTrue(rig.Transport.FanSpeedRequests.Count > 0);
        rig.AssertRunsUndisturbed();
    }

    /// <summary>
    /// The end of the service has begun, but its stop still waits for its turn behind the question.
    /// Then there is no further try and no further wait.
    /// </summary>
    [TestMethod]
    public async Task OnceTheEndOfTheServiceHasBegunThereIsNoFurtherTry()
    {
        await using Rig rig = new(Kind);
        Task? end = null;
        int waits = 0;
        WaitingStatus question = new(rig) { LetsGoAtWait = int.MaxValue };
        question.DuringWait = _ =>
        {
            waits++;
            end ??= rig.Runtime.DisposeAsync().AsTask();
        };

        await rig.RunCycles(1);

        Assert.IsNotNull(end);
        Assert.IsFalse(end.IsCompleted, "The stop has not had its turn yet.");
        question.Finish();
        await end.WaitAsync(Limit);
        Assert.AreEqual(1, waits);
        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
        Assert.AreEqual(0, rig.Lock.Saved.Count);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
    }

    /// <summary>Given back twice, two could have it at once. Not given back, nobody could.</summary>
    [DataTestMethod]
    [DataRow("read")]
    [DataRow("the reading fails")]
    [DataRow("too late after the wait")]
    [DataRow("never free")]
    [DataRow("cancelled")]
    public async Task TheGateIsGivenBackExactlyOnce(string wayOut)
    {
        await using Rig rig = new(Kind);
        using var end = new CancellationTokenSource();
        WaitingStatus question = new(rig);
        switch (wayOut)
        {
            case "the reading fails":
                rig.Transport.AnswerFanSpeed = _ => throw new IOException("injected");
                break;
            case "too late after the wait":
                question.DuringWait = _ => rig.Clock.Advance(TimeSpan.FromMilliseconds(450));
                break;
            case "never free":
                question.LetsGoAtWait = int.MaxValue;
                break;
            case "cancelled":
                question.LetsGoAtWait = int.MaxValue;
                question.DuringWait = _ => end.Cancel();
                break;
        }

        await rig.Runtime.RunScheduledAsync(end.Token, maximumCycles: 1);

        question.Finish();
        using var hasIt = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        rig.Transport.AfterRequest = _ =>
        {
            hasIt.Set();
            mayGo.Wait(Limit);
        };
        Task first = Task.Run(rig.Runtime.GetPerformanceState);
        Assert.IsTrue(hasIt.Wait(Limit), "It is free.");
        Task second = Task.Run(rig.Runtime.GetStatus);
        await Task.Delay(100);
        Assert.IsFalse(second.IsCompleted, "Only one can have it.");
        mayGo.Set();
        await first.WaitAsync(Limit);
        await second.WaitAsync(Limit);
    }

    /// <summary>
    /// The cycle was good, but before the reading had its turn a stop had one, and the laptop has
    /// the fans.
    /// </summary>
    [TestMethod]
    public async Task AfterAStopBetweenTheCycleAndTheReadingNothingIsAsked()
    {
        await using Rig rig = new(Kind);
        _ = rig.Runtime.TryReadFanSpeed(rig.Clock.MonotonicNow + Period);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "Without a stop it is asked.");
        rig.Clock.Advance(TimeSpan.FromSeconds(3));

        _ = await rig.Runtime.StopThermalControlAsync();
        _ = rig.Runtime.TryReadFanSpeed(rig.Clock.MonotonicNow + Period);

        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>While one of them is on, the loop reads. A look of the app adds nothing.</summary>
    [TestMethod]
    public async Task NothingIsAskedByALookWhileFanControlIsOn()
    {
        await using Rig rig = new(Kind);

        _ = rig.Runtime.LookAtPerformanceState();

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task NothingIsAskedByAQuestionForThePerformanceStateWhileFanControlIsOn()
    {
        await using Rig rig = new(Kind);

        _ = rig.Runtime.GetPerformanceState();

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>So it does not get as far as the fans.</summary>
    [TestMethod]
    public async Task InAFaultTheQuestionForThePerformanceStateIsRefused()
    {
        await using Rig rig = new(Kind);
        rig.Transport.FailWriteNumbers.UnionWith(
            Enumerable.Range(rig.Transport.WriteCount + 1, 20));
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);

        Assert.ThrowsException<InvalidOperationException>(
            () => rig.Runtime.GetPerformanceState());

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

    /// <summary>
    /// Somebody asks for the status while a cycle runs. So the question waits, gets the gate the
    /// moment the cycle gives it back, and keeps it until the loop waits.
    /// </summary>
    private sealed class WaitingStatus
    {
        private readonly Rig _rig;
        private readonly ManualResetEventSlim _mayGo = new();
        private Thread? _thread;
        private int _waits;

        internal WaitingStatus(Rig rig)
        {
            _rig = rig;

            // Once before, so that the question later waits for nothing but its turn.
            _ = rig.Runtime.GetStatus();
            rig.Telemetry.DuringRead = _ => Ask();
            rig.Clock.BeforeDelay = OnWait;

            rig.LetGo = _mayGo.Set;

            // The status needs the time of day, and has the gate then.
            rig.Clock.BeforeTimeOfDay = () =>
            {
                if (Thread.CurrentThread == _thread)
                {
                    _ = _mayGo.Wait(Limit);
                }
            };
        }

        /// <summary>Otherwise only in the next one.</summary>
        internal bool InEveryCycle { get; init; }

        /// <summary>At which wait of the loop after the cycle it gives the gate back.</summary>
        internal int LetsGoAtWait { get; set; } = 1;

        /// <summary>Starts right after it, and waits behind it.</summary>
        internal Thread? BehindIt { get; init; }

        /// <summary>
        /// Runs at each wait of the loop while it is there, after it may have let go. The number of
        /// the wait begins with 1.
        /// </summary>
        internal Action<int>? DuringWait { get; set; }

        internal List<RuntimeStatus> Answers { get; } = [];

        internal void Finish()
        {
            if (_thread is not { } thread)
            {
                return;
            }

            _mayGo.Set();
            Assert.IsTrue(thread.Join(Limit));
            _thread = null;
        }

        private void Ask()
        {
            if (_thread is not null)
            {
                // The sensors are read twice in a cycle that confirms the GPU limits.
                return;
            }

            if (!InEveryCycle)
            {
                _rig.Telemetry.DuringRead = null;
            }

            _waits = 0;
            _mayGo.Reset();
            _thread = new Thread(() => Answers.Add(_rig.Runtime.GetStatus()))
            {
                IsBackground = true
            };
            StartAndLetWait(_thread);
            if (BehindIt is { } second)
            {
                StartAndLetWait(second);
            }
        }

        private void OnWait()
        {
            if (_thread is null)
            {
                return;
            }

            int wait = ++_waits;
            if (wait == LetsGoAtWait)
            {
                Finish();
            }

            DuringWait?.Invoke(wait);
        }

        private static void StartAndLetWait(Thread thread)
        {
            thread.Start();
            Assert.IsTrue(SpinWait.SpinUntil(
                () => thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                Limit));
        }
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
                new RazerRuntimeHardwareController(new RazerClient(
                    Transport,
                    new SequentialTransactionIdSource(),
                    Delay)),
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

        /// <summary>The waits of the client. They take no time here.</summary>
        internal RecordingFanObservationDelay Delay { get; } = new();

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SavedLock Lock { get; } = new();

        /// <summary>Everything since the start was over.</summary>
        internal List<RuntimeEvent> Events { get; } = [];

        internal List<TimeSpan> AskedAt { get; } = [];

        /// <summary>Has a question give the gate back, so that a failed test can end.</summary>
        internal Action? LetGo { get; set; }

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

        internal void AnswerFansAfter(int milliseconds) => Transport.AnswerFanSpeed = request =>
        {
            Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            return Transport.GoodFanSpeedAnswer(request);
        };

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
            LetGo?.Invoke();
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
