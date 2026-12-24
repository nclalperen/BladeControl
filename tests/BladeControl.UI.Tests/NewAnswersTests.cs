using System.ComponentModel;
using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// What the service answers since it ends a Fixed without a lock after a pause, goes on for a while
/// without known GPU limits, and notices a GPU level that was changed outside.
/// </summary>
[TestClass]
public sealed class NewAnswersTests
{
    private const string StopFixed = "Stop Fixed";

    private const string StopDynamic = "Stop Dynamic";

    private const string Unread = "Both fans were read in Auto, but a later read did not confirm it.";

    private const string Unconfirmed =
        "BladeControl was interrupted for 2 min. Fixed ended, but it is not confirmed that the laptop " +
        "has the fans. Stop tries again. Nothing is locked. " + Unread;

    private const string NoLimits =
        "The driver named no GPU thermal limits. It is asked again every few seconds. In force: keep " +
        "control 75 C, firmware Auto 77 C, immediate handoff 79 C. The session continues.";

    private const string NotPutBack =
        "Verification mismatch: performance or fan mode differs between zones.";

    private const string Refusal = "The firmware did not confirm the change.";

    private const string ChangeEnded = "Silent was applied, but Dynamic ended.";

    private const string StartEnded = "Dynamic was started, but ended again.";

    // --- A fault after Fixed ------------------------------------------------------------------

    /// <summary>
    /// By a Firmware or a Stop that a pause cut, by a handover that failed without one, and in an app
    /// that never saw the Fixed.
    /// </summary>
    [DataTestMethod]
    [DataRow("Firmware", false)]
    [DataRow("Firmware", true)]
    [DataRow("Stop", false)]
    [DataRow("Stop", true)]
    [DataRow("no pause", false)]
    [DataRow("no pause", true)]
    [DataRow("not seen", false)]
    public async Task InAFaultAfterFixedNothingNamesDynamicAsTheWayOut(string how, bool afterDynamic)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.FaultAfterFixedAsync(how, afterDynamic);

        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
        Assert.AreEqual(StopFixed, bench.Shell.FirstLine.StopName);
        Assert.IsTrue(bench.Shell.FirstLine.ShowsFilledStop);
        Assert.AreEqual(!bench.Small.HasOperationMessage, bench.Small.HasApplyRow);
        Assert.AreEqual(
            "Stop Fixed asks the laptop once more to take them. If this stays, restart Windows.",
            bench.Shell.FirstLine.Action);
        Assert.AreEqual("Press Stop Fixed first", bench.Shell.Performance.Note);
        Assert.AreEqual("Press Stop Fixed first", bench.Shell.FansThermal.Note);
        Assert.AreEqual(
            "Press Stop Fixed first. Diagnostics has the reason.",
            bench.Shell.Connection.StaticProfileBlockedReason);
        Assert.AreEqual("Press Stop Fixed.", bench.Shell.WhatToDo!.Steps[0].Text);
        Assert.AreEqual(
            "A fault is in the way. Press Stop Fixed. Last failure has the reason.",
            bench.Shell.Row("Thermal ownership ready").Detail);
        bench.AssertNoTextHas(StopDynamic);

        bench.FallSilent();
        Assert.AreEqual(StopFixed, bench.Shell.FirstLine.StopName);
        bench.AssertNoTextHas(StopDynamic);
        bench.Client.IsOnline = false;
        await bench.PollFor(1);
        bench.AssertNoTextHas(StopDynamic);
        bench.Client.IsOnline = true;
        await bench.PollFor(1);
        bench.AssertNoTextHas(StopDynamic);

