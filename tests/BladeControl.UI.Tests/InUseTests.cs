using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// A tick means that this is in use and the service says so. A dashed edge means chosen and not
/// applied yet. When the service cannot say, nothing has a tick.
/// </summary>
[TestClass]
public sealed class InUseTests
{
    private const string Heat =
        "CPU Package temperature held at or above 95 C for 10 consecutive samples (latest 100.0 C).";

    private const string Refusal = "The firmware did not confirm the change.";

    private const string FixedInDoubt =
        "Not known who controls the fans. A Fixed speed may still be on, and it does not watch " +
        "temperature. Press Firmware to give them back to the laptop.";

    private const string MayStillBeOn = "A Fixed speed may still be on. Not watching temperature.";

    /// <summary>A profile and a speed of 0 stand for none.</summary>
    [DataTestMethod]
    [DataRow("Running", "Thermal/default", 3400, "Manual", "Manual", "Dynamic", null)]
    [DataRow("Stopped", "Fan/Fixed", 3500, "Manual", "Manual", "Fixed", null)]
    [DataRow("Stopped", "Fan/Fixed", 0, "Manual", "Manual", null, "Not known")]
    [DataRow("Stopped", "Fan/Fixed", 3500, "Auto", "Manual", null, "Not known")]
    [DataRow("Stopped", "Fan/Fixed", 3500, "Manual", "Auto", null, "Not known")]
    [DataRow("Stopped", "Fan/Fixed", 0, "Auto", "Auto", null, "Not known")]
    [DataRow("Stopped", null, 0, "Auto", "Auto", "Firmware", null)]
    [DataRow("Stopped", null, 0, "Manual", "Auto", null, "Not known")]
    [DataRow("Stopped", null, 0, "Auto", "Manual", null, "Not known")]
    [DataRow("Stopped", null, 0, "Auto", "Unknown", null, "Not known")]
    [DataRow("Stopped", null, 0, "Manual", "Manual", null, "Not known")]
    [DataRow("Starting", "Thermal/default", 3400, "Manual", "Manual", null, "Dynamic is starting")]
    [DataRow("Stopping", "Thermal/default", 3400, "Manual", "Manual", null, "Dynamic is stopping")]
    [DataRow("EmergencyHandoff", null, 0, "Auto", "Auto", "Firmware", "Locked, restart Windows")]
    [DataRow("Faulted", null, 0, "Auto", "Auto", null, "Locked, restart Windows")]
    public async Task TheTickIsOnTheCoolingTheServiceSaysIsInUse(
        string state,
        string? profile,
        int speed,
        string fan1,
        string fan2,
        string? inUse,
        string? note)
    {
        // It changes outside the app, so it must not matter what was in use before.
        foreach (string before in new[] { "Firmware", "Dynamic" })
        {
            using Bench bench = await Bench.OpenAsync(client =>
            {
                if (before == "Dynamic")
                {
                    Set(client, "Running", "Thermal/default", 3400, "Manual", "Manual");
                }
            });
            Assert.AreEqual(before, bench.CoolingInUse());

            Set(bench.Client, state, profile, speed, fan1, fan2);
            await bench.PollFor(10.5);

            Assert.AreEqual(inUse, bench.CoolingInUse(), $"Before: {before}");
            Assert.IsNull(bench.CoolingChosen(), $"Nobody chose anything. Before: {before}");
            Assert.AreEqual(note, bench.Shell.FansThermal.Note, $"Before: {before}");
        }
    }

    /// <summary>The app can be opened when it is already so.</summary>
    [DataTestMethod]
    [DataRow("Fan/Fixed", 0, "Manual", "Manual")]
    [DataRow("Fan/Fixed", 3500, "Auto", "Manual")]
    [DataRow(null, 0, "Auto", "Manual")]
    [DataRow(null, 0, "Manual", "Auto")]
    public async Task OpenedOnFansNobodyCanVouchForItTicksNothing(
        string? profile,
        int speed,
        string fan1,
        string fan2)
    {
        using Bench bench = await Bench.OpenAsync(client =>
            Set(client, "Stopped", profile, speed, fan1, fan2));

        Assert.IsNull(bench.CoolingInUse());
        Assert.IsNull(bench.CoolingChosen());
        Assert.AreEqual("Not known", bench.Shell.FansThermal.Note);
    }

