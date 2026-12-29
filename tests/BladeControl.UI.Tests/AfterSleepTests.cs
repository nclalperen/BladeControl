using System.Collections.Concurrent;
using System.IO;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The service can end Dynamic by itself without a lock, for example after a sleep, and says when and
/// why. What both windows say then, while the fans are still on their way back to the laptop, and in the
/// first seconds after the app itself stood still. With an older service nothing of it is said.
/// </summary>
[TestClass]
public sealed partial class AfterSleepTests
{
    private const string NotKnown = "Not known who controls the fans.";
    private const string Reading = "Reading who controls the fans.";
    private const string Laptop = "The laptop controls the fans.";
    private const string CannotRead = "BladeControl can't read them right now.";
    private const string PressFirmware = "Press Firmware to give them back to the laptop.";
    private const string CannotConfirm = "BladeControl can't confirm who controls the fans.";
    private const string NotConnected = "Not connected to the BladeControl service.";
    private const string Restart = "Restart Windows. Choose Restart, not Shut down.";
    private const string GivingBack = "Giving the fans back to the laptop.";
    private const string StillWaiting =
        "BladeControl was interrupted, for example by a sleep. The laptop has not confirmed yet that it " +
        "has the fans. Wait a few seconds.";

    private const string Interrupted = "BladeControl was interrupted, for example by a sleep.";
    private const string StartAgain = "Start Dynamic again when you want it.";
    private const string ChangedOutside =
        "The mode or a level was changed outside BladeControl. Nothing is locked. " + StartAgain;

    private const string LimitsUnknown = "LimitsUnknown";
    private const string NoLimits =
        "The graphics card did not name its temperature limits. Nothing is locked.";

    private const string SeeEvents = "Nothing is locked. Diagnostics has the reason in its event list.";
    private const string Refusal = "The firmware did not confirm the change.";
    private const string Unread = "The fans could not be read back.";
    private const string Unknown = "SomethingNew";

    private const string ChangeEnded = "Silent was applied, but Dynamic ended.";
    private const string StartEnded = "Dynamic was started, but ended again.";

    private static readonly TimeSpan Night = TimeSpan.FromHours(8);

    // --- Row 1: Dynamic ended, and the laptop has the fans ------------------------------------

    [DataTestMethod]
    [DataRow(DynamicEnding.Pause, Interrupted + " " + StartAgain, StatusTone.Neutral)]
    [DataRow(DynamicEnding.OutsideChange, ChangedOutside, StatusTone.Warning)]
    [DataRow(LimitsUnknown, NoLimits + " " + StartAgain, StatusTone.Warning)]
    [DataRow(Unknown, SeeEvents, StatusTone.Warning)]
    public async Task AnEndSaysWhenAndWhyAndWhatToDo(string because, string detail, StatusTone tone)
    {
        using Bench bench = await Bench.InDynamicAsync();
        string at = bench.Clock();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, because);
        await bench.PollFor(0.5);

        bench.AssertLine(tone, $"Dynamic ended at {at}. {Laptop}", detail);
        bench.AssertHeader("Firmware · the laptop decides", StatusTone.Neutral);
        bench.AssertTile("Auto", "the laptop decides", StatusTone.Neutral);
        bench.AssertMarks(ChoiceMark.InUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
        bench.AssertNoNotes();
        bench.AssertNobodyIsAlarmed();
        bench.AssertNoMessage();

        // Until something is started again, and then it says which day that was.
        string day = bench.Day();
        await bench.LaterAsync(TimeSpan.FromHours(24));
        bench.AssertLine(tone, $"Dynamic ended on {day} at {at}. {Laptop}", detail);
    }

