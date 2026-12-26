using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Runtime;
using static BladeControl.Runtime.Tests.FixedLoopTests;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A laptop that is slow to wake does not answer when Dynamic or Fixed gives the fans back. The
/// service then tries again by itself for a while, and says why Dynamic ended.
/// </summary>
/// <remarks>
/// Everything goes the way of the app and the command line, with the real loop. Between two tries
/// it waits until the test lets it go on.
/// </remarks>
public abstract class AfterWakingCases
{
    private protected const string ByItself = "BladeControl tried again by itself. ";

    private protected const string Interrupted2Min = "BladeControl was interrupted for 2 min. ";

    /// <summary>The tries 2, 4 and so on up to 14 seconds after the ending.</summary>
    private protected const int AllTries = 7;

    private protected static readonly TimeSpan TwoMinutes = TimeSpan.FromMinutes(2);

    private protected static readonly RuntimeState[] OnlyFaulted = [RuntimeState.Faulted];

    private protected abstract SessionKind Kind { get; }

    // --- The laptop answers late, or never -----------------------------------------------------

    [DataTestMethod]
    [DataRow("a reading")]
    [DataRow("the regular check")]
    public async Task ALaptopThatAnswersLateGetsItsFansBackWithoutAPress(string cut)
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig, cut);
        string failure = await AssertNotConfirmed(rig);
        StringAssert.StartsWith(failure, $"{Interrupted2Min}{Kind.Name} ended, but ");
        int writes = rig.Transport.WriteCount;
        TimeSpan ended = rig.Time.MonotonicNow;

        await rig.Cycle(3);

        Assert.AreEqual(1, rig.Loops, "It goes on trying.");
        Assert.AreEqual(writes + 3, rig.Transport.WriteCount, "Each try is one write.");
        Assert.AreEqual(TimeSpan.FromSeconds(6), rig.Time.MonotonicNow - ended);
        Assert.AreEqual(failure, await AssertNotConfirmed(rig), "The reason stays the first one.");
        Assert.AreEqual(3, LinesOfTries(rig).Length);

        Answer(rig);
        await rig.Cycle();

        await AssertOverAndFree(rig);
        Assert.AreEqual(4, LinesOfTries(rig).Length);
        Assert.AreEqual(1, rig.LoopsStarted, "The loop that ran before did it.");
    }

    [TestMethod]
    public async Task ALaptopThatNeverAnswersEndsTheTriesAndALaterStopTriesAgain()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        string failure = await AssertNotConfirmed(rig);
        int writes = rig.Transport.WriteCount;

        await RunOut(rig);

        Assert.AreEqual(writes + AllTries, rig.Transport.WriteCount);
        Assert.AreEqual(failure, await AssertNotConfirmed(rig));

        StopThermalControlResultDto stop = await Stop(rig);

        Assert.IsFalse(stop.Succeeded);
        Assert.AreEqual(writes + AllTries + 1, rig.Transport.WriteCount, "One request is one try.");
        Assert.AreEqual(1, rig.LoopsStarted);
        Assert.AreEqual(0, rig.Loops);

        Answer(rig);
        Assert.IsTrue((await Stop(rig)).Succeeded);
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// Awake for one second in thirty. A night of that is one try in each slice, and the one that
    /// the laptop answers ends them.
    /// </summary>
    [TestMethod]
    public async Task AwakeForOneSecondInThirtyTheTriesGoOnInEachSlice()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        int writes = rig.Transport.WriteCount;
        TimeSpan ended = rig.Time.MonotonicNow;
        rig.Time.Nap(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(29));

        await rig.Cycle(40);

        Assert.IsTrue(rig.Time.MonotonicNow - ended > TimeSpan.FromMinutes(19));
        Assert.AreEqual(writes + 40, rig.Transport.WriteCount);
        Assert.AreEqual(1, rig.Loops);
        _ = await AssertNotConfirmed(rig);

        Answer(rig);
        await rig.Cycle();

        rig.Time.Nap(TimeSpan.FromDays(1), TimeSpan.Zero);
        await AssertOverAndFree(rig);
    }

    /// <summary>The 15 seconds begin again when a later standstill is over.</summary>
    [TestMethod]
    public async Task ALaterStandstillLetsTheTriesGoOn()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        int writes = rig.Transport.WriteCount;
        await rig.Cycle(5);

        rig.Time.Pause(TimeSpan.FromHours(1));
        await RunOut(rig);

        Assert.AreEqual(writes + 5 + AllTries, rig.Transport.WriteCount);
        _ = await AssertNotConfirmed(rig);
    }

    /// <summary>
    /// Tries that have run out are over. Hours later another program may have the fans, and
    /// nobody asked BladeControl to write.
    /// </summary>
    [TestMethod]
    public async Task TriesThatHaveRunOutDoNotBeginAgainAfterALaterPause()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        await RunOut(rig);
        int calls = rig.Transport.Requests.Count;
        rig.Time.Pause(TimeSpan.FromHours(1));
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Answer(rig);

        _ = await AssertNotConfirmed(rig);
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        _ = await AssertNotConfirmed(rig);

        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(1, rig.LoopsStarted);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "The laptop was not asked.");
        Assert.IsTrue((await Stop(rig)).Succeeded);
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// A mode change ends it between two cycles. Its loop notices with the next one and goes over
    /// to trying. The mode that was just chosen is the one that stays.
    /// </summary>
    [TestMethod]
    public async Task AnEndBetweenTwoCyclesIsTriedAgainByTheSameLoop()
    {
        await using Rig rig = await Running();
        rig.Time.Pause(TwoMinutes);
        await rig.Cycle(2);
        rig.Telemetry.DuringRead = _ =>
        {
            rig.Telemetry.DuringRead = null;
            StaySilent(rig);
            throw new IOException("injected sensor failure");
        };
        _ = Answered(await rig.Ask(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Silent", null, null)));
        _ = await AssertNotConfirmed(rig);

        // The first is the cycle that notices.
        await rig.Cycle(2);
        Assert.AreEqual(1, LinesOfTries(rig).Length);
        Answer(rig);
        await rig.Cycle();

        await AssertOverAndFree(rig, RazerPerformanceMode.Silent);
        Assert.AreEqual(1, rig.LoopsStarted);
    }

    // --- What the user asked for and a pause cut -----------------------------------------------

    /// <summary>
    /// The answer to the press is the one of today. After it the service goes on by itself, and
    /// reads of the app are not refused meanwhile.
    /// </summary>
    [TestMethod]
    public async Task AStopThatAPauseCutsIsTriedAgain()
    {
        await using Rig rig = await Running();
        SleepAtWrite(rig, 1);

        StopThermalControlResultDto stop = await Stop(rig);

        Assert.IsTrue(stop.SessionWasActive);
        Assert.IsFalse(stop.Succeeded);
        _ = await AssertNotConfirmed(rig);
        Assert.AreEqual(1, rig.Loops);
        Assert.AreEqual(1, rig.MostLoops);
        int writes = rig.Transport.WriteCount;
        List<RuntimeState> seen = [];
        rig.Transport.AfterRequest = _ =>
        {
            seen.Add(rig.Runtime.State);
            FailThisCall(rig);
        };

        await rig.Cycle(2);

        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        CollectionAssert.AreEqual(OnlyFaulted, seen.Distinct().ToArray());
        Answer(rig);
        await rig.Cycle();
        await AssertOverAndFree(rig);
        await AssertTheUserEndedIt(rig);
    }

    // --- Real trouble: nobody tries by itself --------------------------------------------------

    /// <summary>Also not for Fixed, which heat ends without a lock.</summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true, DisplayName = "right after a pause")]
    public async Task AfterHeatNobodyTriesByItself(bool afterAPause)
    {
        await using Rig rig = await Running();
        if (afterAPause)
        {
            rig.Time.Pause(TwoMinutes);
        }

        rig.Cpu = 100;
        await rig.Cycle(9);
        StaySilent(rig);
        await rig.Cycle();

        await rig.AssertNoLoopIsLeft();
        RuntimeStatusDto status = await rig.Status();
        bool locks = !Kind.IsFixed;
        Assert.AreEqual("Faulted", status.State);
        Assert.AreEqual(locks, status.EmergencyStatus is not null, status.EmergencyStatus);
        Assert.IsTrue(status.StopWouldHandOver);
        Assert.AreEqual(locks ? 1 : 0, rig.SavedLocks.Count);
        int writes = rig.Transport.WriteCount;

        Assert.IsFalse((await Stop(rig)).Succeeded);

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(1, rig.LoopsStarted);
        Answer(rig);
        _ = await Stop(rig);
        status = await rig.Status();
        Assert.AreEqual(Kind.StateAfterHeat.ToString(), status.State);
        Assert.AreEqual(locks, status.EmergencyStatus is not null, status.EmergencyStatus);
        rig.Cpu = 50;
        Assert.AreEqual(!locks, (await rig.Press(Kind.Name)).Succeeded, "Only a lock stays.");
        Assert.AreEqual(0, LinesOfTries(rig).Length);
    }

    /// <summary>A clock that was changed locks nothing either, but the laptop did not sleep.</summary>
    [TestMethod]
    public async Task AfterAChangeOfTheClockNobodyTriesByItself()
    {
        await using Rig rig = await Running();
        rig.Telemetry.DuringRead = _ =>
        {
            rig.Telemetry.DuringRead = null;
            rig.Time.ClockChange = TimeSpan.FromHours(1);
            StaySilent(rig);
        };

        await rig.Cycle();

        await rig.AssertNoLoopIsLeft();
        StringAssert.StartsWith(
            await AssertNotConfirmed(rig),
            "The computer's clock was changed. ");
        Answer(rig);
        Assert.IsTrue((await Stop(rig)).Succeeded);
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// What a pause left behind is over once the laptop has the fans. A Stop that fails later has
    /// nothing to do with it.
    /// </summary>
    [TestMethod]
    public async Task ALaterStopThatFailsIsOneTry()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        Answer(rig);
        await rig.Cycle();
        _ = Answered(await rig.Press(Kind.Name));
        await rig.Cycle(40);
        StaySilent(rig);

        Assert.IsFalse((await Stop(rig)).Succeeded);

        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual("Faulted", (await rig.Status()).State);
        Assert.AreEqual(1, LinesOfTries(rig).Length);
    }

    /// <summary>What is started after a try that worked belongs to the user.</summary>
    [TestMethod]
    public async Task ATryThatWorkedDoesNotTouchWhatComesAfterIt()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        Answer(rig);
        await rig.Cycle();
        await rig.AssertNothingIsOn();
        _ = Answered(await rig.Press(Kind.Name));
        int lines = LinesOfTries(rig).Length;

        await rig.Cycle(40);

        Assert.AreEqual(1, rig.Loops);
        Assert.AreEqual(1, rig.MostLoops);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone2FanMode);
        Assert.AreEqual(lines, LinesOfTries(rig).Length);
    }

    // --- A press between two tries, or during one ----------------------------------------------

    /// <summary>In a fault only a Stop is taken. The others write nothing and stop nothing.</summary>
    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    [DataRow("Firmware")]
    public async Task APressBetweenTwoTriesIsRefusedAndTheTriesGoOn(string press)
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        string failure = await AssertNotConfirmed(rig);
        await rig.Cycle();
        int writes = rig.Transport.WriteCount;

        RuntimeIpcResponse response = await InTime(rig.Press(press));

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(failure, response.Error);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(1, rig.LoopsStarted, "The same loop goes on.");
        await rig.Cycle();
        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
        Answer(rig);
        await rig.Cycle();
        await AssertOverAndFree(rig);
        Assert.AreEqual(1, rig.MostLoops);
    }

    /// <summary>A Stop is a try of its own. It does not make the time for the others longer.</summary>
    [TestMethod]
    public async Task AStopBetweenTwoTriesTriesAtOnceAndTheOthersGoOn()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        int writes = rig.Transport.WriteCount;
        await rig.Cycle();

        StopThermalControlResultDto stop = await InTime(Stop(rig));

        Assert.IsTrue(stop.SessionWasActive);
        Assert.IsFalse(stop.Succeeded);
        Assert.AreEqual("FAN AUTO RESTORATION FAILED", stop.Message);
        Assert.AreEqual("FAN AUTO RESTORATION FAILED", stop.FinalStatus.LastFailureReason);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        Assert.AreEqual(1, rig.Loops);
        await RunOut(rig);
        Assert.AreEqual(writes + AllTries + 1, rig.Transport.WriteCount);
        Assert.AreEqual(1, rig.MostLoops);
    }

    [TestMethod]
    public async Task AStopThatTheLaptopAnswersEndsTheTries()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        await rig.Cycle();
        Answer(rig);

        Assert.IsTrue((await InTime(Stop(rig))).Succeeded);

        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(1, LinesOfTries(rig).Length);
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// A Stop waits for the try that is running, and that try never waits for the Stop.
    /// </summary>
    [DataTestMethod]
    [DataRow("Stop", false)]
    [DataRow("Stop", true, DisplayName = "Stop, and the laptop answers that try")]
    [DataRow("Dynamic", false)]
    [DataRow("Fixed", false)]
    [DataRow("Firmware", false)]
    public async Task APressDuringATryNeverWaitsForEver(string press, bool answers)
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        string failure = await AssertNotConfirmed(rig);
        int writes = rig.Transport.WriteCount;

        RuntimeIpcResponse response = await rig.PressDuringATry(press, then: () =>
        {
            if (answers)
            {
                Answer(rig);
            }
        });

        Assert.AreEqual(1, rig.MostLoops);
        if (press != "Stop")
        {
            Assert.IsFalse(response.Succeeded);
            Assert.AreEqual(failure, response.Error);
        }
        else if (answers)
        {
            var stop = (StopThermalControlResultDto)Answered(response);
            Assert.AreEqual("No thermal-control session was active.", stop.Message);
            await AssertOverAndFree(rig);
            return;
        }
        else
        {
            Assert.IsFalse(((StopThermalControlResultDto)Answered(response)).Succeeded);
            Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        }

        await rig.Ready();
        Assert.AreEqual(1, rig.Loops);
        Answer(rig);
        await rig.Cycle();
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// The fault is not over yet, so Dynamic is refused and nothing starts later. The try gives the
    /// fans back, and the next press starts Dynamic.
    /// </summary>
    [TestMethod]
    public async Task DynamicPressedDuringATryThatTheLaptopAnswersIsRefusedAndTheNextPressStartsIt()
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);

        string failure = await AssertNotConfirmed(rig);

        RuntimeIpcResponse response =
            await rig.PressDuringATry("Dynamic", then: () => Answer(rig));

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(failure, response.Error);
        await AssertOverAndFree(rig);
        Assert.AreEqual(1, rig.LoopsStarted);
        _ = Answered(await rig.PressDynamic());
        await rig.Cycle(20);
        Assert.AreEqual("Running", (await rig.Status()).State);
        Assert.AreEqual(1, rig.Loops);
        Assert.AreEqual(1, rig.MostLoops);
        Assert.AreEqual(1, LinesOfTries(rig).Length);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone2FanMode);
    }

    // --- The end of the service ----------------------------------------------------------------

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true, DisplayName = "after Windows asked it to stop")]
    public async Task TheEndOfTheServiceIsOneMoreTryAndStartsNoLoop(bool wasAsked)
    {
        Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        await rig.Cycle();
        int writes = rig.Transport.WriteCount;
        if (wasAsked)
        {
            rig.ServiceStops.Cancel();
        }

        await rig.Dispatcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.Loops);

        // A Stop can still be on its way then. It is a request like any other, and no more.
        Assert.IsFalse((await Stop(rig)).Succeeded);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        await rig.Runtime.DisposeAsync();

        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(1, rig.LoopsStarted);
    }

    // --- Helpers -------------------------------------------------------------------------------

    private protected async Task<Rig> Running()
    {
        Rig rig = new();
        rig.Telemetry.StampsBeforeReading = true;
        _ = Answered(await rig.Press(Kind.Name));
        await rig.Cycle(2);
        Assert.AreEqual(1, rig.Loops);
        return rig;
    }

    /// <summary>The laptop sleeps for two minutes and does not answer when it wakes.</summary>
    private protected static async Task EndWithoutAnAnswer(Rig rig, string cut = "a reading")
    {
        if (cut == "a reading")
        {
            rig.Telemetry.DuringRead = _ =>
            {
                rig.Telemetry.DuringRead = null;
                rig.Time.Pause(TwoMinutes);
                StaySilent(rig);
            };
        }
        else
        {
            // On a cool laptop nothing else asks it anything.
            rig.Transport.AfterRequest = _ =>
            {
                rig.Time.Pause(TwoMinutes);
                StaySilent(rig);
                FailThisCall(rig);
            };
        }

        for (int cycle = 0; cycle < 20 && rig.Runtime.State != RuntimeState.Faulted; cycle++)
        {
            await rig.Cycle();
        }
    }

    /// <summary>Lets the loop go on until it ends.</summary>
    private protected static async Task RunOut(Rig rig)
    {
        for (int wait = 0; wait < 20 && rig.Loops > 0; wait++)
        {
            await rig.Cycle();
        }

        Assert.AreEqual(0, rig.Loops, "The tries end.");
    }

    private protected static void StaySilent(Rig rig) =>
        rig.Transport.AfterRequest = _ => FailThisCall(rig);

    private protected static void FailThisCall(Rig rig) =>
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count);

    private protected static void Answer(Rig rig)
    {
        rig.Transport.AfterRequest = null;
        rig.Transport.FailCallNumbers.Clear();
    }

    /// <summary>
    /// The laptop falls asleep in one write, counted from now, and does not answer any more.
    /// </summary>
    private protected static void SleepAtWrite(Rig rig, int number)
    {
        int writes = 0;
        rig.Transport.AfterRequest = packet =>
        {
            if (IsWrite(packet) && ++writes == number)
            {
                FallAsleepForGood(rig);
            }
        };
    }

    /// <summary>The same in the first read after so many writes.</summary>
    private protected static void SleepInTheReadAfter(Rig rig, int writes)
    {
        int written = 0;
        rig.Transport.AfterRequest = packet =>
        {
            if (IsWrite(packet))
            {
                written++;
            }
            else if (written == writes)
            {
                FallAsleepForGood(rig);
            }
        };
    }

    private static void FallAsleepForGood(Rig rig)
    {
        rig.Time.Pause(TwoMinutes);
        StaySilent(rig);
        FailThisCall(rig);
    }

    private protected static bool IsWrite(RazerPacket packet) => packet.CommandId is
        RazerCommands.SetFanRpmCommandId or
        RazerCommands.WriteBackPerformanceAndFanModeCommandId or
        RazerCommands.WriteBackPerformanceLevelCommandId;

    private protected static Task<T> InTime<T>(Task<T> task) =>
        task.WaitAsync(TimeSpan.FromSeconds(30));

    private protected static async Task<StopThermalControlResultDto> Stop(Rig rig) =>
        (StopThermalControlResultDto)Answered(await rig.PressStop());

    private protected static string[] LinesOfTries(Rig rig) => rig.Runtime.GetStatus().RecentEvents
        .OfType<SessionStoppedEvent>()
        .Select(item => item.Message)
        .Where(message => message.StartsWith(ByItself, StringComparison.Ordinal))
        .ToArray();

    /// <summary>A fault without a lock, which a Stop can end.</summary>
    /// <returns>What the status says about it.</returns>
    private protected static async Task<string> AssertNotConfirmed(Rig rig)
    {
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("Faulted", status.State);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsNull(status.CurrentProfile);
        Assert.IsTrue(status.StopWouldHandOver);
        Assert.AreEqual(0, rig.SavedLocks.Count);
        return status.LastFailureReason!;
    }

    /// <summary>The laptop has the fans, nothing started by itself, and everything works.</summary>
    private protected async Task AssertOverAndFree(Rig rig, RazerPerformanceMode? mode = null)
    {
        await rig.AssertNothingIsOn();
        RuntimeStatusDto status = await rig.Status();
        Assert.IsNull(status.LastFailureReason);
        Assert.IsFalse(status.StopWouldHandOver);
        Assert.AreEqual(mode ?? RazerPerformanceMode.Balanced, rig.Transport.Zone1Mode);
        Assert.AreEqual(mode ?? RazerPerformanceMode.Balanced, rig.Transport.Zone2Mode);
        Assert.AreEqual(0, rig.SavedLocks.Count);
        int writes = rig.Transport.WriteCount;
        Assert.IsTrue((await Stop(rig)).Succeeded);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.Loops);
    }

    /// <summary>Then neither field names an ending.</summary>
    private protected static async Task AssertTheUserEndedIt(Rig rig)
    {
        RuntimeStatusDto status = await rig.Status();
        Assert.IsNull(status.DynamicEnding);
        Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class AfterWakingTests : AfterWakingCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    /// <summary>The start fails with the answer of today, and nothing starts it once more.</summary>
    [TestMethod]
    public async Task AStartThatAPauseCutsIsTriedAgainToGiveTheFansBack()
    {
        await using Rig rig = new();

        // The first two writes take the fans, and the third is the first speed.
        SleepAtWrite(rig, 3);

        RuntimeIpcResponse response = await rig.PressDynamic();

        Assert.IsFalse(response.Succeeded);
        StringAssert.StartsWith(response.Error, "Manual baseline entry failed: ");
        StringAssert.StartsWith(await AssertNotConfirmed(rig), Interrupted2Min);
        Assert.AreEqual(1, rig.Loops);
        int writes = rig.Transport.WriteCount;
        await rig.Cycle(2);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        Answer(rig);
        await rig.Cycle();
        await AssertOverAndFree(rig);
        await AssertTheUserEndedIt(rig);
        Assert.AreEqual(1, rig.LoopsStarted);
    }

    // --- When and why Dynamic ended ------------------------------------------------------------

    [DataTestMethod]
    [DataRow("a reading is cut")]
    [DataRow("the laptop has the fans")]
    public async Task EveryStatusSaysWhenAndWhyAPauseEndedDynamic(string what)
    {
        await using Rig rig = await Running();
        Assert.IsNull((await rig.Status()).DynamicEnding);
        if (what == "a reading is cut")
        {
            rig.Telemetry.DuringRead = _ =>
            {
                rig.Telemetry.DuringRead = null;
                rig.Time.Pause(TwoMinutes);
            };
            await rig.Cycle();
        }
        else
        {
            rig.Time.Pause(TwoMinutes);
            rig.Transport.Zone1FanMode = RazerFanMode.Auto;
            rig.Transport.Zone2FanMode = RazerFanMode.Auto;
            await rig.Cycle();
        }

        await rig.AssertNothingIsOn();
        var ending = new DynamicEnding(rig.Time.UtcNow, "Pause");
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(ending, status.DynamicEnding);
        Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
        Assert.AreEqual(ending, (await Stop(rig)).FinalStatus.DynamicEnding);
        Assert.AreEqual(
            ending,
            ((RuntimeEventBatchDto)Answered(await rig.Ask(
                RuntimeIpcOperation.GetRuntimeEvents,
                new GetRuntimeEventsRequest(0)))).Status.DynamicEnding);
        string sent = RuntimeIpcDispatcher.SerializeResponse(
            await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));
        using JsonDocument document = JsonDocument.Parse(sent);
        JsonElement field = document.RootElement.GetProperty("Data").GetProperty("DynamicEnding");
        CollectionAssert.AreEqual(
            new[] { "EndedAt", "EndedBecause" },
            field.EnumerateObject().Select(item => item.Name).ToArray());
        Assert.AreEqual(ending.EndedAt, field.GetProperty("EndedAt").GetDateTimeOffset());
        Assert.AreEqual("Pause", field.GetProperty("EndedBecause").GetString());
    }

    /// <summary>It names the ending, not the last try, and a Stop that helps does not change it.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "a try of its own works")]
    [DataRow(true, DisplayName = "a Stop works")]
    public async Task TheEndingStaysWhileTheTriesGoOn(bool byAStop)
    {
        await using Rig rig = await Running();
        await EndWithoutAnAnswer(rig);
        var ending = new DynamicEnding(rig.Time.UtcNow, "Pause");
        Assert.AreEqual(ending, (await rig.Status()).DynamicEnding);
        await rig.Cycle(2);
        Assert.AreEqual(ending, (await rig.Status()).DynamicEnding);
        Answer(rig);
        if (byAStop)
        {
            _ = await Stop(rig);
        }
        else
        {
            await rig.Cycle();
        }

        await rig.AssertNothingIsOn();
        Assert.AreEqual(ending, (await rig.Status()).DynamicEnding);
    }

    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    [DataRow("Firmware")]
    public async Task TheNextOneThatWorksClearsTheEnding(string press)
    {
        await using Rig rig = await Running();
        rig.Telemetry.DuringRead = _ =>
        {
            rig.Telemetry.DuringRead = null;
            rig.Time.Pause(TwoMinutes);
        };
        await rig.Cycle();
        await rig.AssertNothingIsOn();
        rig.Cpu = 91;
        _ = await rig.PressFixed(2000, 2600);
        Assert.IsNotNull((await rig.Status()).DynamicEnding, "A refused Fixed changes nothing.");
        rig.Cpu = 50;

        _ = Answered(await rig.Press(press));

        Assert.IsNull((await rig.Status()).DynamicEnding);
    }

    [TestMethod]
    public async Task AnEndThatTheUserOrAnEmergencyBroughtIsNoEndingByItself()
    {
        await using Rig rig = await Running();
        _ = await Stop(rig);
        Assert.IsNull((await rig.Status()).DynamicEnding);

        _ = Answered(await rig.PressDynamic());
        await rig.Ready();
        rig.Cpu = 100;
        await rig.Cycle(10);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("EmergencyHandoff", status.State);
        Assert.IsNull(status.DynamicEnding);
    }
}

