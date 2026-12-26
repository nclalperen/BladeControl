using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// After a pause of the laptop the service can end Dynamic without locking anything. Then either the
/// laptop has the fans, or that is not confirmed and a Stop tries again.
/// </summary>
[TestClass]
public sealed class EndWithoutLockTests
{
    private const string Refusal = "The firmware did not confirm the change.";

    private const string NoLimits =
        "Performance mode changed from Balanced to Silent, and the new state does not qualify for " +
        "thermal ownership: GPU thermal limits could not be established.";

    private const string Ended = "Silent was applied, but Dynamic ended.";

    private const string StartEnded = "Dynamic was started, but ended again.";

    private const string Free = Interrupted + " Start Dynamic again when you want it.";

    private const string Interrupted = "BladeControl was interrupted, for example by a sleep.";

    /// <summary>The service tries for 15 seconds by itself. Only after them it is a fault.</summary>
    private const double AfterItsTries = 16;

    // --- A change that was taken ---------------------------------------------------------

    [DataTestMethod]
    [DataRow("Silent", true, "Silent was applied, but Dynamic ended.")]
    [DataRow("Custom", true, "Custom was applied, but Dynamic ended.")]
    [DataRow("Silent", false, "Dynamic ended after the change.")]
    public async Task AChangeThatEndsDynamicWithoutALockIsAnError(
        string mode,
        bool isModeKnown,
        string brief)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync(mode, () =>
        {
            bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
            bench.Client.RejectReadsWith = isModeKnown ? null : "The laptop did not answer.";
        });