    [DataTestMethod]
    [DataRow(0, "Manual", "Manual")]
    [DataRow(3500, "Auto", "Manual")]
    [DataRow(3500, "Manual", "Auto")]
    public async Task WithAnOlderServiceAFixedThatIsNotConfirmedKeepsAWarningThatClaimsNothing(
        int speed,
        string fan1,
        string fan2)
    {
        using Bench bench = await Bench.OpenAsync(client =>
        {
            client.IsOldService = true;
            Set(client, "Stopped", "Fan/Fixed", speed, fan1, fan2);
        });

        bench.AssertFixedWarning(FixedInDoubt);
        Assert.IsNull(CurrentStateMessage.Cooling(bench.Shell.Connection));
    }

    /// <summary>Not a Fixed that the service watches: there its word is enough.</summary>
    [DataTestMethod]
    [DataRow(null, 0)]
    [DataRow("Fan/Fixed", 3500)]
    public async Task ALookThatIsTooOldTakesTheTicksAway(string? profile, int speed)
    {
        string fan = profile is null ? "Auto" : "Manual";
        using Bench bench = await Bench.OpenAsync(client =>
        {
            client.IsOldService = true;
            Set(client, "Stopped", profile, speed, fan, fan);
        });
        Assert.IsNotNull(bench.CoolingInUse());
        Assert.AreEqual("Balanced", bench.ModeInUse());

        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await bench.PollFor(26);

        Assert.IsNull(bench.CoolingInUse());
        Assert.IsNull(bench.ModeInUse());
        Assert.AreEqual("Not known", bench.Shell.FansThermal.Note);
        Assert.AreEqual("Not known", bench.Shell.Performance.Note);
        if (profile is not null)
        {
            bench.AssertFixedWarning(FixedInDoubt);
        }

        bench.Client.RejectReadsWith = null;
        await bench.PollFor(10.5);
        Assert.IsNotNull(bench.CoolingInUse());
        Assert.AreEqual("Balanced", bench.ModeInUse());
    }

    /// <summary>A service that hangs stays connected, and its last word was Running.</summary>
    [TestMethod]
    public async Task AServiceThatNoLongerAnswersTicksNothing()
    {
        using Bench bench = await Bench.OpenAsync(client =>
            Set(client, "Running", "Thermal/default", 3400, "Manual", "Manual"));
        Assert.AreEqual("Dynamic", bench.CoolingInUse());
        Assert.AreEqual("Balanced", bench.ModeInUse());

        bench.Advance(26);
        bench.Shell.Performance.Refresh();
        bench.Shell.FansThermal.Refresh();

        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        Assert.IsNull(bench.CoolingInUse());
        Assert.IsNull(bench.ModeInUse());
    }

    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task ACoolingNotAppliedYetIsMarkedAsChosenAndTheTickStays(string chosen)
    {
        using Bench bench = await Bench.OpenAsync();
        (chosen == "Fixed" ? bench.Compact.SelectFixedCommand : bench.Compact.SelectDynamicCommand)
            .Execute(null);

        for (int look = 0; look < 2; look++)
        {
            Assert.AreEqual("Firmware", bench.CoolingInUse());
            Assert.AreEqual(chosen, bench.CoolingChosen());
            Assert.AreEqual("Not applied yet", bench.Shell.FansThermal.Note);
            await bench.PollFor(10.5);
        }

        bench.Shell.FansThermal.Mode = CoolingMode.FirmwareAuto;
        Assert.IsNull(bench.CoolingChosen(), "What is in use is not a choice to apply.");
        Assert.IsNull(bench.Shell.FansThermal.Note);
    }

    [TestMethod]
    public async Task ADynamicChosenWhileFixedIsOnDoesNotMoveTheTick()
    {
        using Bench bench = await Bench.OpenAsync(client =>
            Set(client, "Stopped", "Fan/Fixed", 3500, "Manual", "Manual"));

        bench.Compact.SelectDynamicCommand.Execute(null);

        Assert.AreEqual("Fixed", bench.CoolingInUse());
        Assert.AreEqual("Dynamic", bench.CoolingChosen());
        Assert.AreEqual($"Fixed {Display.Rpm(3500)}.", bench.Shell.FirstLine.Title);
    }

    [TestMethod]
    public async Task AnAppliedChoiceBecomesTheTick()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Compact.SelectFixedCommand.Execute(null);
        await RunAsync(bench.Compact.ApplyFixedCommand);

        Assert.AreEqual("Fixed", bench.CoolingInUse());
        Assert.IsNull(bench.CoolingChosen());
        Assert.IsNull(bench.Shell.FansThermal.Note);

        await RunAsync(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
        Assert.AreEqual("Firmware", bench.CoolingInUse());
        Assert.IsNull(bench.CoolingChosen());
    }

