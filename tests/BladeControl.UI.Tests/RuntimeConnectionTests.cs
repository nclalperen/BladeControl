using System.Text.Json;
using System.Text.Json.Nodes;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

[TestClass]
public sealed class RuntimeConnectionTests
{
    [TestMethod]
    public async Task DisconnectedStartupReconnectsAndPopulatesShellFromRuntimeData()
    {
        var client = new FakeRuntimeUiClient { IsOnline = false };
        var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        using var shell = new ShellViewModel(
            connection,
            new UiSettings { SelectedPage = "Monitoring" },
            isDesignPreview: false);

        Assert.AreEqual(RuntimeConnectionState.Connecting, connection.State);
        Assert.AreEqual("Connecting to the BladeControl service.", shell.FirstLine.Title);
        Assert.AreSame(shell.Monitoring, shell.SelectedPage);

        await connection.PollOnceAsync(CancellationToken.None);

        Assert.AreEqual(RuntimeConnectionState.Offline, connection.State);
        Assert.AreEqual(
            "Not connected to the BladeControl service.",
            shell.FirstLine.Title);
        Assert.IsTrue(shell.FirstLine.ShowsReconnect);
        Assert.IsTrue(shell.ReconnectCommand.CanExecute(null));
        StringAssert.Contains(connection.TransportError!, "not reachable");
        Assert.IsFalse(connection.CanApplyStaticProfile);

        client.IsOnline = true;
        await connection.ReconnectAsync(CancellationToken.None);
        await connection.RefreshProfilesNowAsync(CancellationToken.None);
        shell.Performance.Refresh();

        Assert.AreEqual(RuntimeConnectionState.Online, connection.State);
        Assert.AreEqual("Runtime online", shell.ConnectionLabel);
        Assert.AreEqual("Stopped", shell.RuntimeStateLabel);
        Assert.IsFalse(shell.HasConnectionNotice);
        using var panel = new CompactControlViewModel(shell);
        StringAssert.Contains(panel.CpuTemperature, "61");
        Assert.AreEqual(panel.CpuTemperature, shell.Row("CPU package temperature").Value);
        Assert.AreEqual("Balanced", shell.Row("Performance").Value);
        Assert.AreEqual("Balanced", shell.Row("Performance last read").Value);
        Assert.AreEqual(TelemetryOrigin.ProviderSample, connection.TelemetryOrigin);
    }

    [DataTestMethod]
    [DataRow("Starting", false, "Dynamic is starting")]
    [DataRow("Running", true, "Stop Dynamic")]
    [DataRow("Stopping", false, "Dynamic is stopping")]
    [DataRow("Faulted", true, "Locked by a fault")]
    [DataRow("EmergencyHandoff", true, "Restart Windows")]
    public async Task EveryNonStoppedStateGatesStaticWrites(
        string state,
        bool canStop,
        string expectedReason)
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(state: state)
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        var performance = new PerformanceViewModel(connection, CancellationToken.None);
        performance.Refresh();

        Assert.IsFalse(connection.CanApplyStaticProfile);
        Assert.AreEqual(canStop, connection.CanStopThermalControl);
        Assert.IsNotNull(connection.StaticProfileBlockedReason);
        StringAssert.Contains(connection.StaticProfileBlockedReason!, expectedReason);

        // The one write that the service takes besides: it keeps Dynamic running.
        Assert.AreEqual(state == "Running", performance.ApplyCommand.CanExecute(null));
        if (state == "Running")
        {
            return;
        }

