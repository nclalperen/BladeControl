using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The same Fixed before the press, on a warm laptop, in Diagnostics, in the chart and after an
/// emergency.
/// </summary>
public sealed partial class FixedWithHeatTests
{
    private const string WaitOrRestart = "Wait a moment. If this stays, restart Windows.";
    private const string CpuWarm = "CPU Package temperature reached 92.3 C.";
    private const string GpuWarm = "GPU core temperature reached 83.0 C.";

    private const string ReachedHeat =
        "Emergency handoff to Balanced + Auto completed: CPU Package temperature reached 100.0 C, at " +
        "or above the 100 C immediate limit.";

    private const string NoReadingOfTheFans =
        "Emergency handoff to Balanced + Auto completed: Razer watchdog read failed: timeout.";

    // --- 1. Before the press ------------------------------------------------------------------

    /// <summary>The table "Fixed can't start", from the top. Null: Fixed stays open.</summary>
    [DataTestMethod]
    [DataRow(
        "no fan control",
        "BladeControl can't reach the laptop's fan control.",
        "Restart Windows. If this stays, this laptop may not be supported.")]
    [DataRow(
        "no PawnIO",
        "Fixed needs the driver PawnIO to read the processor's temperature. It is not installed.",
        "Install PawnIO from its maker, then restart Windows.")]
    [DataRow(
        "PawnIO not genuine",
        "Windows does not confirm that the installed PawnIO driver is genuine.",
        "Install PawnIO again from its maker. Diagnostics has the details.")]
    [DataRow(
        "no CPU temperature",
        "BladeControl can't read the processor's temperature right now.",
        WaitOrRestart)]
    [DataRow(
        "no CPU temperature, GPU warm",
        "BladeControl can't read the processor's temperature right now.",
        WaitOrRestart)]
    [DataRow(
        "GPU not chosen",
        "BladeControl can't read the graphics card's temperature right now.",
        WaitOrRestart)]
    [DataRow(
        "no GPU temperature",
        "BladeControl can't read the graphics card's temperature right now.",
        WaitOrRestart)]
    [DataRow(
        "no GPU temperature, CPU warm",
        "BladeControl can't read the graphics card's temperature right now.",
        WaitOrRestart)]
    [DataRow(
        "no limits",
        "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
        "Firmware is on. It works without them.")]
    [DataRow(
        "no limits, CPU warm",
        "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
        "Firmware is on. It works without them.")]
    [DataRow("something else", "Fixed can't start right now.", "Diagnostics has the reason.")]
    [DataRow("something else, CPU warm", "Fixed can't start right now.", "Diagnostics has the reason.")]
    [DataRow("no reason at all", "Fixed can't start right now.", "Diagnostics has the reason.")]
    [DataRow("CPU warm", null, null)]
    [DataRow("GPU warm", null, null)]
    [DataRow("both warm", null, null)]
    [DataRow("no report yet", null, null)]
    [DataRow("ready", null, null)]
    public async Task BeforeThePressFixedSaysWhatItIsMissing(string report, string? sentence, string? what)
    {
        using var bench = new Bench();
        if (report == "no report yet")
        {
            bench.Client.RejectReadsWith = "The laptop did not answer.";
        }
        else
        {
            bench.Client.Doctor = Report(report);
        }

        await bench.PollFor(1);
        Assert.AreEqual(report == "no report yet", bench.Shell.Connection.Doctor is null);
        bench.Small.SelectFixedCommand.Execute(null);
        bench.AssertMissingForFixed(sentence, what);

        // Nothing locks the way back to the laptop.
        Assert.IsTrue(bench.Shell.FansThermal.ApplyFirmwareAutoCommand.CanExecute(null));
        Assert.IsTrue(bench.Small.SelectFirmwareCommand.CanExecute(null));
        Assert.IsTrue(bench.Small.SelectFixedCommand.CanExecute(null), "Or nobody could read why.");
        bench.Shell.FansThermal.Mode = CoolingMode.FirmwareAuto;
        Assert.IsNull(bench.Small.WhyNotFixed, "Only while Fixed is open.");
    }

    [TestMethod]
    public async Task WithoutLimitsFirmwareIsTheAdviceForFixedWhereItIsNotKnownToBeOn()
    {
        using var bench = new Bench();
        bench.Client.Doctor = RuntimeUiSampleData.DoctorWithoutLimits;
        SetFans(bench.Client, "Manual", "Auto", 3500, 0);
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        bench.AssertMissingForFixed(
            "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
            "Choose Firmware. It works without them.");
    }

