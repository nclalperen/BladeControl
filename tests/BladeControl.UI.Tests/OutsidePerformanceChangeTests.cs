using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// A keyboard shortcut or other software can change the performance mode while Dynamic runs, and
/// Dynamic goes on. The app must then name the mode in force, not the last one it set or read.
/// </summary>
[TestClass]
public sealed class OutsidePerformanceChangeTests
{
    private const string Reason =
        "CPU Package temperature reached 100.0 C, at or above the 100 C immediate limit.";

    [TestMethod]
    public async Task TheModeInForceIsShownWhenItChangesDuringDynamic()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        Assert.IsTrue(compact.IsBalancedSelected);

        ChangeOutside(client, "Silent", "Medium");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Silent", shell.Dashboard.PerformanceMode);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsFalse(compact.IsBalancedSelected);
        Assert.IsFalse(shell.Performance.HasPendingChanges);
    }

    [TestMethod]
    public async Task NewCustomLevelsAreShownWhenOnlyTheyChange()
    {
        FakeRuntimeUiClient client = Running();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        ChangeOutside(client, "Custom", "Medium");
        await PollTwiceAsync(shell);

        StringAssert.Contains(shell.Performance.CurrentSummary, "CPU Medium");
        Assert.AreEqual("Medium", shell.Performance.SelectedCpuLevel);
    }

    [TestMethod]
    public async Task AChoiceNotYetAppliedIsKept()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        Assert.IsTrue(shell.Performance.TrySelectMode("Custom"));

        ChangeOutside(client, "Silent", "Medium");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Custom", shell.Performance.SelectedMode);
    }

    [TestMethod]
    public async Task TheModeIsReadAgainWhenASessionIsStoppedElsewhere()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);

        client.PerformanceState = State(client, "Silent", "Medium");
        client.Status = RuntimeUiSampleData.Status(state: "Stopped");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
    }

    /// <summary>
    /// Without a session the runtime reports no event for a change made by the command line.
    /// </summary>
    [TestMethod]
    public async Task AChangeByAnotherClientIsShownWhileDynamicIsOff()
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        await client.ApplyPerformanceProfileAsync(
            new ApplyPerformanceProfileRequest("Custom", "Medium", "Low"),
            CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.AreEqual("Custom · CPU Medium · GPU Low", shell.Performance.CurrentSummary);
        Assert.AreEqual("Medium", shell.Performance.SelectedCpuLevel);
    }

    /// <summary>
    /// The change is reported once. When the read it asks for fails, nothing else would correct
    /// the old level.
    /// </summary>
    [TestMethod]
    public async Task AFailedReadAfterAChangeIsTriedAgain()
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        await client.ApplyPerformanceProfileAsync(
            new ApplyPerformanceProfileRequest("Custom", "Medium", "Low"),
            CancellationToken.None);
        client.RejectReadsWith = "The laptop could not be read.";
        await PollTwiceAsync(shell);
        Assert.AreEqual("Custom · CPU Low · GPU Low", shell.Performance.CurrentSummary);
        Assert.IsTrue(shell.HasConnectionNotice, "The old level is not shown without a word.");

        client.RejectReadsWith = null;
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.AreEqual("Custom · CPU Medium · GPU Low", shell.Performance.CurrentSummary);
        Assert.AreEqual("Medium", shell.Performance.SelectedCpuLevel);
        int reads = client.PerformanceStateRequestCount;
        await PollTwiceAsync(shell);
        Assert.AreEqual(reads, client.PerformanceStateRequestCount, "Read once, then left alone.");
    }

    /// <summary>
    /// A level can be taken and the handover of the fans then fail. The runtime refuses reads
    /// from then on and names no level, so the one from before must not stay on screen.
    /// </summary>
    [TestMethod]
    public async Task AfterAFaultTheLevelFromBeforeTheChangeIsNotShown()
    {
        FakeRuntimeUiClient client = Running();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        client.Status = RuntimeUiSampleData.Status(
            state: "Faulted",
            emergencyStatus: $"Emergency handoff to firmware Auto failed: {Reason}") with
        {
            PerformanceApplyCount = 1
        };
        client.RejectReadsWith = "Runtime host initialization failed.";
        await PollTwiceAsync(shell);

        Assert.AreEqual(Display.Unavailable, shell.Performance.CurrentSummary);
        Assert.AreEqual(Display.Unavailable, shell.Dashboard.PerformanceMode);
        Assert.IsFalse(shell.Dashboard.HasPerformanceLevels);
        Assert.IsFalse(shell.Performance.CanApply);
    }

    /// <summary>Whether Dynamic may start depends on the state that was just left.</summary>
    [TestMethod]
    public async Task StartIsOfferedAgainAfterGoingBackToAStateWithKnownLimits()
    {
        var client = new FakeRuntimeUiClient { Doctor = NotReady() };
        using ShellViewModel shell = await OpenAsync(client);
        Assert.IsFalse(shell.Connection.CanStartThermalControl);

        client.Doctor = RuntimeUiSampleData.Doctor();
        await client.ApplyPerformanceProfileAsync(
            new ApplyPerformanceProfileRequest("Balanced", null, null),
            CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.IsTrue(shell.Connection.CanStartThermalControl);
    }

    /// <summary>
    /// The driver may answer with the old limits just after a change, and a hot CPU cools down.
    /// Neither is reported, so a refusal is asked again after a while, but not on every poll.
    /// </summary>
    [TestMethod]
    public async Task ARefusalToStartIsAskedAgainLater()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var client = new FakeRuntimeUiClient { Doctor = NotReady() };
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            now: () => now);
        await connection.PollOnceAsync(CancellationToken.None);
        client.Doctor = RuntimeUiSampleData.Doctor();

        await connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(1, client.DoctorRequestCount);
        Assert.IsFalse(connection.CanStartThermalControl);

        now += RuntimeConnection.ReadinessRetryInterval;
        await connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(2, client.DoctorRequestCount);
        Assert.IsTrue(connection.CanStartThermalControl);
    }

    [DataTestMethod]
    [DataRow("Custom", true)]
    [DataRow("Balanced", false)]
    [DataRow("Silent", false)]
    public async Task TheDashboardNamesLevelsOnlyInCustom(string mode, bool shown)
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = State(client, mode, "Medium");
        using ShellViewModel shell = await OpenAsync(client);

        Assert.AreEqual(shown, shell.Dashboard.HasPerformanceLevels);
    }

    /// <summary>
    /// The runtime refuses every read after an emergency, so what the handoff read back is the
    /// only account of the laptop.
    /// </summary>
    [TestMethod]
    public async Task AfterAnEmergencyTheModeIsTheOneTheRuntimeSaysItLeft()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Silent + Auto completed: {Reason}") with
        {
            PerformanceAfterEmergency = State(client, "Silent", "Medium")
        };
        client.RejectReadsWith = "Runtime read rejected during the EmergencyHandoff transition.";
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Silent", shell.Dashboard.PerformanceMode);
        Assert.IsFalse(shell.Dashboard.HasPerformanceLevels);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsFalse(compact.IsBalancedSelected);
        Assert.AreEqual("CPU reached 100 °C.", compact.EmergencyDetail);
    }

    /// <summary>
    /// The mode stays Custom when a level with unknown limits ends the session, so comparing
    /// modes alone used to leave the old levels on screen.
    /// </summary>
    [TestMethod]
    public async Task AfterAnEmergencyInCustomTheLevelsAreTheOnesInForce()
    {
        FakeRuntimeUiClient client = Running();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Custom + Auto completed: {Reason}") with
        {
            PerformanceApplyCount = 1,
            PerformanceAfterEmergency = State(client, "Custom", "Medium")
        };
        client.RejectReadsWith = "Runtime read rejected during the EmergencyHandoff transition.";
        await PollTwiceAsync(shell);

        Assert.AreEqual("Custom · CPU Medium · GPU Low", shell.Performance.CurrentSummary);
        Assert.AreEqual("Medium", shell.Dashboard.CpuPerformanceLevel);
    }

    [TestMethod]
    public async Task AnEmergencyThatNamesNoOtherModeKeepsWhatWasRead()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        string cpuLevel = shell.Dashboard.CpuPerformanceLevel;

        client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Balanced + Auto completed: {Reason}");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Balanced", shell.Performance.CurrentSummary);
        Assert.AreEqual(cpuLevel, shell.Dashboard.CpuPerformanceLevel);
    }

    /// <summary>
    /// A change from outside that ends in a fault at once is never reported as a change, so what
    /// was read before proves nothing, whether or not the service still answers.
    /// </summary>
    [DataTestMethod]
    [DataRow("Balanced", true, true)]
    [DataRow("Silent", true, true)]
    [DataRow("Custom", true, true)]
    [DataRow("Custom", false, true)]
    [DataRow("Custom", true, false)]
    public async Task AfterAFaultNoModeOrLevelIsNamedOrTicked(
        string mode,
        bool readsRefused,
        bool afterAnEmergency)
    {
        FakeRuntimeUiClient client = Running();
        client.PerformanceState = State(client, mode, "Low");
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        Assert.AreEqual(mode, shell.Performance.SelectedMode);

        client.Status = Faulted(afterAnEmergency);
        client.RejectReadsWith = readsRefused ? "Runtime host initialization failed." : null;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        AssertNothingNamedOrTicked(shell, compact);

        await PollTwiceAsync(shell);
        AssertNothingNamedOrTicked(shell, compact);
    }

    /// <summary>The app can be opened on a service that has already faulted.</summary>
    [TestMethod]
    public async Task OpenedAfterAFaultItNamesAndTicksNothing()
    {
        var client = new FakeRuntimeUiClient
        {
            Status = Faulted(afterAnEmergency: true),
            RejectReadsWith = "Runtime host initialization failed."
        };
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        AssertNothingNamedOrTicked(shell, compact);
    }

    /// <summary>
    /// Starting or stopping Dynamic answers with the new state, before the next poll. A read
    /// that was under way when the service faulted can arrive after it.
    /// </summary>
    [TestMethod]
    public async Task AFaultReportedByACommandDropsTheModeAndALateReadDoesNotBringItBack()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        shell.Connection.AcceptCommandStatus(Faulted(afterAnEmergency: false));
        Assert.IsNull(shell.Connection.Performance);
        Assert.IsFalse(compact.IsBalancedSelected);

        await shell.Connection.RefreshProfilesNowAsync(CancellationToken.None);
        Assert.IsNull(shell.Connection.Performance);
        Assert.IsFalse(compact.IsBalancedSelected);
    }

    [TestMethod]
    public async Task AModeReadAfterTheFaultIsOverIsNamedAndTickedAgain()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        client.Status = Faulted(afterAnEmergency: false);
        client.RejectReadsWith = "Runtime host initialization failed.";
        await PollTwiceAsync(shell);
        AssertNothingNamedOrTicked(shell, compact);

        client.Status = RuntimeUiSampleData.Status(state: "Stopped");
        client.PerformanceState = State(client, "Silent", "Medium");
        client.RejectReadsWith = null;
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsTrue(shell.Performance.CanApply);
    }

    /// <summary>
    /// A new stop can complete a handover that had failed. The service stays locked and refuses
    /// reads, but its status names the state again.
    /// </summary>
    [TestMethod]
    public async Task AStopThatCompletesTheHandoverNamesAndTicksTheModeAgain()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        client.Status = Faulted(afterAnEmergency: true);
        client.RejectReadsWith = "Runtime host initialization failed.";
        await PollTwiceAsync(shell);
        AssertNothingNamedOrTicked(shell, compact);

        client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Silent + Auto completed: {Reason}") with
        {
            PerformanceAfterEmergency = State(client, "Silent", "Medium")
        };
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Silent", shell.Dashboard.PerformanceMode);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsFalse(shell.Performance.CanApply, "The lock stays.");
    }

    /// <summary>
    /// The answer to a command names the mode of its time, so it must not outlive a fault.
    /// </summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AFaultTakesAwayTheMessagesOfEarlierCommands(bool refused)
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        client.RejectCommandsWith = refused ? "The firmware did not confirm the change." : null;

        await RunAsync(shell.FansThermal.ApplyFirmwareAutoCommand);
        await RunAsync(shell.Dashboard.ApplySilentCommand);
        Assert.IsTrue(shell.Performance.TrySelectMode("Balanced"));
        await RunAsync(shell.Performance.ApplyCommand);
        StringAssert.Contains(
            compact.OperationMessage!,
            refused ? "The laptop is still on Custom · CPU Low" : "Applied");
        Assert.IsTrue(shell.Dashboard.HasStatusMessage);
        Assert.IsTrue(shell.FansThermal.HasStatusMessage);

        client.Status = Faulted(afterAnEmergency: true);
        client.RejectReadsWith = "Runtime host initialization failed.";
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.IsNull(shell.Performance.StatusMessage);
        Assert.IsNull(shell.Dashboard.StatusMessage);
        Assert.IsNull(shell.FansThermal.StatusMessage);
        Assert.IsFalse(compact.HasOperationMessage);
    }

    [TestMethod]
    public async Task TheCommandThatCausedTheFaultKeepsItsMessage()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        await RunAsync(shell.FansThermal.ApplyFirmwareAutoCommand);
        Assert.IsTrue(shell.FansThermal.HasStatusMessage);

        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsTrue(shell.Performance.TrySelectMode("Silent"));
        shell.Performance.ApplyCommand.Execute(null);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);
        client.Status = Faulted(afterAnEmergency: false);
        client.RejectReadsWith = "Runtime host initialization failed.";
        client.RejectCommandsWith = "The firmware did not confirm the change.";
        client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !shell.Performance.ApplyCommand.IsRunning);
        await PollTwiceAsync(shell);

        const string expected = "Silent was not applied. The firmware did not confirm the change.";
        Assert.AreEqual(expected, shell.Performance.StatusMessage);
        Assert.AreEqual(expected, compact.OperationMessage);
        Assert.IsTrue(compact.OperationIsError);
        Assert.IsNull(shell.FansThermal.StatusMessage, "That one is older than the fault.");
    }

    /// <summary>The service can apply a mode and fault before the app has the answer.</summary>
    [TestMethod]
    public async Task ASuccessThatArrivesAfterAFaultIsNotShown()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Dashboard.ApplySilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);

        client.Status = Faulted(afterAnEmergency: false);
        client.RejectReadsWith = "Runtime host initialization failed.";
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !shell.Dashboard.ApplySilentCommand.IsRunning);

        Assert.IsNull(shell.Dashboard.StatusMessage);
        Assert.IsFalse(compact.HasOperationMessage);
    }

    /// <summary>
    /// A screen reader has words of its own, also for what no page shows. They name the mode too.
    /// </summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AFaultTakesTheOldModeFromAScreenReaderToo(bool refreshed)
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        List<string?> given = ListenTo(compact);
        if (refreshed)
        {
            await RunAsync(shell.Performance.RefreshCommand);
        }
        else
        {
            client.RejectCommandsWith = "The firmware did not confirm the change.";
            Assert.IsTrue(shell.Performance.TrySelectMode("Balanced"));
            await RunAsync(shell.Performance.ApplyCommand);
        }

        StringAssert.Contains(given[^1]!, "Custom · CPU Low");

        client.Status = Faulted(afterAnEmergency: true);
        client.RejectReadsWith = "Runtime host initialization failed.";
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.IsNull(given[^1], "The window still holds the old words.");
        Assert.IsNull(shell.ResultAnnouncement);
    }

    [TestMethod]
    public async Task TheRefusalThatCameWithTheFaultIsStillSaidOnce()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        await RunAsync(shell.FansThermal.ApplyFirmwareAutoCommand);
        List<string?> given = ListenTo(compact);

        client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsTrue(shell.Performance.TrySelectMode("Silent"));
        shell.Performance.ApplyCommand.Execute(null);
        await UiTestWait.UntilAsync(() => client.PerformanceRequests.Count == 1);
        client.Status = Faulted(afterAnEmergency: false);
        client.RejectReadsWith = "Runtime host initialization failed.";
        client.RejectCommandsWith = "The firmware did not confirm the change.";
        client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !shell.Performance.ApplyCommand.IsRunning);
        await PollTwiceAsync(shell);

        CollectionAssert.AreEqual(
            new[] { "Silent was not applied. The firmware did not confirm the change." },
            given.Where(text => !string.IsNullOrEmpty(text)).ToArray());
        Assert.AreEqual(shell.Performance.StatusMessage, shell.ResultAnnouncement);
    }

    /// <summary>What the window is given to say, as its binding would receive it.</summary>
    private static List<string?> ListenTo(CompactControlViewModel compact)
    {
        var given = new List<string?>();
        compact.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CompactControlViewModel.ResultAnnouncement))
            {
                given.Add(compact.ResultAnnouncement);
            }
        };
        return given;
    }

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    private static void AssertNothingNamedOrTicked(
        ShellViewModel shell,
        CompactControlViewModel compact)
    {
        Assert.AreEqual(Display.Unavailable, shell.Performance.CurrentSummary);
        Assert.AreEqual(Display.Unavailable, shell.Performance.PendingSummary);
        Assert.AreEqual(Display.Unavailable, shell.Dashboard.PerformanceMode);
        Assert.AreEqual(Display.Unavailable, shell.Dashboard.CpuPerformanceLevel);
        Assert.AreEqual(Display.Unavailable, shell.Dashboard.GpuPerformanceLevel);
        Assert.AreEqual("Custom", shell.Dashboard.CustomButtonLabel);
        Assert.IsFalse(shell.Dashboard.HasPerformanceLevels);
        Assert.IsFalse(shell.Performance.CanApply);
        Assert.IsFalse(
            compact.IsBalancedSelected || compact.IsSilentSelected || compact.IsCustomSelected);
        Assert.IsFalse(shell.Performance.Modes
            .Concat(shell.Performance.CpuLevels)
            .Concat(shell.Performance.GpuLevels)
            .Any(option => option.IsSelected ||
                option.Value == shell.Performance.SelectedMode ||
                option.Value == shell.Performance.SelectedCpuLevel ||
                option.Value == shell.Performance.SelectedGpuLevel));
    }

    private static RuntimeStatusDto Faulted(bool afterAnEmergency) => RuntimeUiSampleData.Status(
        state: "Faulted",
        emergencyStatus: afterAnEmergency
            ? $"Emergency handoff to firmware Auto failed: {Reason}"
            : null,
        lastFailureReason: Reason);

    private static RuntimeDoctorReportDto NotReady() => RuntimeUiSampleData.Doctor(
        thermalOwnershipReady: false,
        reasons: ["GPU thermal limits could not be established."],
        gpuThermalLimitsKnown: false);

    private static FakeRuntimeUiClient Running() => new()
    {
        Status = RuntimeUiSampleData.Status(
            state: "Running",
            sessionId: Guid.NewGuid(),
            currentProfile: "Thermal/default",
            effectiveFanTargetRpm: 3400)
    };

    private static PerformanceStateDto State(FakeRuntimeUiClient client, string mode, string cpu) =>
        client.PerformanceState with
        {
            Mode = new RuntimeModeDto(mode, "Manual", mode, "Manual"),
            CpuLevel = cpu
        };

    private static void ChangeOutside(FakeRuntimeUiClient client, string mode, string cpu)
    {
        client.PerformanceState = State(client, mode, cpu);
        client.Append("RecoveryResult", $"Performance state changed. The session continues in {mode}.");
    }

    private static async Task<ShellViewModel> OpenAsync(FakeRuntimeUiClient client)
    {
        var shell = new ShellViewModel(
            new RuntimeConnection(client, new ImmediateUiDispatcher()),
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
        await PollTwiceAsync(shell);
        return shell;
    }

    // Events are read on every second poll.
    private static async Task PollTwiceAsync(ShellViewModel shell)
    {
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
    }
}