        performance.ApplyCommand.Execute(null);
        Assert.AreEqual(0, client.PerformanceRequests.Count);
    }

    [TestMethod]
    public async Task ReadinessDefaultsFalseAndBackendReasonsKeepStartDisabled()
    {
        var client = new FakeRuntimeUiClient
        {
            Doctor = RuntimeUiSampleData.Doctor(
                thermalOwnershipReady: false,
                reasons: ["PawnIO provenance is not safe for thermal ownership."])
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());

        Assert.IsFalse(connection.IsThermalOwnershipReady);
        Assert.IsFalse(connection.CanStartThermalControl);
        StringAssert.Contains(connection.ThermalReadinessReason, "Not connected");

        await connection.PollOnceAsync(CancellationToken.None);
        using var shell = new ShellViewModel(connection, new UiSettings(), isDesignPreview: false);
        using var panel = new CompactControlViewModel(shell);
        panel.SelectDynamicCommand.Execute(null);

        Assert.IsFalse(connection.IsThermalOwnershipReady);
        Assert.IsFalse(connection.CanStartThermalControl);
        StringAssert.Contains(connection.ThermalReadinessReason, "PawnIO provenance");
        Assert.IsFalse(panel.StartDynamicCommand.CanExecute(null));
        StringAssert.StartsWith(panel.DynamicBlockedReason!, "Dynamic can't start right now.");
        StringAssert.Contains(shell.Row("Thermal ownership ready").Detail!, "PawnIO provenance");
    }

    [TestMethod]
    public async Task DuplicateViewModelCommandIsPreventedWhileFirstRequestIsInFlight()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        var performance = new PerformanceViewModel(connection, CancellationToken.None);
        performance.Refresh();
        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        performance.ApplyCommand.Execute(null);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);

        Assert.IsTrue(connection.IsCommandInFlight);
        Assert.IsTrue(performance.ApplyCommand.IsRunning);
        Assert.IsFalse(performance.ApplyCommand.CanExecute(null));

        performance.ApplyCommand.Execute(null);
        Assert.AreEqual(1, client.PerformanceRequests.Count);

        client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !performance.ApplyCommand.IsRunning);

        Assert.AreEqual(1, client.PerformanceRequests.Count);
        Assert.IsFalse(connection.IsCommandInFlight);
        Assert.IsFalse(performance.StatusIsError);
    }

    [TestMethod]
    public async Task ConnectionGateRefusesConcurrentCallerWithoutInvokingIt()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<RuntimeCommandOutcome> first = connection.ExecuteAsync(
            async (runtime, token) =>
            {
                await runtime.ApplyFanProfileAsync(
                    new ApplyFanProfileRequest("Auto", null, null),
                    token);
                return RuntimeCommandOutcome.Ok("first completed");
            });
        await UiTestWait.UntilAsync(() => client.FanRequests.Count == 1);
        int secondInvocations = 0;

        RuntimeCommandOutcome second = await connection.ExecuteAsync((_, _) =>
        {
            secondInvocations++;
            return Task.FromResult(RuntimeCommandOutcome.Ok("should not run"));
        });

        Assert.IsFalse(second.Succeeded);
        StringAssert.Contains(second.Message, "still in flight");
        Assert.AreEqual(0, secondInvocations);
        Assert.AreEqual(1, client.FanRequests.Count);

        client.CommandGate.SetResult();
        RuntimeCommandOutcome completed = await first;
        Assert.IsTrue(completed.Succeeded);
    }

    [TestMethod]
    public async Task BackendRejectionIsSurfacedVerbatimWithoutDisconnectOrRetry()
    {
        const string rejection = "Runtime Core rejected High because it is not hardware validated.";
        var client = new FakeRuntimeUiClient { RejectCommandsWith = rejection };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        var performance = new PerformanceViewModel(connection, CancellationToken.None);
        performance.Refresh();

        performance.ApplyCommand.Execute(null);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);
        await UiTestWait.UntilAsync(() => !performance.ApplyCommand.IsRunning);

        StringAssert.EndsWith(performance.StatusMessage, rejection);
        Assert.IsTrue(performance.StatusIsError);
        Assert.AreEqual(RuntimeConnectionState.Online, connection.State);
        Assert.IsNull(connection.TransportError);
        Assert.AreEqual(1, client.PerformanceRequests.Count);
    }

    /// <summary>
    /// Both states raise a prominent alert and permit a stop, but they are not the same event
    /// and are no longer coloured the same.
    /// </summary>
    /// <remarks>
    /// EmergencyHandoff is reached only after firmware Auto has been established and verified:
    /// cooling is safely with the firmware and the machine is fine. It warrants attention — a
    /// thermal event happened and the session will not resume by itself — which is Warning.
    /// Faulted is the state where the handoff could not be established, so ownership is
    /// genuinely uncertain, and that stays Danger. The runtime separates these two outcomes
    /// deliberately; painting them identically told a user their machine was broken when the
    /// safety system had just done its job.
    /// </remarks>
    [DataTestMethod]
    [DataRow("Faulted", "CPU sensor failed", null, "Diagnostics has the reason.", StatusTone.Danger)]
    [DataRow("EmergencyHandoff", null, "Firmware Auto handoff verified", "The laptop now controls the fans.", StatusTone.Warning)]
    public async Task FaultAndEmergencyStatesRenderProminentAlertsAndPermitStop(
        string state,
        string? failure,
        string? emergency,
        string expectedAlert,
        StatusTone expectedTone)
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                state: state,
                lastFailureReason: failure,
                emergencyStatus: emergency)
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);

        FirstLineMessage line = FirstLineMessage.For(connection);
        Assert.IsNotNull(line.Sign);
        StringAssert.Contains(line.FullText, expectedAlert);
        Assert.AreEqual(expectedTone, line.Tone);
        Assert.AreEqual(FirstLineButton.Stop, line.Button);
        DiagnosticItem reason = connection.Row("Last failure");
        Assert.AreEqual(failure ?? Display.Unavailable, reason.Value);
        Assert.AreEqual(failure is null ? StatusTone.Neutral : StatusTone.Danger, reason.Tone);
        Assert.AreEqual(expectedTone, connection.Row("Runtime state").Tone);
        Assert.IsTrue(connection.CanStopThermalControl);
        Assert.IsFalse(connection.CanApplyStaticProfile);
    }

    [TestMethod]
    public async Task OldAuthoritativeTelemetryIsMarkedStaleInsteadOfRenderedAsLive()
    {
        DateTimeOffset now = new(2026, 8, 17, 12, 0, 0, TimeSpan.Zero);
        ThermalTelemetrySampleDto oldSample = RuntimeUiSampleData.Telemetry(
            timestamp: now - RuntimeConnection.StaleTelemetryThreshold - TimeSpan.FromSeconds(2));
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "default",
                telemetry: oldSample,
                health: new TelemetryHealthDto("Healthy", "Last read succeeded.", true))
        };
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            now: () => now);
        await connection.PollOnceAsync(CancellationToken.None);

        Assert.AreEqual(TelemetryOrigin.ThermalSession, connection.TelemetryOrigin);
        Assert.IsTrue(connection.IsTelemetryStale);
        TimeSpan? telemetryAge = connection.TelemetryAge;
        Assert.IsTrue(
            telemetryAge is { } age && age > RuntimeConnection.StaleTelemetryThreshold);
        StringAssert.Contains(connection.Row("Freshness").Value, "Stale");
        Assert.AreEqual(StatusTone.Warning, connection.Row("Freshness").Tone);
    }

    [TestMethod]
    public async Task CancellationReturnsFailureAndAlwaysReleasesCommandGate()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();

        Task<RuntimeCommandOutcome> pending = connection.ExecuteAsync(
            async (runtime, token) =>
            {
                await runtime.ApplyPerformanceProfileAsync(
                    new ApplyPerformanceProfileRequest("Balanced", null, null),
                    token);
                return RuntimeCommandOutcome.Ok("Applied");
            },
            cancellation.Token);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);
        cancellation.Cancel();

        RuntimeCommandOutcome outcome = await pending;

        Assert.IsFalse(outcome.Succeeded);
        StringAssert.Contains(outcome.Message, "cancelled");
        Assert.IsFalse(connection.IsCommandInFlight);
        Assert.AreEqual(RuntimeConnectionState.Online, connection.State);
    }

    [TestMethod]
    public async Task TransportFailureMovesConnectionOfflineWithoutRetry()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        client.IsOnline = false;

        RuntimeCommandOutcome outcome = await connection.ExecuteAsync(
            async (runtime, token) =>
            {
                await runtime.ApplyFanProfileAsync(
                    new ApplyFanProfileRequest("Auto", null, null),
                    token);
                return RuntimeCommandOutcome.Ok("Applied");
            });

        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual(RuntimeConnectionState.Offline, connection.State);
        Assert.IsNotNull(connection.TransportError);
        Assert.AreEqual(1, client.FanRequests.Count);
        Assert.IsFalse(connection.CanIssueCommand);
    }

    [TestMethod]
    public async Task EventCursorOrdersFreshEventsAndResetsAfterRuntimeRestart()
    {
        var client = new ScriptedRuntimeUiClient();
        RuntimeStatusDto status = client.Status;
        client.EnqueueEventBatch(new RuntimeEventBatchDto(
            status,
            [
                RuntimeUiSampleData.Event("Five", 5, "five"),
                RuntimeUiSampleData.Event("Three", 3, "three"),
                RuntimeUiSampleData.Event("Four", 4, "four")
            ],
            3,
            5,
            true));
        client.EnqueueEventBatch(new RuntimeEventBatchDto(status, [], 1, 2, false));
        client.EnqueueEventBatch(new RuntimeEventBatchDto(
            status,
            [
                RuntimeUiSampleData.Event("Two", 2, "two"),
                RuntimeUiSampleData.Event("One", 1, "one")
            ],
            1,
            2,
            false));
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        var received = new List<(long[] Sequences, bool Gap)>();
        int resets = 0;
        connection.EventsReceived += (events, gap) =>
            received.Add((events.Select(item => item.Sequence).ToArray(), gap));
        connection.EventStreamReset += () => resets++;

        for (int tick = 0; tick < 6; tick++)
        {
            await connection.PollOnceAsync(CancellationToken.None);
        }

        CollectionAssert.AreEqual(new long[] { 0, 5, 0 }, client.RequestedEventCursors);
        Assert.AreEqual(2, received.Count);
        CollectionAssert.AreEqual(new long[] { 3, 4, 5 }, received[0].Sequences);
        Assert.IsTrue(received[0].Gap);
        CollectionAssert.AreEqual(new long[] { 1, 2 }, received[1].Sequences);
        Assert.AreEqual(1, resets);
        Assert.AreEqual(2L, connection.EventCursor);
    }

    [TestMethod]
    public async Task StoppedPollingUsesOneFastSampleAndNoRepeatedHeavyReads()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());

        for (int tick = 0; tick < 25; tick++)
        {
            await connection.PollOnceAsync(CancellationToken.None);
        }

        Assert.AreEqual(25, client.StatusRequestCount);
        Assert.AreEqual(25, client.FastTelemetryRequestCount);
        Assert.AreEqual(0, client.DiagnosticSnapshotRequestCount);
        Assert.AreEqual(1, client.DoctorRequestCount);
        Assert.AreEqual(2, client.PerformanceStateRequestCount, "The first answer has to come twice.");
        Assert.AreEqual(1, client.FanStateRequestCount);
        Assert.AreEqual(TelemetryOrigin.ProviderSample, connection.TelemetryOrigin);
        Assert.AreEqual(TimeSpan.FromMilliseconds(500), RuntimeConnection.DefaultPollInterval);
    }

    // --- Looking who has the fans --------------------------------------------------------------

    [TestMethod]
    public async Task AnOpenWindowLooksAtOnceAndThenEveryTenSeconds()
    {
        using var bench = new Bench();
        await bench.PollFor(60);
        Assert.AreEqual(0, bench.Client.LookRequestCount, "Only the icon near the clock.");
        Assert.AreEqual(2, bench.Client.PerformanceStateRequestCount);

        bench.Connection.SetWindowOnScreen(true);
        await bench.PollFor(0);
        Assert.AreEqual(1, bench.Client.LookRequestCount, "At once.");
        await bench.PollFor(9.5);
        Assert.AreEqual(1, bench.Client.LookRequestCount);
        await bench.PollFor(50.5);
        Assert.AreEqual(7, bench.Client.LookRequestCount, "At 10, 20, 30, 40, 50 and 60 seconds.");

        bench.Connection.SetWindowOnScreen(false);
        await bench.PollFor(60);
        Assert.AreEqual(7, bench.Client.LookRequestCount, "The window is closed.");
        bench.Connection.SetWindowOnScreen(true);
        await bench.PollFor(0);
        Assert.AreEqual(8, bench.Client.LookRequestCount, "It was opened again.");

        Assert.AreEqual(1, bench.Client.FanStateRequestCount);
        Assert.AreEqual(0, bench.Client.DiagnosticSnapshotRequestCount);
        bench.AssertNothingWasChanged();
    }

    [DataTestMethod]
    [DataRow("Starting")]
    [DataRow("Running")]
    [DataRow("Stopping")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task NothingIsLookedAtUnlessTheServiceIsStopped(string state)
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(20);
        Assert.IsNotNull(bench.Connection.KnownState);
        int looks = bench.Client.LookRequestCount;
        int readings = bench.Client.PerformanceStateRequestCount;

        bench.Client.Status = RuntimeUiSampleData.Status(state: state);
        await bench.PollFor(60);

        Assert.AreEqual(looks, bench.Client.LookRequestCount);
        Assert.AreEqual(readings, bench.Client.PerformanceStateRequestCount);
        Assert.IsNull(bench.Connection.KnownState);
        bench.AssertNothingWasChanged();
    }

    [TestMethod]
    public async Task AChangeFromOutsideIsKnownWithinTenSeconds()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(12);
        Assert.AreEqual("Balanced", bench.Connection.KnownState?.Mode.Zone1PerformanceMode);

        bench.Client.PerformanceState = new PerformanceStateDto(
            new RuntimeModeDto("Silent", "Auto", "Silent", "Manual"),
            "Medium",
            "Low",
            0,
            4200);
        await bench.PollFor(10);

        Assert.AreEqual(bench.Client.PerformanceState, bench.Connection.KnownState);
        Assert.AreEqual(bench.Client.PerformanceState, bench.Connection.Performance);
        Assert.AreEqual("Manual", bench.Connection.Fan?.Mode.Zone2FanMode);
        Assert.AreEqual(4200, bench.Connection.Fan?.Fan2Rpm);
        bench.AssertNothingWasChanged();
    }

    [TestMethod]
    public async Task AnAnswerThatIsTooOldCountsAsNotKnown()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(0);
        bench.Client.RejectReadsWith = "The laptop did not answer.";

        await bench.PollFor(25);
        Assert.IsNotNull(bench.Connection.KnownState);
        await bench.PollFor(0.5);
        Assert.IsNull(bench.Connection.KnownState);
        Assert.IsTrue(bench.Connection.IsOnline);

        bench.Client.RejectReadsWith = null;
        await bench.PollFor(10);
        Assert.IsNotNull(bench.Connection.KnownState);
    }

    /// <summary>Set back by an hour, the clock would otherwise keep the old answer fresh.</summary>
    [TestMethod]
    public async Task AClockThatIsSetBackDoesNotKeepAnAnswerFresh()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(1);
        Assert.IsNotNull(bench.Connection.KnownState);

        bench.Advance(-3600);
        Assert.IsNull(bench.Connection.KnownState);
        await bench.PollFor(0);
        Assert.IsNotNull(bench.Connection.KnownState);
    }

    /// <summary>
    /// A request has no deadline, and a poll that never ends tells the screens nothing. So the
    /// age is judged beside it.
    /// </summary>
    [TestMethod]
    public async Task AServiceThatNeverAnswersIsNotKnownAfterTwentyFiveSeconds()
    {
        using var bench = new Bench(windowOpen: true);
        bench.Client.Status = RuntimeUiSampleData.Status();
        bench.Connection.Start();
        await UiTestWait.UntilAsync(() => bench.Connection.KnownState is not null);
        bench.Client.StatusGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        int requests = bench.Client.StatusRequestCount;
        bool told = false;
        bench.Connection.Updated += () => told |= bench.Connection.KnownState is null;

        bench.Advance(24);
        await Task.Delay(100);
        Assert.IsFalse(told);
        Assert.IsNotNull(bench.Connection.KnownState);
        Assert.IsNotNull(bench.Connection.CpuLimits);

        bench.Advance(2);
        await UiTestWait.UntilAsync(() => told);

        Assert.IsNull(bench.Connection.KnownState);
        Assert.IsNull(bench.Connection.CpuLimits);
        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.IsTrue(bench.Connection.IsOnline, "Nothing says that the service is gone.");
        Assert.AreEqual(requests, bench.Client.StatusRequestCount, "It never answered.");
        await bench.Connection.StopAsync();
    }

    /// <summary>What was read before a command, or during it, says nothing about after it.</summary>
    [TestMethod]
    public async Task ACommandMakesTheLastLookVoid()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(1);
        bench.Client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int looks = bench.Client.LookRequestCount;
        Task<RuntimeCommandOutcome> command = bench.Connection.ExecuteAsync(
            async (runtime, token) =>
            {
                await runtime.ApplyFanProfileAsync(
                    new ApplyFanProfileRequest("Fixed", 3000, 3000),
                    token);
                return RuntimeCommandOutcome.Ok("done");
            });

        Assert.IsNull(bench.Connection.KnownState);
        await bench.PollFor(20);
        Assert.IsNull(bench.Connection.KnownState);
        Assert.AreEqual(looks, bench.Client.LookRequestCount);

        bench.Client.CommandGate.SetResult();
        Assert.IsTrue((await command).Succeeded);
        await bench.PollFor(0);
        Assert.AreEqual("Manual", bench.Connection.KnownState?.Mode.Zone1FanMode);
    }

    [TestMethod]
    public async Task ALookKeepsAChoiceNotAppliedAndAMovedSlider()
    {
        using var bench = new Bench(windowOpen: true);
        bench.Client.Status = RuntimeUiSampleData.Status(
            currentProfile: "Fan/Fixed",
            effectiveFanTargetRpm: 4000);
        var manual = new RuntimeModeDto("Custom", "Manual", "Custom", "Manual");
        bench.Client.PerformanceState = new PerformanceStateDto(manual, "Medium", "Low", 3000, 4000);
        bench.Client.FanState = new FanStateDto(manual, 3000, 4000);
        await bench.PollFor(0);
        var performance = new PerformanceViewModel(bench.Connection, CancellationToken.None);
        var fans = new FansThermalViewModel(bench.Connection, CancellationToken.None);
        performance.Refresh();
        fans.Refresh();
        Assert.AreEqual(4000, fans.Fan2Target);
        Assert.IsTrue(performance.TrySelectMode("Silent"));
        fans.Fan1Target = 3500;

        bench.Client.PerformanceState = new PerformanceStateDto(
            new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto"),
            "Low",
            "Low",
            0,
            0);
        for (int look = 0; look < 3; look++)
        {
            await bench.PollFor(10);
            performance.Refresh();
            fans.Refresh();
        }

        Assert.AreEqual("Balanced", bench.Connection.Row("Performance last read").Value);
        Assert.IsTrue(performance.HasPendingChanges);
        Assert.AreEqual("Silent", performance.SelectedMode);
        Assert.AreEqual(3500, fans.Fan1Target);
        Assert.AreEqual(4000, fans.Fan2Target);
        bench.AssertNothingWasChanged();
    }

    // --- The limits as numbers -----------------------------------------------------------------

    [TestMethod]
    public async Task WhileStoppedTheGpuLimitsNeedALookBeforeAndAfterTheReport()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(9.5);
        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.AreEqual(BalancedCpu, bench.Connection.CpuLimits);

        await bench.PollFor(0.5);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);

        await bench.PollFor(60);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
        Assert.AreEqual(2, bench.Client.DoctorRequestCount, "After connecting, and once for them.");
    }

    /// <summary>A key on the laptop changes the mode, and the driver is slow to follow.</summary>
    [TestMethod]
    public async Task AModeChangedFromOutsideNeverGetsTheLimitsOfTheOldOne()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(12);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
        bench.Connection.Updated += () =>
        {
            if (bench.Connection.KnownState?.Mode.Zone1PerformanceMode is "Silent")
            {
                Assert.AreNotEqual(BalancedGpu, bench.Connection.GpuLimits);
            }
        };

        bench.ChangeModeOutside("Silent");
        await bench.PollFor(4);
        bench.NameGpuLimits(SilentGpu);
        await bench.PollFor(6);
        Assert.AreEqual("Silent", bench.Connection.KnownState?.Mode.Zone1PerformanceMode);
        Assert.IsNull(bench.Connection.GpuLimits, "Not known until a report belongs to Silent.");

        await bench.PollFor(12);
        Assert.AreEqual(SilentGpu, bench.Connection.GpuLimits);
    }

    /// <summary>The first look is at 0 seconds, the report at 5 and the second look at 10.</summary>
    [DataTestMethod]
    [DataRow(3.0, DisplayName = "between the first look and the report")]
    [DataRow(6.0, DisplayName = "between the report and the second look")]
    public async Task AReportBetweenTwoDifferentLooksGivesNoLimits(double changeAfter)
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(changeAfter);
        bench.ChangeModeOutside("Silent");
        await bench.PollFor(10.5 - changeAfter);

        Assert.AreEqual(2, bench.Client.DoctorRequestCount, "The report was asked for.");
        Assert.AreEqual("Silent", bench.Connection.KnownState?.Mode.Zone1PerformanceMode);
        Assert.IsNull(bench.Connection.GpuLimits);
    }

    [TestMethod]
    public async Task ALookThatFailsAfterTheReportDoesNotVouchForIt()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(6);
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await bench.PollFor(6);
        bench.Client.RejectReadsWith = null;
        await bench.PollFor(9);

        Assert.IsNotNull(bench.Connection.KnownState);
        Assert.IsNull(bench.Connection.GpuLimits);
        await bench.PollFor(10);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
    }

    [TestMethod]
    public async Task AReportWithoutAWindowGivesNoLimits()
    {
        using var bench = new Bench();
        bench.Client.Doctor = RuntimeUiSampleData.Doctor(thermalOwnershipReady: false);
        await bench.PollFor(60);
        Assert.IsTrue(bench.Client.DoctorRequestCount > 5, "Asked again while not ready.");
        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.AreEqual(BalancedCpu, bench.Connection.CpuLimits);

        bench.Connection.SetWindowOnScreen(true);
        await bench.PollFor(0);
        Assert.IsNull(bench.Connection.GpuLimits);
        await bench.PollFor(10);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
    }

    [TestMethod]
    public async Task WhileDynamicRunsTheGpuLimitsAreTheOnesTheServiceUses()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(12);
        bench.Client.Status = RuntimeUiSampleData.Status(state: "Running") with
        {
            GpuLimits = SilentGpu
        };
        await bench.PollFor(0);
        Assert.AreEqual(SilentGpu, bench.Connection.GpuLimits, "Not those of the report.");

        bench.Client.Status = RuntimeUiSampleData.Status();
        await bench.PollFor(0);
        Assert.IsNull(bench.Connection.GpuLimits, "The mode may have changed meanwhile.");
        await bench.PollFor(10);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
    }

    [DataTestMethod]
    [DataRow("Starting")]
    [DataRow("Stopping")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task InEveryOtherStateTheGpuLimitsAreNotKnown(string state)
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(12);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);

        bench.Client.Status = RuntimeUiSampleData.Status(state: state) with
        {
            GpuLimits = BalancedGpu
        };
        await bench.PollFor(30);

        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.AreEqual(BalancedCpu, bench.Connection.CpuLimits);
    }

    [TestMethod]
    public async Task WithTheServiceLostNothingIsKnownAndAfterwardsItStartsAnew()
    {
        using var bench = new Bench(windowOpen: true);
        await bench.PollFor(12);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);

        bench.Client.IsOnline = false;
        await bench.PollFor(0);
        Assert.IsNull(bench.Connection.KnownState);
        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.IsNull(bench.Connection.CpuLimits);
        Assert.IsFalse(bench.Connection.StopWouldHandOver);

        bench.Client.IsOnline = true;
        await bench.PollFor(0);
        Assert.IsNotNull(bench.Connection.KnownState);
        Assert.IsNull(bench.Connection.GpuLimits);
        await bench.PollFor(10);
        Assert.AreEqual(BalancedGpu, bench.Connection.GpuLimits);
    }

    /// <summary>Its answers lack the new fields, and it refuses the request it does not know.</summary>
    [TestMethod]
    public async Task AnOldServiceGivesNoLimitsAndIsStillLookedAt()
    {
        using var bench = new Bench(windowOpen: true);
        bench.Client.RefusesLooks = true;
        bench.Client.Status = WithoutNewFields(RuntimeUiSampleData.Status());
        bench.Client.Doctor = WithoutNewFields(RuntimeUiSampleData.Doctor());
        await bench.PollFor(1);
        bench.ChangeModeOutside("Silent");
        await bench.PollFor(20);

        Assert.AreEqual("Silent", bench.Connection.KnownState?.Mode.Zone1PerformanceMode);
        Assert.IsNull(bench.Connection.CpuLimits);
        Assert.IsNull(bench.Connection.GpuLimits);
        Assert.IsFalse(bench.Connection.StopWouldHandOver);
        Assert.IsTrue(bench.Connection.IsOnline);

        bench.Client.Status = WithoutNewFields(RuntimeUiSampleData.Status(state: "Faulted"));
        await bench.PollFor(0);
        Assert.IsFalse(bench.Connection.StopWouldHandOver);
        Assert.IsTrue(bench.Connection.CanStopThermalControl, "Stop stays in reach.");
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WhatTheServiceSaysAboutANewStopIsPassedOn(bool wouldHandOver)
    {
        using var bench = new Bench();
        bench.Client.Status = RuntimeUiSampleData.Status(state: "Faulted") with
        {
            StopWouldHandOver = wouldHandOver
        };
        await bench.PollFor(0);

        Assert.AreEqual(wouldHandOver, bench.Connection.StopWouldHandOver);
    }

    [TestMethod]
    public void TheSampleReportNamesTheLimitsOfTheModeItIsOn()
    {
        RuntimeDoctorReportDto doctor = RuntimeUiSampleData.Doctor();

        Assert.AreEqual(
            "max operating 87 C, hardware slowdown 89 C, hardware shutdown 92 C",
            doctor.GpuThermalLimitDiagnostic);
        Assert.AreEqual(BalancedGpu, doctor.GpuLimits);
    }

    private static readonly HandoverLimits BalancedCpu = new(90, 95, null, 100);
    private static readonly HandoverLimits BalancedGpu = new(87, 89, 91);
    private static readonly HandoverLimits SilentGpu = new(75, 77, 79);

    /// <summary>The same answer as it comes from a service that has never heard of the fields.</summary>
    private static T WithoutNewFields<T>(T answer)
    {
        JsonObject json = JsonSerializer.SerializeToNode(answer)!.AsObject();
        json.Remove("CpuLimits");
        json.Remove("GpuLimits");
        json.Remove("StopWouldHandOver");
        return json.Deserialize<T>()!;
    }

    /// <summary>A connection with a clock of its own, polled twice a second.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench(bool windowOpen = false)
        {
            Connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                pollInterval: TimeSpan.FromMilliseconds(5),
                now: () => new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero),
                ageCheckInterval: TimeSpan.FromMilliseconds(10));
            if (windowOpen)
            {
                Connection.SetWindowOnScreen(true);
            }
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal RuntimeConnection Connection { get; }

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        /// <summary>With 0, one poll at the present moment.</summary>
        internal async Task PollFor(double seconds)
        {
            if (seconds == 0 || Connection.TickCount == 0)
            {
                await Connection.PollOnceAsync(CancellationToken.None);
            }

            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                await Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal void ChangeModeOutside(string mode) =>
            Client.PerformanceState = Client.PerformanceState with
            {
                Mode = new RuntimeModeDto(mode, "Auto", mode, "Auto")
            };

        internal void NameGpuLimits(HandoverLimits limits) =>
            Client.Doctor = Client.Doctor with { GpuLimits = limits };

        internal void AssertNothingWasChanged()
        {
            Assert.AreEqual(0, Client.PerformanceRequests.Count);
            Assert.AreEqual(0, Client.FanRequests.Count);
            Assert.AreEqual(0, Client.StartThermalRequests.Count);
            Assert.AreEqual(0, Client.StopThermalRequestCount);
        }

        public void Dispose() => Connection.Dispose();
    }

    [TestMethod]
    public async Task RunningPollingUsesStatusCacheWithoutASecondAcquisition()
    {
        ThermalTelemetrySampleDto authoritative = RuntimeUiSampleData.Telemetry(
            cpuTemperature: 72.5,
            gpuTemperature: 64.25);
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "default",
                telemetry: authoritative)
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());

        for (int tick = 0; tick < 10; tick++)
        {
            await connection.PollOnceAsync(CancellationToken.None);
        }

        Assert.AreSame(authoritative, connection.Telemetry);
        Assert.AreEqual(TelemetryOrigin.ThermalSession, connection.TelemetryOrigin);
        Assert.AreEqual(0, client.FastTelemetryRequestCount);
        Assert.AreEqual(0, client.DiagnosticSnapshotRequestCount);
    }

    [TestMethod]
    public async Task DiagnosticsRefreshExplicitlyRequestsOneHeavySnapshot()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        var diagnostics = new DiagnosticsViewModel(connection, CancellationToken.None);

        diagnostics.RefreshDiagnosticsCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !diagnostics.RefreshDiagnosticsCommand.IsRunning);

        Assert.AreEqual(2, client.DoctorRequestCount);
        Assert.AreEqual(1, client.DiagnosticSnapshotRequestCount);
        Assert.AreEqual(TelemetryOrigin.DiagnosticSnapshot, connection.TelemetryOrigin);
        Assert.AreEqual("Diagnostics refreshed from Runtime Core.", diagnostics.StatusMessage);
        Assert.IsFalse(diagnostics.StatusIsError);
    }

    [TestMethod]
    public async Task StartingPollerTwiceKeepsOneCadenceLoop()
    {
        var client = new FakeRuntimeUiClient();
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            pollInterval: TimeSpan.FromMilliseconds(5));

        connection.Start();
        Task first = connection.Completion;
        connection.Start();
        Task second = connection.Completion;
        await UiTestWait.UntilAsync(() => client.StatusRequestCount >= 3);
        await connection.StopAsync();

        Assert.AreSame(first, second);
        Assert.IsTrue(
            client.FastTelemetryRequestCount == client.StatusRequestCount ||
            client.FastTelemetryRequestCount == client.StatusRequestCount - 1);
        Assert.AreEqual(0, client.DiagnosticSnapshotRequestCount);
        Assert.IsTrue(first.IsCompleted);
    }

    [TestMethod]
    public async Task ThePanelDoesNotRepeatTheOfflineReasonForStart()
    {
        var client = new FakeRuntimeUiClient { IsOnline = false };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        using var shell = new ShellViewModel(connection, new UiSettings(), isDesignPreview: false);
        using var panel = new CompactControlViewModel(shell);

        StringAssert.StartsWith(panel.ApplyNote!, "Not connected");
        Assert.IsNull(panel.ModeBlockedReason);
        Assert.IsFalse(panel.IsDynamicOpen, "It would give the same reason once more.");
    }
}