    /// <summary>The service looks again at the press, and says itself what is too warm.</summary>
    [TestMethod]
    public async Task OnAMerelyWarmLaptopTheServiceDecidesAtThePress()
    {
        using var bench = new Bench();
        bench.Client.Doctor = RuntimeUiSampleData.DoctorJustWarm;
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        bench.AssertNotice("Fixed keeps one speed.", SpeedsUp);
        bench.Client.RefusesFixedWith = "Too warm to start Fixed now: CPU 90.4 °C, works below 90 °C.";
        await Press(bench.Small.ApplyFixedCommand);
        bench.AssertMessage(
            $"Fixed was not applied. {Laptop} {bench.Client.RefusesFixedWith}",
            StatusTone.Danger);

        bench.Client.RefusesFixedWith = null;
        await Press(bench.Small.ApplyFixedCommand);
        await bench.PollFor(1);
        Assert.AreEqual(ChoiceMark.InUse, bench.Small.FixedMark);
    }

    /// <summary>A Fixed that is on takes a new speed whatever the report says.</summary>
    [DataTestMethod]
    [DataRow("no fan control", "on")]
    [DataRow("no PawnIO", "on")]
    [DataRow("no CPU temperature", "raised")]
    [DataRow("no limits", "raised")]
    [DataRow("something else", "on")]
    [DataRow("no PawnIO", "doubtful")]
    public async Task ANewSpeedWhileFixedIsOnIsNeverLocked(string report, string state)
    {
        using var bench = new Bench();
        bench.Client.Doctor = Report(report);
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(1);
        if (state == "raised")
        {
            bench.Client.RaiseFixed();
            await bench.PollFor(1);
        }
        else if (state == "doubtful")
        {
            SetFans(bench.Client, "Auto", "Manual", 3500, 3500);
            await bench.PollFor(11);
        }

        bench.Small.SelectFixedCommand.Execute(null);
        Assert.IsNull(bench.Shell.Connection.WhyNotFixed);
        Assert.IsNull(bench.Small.WhyNotFixed);
        Assert.IsTrue(bench.Small.ApplyFixedCommand.CanExecute(null));
        Assert.IsTrue(bench.Shell.FansThermal.ApplyFixedCommand.CanExecute(null));
    }

    /// <summary>The limits can be missing for one look. A report that says no is asked for again.</summary>
    [TestMethod]
    public async Task FixedOpensByItselfOnceTheReportIsGood()
    {
        using var bench = new Bench();
        bench.Client.Doctor = RuntimeUiSampleData.DoctorWithoutLimits;
        await bench.PollFor(1);
        bench.Small.SelectFixedCommand.Execute(null);
        Assert.IsFalse(bench.Small.ApplyFixedCommand.CanExecute(null));

        bench.Client.Doctor = RuntimeUiSampleData.Doctor();
        await bench.PollFor(11);
        bench.AssertMissingForFixed(null, null);
    }

    // --- 2. The mode is locked while a watched Fixed is on ------------------------------------

