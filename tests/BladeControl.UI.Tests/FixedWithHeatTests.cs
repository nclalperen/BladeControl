using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// A Fixed that the service watches: heat speeds both fans up, and the service can end it. What both
/// windows say in every state of it, and that with a service from before that nothing has changed.
/// </summary>
[TestClass]
public sealed partial class FixedWithHeatTests
{
    private const string NotKnown = "Not known who controls the fans.";
    private const string Reading = "Reading who controls the fans.";
    private const string Laptop = "The laptop controls the fans.";
    private const string CannotRead = "BladeControl can't read them right now.";
    private const string PressFirmware = "Press Firmware to give them back to the laptop.";
    private const string SpeedsUp = "If the laptop gets too hot, both fans speed up.";
    private const string Highest =
        "This is the highest speed. If the laptop gets too hot and stays so, it takes over and Fixed " +
        "ends.";
    private const string NobodyKnows =
        "A Fixed speed may still be on. Not known if anything watches the temperature.";
    private const string IgnoresHeat =
        "The fans will not speed up if the laptop gets hot. Its own slowdown and shutdown " +
        "protection still works.";
    private const string NotWatched = "A Fixed speed may still be on. Not watching temperature. " + IgnoresHeat;
    private const string CannotConfirm = "BladeControl can't confirm who controls the fans.";
    private const string OutsideChange = "OutsideChange";
    private const string LimitsUnknown = "LimitsUnknown";
    private const string Refusal = "The firmware did not confirm the change.";

    // --- Every state: who controls the fans ---------------------------------------------------

    /// <summary>Row 1. The service checks the fans itself, so its word is enough.</summary>
    [DataTestMethod]
    [DataRow("fresh", false)]
    [DataRow("old", false)]
    [DataRow("failed", false)]
    [DataRow("none", false)]
    [DataRow("fresh", true)]
    [DataRow("old", true)]
    [DataRow("failed", true)]
    [DataRow("none", true)]
    public async Task AWatchedFixedIsOnUnlessAFreshLookSpeaksAgainstIt(string look, bool isRaised)
    {
        using var bench = new Bench();
        SetFixed(bench.Client, 3500, 3500);
        bench.Client.RejectReadsWith = look == "none" ? "The laptop did not answer." : null;
        await bench.PollFor(1);
        if (isRaised)
        {
            bench.Client.RaiseFixed();
            await bench.PollFor(1);
        }

        if (look == "old")
        {
            bench.Shell.Connection.SetWindowOnScreen(false);
            await bench.PollFor(26);
        }
        else if (look == "failed")
        {
            bench.Client.RejectReadsWith = "The laptop did not answer.";
            await bench.PollFor(26);
        }

        if (isRaised)
        {
            bench.AssertLine(
                StatusTone.Warning,
                "Heat has raised the fans to 5,000 RPM.",
                "They go back to 3,500 RPM once the laptop is cooler.");
        }
        else
        {
            bench.AssertLine(StatusTone.Neutral, "Fixed 3,500 RPM.", SpeedsUp);
        }

        bench.AssertMarks(ChoiceMark.NotInUse, ChoiceMark.InUse, ChoiceMark.NotInUse);
    }

    /// <summary>Row 2.</summary>
    [DataTestMethod]
    [DataRow("Auto", "Manual", false)]
    [DataRow("Manual", "Auto", false)]
    [DataRow("Auto", "Auto", false)]
    [DataRow("Manual", "Auto", true)]
    public async Task AFreshLookThatFindsAFanNotInManualIsBelieved(string fan1, string fan2, bool isRaised)
    {
        using Bench bench = await Bench.InFixedAsync();
        if (isRaised)
        {
            bench.Client.RaiseFixed();
        }

        SetFans(bench.Client, fan1, fan2, isRaised ? 5000 : 3500, isRaised ? 5000 : 3500);
        await bench.PollFor(11);

        bench.AssertLine(
            StatusTone.Warning,
            NotKnown,
            "A Fixed speed may still be on.",
            PressFirmware);
        bench.AssertHeader("Fixed may still be on", StatusTone.Warning);
        bench.AssertMarks(ChoiceMark.NotInUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
    }

    /// <summary>Row 2, while the app itself is changing it.</summary>
    [TestMethod]
    public async Task WhileTheAppIsChangingItTheFansAreOnlyBeingRead()
    {
        using Bench bench = await Bench.InFixedAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = gate;
        AsyncRelayCommand firmware = bench.Shell.FansThermal.ApplyFirmwareAutoCommand;
        firmware.Execute(null);
        try
        {
            await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
            bench.Refresh();
            bench.AssertLine(StatusTone.Neutral, Reading);
        }
        finally
        {
            bench.Client.StatusGate = null;
            gate.SetResult();
            await UiTestWait.UntilAsync(() => !firmware.IsRunning);
        }

        await bench.PollFor(1);
        Assert.AreEqual(Laptop, bench.Shell.FirstLine.Title);
    }

    /// <summary>Row 3. Pressing something would hang like everything else.</summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AServiceThatFellSilentInAWatchedFixedLeavesItOpenWhetherAnythingWatches(
        bool isRaised)
    {
        using Bench bench = await Bench.InFixedAsync();
        if (isRaised)
        {
            bench.Client.RaiseFixed();
            await bench.PollFor(1);
        }

        bench.FallSilent();
        bench.AssertLine(StatusTone.Warning, NotKnown, NobodyKnows);
        bench.AssertHeader("Fixed may still be on", StatusTone.Warning);
        bench.AssertMarks(ChoiceMark.NotInUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
        bench.AssertNoTextMatches(IgnoringHeat());
    }

    /// <summary>Row 4.</summary>
    [TestMethod]
    public async Task ALostServiceLeavesItOpenWhetherAnythingWatches()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.IsOnline = false;
        await bench.PollFor(1);

        bench.AssertLine(
            StatusTone.Danger,
            "Not connected to the BladeControl service.",
            "It can't tell you who controls the fans. Diagnostics has the technical reason.",
            warning: NobodyKnows);
        Assert.AreEqual("Service lost", bench.Shell.FirstLine.Sign);
        bench.AssertNoTextMatches(IgnoringHeat());
    }

    /// <summary>
    /// Row 5. A change failed: the service keeps the name of the Fixed, perhaps with its old speed, and
    /// nobody watches it. That both fans are in Manual makes it no better.
    /// </summary>
    [DataTestMethod]
    [DataRow("Manual", "Manual", 3500)]
    [DataRow("Manual", "Manual", 0)]
    [DataRow("Auto", "Manual", 3500)]
    [DataRow("Auto", "Auto", 0)]
    public async Task AFixedThatNobodyWatchesKeepsTodaysWarning(string fan1, string fan2, int speed)
    {
        using var bench = new Bench();
        SetFixed(bench.Client, 3500, 3500);
        SetFans(bench.Client, fan1, fan2, speed, speed);
        bench.Client.Status = bench.Client.Status with
        {
            CurrentEffectiveFanTargetRpm = speed == 0 ? null : speed,
            FixedProtection = new FixedProtection(false)
        };
        await bench.PollFor(12);

        bench.AssertLine(
            StatusTone.Warning,
            NotKnown,
            "A Fixed speed may still be on, and it does not watch temperature.",
            PressFirmware,
            IgnoresHeat);
        bench.AssertHeader("Fixed may still be on", StatusTone.Warning);
        bench.AssertMarks(ChoiceMark.NotInUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
    }

    /// <summary>Row 7: until the fans were read in Auto, the line does not say that it ended.</summary>
    [DataTestMethod]
    [DataRow("Manual", "Manual", PressFirmware)]
    [DataRow("Auto", "Manual", PressFirmware)]
    [DataRow("not read", "not read", CannotRead)]
    public async Task AnEndIsNotSaidWhileItIsNotKnownWhoHasTheFans(string fan1, string fan2, string words)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(FixedProtection.Heat);
        if (fan1 == "not read")
        {
            bench.Client.RejectReadsWith = "The laptop did not answer.";
        }
        else
        {
            SetFans(bench.Client, fan1, fan2, 3500, 3500);
        }

        await bench.PollFor(30);
        bench.AssertLine(StatusTone.Warning, NotKnown, words);
        bench.AssertNoTextMatches(EndedAndSoOn());
    }