/// <summary>With a watched Fixed.</summary>
[TestClass]
public sealed class FixedAfterWakingTests : AfterWakingCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;

    private const string TheFirstSpeed = "the first speed";

    private const string ANewSpeed = "a new speed";

    private const string Firmware = "Firmware";

    /// <summary>
    /// A pause cuts a press at or after its first write, and the laptop stays silent. The fans may
    /// be held then and nobody watches them, so it ends like a Stop that was cut.
    /// </summary>
    /// <param name="write">
    /// The write in which the laptop falls asleep, or 0 for the read after all of them.
    /// </param>
    [DataTestMethod]
    [DataRow(TheFirstSpeed, 1)]
    [DataRow(TheFirstSpeed, 2)]
    [DataRow(TheFirstSpeed, 3)]
    [DataRow(TheFirstSpeed, 0)]
    [DataRow(ANewSpeed, 1)]
    [DataRow(ANewSpeed, 2)]
    [DataRow(ANewSpeed, 0)]
    [DataRow(Firmware, 1)]
    [DataRow(Firmware, 2)]
    [DataRow(Firmware, 0)]
    public async Task APressThatAPauseCutsIsTriedAgain(string press, int write)
    {
        foreach (bool answersLater in new[] { true, false })
        {
            await using Rig rig = await Before(press);
            if (write > 0)
            {
                SleepAtWrite(rig, write);
            }
            else
            {
                // The first speed also takes both fans.
                SleepInTheReadAfter(rig, press == TheFirstSpeed ? 4 : 2);
            }

            await PressAndFail(rig, press);

            string failure = await AssertNotConfirmed(rig);
            StringAssert.StartsWith(failure, $"{Interrupted2Min}Fixed ended, but ");
            FixedProtection ended = await AssertOnlyANewSpeedNamesThePause(rig, press);
            Assert.AreEqual(1, rig.Loops, "BladeControl tries by itself.");
            int writes = rig.Transport.WriteCount;
            if (answersLater)
            {
                await rig.Cycle(2);
                Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
                Assert.AreEqual(failure, await AssertNotConfirmed(rig));
                Answer(rig);
                await rig.Cycle();
            }
            else
            {
                await RunOut(rig);
                Assert.AreEqual(writes + AllTries, rig.Transport.WriteCount);
                Assert.AreEqual(failure, await AssertNotConfirmed(rig));
                Assert.IsFalse((await Stop(rig)).Succeeded);
                Assert.AreEqual(0, rig.Loops);
                Answer(rig);
                Assert.IsTrue((await Stop(rig)).Succeeded);
            }

            await AssertOverAndFree(rig);
            Assert.AreEqual(ended, await rig.Protection());
            Assert.AreEqual(1, rig.MostLoops);
        }
    }

    /// <summary>
    /// The new speed and the first write of the way back fail, and then the laptop answers: both
    /// fans are held. A Fixed without a confirmed speed is not watched, so it ends all the same.
    /// </summary>
    [DataTestMethod]
    [DataRow(TheFirstSpeed, 3)]
    [DataRow(ANewSpeed, 1)]
    public async Task ACutSpeedThatLeavesBothFansInManualIsTriedAgain(string press, int speedWrite)
    {
        await using Rig rig = await Before(press);
        int writes = 0;
        rig.Transport.AfterRequest = packet =>
        {
            if (!IsWrite(packet))
            {
                return;
            }

            writes++;
            if (writes == speedWrite)
            {
                rig.Time.Pause(TwoMinutes);
            }

            if (writes == speedWrite || writes == speedWrite + 1)
            {
                FailThisCall(rig);
            }
        };

        await PressAndFail(rig, press);

        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone2FanMode);
        StringAssert.StartsWith(
            await AssertNotConfirmed(rig),
            $"{Interrupted2Min}Fixed ended, but ");
        _ = await AssertOnlyANewSpeedNamesThePause(rig, press);
        Assert.AreEqual(1, rig.Loops, "BladeControl tries by itself.");
        await rig.Cycle();
        await AssertOverAndFree(rig);
    }

    /// <summary>Only a Firmware that left both fans in Manual leaves a Fixed that is watched.</summary>
    [TestMethod]
    public async Task AFirmwareThatAPauseCutsAndThatLeavesBothFansLeavesFixedWatched()
    {
        await using Rig rig = await Before(Firmware);
        rig.Transport.AfterRequest = packet =>
        {
            if (IsWrite(packet))
            {
                rig.Transport.AfterRequest = null;
                rig.Time.Pause(TwoMinutes);
                FailThisCall(rig);
            }
        };

        await PressAndFail(rig, Firmware);

        await rig.Ready();
        await rig.AssertFixedIsWatched(2000, 2600);
        await rig.AssertTheLoopProtects();
        Assert.AreEqual(0, LinesOfTries(rig).Length);
    }

    /// <summary>Without a pause Fixed stays noted, as ever, and one request is one try.</summary>
    [DataTestMethod]
    [DataRow(TheFirstSpeed)]
    [DataRow(ANewSpeed)]
    [DataRow(Firmware)]
    public async Task WithoutAPauseNobodyTriesAPressAgain(string press)
    {
        await using Rig rig = await Before(press);
        rig.Transport.AfterRequest = packet =>
        {
            if (IsWrite(packet))
            {
                StaySilent(rig);
                FailThisCall(rig);
            }
        };

        await PressAndFail(rig, press);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("Stopped", status.State);
        Assert.AreEqual("Fan/Fixed", status.CurrentProfile);
        Assert.IsTrue(status.StopWouldHandOver);
        Assert.AreEqual(0, rig.Loops);
        Answer(rig);
        Assert.IsTrue((await Stop(rig)).Succeeded);
        await AssertOverAndFree(rig);
    }

    /// <summary>
    /// Both fans were read in Auto, and the pause cuts the write that puts the mode back.
    /// </summary>
    /// <remarks>
    /// <see cref="APressThatAPauseCutsIsTriedAgain"/> has the writes before that. A Firmware that
    /// is cut before its first write is no ending: Fixed stays on, and its loop goes on.
    /// </remarks>
    [TestMethod]
    public async Task AFirmwareThatAPauseCutsIsTriedAgain()
    {
        await using Rig rig = await Running();
        rig.Transport.Zone1Mode = RazerPerformanceMode.Silent;
        rig.Transport.Zone2Mode = RazerPerformanceMode.Silent;
        SleepAtWrite(rig, 3);

        RuntimeIpcResponse response = await rig.PressFirmware();

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(await AssertNotConfirmed(rig), response.Error);
        Assert.AreEqual(1, rig.Loops);
        int writes = rig.Transport.WriteCount;
        await rig.Cycle(2);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        Answer(rig);
        await rig.Cycle();
        await AssertOverAndFree(rig);
        await AssertTheUserEndedIt(rig);
        Assert.AreEqual(1, rig.MostLoops);
    }

    [TestMethod]
    public async Task AfterAnEndByHeatNobodyTriesByItself()
    {
        await using Rig rig = await Running();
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
        StaySilent(rig);
        await rig.Cycle();

        await rig.AssertNoLoopIsLeft();
        _ = await AssertNotConfirmed(rig);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual("Heat", status.FixedProtection!.EndedBecause);
        Assert.IsNull(status.DynamicEnding);
        int writes = rig.Transport.WriteCount;
        Assert.IsFalse((await Stop(rig)).Succeeded);
        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
        Assert.AreEqual(0, rig.Loops);
        Assert.AreEqual(0, LinesOfTries(rig).Length);
    }

    private async Task<Rig> Before(string press) => press == TheFirstSpeed
        ? new Rig()
        : await Running();

    /// <summary>The answer is that of any press that failed.</summary>
    private static async Task PressAndFail(Rig rig, string press)
    {
        JsonElement answer = JsonOf(Answered(await InTime(press switch
        {
            TheFirstSpeed => rig.PressFixed(2000, 2600),
            ANewSpeed => rig.PressFixed(2500, 3100),
            _ => rig.PressFirmware()
        })));
        Assert.IsFalse(answer.GetProperty("Succeeded").GetBoolean());
        Assert.AreEqual("AutoRestorationFailed", answer.GetProperty("Outcome").GetString());
    }

    /// <summary>The user did not ask for the end only when he asked for another speed.</summary>
    private static async Task<FixedProtection> AssertOnlyANewSpeedNamesThePause(
        Rig rig,
        string press)
    {
        FixedProtection protection = await rig.Protection();
        Assert.AreEqual(
            press == ANewSpeed
                ? new FixedProtection(
                    false,
                    EndedAt: rig.Time.UtcNow,
                    EndedBecause: FixedProtection.Pause)
                : new FixedProtection(false),
            protection);
        Assert.IsNull((await rig.Status()).DynamicEnding);
        return protection;
    }

    /// <summary>The end of Fixed is told in its own field.</summary>
    [TestMethod]
    public async Task APauseThatEndsFixedIsNoEndingOfDynamic()
    {
        await using Rig rig = await Running();

        await EndWithoutAnAnswer(rig);
        await rig.Cycle();

        RuntimeStatusDto status = await rig.Status();
        Assert.IsNull(status.DynamicEnding);
        Assert.AreEqual("Pause", status.FixedProtection!.EndedBecause);
    }
}