    /// <summary>Until the laptop was read again, nobody knows what a change under way has done.</summary>
    [TestMethod]
    public async Task WhileAChangeIsOnItsWayNothingHasATick()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.CommandGate = Gate();
        bench.Compact.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);

        Assert.IsNull(bench.ModeInUse());
        Assert.IsNull(bench.CoolingInUse());
        Assert.AreEqual("Silent", bench.ModeChosen());

        bench.Client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !bench.Shell.Performance.ApplyCommand.IsRunning);
        Assert.AreEqual("Silent", bench.ModeInUse());
        Assert.IsNull(bench.ModeChosen());
        Assert.AreEqual("Firmware", bench.CoolingInUse());
    }

    [TestMethod]
    public async Task ACustomNotAppliedYetIsMarkedAsChosenWithItsLevels()
    {
        using Bench bench = await Bench.OpenAsync();
        Assert.AreEqual("Balanced", bench.ModeInUse());
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.InUse), "They apply only in Custom.");
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.Chosen));

        bench.Compact.SelectCustomCommand.Execute(null);
        await bench.PollFor(10.5);

        Assert.AreEqual("Balanced", bench.ModeInUse());
        Assert.AreEqual("Custom", bench.ModeChosen());
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.InUse));
        Assert.AreEqual("CPU Medium, GPU Low", bench.Levels(ChoiceMark.Chosen));
        Assert.AreEqual("Not applied yet", bench.Shell.Performance.Note);

        await RunAsync(bench.Compact.ApplyCustomCommand);
        Assert.AreEqual("Custom", bench.ModeInUse());
        Assert.IsNull(bench.ModeChosen());
        Assert.AreEqual("CPU Medium, GPU Low", bench.Levels(ChoiceMark.InUse));
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.Chosen));
        Assert.IsNull(bench.Shell.Performance.Note);
    }

    [TestMethod]
    public async Task ALevelNotAppliedYetIsMarkedAsChosenAndTheTickStays()
    {
        using Bench bench = await Bench.OpenAsync(client => SetMode(client, "Custom", "Medium"));

        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));

        Assert.AreEqual("Custom", bench.ModeInUse());
        Assert.IsNull(bench.ModeChosen());
        Assert.AreEqual("CPU Medium, GPU Low", bench.Levels(ChoiceMark.InUse));
        Assert.AreEqual("CPU High", bench.Levels(ChoiceMark.Chosen));
        Assert.AreEqual("Not applied yet", bench.Shell.Performance.Note);

        bench.Shell.Performance.Undo();
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.Chosen));
        Assert.IsNull(bench.Shell.Performance.Note);
    }

    [TestMethod]
    public async Task AModeChangedOutsideTakesTheTickAlongButNotTheChoice()
    {
        using Bench bench = await Bench.OpenAsync();
        Assert.IsTrue(bench.Shell.Performance.TrySelectMode("Custom"));

        SetMode(bench.Client, "Silent", "Medium");
        await bench.PollFor(10.5);
        Assert.AreEqual("Silent", bench.ModeInUse());
        Assert.AreEqual("Custom", bench.ModeChosen());

        bench.Client.PerformanceState = bench.Client.PerformanceState with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Balanced", "Auto")
        };
        await bench.PollFor(10.5);
        Assert.IsNull(bench.ModeInUse(), "The two halves of the laptop disagree.");
        Assert.AreEqual("Not known", bench.Shell.Performance.Note);
    }

    /// <summary>
    /// Dynamic started elsewhere, long after the app last read the mode. The service reports only
    /// changes made since, so the old reading proves nothing and the app reads again.
    /// </summary>
    [TestMethod]
    public async Task ASessionStartedElsewhereDoesNotVouchForAnOldReading()
    {
        using Bench bench = await Bench.OpenAsync(windowOpen: false);
        await bench.PollFor(60);
        int readings = bench.Client.PerformanceStateRequestCount;
        SetMode(bench.Client, "Silent", "Medium");
        Set(bench.Client, "Running", "Thermal/default", 3400, "Manual", "Manual");
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await bench.PollFor(2);

        Assert.AreEqual("Dynamic", bench.CoolingInUse());
        Assert.IsNull(bench.ModeInUse());
        Assert.AreEqual("Not known", bench.Shell.Performance.Note);

        bench.Client.RejectReadsWith = null;
        await bench.PollFor(2);
        Assert.AreEqual("Silent", bench.ModeInUse());
        Assert.AreEqual(readings + 2, bench.Client.PerformanceStateRequestCount, "Two equal answers.");
    }

    [DataTestMethod]
    [DataRow("emergency", false, "Locked, restart Windows", "Not known until you restart Windows")]
    [DataRow("emergency", true, "Locked, restart Windows", "Not known until you restart Windows")]
    [DataRow("fault", false, "Locked, restart Windows", "Not known until you restart Windows")]
    [DataRow("fault", true, "Press Stop Dynamic first", "Not known while this lasts")]
    [DataRow("offline", false, "Not known", null)]
    public async Task AfterAFaultOrWithoutTheServiceNothingHasATick(
        string trouble,
        bool stopWouldHandOver,
        string note,
        string? unknown)
    {
        foreach (string before in new[] { "Firmware", "Fixed", "Dynamic" })
        {
            foreach (bool chosen in new[] { false, true })
            {
                using Bench bench = await Bench.OpenAsync(client =>
                {
                    SetMode(client, "Custom", "Medium");
                    SetCooling(client, before);
                });
                Assert.AreEqual(before, bench.CoolingInUse());
                Assert.AreEqual("CPU Medium, GPU Low", bench.Levels(ChoiceMark.InUse));
                if (chosen)
                {
                    bench.Shell.FansThermal.Mode =
                        before == "Fixed" ? CoolingMode.DynamicCurve : CoolingMode.Fixed;
                    Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
                }

                if (trouble == "offline")
                {
                    bench.Client.IsOnline = false;
                }
                else
                {
                    Fault(
                        bench.Client,
                        trouble == "emergency",
                        stopWouldHandOver,
                        before == "Dynamic" ? Guid.NewGuid() : null);
                }

                await bench.PollFor(1);

                string when = $"Before: {before}, chosen: {chosen}";
                bench.AssertNothingMarked(when);
                foreach (PageViewModel page in new PageViewModel[]
                {
                    bench.Shell.Performance, bench.Shell.FansThermal
                })
                {
                    (string? shown, string? until) = bench.WordsOf(page);
                    Assert.AreEqual(
                        before == "Dynamic"
                            ? note
                            : note.Replace("Stop Dynamic", "Stop Fixed", StringComparison.Ordinal),
                        shown,
                        when);
                    Assert.AreEqual(unknown, until, when);
                }
            }
        }
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AfterAnEmergencyTheModeHasATickOnlyIfTheServiceNamesIt(bool named)
    {
        using Bench bench = await Bench.OpenAsync(client => SetCooling(client, "Dynamic"));
        bench.Shell.Performance.TrySelectMode("Custom");
        bench.Client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Silent + Auto completed: {Heat}") with
        {
            PerformanceAfterEmergency = named
                ? bench.Client.PerformanceState with
                {
                    Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
                }
                : null
        };
        bench.Client.RejectReadsWith = "Runtime read rejected.";
        await bench.PollFor(1);

        Assert.AreEqual("Firmware", bench.CoolingInUse());
        Assert.IsNull(bench.Shell.FansThermal.Unknown);
        Assert.AreEqual(named ? "Silent" : null, bench.ModeInUse());
        Assert.IsNull(bench.ModeChosen(), "Nothing can be applied any more.");
        Assert.AreEqual("Locked, restart Windows", bench.Shell.Performance.Note);
        Assert.AreEqual(
            named ? null : "Not known until you restart Windows",
            bench.Shell.Performance.Unknown);
    }

    [TestMethod]
    public async Task AfterAnEmergencyInCustomTheSmallPanelNamesTheLevelsInOneLine()
    {
        using Bench bench = await Bench.OpenAsync(client =>
        {
            SetMode(client, "Custom", "Medium");
            SetCooling(client, "Dynamic");
        });
        Assert.IsTrue(bench.Compact.ShowsLevels);
        Assert.IsNull(bench.Compact.LockedLevels);

        bench.Client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: Heat) with
        {
            PerformanceAfterEmergency = bench.Client.PerformanceState
        };
        await bench.PollFor(1);

        Assert.IsFalse(bench.Compact.ShowsLevels, "They would push Stop out of view.");
        Assert.AreEqual("CPU Medium · GPU Low", bench.Compact.LockedLevels);
    }

    /// <summary>Diagnostics has no other source than the panel, so it knows no more.</summary>
    [DataTestMethod]
    [DataRow("emergency", "Not known until you restart Windows")]
    [DataRow("fault", "Not known while this lasts")]
    [DataRow("offline", "Not known")]
    [DataRow("old look", "Not known")]
    public async Task DiagnosticsNamesNoModeOrFanStateThatNobodyKnows(string trouble, string words)
    {
        using Bench bench = await Bench.OpenAsync(client =>
        {
            SetMode(client, "Custom", "Medium");
            SetCooling(client, "Fixed");
        });
        Assert.AreEqual("Custom", bench.Shell.Row("Performance").Value);
        Assert.AreEqual("CPU Medium · GPU Low", bench.Shell.Row("Performance").Detail);
        Assert.AreNotEqual(Display.Unavailable, bench.Shell.Row("Reported fan state").Value);

        await Cause(bench, trouble);

        Assert.AreEqual(words, bench.Shell.Row("Performance").Value);
        Assert.AreEqual(
            words,
            bench.Shell.Performance.Unknown ?? bench.Shell.Performance.Note,
            "As in the panel.");
        Assert.IsNull(bench.Shell.Row("Performance").Detail);
        Assert.AreEqual(Display.Unavailable, bench.Shell.Row("Reported fan state").Value);
    }

    [DataTestMethod]
    [DataRow("emergency")]
    [DataRow("fault")]
    [DataRow("offline")]
    public async Task AClickOnALockedChoiceLeavesNoMark(string trouble)
    {
        using Bench bench = await Bench.OpenAsync(client => SetCooling(client, "Dynamic"));
        await Cause(bench, trouble);

        bench.Shell.Performance.TrySelectMode("Custom");
        bench.Shell.Performance.TrySelectCpuLevel("High");
        bench.Shell.FansThermal.Mode = CoolingMode.Fixed;
        await bench.PollFor(1);

        Assert.IsNull(bench.ModeChosen());
        Assert.IsNull(bench.CoolingChosen());
        Assert.AreEqual(string.Empty, bench.Levels(ChoiceMark.Chosen));
        Assert.IsFalse(bench.Compact.SelectCustomCommand.CanExecute(null));
        Assert.IsFalse(bench.Compact.SelectFixedCommand.CanExecute(null));
        Assert.IsFalse(bench.Compact.SelectDynamicCommand.CanExecute(null));
    }

    private static async Task Cause(Bench bench, string trouble)
    {
        switch (trouble)
        {
            case "emergency":
                // A service from before the one that names the mode it left.
                bench.Client.Status = RuntimeUiSampleData.Status(
                    state: "EmergencyHandoff",
                    emergencyStatus: Heat);
                bench.Client.RejectReadsWith = "Runtime read rejected.";
                break;
            case "fault":
                Fault(bench.Client, emergency: false, stopWouldHandOver: true);
                break;
            case "offline":
                bench.Client.IsOnline = false;
                break;
            default:
                bench.Client.RejectReadsWith = "The laptop did not answer.";
                break;
        }

        await bench.PollFor(trouble == "old look" ? 26 : 1);
    }

    /// <summary>A warning may not get quieter when less is known.</summary>
    [DataTestMethod]
    [DataRow("fault")]
    [DataRow("offline")]
    public async Task WithAnOlderServiceAFixedThatWasOnKeepsItsWarningWhenNobodyCanSay(string trouble)
    {
        using Bench bench = await Bench.OpenAsync(client =>
        {
            client.IsOldService = true;
            SetCooling(client, "Fixed");
        });
        if (trouble == "offline")
        {
            bench.Client.IsOnline = false;
        }
        else
        {
            Fault(bench.Client, emergency: false, stopWouldHandOver: true);
        }

        await bench.PollFor(2);
        bench.AssertFixedWarning(MayStillBeOn);

        bench.Client.IsOnline = true;
        bench.Client.RejectReadsWith = null;
        SetCooling(bench.Client, "Firmware");
        await bench.PollFor(2);
        Assert.AreEqual("The laptop controls the fans.", bench.Shell.FirstLine.Title);
        Assert.IsNull(bench.Shell.FirstLine.FixedWarning);
    }

    [DataTestMethod]
    [DataRow("Stopped", null, false, true, null)]
    [DataRow("Running", null, false, true, null)]
    [DataRow("Starting", null, false, false, "Dynamic is starting. Wait a moment.")]
    [DataRow("Stopping", null, false, false, "Dynamic is stopping. Wait a moment.")]
    [DataRow(
        "EmergencyHandoff", Heat, false, false,
        "Locked, restart Windows. Not known until you restart Windows.")]
    [DataRow(
        "Faulted", Heat, true, false,
        "Locked, restart Windows. Not known until you restart Windows.")]
    [DataRow(
        "Faulted", null, false, false,
        "Locked, restart Windows. Not known until you restart Windows.")]
    [DataRow("Faulted", null, true, false, "Press Stop Dynamic first. Not known while this lasts.")]
    public async Task RefreshIsOffWhereTheServiceRefusesIt(
        string state,
        string? emergency,
        bool stopWouldHandOver,
        bool on,
        string? reason)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.Status = RuntimeUiSampleData.Status(
            state: state,
            sessionId: Guid.NewGuid(),
            emergencyStatus: emergency) with
        {
            StopWouldHandOver = stopWouldHandOver
        };
        await bench.PollFor(1);

        Assert.AreEqual(on, bench.Shell.Performance.RefreshCommand.CanExecute(null));
        Assert.AreEqual(reason, bench.Shell.Performance.RefreshBlockedReason);
    }

    [DataTestMethod]
    [DataRow("Stopped")]
    [DataRow("Starting")]
    [DataRow("Running")]
    [DataRow("Stopping")]
    [DataRow("Faulted")]
    [DataRow("EmergencyHandoff")]
    public async Task StopIsInViewWheneverItWouldBeTakenWhateverIsChosen(string state)
    {
        foreach (CoolingMode? choice in new CoolingMode?[]
        {
            null, CoolingMode.FirmwareAuto, CoolingMode.Fixed, CoolingMode.DynamicCurve
        })
        {
            foreach (bool chosenBefore in new[] { true, false })
            {
                using Bench bench = await Bench.OpenAsync();
                Choose(chosenBefore);
                bench.Client.Status = RuntimeUiSampleData.Status(state: state);
                await bench.PollFor(1);
                Choose(!chosenBefore);

                bool canStop = state is "Running" or "Faulted" or "EmergencyHandoff";
                Assert.AreEqual(canStop, bench.Shell.Connection.CanStopThermalControl);
                Assert.AreEqual(canStop, bench.Compact.StopDynamicCommand.CanExecute(null));
                if (canStop || state == "Stopped")
                {
                    Assert.AreEqual(canStop, HasStop(bench), $"{choice}");
                }

                void Choose(bool now)
                {
                    if (now && choice is { } mode)
                    {
                        bench.Shell.FansThermal.Mode = mode;
                    }
                }
            }
        }
    }

    [TestMethod]
    public async Task StopStaysInViewWhileAnotherCommandIsOnItsWay()
    {
        using Bench bench = await Bench.OpenAsync(client => SetCooling(client, "Dynamic"));
        bench.Shell.FansThermal.Mode = CoolingMode.Fixed;
        bench.Client.CommandGate = Gate();
        bench.Shell.FirstLine.StopCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.StopThermalRequestCount == 1);

        Assert.IsTrue(HasStop(bench));
        Assert.IsFalse(bench.Compact.StopDynamicCommand.CanExecute(null));

        bench.Client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !bench.Shell.FirstLine.StopCommand.IsRunning);
        Assert.IsFalse(HasStop(bench));
    }

    /// <summary>Stop in the first line, which both windows share and never scroll away.</summary>
    private static bool HasStop(Bench bench) =>
        bench.Compact.FirstLine.ShowsStop || bench.Compact.FirstLine.ShowsFilledStop;

    [DataTestMethod]
    [DataRow("Auto", "Auto", "Auto")]
    [DataRow("Manual", "Manual", "Manual")]
    [DataRow("Auto", "Manual", "Fan 1 Auto, fan 2 Manual")]
    [DataRow("Manual", "Auto", "Fan 1 Manual, fan 2 Auto")]
    public async Task DiagnosticsNamesTheModeOfBothFans(string fan1, string fan2, string expected)
    {
        using Bench bench = await Bench.OpenAsync(client =>
            Set(client, "Stopped", null, 0, fan1, fan2));

        Assert.AreEqual(expected, bench.Shell.Row("Firmware fan mode").Value);
    }

    /// <summary>
    /// A change can work and still be reported as an error. The message then said that it was not
    /// applied, next to a tick that said it was.
    /// </summary>
    [DataTestMethod]
    [DataRow("Firmware", "Firmware is on, but the change reported an error.")]
    [DataRow("Fixed", "Fixed is on, but the change reported an error.")]
    [DataRow("Dynamic", "Dynamic is running, but starting it reported an error.")]
    [DataRow("Stop", "Dynamic has stopped, but stopping it reported an error.")]
    [DataRow("Silent", "Silent is on, but the change reported an error.")]
    public async Task AChangeThatWorkedDespiteItsErrorIsNotCalledNotApplied(
        string change,
        string expected)
    {
        using Bench bench = await Bench.OpenAsync(client => SetCooling(
            client,
            change switch { "Firmware" => "Fixed", "Stop" => "Dynamic", _ => "Firmware" }));
        FansThermalViewModel fans = bench.Shell.FansThermal;
        AsyncRelayCommand command = change switch
        {
            "Firmware" => fans.ApplyFirmwareAutoCommand,
            "Fixed" => fans.ApplyFixedCommand,
            "Dynamic" => fans.StartDynamicCommand,
            "Stop" => fans.StopDynamicCommand,
            _ => bench.Shell.Performance.ApplyCommand
        };
        if (change == "Silent")
        {
            Assert.IsTrue(bench.Shell.Performance.TrySelectMode("Silent"));
        }

        if (change == "Fixed")
        {
            fans.Mode = CoolingMode.Fixed;
            fans.Fan1Target = 3500;
        }

        TaskCompletionSource gate = Gate();
        bench.Client.CommandGate = gate;
        bench.Client.RejectCommandsWith = Refusal;
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        if (change == "Silent")
        {
            SetMode(bench.Client, "Silent", "Medium");
        }
        else
        {
            SetCooling(bench.Client, change == "Stop" ? "Firmware" : change);
        }

        gate.SetResult();
        await UiTestWait.UntilAsync(() => !command.IsRunning);

        Assert.AreEqual($"{expected} {Refusal}", bench.Compact.OperationMessage);
        Assert.IsTrue(bench.Compact.OperationIsError);
        Assert.AreEqual(change == "Silent" ? "Silent" : "Balanced", bench.ModeInUse());
        Assert.AreEqual(
            change is "Fixed" or "Dynamic" ? change : "Firmware",
            bench.CoolingInUse());
        Assert.IsNull(bench.CoolingChosen());
        Assert.IsNull(bench.ModeChosen());
    }

    [TestMethod]
    public async Task ARefusedFixedLeavesTheTickAndDropsTheChoice()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Compact.SelectFixedCommand.Execute(null);
        bench.Client.RejectCommandsWith = Refusal;
        await RunAsync(bench.Compact.ApplyFixedCommand);

        Assert.AreEqual("Firmware", bench.CoolingInUse());
        Assert.IsNull(bench.CoolingChosen());
        Assert.AreEqual(
            $"Fixed was not applied. The laptop controls the fans. {Refusal}",
            bench.Compact.OperationMessage);
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    private static void SetCooling(FakeRuntimeUiClient client, string cooling)
    {
        switch (cooling)
        {
            case "Fixed":
                Set(client, "Stopped", "Fan/Fixed", 3500, "Manual", "Manual");
                break;
            case "Dynamic":
                Set(client, "Running", "Thermal/default", 3400, "Manual", "Manual");
                break;
            default:
                Set(client, "Stopped", null, 0, "Auto", "Auto");
                break;
        }
    }

    private static void Set(
        FakeRuntimeUiClient client,
        string state,
        string? profile,
        int speed,
        string fan1,
        string fan2)
    {
        client.Status = RuntimeUiSampleData.Status(
            state: state,
            currentProfile: profile,
            effectiveFanTargetRpm: speed == 0 ? null : speed,
            emergencyStatus: state == "EmergencyHandoff"
                ? $"Emergency handoff to Balanced + Auto completed: {Heat}"
                : null);
        RuntimeModeDto mode = client.PerformanceState.Mode with
        {
            Zone1FanMode = fan1,
            Zone2FanMode = fan2
        };
        client.PerformanceState = client.PerformanceState with
        {
            Mode = mode,
            Fan1Rpm = speed,
            Fan2Rpm = speed
        };
        client.FanState = new FanStateDto(mode, speed, speed);
        client.RejectReadsWith = state is "Stopped" or "Running" ? null : "Runtime read rejected.";
    }

    private static void SetMode(FakeRuntimeUiClient client, string mode, string cpu) =>
        client.PerformanceState = client.PerformanceState with
        {
            Mode = client.PerformanceState.Mode with
            {
                Zone1PerformanceMode = mode,
                Zone2PerformanceMode = mode
            },
            CpuLevel = cpu
        };

    private static void Fault(
        FakeRuntimeUiClient client,
        bool emergency,
        bool stopWouldHandOver,
        Guid? sessionId = null)
    {
        client.Status = RuntimeUiSampleData.Status(
            state: "Faulted",
            sessionId: sessionId,
            emergencyStatus: emergency
                ? $"Emergency handoff to firmware Auto failed: {Heat}"
                : null,
            lastFailureReason: Heat) with
        {
            StopWouldHandOver = stopWouldHandOver
        };
        client.RejectReadsWith = "Runtime host initialization failed.";
    }

    /// <summary>Both windows on one sample service, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        private Bench()
        {
            Shell = new ShellViewModel(
                new RuntimeConnection(
                    Client,
                    new ImmediateUiDispatcher(),
                    now: () => new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero)),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Compact = new CompactControlViewModel(Shell);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Compact { get; }

        internal static async Task<Bench> OpenAsync(
            Action<FakeRuntimeUiClient>? arrange = null,
            bool windowOpen = true)
        {
            var bench = new Bench();
            arrange?.Invoke(bench.Client);
            bench.Shell.Connection.SetWindowOnScreen(windowOpen);
            await bench.PollFor(1);
            return bench;
        }

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal string? CoolingInUse() => Cooling(ChoiceMark.InUse);

        internal string? CoolingChosen() => Cooling(ChoiceMark.Chosen);

        internal string? ModeInUse() => Mode(ChoiceMark.InUse);

        internal string? ModeChosen() => Mode(ChoiceMark.Chosen);

        internal string Levels(ChoiceMark mark)
        {
            CollectionAssert.AreEqual(
                Shell.Performance.CpuLevels.Concat(Shell.Performance.GpuLevels).ToArray(),
                Compact.CpuLevels.Concat(Compact.GpuLevels).ToArray());
            return string.Join(
                ", ",
                Shell.Performance.CpuLevels.Where(level => level.Mark == mark)
                    .Select(level => $"CPU {level.Value}")
                    .Concat(Shell.Performance.GpuLevels.Where(level => level.Mark == mark)
                        .Select(level => $"GPU {level.Value}")));
        }

        internal (string? Note, string? Unknown) WordsOf(PageViewModel page) =>
            page == Shell.Performance
                ? (Shell.Performance.Note, Shell.Performance.Unknown)
                : (Shell.FansThermal.Note, Shell.FansThermal.Unknown);

        internal void AssertNothingMarked(string when)
        {
            Assert.IsNull(CoolingInUse(), when);
            Assert.IsNull(CoolingChosen(), when);
            Assert.IsNull(ModeInUse(), when);
            Assert.IsNull(ModeChosen(), when);
            Assert.AreEqual(string.Empty, Levels(ChoiceMark.InUse), when);
            Assert.AreEqual(string.Empty, Levels(ChoiceMark.Chosen), when);
        }

        /// <summary>In the first line, so in both windows and on every page.</summary>
        internal void AssertFixedWarning(string words)
        {
            StringAssert.Contains(
                Shell.FirstLine.Message.FullText,
                $"{words} {FixedMessage.Detail}");
            Assert.IsTrue(Shell.FirstLine.IsFilled || Shell.FirstLine.Tone == StatusTone.Warning);
        }

        public void Dispose()
        {
            // A test that fails while a command is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            AsyncRelayCommand[] commands =
            [
                Shell.Performance.ApplyCommand,
                Shell.FansThermal.ApplyFirmwareAutoCommand,
                Shell.FansThermal.ApplyFixedCommand,
                Shell.FansThermal.StartDynamicCommand,
                Shell.FansThermal.StopDynamicCommand
            ];
            _ = SpinWait.SpinUntil(
                () => !commands.Any(command => command.IsRunning),
                TimeSpan.FromSeconds(3));
            Compact.Dispose();
            Shell.Dispose();
        }

        private string? Cooling(ChoiceMark mark) => Same(
            mark,
            [
                ("Firmware", Shell.FansThermal.FirmwareMark),
                ("Fixed", Shell.FansThermal.FixedMark),
                ("Dynamic", Shell.FansThermal.DynamicMark)
            ],
            [
                ("Firmware", Compact.FirmwareMark),
                ("Fixed", Compact.FixedMark),
                ("Dynamic", Compact.DynamicMark)
            ]);

        private string? Mode(ChoiceMark mark) => Same(
            mark,
            [.. Shell.Performance.Modes.Select(mode => (mode.Value, mode.Mark))],
            [
                ("Balanced", Compact.BalancedMark),
                ("Silent", Compact.SilentMark),
                ("Custom", Compact.CustomMark)
            ]);

        /// <summary>The one with this mark, in both windows, or null when there is none.</summary>
        private static string? Same(
            ChoiceMark mark,
            (string Name, ChoiceMark Mark)[] full,
            (string Name, ChoiceMark Mark)[] small)
        {
            CollectionAssert.AreEqual(full, small, "The two windows show different marks.");
            return full.Where(item => item.Mark == mark).Select(item => item.Name).SingleOrDefault();
        }
    }
}