    /// <summary>
    /// Row 7, and the step from "on" to "ended": the old look is dropped at once, so nothing yellow
    /// flashes in between and the new look comes in the same poll.
    /// </summary>
    [TestMethod]
    public async Task BetweenOnAndEndedTheFansAreOnlyBeingRead()
    {
        using Bench bench = await Bench.InFixedAsync();
        await bench.PollFor(3);
        var titles = new List<string>();
        bench.Shell.FirstLine.PropertyChanged += (object? _, PropertyChangedEventArgs args) =>
        {
            if (args.PropertyName == nameof(FirstLineViewModel.Title) &&
                titles.LastOrDefault() != bench.Shell.FirstLine.Title)
            {
                titles.Add(bench.Shell.FirstLine.Title);
            }
        };
        string ended = $"Fixed ended at {bench.Clock()}. {Laptop}";
        bench.Client.EndFixedBecause(FixedProtection.Pause);
        await bench.PollFor(0.5);

        CollectionAssert.IsSubsetOf(titles, new[] { "Fixed 3,500 RPM.", Reading, ended });
        CollectionAssert.Contains(titles, Reading);
        Assert.AreEqual(ended, bench.Shell.FirstLine.Title);
    }

    /// <summary>
    /// Row 8. The fault comes before "ended", and what it says about Fixed is true: nobody watches.
    /// </summary>
    [DataTestMethod]
    [DataRow(null, false)]
    [DataRow(FixedProtection.Pause, false)]
    [DataRow(FixedProtection.Heat, false)]
    [DataRow(FixedProtection.Emergency, false)]
    [DataRow(null, true)]
    [DataRow(FixedProtection.Pause, true)]
    [DataRow(FixedProtection.Emergency, true)]
    public async Task AFaultAfterFixedKeepsItsWords(string? because, bool afterDynamic)
    {
        using Bench bench = await Bench.InFixedAsync(afterDynamic);
        if (because is null)
        {
            bench.Client.EndFixedWithoutLock(laptopHasTheFans: false, "No answer.");
        }
        else
        {
            bench.Client.EndFixedBecause(because, laptopHasTheFans: false);
        }

        // After a pause the service tries for 15 seconds by itself. Only then it is a fault.
        await bench.PollFor(because == FixedProtection.Pause ? 16 : 1);
        bench.AssertLine(
            StatusTone.Danger,
            CannotConfirm,
            "Diagnostics has the reason.",
            "Stop Fixed asks the laptop once more to take them. If this stays, restart Windows.",
            NotWatched);
        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
        Assert.AreEqual("Stop Fixed", bench.Shell.FirstLine.StopName);
        bench.AssertNoTextMatches(EndedAndSoOn());
    }

    /// <summary>
    /// Row 9. BladeControl found the fans in Auto, so no Fixed can still be on, and a Stop has nothing
    /// to hand over.
    /// </summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AFaultWithNothingToHandOverDoesNotSpeakOfAFixed(bool afterDynamic)
    {
        using Bench bench = await Bench.InFixedAsync(afterDynamic);
        bench.Client.FailsToPutBackAfterFixed = "The mode could not be put back.";
        await Press(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
        await bench.PollFor(1);

        bench.AssertLine(
            StatusTone.Danger,
            CannotConfirm,
            "Diagnostics has the reason.",
            "Restart Windows. Choose Restart, not Shut down.");
        Assert.AreEqual("Stop Fixed", bench.Shell.FirstLine.StopName);
        Assert.IsFalse(
            TroubleNotice.For(bench.Shell.Connection)!.Text.Contains("Fixed", StringComparison.Ordinal));
    }

    /// <summary>Row 10. Its words about Dynamic are the ones of every emergency.</summary>
    [TestMethod]
    public async Task AnEmergencyKeepsItsWords()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.Status = bench.Client.Status with
        {
            State = "EmergencyHandoff",
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            EmergencyStatus = LostReading,
            StopWouldHandOver = false
        };
        await bench.PollFor(1);

        bench.AssertLine(
            StatusTone.Warning,
            "Temperature readings stopped. The laptop now controls the fans.",
            "CPU temperature was missing or out of date.",
            "Fan control is locked until you restart Windows. Choose Restart, not Shut down.");
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
    }

    /// <summary>Row 11.</summary>
    [TestMethod]
    public async Task FansThatSomethingElseLeftInManualAreNoEndOfAFixed()
    {
        using var bench = new Bench();
        SetFans(bench.Client, "Manual", "Manual", 3500, 3500);
        await bench.PollFor(1);
        bench.AssertLine(StatusTone.Warning, NotKnown, PressFirmware);
    }

    // --- The words ----------------------------------------------------------------------------

