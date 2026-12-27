using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// After an emergency, a fault or without an answer nothing may look calmer than the first line, and
/// a change that changed nothing may not say that it did.
/// </summary>
[TestClass]
public sealed partial class HonestStatesTests
{
    private const string Heat =
        "Emergency firmware handoff required: CPU Package temperature held at or above 95 C for 10 " +
        "consecutive samples (latest 100.0 C).";

    private const string Silence = "The service does not answer.";

    private const string NoSlowCycles =
        "Healthy: no slow cycles in the last 120 (none this session).";

    private static TelemetryHealthDto Healthy => RuntimeUiSampleData.HealthyTelemetry;

    // --- Diagnostics --------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(
        "dynamic", "Session telemetry", "Healthy", "Required telemetry is healthy.", StatusTone.Good)]
    [DataRow(
        "dynamic, old readings", "Session telemetry", "Old readings",
        "The temperature readings are too old to rely on.", StatusTone.Warning)]
    [DataRow(
        "dynamic, no answer", "Last reported telemetry", "Not known", Silence, StatusTone.Warning)]
    [DataRow("dynamic, offline", "Last reported telemetry", "Not known", Silence, StatusTone.Muted)]
    [DataRow(
        "stopped", "Last session telemetry", "Session over", "No newer readings come from it.",
        StatusTone.Muted)]
    [DataRow(
        "emergency", "Last session telemetry", "Session over", "No newer readings come from it.",
        StatusTone.Muted)]
    [DataRow(
        "fault", "Last session telemetry", "Session over", "No newer readings come from it.",
        StatusTone.Muted)]
    [DataRow(
        "emergency, no answer", "Last session telemetry", "Not known", Silence, StatusTone.Warning)]
    [DataRow(
        "starting", "Session telemetry · session starting", "Healthy",
        "Required telemetry is healthy.", StatusTone.Muted)]
    [DataRow(
        "stopping", "Session telemetry · session stopping", "Healthy",
        "Required telemetry is healthy.", StatusTone.Muted)]
    public async Task SessionTelemetrySaysHealthyOnlyWhileThatIsKnown(
        string state,
        string label,
        string value,
        string detail,
        StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state);
        DiagnosticItem row = bench.Shell.Row(label);

        Assert.AreEqual(value, row.Value);
        Assert.AreEqual(detail, row.Detail);
        Assert.AreEqual(tone, row.Tone);
    }

    /// <summary>Any other word of the service is no calmer than the state, so it stays.</summary>
    [DataTestMethod]
    [DataRow("dynamic", "Session telemetry", StatusTone.Warning)]
    [DataRow("dynamic, old readings", "Session telemetry", StatusTone.Warning)]
    [DataRow("stopped", "Last session telemetry", StatusTone.Muted)]
    [DataRow("emergency", "Last session telemetry", StatusTone.Muted)]
    [DataRow("fault", "Last session telemetry", StatusTone.Muted)]
    public async Task TheServicesOwnBadNewsStays(string state, string label, StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state, RuntimeUiSampleData.StaleTelemetry);
        DiagnosticItem row = bench.Shell.Row(label);

        Assert.AreEqual("Stale", row.Value);
        Assert.AreEqual("CPU Package temperature is stale (age 10000 ms).", row.Detail);
        Assert.AreEqual(tone, row.Tone);
    }

    [DataTestMethod]
    [DataRow("dynamic", NoSlowCycles, 0, NoSlowCycles, StatusTone.Good)]
    [DataRow(
        "dynamic, no answer", NoSlowCycles, 0,
        "No slow cycles in the last 120 (none this session).", StatusTone.Muted)]
    [DataRow(
        "stopped", NoSlowCycles, 0,
        "No slow cycles in the last 120 (none this session).", StatusTone.Muted)]
    [DataRow(
        "emergency", NoSlowCycles, 0,
        "No slow cycles in the last 120 (none this session).", StatusTone.Muted)]
    [DataRow("fault", "Healthy", 0, "No slow cycles", StatusTone.Muted)]
    [DataRow("fault", "Healthy", 3, Display.Unavailable, StatusTone.Muted)]
    [DataRow(
        "emergency", "Degraded: 4 slow cycles in the last 120 (4 this session, max 900 ms).", 4,
        "Degraded: 4 slow cycles in the last 120 (4 this session, max 900 ms).", StatusTone.Muted)]
    public async Task SchedulerHealthDropsTheWordOutsideARunningSession(
        string state,
        string reported,
        int slowCycles,
        string value,
        StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state, change: status => status with
        {
            Scheduler = status.Scheduler with { SlowCycleCount = slowCycles },
            SchedulerHealth = reported
        });
        DiagnosticItem row = bench.Shell.Row("Scheduler health");

        Assert.AreEqual(value, row.Value);
        Assert.AreEqual(tone, row.Tone);
    }

    [TestMethod]
    public async Task OldReadingsDropTheWordOfTheSchedulerToo()
    {
        using Bench bench = await Bench.InAsync("dynamic, old readings");

        Assert.AreEqual(
            "No slow cycles in the last 120 (none this session).",
            bench.Shell.Row("Scheduler health").Value);
    }

    [DataTestMethod]
    [DataRow("dynamic", "Yes", "Runtime Core has qualified thermal ownership.", StatusTone.Good)]
    [DataRow("dynamic, no answer", "Not known", Silence, StatusTone.Warning)]
    [DataRow("firmware, no answer", "Not known", Silence, StatusTone.Warning)]
    [DataRow(
        "emergency, no answer", "Locked", "Fan control is locked after an emergency.",
        StatusTone.Warning)]
    [DataRow(
        "emergency", "Locked", "Fan control is locked after an emergency.", StatusTone.Warning)]
    [DataRow(
        "fault", "Locked", "Fan control is locked by a fault; see Last failure.", StatusTone.Danger)]
    [DataRow(
        "fault, stop again", "Not now",
        "A fault is in the way. Press Stop Dynamic. Last failure has the reason.",
        StatusTone.Danger)]
    [DataRow(
        "fault after an emergency, stop again", "Locked",
        "Fan control is locked by a fault; see Last failure.", StatusTone.Danger)]
    public async Task NoFanControlIsCalledReadyWhileItIsLocked(
        string state,
        string value,
        string detail,
        StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state);
        DiagnosticItem row = bench.Shell.Row("Thermal ownership ready");

        Assert.AreEqual(value, row.Value);
        Assert.AreEqual(detail, row.Detail);
        Assert.AreEqual(tone, row.Tone);
    }

    [TestMethod]
    public async Task WithoutAnAnswerTheLastReportIsYellowAndTheSchedulerGrey()
    {
        using Bench bench = await Bench.InAsync("dynamic, no answer");

        DiagnosticItem session = bench.Shell.Row("Thermal session");
        Assert.AreEqual("Last reported · Running", session.Value);
        Assert.AreEqual(StatusTone.Warning, session.Tone);
        DiagnosticItem state = bench.Shell.Row("Last reported runtime state");
        Assert.AreEqual("Running", state.Value);
        Assert.AreEqual(StatusTone.Warning, state.Tone);
        Assert.AreEqual(StatusTone.Muted, bench.Shell.Row("Overruns").Tone);
        Assert.AreEqual(StatusTone.Muted, bench.Shell.Row("Scheduler health").Tone);
    }

    // --- The first line, the tile and the header ----------------------------------------

    /// <summary>The first line itself is in <see cref="FirstLineTests"/>.</summary>
    [DataTestMethod]
    [DataRow("one fan in Manual", "not known", StatusTone.Warning)]
    [DataRow("both fans in Manual", "not known", StatusTone.Warning)]
    [DataRow("firmware, no answer", "not known", StatusTone.Warning)]
    [DataRow("reading", "reading", StatusTone.Neutral)]
    public async Task TheFanTileIsYellowWhileNobodyKnows(string state, string words, StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state, arrange: WithoutRealSpeed);

        Assert.AreEqual(Display.Unavailable, bench.Panel.FanValue);
        Assert.AreEqual(words, bench.Panel.FanCaption);
        Assert.AreEqual(tone, bench.Panel.FanTone);
    }

    /// <summary>
    /// The laptop is read again after each of them, and that is no reason to look alarmed.
    /// </summary>
    [DataTestMethod]
    [DataRow("firmware", "Fixed", false)]
    [DataRow("firmware", "Fixed", true)]
    [DataRow("fixed", "Firmware", false)]
    [DataRow("fixed", "Firmware", true)]
    [DataRow("dynamic", "Stop", false)]
    [DataRow("dynamic", "Stop", true)]
    [DataRow("firmware", "Silent", false)]
    [DataRow("firmware", "Silent", true)]
    [DataRow("firmware", "Window", false)]
    [DataRow("firmware", "Window", true)]
    public async Task NothingFlashesYellowWhileTheLaptopIsRead(
        string state,
        string change,
        bool saysFanSpeed)
    {
        using Bench bench = await Bench.InAsync(
            state,
            arrange: client => client.SaysFanSpeed = saysFanSpeed);
        var flashes = new SortedSet<string>(StringComparer.Ordinal);
        bench.Shell.FirstLine.PropertyChanged += (_, _) => LookAtTheLine();
        bench.Panel.PropertyChanged += (_, _) => LookAtThePanel();

        switch (change)
        {
            case "Fixed":
                bench.Panel.SelectFixedCommand.Execute(null);
                await RunAsync(bench.Panel.ApplyFixedCommand);
                break;
            case "Firmware":
                await RunAsync(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
                break;
            case "Stop":
                await RunAsync(bench.Panel.StopDynamicCommand);
                break;
            case "Window":
                bench.Shell.Connection.SetWindowOnScreen(false);
                await bench.PollFor(26);
                flashes.Clear();
                bench.Shell.Connection.SetWindowOnScreen(true);
                break;
            default:
                Assert.IsTrue(bench.Shell.Performance.TrySelectMode(change));
                await RunAsync(bench.Shell.Performance.ApplyCommand);
                break;
        }

        await bench.PollFor(1);
        Assert.AreEqual(0, flashes.Count, string.Join(Environment.NewLine, flashes));

        void LookAtTheLine()
        {
            FirstLineViewModel line = bench.Shell.FirstLine;
            if (line.Title == "Not known who controls the fans." && line.Tone == StatusTone.Warning)
            {
                flashes.Add($"First line: {line.Title} {line.Detail}");
            }
        }

        void LookAtThePanel()
        {
            if (bench.Panel.FooterTone == StatusTone.Warning)
            {
                flashes.Add($"Header: {bench.Panel.FooterText}");
            }

            if (bench.Panel.FanTone == StatusTone.Warning)
            {
                flashes.Add($"Tile: {bench.Panel.FanCaption}");
            }
        }
    }

    /// <summary>
    /// While Stopped, and without an answer, the top right of the full window and the line under the
    /// name in the small panel say the same. The dot at the top right is in
    /// <see cref="WpfViewSmokeTests"/>.
    /// </summary>
    [DataTestMethod]
    [DataRow("firmware", "Firmware · the laptop decides", StatusTone.Neutral)]
    [DataRow("fixed without a speed", "Fixed may still be on", StatusTone.Warning)]
    [DataRow("fixed, fan 1 in Auto", "Fixed may still be on", StatusTone.Warning)]
    [DataRow("fixed, no answer", "Fixed may still be on", StatusTone.Warning)]
    [DataRow("reading", "Reading who controls the fans", StatusTone.Neutral)]
    [DataRow("one fan in Manual", "Not known who controls the fans", StatusTone.Warning)]
    [DataRow("firmware, no answer", "Not known who controls the fans", StatusTone.Warning)]
    [DataRow("dynamic, no answer", "Not known who controls the fans", StatusTone.Warning)]
    [DataRow("emergency, no answer", "Not known who controls the fans", StatusTone.Warning)]
    public async Task BothHeadersSayWhoHasTheFans(string state, string words, StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state);

        Assert.AreEqual(words, bench.Shell.StateText);
        Assert.AreEqual(words, bench.Panel.FooterText);
        Assert.AreEqual(tone, bench.Panel.FooterTone);
    }

    [DataTestMethod]
    [DataRow(3500, 3500)]
    [DataRow(3500, 4200)]
    public async Task BothHeadersNameTheFixedSpeeds(int fan1, int fan2)
    {
        using Bench bench = await Bench.InAsync("fixed", change: status => status with
        {
            CurrentEffectiveFanTargetRpm = Math.Max(fan1, fan2)
        }, speeds: (fan1, fan2));
        string words = fan1 == fan2
            ? $"Fixed · {Display.Rpm(fan1)}"
            : $"Fixed · {fan1:N0} and {Display.Rpm(fan2)}";

        Assert.AreEqual(words, bench.Shell.StateText);
        Assert.AreEqual(words, bench.Panel.FooterText);
        Assert.AreEqual(StatusTone.Neutral, bench.Panel.FooterTone);
    }

    /// <summary>The words of every other state are the ones from before.</summary>
    [DataTestMethod]
    [DataRow("starting", "Starting", "Dynamic · Starting", StatusTone.Warning)]
    [DataRow("stopping", "Stopping", "Dynamic · Stopping", StatusTone.Warning)]
    [DataRow("emergency", "Emergency", "The laptop controls the fans", StatusTone.Warning)]
    [DataRow("fault", "Faulted", "Runtime fault · The fans could not be read back.", StatusTone.Danger)]
    [DataRow("firmware, offline", "Last reported · Stopped", "Runtime offline", StatusTone.Danger)]
    public async Task EveryOtherStateKeepsItsWords(
        string state,
        string topRight,
        string small,
        StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state);

        Assert.AreEqual(topRight, bench.Shell.StateText);
        Assert.AreEqual(small, bench.Panel.FooterText);
        Assert.AreEqual(tone, bench.Panel.FooterTone);
    }

    /// <summary>Red is not calmer than yellow, and a fault never said who has the fans.</summary>
    [TestMethod]
    public async Task AFaultKeepsItsWordsAndItsRedWhileTheServiceIsSilent()
    {
        using Bench bench = await Bench.InAsync("fault, no answer");

        Assert.IsTrue(bench.Shell.Connection.IsOnline);
        Assert.IsFalse(bench.Shell.Connection.ServiceAnswers);
        Assert.AreEqual("Last reported · Faulted", bench.Shell.StateText);
        Assert.AreEqual(StatusTone.Danger, bench.Shell.StateTone);
        Assert.AreEqual(
            "Runtime fault · The fans could not be read back.",
            bench.Panel.FooterText);
        Assert.AreEqual(StatusTone.Danger, bench.Panel.FooterTone);
    }

    [TestMethod]
    public async Task DynamicKeepsItsWordsInBothHeaders()
    {
        using Bench bench = await Bench.InAsync("dynamic");

        Assert.AreEqual("Running", bench.Shell.StateText);
        Assert.AreEqual($"Dynamic · {Display.Rpm(3400)}", bench.Panel.FooterText);
        Assert.AreEqual(StatusTone.Good, bench.Panel.FooterTone);
    }

    // --- Stop ---------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("dynamic", "Dynamic was stopped.", StatusTone.Good, "Stopped")]
    [DataRow(
        "emergency", "Fan control had already ended. Nothing was changed.", StatusTone.Neutral,
        "EmergencyHandoff")]
    [DataRow(
        "fault after an emergency, stop again",
        "The laptop has taken the fans. Fan control stays locked.", StatusTone.Neutral,
        "EmergencyHandoff")]
    [DataRow("fault, stop again", "The laptop has taken the fans.", StatusTone.Neutral, "Stopped")]
    [DataRow(
        "fault after fixed, stop again", "The laptop has taken the fans.", StatusTone.Neutral,
        "Stopped")]
    public async Task AStopSaysWhatItDid(
        string pressedIn,
        string words,
        StatusTone tone,
        string afterwards)
    {
        using Bench bench = await Bench.InAsync(pressedIn);
        await RunAsync(bench.Panel.StopDynamicCommand);
        await bench.PollFor(1);

        Assert.AreEqual(afterwards, bench.Shell.Connection.RuntimeStateName);
        AssertSaid(bench, words, tone);

        await bench.PollFor(7);
        Assert.IsFalse(bench.Panel.HasOperationMessage, "It is no error, so it goes after a while.");
    }

    /// <summary>Whether the service ever answers so is not established. There are words for it.</summary>
    [TestMethod]
    public async Task AStopThatWorksInAFaultThatStaysSaysSo()
    {
        using Bench bench = await Bench.InAsync("fault, stop again");
        bench.Service.StopEndsIn = "Faulted";
        await RunAsync(bench.Panel.StopDynamicCommand);

        Assert.AreEqual("Faulted", bench.Shell.Connection.RuntimeStateName);
        AssertSaid(bench, "Nothing was changed. The fault is still there.", StatusTone.Neutral);
    }

    /// <summary>The first line and its announcement say it.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task AStopThatAnEmergencyOrAFaultOvertakesSaysNothing(string state)
    {
        using Bench bench = await Bench.InAsync("dynamic");
        bench.Service.StopEndsIn = state;
        await RunAsync(bench.Panel.StopDynamicCommand);

        Assert.AreEqual(state, bench.Shell.Connection.RuntimeStateName);
        Assert.IsFalse(bench.Panel.HasOperationMessage);
        Assert.IsFalse(bench.Full.HasOperationMessage);
        Assert.IsTrue(string.IsNullOrEmpty(bench.Shell.ResultAnnouncement));
    }

    [TestMethod]
    public async Task WithAnOlderServiceAStopThatFailsKeepsItsRedWords()
    {
        using Bench bench = await Bench.InAsync("fault");
        bench.Client.IsOldService = true;
        await RunAsync(bench.Panel.StopDynamicCommand);

        Assert.AreEqual("Dynamic did not stop.", bench.Panel.OperationBrief);
        Assert.AreEqual(
            "Dynamic did not stop. FAN AUTO RESTORATION FAILED",
            bench.Full.OperationMessage);
        Assert.AreEqual(StatusTone.Danger, bench.Panel.OperationTone);
    }

    [TestMethod]
    public async Task AStopWithNothingToHandOverIsRedAndSaysThatNothingWasChanged()
    {
        using Bench bench = await Bench.InAsync("fault");
        await RunAsync(bench.Panel.StopDynamicCommand);

        Assert.AreEqual("Nothing was changed.", bench.Panel.OperationBrief);
        Assert.AreEqual(
            $"Nothing was changed. {FakeRuntimeUiClient.NothingToHandOver}",
            bench.Full.OperationMessage);
        Assert.AreEqual(StatusTone.Danger, bench.Panel.OperationTone);
    }

    // --- What the sample service answers -------------------------------------------------

    /// <summary>TelemetryHealthEvaluator (TelemetryHealth.cs 122).</summary>
    [TestMethod]
    public async Task TheSampleServiceCallsReadingsHealthyInTheServicesWords()
    {
        var client = new FakeRuntimeUiClient();
        Assert.AreEqual("Required telemetry is healthy.", client.Status.TelemetryHealth!.Reason);
        RuntimeStatusDto status =
            await client.StartThermalControlAsync("default", CancellationToken.None);
        Assert.AreEqual("Required telemetry is healthy.", status.TelemetryHealth!.Reason);
    }

    /// <summary>BladeRuntime.DescribeSchedulerHealth.</summary>
    [DataTestMethod]
    [DataRow(0, 0, 0, 0, "No session has run.")]
    [DataRow(12, 0, 0, 0, "Healthy")]
    [DataRow(360, 120, 0, 0, NoSlowCycles)]
    [DataRow(
        360, 120, 0, 3, "Healthy: no slow cycles in the last 120 (3 this session, max 390 ms).")]
    [DataRow(
        360, 120, 2, 3, "Degraded: 2 slow cycles in the last 120 (3 this session, max 390 ms).")]
    public void TheSampleServiceDescribesItsCyclesAsTheServiceDoes(
        int completed,
        int window,
        int recent,
        int slow,
        string words)
    {
        SchedulerMetrics cycles =
            RuntimeUiSampleData.Scheduler(completed, slow, 500, 370, 390, recentWindowSize: window);
        cycles = cycles with { RecentSlowCycleCount = recent };

        Assert.AreEqual(words, RuntimeUiSampleData.SchedulerHealth(cycles));
        Assert.AreEqual(words, RuntimeUiSampleData.Status(scheduler: cycles).SchedulerHealth);
    }

    /// <summary>
    /// PerformanceControl.cs 228-235, 296-340 and 481: compared first, and the levels only in Custom.
    /// </summary>
    [DataTestMethod]
    [DataRow("Balanced", null, null, "NoChangesRequired")]
    [DataRow("Silent", null, null, "Applied")]
    [DataRow("Custom", "Medium", "Low", "Applied")]
    public async Task TheSampleServiceSaysWhetherAModeChanged(
        string mode,
        string? cpu,
        string? gpu,
        string outcome)
    {
        var client = new FakeRuntimeUiClient();
        var request = new ApplyPerformanceProfileRequest(mode, cpu, gpu);
        RuntimeCommandResultDto first =
            await client.ApplyPerformanceProfileAsync(request, CancellationToken.None);
        Assert.AreEqual(
            new RuntimeCommandResultDto(true, outcome, "Target state verified."),
            first);

        RuntimeCommandResultDto again =
            await client.ApplyPerformanceProfileAsync(request, CancellationToken.None);
        Assert.AreEqual("NoChangesRequired", again.Outcome);
    }

    /// <summary>FanControl.cs 38-40, 256-301 and 679-680.</summary>
    [TestMethod]
    public async Task TheSampleServiceSaysWhetherTheFansChanged()
    {
        var client = new FakeRuntimeUiClient();
        const string auto = "Balanced + Auto verified; firmware fan control is active.";
        const string manual = "Balanced + Manual verified; RPM targets verified.";

        await Answers("Auto", null, "NoChangesRequired", auto);
        await Answers("Fixed", 3500, "Applied", manual);
        await Answers("Fixed", 3500, "NoChangesRequired", manual);
        await Answers("Fixed", 4200, "Applied", manual);
        await Answers("Auto", null, "Applied", auto);

        async Task Answers(string mode, int? rpm, string outcome, string words) => Assert.AreEqual(
            new RuntimeCommandResultDto(true, outcome, words),
            await client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest(mode, rpm, rpm),
                CancellationToken.None));
    }

    /// <summary>
    /// BladeRuntime.StopAsync and ThermalRuntimeController.Stop: an emergency stays one, and a fault ends
    /// only when the laptop takes the fans now.
    /// </summary>
    [DataTestMethod]
    [DataRow("dynamic", true, "Stopped")]
    [DataRow("emergency", true, "EmergencyHandoff")]
    [DataRow("fault after an emergency, stop again", true, "EmergencyHandoff")]
    [DataRow("fault, stop again", true, "Stopped")]
    [DataRow("fault", false, "Faulted")]
    public async Task TheSampleServiceStopsAsTheServiceDoes(string state, bool succeeds, string endsIn)
    {
        using Bench bench = await Bench.InAsync(state);
        StopThermalControlResultDto result =
            await bench.Client.StopThermalControlAsync(CancellationToken.None);

        Assert.AreEqual(succeeds, result.Succeeded);
        Assert.AreEqual(endsIn, result.FinalStatus.State);
        Assert.AreEqual(result.FinalStatus.State, bench.Client.Status.State);
        Assert.AreEqual(
            succeeds ? "Auto" : bench.Client.FanState.Mode.Zone1FanMode,
            bench.Client.FanState.Mode.Zone1FanMode);
    }

    // --- Apply --------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("custom")]
    [DataRow("custom, dynamic")]
    public async Task LevelsThatAreOnAlreadyCannotBeApplied(string state)
    {
        using Bench bench = await Bench.InAsync(state);
        foreach (CompactControlViewModel panel in new[] { bench.Panel, bench.Full })
        {
            Assert.IsTrue(panel.IsLevelsOpen);
            Assert.IsFalse(panel.ApplyCustomCommand.CanExecute(null));
            Assert.AreEqual("These levels are already on.", panel.ApplyNote);
            Assert.IsNull(panel.ModeBlockedReason);
        }

        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
        Assert.IsTrue(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.IsNull(bench.Panel.ApplyNote);

        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("Medium"));
        Assert.IsFalse(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.AreEqual("These levels are already on.", bench.Panel.ApplyNote);

        // With the cooling open, the sentence has no button to stand beside.
        if (state == "custom")
        {
            bench.Panel.SelectFixedCommand.Execute(null);
            Assert.AreEqual(FansNeedTime, bench.Panel.ApplyNote);
            Assert.IsNull(bench.Panel.ModeBlockedReason);
        }
    }

    [TestMethod]
    public async Task EveryOtherReasonForTheLockComesFirst()
    {
        using Bench bench = await Bench.InAsync("custom");
        bench.Client.IsOnline = false;
        await bench.PollFor(1);
        StringAssert.StartsWith(bench.Panel.ApplyNote!, "Not connected");

        using Bench silent = await Bench.InAsync("custom, dynamic");
        silent.FallSilent();
        Assert.AreEqual("The service does not answer right now.", silent.Panel.ApplyNote);
    }

    /// <summary>Balanced and Silent run through the same command and stay as they are.</summary>
    [TestMethod]
    public async Task OnlyCustomIsLockedWhenItIsOnAlready()
    {
        using Bench bench = await Bench.InAsync("firmware");
        Assert.AreEqual("Balanced", bench.Shell.Performance.SelectedMode);
        Assert.IsTrue(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.IsTrue(bench.Panel.SelectBalancedCommand.CanExecute(null));
        Assert.IsNull(bench.Panel.ApplyNote);
    }

    /// <summary>Whether it is on already cannot be said, so it can be applied.</summary>
    [TestMethod]
    public async Task ApplyStaysOpenWhileTheModeIsNotKnown()
    {
        using Bench bench = await Bench.InAsync("custom");
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await bench.PollFor(26);

        Assert.IsNull(InUse.Performance(bench.Shell.Connection));
        Assert.IsTrue(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.IsNull(bench.Panel.ApplyNote);
    }

    [TestMethod]
    public async Task TheLockDoesNotFlickerWhileTheLaptopIsRead()
    {
        using Bench bench = await Bench.InAsync("custom");
        int opened = 0;
        bench.Panel.PropertyChanged += (_, _) =>
        {
            opened += bench.Panel.ApplyCustomCommand.CanExecute(null) ? 1 : 0;
        };
        TaskCompletionSource gate = Gate();
        bench.Client.StatusGate = gate;
        AsyncRelayCommand firmware = bench.Shell.FansThermal.ApplyFirmwareAutoCommand;
        firmware.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        bench.Client.StatusGate = null;
        gate.SetResult();
        await UiTestWait.UntilAsync(() => !firmware.IsRunning);
        await bench.PollFor(1);

        Assert.AreEqual(0, opened);
        Assert.AreEqual("These levels are already on.", bench.Panel.ApplyNote);
    }

    /// <summary>
    /// From the press until the laptop has been read again, however long that takes and also when
    /// the first readings are refused.
    /// </summary>
    [DataTestMethod]
    [DataRow("custom", false)]
    [DataRow("custom", true)]
    [DataRow("custom, dynamic", false)]
    [DataRow("custom, dynamic", true)]
    public async Task ApplyStaysLockedForTheLevelsJustApplied(string state, bool refusesReadings)
    {
        using Bench bench = await Bench.InAsync(state);
        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
        AsyncRelayCommand apply = bench.Panel.ApplyCustomCommand;
        Assert.IsTrue(apply.CanExecute(null));

        TaskCompletionSource answer = Gate();
        TaskCompletionSource reading = Gate();
        bench.Client.CommandGate = answer;
        bench.Service.ReadingGate = reading;
        apply.Execute(null);
        int opened = 0;
        apply.CanExecuteChanged += (_, _) => Look();
        bench.Panel.PropertyChanged += (_, _) => Look();
        bench.Full.PropertyChanged += (_, _) => Look();
        Look();
        bench.Client.CommandGate = null;
        answer.SetResult();
        await UiTestWait.UntilAsync(() => bench.Service.IsReadingHeld);
        Look();
        bench.Client.RejectReadsWith = refusesReadings ? "The laptop did not answer." : null;
        bench.Service.ReadingGate = null;
        reading.SetResult();
        await UiTestWait.UntilAsync(() => !apply.IsRunning);
        Look();
        await bench.PollFor(2);
        Assert.AreEqual(refusesReadings, InUse.Performance(bench.Shell.Connection) is null);
        bench.Client.RejectReadsWith = null;
        await bench.PollFor(2);

        Assert.AreEqual(0, opened);
        Assert.AreEqual("High", InUse.Performance(bench.Shell.Connection)?.CpuLevel);
        Assert.IsFalse(apply.CanExecute(null));
        Assert.AreEqual("These levels are already on.", bench.Panel.ApplyNote);
        Assert.AreEqual("These levels are already on.", bench.Full.ApplyNote);
        Assert.AreEqual(1, bench.Client.PerformanceRequests.Count);

        void Look()
        {
            if (bench.Panel.ApplyCustomCommand.CanExecute(null) ||
                bench.Full.ApplyCustomCommand.CanExecute(null))
            {
                Interlocked.Increment(ref opened);
            }
        }
    }

    /// <summary>Other levels can be applied meanwhile, and the same ones once it is long ago.</summary>
    [DataTestMethod]
    [DataRow("custom")]
    [DataRow("custom, dynamic")]
    public async Task WhatWasAppliedDoesNotLockApplyForGood(string state)
    {
        using Bench bench = await Bench.InAsync(state);
        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await RunAsync(bench.Panel.ApplyCustomCommand);

        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("Medium"));
        Assert.IsTrue(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
        await bench.PollFor(26);

        Assert.IsNull(InUse.Performance(bench.Shell.Connection));
        Assert.IsTrue(bench.Panel.ApplyCustomCommand.CanExecute(null));
        Assert.IsNull(bench.Panel.ApplyNote);
    }

    [DataTestMethod]
    [DataRow("firmware", "Silent", "Silent was applied.")]
    [DataRow("silent", "Balanced", "Balanced was applied.")]
    [DataRow("firmware", "Custom", "Custom was applied.")]
    [DataRow("dynamic", "Silent", "Silent was applied.")]
    [DataRow("fixed", "Firmware", "Firmware was applied.")]
    [DataRow("firmware", "Fixed", "Fixed was applied.")]
    [DataRow("silent", "Silent", "Silent was already on. Nothing was changed.")]
    [DataRow("firmware", "Balanced", "Balanced was already on. Nothing was changed.")]
    [DataRow("firmware", "Firmware", "Firmware was already on. Nothing was changed.")]
    [DataRow("fixed", "Fixed", "Fixed was already on. Nothing was changed.")]
    public async Task AChangeSaysWhetherAnythingChanged(string state, string change, string words)
    {
        using Bench bench = await Bench.InAsync(state);
        await ChangeAsync(bench, change);

        AssertSaid(bench, words, StatusTone.Good);
    }

    /// <summary>
    /// Another program can have put the laptop on it a moment ago. The service then finds nothing to
    /// change, and Dynamic does not end because of that.
    /// </summary>
    [TestMethod]
    public async Task AnEndAfterAChangeThatChangedNothingIsNotPutDownToIt()
    {
        using Bench bench = await Bench.InAsync("dynamic");
        await ChangeAsync(bench, "Balanced");
        Assert.AreEqual(
            "Balanced was already on. Nothing was changed.",
            bench.Panel.OperationBrief);

        bench.Client.Status = bench.Client.Status with
        {
            State = "EmergencyHandoff",
            EmergencyStatus = Heat
        };
        await bench.PollFor(1);
        Assert.IsFalse(bench.Panel.HasOperationMessage);
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
    }

    private static async Task ChangeAsync(Bench bench, string change)
    {
        switch (change)
        {
            case "Firmware":
                await RunAsync(bench.Shell.FansThermal.ApplyFirmwareAutoCommand);
                break;
            case "Fixed":
                bench.Panel.SelectFixedCommand.Execute(null);
                bench.Shell.FansThermal.Fan1Target = 3500;
                await RunAsync(bench.Panel.ApplyFixedCommand);
                break;
            default:
                Assert.IsTrue(bench.Shell.Performance.TrySelectMode(change));
                await RunAsync(bench.Shell.Performance.ApplyCommand);
                break;
        }
    }

    private static void AssertSaid(Bench bench, string words, StatusTone tone)
    {
        foreach (CompactControlViewModel panel in new[] { bench.Panel, bench.Full })
        {
            Assert.AreEqual(words, panel.OperationBrief);
            Assert.AreEqual(words, panel.OperationMessage);
            Assert.AreEqual(tone, panel.OperationTone);
            Assert.IsFalse(panel.OperationIsError);
            Assert.IsFalse(panel.HasWholeMessage, "The box has nothing more to say.");
        }

        Assert.AreEqual(words, bench.Shell.ResultAnnouncement);
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    /// <summary>Both windows' view models on a clock of their own, over a service in this state.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        private bool _hasOldReadings;

        private Bench()
        {
            Service = new StoppingClient(Client);
            var connection = new RuntimeConnection(Service, new ImmediateUiDispatcher(), now: Now);
            connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Panel = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal StoppingClient Service { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Panel { get; }

        internal CompactControlViewModel Full { get; }

        /// <param name="state">What is on, and after a comma what is wrong with it.</param>
        /// <param name="health">What the service says of the readings.</param>
        /// <param name="change">What else is different in its status.</param>
        /// <param name="speeds">The two speeds of Fixed.</param>
        /// <param name="arrange">Sets up the service before the app first asks it anything.</param>
        internal static async Task<Bench> InAsync(
            string state,
            TelemetryHealthDto? health = null,
            Func<RuntimeStatusDto, RuntimeStatusDto>? change = null,
            (int Fan1, int Fan2)? speeds = null,
            Action<FakeRuntimeUiClient>? arrange = null)
        {
            var bench = new Bench();
            arrange?.Invoke(bench.Client);
            string[] parts = state.Split(", ");
            (string Mode, string Fan1, string Fan2, string? Profile, int? Target) set = parts[0] switch
            {
                "silent" => ("Silent", "Auto", "Auto", null, null),
                "custom" => ("Custom", "Auto", "Auto", null, null),
                "fixed without a speed" => ("Balanced", "Manual", "Manual", "Fan/Fixed", null),
                "fixed" or "fault after fixed" => (
                    "Balanced",
                    state == "fixed, fan 1 in Auto" ? "Auto" : "Manual",
                    "Manual",
                    "Fan/Fixed",
                    3500),
                "dynamic" or "reading" =>
                    ("Balanced", "Manual", "Manual", "Thermal/default", 3400),
                "one fan in Manual" => ("Balanced", "Auto", "Manual", null, null),
                "both fans in Manual" => ("Balanced", "Manual", "Manual", null, null),
                _ => ("Balanced", "Auto", "Auto", null, null)
            };
            bool isDynamic = parts[0] is "dynamic" or "reading" || state == "custom, dynamic";
            var fans = new RuntimeModeDto(set.Mode, set.Fan1, set.Mode, set.Fan2);
            (int rpm1, int rpm2) = speeds ?? (set.Target ?? 0, set.Target ?? 0);
            bench.Client.PerformanceState = new PerformanceStateDto(fans, "Medium", "Low", rpm1, rpm2);
            bench.Client.FanState = new FanStateDto(fans, rpm1, rpm2);
            bool hadSession = isDynamic || parts[0] is "stopped" or "emergency" or "fault";
            bench.Client.Status = Described(RuntimeUiSampleData.Status(
                state: isDynamic ? "Running" : "Stopped",
                sessionId: hadSession ? Guid.NewGuid() : null,
                currentProfile: isDynamic ? "Thermal/default" : set.Profile,
                effectiveFanTargetRpm: isDynamic ? 3400 : set.Target,
                health: health ?? Healthy,
                scheduler: hadSession
                    ? RuntimeUiSampleData.Scheduler(360, 0, 500, 370, 390, recentWindowSize: 120)
                    : null));
            await bench.PollFor(1);
            switch (parts[0])
            {
                case "starting":
                    await bench.GoTo("Starting");
                    break;
                case "stopping":
                    await bench.GoTo("Stopping");
                    break;
                case "emergency":
                    await bench.GoTo("EmergencyHandoff", Heat);
                    break;
                case "fault after an emergency":
                    await bench.GoTo("Faulted", Heat);
                    break;
                case "fault" or "fault after fixed":
                    await bench.GoTo("Faulted");
                    break;
                case "reading":
                    // Dynamic has just stopped, and nobody has looked at the fans since.
                    await bench.Client.StopThermalControlAsync(CancellationToken.None);
                    bench.Shell.Connection.AcceptCommandStatus(
                        bench.Client.Complete(bench.Client.Status));
                    break;
            }

            switch (parts[^1])
            {
                case "stop again":
                    bench.Client.Status = bench.Client.Status with { StopWouldHandOver = true };
                    await bench.PollFor(1);
                    break;
                case "old readings":
                    bench._hasOldReadings = true;
                    await bench.PollFor(5);
                    break;
                case "no answer":
                    bench.FallSilent();
                    break;
                case "offline":
                    bench.Client.IsOnline = false;
                    await bench.PollFor(1);
                    break;
            }

            return bench;

            RuntimeStatusDto Described(RuntimeStatusDto status) => change?.Invoke(status) ?? status;
        }

        /// <summary>The service hangs. The app notices by the clock, not by an answer.</summary>
        internal void FallSilent()
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(26).Ticks);
            Shell.Connection.SetWindowOnScreen(false);
            Shell.Connection.SetWindowOnScreen(true);
        }

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                if (!_hasOldReadings)
                {
                    Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                    Client.Status = Client.Status with
                    {
                        LatestAuthoritativeTelemetry = Client.TelemetrySample
                    };
                }

                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        public void Dispose()
        {
            // A test that fails while something is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            _ = Service.ReadingGate?.TrySetResult();
            _ = SpinWait.SpinUntil(
                () => !Shell.Performance.ApplyCommand.IsRunning &&
                    !Shell.FansThermal.StopDynamicCommand.IsRunning &&
                    !Shell.FansThermal.ApplyFirmwareAutoCommand.IsRunning,
                TimeSpan.FromSeconds(3));
            Full.Dispose();
            Panel.Dispose();
            Shell.Dispose();
        }

        private Task GoTo(string state, string? emergency = null)
        {
            Client.Status = Client.Status with
            {
                State = state,
                EmergencyStatus = emergency,
                LastFailureReason = state == "Faulted" ? "The fans could not be read back." : null,
                StopWouldHandOver = false
            };
            return PollFor(1);
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }

    /// <summary>
    /// The sample service, which can be told in which state a Stop that works ends, and to be slow to
    /// read the laptop.
    /// </summary>
    private sealed class StoppingClient(FakeRuntimeUiClient sample) : IRuntimeUiClient
    {
        internal string? StopEndsIn { get; set; }

        /// <summary>When set, reading the laptop awaits this.</summary>
        internal TaskCompletionSource? ReadingGate { get; set; }

        /// <summary>True once a reading has reached <see cref="ReadingGate"/>.</summary>
        internal bool IsReadingHeld { get; private set; }

        public bool IsLiveRuntimeChannel => false;

        public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
            sample.GetStatusAsync(cancellationToken);

        public Task<ThermalTelemetrySampleDto> GetTelemetrySampleAsync(
            CancellationToken cancellationToken) => sample.GetTelemetrySampleAsync(cancellationToken);

        public Task<TelemetrySnapshotDto> GetTelemetrySnapshotAsync(
            CancellationToken cancellationToken) => sample.GetTelemetrySnapshotAsync(cancellationToken);

        public async Task<PerformanceStateDto> GetPerformanceStateAsync(
            CancellationToken cancellationToken)
        {
            if (ReadingGate is { } gate)
            {
                IsReadingHeld = true;
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await sample.GetPerformanceStateAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task<PerformanceStateDto> LookAtPerformanceStateAsync(
            CancellationToken cancellationToken) =>
            sample.LookAtPerformanceStateAsync(cancellationToken);

        public Task<FanStateDto> GetFanStateAsync(CancellationToken cancellationToken) =>
            sample.GetFanStateAsync(cancellationToken);

        public Task<RuntimeDoctorReportDto> GetDoctorAsync(CancellationToken cancellationToken) =>
            sample.GetDoctorAsync(cancellationToken);

        public Task<RuntimeEventBatchDto> GetEventsAsync(
            long afterSequence,
            int maximumEvents,
            CancellationToken cancellationToken) =>
            sample.GetEventsAsync(afterSequence, maximumEvents, cancellationToken);

        public Task<IReadOnlyList<string>> ListBuiltInCurvesAsync(
            CancellationToken cancellationToken) => sample.ListBuiltInCurvesAsync(cancellationToken);

        public Task<StoredThermalCurveDocument> GetThermalCurveAsync(
            string name,
            CancellationToken cancellationToken) =>
            sample.GetThermalCurveAsync(name, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyPerformanceProfileAsync(
            ApplyPerformanceProfileRequest request,
            CancellationToken cancellationToken) =>
            sample.ApplyPerformanceProfileAsync(request, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyFanProfileAsync(
            ApplyFanProfileRequest request,
            CancellationToken cancellationToken) =>
            sample.ApplyFanProfileAsync(request, cancellationToken);

        public Task<RuntimeStatusDto> StartThermalControlAsync(
            string curve,
            CancellationToken cancellationToken) =>
            sample.StartThermalControlAsync(curve, cancellationToken);

        public Task<RecordStatus> SetRecordAsync(bool on, CancellationToken cancellationToken) =>
            sample.SetRecordAsync(on, cancellationToken);

        public Task<StopThermalControlResultDto> StopThermalControlAsync(
            CancellationToken cancellationToken)
        {
            if (StopEndsIn is not { } state)
            {
                return sample.StopThermalControlAsync(cancellationToken);
            }

            sample.Status = sample.Status with
            {
                State = state,
                EmergencyStatus = state == "EmergencyHandoff" ? Heat : null,
                LastFailureReason = state == "Faulted" ? "The fans could not be read back." : null
            };
            return Task.FromResult(new StopThermalControlResultDto(
                true,
                true,
                "Thermal session stopped.",
                sample.Status));
        }
    }
}
