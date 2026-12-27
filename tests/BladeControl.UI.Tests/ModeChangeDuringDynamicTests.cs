using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The mode and the Custom levels can be changed while Dynamic runs, in both windows. The service
/// keeps Dynamic running, unless the laptop does not qualify in the new mode: then it takes the
/// change and ends Dynamic.
/// </summary>
[TestClass]
public sealed class ModeChangeDuringDynamicTests
{
    private const string Refusal = "The firmware did not confirm the change.";

    private const string NotQualified =
        "Performance mode changed from Balanced to Silent, and the new state does not qualify for " +
        "thermal ownership: CPU Package temperature reached 91.0 C.";

    private const string Confirmed =
        "GPU thermal limits confirmed for Balanced: max operating 87 C, hardware slowdown 89 C, " +
        "hardware shutdown 92 C.";

    /// <summary>Where Dynamic acts on the GPU in Silent and in Custom.</summary>
    private static readonly HandoverLimits Lower = new(75, 77, 79);

    [DataTestMethod]
    [DataRow("Silent", false)]
    [DataRow("Silent", true)]
    [DataRow("Balanced", false)]
    [DataRow("Balanced", true)]
    public async Task BalancedAndSilentReachTheServiceWhileDynamicRuns(string mode, bool fullWindow)
    {
        using Bench bench = await Bench.OpenAsync(mode == "Silent" ? "Balanced" : "Silent");
        CompactControlViewModel panel = fullWindow ? bench.Full : bench.Small;
        RelayCommand select = mode == "Silent"
            ? panel.SelectSilentCommand
            : panel.SelectBalancedCommand;

        Assert.IsTrue(select.CanExecute(null));
        Assert.IsNull(panel.ApplyNote);
        Assert.IsNull(panel.ModeBlockedReason);
        select.Execute(null);
        await bench.AppliedAsync();

        Assert.AreEqual(1, bench.Client.PerformanceRequests.Count);
        Assert.AreEqual(mode, bench.Client.PerformanceRequests[0].Mode);
        bench.AssertDynamicRunsIn(mode);
        Assert.AreEqual($"{mode} was applied.", panel.OperationBrief);
        Assert.IsFalse(panel.OperationIsError);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CustomAndItsLevelsReachTheServiceWhileDynamicRuns(bool fullWindow)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        CompactControlViewModel panel = fullWindow ? bench.Full : bench.Small;

        Assert.IsTrue(panel.SelectCustomCommand.CanExecute(null));
        panel.SelectCustomCommand.Execute(null);
        panel.Performance.SelectedCpuLevel = "High";
        panel.Performance.SelectedGpuLevel = "Medium";
        await bench.PollFor(2);

        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count, "Not without Apply.");
        Assert.AreEqual(PanelPart.Levels, panel.OpenPart);
        Assert.AreEqual(ChoiceMark.Chosen, panel.CustomMark);
        Assert.AreEqual(ChoiceMark.InUse, panel.BalancedMark);
        Assert.IsNull(panel.ApplyNote);
        Assert.IsTrue(panel.ApplyCustomCommand.CanExecute(null));
        panel.ApplyCustomCommand.Execute(null);
        await bench.AppliedAsync();