    [TestMethod]
    public async Task AFixedThatIsOnlyChosenSaysWhatItWillDo()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);
        Assert.AreEqual(Laptop, bench.Shell.FirstLine.Title);

        await Press(bench.Small.ApplyFixedCommand);
        Assert.IsFalse(bench.Small.Fans.HasFixedNotice, "Once it is on, the first line says it.");
        Assert.IsFalse(bench.Full.Fans.HasFixedNotice);
    }

    /// <summary>At the highest speed on both fans, heat has nothing to speed up.</summary>
    [TestMethod]
    public async Task AFixedThatIsOnlyChosenPromisesNoMoreThanTheHighestSpeed()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        FansThermalViewModel fans = bench.Shell.FansThermal;
        int told = 0;
        fans.PropertyChanged += (_, args) =>
            told += args.PropertyName == nameof(FansThermalViewModel.FixedNoticeDetail) ? 1 : 0;

        // Linked, so one slider moves both.
        fans.Fan1Target = 4900;
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);
        told = 0;
        fans.Fan1Target = 5000;
        Assert.AreNotEqual(0, told, "The box follows the slider at once.");
        bench.AssertNotice("Fixed keeps one speed.", Highest);
        Assert.AreEqual(StatusTone.Neutral, fans.FixedNoticeTone);

        told = 0;
        fans.Fan2Target = 3500;
        Assert.AreNotEqual(0, told);
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);

        // Only one of them at the highest speed: the other can still speed up.
        fans.LinkFans = false;
        fans.Fan1Target = 5000;
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);
        fans.Fan1Target = 3500;
        fans.Fan2Target = 5000;
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);
        fans.Fan1Target = 5000;
        bench.AssertNotice("Fixed keeps one speed.", Highest);

        // Once it is on, the first line says the same.
        await Press(bench.Small.ApplyFixedCommand);
        await bench.PollFor(1);
        Assert.IsFalse(fans.HasFixedNotice);
        bench.AssertLine(StatusTone.Neutral, "Fixed 5,000 RPM.", Highest);
    }

    [TestMethod]
    public async Task ASilentServiceChangesNothingInTheBoxAndALostOneClosesIt()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        bench.Shell.FansThermal.Fan1Target = 5000;
        bench.FallSilent();
        bench.AssertNotice("Fixed keeps one speed.", Highest);
        await bench.LoseServiceAsync();
        Assert.IsFalse(bench.Shell.FansThermal.HasFixedNotice);
    }

    /// <summary>The service gave the fans back by itself, just before the press.</summary>
    [DataTestMethod]
    [DataRow(true, "Fixed had already ended. Nothing was changed.")]
    [DataRow(false, "The laptop has taken the fans.")]
    public async Task AStopOfAFixedThatWasOverSaysSo(bool wasOver, string words)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(FixedProtection.Pause, laptopHasTheFans: false);
        await bench.PollFor(1);
        Assert.AreEqual("Stop Fixed", bench.Shell.FirstLine.StopName);
        if (wasOver)
        {
            bench.Client.GiveBackByItself();
        }

        await Press(bench.Small.StopDynamicCommand);
        await bench.PollFor(1);
        bench.AssertMessage(words, StatusTone.Neutral);
        Assert.AreEqual("Stopped", bench.Shell.Connection.RuntimeStateName);
    }

    [DataTestMethod]
    [DataRow(3500, 3500, "Fixed 3,500 RPM.", SpeedsUp)]
    [DataRow(3500, 4200, "Fixed 3,500 RPM and 4,200 RPM.", SpeedsUp)]
    [DataRow(3500, 5000, "Fixed 3,500 RPM and 5,000 RPM.", SpeedsUp)]
    [DataRow(
        5000, 5000, "Fixed 5,000 RPM.",
        Highest)]
    public async Task AFixedThatIsOnIsCalm(int fan1, int fan2, string title, string detail)
    {
        using Bench bench = await Bench.InFixedAsync(fan1: fan1, fan2: fan2);
        bench.AssertLine(StatusTone.Neutral, title, detail);
        bench.AssertHeader(
            fan1 == fan2 ? $"Fixed · {fan1:N0} RPM" : $"Fixed · {fan1:N0} and {fan2:N0} RPM",
            StatusTone.Neutral);
        bench.AssertTile(
            fan1 == fan2 ? $"{fan1:N0}" : $"{fan1:N0} and {fan2:N0}",
            "RPM, asked for",
            StatusTone.Good,
            hasTwo: fan1 != fan2);
        bench.AssertChosen(fan1, fan2);
        Assert.IsNull(TroubleNotice.For(bench.Shell.Connection));
    }

    [DataTestMethod]
    [DataRow(
        3500, 3500, FixedProtection.Cpu, "Heat has raised the fans to 5,000 RPM.",
        "They go back to 3,500 RPM once the laptop is cooler.")]
    [DataRow(
        3500, 3500, FixedProtection.Gpu, "Heat has raised the fans to 5,000 RPM.",
        "They go back to 3,500 RPM once the laptop is cooler.")]
    [DataRow(
        3500, 4200, FixedProtection.Both, "Heat has raised the fans to 5,000 RPM.",
        "They go back to 3,500 and 4,200 RPM once the laptop is cooler.")]
    [DataRow(
        3500, 5000, FixedProtection.Cpu, "Heat has raised the fans to 5,000 RPM.",
        "They go back to 3,500 and 5,000 RPM once the laptop is cooler.")]
    [DataRow(
        5000, 5000, FixedProtection.Cpu, "Fixed 5,000 RPM. The laptop got too hot.",
        "The fans can't run faster. If it gets hotter and stays so, the laptop takes over and Fixed " +
            "ends.")]
    public async Task ARaisedFixedIsYellowAndKeepsTheChosenSpeeds(
        int fan1,
        int fan2,
        string because,
        string title,
        string detail)
    {
        using Bench bench = await Bench.InFixedAsync(fan1: fan1, fan2: fan2);
        bench.Client.RaiseFixed(because);

        // Also once the laptop itself was read again, at the raised speed.
        foreach (double seconds in new[] { 0.5, 11 })
        {
            await bench.PollFor(seconds);
            bench.AssertLine(StatusTone.Warning, title, detail);

            // At 5,000 on both fans nothing was raised.
            bool isRaised = Math.Min(fan1, fan2) < 5000;
            bench.AssertHeader(
                isRaised ? "Fixed · raised to 5,000 RPM" : "Fixed · 5,000 RPM",
                StatusTone.Warning);
            bench.AssertTile(
                "5,000",
                isRaised ? "RPM, raised by heat" : "RPM, asked for",
                StatusTone.Warning,
                hasTwo: false);
            bench.AssertChosen(fan1, fan2);
            Assert.AreEqual("5,000 RPM", bench.Shell.FansThermal.EffectiveFanTarget);
            Assert.IsFalse(bench.Small.Fans.HasFixedNotice);
            Assert.IsNull(TroubleNotice.For(bench.Shell.Connection), "Windows says nothing of it.");
        }
    }

    [TestMethod]
    public async Task OnceItIsCoolerTheFixedIsOnAsBefore()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.RaiseFixed();
        await bench.PollFor(11);
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(0.5);
        bench.AssertLine(StatusTone.Neutral, "Fixed 3,500 RPM.", SpeedsUp);
        bench.AssertTile("3,500", "RPM, asked for", StatusTone.Good, hasTwo: false);
    }

    /// <summary>Row 6 of the states.</summary>
    [DataTestMethod]
    [DataRow(
        FixedProtection.Heat,
        "It got too hot for this speed again and again. Choose a higher speed or Dynamic once it is " +
            "cooler.",
        StatusTone.Warning)]
    [DataRow(
        FixedProtection.Emergency,
        "The laptop got too hot. Nothing is locked. Choose Fixed again once it is cooler.",
        StatusTone.Warning)]
    [DataRow(
        FixedProtection.Pause,
        "BladeControl was interrupted, for example by a sleep. Choose Fixed again if you want it.",
        StatusTone.Neutral)]
    [DataRow(
        OutsideChange,
        "The mode or a level was changed outside BladeControl. Nothing is locked. Choose Fixed again " +
            "if you want it.",
        StatusTone.Warning)]
    [DataRow(
        LimitsUnknown,
        "The graphics card did not name its temperature limits. Nothing is locked. Choose Fixed again " +
            "if you want it.",
        StatusTone.Warning)]
    [DataRow(
        "SomethingNew",
        "Nothing is locked. Diagnostics has the reason in its event list.",
        StatusTone.Warning)]
    public async Task AnEndSaysWhenAndWhyAndWhatToDo(string because, string detail, StatusTone tone)
    {
        using Bench bench = await Bench.InFixedAsync();
        await bench.PollFor(3);
        string at = bench.Clock();
        bench.Client.EndFixedBecause(because);
        await bench.PollFor(0.5);

        bench.AssertLine(tone, $"Fixed ended at {at}. {Laptop}", detail);
        bench.AssertHeader("Firmware · the laptop decides", StatusTone.Neutral);
        bench.AssertTile("Auto", "the laptop decides", StatusTone.Neutral, hasTwo: false);
        bench.AssertMarks(ChoiceMark.InUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
        Assert.IsNull(TroubleNotice.For(bench.Shell.Connection), "Windows says nothing of it.");

        // It stays until something was started again, and then it says which day that was.
        string day = bench.Day();
        await bench.LaterAsync(TimeSpan.FromHours(24));
        bench.AssertLine(tone, $"Fixed ended on {day} at {at}. {Laptop}", detail);
    }

    /// <summary>The sample's event begins as the service's own does (LockExcuse.Describe).</summary>
    [TestMethod]
    public async Task TheEventOfAnEndFromOutsideNamesTheModeAndTheLevel()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(OutsideChange);
        RuntimeEventBatchDto events =
            await bench.Client.GetEventsAsync(0, 500, CancellationToken.None);
        Assert.IsTrue(events.Events.Any(item => item.Message.StartsWith(
            "The mode or a level was changed outside BladeControl. Fixed ended.",
            StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task TheEventOfAnEndWithoutLimitsNamesTheGraphicsCard()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(LimitsUnknown);
        RuntimeEventBatchDto events =
            await bench.Client.GetEventsAsync(0, 500, CancellationToken.None);
        Assert.AreEqual(
            "The graphics card did not name its temperature limits. Fixed ended. The laptop has the " +
                "fans. Nothing is locked.",
            events.Events.Last().Message);
    }

    /// <summary>
    /// Word for word what the service says when heat ended Fixed (BladeRuntime.EndWithoutLock with
    /// LockExcuse.Heat), and after it the reading. While the laptop has not confirmed that it has
    /// the fans, it is the reason of the fault too.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, "Fixed ended and the laptop has the fans. Nothing is locked. ")]
    [DataRow(
        false,
        "Fixed ended, but it is not confirmed that the laptop has the fans. Stop tries again. " +
            "Nothing is locked. ")]
    public async Task TheEventOfAnEndByHeatIsTheServices(bool laptopHasTheFans, string end)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(FixedProtection.Emergency, laptopHasTheFans);
        RuntimeEventBatchDto events =
            await bench.Client.GetEventsAsync(0, 500, CancellationToken.None);

        string message = events.Events.Last().Message;
        Assert.AreEqual(
            $"The CPU or the GPU got too hot. {end}Emergency firmware handoff required: CPU Package " +
                "temperature held at or above 95 C for 10 consecutive samples (latest 96.0 C).",
            message);
        Assert.AreEqual(laptopHasTheFans ? null : message, events.Status.LastFailureReason);
    }

    /// <summary>The same rows for a Dynamic that ended without a lock.</summary>
    [DataTestMethod]
    [DataRow(
        FixedProtection.Pause,
        "BladeControl was interrupted, for example by a sleep. Start Dynamic again when you want it.",
        StatusTone.Neutral)]
    [DataRow(
        OutsideChange,
        "The mode or a level was changed outside BladeControl. Nothing is locked. Start Dynamic again " +
            "when you want it.",
        StatusTone.Warning)]
    [DataRow(
        LimitsUnknown,
        "The graphics card did not name its temperature limits. Nothing is locked. Start Dynamic again " +
            "when you want it.",
        StatusTone.Warning)]
    [DataRow(
        "SomethingNew",
        "Nothing is locked. Diagnostics has the reason in its event list.",
        StatusTone.Warning)]
    public void AnEndOfDynamicHasTheSameRows(string because, string detail, StatusTone tone)
    {
        var at = new DateTimeOffset(2026, 12, 23, 23, 40, 0, TimeSpan.Zero);
        Assert.AreEqual(
            new CoolingWords($"Dynamic ended at 23:40. {Laptop}", detail, tone),
            FixedMessage.Ended("Dynamic", because, at, at.AddMinutes(19), TimeZoneInfo.Utc));
        Assert.AreEqual(
            $"Dynamic ended on {at:d MMM} at 23:40. {Laptop}",
            FixedMessage.Ended("Dynamic", because, at, at.AddMinutes(20), TimeZoneInfo.Utc).Title);
    }

    [DataTestMethod]
    [DataRow("Firmware")]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task ThePressThatWorksEndsTheWordsAboutTheEnd(string press)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(FixedProtection.Heat);
        await bench.PollFor(1);
        StringAssert.StartsWith(bench.Shell.FirstLine.Title, "Fixed ended at ");

        FansThermalViewModel fans = bench.Shell.FansThermal;
        AsyncRelayCommand command = press switch
        {
            "Firmware" => fans.ApplyFirmwareAutoCommand,
            "Fixed" => fans.ApplyFixedCommand,
            _ => fans.StartDynamicCommand
        };

        bench.Client.RejectCommandsWith = Refusal;
        await Press(command);
        StringAssert.StartsWith(
            bench.Shell.FirstLine.Title,
            "Fixed ended at ",
            "A press that failed changes nothing.");

        bench.Client.RejectCommandsWith = null;
        await Press(command);
        await bench.PollFor(1);
        Assert.AreEqual(
            press switch
            {
                "Firmware" => Laptop,
                "Fixed" => "Fixed 3,500 RPM.",
                _ => "Dynamic controls the fans."
            },
            bench.Shell.FirstLine.Title);
    }

    // --- The same elsewhere -------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(3500, 3500, "Dynamic's curve is not in use. The fans stay on the flat line until it gets too hot.")]
    [DataRow(
        3500, 4200,
        "Dynamic's curve is not in use. The fans stay on the flat lines until it gets too hot: 3,500 " +
            "and 4,200 RPM.")]
    public async Task ThePictureShowsTheChosenSpeedsAndUntilWhenTheyHold(int fan1, int fan2, string words)
    {
        using Bench bench = await Bench.InFixedAsync(fan1: fan1, fan2: fan2);
        foreach (bool isRaised in new[] { false, true })
        {
            if (isRaised)
            {
                bench.Client.RaiseFixed();
                await bench.PollFor(11);
            }

            FansThermalViewModel fans = bench.Shell.FansThermal;
            Assert.AreEqual(words, fans.CurveNote);
            Assert.AreEqual((fan1, fan2), fans.Picture?.Fixed);
            Assert.AreEqual("The same until it gets too hot.", fans.Picture?.Why);
            StringAssert.EndsWith(fans.Picture!.Summary, "The same until it gets too hot.");
        }
    }

    [DataTestMethod]
    [DataRow("on", "The fans are on Fixed 3,500 RPM.")]
    [DataRow("raised", "Fixed is on. Heat has raised the fans to 5,000 RPM.")]
    [DataRow("raised, one at 5,000", "Fixed is on. Heat has raised the fans to 5,000 RPM.")]
    [DataRow("too hot at 5,000", "The fans are on Fixed 5,000 RPM.")]
    [DataRow("ended", Laptop)]
    public async Task AFailedChangeSaysWhatIsOnInstead(string state, string words)
    {
        using Bench bench = await Bench.InFixedAsync(
            fan1: state == "too hot at 5,000" ? 5000 : 3500,
            fan2: state is "too hot at 5,000" or "raised, one at 5,000" ? 5000 : 3500);
        if (state is "raised" or "raised, one at 5,000" or "too hot at 5,000")
        {
            bench.Client.RaiseFixed();
        }
        else if (state == "ended")
        {
            bench.Client.EndFixedBecause(FixedProtection.Heat);
        }

        await bench.PollFor(1);
        bench.Client.RejectCommandsWith = Refusal;
        FansThermalViewModel fans = bench.Shell.FansThermal;

        // Once it has ended, Firmware is what is on already.
        await Press(state == "ended" ? fans.ApplyFixedCommand : fans.ApplyFirmwareAutoCommand);
        bench.AssertMessage(
            $"{(state == "ended" ? "Fixed" : "Firmware")} was not applied. {words} {Refusal}",
            StatusTone.Danger);
    }

    /// <summary>
    /// While Fixed is watched nothing in either window says that it ignores heat, or calls the speed
    /// that was read from the laptop the one that was chosen.
    /// </summary>
    [DataTestMethod]
    [DataRow(3500, 3500, false)]
    [DataRow(3500, 4200, false)]
    [DataRow(5000, 5000, false)]
    [DataRow(3500, 3500, true)]
    [DataRow(3500, 4200, true)]
    public async Task NoTextSaysThatAWatchedFixedIgnoresHeat(int fan1, int fan2, bool isRaised)
    {
        using Bench bench = await Bench.InFixedAsync(fan1: fan1, fan2: fan2);
        if (isRaised)
        {
            bench.Client.RaiseFixed();
        }

        await bench.PollFor(11);
        foreach (CoolingMode? open in new CoolingMode?[] { null, CoolingMode.DynamicCurve, CoolingMode.Fixed })
        {
            if (open is not null)
            {
                bench.Shell.FansThermal.Mode = open;
                bench.Refresh();
            }

            bench.AssertNoTextMatches(IgnoringHeat());
            if (isRaised)
            {
                bench.AssertNoTextMatches(RaisedCalledChosen());
            }
        }
    }

    // --- Heat that ends it locks nothing ------------------------------------------------------

    /// <summary>Also in an app that was opened after it had ended.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HeatThatEndsFixedLocksNothing(bool hasSeenIt)
    {
        using Bench bench = hasSeenIt ? await Bench.InFixedAsync() : new Bench();
        if (!hasSeenIt)
        {
            SetFixed(bench.Client, 3500, 3500);
        }

        string at = bench.Clock();
        bench.Client.EndFixedBecause(FixedProtection.Emergency);
        await bench.PollFor(1);

        bench.AssertLine(
            StatusTone.Warning,
            $"Fixed ended at {at}. {Laptop}",
            "The laptop got too hot. Nothing is locked. Choose Fixed again once it is cooler.");
        Assert.IsNull(bench.Shell.FirstLine.Sign);
        Assert.IsNull(WhatToDo.For(bench.Shell.Connection));
        Assert.IsNull(TroubleNotice.For(bench.Shell.Connection), "Windows says nothing of it.");
        Assert.IsTrue(bench.Shell.Connection.CanApplyStaticProfile);
        bench.AssertNoTextMatches(LocksOrRestarts());
    }

    /// <summary>The laptop did not confirm that it has the fans, and a Stop asks it once more.</summary>
    [TestMethod]
    public async Task StopEndsAFixedThatHeatEndedUnconfirmed()
    {
        using Bench bench = await Bench.InFixedAsync();
        string at = bench.Clock();
        bench.Client.EndFixedBecause(FixedProtection.Emergency, laptopHasTheFans: false);
        await bench.PollFor(1);
        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
        Assert.AreEqual("Stop Fixed", bench.Shell.FirstLine.StopName);

        await Press(bench.Small.StopDynamicCommand);
        await bench.PollFor(1);
        bench.AssertMessage("The laptop has taken the fans.", StatusTone.Neutral);
        Assert.AreEqual("Stopped", bench.Shell.Connection.RuntimeStateName);
        bench.AssertLine(
            StatusTone.Warning,
            $"Fixed ended at {at}. {Laptop}",
            "The laptop got too hot. Nothing is locked. Choose Fixed again once it is cooler.");
        bench.AssertNoTextMatches(LocksOrRestarts());
    }

    [DataTestMethod]
    [DataRow("chosen at 5,000")]
    [DataRow("on")]
    [DataRow("on at 5,000")]
    [DataRow("raised")]
    [DataRow("too hot at 5,000")]
    public async Task NoTextOfAFixedPromisesALock(string state)
    {
        using var bench = new Bench();
        if (state == "chosen at 5,000")
        {
            await bench.PollFor(1);
            bench.Small.SelectFixedCommand.Execute(null);
            bench.Shell.FansThermal.Fan1Target = 5000;
            bench.AssertNotice("Fixed keeps one speed.", Highest);
        }
        else
        {
            int speed = state is "on" or "raised" ? 3500 : 5000;
            SetFixed(bench.Client, speed, speed);
            await bench.PollFor(1);
            if (state is "raised" or "too hot at 5,000")
            {
                bench.Client.RaiseFixed();
                await bench.PollFor(1);
            }
        }

        bench.AssertNoTextMatches(LocksOrRestarts());
    }

    /// <summary>Dynamic locks after heat and Fixed does not, and the windows are told when it changes.</summary>
    [TestMethod]
    public async Task TheSentenceUnderTheMarksFollowsWhatIsOn()
    {
        const string ofDynamic =
            "If a chip stays at its white mark, the laptop takes over and fan control normally locks.";
        const string ofFixed = "If a chip stays at its white mark, the laptop takes over and Fixed ends.";
        using var bench = new Bench();
        CompactControlViewModel[] windows = [bench.Small, bench.Full];
        string?[] told = new string?[windows.Length];
        for (int index = 0; index < windows.Length; index++)
        {
            int place = index;
            windows[place].PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CompactControlViewModel.TakeoverSentence))
                {
                    told[place] = windows[place].TakeoverSentence;
                }
            };
        }

        await bench.PollFor(12);
        await Press(bench.Shell.FansThermal.StartDynamicCommand);
        await bench.PollFor(1);
        AssertSentence(ofDynamic);

        await Press(bench.Small.StopDynamicCommand);
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(1);
        AssertSentence(ofFixed);

        void AssertSentence(string sentence)
        {
            for (int index = 0; index < windows.Length; index++)
            {
                Assert.IsTrue(windows[index].ShowsTakeoverSentence);
                Assert.AreEqual(sentence, windows[index].TakeoverSentence);
                Assert.AreEqual(sentence, told[index], "What the window was told last.");
            }
        }
    }

    /// <summary>
    /// Until 0.2.0 one reading of 100 °C was enough, and a second at the mark. No sentence of the app,
    /// of its samples or of its pictures says so any more.
    /// </summary>
    [TestMethod]
    public void TheOldRuleOfHeatIsNowhere()
    {
        string root = RepositoryRoot();
        string[] folders =
        [
            Path.Combine(root, "src", "BladeControl.UI"),
            Path.Combine(root, "tests", "BladeControl.UI.Screenshots")
        ];
        string[] files =
        [
            .. folders.SelectMany(folder => Directory
                .EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(file => Path.GetExtension(file) is ".cs" or ".xaml" &&
                    Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar)[0]
                        is not ("bin" or "obj"))),
            Path.Combine(root, "docs", "gui-v0.1.md")
        ];
        Assert.IsTrue(files.Length > 50, $"Only {files.Length} files were read.");

        string[] found =
        [
            .. files.SelectMany(file => OldRuleOfHeat()
                .Matches(InOneLine(File.ReadAllText(file)))
                .Select(match => $"{Path.GetRelativePath(root, file)}: {match.Value}"))
        ];
        Assert.AreEqual(0, found.Length, string.Join(Environment.NewLine, found));

        // A sentence can go on in the next line, in code and in a text.
        static string InOneLine(string source) => string.Join(
            ' ',
            BrokenLiteral().Replace(source, string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // --- When something changes ---------------------------------------------------------------

    /// <summary>
    /// Asking for the report holds up the loop that watches, and nobody needs it: Dynamic cannot be
    /// started before Fixed is over.
    /// </summary>
    [TestMethod]
    public async Task WhileFixedIsWatchedTheReportIsNotAskedForAgainAndAfterTheEndItIs()
    {
        using var bench = new Bench();
        bench.Client.Doctor = RuntimeUiSampleData.DoctorTooWarm;
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(1);
        Assert.AreEqual(1, bench.Client.DoctorRequestCount, "One right after connecting.");
        await bench.PollFor(60);
        Assert.AreEqual(1, bench.Client.DoctorRequestCount);

        bench.Client.EndFixedBecause(FixedProtection.Heat);
        await bench.PollFor(0.5);
        Assert.AreEqual(2, bench.Client.DoctorRequestCount);
    }

    /// <summary>The limits come with the status, so the mark is there without a report.</summary>
    [TestMethod]
    public async Task TheMarkOfTheGraphicsCardIsThereAsSoonAsFixedIsWatched()
    {
        using var bench = new Bench();
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(0.5);
        Assert.AreEqual(new HandoverLimits(84, 89, 91), bench.Shell.Connection.GpuLimits);

        // Other limits in the service, as after a change of the mode, and they are there at once.
        bench.Client.Status = bench.Client.Status with { GpuLimits = new HandoverLimits(72, 77, 79) };
        await bench.PollFor(0.5);
        Assert.AreEqual(new HandoverLimits(72, 77, 79), bench.Shell.Connection.GpuLimits);
    }

    /// <summary>
    /// What the real service names while it watches a Fixed (BladeRuntime.GetStatus, FixedHeatTests):
    /// the limits of the report, but full fans 3 °C earlier. Everywhere else they are the report's.
    /// </summary>
    [DataTestMethod]
    [DataRow("Balanced", 87.0, 89.0, 91.0, 84.0)]
    [DataRow("Silent", 75.0, 77.0, 79.0, 72.0)]
    public async Task TheSampleNamesTheLimitsOfAFixedAsTheServiceDoes(
        string mode,
        double fullFans,
        double ifItStays,
        double atOnce,
        double fullFansInFixed)
    {
        var ofDynamic = new HandoverLimits(fullFans, ifItStays, atOnce);
        var client = new FakeRuntimeUiClient();
        client.Doctor = client.Doctor with { GpuLimits = ofDynamic };
        SetFixed(client, 3500, 3500);
        Assert.AreEqual(ofDynamic with { FullFans = fullFansInFixed }, await LimitsAsync(), mode);

        client.Doctor = client.Doctor with { GpuLimits = null };
        Assert.IsNull(await LimitsAsync(), "Without a report there is nothing to go by.");

        client.Doctor = client.Doctor with { GpuLimits = ofDynamic };
        _ = await client.ApplyFanProfileAsync(
            new ApplyFanProfileRequest("Auto", null, null),
            CancellationToken.None);
        Assert.IsNull(await LimitsAsync(), "Nothing holds the fans.");
        _ = await client.StartThermalControlAsync("default", CancellationToken.None);
        Assert.AreEqual(ofDynamic, await LimitsAsync(), "Dynamic.");

        async Task<HandoverLimits?> LimitsAsync() =>
            (await client.GetStatusAsync(CancellationToken.None)).GpuLimits;
    }

    /// <summary>The laptop is read in the poll that brings the news, not up to ten seconds later.</summary>
    [DataTestMethod]
    [DataRow("begins")]
    [DataRow("ends")]
    [DataRow("begins and ends between two polls")]
    public async Task TheLaptopIsReadAtOnce(string what)
    {
        using var bench = new Bench();
        if (what == "ends")
        {
            SetFixed(bench.Client, 3500, 3500);
        }

        await bench.PollFor(12);
        await bench.PollFor(1);
        int before = bench.Client.PerformanceStateRequestCount;
        if (what == "begins")
        {
            SetFixed(bench.Client, 3500, 3500);
        }
        else
        {
            bench.Client.EndFixedBecause(FixedProtection.Pause);
        }

        await bench.PollFor(0.5);
        Assert.AreEqual(before + 2, bench.Client.PerformanceStateRequestCount, "Two equal answers.");
        bench.AssertMarks(
            what == "begins" ? ChoiceMark.NotInUse : ChoiceMark.InUse,
            what == "begins" ? ChoiceMark.InUse : ChoiceMark.NotInUse,
            ChoiceMark.NotInUse);
    }

    // --- Two answers after a press ------------------------------------------------------------

    [TestMethod]
    public async Task ANewSpeedWhileHeatHoldsTheFansUpIsSaidToCountLater()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.RaiseFixed();
        await bench.PollFor(1);
        bench.Shell.FansThermal.LinkFans = true;
        bench.Shell.FansThermal.Fan1Target = 4200;
        await Press(bench.Small.ApplyFixedCommand);

        bench.AssertMessage(
            "Fixed was applied. The new speed counts as soon as the laptop is cooler.",
            StatusTone.Neutral);
        bench.AssertLine(
            StatusTone.Warning,
            "Heat has raised the fans to 5,000 RPM.",
            "They go back to 4,200 RPM once the laptop is cooler.");
        bench.AssertChosen(4200, 4200);
    }

    /// <summary>Heat can come between the last status and the press. The answer is what counts.</summary>
    [TestMethod]
    public async Task ThatHeatCameJustBeforeThePressIsKnownFromTheAnswer()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.RaiseFixed();
        Assert.AreEqual("Fixed 3,500 RPM.", bench.Shell.FirstLine.Title, "It does not know yet.");
        await Press(bench.Shell.FansThermal.ApplyFixedCommand);
        bench.AssertMessage(
            "Fixed was applied. The new speed counts as soon as the laptop is cooler.",
            StatusTone.Neutral);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AStopWithNothingToHandOverChangedNothing(bool afterFixed)
    {
        using var bench = new Bench();
        if (afterFixed)
        {
            SetFixed(bench.Client, 3500, 3500);
        }

        await bench.PollFor(12);
        if (!afterFixed)
        {
            await Press(bench.Shell.FansThermal.StartDynamicCommand);
            await bench.PollFor(1);
        }

        bench.Client.Status = bench.Client.Status with
        {
            State = "Faulted",
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            LastFailureReason = "The mode could not be put back.",
            StopWouldHandOver = false
        };
        bench.Client.RejectReadsWith = "The mode could not be put back.";
        await bench.PollFor(1);
        await Press(bench.Small.StopDynamicCommand);

        bench.AssertMessage(
            "Nothing was changed. Nothing was handed over, because BladeControl had already found both " +
                "fans in Auto.",
            StatusTone.Danger);
        Assert.AreEqual("Nothing was changed.", bench.Small.OperationBrief);
    }

    /// <summary>These two are whole sentences of the service already.</summary>
    [TestMethod]
    public async Task ARefusedStartGivesTheServicesReason()
    {
        const string warm = "Too warm to start Fixed now: CPU 96 °C, works below 95 °C.";
        using var bench = new Bench();
        await bench.PollFor(1);
        bench.Client.RefusesFixedWith = warm;
        bench.Small.SelectFixedCommand.Execute(null);
        await Press(bench.Small.ApplyFixedCommand);
        bench.AssertMessage($"Fixed was not applied. {Laptop} {warm}", StatusTone.Danger);

        const string noReading = "The temperatures cannot be read right now.";
        bench.Client.RejectCommandsWith = noReading;
        await Press(bench.Shell.FansThermal.StartDynamicCommand);
        bench.AssertMessage($"Dynamic did not start. {Laptop} {noReading}", StatusTone.Danger);
    }

    /// <summary>
    /// The sample service speaks these sentences, and the app is tested with it. A reworded one in the
    /// service fails here.
    /// </summary>
    [TestMethod]
    public void TheSentencesTheAppLooksForAreTheServices()
    {
        AssertSays(["src", "BladeControl.Runtime", "BladeRuntime.cs"], FakeRuntimeUiClient.SpeedCountsLater);
        AssertSays(["src", "BladeControl.Runtime", "BladeRuntime.cs"], "Too warm to start Fixed now: ");
        AssertSays(
            ["src", "BladeControl.Thermal", "ThermalRuntime.cs"],
            FakeRuntimeUiClient.NothingToHandOver);

        static void AssertSays(string[] file, string sentence)
        {
            string source = File.ReadAllText(Path.Combine([RepositoryRoot(), .. file]));
            StringAssert.Contains(BrokenLiteral().Replace(source, string.Empty), sentence);
        }
    }

    // --- What a Stop is about, and after a sleep ----------------------------------------------

    /// <summary>
    /// The app did not see what ran. The service's own times say it: it notes when Fixed ended, and
    /// when the last Dynamic started.
    /// </summary>
    [DataTestMethod]
    [DataRow(null, null, "Stop Fixed")]
    [DataRow(-60, null, "Stop Dynamic")]
    [DataRow(-60, -5, "Stop Fixed")]
    [DataRow(-5, -60, "Stop Dynamic")]
    public async Task WithoutHavingSeenItTheAppGoesByTheServicesTimes(
        int? dynamicStarted,
        int? fixedEnded,
        string name)
    {
        using var bench = new Bench();
        bench.Client.Status = RuntimeUiSampleData.Status(
            state: "Faulted",
            sessionId: dynamicStarted is null ? null : Guid.NewGuid(),
            lastFailureReason: "No answer.") with
        {
            StartTimestamp = dynamicStarted is { } started ? bench.Now().AddSeconds(started) : null,
            StopWouldHandOver = true,
            FixedProtection = new FixedProtection(
                false,
                EndedAt: fixedEnded is { } ended ? bench.Now().AddSeconds(ended) : null,
                EndedBecause: fixedEnded is null ? null : FixedProtection.Pause)
        };
        bench.Client.RejectReadsWith = "No answer.";
        await bench.PollFor(1);
        Assert.AreEqual(name, bench.Shell.FirstLine.StopName);
        Assert.AreEqual(name == "Stop Fixed" ? NotWatched : null, bench.Shell.FirstLine.FixedWarning);
    }

    /// <summary>A Dynamic that fails to start leaves the note of the last Fixed where it was.</summary>
    [TestMethod]
    public async Task ADynamicThatFaultsAtItsStartIsNotCalledFixed()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.EndFixedBecause(FixedProtection.Heat);
        await bench.PollFor(5);
        bench.Client.Status = bench.Client.Status with
        {
            State = "Faulted",
            SessionId = Guid.NewGuid(),
            StartTimestamp = bench.Now(),
            LastFailureReason = "The fans could not be read back.",
            StopWouldHandOver = true
        };
        bench.Client.RejectReadsWith = "The fans could not be read back.";
        await bench.PollFor(1);

        Assert.AreEqual("Stop Dynamic", bench.Shell.FirstLine.StopName);
        Assert.IsNull(bench.Shell.FirstLine.FixedWarning);
    }

    /// <summary>
    /// After a sleep the service tries for some seconds by itself. The app follows it to the end without
    /// a press.
    /// </summary>
    [TestMethod]
    public async Task AfterASleepTheAppGetsFromTheFaultToTheEndByItself()
    {
        using Bench bench = await Bench.InFixedAsync();
        string at = bench.Clock();
        bench.Client.EndFixedBecause(FixedProtection.Pause, laptopHasTheFans: false);
        await bench.PollFor(5);
        Assert.AreEqual("Giving the fans back to the laptop.", bench.Shell.FirstLine.Title);
        Assert.IsNull(bench.Shell.FirstLine.FixedWarning);

        bench.Client.GiveBackByItself();
        await bench.PollFor(1);
        bench.AssertLine(
            StatusTone.Neutral,
            $"Fixed ended at {at}. {Laptop}",
            "BladeControl was interrupted, for example by a sleep. Choose Fixed again if you want it.");
        Assert.AreEqual(0, bench.Client.StopThermalRequestCount);
        Assert.IsTrue(bench.Shell.Connection.CanApplyStaticProfile);
    }

    // --- An older service ---------------------------------------------------------------------

    /// <summary>Row 12: nothing watches there, so every word and every rule is the one from before.</summary>
    [DataTestMethod]
    [DataRow("chosen")]
    [DataRow("on")]
    [DataRow("two speeds")]
    [DataRow("a fan in Auto")]
    [DataRow("old look")]
    [DataRow("no answer")]
    [DataRow("lost")]
    [DataRow("fault")]
    [DataRow("fault, nothing to hand over")]
    public async Task WithAnOlderServiceEverythingIsAsBefore(string state)
    {
        using var bench = new Bench();
        bench.Client.IsOldService = true;
        if (state != "chosen")
        {
            SetFixed(bench.Client, 3500, state == "two speeds" ? 4200 : 3500);
        }

        await bench.PollFor(12);
        const string doubt = "A Fixed speed may still be on, and it does not watch temperature.";
        switch (state)
        {
            case "chosen":
                bench.Small.SelectFixedCommand.Execute(null);
                Assert.IsTrue(bench.Small.Fans.HasFixedNotice);
                Assert.AreEqual("Fixed does not watch temperature.", bench.Small.Fans.FixedNoticeTitle);
                Assert.AreEqual(IgnoresHeat, bench.Full.Fans.FixedNoticeDetail);
                bench.Shell.FansThermal.Fan1Target = 5000;
                Assert.AreEqual(IgnoresHeat, bench.Full.Fans.FixedNoticeDetail);
                bench.AssertLine(
                    StatusTone.Neutral,
                    Laptop,
                    "Firmware is on. BladeControl leaves the fans alone.");
                break;
            case "on":
                bench.AssertLine(
                    StatusTone.Warning,
                    "Fixed 3,500 RPM. Not watching temperature.",
                    IgnoresHeat);
                bench.AssertHeader("Fixed · 3,500 RPM", StatusTone.Neutral);
                bench.AssertTile("3,500", "RPM, asked for", StatusTone.Good, hasTwo: false);
                Assert.AreEqual(
                    "Dynamic's curve is not in use. The fans stay on the flat line.",
                    bench.Shell.FansThermal.CurveNote);
                Assert.AreEqual(
                    "The same at every temperature.",
                    bench.Shell.FansThermal.Picture?.Why);

                // It names no reason, and no Firmware or Stop has to come first.
                SetFans(bench.Client, "Auto", "Auto", 0, 0);
                bench.Client.Status = bench.Client.Status with
                {
                    CurrentProfile = null,
                    CurrentEffectiveFanTargetRpm = null
                };
                await bench.PollFor(11);
                Assert.AreEqual(Laptop, bench.Shell.FirstLine.Title);
                break;
            case "two speeds":
                bench.AssertLine(
                    StatusTone.Warning,
                    "Fixed 3,500 RPM and 4,200 RPM. Not watching temperature.",
                    IgnoresHeat);
                Assert.AreEqual(
                    "Dynamic's curve is not in use. The fans stay on the flat lines: 3,500 and 4,200 RPM.",
                    bench.Shell.FansThermal.CurveNote);
                break;
            case "a fan in Auto":
                SetFans(bench.Client, "Auto", "Manual", 3500, 3500);
                await bench.PollFor(11);
                bench.AssertLine(StatusTone.Warning, NotKnown, doubt, PressFirmware, IgnoresHeat);
                break;
            case "old look":
                bench.Shell.Connection.SetWindowOnScreen(false);
                await bench.PollFor(26);
                bench.AssertLine(StatusTone.Warning, NotKnown, doubt, PressFirmware, IgnoresHeat);
                bench.AssertMarks(ChoiceMark.NotInUse, ChoiceMark.NotInUse, ChoiceMark.NotInUse);
                break;
            case "no answer":
                bench.FallSilent();
                bench.AssertLine(StatusTone.Warning, NotKnown, doubt, PressFirmware, IgnoresHeat);
                break;
            case "lost":
                bench.Client.IsOnline = false;
                await bench.PollFor(1);
                Assert.AreEqual(NotWatched, bench.Shell.FirstLine.FixedWarning);
                break;
            case "fault":
                bench.Client.EndFixedWithoutLock(laptopHasTheFans: false, "No answer.");
                await bench.PollFor(1);
                Assert.AreEqual(NotWatched, bench.Shell.FirstLine.FixedWarning);
                Assert.AreEqual("Stop Fixed", bench.Shell.FirstLine.StopName);
                break;
            default:
                bench.Client.FailsToPutBackAfterFixed = "The mode could not be put back.";
                await Press(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
                await bench.PollFor(1);
                Assert.AreEqual(NotWatched, bench.Shell.FirstLine.FixedWarning);
                await Press(bench.Small.StopDynamicCommand);
                bench.AssertMessage(
                    "Stop Fixed did not work. FAN AUTO RESTORATION FAILED",
                    StatusTone.Danger);
                break;
        }
    }

    /// <summary>With an older service the report is asked for again while Fixed is on, as before.</summary>
    [TestMethod]
    public async Task WithAnOlderServiceTheReportIsStillAskedForWhileFixedIsOn()
    {
        using var bench = new Bench();
        bench.Client.IsOldService = true;
        bench.Client.Doctor = RuntimeUiSampleData.DoctorTooWarm;
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(30);
        Assert.IsTrue(bench.Client.DoctorRequestCount > 2, $"{bench.Client.DoctorRequestCount}");
    }

    // --- Helpers ------------------------------------------------------------------------------

    [GeneratedRegex(
        "not watch|not speed up|every temperature|slowdown and shutdown",
        RegexOptions.IgnoreCase)]
    private static partial Regex IgnoringHeat();

    [GeneratedRegex(@"Fixed( ·)? 5,000|back to 5,000|stay on [^.]*5,000")]
    private static partial Regex RaisedCalledChosen();

    [GeneratedRegex(@"Fixed ended[^.]*\. The laptop controls the fans")]
    private static partial Regex EndedAndSoOn();

    [GeneratedRegex("normally locks|locked until|[Rr]estart Windows")]
    private static partial Regex LocksOrRestarts();

    [GeneratedRegex(
        "for about a second|100 C immediate limit|CPU Package temperature reached 100")]
    private static partial Regex OldRuleOfHeat();

    /// <summary>Where one sentence of the service goes on in the next line of its source.</summary>
    [GeneratedRegex("\"\\s*\\+\\s*\\$?\"")]
    private static partial Regex BrokenLiteral();

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
            {
                return directory.FullName;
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

    private static void SetFixed(FakeRuntimeUiClient client, int fan1, int fan2)
    {
        client.Status = client.Status with
        {
            State = "Stopped",
            CurrentProfile = "Fan/Fixed",
            CurrentEffectiveFanTargetRpm = Math.Max(fan1, fan2),
            StopWouldHandOver = true,
            FixedProtection = null
        };
        SetFans(client, "Manual", "Manual", fan1, fan2);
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

    /// <summary>Both windows on one sample service, on one clock.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench()
        {
            // The tile here is the one of a service that does not read the real fan speed.
            Client = new FakeRuntimeUiClient(Now) { SaysFanSpeed = false };
            Shell = new ShellViewModel(
                new RuntimeConnection(Client, new ImmediateUiDispatcher(), now: Now),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
            Shell.Connection.SetWindowOnScreen(true);
        }

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        private CompactControlViewModel[] Windows => [Small, Full];

        internal static async Task<Bench> InFixedAsync(
            bool afterDynamic = false,
            int fan1 = 3500,
            int fan2 = 3500)
        {
            var bench = new Bench();
            if (afterDynamic)
            {
                await bench.PollFor(12);
                await Press(bench.Shell.FansThermal.StartDynamicCommand);
                await bench.PollFor(1);
                await Press(bench.Shell.FansThermal.StopDynamicCommand);
                await bench.PollFor(12);
            }

            SetFixed(bench.Client, fan1, fan2);
            await bench.PollFor(1);
            return bench;
        }

        internal DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal string Clock() => $"{Now().ToLocalTime():HH:mm}";

        internal string Day() => $"{Now().ToLocalTime():d MMM}";

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>The app was open all the time, but only the last seconds of it matter.</summary>
        internal async Task LaterAsync(TimeSpan time)
        {
            Interlocked.Add(ref _ticks, time.Ticks);
            await PollFor(1);
        }

        /// <summary>The service hangs. The app notices by the clock, not by an answer.</summary>
        internal void FallSilent()
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(26).Ticks);
            Shell.Connection.SetWindowOnScreen(false);
            Shell.Connection.SetWindowOnScreen(true);
            Refresh();
            Assert.IsTrue(Shell.Connection.IsOnline);
            Assert.IsFalse(Shell.Connection.ServiceAnswers);
        }

        /// <summary>The service is gone, for example after a crash.</summary>
        internal async Task LoseServiceAsync()
        {
            Client.IsOnline = false;
            await PollFor(1);
            Refresh();
            Assert.IsFalse(Shell.Connection.IsOnline);
        }

        /// <summary>The service answers, but no newer reading comes.</summary>
        internal async Task PollWithOldReadingsFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal DiagnosticItem Row(string label)
        {
            Shell.Diagnostics.Refresh();
            return Shell.Row(label);
        }

        /// <summary>With Fixed open and not on. Null when nothing is missing.</summary>
        internal void AssertMissingForFixed(string? sentence, string? what)
        {
            string? both = sentence is null ? null : $"{sentence} {what}";
            Assert.AreEqual(both, Shell.FansThermal.FixedBlockedReason, "What a screen reader says.");
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.IsTrue(window.IsFixedOpen);
                Assert.AreEqual(sentence, window.WhyNotFixed?.Sentence);
                Assert.AreEqual(what, window.WhyNotFixed?.WhatToDo);
                Assert.AreEqual(sentence is null, window.ApplyFixedCommand.CanExecute(null));
                Assert.AreEqual(sentence is null, window.Fans.HasFixedNotice, "One of the two is there.");
                Assert.AreEqual(sentence is null, window.ApplyNote is not null);
            }
        }

        internal void Refresh()
        {
            Shell.FirstLine.Refresh();
            Shell.FansThermal.Refresh();
            Small.Refresh();
            Full.Refresh();
        }

        /// <summary>The first line, which both windows show and a screen reader reads.</summary>
        internal void AssertLine(
            StatusTone tone,
            string title,
            string? detail = null,
            string? action = null,
            string? warning = null)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                FirstLineViewModel line = window.FirstLine;
                Assert.AreEqual(title, line.Title);
                Assert.AreEqual(detail, line.Detail);
                Assert.AreEqual(action, line.Action);
                Assert.AreEqual(warning, line.FixedWarning);
                Assert.AreEqual(tone, line.Tone);
                Assert.AreEqual(
                    string.Join(' ', new[] { title, detail, action, warning }.OfType<string>()),
                    line.Message.FullText);
            }
        }

        /// <summary>The top right of the full window, and the last line of the panel.</summary>
        internal void AssertHeader(string words, StatusTone tone)
        {
            Assert.AreEqual(words, Shell.StateText);
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(words, window.FooterText);
                Assert.AreEqual(tone, window.FooterTone);
            }
        }

        internal void AssertTile(string value, string caption, StatusTone tone, bool hasTwo)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(value, window.FanValue);
                Assert.AreEqual(caption, window.FanCaption);
                Assert.AreEqual(tone, window.FanTone);
                Assert.AreEqual(hasTwo, window.HasTwoFanValues);
            }
        }

        /// <summary>The sliders and the picture.</summary>
        internal void AssertChosen(int fan1, int fan2)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(fan1, window.Fan1Target);
                Assert.AreEqual(fan2, window.Fan2Target);
            }

            Assert.AreEqual((fan1, fan2), Shell.Connection.FixedTargetsInForce);
            Assert.AreEqual((fan1, fan2), Shell.FansThermal.Picture?.Fixed);
        }

        internal void AssertMarks(ChoiceMark firmware, ChoiceMark isFixed, ChoiceMark dynamic)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(firmware, window.FirmwareMark, "Firmware");
                Assert.AreEqual(isFixed, window.FixedMark, "Fixed");
                Assert.AreEqual(dynamic, window.DynamicMark, "Dynamic");
            }
        }

        internal void AssertNotice(string title, string detail)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.IsTrue(window.Fans.HasFixedNotice);
                Assert.AreEqual(title, window.Fans.FixedNoticeTitle);
                Assert.AreEqual(detail, window.Fans.FixedNoticeDetail);
            }
        }

        internal void AssertMessage(string whole, StatusTone tone)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(whole, window.OperationMessage);
                Assert.AreEqual(tone, window.OperationTone);
            }

            Assert.AreEqual(whole, Shell.ResultAnnouncement, "What a screen reader says.");
        }

        /// <summary>Every text of both windows, of Diagnostics, and of the message of Windows.</summary>
        /// <param name="words">What none of them may say.</param>
        /// <param name="except">A property that may.</param>
        internal void AssertNoTextMatches(Regex words, string? except = null)
        {
            Shell.Diagnostics.Refresh();
            Shell.Monitoring.Refresh();
            var texts = new List<(string Place, string Text)>
            {
                ("First line", Shell.FirstLine.Message.FullText),
                ("Diagnostics", Shell.Diagnostics.BuildDiagnosticsText()),
                ("Chart", Shell.Monitoring.FanTarget.Summary),
                ("Windows", TroubleNotice.For(Shell.Connection)?.Text ?? string.Empty),
                ("Picture", Shell.FansThermal.Picture?.Summary ?? string.Empty),
                ("Beside the picture", Shell.FansThermal.Picture?.Why ?? string.Empty)
            };
            foreach ((string name, object model) in new (string, object)[]
            {
                ("Shell", Shell), ("Small", Small), ("Full", Full), ("Fans", Shell.FansThermal),
                ("Performance", Shell.Performance), ("Monitoring", Shell.Monitoring)
            })
            {
                foreach (PropertyInfo property in model.GetType().GetProperties().Where(item =>
                    item.PropertyType == typeof(string) && item.GetIndexParameters().Length == 0))
                {
                    if (property.Name == except)
                    {
                        continue;
                    }

                    // The words of the notice box are drawn only while it is open.
                    if (property.Name.StartsWith("FixedNotice", StringComparison.Ordinal) &&
                        !Shell.FansThermal.HasFixedNotice)
                    {
                        continue;
                    }

                    texts.Add(($"{name}.{property.Name}", (string?)property.GetValue(model) ?? string.Empty));
                }
            }

            string[] wrong =
            [
                .. texts.Where(item => words.IsMatch(item.Text)).Select(item => $"{item.Place}: {item.Text}")
            ];
            Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        }

        public void Dispose()
        {
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }
    }
}