        await bench.StopAsync();
        await bench.PollFor(12);
        Assert.AreEqual("The laptop controls the fans.", bench.Shell.FirstLine.Title);
        Assert.IsNull(bench.Shell.FirstLine.FixedWarning);
        Assert.IsNull(bench.Shell.Performance.Note);
        Assert.IsNull(bench.Shell.FansThermal.Note);
        Assert.IsNull(bench.Shell.WhatToDo);
        Assert.IsTrue(bench.Small.StartDynamicCommand.CanExecute(null));
        Assert.IsTrue(bench.Shell.Connection.CanApplyStaticProfile);
    }

    /// <summary>What failed stays. The rest of the message goes with the fault that it speaks of.</summary>
    [TestMethod]
    public async Task ARefusedFirmwareSaysWhatDidNotHappenForAsLongAsItIsSo()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.FaultAfterFixedAsync("Firmware", afterDynamic: false);
        bench.AssertError("Firmware was not applied.", $"Firmware was not applied. {Unconfirmed}");
        Assert.AreEqual(
            "BladeControl can't confirm who controls the fans.",
            bench.Shell.FirstLine.Title);
        Assert.AreEqual(Unconfirmed, bench.Shell.Row("Last failure").Value);
        Assert.IsFalse(bench.Small.HasApplyRow, "It says nothing new, and there is no room for it.");

        // By the command line: the app's own Stop has a message that takes the place of this one.
        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(12);
        Assert.AreEqual("The laptop controls the fans.", bench.Shell.FirstLine.Title);
        Assert.AreEqual("Firmware was not applied.", bench.Small.OperationBrief);
        Assert.AreEqual(
            "Firmware was not applied. Diagnostics has the reason in its event list.",
            bench.Small.OperationMessage);
    }

    [TestMethod]
    public async Task AStopOfFixedThatFailsAgainSaysSoAndTheNextOneFreesEverything()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.FaultAfterFixedAsync("Firmware", afterDynamic: true);
        bench.Client.CutsEndOfFixed = Unread;
        await bench.StopAsync();
        await bench.PollFor(1);

        bench.AssertError("Stop Fixed did not work.", $"Stop Fixed did not work. {Unread}");
        Assert.AreEqual(StopFixed, bench.Shell.FirstLine.StopName);
        bench.AssertNoTextHas(StopDynamic);

        await bench.StopAsync();
        await bench.PollFor(1);
        Assert.AreEqual("The laptop has taken the fans.", bench.Small.OperationBrief);
        Assert.IsFalse(bench.Small.OperationIsError);
        StringAssert.StartsWith(
            bench.Shell.Diagnostics.Events.First(item => item.Kind == "SessionStopped").Message,
            "Standalone Manual fan profile stopped");
        Assert.IsTrue(bench.Small.StartDynamicCommand.CanExecute(null));
    }

    /// <summary>
    /// The first line has the long warning about Fixed then, and the panel of the same window says that
    /// the readings are old. The bottom row goes only while everything in it stands above.
    /// </summary>
    [DataTestMethod]
    [DataRow("refused Firmware")]
    [DataRow("failed Stop Fixed")]
    [DataRow("no message")]
    [DataRow("no Stop can end it")]
    [DataRow("silent service")]
    [DataRow("silent service, no Stop can end it")]
    public async Task InAFaultAfterFixedNothingIsSaidTwice(string how)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.FaultAfterFixedAsync(
            how == "no message" ? "Stop"
            : how.EndsWith("no Stop can end it", StringComparison.Ordinal) ? "not put back"
            : "Firmware",
            afterDynamic: false);
        if (how == "failed Stop Fixed")
        {
            bench.Client.CutsEndOfFixed = Unread;
            await bench.StopAsync();
        }

        bench.HasOldReadings = true;
        await bench.PollFor(5);
        bool isSilent = how.StartsWith("silent", StringComparison.Ordinal);
        if (isSilent)
        {
            bench.FallSilent();
        }

        FirstLineViewModel line = bench.Shell.FirstLine;
        Assert.AreEqual("Fault", line.Sign);
        Assert.AreEqual(StopFixed, line.StopName);
        Assert.IsTrue(line.HasOldReadings);
        if (how.EndsWith("no Stop can end it", StringComparison.Ordinal))
        {
            // BladeControl found the fans in Auto, so no Fixed can be on, and there is room.
            Assert.IsNull(line.FixedWarning);
            Assert.AreEqual(Display.ReadingsTooOld, line.Note);
            Assert.AreEqual(StatusTone.Warning, line.NoteTone);
        }
        else
        {
            Assert.IsNotNull(line.FixedWarning);
            Assert.AreEqual(string.Empty, line.Note);
            Assert.AreEqual(StatusTone.Neutral, line.NoteTone);
        }

        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            StringAssert.StartsWith(window.ReadingsNote, "Old readings, from ");
            Assert.AreEqual(how != "no message", window.HasOperationMessage);
            Assert.IsNotNull(window.ApplyNote);
            Assert.AreEqual(isSilent || how == "no message", window.HasApplyRow);
        }
    }

    /// <summary>Stop Fixed takes the message away, and the sentence does not come back for it.</summary>
    [TestMethod]
    public async Task WhileStopFixedRunsOnlyTheChangeIsNoted()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.FaultAfterFixedAsync("Firmware", afterDynamic: false);
        bench.HasOldReadings = true;
        await bench.PollFor(5);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.CommandGate = gate;
        bench.Small.StopDynamicCommand.Execute(null);
        try
        {
            await bench.PollFor(1);
            Assert.AreEqual("A change is still being applied.", bench.Shell.FirstLine.Note);
            Assert.AreEqual(StatusTone.Neutral, bench.Shell.FirstLine.NoteTone);
            bench.AssertNoMessage();
            foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
            {
                Assert.IsNull(window.OperationBrief);
                StringAssert.StartsWith(window.ReadingsNote, "Old readings, from ");
                Assert.IsTrue(window.HasApplyRow);
            }
        }
        finally
        {
            gate.SetResult();
            await UiTestWait.UntilAsync(() => !bench.Small.StopDynamicCommand.IsRunning);
        }
    }

    /// <summary>What locks it is an emergency then, and only the row says so in the panel.</summary>
    [TestMethod]
    public async Task AnEmergencyKeepsItsRowBesideAMessage()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ApplyFixedAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.CommandGate = gate;
        Task firmware = bench.PressFirmwareAsync();

        // Only the refusal of a command that was under way stays beside an emergency.
        bench.End("Faulted", null);
        bench.Client.Status = bench.Client.Status with { StopWouldHandOver = true };
        bench.Client.RejectCommandsWith = Refusal;
        gate.SetResult();
        await firmware;
        await bench.PollFor(1);

        Assert.IsTrue(bench.Shell.Connection.MayFixedBeOn);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.IsTrue(window.HasOperationMessage);
            Assert.AreEqual(
                "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.",
                window.ApplyNote);
            Assert.IsTrue(window.HasApplyRow);
        }
    }

    /// <summary>
    /// Every other state names what the app saw on last. That is Fixed after an emergency in Fixed.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic runs")]
    [DataRow("Dynamic ended in a fault")]
    [DataRow("emergency")]
    [DataRow("emergency not confirmed")]
    [DataRow("emergency not confirmed, a Fixed may be on")]
    public async Task AFaultOfDynamicAndAnEmergencyKeepTheNameOfTheButton(string state)
    {
        using Bench bench = await Bench.OpenAsync();
        bool wasFixed = state.EndsWith("a Fixed may be on", StringComparison.Ordinal);
        if (wasFixed)
        {
            await bench.ApplyFixedAsync();
        }
        else
        {
            await bench.StartAsync();
        }

        switch (state)
        {
            case "Dynamic runs":
                break;
            case "Dynamic ended in a fault":
                bench.Client.EndWithoutLock(laptopHasTheFans: false, Unread);
                break;
            case "emergency":
                bench.End("EmergencyHandoff", "Balanced");
                break;
            default:
                bench.End("Faulted", null);
                bench.Client.Status = bench.Client.Status with { StopWouldHandOver = true };
                break;
        }

        // The service tries for 15 seconds by itself. Only after them it is a fault.
        await bench.PollFor(state == "Dynamic ended in a fault" ? 16 : 1);
        Assert.AreEqual(wasFixed ? StopFixed : StopDynamic, bench.Shell.FirstLine.StopName);
        bench.AssertNoTextHas(wasFixed ? StopDynamic : StopFixed);
        if (state == "Dynamic ended in a fault")
        {
            Assert.AreEqual("Press Stop Dynamic first", bench.Shell.Performance.Note);
            Assert.AreEqual("Press Stop Dynamic.", bench.Shell.WhatToDo!.Steps[0].Text);
        }
    }

    /// <summary>The button gets its name together with the fault, not one poll later.</summary>
    [TestMethod]
    public async Task TheNameOfTheButtonIsRaisedWithTheFault()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ApplyFixedAsync();
        string shown = bench.Shell.FirstLine.StopName;
        bench.Shell.FirstLine.PropertyChanged += (object? _, PropertyChangedEventArgs args) =>
        {
            if (args.PropertyName == nameof(FirstLineViewModel.StopName))
            {
                shown = bench.Shell.FirstLine.StopName;
            }
        };

        bench.Client.EndFixedWithoutLock(laptopHasTheFans: false, Unread);
        await bench.PollFor(0.5);
        Assert.AreEqual(StopFixed, shown);
    }

    // --- The event list -----------------------------------------------------------------------

    /// <summary>The service reports a look without limits as a success, and that is no good news.</summary>
    [TestMethod]
    public void NoEventInTheListHasTheGoodColour()
    {
        foreach (string kind in Enum.GetNames<RuntimeEventKind>())
        {
            foreach (bool? succeeded in new bool?[] { null, true, false })
            {
                var item = new RuntimeEventViewModel(
                    new RuntimeEventDto(kind, 1, DateTimeOffset.UtcNow, "Words.", Succeeded: succeeded));
                Assert.AreNotEqual(StatusTone.Good, item.Tone, $"{kind}, succeeded: {succeeded}");
                if (kind is "SessionStarted" || (kind is "RecoveryResult" && succeeded == true))
                {
                    Assert.AreEqual(StatusTone.Neutral, item.Tone, kind);
                }

                if (kind is "RecoveryResult" && succeeded == false)
                {
                    Assert.AreEqual(StatusTone.Danger, item.Tone);
                }
            }
        }
    }

    /// <summary>
    /// The same kind of event can mean a change from outside, so the mode is read again after each of
    /// them, in the poll that brings it.
    /// </summary>
    [DataTestMethod]
    [DataRow("Performance state changed. The session continues in Silent.", "Silent")]
    [DataRow(NoLimits, "Balanced")]
    public async Task AfterEveryRecoveryTheModeIsRightInTheSamePollAndNothingIsSaid(
        string words,
        string mode)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(9);
        bench.AssertNoMessage();
        bool came = false;
        bench.Shell.Connection.EventsReceived += (events, _) =>
            came |= events.Any(item => item.Message == words);

        bench.Client.PerformanceState = Bench.State(mode);
        bench.Client.Append("RecoveryResult", words, succeeded: true);
        for (int poll = 0; poll < 2 && !came; poll++)
        {
            await bench.PollFor(0.5);
        }

        Assert.IsTrue(came);
        Assert.AreEqual(mode, bench.Shell.Performance.SelectedMode);
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual(
                mode == "Silent" ? ChoiceMark.InUse : ChoiceMark.NotInUse,
                window.SilentMark);
            Assert.AreEqual(
                mode == "Balanced" ? ChoiceMark.InUse : ChoiceMark.NotInUse,
                window.BalancedMark);
        }

        await bench.PollFor(3);
        bench.AssertNoMessage();
        Assert.IsNull(bench.Shell.EmergencyAnnouncement);
        Assert.AreEqual("Dynamic controls the fans.", bench.Shell.FirstLine.Title);
        Assert.AreEqual(
            StatusTone.Neutral,
            bench.Shell.Diagnostics.Events.First(item => item.Message == words).Tone);
    }

    // --- An end that comes later than the message ---------------------------------------------

    /// <summary>
    /// The service asks three times for the limits before it gives up, five seconds apart: about ten
    /// seconds after a change, about fifteen after a start.
    /// </summary>
    [DataTestMethod]
    [DataRow("change", 10.0)]
    [DataRow("change", 15.0)]
    [DataRow("change", 19.0)]
    [DataRow("start", 10.0)]
    [DataRow("start", 15.0)]
    [DataRow("start", 19.0)]
    public async Task AnEndWithALockAfterTheMessageIsGoneIsToldAsTheError(string what, double later)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        if (what == "change")
        {
            await bench.PollFor(30);
            await bench.ChangeAsync("Silent");
        }

        await bench.PollFor(later);
        bench.AssertNoMessage();
        string reason = bench.End("EmergencyHandoff", what == "change" ? "Silent" : "Balanced");
        await bench.PollFor(0.5);

        string brief = what == "change" ? ChangeEnded : StartEnded;
        bench.AssertError(brief, $"{brief} {reason}");
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
        await bench.PollFor(60);
        bench.AssertError(brief, $"{brief} {reason}");
    }

    [DataTestMethod]
    [DataRow("change")]
    [DataRow("start")]
    public async Task AnEndWithALockTwentyFiveSecondsLaterIsNotPutDownToIt(string what)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        if (what == "change")
        {
            await bench.PollFor(30);
            await bench.ChangeAsync("Silent");
        }

        await bench.PollFor(25);
        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(2);
        bench.AssertNoMessage();
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
    }

    /// <summary>The app may have been without a poll for a while, so the message can still stand.</summary>
    [TestMethod]
    public async Task AnEndLongAfterTheChangeIsNotToldEvenIfNoPollCameBetween()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(30);
        await bench.ChangeAsync("Silent");
        bench.Advance(24);
        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(1);
        bench.AssertNoMessage();
    }

    /// <summary>Without a lock the link still ends with the message.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AnEndWithoutALockTenSecondsLaterIsNotPutDownToTheChange(bool laptopHasTheFans)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(30);
        await bench.ChangeAsync("Silent");
        await bench.PollFor(10);
        bench.Client.EndWithoutLock(laptopHasTheFans, Unread);
        await bench.PollFor(2);
        bench.AssertNoMessage();
    }

    [DataTestMethod]
    [DataRow("a Stop that failed")]
    [DataRow("a Stop that worked")]
    [DataRow("a change that changed nothing")]
    [DataRow("a change that failed")]
    public async Task AStopOrAnotherCommandEndsTheLinkToAStart(string between)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(9);
        switch (between)
        {
            case "a Stop that failed":
                bench.Client.RejectCommandsWith = Refusal;
                await bench.StopAsync();
                bench.Client.RejectCommandsWith = null;
                break;
            case "a Stop that worked":
                await bench.StopAsync();
                await bench.PollFor(0.5);
                await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
                break;
            case "a change that changed nothing":
                await bench.ChangeAsync("Balanced");
                break;
            default:
                bench.Client.RejectCommandsWith = Refusal;
                await bench.ChangeAsync("Silent");
                bench.Client.RejectCommandsWith = null;
                break;
        }

        await bench.PollFor(2);
        bench.End("EmergencyHandoff", "Balanced");
        await bench.PollFor(2);
        foreach (PageViewModel page in new PageViewModel[]
        {
            bench.Shell.Performance, bench.Shell.FansThermal
        })
        {
            Assert.IsFalse(
                page.StatusMessage?.Contains("ended", StringComparison.Ordinal) == true,
                page.StatusMessage);
        }
    }

    [TestMethod]
    public async Task AStopEndsTheLinkToAChange()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(30);
        await bench.ChangeAsync("Silent");
        await bench.PollFor(9);
        bench.Client.RejectCommandsWith = Refusal;
        await bench.StopAsync();
        bench.Client.RejectCommandsWith = null;
        await bench.PollFor(2);
        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(2);
        Assert.IsNull(bench.Shell.Performance.StatusMessage);
        StringAssert.StartsWith(bench.Small.OperationBrief, "Dynamic did not stop.");
    }

    /// <summary>The newer of two commands is the one that the end is put down to.</summary>
    [TestMethod]
    public async Task ALateEndBelongsToTheChangeMadeSinceTheStart()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(5);
        await bench.ChangeAsync("Silent");
        await bench.PollFor(10);
        string reason = bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(1);
        bench.AssertError(ChangeEnded, $"{ChangeEnded} {reason}");
        Assert.IsNull(bench.Shell.FansThermal.StatusMessage);
    }

    /// <summary>After a fault nobody knows the mode, so the message must not go on naming it.</summary>
    [TestMethod]
    public async Task AFaultAfterALateEndTakesTheModeOutOfTheError()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StartAsync();
        await bench.PollFor(30);
        await bench.ChangeAsync("Silent");
        await bench.PollFor(10);
        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(15);
        string reason = bench.End("Faulted", null);
        await bench.PollFor(1);
        bench.AssertError(
            "Dynamic ended after the change.",
            $"Dynamic ended after the change. {reason}");
    }

    // --- Diagnostics --------------------------------------------------------------------------

    [TestMethod]
    public async Task ASilentConnectionSaysThatTheServiceDoesNotAnswer()
    {
        using Bench bench = await Bench.OpenAsync();
        Assert.IsNull(bench.Shell.Row("Connection").Detail);
        bench.FallSilent();
        bench.Shell.Diagnostics.Refresh();
        DiagnosticItem row = bench.Shell.Row("Connection");
        Assert.AreEqual("Online", row.Value);
        Assert.AreEqual("The service does not answer.", row.Detail);
        Assert.AreEqual(StatusTone.Warning, row.Tone);

        bench.Client.IsOnline = false;
        await bench.PollFor(1);
        bench.Shell.Diagnostics.Refresh();
        Assert.AreEqual(bench.Shell.Connection.TransportError, bench.Shell.Row("Connection").Detail);
    }

    /// <summary>
    /// A computer called TEST. The three versions at the top are left alone, so that they can be read,
    /// and every other text is cleaned.
    /// </summary>
    [TestMethod]
    public async Task AComputerCalledTestDoesNotChangeTheThreeVersions()
    {
        const string build = "0.1.8-test+aaaaaaaaaaaa";
        const string error = @"D:/Backup/ann/x.json was denied to TEST\ann on test.";
        var client = new FakeRuntimeUiClient();
        client.Status = client.Status with { RuntimeBuild = build, LastFailureReason = error };
        client.Append("RecoveryResult", error);
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        var diagnostics = new DiagnosticsViewModel(
            connection,
            CancellationToken.None,
            appVersion: new AppVersion(build),
            publicText: new PublicText(@"C:\Users\ann", ["TEST"], "TEST", "ann"));
        await connection.PollOnceAsync(CancellationToken.None);
        await connection.PollOnceAsync(CancellationToken.None);
        diagnostics.Refresh();

        string[] lines = diagnostics.BuildDiagnosticsText().Split(Environment.NewLine);
        CollectionAssert.AreEqual(
            new[]
            {
                "BladeControl UI diagnostics",
                $"App version: {build}",
                $"Service version: {build}",
                $"Windows version: {Environment.OSVersion.Version}"
            },
            lines[..4]);
        string rest = string.Join('\n', lines[4..]);
        const string clean = @"D:/Backup/[user]/x.json was denied to [computer]\[user] on [computer].";
        Assert.AreEqual(3, rest.Split(clean).Length, rest);
        StringAssert.DoesNotMatch(rest, new Regex(@"\btest\b", RegexOptions.IgnoreCase));
        Assert.IsFalse(rest.Contains("/ann/", StringComparison.OrdinalIgnoreCase), rest);
    }

    /// <summary>Both windows on a service that is stopped, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        private Bench()
        {
            Shell = new ShellViewModel(
                new RuntimeConnection(Client, new ImmediateUiDispatcher(), now: Now),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        /// <summary>The service goes on answering, but its temperatures stay the last ones.</summary>
        internal bool HasOldReadings { get; set; }

        internal static async Task<Bench> OpenAsync()
        {
            var bench = new Bench();
            bench.Shell.Connection.SetWindowOnScreen(true);
            await bench.PollFor(12);
            Assert.AreEqual("The laptop controls the fans.", bench.Shell.FirstLine.Title);
            return bench;
        }

        internal static PerformanceStateDto State(string mode) =>
            new(new RuntimeModeDto(mode, "Manual", mode, "Manual"), "Medium", "Low", 3300, 3300);

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                if (!HasOldReadings)
                {
                    Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                }

                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal async Task FaultAfterFixedAsync(string how, bool afterDynamic)
        {
            if (afterDynamic)
            {
                await StartAsync();
                await PollFor(1);
                await StopAsync();
                await PollFor(12);
                Assert.IsNotNull(Client.Status.SessionId);
            }

            if (how != "not seen")
            {
                await ApplyFixedAsync();
            }

            switch (how)
            {
                case "Firmware":
                    Client.CutsEndOfFixed = Unread;
                    await PressFirmwareAsync();
                    break;
                case "not put back":
                    Client.FailsToPutBackAfterFixed = NotPutBack;
                    await PressFirmwareAsync();
                    break;
                case "Stop":
                    Client.CutsEndOfFixed = Unread;
                    await Client.StopThermalControlAsync(CancellationToken.None);
                    break;
                case "no pause":
                    // The service keeps the name of the Fixed then.
                    Client.Status = Client.Status with
                    {
                        State = "Faulted",
                        LastFailureReason = "FAN AUTO RESTORATION FAILED",
                        StopWouldHandOver = true
                    };
                    Client.RejectReadsWith = "FAN AUTO RESTORATION FAILED";
                    break;
                default:
                    Client.EndFixedWithoutLock(laptopHasTheFans: false, Unread);
                    break;
            }

            await PollFor(1);
        }

        internal async Task ApplyFixedAsync()
        {
            Small.SelectFixedCommand.Execute(null);
            await RunAsync(Small.ApplyFixedCommand);
            await PollFor(9);
            Assert.IsTrue(Shell.Connection.IsFixedInForce);
        }

        internal Task PressFirmwareAsync() => RunAsync(Shell.FansThermal.ApplyFirmwareAutoCommand);

        internal Task StartAsync() => RunAsync(Small.StartDynamicCommand);

        internal Task StopAsync() => RunAsync(Small.StopDynamicCommand);

        internal Task ChangeAsync(string mode)
        {
            Assert.IsTrue(Shell.Performance.TrySelectMode(mode));
            Shell.Performance.ApplyCommand.Execute(null);
            return UiTestWait.UntilAsync(() => !Shell.Performance.ApplyCommand.IsRunning);
        }

        /// <summary>An emergency, or one after which nobody knows who has the fans.</summary>
        internal string End(string state, string? leftOn)
        {
            string reason = state == "Faulted"
                ? $"Emergency handoff to firmware Auto failed: {NoLimits}"
                : $"Emergency handoff to {leftOn} + Auto completed: {NoLimits}";
            Client.Status = Client.Status with
            {
                State = state,
                CurrentProfile = null,
                CurrentEffectiveFanTargetRpm = null,
                GpuLimits = null,
                PerformanceChange = null,
                EmergencyStatus = reason,
                LastFailureReason = reason,
                PerformanceAfterEmergency = leftOn is null ? null : State(leftOn),
                StopWouldHandOver = false
            };
            Client.RejectReadsWith = "Runtime read rejected.";
            return reason;
        }

        /// <summary>The service hangs. The app notices by the clock, not by an answer.</summary>
        internal void FallSilent()
        {
            Advance(26);
            Shell.Connection.SetWindowOnScreen(false);
            Shell.Connection.SetWindowOnScreen(true);
            Small.Refresh();
            Full.Refresh();
            Assert.IsFalse(Shell.Connection.ServiceAnswers);
        }

        internal void AssertError(string brief, string whole)
        {
            foreach (CompactControlViewModel window in new[] { Small, Full })
            {
                Assert.AreEqual(brief, window.OperationBrief);
                Assert.AreEqual(whole, window.OperationMessage);
                Assert.IsTrue(window.OperationIsError);
            }

            Assert.AreEqual(whole, Shell.ResultAnnouncement, "What a screen reader says.");
        }

        internal void AssertNoMessage()
        {
            Assert.IsFalse(Small.HasOperationMessage, Small.OperationMessage);
            Assert.IsFalse(Full.HasOperationMessage);
        }

        /// <summary>What both windows, a screen reader and the message of Windows say.</summary>
        internal void AssertNoTextHas(string words)
        {
            Shell.Diagnostics.Refresh();
            Shell.Monitoring.Refresh();
            string?[] texts =
            [
                Shell.FirstLine.StopName, Shell.FirstLine.Message.FullText, Shell.WhatToDo?.ToString(),
                Shell.StateText, Shell.RuntimeStateLabel, Shell.EmergencyAnnouncement,
                Shell.ResultAnnouncement, Shell.ConnectionNoticeDetail, Shell.Monitoring.StaleLabel,
                Shell.Performance.Note, Shell.Performance.Unknown, Shell.Performance.ApplyBlockedReason,
                Shell.Performance.ModeBlockedReason, Shell.Performance.RefreshBlockedReason,
                Shell.FansThermal.Note, Shell.FansThermal.Unknown, Shell.FansThermal.CurveNote,
                Shell.FansThermal.ProfileBlockedReason, Shell.FansThermal.StartBlockedReason,
                Shell.Diagnostics.BuildDiagnosticsText(), TroubleNotice.For(Shell.Connection)?.Text,
                .. new[] { Small, Full }.SelectMany(window => new[]
                {
                    window.ApplyNote, window.ModeBlockedReason, window.ModeLockedHelp,
                    window.DynamicBlockedReason, window.RefreshNote, window.FanCaption,
                    window.FooterText, window.OperationBrief, window.OperationMessage
                })
            ];
            string[] wrong = [.. texts.OfType<string>().Where(text =>
                text.Contains(words, StringComparison.OrdinalIgnoreCase))];
            Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        }

        public void Dispose()
        {
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }

        private static async Task RunAsync(AsyncRelayCommand command)
        {
            Assert.IsTrue(command.CanExecute(null));
            command.Execute(null);
            await UiTestWait.UntilAsync(() => !command.IsRunning);
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
