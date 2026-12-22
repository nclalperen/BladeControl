using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// A message that only says something worked ends eight seconds after it appeared. Everything the
/// reader still has to know stays.
/// </summary>
[TestClass]
public sealed class SuccessMessageTests
{
    private const string Refusal = "The firmware did not confirm the change.";

    [DataTestMethod]
    [DataRow("Firmware", "Firmware was applied.")]
    [DataRow("Fixed", "Fixed was applied.")]
    [DataRow("Start", "Dynamic was started.")]
    [DataRow("Stop", "Dynamic was stopped.")]
    [DataRow("Silent", "Silent was applied.")]
    public async Task ASuccessEndsEightSecondsAfterItAppeared(string change, string words)
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        if (change == "Stop")
        {
            await bench.DoAsync("Start");
            await bench.PollFor(1);
        }

        await bench.DoAsync(change);
        PageViewModel page = change == "Silent" ? bench.Shell.Performance : bench.Shell.FansThermal;
        Assert.AreEqual(words, bench.Panel.OperationBrief);

        await bench.PollFor(7.5);
        Assert.AreEqual(words, bench.Panel.OperationBrief);
        Assert.IsTrue(page.HasStatusMessage);

        await bench.PollFor(0.5);
        AssertEnded(bench, page);
    }

    [TestMethod]
    public async Task ASuccessOnDiagnosticsEndsToo()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        DiagnosticsViewModel page = bench.Shell.Diagnostics;

        page.CopyDiagnosticsCommand.Execute(null);
        await bench.PollFor(7.5);
        Assert.AreEqual("Diagnostics copied to the clipboard.", page.StatusMessage);
        await bench.PollFor(0.5);
        Assert.IsFalse(page.HasStatusMessage);

        await RunAsync(page.RefreshDiagnosticsCommand);
        await bench.PollFor(7.5);
        Assert.AreEqual("Diagnostics refreshed from Runtime Core.", page.StatusMessage);
        await bench.PollFor(0.5);
        Assert.IsFalse(page.HasStatusMessage);
    }

    /// <summary>A poll that gets no answer does not end, and nothing else would tell the time.</summary>
    [TestMethod]
    public async Task ASuccessEndsAlsoWhileTheServiceGivesNoAnswer()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        await bench.DoAsync("Fixed");

        bench.Client.StatusGate = Gate();
        bench.Shell.Connection.Start();
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        Assert.IsTrue(bench.Panel.HasOperationMessage);
        bench.Advance(8);
        await UiTestWait.UntilAsync(() => !bench.Panel.HasOperationMessage);
        AssertEnded(bench, bench.Shell.FansThermal);
    }

    /// <summary>From the same page and from another one. The panel shows only the newest.</summary>
    [DataTestMethod]
    [DataRow("Firmware")]
    [DataRow("Silent")]
    public async Task AnOlderSuccessDoesNotEndANewerOne(string newer)
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        await bench.DoAsync("Fixed");
        await bench.PollFor(5);
        await bench.DoAsync(newer);
        string words = $"{newer} was applied.";
        string? spoken = bench.Shell.ResultAnnouncement;
        Assert.IsNotNull(spoken);

        await bench.PollFor(7.5);
        Assert.AreEqual(words, bench.Panel.OperationBrief);
        Assert.AreEqual(spoken, bench.Shell.ResultAnnouncement);
        await bench.PollFor(0.5);
        Assert.IsFalse(bench.Panel.HasOperationMessage);
    }

    [TestMethod]
    public async Task TheSameSuccessAgainStartsAnew()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        DiagnosticsViewModel page = bench.Shell.Diagnostics;
        page.CopyDiagnosticsCommand.Execute(null);
        await bench.PollFor(5);
        page.CopyDiagnosticsCommand.Execute(null);

        await bench.PollFor(7.5);
        Assert.IsTrue(page.HasStatusMessage);
        await bench.PollFor(0.5);
        Assert.IsFalse(page.HasStatusMessage);
    }

    [DataTestMethod]
    [DataRow("Firmware")]
    [DataRow("Fixed")]
    [DataRow("Start")]
    [DataRow("Stop")]
    [DataRow("Silent")]
    public async Task ARefusalNeverEndsByItself(string change)
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        if (change == "Stop")
        {
            await bench.DoAsync("Start");
        }
        else
        {
            // An older success is not a reason for the refusal to go with it.
            await bench.DoAsync("Firmware");
        }

        await bench.PollFor(5);
        bench.Client.RejectCommandsWith = Refusal;
        await bench.DoAsync(change);
        string? brief = bench.Panel.OperationBrief;
        string? whole = bench.Panel.OperationMessage;
        StringAssert.EndsWith(whole!, Refusal);

        await bench.PollFor(60);
        Assert.AreEqual(brief, bench.Panel.OperationBrief);
        Assert.AreEqual(whole, bench.Panel.OperationMessage);
        Assert.IsTrue(bench.Panel.OperationIsError);
        if (change == "Stop")
        {
            Assert.AreEqual(whole, bench.Shell.StopFailure, "Also on every other page.");
        }
    }

    /// <summary>
    /// A refusal is written a second time once the laptop's state has been read again. What clears
    /// the page in between does not make a success of it.
    /// </summary>
    [DataTestMethod]
    [DataRow("Silent", "Restore", "Silent was not applied. Still on Balanced.")]
    [DataRow("Silent", "Refresh", "Silent was not applied. Still on Balanced.")]
    [DataRow("Silent but on", "Refresh", "Silent is on, but the change reported an error.")]
    [DataRow("Fixed", "Firmware", "Fixed was not applied. The laptop controls the fans.")]
    public async Task ARefusalStaysAnErrorWhateverClearsThePageMeanwhile(
        string change,
        string meanwhile,
        string words)
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        PerformanceViewModel performance = bench.Shell.Performance;
        AsyncRelayCommand refused = performance.ApplyCommand;
        if (change == "Fixed")
        {
            refused = bench.Panel.ApplyFixedCommand;
            bench.Panel.SelectFixedCommand.Execute(null);
        }
        else
        {
            Assert.IsTrue(performance.TrySelectMode("Silent"));
        }

        if (change == "Silent but on")
        {
            PerformanceStateDto state = bench.Client.PerformanceState;
            bench.Client.PerformanceState = state with
            {
                Mode = state.Mode with { Zone1PerformanceMode = "Silent", Zone2PerformanceMode = "Silent" }
            };
        }

        TaskCompletionSource gate = Gate();
        bench.Client.StatusGate = gate;
        bench.Client.RejectCommandsWith = Refusal;
        refused.Execute(null);
        AsyncRelayCommand firmware = bench.Shell.FansThermal.ApplyFirmwareAutoCommand;
        try
        {
            await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
            Assert.IsTrue(bench.Panel.OperationIsError);
            bench.Client.RejectCommandsWith = null;
            switch (meanwhile)
            {
                case "Restore":
                    performance.RestoreCommand.Execute(null);
                    break;
                case "Refresh":
                    await RunAsync(performance.RefreshCommand);
                    break;
                default:
                    firmware.Execute(null);
                    await UiTestWait.UntilAsync(
                        () => bench.Panel.OperationBrief == "Firmware was applied.");
                    break;
            }

            Assert.IsFalse(bench.Panel.OperationIsError, "Cleared while the refusal is not over.");
        }
        finally
        {
            // A command still held when the bench goes would take the whole test run with it.
            bench.Client.StatusGate = null;
            gate.SetResult();
            await UiTestWait.UntilAsync(() => !refused.IsRunning && !firmware.IsRunning);
        }

        Assert.AreEqual(words, bench.Panel.OperationBrief);
        Assert.IsTrue(bench.Panel.OperationIsError);

        await bench.PollFor(60);
        Assert.AreEqual(words, bench.Panel.OperationBrief);
        Assert.IsTrue(bench.Panel.OperationIsError);
    }

    [TestMethod]
    public async Task AChangeThatWorkedButReportedAnErrorNeverEndsByItself()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        PerformanceStateDto state = bench.Client.PerformanceState;
        bench.Client.PerformanceState = state with
        {
            Mode = state.Mode with { Zone1PerformanceMode = "Silent", Zone2PerformanceMode = "Silent" }
        };
        bench.Client.RejectCommandsWith = Refusal;
        await bench.DoAsync("Silent");

        await bench.PollFor(60);
        Assert.AreEqual("Silent is on, but the change reported an error.", bench.Panel.OperationBrief);
    }

    [TestMethod]
    public async Task AFailureOnDiagnosticsNeverEndsByItself()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        bench.Client.RejectReadsWith = "The service is busy.";
        await RunAsync(bench.Shell.Diagnostics.RefreshDiagnosticsCommand);
        string? words = bench.Shell.Diagnostics.StatusMessage;
        Assert.IsNotNull(words);

        await bench.PollFor(60);
        Assert.AreEqual(words, bench.Shell.Diagnostics.StatusMessage);
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    [DataRow("service lost")]
    public async Task AnEmergencyAFaultAndALostServiceNeverEndByThemselves(string trouble)
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        await bench.DoAsync("Fixed");
        if (trouble == "service lost")
        {
            bench.Client.IsOnline = false;
        }
        else
        {
            bench.Client.Status = RuntimeUiSampleData.Status(
                state: trouble,
                emergencyStatus: trouble == "Faulted"
                    ? null
                    : "CPU Package temperature reached 100.0 C",
                lastFailureReason: "The fans could not be read back.");
        }

        await bench.PollFor(1);
        string words = bench.Shell.FirstLine.Message.FullText;
        Assert.AreEqual(words, bench.Shell.EmergencyAnnouncement);

        await bench.PollFor(60);
        Assert.AreEqual(words, bench.Shell.FirstLine.Message.FullText);
        Assert.AreEqual(words, bench.Shell.EmergencyAnnouncement);
        Assert.IsFalse(bench.Panel.HasOperationMessage, "The success from before it is over.");
    }

    [TestMethod]
    public async Task TheWarningAboutFixedNeverEndsByItself()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        await bench.DoAsync("Silent");
        bench.Panel.SelectFixedCommand.Execute(null);
        string words = bench.Panel.Fans.FixedNoticeTitle;
        Assert.IsTrue(bench.Panel.Fans.HasFixedNotice);

        await bench.PollFor(60);
        Assert.IsTrue(bench.Panel.Fans.HasFixedNotice);
        Assert.AreEqual(words, bench.Panel.Fans.FixedNoticeTitle);
        Assert.IsFalse(bench.Panel.HasOperationMessage, "The success beside it is over.");
    }

    /// <summary>Both happen in the same poll, and only one of them is news.</summary>
    [TestMethod]
    public async Task ASuccessThatEndsDoesNotSilenceTheServiceThatIsBack()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        await bench.DoAsync("Fixed");
        await bench.PollFor(7);
        bench.Client.IsOnline = false;
        await bench.PollFor(0.5);
        bench.Client.IsOnline = true;
        await bench.PollFor(0.5);

        Assert.IsFalse(bench.Panel.HasOperationMessage);
        Assert.AreEqual("Connected to the BladeControl service again.", bench.Shell.ResultAnnouncement);
    }

    /// <summary>
    /// A screen reader hears a result only once the laptop's state was read again. That can take
    /// longer than the message stands.
    /// </summary>
    [TestMethod]
    public async Task ASuccessThatEndsBeforeItWasSpokenIsStillSpoken()
    {
        using var bench = new Bench();
        await bench.PollFor(1);
        TaskCompletionSource gate = Gate();
        bench.Client.StatusGate = gate;
        AsyncRelayCommand command = bench.Panel.ApplyFixedCommand;
        bench.Panel.SelectFixedCommand.Execute(null);
        command.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        string? words = bench.Shell.FansThermal.StatusMessage;
        Assert.IsNotNull(words);
        Assert.IsNull(bench.Shell.ResultAnnouncement);

        try
        {
            bench.Shell.Connection.Start();
            bench.Advance(8);
            await UiTestWait.UntilAsync(() => !bench.Shell.FansThermal.HasStatusMessage);
            Assert.IsNull(bench.Shell.ResultAnnouncement);
        }
        finally
        {
            // A command still held when the bench goes would take the whole test run with it.
            bench.Client.StatusGate = null;
            gate.SetResult();
            await UiTestWait.UntilAsync(() => !command.IsRunning);
        }

        Assert.AreEqual(words, bench.Shell.ResultAnnouncement);
        Assert.IsFalse(bench.Panel.HasOperationMessage);
    }

    private static void AssertEnded(Bench bench, PageViewModel page)
    {
        Assert.IsFalse(bench.Panel.HasOperationMessage);
        Assert.IsNull(bench.Panel.OperationMessage);
        Assert.IsNull(bench.Panel.OperationBrief);
        Assert.IsFalse(page.HasStatusMessage);
        Assert.IsNull(page.StatusMessage);
        Assert.IsTrue(string.IsNullOrEmpty(bench.Shell.ResultAnnouncement), "Nothing is left to say.");
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    /// <summary>Both windows' view models on a clock of their own, polled twice a second.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench()
        {
            var connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                now: Now,
                ageCheckInterval: TimeSpan.FromMilliseconds(10));
            connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Panel = new CompactControlViewModel(Shell);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Panel { get; }

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal async Task DoAsync(string change)
        {
            switch (change)
            {
                case "Firmware":
                    await RunAsync(Shell.FansThermal.ApplyFirmwareAutoCommand);
                    break;
                case "Fixed":
                    Panel.SelectFixedCommand.Execute(null);
                    await RunAsync(Panel.ApplyFixedCommand);
                    break;
                case "Start":
                    await RunAsync(Panel.StartDynamicCommand);
                    break;
                case "Stop":
                    await RunAsync(Panel.StopDynamicCommand);
                    break;
                default:
                    Assert.IsTrue(Shell.Performance.TrySelectMode(change));
                    await RunAsync(Shell.Performance.ApplyCommand);
                    break;
            }
        }

        public void Dispose()
        {
            Panel.Dispose();
            Shell.Dispose();
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