        ApplyPerformanceProfileRequest sent = bench.Client.PerformanceRequests.Single();
        Assert.AreEqual(new ApplyPerformanceProfileRequest("Custom", "High", "Medium"), sent);
        bench.AssertDynamicRunsIn("Custom");
        Assert.AreEqual(ChoiceMark.InUse, panel.CpuLevels.Single(level => level.Value == "High").Mark);
    }

    /// <summary>Only the lock that Dynamic itself was is gone.</summary>
    [DataTestMethod]
    [DataRow("emergency", "Locked after an emergency")]
    [DataRow("fault", "Locked by a fault")]
    [DataRow("fault after an emergency", "Locked after an emergency")]
    [DataRow("service lost", "Not connected")]
    [DataRow("no answer", "does not answer")]
    [DataRow("unknown state", "unknown state")]
    [DataRow("starting", "Dynamic is starting")]
    [DataRow("stopping", "Dynamic is stopping")]
    [DataRow("change under way", "Another change")]
    public async Task EveryOtherLockHolds(string trouble, string reason)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.CauseAsync(trouble);

        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            foreach (RelayCommand select in new[]
            {
                panel.SelectBalancedCommand, panel.SelectSilentCommand, panel.SelectCustomCommand
            })
            {
                Assert.IsFalse(select.CanExecute(null));
                select.Execute(null);
            }

            Assert.IsFalse(panel.ApplyCustomCommand.CanExecute(null));
            panel.ApplyCustomCommand.Execute(null);
            StringAssert.Contains(panel.ApplyNote, reason);
        }

        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count);
    }

    /// <summary>The service still refuses these while Dynamic has the fans.</summary>
    [TestMethod]
    public async Task TheFansStillNeedDynamicStopped()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            Assert.IsFalse(panel.SelectFirmwareCommand.CanExecute(null));
            panel.SelectFixedCommand.Execute(null);
            Assert.IsFalse(panel.ApplyFixedCommand.CanExecute(null));
            panel.ApplyFixedCommand.Execute(null);
            Assert.AreEqual("Stop Dynamic before changing the fans.", panel.ApplyNote);
            Assert.IsNull(panel.ModeBlockedReason);
        }

        Assert.AreEqual(0, bench.Client.FanRequests.Count);
    }

    /// <summary>
    /// The service uses the lower limits before it answers, so the old ones must not stand beside
    /// the new mode for even a moment. While the change is under way nobody can say.
    /// </summary>
    [TestMethod]
    public async Task TheMarkOfTheOldModeIsGoneBeforeTheNewModeIsNamed()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        AssertGpu(bench, "takes over at 89", 89, 87);
        var wrong = new List<string>();
        bench.Shell.Connection.PropertyChanged += (_, args) =>
        {
            if (bench.Client.Status.GpuLimits == Lower && bench.Small.GpuLine?.Mark == 89)
            {
                wrong.Add($"{args.PropertyName}, Silent {bench.Small.SilentMark}");
            }
        };

        TaskCompletionSource gate = bench.Hold();
        bench.Small.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);
        AssertUnderWay();
        await bench.PollFor(1);
        AssertUnderWay();

        bench.Client.Status = bench.Client.Status with { GpuLimits = Lower };
        bench.Release(gate);
        await bench.AppliedAsync();

        Assert.AreEqual(string.Empty, string.Join("; ", wrong));
        bench.AssertDynamicRunsIn("Silent");
        AssertGpu(bench, "takes over at 77", 77, 75);
        Assert.IsTrue(bench.Small.ShowsTakeoverSentence);

        void AssertUnderWay()
        {
            AssertGpu(bench, "GPU: not known", null, null);
            Assert.AreEqual("takes over at 95", bench.Small.CpuLine?.Words, "The same in every mode.");
            Assert.AreEqual(ChoiceMark.NotInUse, bench.Small.BalancedMark);
            Assert.AreEqual(ChoiceMark.Chosen, bench.Small.SilentMark);
            Assert.AreEqual("Changing…", bench.Shell.Performance.Note);
            Assert.AreEqual(ChoiceMark.InUse, bench.Small.DynamicMark);
        }
    }

    /// <summary>The service goes on with the stricter limits until a second reading agrees.</summary>
    [TestMethod]
    public async Task HigherLimitsAreShownOnlyOnceTheServiceUsesThem()
    {
        using Bench bench = await Bench.OpenAsync("Silent", Lower);
        AssertGpu(bench, "takes over at 77", 77, 75);

        bench.Full.SelectBalancedCommand.Execute(null);
        await bench.AppliedAsync();
        await bench.PollFor(4);
        bench.AssertDynamicRunsIn("Balanced");
        AssertGpu(bench, "takes over at 77", 77, 75);

        bench.Client.Append("RecoveryResult", "GPU thermal limits confirmed for Balanced.");
        bench.Client.Status = bench.Client.Status with { GpuLimits = RuntimeUiSampleData.GpuLimits };
        await bench.PollFor(1);
        bench.AssertDynamicRunsIn("Balanced");
        AssertGpu(bench, "takes over at 89", 89, 87);
    }

    /// <summary>
    /// The service writes this line some seconds after a start or a change of the mode. Nothing has
    /// changed then, so the laptop is not read and the mark does not go blank.
    /// </summary>
    [TestMethod]
    public async Task ConfirmedLimitsAreNoChange()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.PollFor(3);
        int readings = bench.Client.PerformanceStateRequestCount;
        var blank = new List<string>();
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            panel.PropertyChanged += (_, args) =>
            {
                if (panel.BalancedMark != ChoiceMark.InUse)
                {
                    blank.Add($"{args.PropertyName}");
                }
            };
        }

        bench.Client.Append("RecoveryResult", Confirmed);
        await bench.PollFor(3);

        Assert.AreEqual(readings, bench.Client.PerformanceStateRequestCount);
        Assert.AreEqual(string.Empty, string.Join("; ", blank));
        bench.AssertDynamicRunsIn("Balanced");
    }

    /// <summary>Every other line still counts, known to the app or not, also beside that one.</summary>
    [DataTestMethod]
    [DataRow("Performance mode changed from Balanced to Silent. The session continues.")]
    [DataRow("GPU thermal limits could not be established (attempt 1 of 3). The session continues.")]
    [DataRow("GPU thermal limits were being confirmed. The session continues.")]
    [DataRow("The driver names other GPU thermal limits in Custom. The session continues.")]
    [DataRow("Something that no app has heard of yet.")]
    [DataRow("After a while: GPU thermal limits confirmed for Silent.")]
    public async Task EveryOtherLineIsStillAChange(string line)
    {
        foreach (string[] lines in new[]
        {
            new[] { line }, new[] { Confirmed, line }, new[] { line, Confirmed }
        })
        {
            using Bench bench = await Bench.OpenAsync("Balanced");
            await bench.PollFor(3);
            int readings = bench.Client.PerformanceStateRequestCount;
            bench.Client.PerformanceState = Bench.State("Silent");
            foreach (string message in lines)
            {
                bench.Client.Append("RecoveryResult", message);
            }

            await bench.PollFor(3);
            bench.AssertDynamicRunsIn("Silent");
            Assert.AreEqual(readings + 2, bench.Client.PerformanceStateRequestCount, "Two equal answers.");
        }
    }

    [DataTestMethod]
    [DataRow("Silent")]
    [DataRow("Custom")]
    public async Task ARefusedChangeIsAnErrorAndLeavesTheModeInUse(string mode)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        bench.Client.RejectCommandsWith = Refusal;
        if (mode == "Custom")
        {
            bench.Small.SelectCustomCommand.Execute(null);
            bench.Small.ApplyCustomCommand.Execute(null);
        }
        else
        {
            bench.Small.SelectSilentCommand.Execute(null);
        }

        await bench.AppliedAsync();
        await bench.PollFor(10);

        Assert.AreEqual(1, bench.Client.PerformanceRequests.Count);
        bench.AssertError(
            $"{mode} was not applied. Still on Balanced.",
            $"{mode} was not applied. The laptop is still on Balanced. {Refusal}");
        bench.AssertDynamicRunsIn("Balanced");
        AssertGpu(bench, "takes over at 89", 89, 87);
    }

    /// <summary>The laptop took it all the same, and the service found out.</summary>
    [TestMethod]
    public async Task AChangeThatReportsAnErrorButHappenedNamesTheNewMode()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        TaskCompletionSource gate = bench.Hold();
        bench.Client.RejectCommandsWith = Refusal;
        bench.Small.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);
        bench.Client.PerformanceState = Bench.State("Silent");
        bench.Client.Status = bench.Client.Status with { GpuLimits = Lower };
        bench.Release(gate);
        await bench.AppliedAsync();

        bench.AssertError(
            "Silent is on, but the change reported an error.",
            $"Silent is on, but the change reported an error. {Refusal}");
        bench.AssertDynamicRunsIn("Silent");
        AssertGpu(bench, "takes over at 77", 77, 75);
    }

    /// <summary>Applied, but on a warm laptop Dynamic can end with it. That is no success.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", true, "Silent was applied, but Dynamic ended.")]
    [DataRow("EmergencyHandoff", false, "Dynamic ended after the change.")]
    [DataRow("Faulted", false, "Dynamic ended after the change.")]
    public async Task AChangeThatEndsDynamicIsAnError(string state, bool namesTheMode, string brief)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        TaskCompletionSource gate = bench.Hold();
        bench.Small.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);
        string reason = bench.End(state, namesTheMode ? "Silent" : null);
        bench.Release(gate);
        await bench.AppliedAsync();
        await bench.PollFor(10);

        bench.AssertError(brief, $"{brief} {reason}");
        Assert.AreEqual(
            state == "Faulted" ? "Fault" : "Emergency",
            bench.Shell.FirstLine.Sign);
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual(namesTheMode ? ChoiceMark.InUse : ChoiceMark.NotInUse, panel.SilentMark);
            Assert.AreEqual(ChoiceMark.NotInUse, panel.BalancedMark);
            Assert.AreEqual(ChoiceMark.NotInUse, panel.DynamicMark);
            Assert.AreEqual("GPU: not known", panel.GpuLine?.Words);
            Assert.IsFalse(panel.SelectSilentCommand.CanExecute(null));
        }
    }

    /// <summary>
    /// The new mode has lower limits, so on a warm laptop Dynamic can also end a second later.
    /// The message of the change still stands then, and is no success any more.
    /// </summary>
    [DataTestMethod]
    [DataRow("Silent", "EmergencyHandoff", true, "Silent was applied, but Dynamic ended.")]
    [DataRow("Custom", "EmergencyHandoff", true, "Custom was applied, but Dynamic ended.")]
    [DataRow("Silent", "EmergencyHandoff", false, "Dynamic ended after the change.")]
    [DataRow("Silent", "Faulted", false, "Dynamic ended after the change.")]
    public async Task AnEndShortlyAfterTheChangeTurnsItsSuccessIntoTheError(
        string mode,
        string state,
        bool namesTheMode,
        string brief)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.ChangeToAsync(mode);
        await bench.PollFor(1);
        Assert.AreEqual($"{mode} was applied.", bench.Small.OperationBrief);
        Assert.IsFalse(bench.Small.OperationIsError);

        string reason = bench.End(state, namesTheMode ? mode : null);
        await bench.PollFor(0.5);
        bench.AssertError(brief, $"{brief} {reason}");

        await bench.PollFor(60);
        bench.AssertError(brief, $"{brief} {reason}");
    }

    /// <summary>After a fault nobody knows the mode, so the message must not go on naming it.</summary>
    [TestMethod]
    public async Task AFaultAfterTheEmergencyTakesTheModeOutOfTheError()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.ChangeToAsync("Silent");
        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(1);
        Assert.AreEqual("Silent was applied, but Dynamic ended.", bench.Small.OperationBrief);

        string reason = bench.End("Faulted", null);
        await bench.PollFor(1);
        bench.AssertError(
            "Dynamic ended after the change.",
            $"Dynamic ended after the change. {reason}");
    }

    /// <summary>Its message is long gone, and the emergency has a line of its own.</summary>
    [TestMethod]
    public async Task AnEndLongAfterTheChangeIsNotPutDownToIt()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.ChangeToAsync("Silent");
        await bench.PollFor(9);
        Assert.IsFalse(bench.Small.HasOperationMessage);
        await bench.PollFor(16);

        bench.End("EmergencyHandoff", "Silent");
        await bench.PollFor(2);
        Assert.IsFalse(bench.Small.HasOperationMessage);
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
    }

    /// <summary>A Stop that fails has a message of its own, which the older change must not hide.</summary>
    [TestMethod]
    public async Task AStopThatFailsIsNotPutDownToTheChange()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.ChangeToAsync("Silent");
        TaskCompletionSource gate = bench.Hold();
        bench.Client.RejectCommandsWith = Refusal;
        bench.Small.StopDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.StopThermalRequestCount == 1);
        bench.End("Faulted", null);
        bench.Release(gate);
        await UiTestWait.UntilAsync(() => !bench.Small.StopDynamicCommand.IsRunning);
        await bench.PollFor(1);

        Assert.IsTrue(bench.Small.OperationIsError);
        StringAssert.Contains(bench.Small.OperationMessage, Refusal);
        Assert.IsFalse(bench.Shell.Performance.HasStatusMessage);
    }

    /// <summary>Dynamic was not running at the change, so it did not end with it.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task NoOtherSuccessStandsBesideAnEmergencyOrAFault(string state)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        bench.Client.Status = RuntimeUiSampleData.Status();
        await bench.PollFor(1);
        await bench.ChangeToAsync("Silent");
        Assert.AreEqual("Silent was applied.", bench.Small.OperationBrief);

        bench.End(state, state == "Faulted" ? null : "Silent");
        await bench.PollFor(0.5);
        Assert.IsFalse(bench.Small.HasOperationMessage);
        Assert.IsFalse(bench.Full.HasOperationMessage);
    }

    [TestMethod]
    public async Task ARefusalThatEndsDynamicNamesTheModeTheLaptopIsOn()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        TaskCompletionSource gate = bench.Hold();
        bench.Client.RejectCommandsWith = Refusal;
        bench.Small.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);
        bench.End("EmergencyHandoff", "Balanced");
        bench.Release(gate);
        await bench.AppliedAsync();

        Assert.IsTrue(bench.Small.OperationIsError);
        Assert.AreEqual($"Silent was not applied. {Refusal}", bench.Small.OperationMessage);
        Assert.AreEqual("Emergency", bench.Shell.FirstLine.Sign);
        Assert.AreEqual(ChoiceMark.InUse, bench.Small.BalancedMark);
        Assert.AreEqual(ChoiceMark.NotInUse, bench.Small.SilentMark);
    }

    /// <summary>The change was made, but the laptop cannot be read. The old mode proves nothing.</summary>
    [TestMethod]
    public async Task AModeThatCannotBeReadAfterTheChangeIsNotKnown()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        TaskCompletionSource gate = bench.Hold();
        bench.Small.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        bench.Release(gate);
        await bench.AppliedAsync();

        Assert.AreEqual(ChoiceMark.NotInUse, bench.Small.BalancedMark);
        Assert.AreNotEqual(ChoiceMark.InUse, bench.Small.SilentMark);
        Assert.AreEqual(ChoiceMark.InUse, bench.Small.DynamicMark);

        bench.Client.RejectReadsWith = null;
        await bench.PollFor(1);
        bench.AssertDynamicRunsIn("Silent");
    }

    private static void AssertGpu(Bench bench, string words, double? mark, double? fullFans)
    {
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual(words, panel.GpuLine?.Words);
            Assert.AreEqual(mark, panel.GpuLine?.Mark);
            Assert.AreEqual(fullFans, panel.GpuLine?.FullFans);
        }
    }

    /// <summary>Both windows on a service that runs Dynamic, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        private Bench(string mode, HandoverLimits? limits)
        {
            Client.PerformanceState = State(mode);
            Client.FanState = new FanStateDto(Client.PerformanceState.Mode, 3400, 3400);
            Client.Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "Thermal/default",
                effectiveFanTargetRpm: 3400);
            if (limits is not null)
            {
                Client.Status = Client.Status with { GpuLimits = limits };
            }

            Shell = new ShellViewModel(
                new RuntimeConnection(
                    Client,
                    new ImmediateUiDispatcher(),
                    now: () => new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero)),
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

        internal static async Task<Bench> OpenAsync(string mode, HandoverLimits? limits = null)
        {
            var bench = new Bench(mode, limits);
            bench.Shell.Connection.SetWindowOnScreen(true);
            await bench.PollFor(1);
            bench.AssertDynamicRunsIn(mode);
            return bench;
        }

        internal static PerformanceStateDto State(string mode) => new(
            new RuntimeModeDto(mode, "Manual", mode, "Manual"),
            "Medium",
            "Low",
            3400,
            3400);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(
                    timestamp: new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero));
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal Task AppliedAsync() =>
            UiTestWait.UntilAsync(() => !Shell.Performance.ApplyCommand.IsRunning);

        internal async Task ChangeToAsync(string mode)
        {
            Assert.IsTrue(Shell.Performance.TrySelectMode(mode));
            Shell.Performance.ApplyCommand.Execute(null);
            await AppliedAsync();
            Assert.IsFalse(Small.OperationIsError);
        }

        /// <summary>The next command waits until it is released.</summary>
        internal TaskCompletionSource Hold() => Client.CommandGate =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Release(TaskCompletionSource gate)
        {
            Client.CommandGate = null;
            gate.SetResult();
        }

        /// <summary>The service gives the fans back and locks, and refuses every reading.</summary>
        /// <returns>Its reason.</returns>
        internal string End(string state, string? leftOn)
        {
            string reason = state == "Faulted"
                ? $"Emergency handoff to firmware Auto failed: {NotQualified}"
                : $"Emergency handoff to {leftOn ?? "Silent"} + Auto completed: {NotQualified}";
            Client.Status = RuntimeUiSampleData.Status(state: state, emergencyStatus: reason) with
            {
                PerformanceAfterEmergency = leftOn is null ? null : State(leftOn)
            };
            Client.RejectReadsWith = "Runtime read rejected.";
            return reason;
        }

        internal async Task CauseAsync(string trouble)
        {
            switch (trouble)
            {
                case "emergency":
                    End("EmergencyHandoff", "Balanced");
                    break;
                case "fault after an emergency":
                    End("Faulted", null);
                    break;
                case "fault":
                    Client.Status = RuntimeUiSampleData.Status(
                        state: "Faulted",
                        lastFailureReason: "The watchdog could not confirm Auto.");
                    Client.RejectReadsWith = "Runtime read rejected.";
                    break;
                case "service lost":
                    Client.IsOnline = false;
                    break;
                case "no answer":
                    // It accepts the request and never answers, so the app only has the clock.
                    Advance(26);
                    Shell.Performance.Refresh();
                    Small.Refresh();
                    Full.Refresh();
                    return;
                case "unknown state":
                    Client.Status = Client.Status with { State = "Odd" };
                    break;
                case "starting":
                    Client.Status = Client.Status with { State = "Starting" };
                    break;
                case "stopping":
                    Client.Status = Client.Status with { State = "Stopping" };
                    break;
                case "change under way":
                    Hold();
                    Small.StopDynamicCommand.Execute(null);
                    await UiTestWait.UntilAsync(() => Client.StopThermalRequestCount == 1);
                    return;
                default:
                    Assert.Fail(trouble);
                    break;
            }

            await PollFor(1);
        }

        internal void AssertDynamicRunsIn(string mode)
        {
            Assert.AreEqual("Dynamic controls the fans.", Shell.FirstLine.Title);
            foreach (CompactControlViewModel panel in new[] { Small, Full })
            {
                Assert.AreEqual(ChoiceMark.InUse, panel.DynamicMark);
                Assert.AreEqual(MarkFor("Balanced"), panel.BalancedMark);
                Assert.AreEqual(MarkFor("Silent"), panel.SilentMark);
                Assert.AreEqual(MarkFor("Custom"), panel.CustomMark);
            }

            Assert.IsNull(Shell.Performance.Note);

            ChoiceMark MarkFor(string name) =>
                name == mode ? ChoiceMark.InUse : ChoiceMark.NotInUse;
        }

        internal void AssertError(string brief, string whole)
        {
            foreach (CompactControlViewModel panel in new[] { Small, Full })
            {
                Assert.AreEqual(brief, panel.OperationBrief);
                Assert.AreEqual(whole, panel.OperationMessage);
                Assert.IsTrue(panel.OperationIsError);
                Assert.AreEqual(StatusTone.Danger, panel.OperationTone);
            }

            Assert.AreEqual(whole, Shell.ResultAnnouncement);
        }

        public void Dispose()
        {
            // A test that fails while a command is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            _ = SpinWait.SpinUntil(
                () => !Shell.Performance.ApplyCommand.IsRunning &&
                    !Shell.FansThermal.StopDynamicCommand.IsRunning,
                TimeSpan.FromSeconds(3));
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }

        private void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }
}