    [DataTestMethod]
    [DataRow("too warm", "Too warm to change this now: GPU 78\u00A0°C, works below 75\u00A0°C. Or choose " +
        "Firmware, and Fixed again once the laptop is cooler.")]
    [DataRow("too warm a moment ago", "It was too warm a moment ago. This works again in a few seconds.")]
    [DataRow("cannot tell", FixedCannotTell)]
    [DataRow("no verdict", FixedCannotTell)]
    [DataRow("old readings", FixedCannotTell)]
    [DataRow("no answer", "The service does not answer right now.")]
    [DataRow("allowed", null)]
    public async Task WhileFixedIsOnALockedModeNamesTheWayOut(string verdict, string? reason)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.GivesNoVerdict = verdict == "no verdict";
        bench.Client.Status = bench.Client.Status with
        {
            PerformanceChange = verdict switch
            {
                "too warm" => RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 78, 75)),
                "too warm a moment ago" => RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 74.9, 75)),
                "cannot tell" => RuntimeUiSampleData.ChangeCannotTell,
                _ => null
            }
        };
        await bench.PollFor(1);
        if (verdict == "old readings")
        {
            await bench.PollWithOldReadingsFor(5);
        }
        else if (verdict == "no answer")
        {
            bench.FallSilent();
        }

        Assert.AreEqual(reason, bench.Shell.Connection.PerformanceBlockedReason);
        Assert.AreEqual(reason is null, bench.Shell.Connection.CanApplyPerformance);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual(reason is null, window.SelectSilentCommand.CanExecute(null));
            Assert.AreEqual(reason, window.ModeBlockedReason);
        }

        Assert.IsTrue(
            verdict == "no answer" || bench.Shell.FansThermal.ApplyFirmwareAutoCommand.CanExecute(null),
            "The way out that it names.");
    }

    private const string FixedCannotTell =
        "BladeControl can't tell right now if a change is safe. Choose Firmware first.";

    [DataTestMethod]
    [DataRow(
        "NotMeasured",
        "Not measured yet: these levels can't be applied while Fixed is on. Choose Firmware first.")]
    [DataRow(
        "SomethingNew",
        "These levels are not possible now while Fixed is on. Choose Firmware first.")]
    [DataRow(null, "These levels are not possible now while Fixed is on. Choose Firmware first.")]
    public async Task WhileFixedIsOnLevelsOutsideTheListNameTheWayOut(string? why, string reason)
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.Status = bench.Client.Status with
        {
            PerformanceChange = RuntimeUiSampleData.ChangeAllowed with
            {
                CustomLevelsAllowed =
                [
                    .. RuntimeUiSampleData.ChangeAllowed.CustomLevelsAllowed
                        .Where(pair => pair != new CustomLevels("Boost", "High"))
                ],
                CustomLevelsReason = why
            }
        };
        await bench.PollFor(1);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            window.SelectCustomCommand.Execute(null);
            Assert.IsTrue(window.Performance.TrySelectCpuLevel("Boost"));
            Assert.IsTrue(window.Performance.TrySelectGpuLevel("High"));
            Assert.IsFalse(window.ApplyCustomCommand.CanExecute(null));
            Assert.AreEqual(reason, window.ApplyNote);
            Assert.IsTrue(window.Performance.TrySelectGpuLevel("Medium"));
            Assert.IsTrue(window.ApplyCustomCommand.CanExecute(null));
        }
    }

    /// <summary>The verdict is about the Fixed. Once that is over, nothing is left of it.</summary>
    [TestMethod]
    public async Task AfterFixedTheVerdictLocksNothing()
    {
        using Bench bench = await Bench.InFixedAsync();
        bench.Client.Status = bench.Client.Status with
        {
            PerformanceChange = RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 78, 75))
        };
        await bench.PollFor(1);
        Assert.IsFalse(bench.Shell.Connection.CanApplyPerformance);
        await Press(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
        await bench.PollFor(1);
        Assert.IsTrue(bench.Shell.Connection.CanApplyPerformance);
    }

    // --- 3. After an emergency ----------------------------------------------------------------

    [DataTestMethod]
    [DataRow("Fixed", "Stop Fixed")]
    [DataRow("Dynamic", "Stop Dynamic")]
    [DataRow("nobody", "Stop fan control")]
    public async Task AfterAnEmergencyTheButtonNamesWhoWasSeen(string seen, string name)
    {
        foreach (bool isFault in new[] { false, true })
        {
            using var bench = new Bench();
            if (seen == "Fixed")
            {
                SetFixed(bench.Client, 3500, 3500);
                await bench.PollFor(1);
            }
            else if (seen == "Dynamic")
            {
                await bench.PollFor(12);
                await Press(bench.Shell.FansThermal.StartDynamicCommand);
                await bench.PollFor(1);
            }

            SetEmergency(bench.Client, NoReadingOfTheFans, isFault);
            await bench.PollFor(1);

            Assert.AreEqual(name, bench.Shell.Connection.StopName);
            Assert.AreEqual(name, bench.Shell.FirstLine.StopName);
            if (isFault)
            {
                Assert.AreEqual(
                    $"{name} asks the laptop once more to take the fans. It does not replace the restart.",
                    WhatToDo.For(bench.Shell.Connection)?.Note);
                continue;
            }

            bench.AssertLine(
                StatusTone.Warning,
                "Fan control stopped for safety. The laptop now controls the fans.",
                "Diagnostics has the reason.",
                "Fan control is locked until you restart Windows. Choose Restart, not Shut down.");

            // Windows has no room for both sentences in the title.
            TroubleNotice? notice = TroubleNotice.For(bench.Shell.Connection);
            Assert.AreEqual("Fan control stopped for safety.", notice?.Title);
            StringAssert.StartsWith(notice?.Text, "The laptop now controls the fans. Diagnostics has");
            await Press(bench.Small.StopDynamicCommand);
            bench.AssertMessage(
                "Fan control had already ended. Nothing was changed.",
                StatusTone.Neutral);
            Assert.AreEqual(name, bench.Shell.Connection.StopName, "The answer names nobody else.");
        }
    }

    [DataTestMethod]
    [DataRow("Fixed", "Fixed has stopped, but stopping it reported an error.")]
    [DataRow("nobody", "Fan control has stopped, but stopping it reported an error.")]
    public async Task AStopThatFailsInAnEmergencyNamesWhatWasPressed(string seen, string words)
    {
        using var bench = new Bench();
        if (seen == "Fixed")
        {
            SetFixed(bench.Client, 3500, 3500);
            await bench.PollFor(1);
        }

        SetEmergency(bench.Client, ReachedHeat);
        await bench.PollFor(1);
        bench.Client.RejectCommandsWith = "No answer.";
        await Press(bench.Small.StopDynamicCommand);
        StringAssert.StartsWith(bench.Small.OperationMessage!, words);
    }

    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("nobody")]
    public async Task AfterAnEmergencyInFixedNoTextSaysThatDynamicRan(string seen)
    {
        foreach (string reason in new[] { ReachedHeat, NoReadingOfTheFans })
        {
            using var bench = new Bench();
            if (seen == "Fixed")
            {
                SetFixed(bench.Client, 3500, 3500);
                await bench.PollFor(12);
            }

            SetEmergency(bench.Client, reason);
            await bench.PollFor(1);
            bench.AssertNoTextMatches(DynamicRan());
            await Press(bench.Small.StopDynamicCommand);
            bench.AssertNoTextMatches(DynamicRan());
            bench.FallSilent();
            bench.AssertNoTextMatches(DynamicRan());
            bench.Client.IsOnline = false;
            await bench.PollFor(1);
            bench.AssertNoTextMatches(DynamicRan());
        }
    }

    // --- 4. Where it ends, Diagnostics and the chart ------------------------------------------

    [TestMethod]
    public async Task TheLinesShowWhereAWatchedFixedEnds()
    {
        using Bench bench = await Bench.InFixedAsync();
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual("takes over at 95", window.CpuLine?.Words);
            Assert.AreEqual((95d, 90d), (window.CpuLine?.Mark, window.CpuLine?.FullFans));
            Assert.AreEqual("takes over at 89", window.GpuLine?.Words);
            Assert.AreEqual((89d, 87d), (window.GpuLine?.Mark, window.GpuLine?.FullFans));
            Assert.IsTrue(window.ShowsTakeoverSentence);
            Assert.AreEqual(
                "If a chip stays at its white mark for about a second, the laptop takes over and fan " +
                    "control normally locks.",
                window.TakeoverSentence);
        }

        Assert.AreEqual(
            "CPU: full fans from 90, laptop takes over at 95 if it stays there, at 100 at once",
            bench.Shell.FansThermal.CpuRow);
        StringAssert.StartsWith(
            bench.Shell.FansThermal.GpuRow,
            "GPU: full fans from 87, laptop takes over at 89 if it stays there, at ");
        Assert.AreEqual(95d, bench.Shell.FansThermal.CpuBar?.Mark);
        Assert.AreEqual(89d, bench.Shell.FansThermal.GpuBar?.Mark);

        await Press(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
        await bench.PollFor(1);
        Assert.AreEqual("slows down at 100", bench.Small.CpuLine?.Words);
        Assert.IsFalse(bench.Small.ShowsTakeoverSentence);
        Assert.IsNull(bench.Shell.FansThermal.CpuRow);
    }

    [DataTestMethod]
    [DataRow(3500, 3500, null, "3,500 RPM", "Target commanded by Runtime Core.")]
    [DataRow(3500, 4200, null, "3,500 and 4,200 RPM", "Target commanded by Runtime Core.")]
    [DataRow(3500, 3500, "CPU", "5,000 RPM", "Raised by heat (CPU). Chosen: 3,500 RPM.")]
    [DataRow(3500, 3500, "GPU", "5,000 RPM", "Raised by heat (GPU). Chosen: 3,500 RPM.")]
    [DataRow(3500, 3500, "Both", "5,000 RPM", "Raised by heat (CPU and GPU). Chosen: 3,500 RPM.")]
    [DataRow(3500, 4200, "CPU", "5,000 RPM", "Raised by heat (CPU). Chosen: 3,500 and 4,200 RPM.")]
    public async Task DiagnosticsNamesTheSpeedAndWhyItIsHigher(
        int fan1,
        int fan2,
        string? raisedBy,
        string value,
        string detail)
    {
        using Bench bench = await Bench.InFixedAsync(fan1: fan1, fan2: fan2);
        if (raisedBy is not null)
        {
            bench.Client.RaiseFixed(raisedBy);
            await bench.PollFor(1);
        }

        DiagnosticItem target = bench.Row("Fan target");
        Assert.AreEqual(value, target.Value);
        Assert.AreEqual(detail, target.Detail);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DiagnosticsDescribesAWatchedFixedAsSomethingThatRuns(bool afterDynamic)
    {
        using Bench bench = await Bench.InFixedAsync(afterDynamic);
        await bench.PollFor(20);

        Assert.AreEqual(
            "Runtime Core holds a Fixed fan target and watches the temperature.",
            bench.Row("Runtime state").Detail);
        Assert.AreEqual("Fixed, watching the temperature", bench.Row("Thermal session").Value);
        DiagnosticItem freshness = bench.Row("Freshness");
        StringAssert.StartsWith(freshness.Value, "Live");
        Assert.AreEqual(StatusTone.Good, freshness.Tone);
        DiagnosticItem health = bench.Row("Session telemetry");
        Assert.AreEqual("Healthy", health.Value);
        Assert.AreEqual(StatusTone.Good, health.Tone);
        Assert.AreEqual("Scheduler", bench.Shell.Diagnostics.Scheduler.Title);
        DiagnosticItem scheduler = bench.Row("Scheduler health");
        StringAssert.StartsWith(scheduler.Value, "Healthy");
        Assert.AreEqual(StatusTone.Good, scheduler.Tone);

        // It is Dynamic's own.
        Assert.IsNotNull(bench.Row("Last session ID"));
        bench.AssertNoTextMatches(NothingRuns());
    }

    /// <summary>
    /// The service checks every five seconds. No time says when Fixed began, so a look older than three
    /// of its checks is past.
    /// </summary>
    [TestMethod]
    public async Task TheWatchdogsLooksAreOfNowWhileFixedIsWatched()
    {
        using Bench bench = await Bench.InFixedAsync();
        await bench.PollFor(6);
        DiagnosticItem mode = bench.Row("Watchdog fan mode");
        Assert.AreEqual("Manual", mode.Value);
        Assert.IsNull(mode.Detail);
        Assert.AreEqual(StatusTone.Neutral, mode.Tone);
        Assert.AreEqual(
            "While Dynamic or Fixed is on, the fans are in Manual.",
            bench.Row("Watchdog known Auto").Detail);
        Assert.AreEqual("Balanced / Manual", bench.Row("Watchdog zone 1").Value);

        // The service answers, but its last look is too old.
        bench.Client.WatchdogRests = true;
        DateTimeOffset at = bench.Client.Status.LastRazerWatchdogObservedAt!.Value;
        await bench.PollFor(10);
        Assert.IsNotNull(bench.Row("Watchdog fan mode"), "Not yet.");
        await bench.PollFor(8);
        Assert.AreEqual(
            $"Seen {at.ToLocalTime():yyyy-MM-dd HH:mm:ss}. The watchdog looks when the service starts " +
                "and while Dynamic or Fixed is on, and at no other time.",
            bench.Row("Last watchdog fan mode").Detail);
    }

    /// <summary>The first line does not know who controls the fans then.</summary>
    [TestMethod]
    public async Task NothingLooksCalmWhenAFanOfAWatchedFixedIsReadInAuto()
    {
        using Bench bench = await Bench.InFixedAsync();
        SetFans(bench.Client, "Manual", "Auto", 3500, 0);
        await bench.PollFor(11);
        DiagnosticItem telemetry = bench.Row("Session telemetry");
        Assert.AreEqual("Not known", telemetry.Value);
        Assert.AreEqual("BladeControl can't confirm who controls the fans.", telemetry.Detail);
        Assert.AreEqual(StatusTone.Warning, telemetry.Tone);
        Assert.IsFalse(
            bench.Row("Scheduler health").Value.Contains("Healthy", StringComparison.Ordinal));
    }

    /// <summary>
    /// Old readings are called old whoever controls the fans, and nothing says that the Fixed is over.
    /// </summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OldReadingsOfAWatchedFixedAreCalledOld(bool isDoubtful)
    {
        using Bench bench = await Bench.InFixedAsync();
        if (isDoubtful)
        {
            SetFans(bench.Client, "Manual", "Auto", 3500, 0);
        }

        await bench.PollFor(11);
        await bench.PollWithOldReadingsFor(6);
        Assert.IsTrue(bench.Shell.Connection.IsTelemetryStale);
        Assert.AreEqual(isDoubtful, Display.IsWatchedFixedDoubtful(bench.Shell.Connection));
        DiagnosticItem freshness = bench.Row("Freshness");
        StringAssert.StartsWith(freshness.Value, "Stale — ");
        Assert.AreEqual(StatusTone.Warning, freshness.Tone);
    }

    [TestMethod]
    public async Task ASilentServiceVouchesForNothingOfAWatchedFixed()
    {
        using Bench bench = await Bench.InFixedAsync();
        await bench.PollFor(6);
        bench.FallSilent();
        Assert.AreEqual(
            "Last reported · Fixed, watching the temperature",
            bench.Row("Thermal session").Value);
        Assert.IsNotNull(bench.Row("Last watchdog fan mode"));
        Assert.AreEqual("Not known", bench.Row("Last reported telemetry").Value);
        Assert.AreNotEqual(StatusTone.Good, bench.Row("Scheduler health").Tone);
    }

    /// <summary>
    /// The report's yes or no does not tell a warm chip from one that cannot be read. Its reason does,
    /// for each chip by itself.
    /// </summary>
    [DataTestMethod]
    [DataRow("both warm", "Too warm", "Too warm")]
    [DataRow("CPU warm", "Too warm", "Yes")]
    [DataRow("GPU warm", "Yes", "Too warm")]
    [DataRow("no CPU temperature, GPU warm", "No", "Too warm")]
    [DataRow("no GPU temperature, CPU warm", "Too warm", "No")]
    [DataRow("no limits, CPU warm", "Too warm", "Yes")]
    [DataRow("ready", "Yes", "Yes")]
    public async Task AWarmChipIsNotCalledUnreadableInDiagnostics(string report, string cpu, string gpu)
    {
        foreach ((bool isOldService, bool isFixed) in new[]
        {
            (false, false), (false, true), (true, false), (true, true)
        })
        {
            using var bench = new Bench();
            bench.Client.IsOldService = isOldService;
            bench.Client.Doctor = Report(report);
            if (isFixed)
            {
                SetFixed(bench.Client, 3500, 3500);
            }

            await bench.PollFor(1);
            foreach ((string label, string value) in new[]
            {
                ("CPU package sensor", cpu), ("CPU temperature", cpu),
                ("GPU sensor", gpu), ("GPU temperature", gpu)
            })
            {
                DiagnosticItem row = bench.Row(label);
                Assert.AreEqual(value, row.Value, label);
                Assert.AreEqual(
                    value == "Too warm" ? StatusTone.Warning : Display.BooleanTone(value == "Yes"),
                    row.Tone,
                    label);
            }
        }
    }

    [TestMethod]
    public async Task TheChartHasOneLineWhileHeatHoldsTheFansUp()
    {
        using Bench bench = await Bench.InFixedAsync(fan1: 3500, fan2: 4200);
        await bench.PollFor(2);
        StringAssert.Contains(bench.Shell.Monitoring.FanTarget.Summary, "4,200");
        StringAssert.Contains(bench.Shell.Monitoring.FanTarget.Summary, "3,500");
        Assert.AreEqual("Latest sample: read while Fixed is on", bench.Shell.Monitoring.SourceLabel);

        bench.Client.RaiseFixed();
        await bench.PollFor(2);
        ChartSeriesViewModel line = bench.Shell.Monitoring.FanTarget.Series[0];
        Assert.AreEqual(5000d, line.Series.Latest);
        Assert.IsNull(line.Lower!.Latest);
        Assert.AreEqual("Latest sample: read while Fixed is on", bench.Shell.Monitoring.SourceLabel);

        await Press(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
        await bench.PollFor(2);
        Assert.AreEqual(
            "Latest sample: read while Dynamic is off",
            bench.Shell.Monitoring.SourceLabel);
    }

    [DataTestMethod]
    [DataRow("on")]
    [DataRow("raised")]
    [DataRow("doubtful")]
    [DataRow("no answer")]
    [DataRow("lost")]
    public async Task WithAWatchedFixedNoTextSaysThatNothingRuns(string state)
    {
        using Bench bench = await Bench.InFixedAsync();
        await bench.PollFor(3);
        switch (state)
        {
            case "raised":
                bench.Client.RaiseFixed();
                await bench.PollFor(1);
                break;
            case "doubtful":
                SetFans(bench.Client, "Auto", "Manual", 3500, 3500);
                await bench.PollFor(11);
                break;
            case "no answer":
                bench.FallSilent();
                break;
            case "lost":
                await bench.LoseServiceAsync();
                break;
        }

        bench.AssertNoTextMatches(NothingRuns());

        // This one stands beside the words "Dynamic Cooling", and Dynamic is stopped.
        bench.AssertNoTextMatches(OnlyStopped(), except: nameof(CompactControlViewModel.DynamicState));
    }

    /// <summary>The top right of the full window says the same as the row "Thermal session".</summary>
    [DataTestMethod]
    [DataRow(false, "Last reported · Fixed", "Last reported · Fixed, watching the temperature")]
    [DataRow(true, "Last reported · Stopped", "Last reported · Stopped")]
    public async Task ALostServiceReportedAWatchedFixedLast(bool isOldService, string header, string session)
    {
        using var bench = new Bench();
        bench.Client.IsOldService = isOldService;
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(3);
        await bench.LoseServiceAsync();
        Assert.AreEqual(header, bench.Shell.StateText);
        Assert.AreEqual(StatusTone.Danger, bench.Shell.StateTone);
        Assert.AreEqual(session, bench.Row("Thermal session").Value);
    }

    // --- An older service ---------------------------------------------------------------------

    /// <summary>What this file changes is not for it: nothing watches there.</summary>
    [TestMethod]
    public async Task WithAnOlderServiceFixedIsNeverLockedBeforeThePress()
    {
        foreach (RuntimeDoctorReportDto report in RuntimeUiSampleData.DoctorsNotReady)
        {
            using var bench = new Bench();
            bench.Client.IsOldService = true;
            bench.Client.Doctor = report;
            await bench.PollFor(1);
            bench.Small.SelectFixedCommand.Execute(null);
            bench.AssertMissingForFixed(null, null);
            bench.AssertNotice("Fixed does not watch temperature.", IgnoresHeat);
        }
    }

    [TestMethod]
    public async Task WithAnOlderServiceTheRestIsAsBeforeWhileFixedIsOn()
    {
        using var bench = new Bench();
        bench.Client.IsOldService = true;
        SetFixed(bench.Client, 3500, 3500);
        await bench.PollFor(12);

        // The mode, although nothing says whether a change is safe.
        Assert.IsTrue(bench.Shell.Connection.CanApplyPerformance);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.IsNull(window.ModeBlockedReason);
            Assert.AreEqual("slows down at 100", window.CpuLine?.Words);
            Assert.IsFalse(window.ShowsTakeoverSentence);
        }

        Assert.IsNull(bench.Shell.FansThermal.CpuRow);
        Assert.AreEqual(
            "Idle — Runtime Core holds a Fixed fan target.",
            bench.Row("Runtime state").Detail);
        Assert.AreEqual("Stopped", bench.Row("Thermal session").Value);
        Assert.AreEqual("Target commanded by Runtime Core.", bench.Row("Fan target").Detail);
        StringAssert.StartsWith(bench.Row("Freshness").Value, "Monitoring");
        Assert.AreEqual("Latest sample: read while Dynamic is off", bench.Shell.Monitoring.SourceLabel);
        bench.Client.Status = bench.Client.Status with
        {
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(),
            LastRazerWatchdogObservedAt = bench.Now()
        };
        await bench.PollFor(1);
        StringAssert.EndsWith(
            bench.Row("Last watchdog fan mode").Detail,
            "The watchdog looks when the service starts and while Dynamic runs, and at no other time.");
    }

    /// <summary>Its Fixed has no emergency. Two sentences are true for both, so they are always said.</summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WithAnOlderServiceAnEmergencyIsDynamics(bool isAfterFixed)
    {
        using var bench = new Bench();
        bench.Client.IsOldService = true;
        if (isAfterFixed)
        {
            SetFixed(bench.Client, 3500, 3500);
        }

        await bench.PollFor(1);
        SetEmergency(bench.Client, NoReadingOfTheFans);
        await bench.PollFor(1);
        Assert.AreEqual("Stop Dynamic", bench.Shell.FirstLine.StopName);
        Assert.AreEqual(
            "Fan control stopped for safety. The laptop now controls the fans.",
            bench.Shell.FirstLine.Title);
        await Press(bench.Small.StopDynamicCommand);
        bench.AssertMessage("Fan control had already ended. Nothing was changed.", StatusTone.Neutral);
    }

    // --- Helpers ------------------------------------------------------------------------------

    [GeneratedRegex(
        "Stop Dynamic|Dynamic (stopped|had|has|ended|was|ran|did|is on|is running|controls)" +
        "|(by|while) Dynamic( runs)?\\b(?! or Fixed| is off)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DynamicRan();

    [GeneratedRegex(
        @"\bIdle\b|no dynamic thermal session|no session|session over|last session (telemetry|scheduler)" +
        "|only shows the readings|Dynamic is off|has not run a thermal session",
        RegexOptions.IgnoreCase)]
    private static partial Regex NothingRuns();

    /// <summary>The service's own word for its state, with nothing beside it.</summary>
    [GeneratedRegex(@"^(Last reported · )?Stopped\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex OnlyStopped();

    private static void SetEmergency(FakeRuntimeUiClient client, string reason, bool isFault = false) =>
        client.Status = client.Status with
        {
            State = isFault ? "Faulted" : "EmergencyHandoff",
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            EmergencyStatus = reason,
            StopWouldHandOver = isFault,
            FixedProtection = null
        };

    /// <summary>The service's report, with its own reasons (ThermalOwnershipQualifier).</summary>
    private static RuntimeDoctorReportDto Report(string what)
    {
        const string noCpu = "CPU Package temperature is unavailable: no sample.";
        const string noGpu = "GPU core temperature is unavailable: no sample.";
        return what switch
        {
            "ready" => RuntimeUiSampleData.Doctor(),
            "no fan control" => Not("Razer HID is unavailable.") with { RazerHidAvailable = false },
            "no PawnIO" => RuntimeUiSampleData.DoctorWithoutPawnIo,
            "PawnIO not genuine" => RuntimeUiSampleData.DoctorWithUntrustedPawnIo,
            "no CPU temperature" => Not(noCpu) with { CpuPackageTemperatureHealthy = false },
            "no CPU temperature, GPU warm" => Not(noCpu, GpuWarm) with
            {
                CpuPackageTemperatureHealthy = false,
                GpuTemperatureHealthy = false
            },
            "GPU not chosen" => Not("NVML GPU selection is unavailable or ambiguous.") with
            {
                GpuSelectionDeterministic = false
            },
            "no GPU temperature" => Not(noGpu) with { GpuTemperatureHealthy = false },
            "no GPU temperature, CPU warm" => Not(CpuWarm, noGpu) with
            {
                CpuPackageTemperatureHealthy = false,
                GpuTemperatureHealthy = false
            },
            "no limits" => RuntimeUiSampleData.DoctorWithoutLimits,
            "no limits, CPU warm" => RuntimeUiSampleData.DoctorWithoutLimits with
            {
                CpuPackageTemperatureHealthy = false,
                Reasons = [CpuWarm, .. RuntimeUiSampleData.DoctorWithoutLimits.Reasons!]
            },
            "something else" => Not("Runtime Core says no."),
            "something else, CPU warm" => Not(CpuWarm, "Runtime Core says no.") with
            {
                CpuPackageTemperatureHealthy = false
            },
            "no reason at all" => Not(),
            "CPU warm" => Not(CpuWarm) with { CpuPackageTemperatureHealthy = false },
            "GPU warm" => Not(GpuWarm) with { GpuTemperatureHealthy = false },
            "both warm" => RuntimeUiSampleData.DoctorTooWarm,
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, null)
        };

        static RuntimeDoctorReportDto Not(params string[] reasons) =>
            RuntimeUiSampleData.Doctor(thermalOwnershipReady: false, reasons);
    }
}