        bench.AssertError(brief, $"{brief} {Free}");
        await bench.PollFor(60);
        bench.AssertError(brief, $"{brief} {Free}");
        StringAssert.Contains(
            bench.Shell.Diagnostics.Events.First(item => item.Kind == "SessionStopped").Message,
            NoLimits);
    }

    /// <summary>The new limits can end Dynamic some seconds later, while the success still stands.</summary>
    [DataTestMethod]
    [DataRow(0.5)]
    [DataRow(4)]
    [DataRow(7)]
    public async Task AnEndWhileTheSuccessStandsTurnsItIntoTheError(double secondsLater)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent");
        await bench.PollFor(secondsLater);
        bench.AssertSuccess("Silent was applied.");

        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.PollFor(0.5);
        bench.AssertError(Ended, $"{Ended} {Free}");
        await bench.PollFor(60);
        bench.AssertError(Ended, $"{Ended} {Free}");
    }

    [TestMethod]
    public async Task AnEndLongAfterTheChangeIsNotPutDownToIt()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent");
        await bench.PollFor(9);
        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.PollFor(2);

        bench.AssertNoMessage();
    }

    [TestMethod]
    public async Task AChangeThatChangedNothingIsLeftOut()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Balanced");
        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.PollFor(1);

        Assert.AreEqual("Balanced was already on. Nothing was changed.", bench.Small.OperationBrief);
        Assert.IsFalse(bench.Small.OperationIsError);
    }

    [TestMethod]
    public async Task AChangeWithoutDynamicIsAPlainSuccess()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.StopAsync(bench.Small);
        await bench.PollFor(1);
        await bench.ChangeAsync("Silent");
        await bench.PollFor(1);

        bench.AssertSuccess("Silent was applied.");
    }

    [TestMethod]
    public async Task AChangeThatLeavesDynamicRunningStaysAPlainSuccess()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent");
        await bench.PollFor(7.5);
        bench.AssertSuccess("Silent was applied.");
        Assert.AreEqual("Dynamic controls the fans.", bench.Shell.FirstLine.Title);

        await bench.PollFor(0.5);
        bench.AssertNoMessage();
    }

    /// <summary>What happened stays. The advice is over, and does not come back with the next stop.</summary>
    [DataTestMethod]
    [DataRow("Starting")]
    [DataRow("Running")]
    public async Task TheAdviceToStartAgainGoesOnceDynamicStarts(string state)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent", () =>
            bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits));
        bench.AssertError(Ended, $"{Ended} {Free}");

        // By the command line: the app's own Start has a message that takes the place of this one.
        await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        bench.Client.Status = bench.Client.Status with { State = state };
        await bench.PollFor(1);
        AssertWithoutAdvice();

        bench.Client.Status = bench.Client.Status with { State = "Running" };
        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(1);
        AssertWithoutAdvice();

        void AssertWithoutAdvice()
        {
            Assert.AreEqual(Ended, bench.Small.OperationBrief);
            Assert.AreEqual($"{Ended} {Interrupted}", bench.Small.OperationMessage);
            Assert.IsTrue(bench.Small.OperationIsError);
        }
    }

    // --- A change that failed ------------------------------------------------------------

    [DataTestMethod]
    [DataRow(0.0)]
    [DataRow(3.0)]
    public async Task AFailedChangeSaysThatDynamicEnded(double secondsLater)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.RejectCommandsWith = Refusal;
        await bench.ChangeAsync("Silent", () =>
        {
            if (secondsLater == 0)
            {
                bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
            }
        });
        if (secondsLater > 0)
        {
            bench.AssertError(
                "Silent was not applied. Still on Balanced.",
                $"Silent was not applied. The laptop is still on Balanced. {Refusal}");
            await bench.PollFor(secondsLater);
            bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
            await bench.PollFor(0.5);
        }

        const string Brief = "Silent was not applied. Still on Balanced. Dynamic ended.";
        const string Whole = "Silent was not applied. The laptop is still on Balanced. Dynamic ended. " +
            Refusal;
        bench.AssertError(Brief, Whole);
        await bench.PollFor(60);
        bench.AssertError(Brief, Whole);
    }

    [TestMethod]
    public async Task AnEndLongAfterAFailedChangeIsNotAddedToIt()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.RejectCommandsWith = Refusal;
        await bench.ChangeAsync("Silent");
        await bench.PollFor(9);
        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.PollFor(1);

        Assert.AreEqual("Silent was not applied. Still on Balanced.", bench.Small.OperationBrief);
    }

    // --- A start -------------------------------------------------------------------------

    /// <summary>At once is before the app has read the laptop again after its command.</summary>
    [DataTestMethod]
    [DataRow(0.0)]
    [DataRow(0.5)]
    [DataRow(4.0)]
    [DataRow(7.0)]
    public async Task AStartThatEndsWithoutALockIsAnError(double secondsLater)
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        if (secondsLater == 0)
        {
            await bench.StartAsync(() => bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits));
        }
        else
        {
            await bench.StartAsync();
            await bench.PollFor(secondsLater);
            bench.AssertStarted();
            bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
            await bench.PollFor(0.5);
        }

        bench.AssertError(StartEnded, $"{StartEnded} {Free}");
        await bench.PollFor(60);
        bench.AssertError(StartEnded, $"{StartEnded} {Free}");
        StringAssert.StartsWith(bench.Shell.FirstLine.Title, "Dynamic ended at ");
        StringAssert.EndsWith(bench.Shell.FirstLine.Title, "The laptop controls the fans.");
        Assert.IsTrue(bench.Small.StartDynamicCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task AStartThatEndsInAFaultThatStopCanEndIsAnErrorToo()
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        await bench.StartAsync();
        await bench.PollFor(2);
        string reason = bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        await bench.PollFor(0.5);
        bench.AssertError(StartEnded, $"{StartEnded} {Interrupted}");

        await bench.PollFor(AfterItsTries);
        bench.AssertError(StartEnded, $"{StartEnded} {reason}");
    }

    [TestMethod]
    public async Task AStartThatGoesOnStaysAPlainSuccess()
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        await bench.StartAsync();
        await bench.PollFor(7.5);
        bench.AssertStarted();

        await bench.PollFor(0.5);
        bench.AssertNoMessage();
        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.PollFor(2);
        bench.AssertNoMessage();
    }

    [DataTestMethod]
    [DataRow(false, 0.0)]
    [DataRow(true, 0.0)]
    [DataRow(false, 4.0)]
    [DataRow(true, 4.0)]
    public async Task AStopAfterAStartIsAnOrdinaryStop(bool fullWindow, double later)
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        await bench.StartAsync();
        await bench.PollFor(later);
        await bench.StopAsync(fullWindow ? bench.Full : bench.Small);
        await bench.PollFor(1);

        bench.AssertSuccess("Dynamic was stopped.");
        await bench.PollFor(10);
        bench.AssertNoMessage();
    }

    [TestMethod]
    public async Task AStartThatWasRefusedSaysOnlyThat()
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        bench.Client.RejectCommandsWith = Refusal;
        await bench.StartAsync();
        await bench.PollFor(10);

        bench.AssertError(
            "Dynamic did not start. The laptop controls the fans.",
            $"Dynamic did not start. The laptop controls the fans. {Refusal}");
    }

    /// <summary>The mode was changed since, so the end belongs to that, and is told once.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AnEndAfterAChangeOfTheModeIsNotPutDownToTheStart(bool atOnce)
    {
        using Bench bench = await Bench.OpenAsync(isRunning: false);
        await bench.StartAsync();
        await bench.PollFor(1);
        await bench.ChangeAsync("Silent", () =>
        {
            if (atOnce)
            {
                bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
            }
        });
        if (!atOnce)
        {
            await bench.PollFor(1);
            bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        }

        await bench.PollFor(1);
        bench.AssertError(Ended, $"{Ended} {Free}");
        Assert.IsFalse(bench.Shell.FansThermal.HasStatusMessage, bench.Shell.FansThermal.StatusMessage);
    }

    // --- A Stop pressed in the app -------------------------------------------------------

    [DataTestMethod]
    [DataRow(false, 0.0, "Silent")]
    [DataRow(true, 0.0, "Silent")]
    [DataRow(false, 4.0, "Silent")]
    [DataRow(true, 4.0, "Silent")]
    [DataRow(false, 0.0, "refused")]
    public async Task AStopAfterAChangeIsAnOrdinaryStop(bool fullWindow, double later, string change)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.RejectCommandsWith = change == "refused" ? Refusal : null;
        await bench.ChangeAsync("Silent");
        bench.Client.RejectCommandsWith = null;
        await bench.PollFor(later);
        await bench.StopAsync(fullWindow ? bench.Full : bench.Small);
        await bench.PollFor(1);

        bench.AssertSuccess("Dynamic was stopped.");
        AssertChangeSaysNoEnd(bench);
        await bench.PollFor(10);
        bench.AssertNoMessage();
        AssertChangeSaysNoEnd(bench);
    }

    /// <summary>The app sees "Stopped" before the service has answered the Stop.</summary>
    [TestMethod]
    public async Task AStopThatIsStillUnderWayIsNotPutDownToTheChange()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent");
        TaskCompletionSource gate = bench.Hold();
        bench.Small.StopDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.StopThermalRequestCount == 1);
        RuntimeStatusDto running = bench.Client.Status;
        bench.Client.Status = running with { State = "Stopped", CurrentProfile = null };
        await bench.PollFor(1);
        AssertChangeSaysNoEnd(bench);

        bench.Client.Status = running;
        bench.Release(gate);
        await UiTestWait.UntilAsync(() => !bench.Small.StopDynamicCommand.IsRunning);
        await bench.PollFor(1);
        bench.AssertSuccess("Dynamic was stopped.");
        AssertChangeSaysNoEnd(bench);
    }

    /// <summary>The app has not heard yet that Dynamic is over, and Stop is pressed.</summary>
    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task AStopOfADynamicThatHadEndedByItselfSaysSo(bool fullWindow, bool isOldService)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.IsOldService = isOldService;
        await bench.PollFor(1);
        bench.Client.EndWithoutLock(laptopHasTheFans: true, NoLimits);
        await bench.StopAsync(fullWindow ? bench.Full : bench.Small);
        await bench.PollFor(1);

        const string words = "Dynamic had already ended. Nothing was changed.";
        foreach (CompactControlViewModel window in new[] { bench.Small, bench.Full })
        {
            Assert.AreEqual(words, window.OperationBrief);
            Assert.AreEqual(words, window.OperationMessage);
            Assert.IsFalse(window.OperationIsError);
            Assert.AreEqual(StatusTone.Neutral, window.OperationTone);
        }

        Assert.AreEqual(words, bench.Shell.ResultAnnouncement);
        await bench.PollFor(10);
        bench.AssertNoMessage();
    }

    /// <summary>The words in a fault stay, also when the service was quicker than the press.</summary>
    [TestMethod]
    public async Task AStopWhileDynamicIsGivenBackKeepsItsWords()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        await bench.PollFor(1);
        bench.Client.GiveBackByItself();
        await bench.StopAsync(bench.Small);
        Assert.AreEqual("The laptop has taken the fans.", bench.Small.OperationBrief);
    }

    /// <summary>
    /// While the service gives the fans back by itself, nothing is wrong yet and nobody has to press
    /// anything, whatever its report on the sensors says and while a Stop is under way too.
    /// </summary>
    [TestMethod]
    public async Task WhileTheFansAreGivenBackDiagnosticsSaysToWait()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        await bench.PollFor(1);
        AssertWaits();

        TaskCompletionSource gate = bench.Hold();
        bench.Small.StopDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Client.StopThermalRequestCount == 1);
        AssertWaits();
        bench.Release(gate);
        await UiTestWait.UntilAsync(() => !bench.Small.StopDynamicCommand.IsRunning);

        void AssertWaits()
        {
            Assert.IsTrue(bench.Shell.Connection.IsGivingBack);
            DiagnosticItem ready = bench.Shell.Row("Thermal ownership ready");
            Assert.AreEqual("Not now", ready.Value);
            Assert.AreEqual(
                "BladeControl is giving the fans back to the laptop. Wait a moment.",
                ready.Detail);
            Assert.AreEqual(StatusTone.Warning, ready.Tone);
        }
    }

    // --- A fault that Stop can end -------------------------------------------------------

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InAFaultThatStopCanEndNothingSaysLocked(bool byAChange)
    {
        using Bench bench = await Bench.OpenAsync();
        if (byAChange)
        {
            await bench.ChangeAsync("Silent", () =>
                bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits));
        }
        else
        {
            bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        }

        await bench.PollFor(AfterItsTries);

        Assert.AreEqual("Fault", bench.Shell.FirstLine.Sign);
        Assert.AreEqual("Press Stop Dynamic first", bench.Shell.Performance.Note);
        Assert.AreEqual("Press Stop Dynamic first", bench.Shell.FansThermal.Note);
        Assert.AreEqual(
            "Press Stop Dynamic first. Diagnostics has the reason.",
            bench.Shell.Connection.StaticProfileBlockedReason);
        string[] wrong = [.. bench.Texts().Where(text => text
            .Replace("Nothing is locked", string.Empty, StringComparison.Ordinal)
            .Contains("locked", StringComparison.OrdinalIgnoreCase))];
        Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        DiagnosticItem ready = bench.Shell.Row("Thermal ownership ready");
        Assert.AreEqual("Not now", ready.Value);
        Assert.AreEqual(StatusTone.Danger, ready.Tone);
        Assert.AreEqual(
            "A fault is in the way. Press Stop Dynamic. Last failure has the reason.",
            ready.Detail);

        await bench.StopAsync(bench.Small);
        await bench.PollFor(1);
        Assert.AreEqual("The laptop has taken the fans.", bench.Small.OperationBrief);
        Assert.IsTrue(bench.Small.StartDynamicCommand.CanExecute(null));
        Assert.IsNull(bench.Shell.Performance.Note);
    }

    /// <summary>The other locks really are locks, so they keep the word.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", true, false)]
    [DataRow("Faulted", true, true)]
    [DataRow("Faulted", true, false)]
    [DataRow("Faulted", false, false)]
    public async Task EveryOtherFaultKeepsTheWord(string state, bool isEmergency, bool stopTriesAgain)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.Status = RuntimeUiSampleData.Status(
            state: state,
            emergencyStatus: isEmergency ? "CPU Package temperature reached 100.0 C" : null,
            lastFailureReason: "The fans could not be read back.") with
        {
            StopWouldHandOver = stopTriesAgain
        };
        bench.Client.RejectReadsWith = "Runtime read rejected.";
        await bench.PollFor(1);

        Assert.AreEqual("Locked, restart Windows", bench.Shell.Performance.Note);
        StringAssert.StartsWith(
            bench.Shell.Connection.StaticProfileBlockedReason,
            isEmergency ? "Locked after an emergency." : "Locked by a fault.");
        Assert.AreEqual("Locked", bench.Shell.Row("Thermal ownership ready").Value);
    }

    /// <summary>
    /// The service hangs in such a fault. What it said last about Stop is no lock either, but nobody
    /// knows whether it still holds. The first line and the steps say to restart Windows.
    /// </summary>
    [TestMethod]
    public async Task WhileTheServiceIsSilentAFaultThatStopCouldEndIsNotKnown()
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        await bench.PollFor(AfterItsTries);
        bench.FallSilent();

        Assert.AreEqual("Not known", bench.Shell.Performance.Note);
        Assert.AreEqual("Not known", bench.Shell.FansThermal.Note);
        Assert.IsNull(bench.Shell.Performance.Unknown);
        const string silence = "The service does not answer right now.";
        Assert.AreEqual(silence, bench.Shell.Connection.StaticProfileBlockedReason);
        Assert.AreEqual(silence, bench.Shell.Connection.PerformanceBlockedReason);
        Assert.AreEqual("Not known", bench.Shell.Row("Thermal ownership ready").Value);
        Assert.AreEqual("Not known", bench.Shell.Row("Performance").Value);
        string[] wrong = [.. bench.Texts().Where(text => text
            .Replace("Nothing is locked", string.Empty, StringComparison.Ordinal)
            .Contains("locked", StringComparison.OrdinalIgnoreCase))];
        Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        AssertRestartIsTheAdvice(bench);

        // It answers again, and the way out is as before.
        await bench.PollFor(1);
        Assert.AreEqual("Press Stop Dynamic first", bench.Shell.Performance.Note);
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff", true, false)]
    [DataRow("Faulted", true, true)]
    [DataRow("Faulted", false, false)]
    public async Task WhileTheServiceIsSilentEveryOtherFaultKeepsTheWord(
        string state,
        bool isEmergency,
        bool stopTriesAgain)
    {
        using Bench bench = await Bench.OpenAsync();
        bench.Client.Status = RuntimeUiSampleData.Status(
            state: state,
            emergencyStatus: isEmergency ? "CPU Package temperature reached 100.0 C" : null,
            lastFailureReason: "The fans could not be read back.") with
        {
            StopWouldHandOver = stopTriesAgain
        };
        bench.Client.RejectReadsWith = "Runtime read rejected.";
        await bench.PollFor(1);
        bench.FallSilent();

        Assert.AreEqual("Locked, restart Windows", bench.Shell.Performance.Note);
        Assert.AreEqual("Not known until you restart Windows", bench.Shell.Performance.Unknown);
        StringAssert.StartsWith(
            bench.Shell.Connection.StaticProfileBlockedReason,
            isEmergency ? "Locked after an emergency." : "Locked by a fault.");
        Assert.AreEqual("Locked", bench.Shell.Row("Thermal ownership ready").Value);
        AssertRestartIsTheAdvice(bench);
    }

    /// <summary>"Stop tries again" is over once a Stop by the command line has worked.</summary>
    [TestMethod]
    public async Task TheReasonOfAFaultThatIsOverGoesOutOfTheError()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.ChangeAsync("Silent");
        string reason = bench.Client.EndWithoutLock(laptopHasTheFans: false, NoLimits);
        await bench.PollFor(AfterItsTries);
        const string Brief = "Dynamic ended after the change.";
        bench.AssertError(Brief, $"{Brief} {reason}");

        await bench.Client.StopThermalControlAsync(CancellationToken.None);
        await bench.PollFor(1);
        Assert.AreEqual(Brief, bench.Small.OperationBrief);
        Assert.AreEqual(Brief, bench.Small.OperationMessage);
        Assert.IsTrue(bench.Small.OperationIsError);
    }

    private static void AssertRestartIsTheAdvice(Bench bench)
    {
        StringAssert.Contains(bench.Shell.FirstLine.Action!, "Restart, not Shut down.");
        CollectionAssert.AreEqual(
            new[] { "Save your work.", "Open Start, then Power.", "Choose Restart, not Shut down." },
            bench.Shell.WhatToDo!.Steps.Select(step => step.Text).ToArray());
    }

    private static void AssertChangeSaysNoEnd(Bench bench) => Assert.IsFalse(
        bench.Shell.Performance.StatusMessage?.Contains("ended", StringComparison.Ordinal) == true,
        bench.Shell.Performance.StatusMessage);

    /// <summary>Both windows on a service that runs Dynamic in Balanced, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        private Bench()
        {
            Client = new FakeRuntimeUiClient(Now);
            var fans = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
            Client.PerformanceState = new PerformanceStateDto(fans, "Medium", "Low", 3400, 3400);
            Client.FanState = new FanStateDto(fans, 3400, 3400);
            Shell = new ShellViewModel(
                new RuntimeConnection(Client, new ImmediateUiDispatcher(), now: Now),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
        }

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        internal static async Task<Bench> OpenAsync(bool isRunning = true)
        {
            var bench = new Bench();
            bench.Shell.Connection.SetWindowOnScreen(true);

            // Stopped first, so that the report on the sensors is there.
            await bench.PollFor(1);
            if (!isRunning)
            {
                var fans = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto");
                bench.Client.PerformanceState = new PerformanceStateDto(fans, "Medium", "Low", 0, 0);
                bench.Client.FanState = new FanStateDto(fans, 0, 0);

                // Until the next regular look at the fans.
                await bench.PollFor(11);
                Assert.AreEqual("The laptop controls the fans.", bench.Shell.FirstLine.Title);
                return bench;
            }

            bench.Client.Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "Thermal/default",
                effectiveFanTargetRpm: 3400);
            await bench.PollFor(1);
            Assert.AreEqual("Dynamic controls the fans.", bench.Shell.FirstLine.Title);
            return bench;
        }

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>The service hangs. The app notices by the clock, not by an answer.</summary>
        internal void FallSilent()
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(26).Ticks);
            Shell.Connection.SetWindowOnScreen(false);
            Shell.Connection.SetWindowOnScreen(true);
            Small.Refresh();
            Full.Refresh();
            Assert.IsTrue(Shell.Connection.IsOnline);
            Assert.IsFalse(Shell.Connection.ServiceAnswers);
        }

        /// <param name="then">What the service does after the start, before the app asks again.</param>
        internal async Task StartAsync(Action? then = null)
        {
            Assert.IsTrue(Small.StartDynamicCommand.CanExecute(null));
            TaskCompletionSource? gate = then is null
                ? null
                : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Client.StatusGate = gate;
            Small.StartDynamicCommand.Execute(null);
            if (gate is not null)
            {
                await UiTestWait.UntilAsync(() => Client.IsStatusHeld);
                then!();
                Client.StatusGate = null;
                gate.SetResult();
            }

            await UiTestWait.UntilAsync(() => !Small.StartDynamicCommand.IsRunning);
        }

        /// <param name="mode">The mode to change to.</param>
        /// <param name="meanwhile">What the service does before it answers.</param>
        internal async Task ChangeAsync(string mode, Action? meanwhile = null)
        {
            TaskCompletionSource gate = Hold();
            Assert.IsTrue(Shell.Performance.TrySelectMode(mode));
            Shell.Performance.ApplyCommand.Execute(null);
            await UiTestWait.UntilAsync(() => Client.PerformanceRequests.Count > 0);
            meanwhile?.Invoke();
            Release(gate);
            await UiTestWait.UntilAsync(() => !Shell.Performance.ApplyCommand.IsRunning);
        }

        internal async Task StopAsync(CompactControlViewModel window)
        {
            Assert.IsTrue(window.StopDynamicCommand.CanExecute(null));
            window.StopDynamicCommand.Execute(null);
            await UiTestWait.UntilAsync(() => !window.StopDynamicCommand.IsRunning);
        }

        /// <summary>The next command waits until it is released.</summary>
        internal TaskCompletionSource Hold() => Client.CommandGate =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Release(TaskCompletionSource gate)
        {
            Client.CommandGate = null;
            gate.SetResult();
        }

        internal void AssertError(string brief, string whole)
        {
            foreach (CompactControlViewModel window in new[] { Small, Full })
            {
                Assert.AreEqual(brief, window.OperationBrief);
                Assert.AreEqual(whole, window.OperationMessage);
                Assert.IsTrue(window.OperationIsError);
                Assert.AreEqual(StatusTone.Danger, window.OperationTone);
            }

            Assert.AreEqual(whole, Shell.ResultAnnouncement, "What a screen reader says.");
        }

        internal void AssertSuccess(string words)
        {
            foreach (CompactControlViewModel window in new[] { Small, Full })
            {
                Assert.AreEqual(words, window.OperationBrief);
                Assert.AreEqual(StatusTone.Good, window.OperationTone);
            }

            Assert.AreEqual(words, Shell.ResultAnnouncement);
        }

        internal void AssertStarted()
        {
            foreach (CompactControlViewModel window in new[] { Small, Full })
            {
                Assert.AreEqual("Dynamic was started.", window.OperationBrief);
                Assert.AreEqual(StatusTone.Good, window.OperationTone);
            }
        }

        internal void AssertNoMessage()
        {
            Assert.IsFalse(Small.HasOperationMessage, Small.OperationMessage);
            Assert.IsFalse(Full.HasOperationMessage);
        }

        /// <summary>What both windows, a screen reader and the message of Windows say.</summary>
        internal IEnumerable<string> Texts()
        {
            Shell.Diagnostics.Refresh();
            Shell.Monitoring.Refresh();
            string?[] texts =
            [
                Shell.FirstLine.Message.FullText, Shell.WhatToDo?.ToString(), Shell.StateText,
                Shell.RuntimeStateLabel, Shell.EmergencyAnnouncement, Shell.ResultAnnouncement,
                Shell.ConnectionNoticeDetail, Shell.Monitoring.StaleLabel, Shell.Monitoring.SourceLabel,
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
            return texts.OfType<string>();
        }

        public void Dispose()
        {
            // A test that fails while a command is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            _ = SpinWait.SpinUntil(
                () => !Shell.Performance.ApplyCommand.IsRunning &&
                    !Shell.FansThermal.StartDynamicCommand.IsRunning &&
                    !Shell.FansThermal.StopDynamicCommand.IsRunning,
                TimeSpan.FromSeconds(3));
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