    [TestMethod]
    public async Task AnAppThatIsOpenedHoursLaterSaysItToo()
    {
        using var bench = new Bench();
        await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        DateTimeOffset at = bench.Now().AddHours(-5);
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, at: at);
        await bench.PollFor(1);
        bench.AssertLine(
            StatusTone.Neutral,
            $"Dynamic ended {Display.At(at, bench.Now())}. {Laptop}",
            $"{Interrupted} {StartAgain}");
    }

    /// <summary>The event list begins as the service's own does (LockExcuse.Describe).</summary>
    [TestMethod]
    public async Task TheEventNamesTheSameReason()
    {
        using Bench bench = await Bench.InDynamicAsync();
        string pause = bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        StringAssert.StartsWith(
            pause,
            "BladeControl was interrupted for 2 min. Dynamic ended and the laptop has the fans.");
        string outside = bench.Client.EndWithoutLock(
            laptopHasTheFans: false,
            Unread,
            DynamicEnding.OutsideChange);
        StringAssert.StartsWith(
            outside,
            "The mode or a level was changed outside BladeControl. Dynamic ended, but it is not confirmed");
        string limits = bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, LimitsUnknown);
        StringAssert.StartsWith(
            limits,
            "The graphics card did not name its temperature limits. Dynamic ended and the laptop has the " +
                "fans. Nothing is locked.");
    }

    [DataTestMethod]
    [DataRow("Firmware")]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task ThePressThatWorksEndsTheWordsAboutTheEnd(string press)
    {
        using Bench bench = await Bench.InDynamicAsync();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        await bench.PollFor(1);
        StringAssert.StartsWith(bench.Shell.FirstLine.Title, "Dynamic ended at ");

        FansThermalViewModel fans = bench.Shell.FansThermal;
        await Press(press switch
        {
            "Firmware" => fans.ApplyFirmwareAutoCommand,
            "Fixed" => fans.ApplyFixedCommand,
            _ => fans.StartDynamicCommand
        });
        await bench.PollFor(1);
        Assert.IsNull(bench.Client.Status.DynamicEnding);
        Assert.IsFalse(
            bench.Shell.FirstLine.Title.Contains("ended", StringComparison.Ordinal),
            bench.Shell.FirstLine.Title);
    }

    // --- Rows 2 to 8 --------------------------------------------------------------------------

    /// <summary>Row 2, also when the app never saw Dynamic run: the old look is dropped at once.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BeforeTheEndIsSaidTheFansAreBeingRead(bool wasSeen)
    {
        using var bench = new Bench();
        await bench.PollFor(3);
        await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        if (wasSeen)
        {
            await bench.PollFor(3);
        }

        List<string> titles = bench.RecordTitles();
        string ended = $"Dynamic ended at {bench.Clock()}. {Laptop}";
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        await bench.PollFor(0.5);

        CollectionAssert.AreEqual(new[] { Reading, ended }, titles);
    }

    /// <summary>Rows 3 and 4.</summary>
    [DataTestMethod]
    [DataRow("old", CannotRead)]
    [DataRow("failed", CannotRead)]
    [DataRow("a fan in Manual", PressFirmware)]
    [DataRow("both in Manual", PressFirmware)]
    public async Task AnEndIsNotSaidWhileItIsNotKnownWhoHasTheFans(string look, string detail)
    {
        using Bench bench = await Bench.InDynamicAsync();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        switch (look)
        {
            case "old":
                await bench.PollFor(1);
                bench.Shell.Connection.SetWindowOnScreen(false);
                await bench.PollFor(26);
                break;
            case "failed":
                bench.Client.RejectReadsWith = "The laptop did not answer.";
                await bench.PollFor(1);
                break;
            default:
                SetFans(bench.Client, look == "both in Manual" ? "Manual" : "Auto", "Manual", 3300, 3300);
                await bench.PollFor(1);
                break;
        }

        bench.AssertLine(StatusTone.Warning, NotKnown, detail);
        bench.AssertHeader("Not known who controls the fans", StatusTone.Warning);
    }

    /// <summary>Row 5. Today's service never sends both.</summary>
    [DataTestMethod]
    [DataRow(-60, -30, "Dynamic")]
    [DataRow(-30, -60, "Fixed")]
    [DataRow(null, -60, "Dynamic")]
    public async Task OfTwoEndsTheLaterOneCounts(int? fixedAt, int dynamicAt, string who)
    {
        using var bench = new Bench();
        DateTimeOffset now = bench.Now();
        bench.Client.Status = bench.Client.Status with
        {
            FixedProtection = new FixedProtection(
                false,
                EndedAt: fixedAt is { } seconds ? now.AddSeconds(seconds) : null,
                EndedBecause: FixedProtection.Heat),
            DynamicEnding = new DynamicEnding(now.AddSeconds(dynamicAt), DynamicEnding.Pause)
        };
        await bench.PollFor(1);
        StringAssert.StartsWith(bench.Shell.FirstLine.Title, $"{who} ended ");
        StringAssert.StartsWith(
            bench.Shell.FirstLine.Detail,
            who == "Dynamic" ? Interrupted : "It got too hot for this speed");
    }

    /// <summary>Row 6.</summary>
    [TestMethod]
    public async Task ARefusedStartLeavesTheLineAndSaysWhyItDidNotStart()
    {
        using Bench bench = await Bench.InDynamicAsync();
        string at = bench.Clock();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        await bench.PollFor(1);
        bench.Client.RejectCommandsWith = Refusal;
        await Press(bench.Small.StartDynamicCommand);
        await bench.PollFor(1);

        bench.AssertLine(
            StatusTone.Neutral,
            $"Dynamic ended at {at}. {Laptop}",
            $"{Interrupted} {StartAgain}");
        bench.AssertMessage(
            $"Dynamic did not start. {Laptop} {Refusal}",
            $"Dynamic did not start. {Laptop}",
            StatusTone.Danger);
    }

    /// <summary>Row 7: somebody stopped it, or the service has started anew.</summary>
    [TestMethod]
    public async Task AStopIsNoEnd()
    {
        using Bench bench = await Bench.InDynamicAsync();
        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(1);
        bench.AssertLine(
            StatusTone.Neutral,
            Laptop,
            "Firmware is on. BladeControl leaves the fans alone.");
    }

    /// <summary>Row 8. Whatever the service says of an older end, something is on now.</summary>
    [DataTestMethod]
    [DataRow("Starting", "Dynamic is starting.", "Wait a moment.")]
    [DataRow("Running", "Dynamic controls the fans.", "Speed follows the temperature.")]
    [DataRow("Stopping", "Dynamic is stopping.", "Wait a moment.")]
    [DataRow("Fixed", "Fixed 3,500 RPM.", "If the laptop gets too hot, both fans speed up.")]
    public async Task WhileSomethingIsOnNoEndIsSaid(string state, string title, string detail)
    {
        using Bench bench = await Bench.InDynamicAsync();
        if (state == "Fixed")
        {
            SetFixed(bench.Client);
        }
        else
        {
            bench.Client.Status = bench.Client.Status with { State = state };
        }

        bench.Client.Status = bench.Client.Status with
        {
            DynamicEnding = new DynamicEnding(bench.Now(), DynamicEnding.Pause)
        };
        await bench.PollFor(1);
        bench.AssertLine(StatusTone.Neutral, title, detail);
    }

    // --- Row 9: the service is still giving the fans back -------------------------------------

    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    public async Task WhileTheServiceGivesTheFansBackNobodyIsAlarmed(string who)
    {
        using Bench bench = await Bench.InAsync(who);
        End(bench, who);
        await bench.PollFor(1);
        AssertGivesBack(bench, who);
        await bench.PollFor(13);
        AssertGivesBack(bench, who);
    }

    /// <summary>Row 9 to row 1, and nobody pressed anything.</summary>
    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    public async Task OnceTheLaptopHasThemTheEndIsSaidWithoutAPress(string who)
    {
        using Bench bench = await Bench.InAsync(who);
        var told = new List<TroubleNotice>();
        using var notifier = new EmergencyNotifier(bench.Shell.Connection, new Someone(), told.Add);
        string at = bench.Clock();
        List<string> titles = bench.RecordTitles();
        End(bench, who);
        await bench.PollFor(5);
        bench.Client.GiveBackByItself();
        await bench.PollFor(1);

        string ended = $"{who} ended at {at}. {Laptop}";
        CollectionAssert.AreEqual(new[] { GivingBack, Reading, ended }, titles);
        bench.AssertLine(
            StatusTone.Neutral,
            ended,
            $"{Interrupted} {(who == "Dynamic" ? StartAgain : "Choose Fixed again if you want it.")}");
        bench.AssertNoNotes();
        Assert.AreEqual(0, bench.Client.StopThermalRequestCount);
        Assert.AreEqual(0, told.Count, "Windows says nothing of it.");
    }

    /// <summary>
    /// Row 9 to row 10 while a question of the app hangs, as it does while the service tries: no poll
    /// ends then. Windows and a screen reader say the fault once, now that it is one.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    public async Task WhenTheTriesAreOverItTurnsRedAlsoWhileAQuestionHangs(string who)
    {
        using Bench bench = await Bench.InAsync(who, hasLoops: true);
        var told = new List<TroubleNotice>();
        using var notifier = new EmergencyNotifier(bench.Shell.Connection, new Someone(), told.Add);
        End(bench, who);
        bench.Shell.Connection.Start();
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == GivingBack);
        await bench.HoldStatusAsync();
        await bench.LetPassAsync(14);
        Assert.AreEqual(GivingBack, bench.Shell.FirstLine.Title);
        Assert.AreEqual(0, told.Count);
        Assert.IsNull(bench.Shell.EmergencyAnnouncement);
        Assert.IsNull(bench.Shell.EmergencySubject);

        await bench.LetPassAsync(3);
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == CannotConfirm);
        await bench.LetPassAsync(2);
        AssertRed(bench, who, stopTriesAgain: true);
        Assert.AreEqual(1, told.Count, "Windows says it once.");
        Assert.AreEqual(CannotConfirm, told[0].Title);
    }

    // --- Rows 10 to 12 ------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("later", "Dynamic")]
    [DataRow("later", "Fixed")]
    [DataRow("a changed clock", "Dynamic")]
    [DataRow("a changed clock", "Fixed")]
    [DataRow(DynamicEnding.OutsideChange, "Dynamic")]
    [DataRow(DynamicEnding.OutsideChange, "Fixed")]
    [DataRow(LimitsUnknown, "Dynamic")]
    [DataRow(LimitsUnknown, "Fixed")]
    [DataRow(Unknown, "Dynamic")]
    [DataRow("a press that was cut", "Dynamic")]
    [DataRow("a press that was cut", "Fixed")]
    [DataRow("a press that failed", "Dynamic")]
    [DataRow("nothing to hand over", "Dynamic")]
    public async Task EveryOtherFaultIsRedAtOnce(string how, string who)
    {
        using Bench bench = await Bench.InAsync(who);
        switch (how)
        {
            case "a press that was cut" when who == "Fixed":
                bench.Client.EndFixedWithoutLock(laptopHasTheFans: false, Unread);
                break;
            case "a press that was cut":
                bench.Client.CutStopOfDynamic(Unread);
                break;
            case DynamicEnding.OutsideChange or LimitsUnknown or Unknown:
                End(bench, who, how);
                break;
            default:
                End(bench, who);
                break;
        }

        bench.Client.Status = how switch
        {
            "a changed clock" => bench.Client.Status with
            {
                LastFailureReason = "The computer's clock was changed. It is not confirmed that the " +
                    "laptop has the fans."
            },
            "a press that failed" => bench.Client.Status with { LastFailureReason = Unread },
            "nothing to hand over" => bench.Client.Status with { StopWouldHandOver = false },
            _ => bench.Client.Status
        };
        await bench.PollFor(how == "later" ? 16 : 1);
        AssertRed(bench, who, stopTriesAgain: how != "nothing to hand over");
    }

    /// <summary>
    /// Without limits, and it is not confirmed that the laptop has the fans: Stop ends that, and nothing
    /// is called locked.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic", StartAgain)]
    [DataRow("Fixed", "Choose Fixed again if you want it.")]
    public async Task AFaultAfterMissingLimitsIsNoLock(string who, string again)
    {
        using Bench bench = await Bench.InAsync(who);
        string at = bench.Clock();
        End(bench, who, LimitsUnknown);
        await bench.PollFor(1);
        AssertRed(bench, who, stopTriesAgain: true);
        Assert.AreEqual($"Press Stop {who} first", bench.Shell.Performance.Note);
        Assert.AreEqual($"Press Stop {who} first", bench.Shell.FansThermal.Note);
        Assert.AreEqual("Not now", bench.Shell.Row("Thermal ownership ready").Value);

        await Press(bench.Small.StopDynamicCommand);
        await bench.PollFor(1);
        bench.AssertLine(StatusTone.Warning, $"{who} ended at {at}. {Laptop}", $"{NoLimits} {again}");
        bench.AssertNobodyIsAlarmed();
        bench.AssertNoNotes();
    }

    /// <summary>Row 11.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", "Emergency", "Too hot. The laptop now controls the fans.")]
    [DataRow("Faulted", "Fault", CannotConfirm)]
    public async Task AnEmergencyKeepsItsLine(string state, string sign, string title)
    {
        using Bench bench = await Bench.InDynamicAsync();
        End(bench, "Dynamic");
        bench.Client.Status = bench.Client.Status with
        {
            State = state,
            EmergencyStatus = "CPU Package temperature reached 100.0 C"
        };
        await bench.PollFor(1);
        Assert.AreEqual(sign, bench.Shell.FirstLine.Sign);
        Assert.AreEqual(title, bench.Shell.FirstLine.Title);
        Assert.AreEqual("CPU reached 100 °C.", bench.Shell.FirstLine.Detail);
        Assert.IsNotNull(bench.Shell.WhatToDo);
        Assert.IsNotNull(bench.Shell.EmergencyAnnouncement);
    }

    /// <summary>Row 12, for a service that hangs or is gone while the app itself runs on.</summary>
    [DataTestMethod]
    [DataRow("ended", false)]
    [DataRow("ended", true)]
    [DataRow("giving back", false)]
    [DataRow("giving back", true)]
    public async Task WithoutAnAnswerNothingIsSaidAboutTheEnd(string state, bool isLost)
    {
        using Bench bench = await Bench.InDynamicAsync();
        if (state == "ended")
        {
            bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        }
        else
        {
            End(bench, "Dynamic");
        }

        await bench.PollFor(1);
        if (isLost)
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(0.5);
            Assert.AreEqual(NotConnected, bench.Shell.FirstLine.Title);
            Assert.AreEqual("Service lost", bench.Shell.FirstLine.Sign);
            bench.AssertHeader("Runtime offline", StatusTone.Danger, isInFullWindowToo: false);
            return;
        }

        bench.FallSilent();
        if (state == "ended")
        {
            bench.AssertLine(StatusTone.Warning, NotKnown, CannotRead);
            bench.AssertHeader("Not known who controls the fans", StatusTone.Warning);
        }
        else
        {
            bench.AssertLine(StatusTone.Danger, CannotConfirm, "Diagnostics has the reason.", Restart);
            Assert.AreEqual("Not known", bench.Shell.Performance.Note);
        }
    }

    // --- After the app itself stood still -----------------------------------------------------

    /// <summary>
    /// Eight hours between two polls. The first question after them is cut, and the second one gets the
    /// answer that Dynamic has ended. Nothing yellow or red comes in between, and nothing old either.
    /// </summary>
    [TestMethod]
    public async Task AfterANightTheAppGoesFromReadingToTheEnd()
    {
        using Bench bench = await Bench.InDynamicAsync();
        List<string> titles = bench.RecordTitles();
        bench.Sleep(Night);
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        AssertAfterWaking(bench, hadDynamic: true);
        Assert.IsTrue(bench.Small.HasOldReadings, "Last evening's temperatures are not called new.");

        bench.Client.IsOnline = true;
        string at = bench.Clock();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
        await bench.PollFor(0.5);
        string ended = $"Dynamic ended at {at}. {Laptop}";
        bench.AssertLine(StatusTone.Neutral, ended, $"{Interrupted} {StartAgain}");
        CollectionAssert.AreEqual(new[] { Reading, ended }, titles);
        Assert.IsNull(bench.Shell.ResultAnnouncement, "Nobody hears that the service was gone.");
    }

    /// <summary>The same while something else was on, or nothing.</summary>
    [DataTestMethod]
    [DataRow("Firmware", true)]
    [DataRow("Firmware", false)]
    [DataRow("Fixed", true)]
    [DataRow("Fixed", false)]
    [DataRow("Dynamic", false)]
    public async Task AfterANightNothingFlashesUp(string what, bool isFirstQuestionCut)
    {
        using Bench bench = await Bench.InAsync(what);
        string before = bench.Shell.FirstLine.Title;
        List<string> titles = bench.RecordTitles();
        List<StatusTone> tones = bench.RecordTones();
        bench.Sleep(Night);
        if (isFirstQuestionCut)
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(0.5);
            AssertAfterWaking(bench, hadDynamic: false);
            bench.Client.IsOnline = true;
        }

        await bench.PollFor(1);
        Assert.AreEqual(before, bench.Shell.FirstLine.Title);
        CollectionAssert.IsSubsetOf(titles, new[] { Reading, before });
        Assert.IsTrue(tones.TrueForAll(tone => tone == StatusTone.Neutral), string.Join(", ", tones));
    }

    /// <summary>The app was opened a moment before the night, so the number was not there yet.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AfterANightTheNumberOfTheGpuIsBeingRead(bool isFirstQuestionCut)
    {
        using Bench bench = await Bench.InAsync("Firmware");
        bench.Sleep(Night);
        if (isFirstQuestionCut)
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(0.5);
            bench.Client.IsOnline = true;
        }

        await bench.PollFor(0.5);
        Assert.AreEqual("GPU: reading", bench.Small.GpuLine?.Words);
        Assert.AreEqual("GPU: reading", bench.Full.GpuLine?.Words);
        await bench.PollFor(9.5);
        Assert.AreEqual("GPU: reading", bench.Small.GpuLine?.Words);
        await bench.PollFor(1);
        Assert.AreEqual("slows down at 89", bench.Small.GpuLine?.Words);
    }

    /// <summary>Ten seconds, and then it is as today: the service is gone.</summary>
    [TestMethod]
    public async Task AServiceThatStaysAwayAfterTheNightIsCalledLost()
    {
        using Bench bench = await Bench.InDynamicAsync();
        bench.Sleep(Night);
        bench.Client.IsOnline = false;
        await bench.PollFor(10);
        AssertAfterWaking(bench, hadDynamic: true);

        await bench.PollFor(1);
        Assert.AreEqual(NotConnected, bench.Shell.FirstLine.Title);
        Assert.AreEqual(StatusTone.Danger, bench.Shell.FirstLine.Tone);
        Assert.IsFalse(bench.Shell.Connection.IsOnline);
    }

    /// <summary>The first question after the night gets no answer at all, so only the clock can tell.</summary>
    [TestMethod]
    public async Task AServiceThatHangsAfterTheNightIsNotKnownAfterTenSeconds()
    {
        using Bench bench = await Bench.InAsync("Dynamic", hasLoops: true);
        bench.Shell.Connection.Start();
        await bench.HoldStatusAsync();
        bench.Sleep(Night);
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == Reading);
        await bench.LetPassAsync(8);
        AssertAfterWaking(bench, hadDynamic: true);

        await bench.LetPassAsync(4);
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == NotKnown);
        await bench.LetPassAsync(2);
        bench.AssertLine(StatusTone.Warning, NotKnown, CannotRead);
        bench.AssertHeader("Not known who controls the fans", StatusTone.Warning);
        bench.AssertTile(Display.Unavailable, "not known", StatusTone.Warning);
        Assert.AreEqual("Not known", bench.Shell.Performance.Note);
        Assert.AreEqual("Not known", bench.Shell.FansThermal.Note);
        Assert.AreEqual("Not known", bench.Shell.Row("Performance").Value);
        Assert.IsTrue(bench.Shell.FirstLine.ShowsStop);
    }

    /// <summary>
    /// An answer to a question from before the night says how things were then, however late it comes.
    /// </summary>
    [TestMethod]
    public async Task AnAnswerToAQuestionFromBeforeTheNightIsOld()
    {
        using Bench bench = await Bench.InDynamicAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = gate;
        Task poll = bench.Shell.Connection.PollOnceAsync(CancellationToken.None);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        bench.Sleep(Night);
        bench.Client.StatusGate = null;
        gate.SetResult();
        await poll;
        Assert.IsFalse(bench.Shell.Connection.ServiceAnswers);
        AssertAfterWaking(bench, hadDynamic: true);
        await bench.PollFor(0.5);
        bench.AssertLine(StatusTone.Neutral, "Dynamic controls the fans.", "Speed follows the temperature.");
    }

    /// <summary>
    /// The service can answer such a question late, with what it has found since: that it is giving the
    /// fans back. That is as new as the end it names. The one message of Windows is still there when it
    /// turns red, also when a window of the app was in front before.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic", false)]
    [DataRow("Dynamic", true)]
    [DataRow("Fixed", false)]
    [DataRow("Fixed", true)]
    public async Task ALateAnswerThatTheFansAreOnTheirWayBackIsNoAlarm(string who, bool isAppInFront)
    {
        using Bench bench = await Bench.InAsync(who);
        var someone = new Someone { IsWindowInFront = isAppInFront };
        var told = new List<TroubleNotice>();
        using var notifier = new EmergencyNotifier(bench.Shell.Connection, someone, told.Add);
        List<StatusTone> tones = bench.RecordTones();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = gate;
        Task poll = bench.Shell.Connection.PollOnceAsync(CancellationToken.None);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        bench.Sleep(Night);
        End(bench, who);
        bench.Client.StatusGate = null;
        gate.SetResult();
        await poll;
        AssertGivesBack(bench, who);
        Assert.AreEqual(0, told.Count);

        someone.IsWindowInFront = false;
        await bench.PollFor(13);
        AssertGivesBack(bench, who);
        Assert.IsFalse(tones.Contains(StatusTone.Danger), string.Join(", ", tones));
        await bench.PollFor(4);
        AssertRed(bench, who, stopTriesAgain: true);
        Assert.AreEqual(1, told.Count, "Windows says it once.");
    }

    /// <summary>
    /// The laptop sleeps again while the fans are on their way back. That was no fault yet, and before
    /// the service has answered nobody knows that it is one now.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic", 28800)]
    [DataRow("Dynamic", 14)]
    [DataRow("Fixed", 28800)]
    [DataRow("Fixed", 14)]
    public async Task ASecondSleepDoesNotTurnTheWayBackIntoAFault(string who, int seconds)
    {
        using Bench bench = await Bench.InAsync(who);
        var told = new List<TroubleNotice>();
        using var notifier = new EmergencyNotifier(bench.Shell.Connection, new Someone(), told.Add);
        List<StatusTone> tones = bench.RecordTones();
        DateTimeOffset at = bench.Now();
        End(bench, who);
        await bench.PollFor(3);
        AssertGivesBack(bench, who);

        bench.Sleep(TimeSpan.FromSeconds(seconds));
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        AssertAfterWaking(bench, hadDynamic: true);
        Assert.AreEqual($"Stop {who}", bench.Shell.FirstLine.StopName);
        Assert.AreEqual("Reading.", bench.Shell.Performance.RefreshBlockedReason);
        Assert.AreEqual(
            "The service does not answer right now.",
            bench.Shell.Connection.StaticProfileBlockedReason);

        bench.Client.IsOnline = true;
        bench.Client.GiveBackByItself();
        await bench.PollFor(0.5);
        Assert.AreEqual(
            $"{who} ended {Display.At(at, bench.Now())}. {Laptop}",
            bench.Shell.FirstLine.Title);
        Assert.IsFalse(tones.Contains(StatusTone.Danger), string.Join(", ", tones));
        Assert.AreEqual(0, told.Count);
    }

    /// <summary>A fault that was red before the sleep stays red after it.</summary>
    [DataTestMethod]
    [DataRow(28800)]
    [DataRow(5)]
    public async Task AFaultThatWasRedStaysRedAfterASleep(int seconds)
    {
        using Bench bench = await Bench.InDynamicAsync();
        End(bench, "Dynamic");
        await bench.PollFor(17);
        AssertRed(bench, "Dynamic", stopTriesAgain: true);
        bench.Sleep(TimeSpan.FromSeconds(seconds));
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        Assert.AreEqual(CannotConfirm, bench.Shell.FirstLine.Title);
        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
    }

    /// <summary>The status that a command brings back counts from when the command was sent.</summary>
    [TestMethod]
    public async Task TheAnswerToACommandFromBeforeTheNightIsOldToo()
    {
        using Bench bench = await Bench.InDynamicAsync();
        RuntimeConnection connection = bench.Shell.Connection;
        _ = await connection.ExecuteAsync((client, _) =>
        {
            bench.Sleep(Night);
            connection.AcceptCommandStatus(bench.Client.Status);
            return Task.FromResult(RuntimeCommandOutcome.Ok("Done."));
        });
        Assert.IsTrue(connection.IsOnline);
        Assert.IsFalse(connection.ServiceAnswers);
    }

    /// <summary>
    /// A busy moment is no night: what was said some seconds ago still counts, and one cut question
    /// does not mean that the service is gone.
    /// </summary>
    [TestMethod]
    public async Task AfterAShortPauseTheLastAnswerStillCounts()
    {
        using Bench bench = await Bench.InDynamicAsync();
        List<string> titles = bench.RecordTitles();
        bench.Sleep(TimeSpan.FromSeconds(5));
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        bench.Client.IsOnline = true;
        await bench.PollFor(1);
        bench.AssertLine(StatusTone.Neutral, "Dynamic controls the fans.", "Speed follows the temperature.");
        Assert.AreEqual(0, titles.Count, string.Join(", ", titles));
    }

    /// <summary>A question can also be cut before the next beat of the app comes.</summary>
    [TestMethod]
    public async Task AQuestionThatTheNightCutDoesNotMeanThatTheServiceIsGone()
    {
        using Bench bench = await Bench.InDynamicAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = gate;
        Task poll = bench.Shell.Connection.PollOnceAsync(CancellationToken.None);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        bench.Sleep(Night);
        bench.Client.IsOnline = false;
        bench.Client.StatusGate = null;
        gate.SetResult();
        await poll;
        AssertAfterWaking(bench, hadDynamic: true);
    }

    /// <summary>Without a pause of the app, one failed question is still a lost service.</summary>
    [TestMethod]
    public async Task WithoutAPauseTheServiceIsLostAtOnce()
    {
        using Bench bench = await Bench.InDynamicAsync();
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        Assert.AreEqual(NotConnected, bench.Shell.FirstLine.Title);
    }

    /// <summary>An emergency and a fault keep their lines, and nothing more is spoken.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", "Emergency")]
    [DataRow("Faulted", "Fault")]
    public async Task AfterANightTroubleKeepsItsLine(string state, string sign)
    {
        using Bench bench = await Bench.InDynamicAsync();
        bench.Client.Status = bench.Client.Status with
        {
            State = state,
            CurrentProfile = null,
            EmergencyStatus = state == "Faulted" ? null : "CPU Package temperature reached 100.0 C",
            LastFailureReason = Unread,
            StopWouldHandOver = false
        };
        bench.Client.RejectReadsWith = Unread;
        await bench.PollFor(1);
        bench.Sleep(Night);
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        Assert.AreEqual(sign, bench.Shell.FirstLine.Sign);
        Assert.IsNull(bench.Shell.ResultAnnouncement);
    }

    /// <summary>
    /// The windows say at once that nobody knows, and the voice waits for the ten seconds. When they are
    /// over no answer comes that could remind it. A second night changes nothing about it.
    /// </summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AfterANightInAnEmergencyASilentServiceIsSpokenOfOnce(bool isOldService)
    {
        using Bench bench = await InEmergencyAsync(hasLoops: true, isOldService);
        ConcurrentQueue<string> spoken = RecordSpoken(bench);
        string? subject = bench.Shell.EmergencySubject;
        bench.Shell.Connection.Start();
        await bench.HoldStatusAsync();
        await bench.LetPassAsync(2);
        bench.Sleep(Night);
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == NotKnown);
        if (!isOldService)
        {
            await bench.LetPassAsync(8);
            Assert.AreEqual(0, spoken.Count, string.Join(" | ", spoken));
            await bench.LetPassAsync(4);
        }

        await UiTestWait.UntilAsync(() => !spoken.IsEmpty);
        await bench.LetPassAsync(20);
        bench.Sleep(Night);
        await bench.LetPassAsync(14);
        CollectionAssert.AreEqual(new[] { $"{NotKnown} {CannotRead}" }, spoken.ToArray());
        Assert.AreEqual(subject, bench.Shell.EmergencySubject, "The emergency itself is not spoken again.");

        TaskCompletionSource gate = bench.Client.StatusGate!;
        bench.Client.StatusGate = null;
        gate.SetResult();
        await UiTestWait.UntilAsync(() => spoken.Count > 1);
        CollectionAssert.AreEqual(
            new[] { $"{NotKnown} {CannotRead}", "The BladeControl service answers again." },
            spoken.ToArray());
    }

    /// <summary>A service that answers within the ten seconds was never silent, so nothing is said.</summary>
    [TestMethod]
    public async Task AfterANightInAnEmergencyAnAnswerInTimeIsNoNews()
    {
        using Bench bench = await InEmergencyAsync(hasLoops: true);
        ConcurrentQueue<string> spoken = RecordSpoken(bench);
        bench.Shell.Connection.Start();
        await bench.HoldStatusAsync();
        await bench.LetPassAsync(2);
        bench.Sleep(Night);
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title == NotKnown);
        await bench.LetPassAsync(4);
        TaskCompletionSource gate = bench.Client.StatusGate!;
        bench.Client.StatusGate = null;
        gate.SetResult();
        await UiTestWait.UntilAsync(() => bench.Shell.FirstLine.Title != NotKnown);
        await bench.LetPassAsync(12);
        Assert.AreEqual(0, spoken.Count, string.Join(" | ", spoken));
    }

    /// <summary>A failed question after a second sleep is no answer, so nobody says that one came.</summary>
    [TestMethod]
    public async Task ASleepWhileTheServiceIsSilentDoesNotMeanThatItAnswers()
    {
        using Bench bench = await InEmergencyAsync(hasLoops: false);
        ConcurrentQueue<string> spoken = RecordSpoken(bench);
        bench.FallSilent();
        bench.Sleep(Night);
        bench.Client.IsOnline = false;
        await bench.PollFor(2);
        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        CollectionAssert.AreEqual(new[] { $"{NotKnown} {CannotRead}" }, spoken.ToArray());

        bench.Client.IsOnline = true;
        await bench.PollFor(1);
        CollectionAssert.AreEqual(
            new[] { $"{NotKnown} {CannotRead}", "The BladeControl service answers again." },
            spoken.ToArray());
    }

    private static async Task<Bench> InEmergencyAsync(bool hasLoops, bool isOldService = false)
    {
        Bench bench = await Bench.InAsync("Dynamic", hasLoops);
        bench.Client.IsOldService = isOldService;
        bench.Client.Status = bench.Client.Status with
        {
            State = "EmergencyHandoff",
            CurrentProfile = null,
            EmergencyStatus = "CPU Package temperature reached 100.0 C",
            StopWouldHandOver = false
        };
        await bench.PollFor(1);
        Assert.IsNotNull(bench.Shell.EmergencyAnnouncement);
        Assert.IsNull(bench.Shell.ResultAnnouncement);
        return bench;
    }

    /// <summary>What the announcer of the windows gets from now on: it speaks when its text changes.</summary>
    private static ConcurrentQueue<string> RecordSpoken(Bench bench)
    {
        var spoken = new ConcurrentQueue<string>();
        string? last = bench.Shell.ResultAnnouncement;
        bench.Shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ShellViewModel.ResultAnnouncement))
            {
                return;
            }

            string? now = bench.Shell.ResultAnnouncement;
            if (Interlocked.Exchange(ref last, now) != now && !string.IsNullOrWhiteSpace(now))
            {
                spoken.Enqueue(now);
            }
        };
        return spoken;
    }

    // --- The message after an own change or start ---------------------------------------------

    /// <summary>"Pause", and the laptop has the fans. The advice goes once something is on again.</summary>
    [DataTestMethod]
    [DataRow("change", 0.0, "Dynamic")]
    [DataRow("change", 4.0, "Fixed")]
    [DataRow("start", 0.0, "Fixed")]
    [DataRow("start", 4.0, "Dynamic")]
    public async Task TheMessageSaysWhatTheFirstLineSays(string what, double later, string next)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, later, () => bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread));
        string ended = what == "change" ? ChangeEnded : StartEnded;
        bench.AssertMessage($"{ended} {Interrupted} {StartAgain}", ended, StatusTone.Danger);
        Assert.AreEqual($"{Interrupted} {StartAgain}", bench.Shell.FirstLine.Detail);
        await bench.PollFor(60);
        bench.AssertMessage($"{ended} {Interrupted} {StartAgain}", ended, StatusTone.Danger);

        // By the command line: a press in the app has a message that takes the place of this one.
        if (next == "Fixed")
        {
            _ = await bench.Client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest("Fixed", 3500, 3500),
                CancellationToken.None);
        }
        else
        {
            await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        }

        await bench.PollFor(1);
        bench.AssertShownMessage($"{ended} {Interrupted}", ended);
        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(1);
        bench.AssertShownMessage($"{ended} {Interrupted}", ended);
    }

    /// <summary>
    /// While the fans are on their way back there is nothing to start yet. The message stands for as
    /// long as that lasts, and gets the advice together with the first line.
    /// </summary>
    [DataTestMethod]
    [DataRow("change")]
    [DataRow("start")]
    public async Task WhileGivingBackTheMessageHasNoAdvice(string what)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, 7, () => End(bench, "Dynamic"));
        string ended = what == "change" ? ChangeEnded : StartEnded;
        bench.AssertMessage($"{ended} {Interrupted}", ended, StatusTone.Danger);
        await bench.PollFor(13.5);
        Assert.AreEqual(GivingBack, bench.Shell.FirstLine.Title);
        bench.AssertMessage($"{ended} {Interrupted}", ended, StatusTone.Danger);

        bench.Client.GiveBackByItself();
        await bench.PollFor(1);
        bench.AssertShownMessage($"{ended} {Interrupted} {StartAgain}", ended);
        await bench.PollFor(60);
        bench.AssertShownMessage($"{ended} {Interrupted} {StartAgain}", ended);
    }

    /// <summary>When it turns red, the message is the one of every such fault.</summary>
    [DataTestMethod]
    [DataRow("change", "Dynamic ended after the change.")]
    [DataRow("start", StartEnded)]
    public async Task WhenItTurnsRedTheMessageHasTheServicesReason(string what, string ended)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, 2, () => End(bench, "Dynamic"));
        string reason = bench.Client.Status.LastFailureReason!;
        await bench.PollFor(16);
        Assert.AreEqual(CannotConfirm, bench.Shell.FirstLine.Title);
        bench.AssertMessage($"{ended} {reason}", ended, StatusTone.Danger);

        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(1);
        bench.AssertShownMessage(ended, ended);
    }

    /// <summary>The change here did not end it, and the first line says what did.</summary>
    [DataTestMethod]
    [DataRow("change", 0.0)]
    [DataRow("change", 4.0)]
    [DataRow("start", 0.0)]
    [DataRow("start", 4.0)]
    public async Task AChangeFromOutsideIsNotPutDownToTheOwnOne(string what, double later)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, later, () => bench.Client.EndWithoutLock(
            laptopHasTheFans: true,
            Unread,
            DynamicEnding.OutsideChange));
        bench.AssertNoMessage();
        StringAssert.StartsWith(bench.Shell.FirstLine.Title, "Dynamic ended at ");
        Assert.AreEqual(ChangedOutside, bench.Shell.FirstLine.Detail);
        await bench.PollFor(20);
        bench.AssertNoMessage();
    }

    /// <summary>
    /// The third look without limits comes about 10 seconds after a change and 15 after a start. The
    /// message that it worked is gone then, and only the first line says that Dynamic ended.
    /// </summary>
    [DataTestMethod]
    [DataRow("change", 10.0)]
    [DataRow("start", 15.0)]
    public async Task AnEndWithoutLimitsIsNoErrorAtTheChange(string what, double later)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        var told = new List<TroubleNotice>();
        using var notifier = new EmergencyNotifier(bench.Shell.Connection, new Someone(), told.Add);
        string at = string.Empty;
        await bench.DoAsync(what, later, () =>
        {
            at = bench.Clock();
            _ = bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, LimitsUnknown);
        });
        for (int seconds = 0; seconds < 20; seconds += 5)
        {
            bench.AssertNoMessage();
            bench.AssertLine(
                StatusTone.Warning,
                $"Dynamic ended at {at}. {Laptop}",
                $"{NoLimits} {StartAgain}");
            bench.AssertNobodyIsAlarmed();
            bench.AssertNoTextHasOutsideDiagnostics("Restart Windows");
            await bench.PollFor(5);
        }

        Assert.AreEqual(0, told.Count, "Windows says nothing of it.");
    }

    /// <summary>
    /// The third look comes right at a quick change, so the message of that change says it too. The
    /// advice goes from both places once something is on again.
    /// </summary>
    [DataTestMethod]
    [DataRow(0.0, "Dynamic")]
    [DataRow(4.0, "Fixed")]
    public async Task AnEndWithoutLimitsRightAtAChangeIsInItsMessage(double later, string next)
    {
        using Bench bench = await Bench.BeforeAsync("change");
        await bench.DoAsync("change", later, () =>
            bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, LimitsUnknown));
        bench.AssertMessage($"{ChangeEnded} {NoLimits} {StartAgain}", ChangeEnded, StatusTone.Danger);
        Assert.AreEqual($"{NoLimits} {StartAgain}", bench.Shell.FirstLine.Detail);
        bench.AssertNobodyIsAlarmed();

        // By the command line, as above.
        if (next == "Fixed")
        {
            _ = await bench.Client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest("Fixed", 3500, 3500),
                CancellationToken.None);
        }
        else
        {
            await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        }

        await bench.PollFor(1);
        bench.AssertShownMessage($"{ChangeEnded} {NoLimits}", ChangeEnded);
        if (next == "Fixed")
        {
            bench.AssertLine(
                StatusTone.Neutral,
                "Fixed 3,500 RPM.",
                "If the laptop gets too hot, both fans speed up.");
        }
        else
        {
            bench.AssertLine(
                StatusTone.Neutral,
                "Dynamic controls the fans.",
                "Speed follows the temperature.");
        }
    }

    [DataTestMethod]
    [DataRow("change", 0.0)]
    [DataRow("start", 4.0)]
    public async Task AnyOtherReasonIsInTheEventList(string what, double later)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, later, () =>
            bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, Unknown));
        string ended = what == "change" ? ChangeEnded : StartEnded;
        bench.AssertMessage($"{ended} {SeeEvents}", ended, StatusTone.Danger);
    }

    /// <summary>A Stop by the command line ends no change, so nothing is said of it.</summary>
    [DataTestMethod]
    [DataRow("change", "Silent was applied.")]
    [DataRow("start", "Dynamic was started.")]
    public async Task AStopElsewhereIsNoError(string what, string success)
    {
        using Bench bench = await Bench.BeforeAsync(what);
        await bench.DoAsync(what, 2, () =>
            bench.Client.StopThermalControlAsync(CancellationToken.None).GetAwaiter().GetResult());
        Assert.AreEqual(success, bench.Small.OperationBrief);
        Assert.IsFalse(bench.Small.OperationIsError);
        await bench.PollFor(10);
        bench.AssertNoMessage();
    }

    /// <summary>A red fault keeps its message, whatever ended Dynamic.</summary>
    [TestMethod]
    public async Task ARedFaultKeepsItsMessage()
    {
        using Bench bench = await Bench.BeforeAsync("change");
        await bench.DoAsync("change", 2, () => End(bench, "Dynamic", DynamicEnding.OutsideChange));
        const string Ended = "Dynamic ended after the change.";
        bench.AssertMessage(
            $"{Ended} {bench.Client.Status.LastFailureReason}",
            Ended,
            StatusTone.Danger);
    }

    [DataTestMethod]
    [DataRow(DynamicEnding.Pause, true)]
    [DataRow(Unknown, true)]
    [DataRow(LimitsUnknown, true)]
    [DataRow(DynamicEnding.OutsideChange, false)]
    [DataRow("a Stop elsewhere", false)]
    public async Task AFailedChangeSaysThatDynamicEndedOnlyWhereItMayHaveDoneIt(string because, bool isSaid)
    {
        using Bench bench = await Bench.BeforeAsync("change");
        bench.Client.RejectCommandsWith = Refusal;
        await bench.DoAsync("change", 3, () =>
        {
            bench.Client.RejectCommandsWith = null;
            if (because == "a Stop elsewhere")
            {
                _ = bench.Client.StopThermalControlAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                _ = bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread, because);
            }
        });
        string ended = isSaid ? " Dynamic ended." : string.Empty;
        bench.AssertMessage(
            $"Silent was not applied. The laptop is still on Balanced.{ended} {Refusal}",
            $"Silent was not applied. Still on Balanced.{ended}",
            StatusTone.Danger);
    }

    /// <summary>
    /// What was refused stays while the fans go back, and gets the end once the laptop has them. A
    /// fault takes it, as every fault does.
    /// </summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AFailedChangeWaitsForWhatBecomesOfDynamic(bool laptopTakesThem)
    {
        using Bench bench = await Bench.BeforeAsync("change");
        bench.Client.RejectCommandsWith = Refusal;
        await bench.DoAsync("change", 7, () =>
        {
            bench.Client.RejectCommandsWith = null;
            End(bench, "Dynamic");
        });
        await bench.PollFor(14);
        Assert.AreEqual(GivingBack, bench.Shell.FirstLine.Title);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            StringAssert.StartsWith(window.OperationBrief, "Silent was not applied.");
            Assert.IsFalse(window.OperationMessage!.Contains("ended", StringComparison.Ordinal));
        }

        if (laptopTakesThem)
        {
            bench.Client.GiveBackByItself();
            await bench.PollFor(1);
            bench.AssertMessage(
                $"Silent was not applied. The laptop is still on Balanced. Dynamic ended. {Refusal}",
                "Silent was not applied. Still on Balanced. Dynamic ended.",
                StatusTone.Danger);
        }
        else
        {
            await bench.PollFor(2);
            AssertRed(bench, "Dynamic", stopTriesAgain: true);
            bench.AssertNoMessage();
        }
    }

    // --- All texts together -------------------------------------------------------------------

    /// <summary>
    /// No text of both windows, of Windows' notice or for a screen reader says that the laptop slept, and
    /// none tells another story about the end than the first line.
    /// </summary>
    [DataTestMethod]
    [DataRow(DynamicEnding.Pause, true, "changed outside", "had another reason")]
    [DataRow(DynamicEnding.OutsideChange, true, "interrupted", "had another reason")]
    [DataRow(Unknown, true, "interrupted", "changed outside")]
    [DataRow(DynamicEnding.Pause, false, "changed outside", "had another reason")]
    [DataRow(DynamicEnding.OutsideChange, false, "interrupted", "had another reason")]
    [DataRow(LimitsUnknown, true, "interrupted", "changed outside")]
    [DataRow(LimitsUnknown, false, "interrupted", "changed outside")]
    public async Task NoTextTellsAnotherStory(
        string because,
        bool laptopHasTheFans,
        string otherStory,
        string anotherStory)
    {
        foreach (string what in new[] { "change", "start", "nothing" })
        {
            using Bench bench = await Bench.BeforeAsync(what);
            await bench.DoAsync(what, 2, () =>
                bench.Client.EndWithoutLock(laptopHasTheFans, Unread, because));
            for (int seconds = 0; seconds < 40; seconds += 5)
            {
                bench.AssertNoTextHas(otherStory, anotherStory, "slept", "asleep", "sleeping", "to sleep");
                bench.AssertNoTextHas("Dynamic was stopped");

                // "Sleep" is only ever an example.
                bench.AssertNoTextHasBut("sleep", "for example by a sleep");
                if (bench.Shell.FirstLine.Title == GivingBack)
                {
                    bench.AssertNoTextHasOutsideDiagnostics(
                        "can't confirm", "Restart Windows", "Runtime fault", "Not connected");
                }

                await bench.PollFor(5);
            }
        }
    }

    // --- An older service ---------------------------------------------------------------------

    /// <summary>Row 13: it says nothing about an end, so every word is the one from before.</summary>
    [DataTestMethod]
    [DataRow("ended")]
    [DataRow("fault")]
    [DataRow("message")]
    [DataRow("stopped elsewhere")]
    [DataRow("lost after a night")]
    [DataRow("silent after a night")]
    public async Task WithAnOlderServiceEverythingIsAsBefore(string state)
    {
        using Bench bench = await Bench.BeforeAsync("change", isOldService: true);
        const string Before =
            $"{ChangeEnded} Nothing is locked. {StartAgain} Diagnostics has the reason in its event list.";
        switch (state)
        {
            case "ended":
                await bench.PollFor(21);
                bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread);
                await bench.PollFor(1);
                bench.AssertLine(
                    StatusTone.Neutral,
                    Laptop,
                    "Firmware is on. BladeControl leaves the fans alone.");
                break;
            case "fault":
                await bench.PollFor(21);
                End(bench, "Dynamic");
                await bench.PollFor(1);
                AssertRed(bench, "Dynamic", stopTriesAgain: true);
                break;
            case "message":
                await bench.DoAsync("change", 2, () =>
                    bench.Client.EndWithoutLock(laptopHasTheFans: true, Unread));
                bench.AssertMessage(Before, ChangeEnded, StatusTone.Danger);
                break;
            case "stopped elsewhere":
                await bench.DoAsync("change", 2, () =>
                    bench.Client.StopThermalControlAsync(CancellationToken.None).GetAwaiter().GetResult());
                bench.AssertMessage(Before, ChangeEnded, StatusTone.Danger);
                break;
            case "lost after a night":
                bench.Sleep(Night);
                bench.Client.IsOnline = false;
                await bench.PollFor(0.5);
                Assert.AreEqual(NotConnected, bench.Shell.FirstLine.Title);
                break;
            default:
                bench.Sleep(Night);
                bench.Client.StatusGate = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _ = bench.Shell.Connection.PollOnceAsync(CancellationToken.None);
                bench.FallSilent();
                bench.AssertLine(StatusTone.Warning, NotKnown, CannotRead);
                break;
        }
    }

    // --- What the app relies on ---------------------------------------------------------------

    /// <summary>
    /// The app knows by the beginning of this sentence that the service tries again by itself, and for
    /// how long. The sample speaks it too.
    /// </summary>
    [TestMethod]
    public async Task TheSentenceAboutAnInterruptionIsTheServices()
    {
        string judge = Source("src", "BladeControl.Runtime", "LockJudge.cs");
        StringAssert.Contains(judge, "$\"BladeControl was interrupted for {InWords(duration)}.\"");
        StringAssert.Contains(
            Source("src", "BladeControl.Runtime", "StandstillWatch.cs"),
            "TimeSpan CountsFor = TimeSpan.FromSeconds(15);");
        using Bench bench = await Bench.InDynamicAsync();
        End(bench, "Dynamic");
        StringAssert.StartsWith(
            bench.Client.Status.LastFailureReason,
            "BladeControl was interrupted for ");
    }

    /// <summary>
    /// The service started anew while the app was reading its event list. The lines of the old one say
    /// nothing about the new one's, so a change in the new list is still found.
    /// </summary>
    [TestMethod]
    public async Task LinesFromBeforeANewStartOfTheServiceHideNoneOfItsLines()
    {
        List<RuntimeEventDto> lines = [Line(50)];
        var client = new ScriptedRuntimeUiClient
        {
            Status = Running(50),
            Performance = InMode("Balanced")
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        bool breaks = true;
        client.Events = after =>
        {
            var answer = new RuntimeEventBatchDto(
                client.Status,
                [.. lines.Where(line => line.Sequence > after)],
                lines[0].Sequence,
                lines[^1].Sequence,
                false);
            if (breaks)
            {
                // A command finds out first that the connection is gone.
                breaks = false;
                _ = connection.ExecuteAsync((_, _) => throw new RuntimeUiException(
                    RuntimeUiFailureKind.Transport,
                    "The pipe is gone.")).GetAwaiter().GetResult();
            }

            return answer;
        };
        await PollAsync(2);
        Assert.IsFalse(breaks);
        Assert.IsFalse(connection.IsOnline);

        // The new one has fewer lines.
        lines = [Line(1)];
        client.Status = Running(1);
        await PollAsync(2);
        Assert.IsTrue(connection.IsOnline);
        Assert.AreEqual("Balanced", connection.PerformanceInSession?.Mode.Zone1PerformanceMode);

        lines.Add(Line(12));
        client.Status = client.Status with { TotalEventCount = 12 };
        client.Performance = InMode("Silent");
        await PollAsync(6);
        Assert.AreEqual("Silent", connection.PerformanceInSession?.Mode.Zone1PerformanceMode);

        async Task PollAsync(int times)
        {
            for (int poll = 0; poll < times; poll++)
            {
                await connection.PollOnceAsync(CancellationToken.None);
            }
        }

        static RuntimeStatusDto Running(long lines) => RuntimeUiSampleData.Status(
            state: "Running",
            sessionId: Guid.NewGuid(),
            telemetry: RuntimeUiSampleData.Telemetry(),
            totalEventCount: lines);

        static RuntimeEventDto Line(long number) =>
            RuntimeUiSampleData.Event("RecoveryResult", number, "Performance state changed.");

        static PerformanceStateDto InMode(string mode) =>
            new(new RuntimeModeDto(mode, "Manual", mode, "Manual"), "Medium", "Low", 3300, 3300);
    }

    // --- Helpers ------------------------------------------------------------------------------

    /// <summary>Ends what is on by itself, and it is not confirmed that the laptop has the fans.</summary>
    private static void End(Bench bench, string who, string because = DynamicEnding.Pause)
    {
        if (who == "Fixed")
        {
            bench.Client.EndFixedBecause(because, laptopHasTheFans: false);
        }
        else
        {
            _ = bench.Client.EndWithoutLock(laptopHasTheFans: false, Unread, because);
        }
    }

    /// <summary>Everything the note's tables say about the seconds in which the fans go back.</summary>
    private static void AssertGivesBack(Bench bench, string who)
    {
        bench.AssertLine(StatusTone.Warning, GivingBack, StillWaiting);
        bench.AssertHeader("Giving the fans back", StatusTone.Warning);
        bench.AssertTile(Display.Unavailable, "not known", StatusTone.Warning);
        FirstLineViewModel line = bench.Shell.FirstLine;
        Assert.IsNull(line.Sign);
        Assert.IsTrue(line.ShowsStop, "The Stop button stays.");
        Assert.IsFalse(line.ShowsFilledStop);
        Assert.AreEqual($"Stop {who}", line.StopName);
        Assert.AreEqual("Wait a moment", bench.Shell.Performance.Note);
        Assert.AreEqual("Wait a moment", bench.Shell.FansThermal.Note);
        const string Wait = "BladeControl is giving the fans back to the laptop. Wait a moment.";
        Assert.AreEqual(Wait, bench.Shell.Connection.StaticProfileBlockedReason);
        Assert.AreEqual(Wait, bench.Shell.Connection.PerformanceBlockedReason);
        Assert.AreEqual(Wait, bench.Shell.FansThermal.StartBlockedReason);
        bench.AssertNobodyIsAlarmed();
        DiagnosticItem ready = bench.Shell.Row("Thermal ownership ready");
        Assert.AreEqual("Not now", ready.Value);
        Assert.AreEqual(Wait, ready.Detail);
        Assert.AreEqual(StatusTone.Warning, ready.Tone);
        Assert.AreEqual(
            bench.Client.Status.LastFailureReason,
            bench.Shell.Row("Last failure").Value);
    }

    private static void AssertRed(Bench bench, string who, bool stopTriesAgain)
    {
        bool isFixed = who == "Fixed";
        bench.AssertLine(
            StatusTone.Danger,
            CannotConfirm,
            "Diagnostics has the reason.",
            stopTriesAgain
                ? $"Stop {who} asks the laptop once more to take them. If this stays, restart Windows."
                : Restart,
            isFixed
                ? "A Fixed speed may still be on. Not watching temperature. The fans will not speed up if " +
                    "the laptop gets hot. Its own slowdown and shutdown protection still works."
                : null);
        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
        bench.AssertTile(Display.Unavailable, "runtime fault", StatusTone.Danger);
        Assert.IsNotNull(bench.Shell.WhatToDo);
        Assert.IsNotNull(TroubleNotice.For(bench.Shell.Connection));
        Assert.AreEqual(bench.Shell.FirstLine.Message.FullText, bench.Shell.EmergencyAnnouncement);
        Assert.IsNotNull(bench.Shell.EmergencySubject);
    }

    private static void AssertAfterWaking(Bench bench, bool hadDynamic)
    {
        Assert.IsTrue(bench.Shell.Connection.IsOnline, "It is not called lost.");
        bench.AssertLine(StatusTone.Neutral, Reading);
        bench.AssertHeader("Reading who controls the fans", StatusTone.Neutral);
        bench.AssertTile(Display.Unavailable, "reading", StatusTone.Neutral);
        Assert.AreEqual("Reading…", bench.Shell.Performance.Note);
        Assert.AreEqual("Reading…", bench.Shell.FansThermal.Note);
        Assert.AreEqual("Reading…", bench.Shell.Row("Performance").Value);
        Assert.AreEqual(hadDynamic, bench.Shell.FirstLine.ShowsStop);
        Assert.AreEqual(string.Empty, bench.Shell.FirstLine.Note);
        bench.AssertNobodyIsAlarmed();
    }

    private static string Source(params string[] file)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
            {
                return File.ReadAllText(Path.Combine([directory.FullName, .. file]));
            }
        }

        throw new InvalidOperationException("Could not locate BladeControl.sln.");
    }

    private static async Task Press(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    private static void SetFixed(FakeRuntimeUiClient client)
    {
        client.Status = client.Status with
        {
            State = "Stopped",
            CurrentProfile = "Fan/Fixed",
            CurrentEffectiveFanTargetRpm = 3500,
            StopWouldHandOver = true,
            FixedProtection = null
        };
        SetFans(client, "Manual", "Manual", 3500, 3500);
    }

    /// <summary>What the laptop is read in.</summary>
    private static void SetFans(FakeRuntimeUiClient client, string zone1, string zone2, int fan1, int fan2)
    {
        RuntimeModeDto mode = client.PerformanceState.Mode with
        {
            Zone1FanMode = zone1,
            Zone2FanMode = zone2
        };
        client.PerformanceState = client.PerformanceState with
        {
            Mode = mode,
            Fan1Rpm = fan1,
            Fan2Rpm = fan2
        };
        client.FanState = new FanStateDto(mode, fan1, fan2);
    }

    /// <summary>Somebody who sits there and looks at another program.</summary>
    private sealed class Someone : IUserAttention
    {
        public bool IsWindowInFront { get; set; }

        public bool CanSeeMessage => true;
    }
}
