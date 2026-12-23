using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The service says in its status whether it would take a change of the mode or of the Custom levels.
/// The app sends none that it would refuse, and says why. It has no number and no rule of its own.
/// </summary>
[TestClass]
public sealed class WarmBlockTests
{
    private const string CannotTell =
        "BladeControl can't tell right now if a change is safe. Stop Dynamic first.";

    private const string MomentAgo = "It was too warm a moment ago. This works again in a few seconds.";

    private const string NotMeasured =
        "Not measured yet: these levels can't be applied while Dynamic runs. Stop Dynamic first.";

    private const string NotPossible =
        "These levels are not possible now while Dynamic runs. Stop Dynamic first.";

    private static readonly WarmChip Cpu = new("CPU", 92, 90);
    private static readonly WarmChip Gpu = new("GPU", 78, 75);

    /// <summary>The number and its unit stay on one line.</summary>
    private static string Sentence(string chips) =>
        $"Too warm to change this now: {chips.Replace(" °C", "\u00A0°C", StringComparison.Ordinal)}. Or stop Dynamic, and start it again once the laptop is " +
        "cooler.";

    [DataTestMethod]
    [DataRow("Balanced", "Silent", false, "CPU")]
    [DataRow("Balanced", "Silent", true, "GPU")]
    [DataRow("Silent", "Balanced", false, "GPU")]
    [DataRow("Silent", "Balanced", true, "CPU")]
    [DataRow("Custom", "Balanced", false, "CPU")]
    [DataRow("Custom", "Balanced", true, "GPU")]
    [DataRow("levels", "Custom", false, "GPU")]
    [DataRow("levels", "Custom", true, "CPU")]
    public async Task AChangeIsSentOnlyOnceTheServiceWouldTakeIt(
        string target,
        string from,
        bool fullWindow,
        string chip)
    {
        using Bench bench = await Bench.OpenAsync(from);
        CompactControlViewModel panel = fullWindow ? bench.Full : bench.Small;
        bool opensLevels = target is "Custom" or "levels";
        if (opensLevels)
        {
            panel.SelectCustomCommand.Execute(null);
            Assert.IsTrue(panel.Performance.TrySelectCpuLevel("High"));
        }

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(chip == "CPU" ? Cpu : Gpu));
        Press();
        await bench.PollFor(1);

        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count);
        string reason = Sentence(chip == "CPU"
            ? "CPU 92 °C, works below 90 °C"
            : "GPU 78 °C, works below 75 °C");
        bench.AssertLocked(reason);
        Assert.AreEqual(opensLevels ? reason : null, panel.ApplyNote, "Beside Apply.");
        Assert.AreEqual(opensLevels ? null : reason, panel.ModeBlockedReason, "Under the modes.");
        Assert.AreEqual(from, InUse.Performance(bench.Connection)?.Mode.Zone1PerformanceMode);
        if (opensLevels)
        {
            Assert.IsTrue(panel.IsLevelsOpen);
            Assert.AreEqual("High", panel.Performance.SelectedCpuLevel);
            Assert.IsTrue(panel.UndoCommand.CanExecute(null));
        }

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.AssertOpen();
        Press();
        await bench.AppliedAsync();
        Assert.AreEqual(
            opensLevels ? "Custom" : target,
            bench.Client.PerformanceRequests.Single().Mode);
        Assert.IsFalse(panel.OperationIsError);

        void Press() => (target switch
        {
            "Balanced" => (System.Windows.Input.ICommand)panel.SelectBalancedCommand,
            "Silent" => panel.SelectSilentCommand,
            _ => panel.ApplyCustomCommand
        }).Execute(null);
    }

    [TestMethod]
    public async Task ALockedCustomDoesNotOpenItsLevelsAndUndoTakesOpenOnesBack()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Gpu));
        bench.Small.SelectCustomCommand.Execute(null);
        Assert.AreEqual(PanelPart.None, bench.Small.OpenPart);
        Assert.IsFalse(bench.Small.HasApplyRow, "Nothing is open, so nothing stands in that row.");

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.Small.SelectCustomCommand.Execute(null);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Gpu));
        Assert.AreEqual(PanelPart.Levels, bench.Small.OpenPart);
        bench.Small.UndoCommand.Execute(null);
        Assert.AreEqual(PanelPart.None, bench.Small.OpenPart);
        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count);
    }

    /// <summary>With numbers no laptop has, so none of the app's own can be behind it.</summary>
    [TestMethod]
    public async Task TheAppHasNoNumberOfItsOwn()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 61, 61)));
        bench.AssertLocked(Sentence("GPU 61 °C, works below 61 °C"));

        await bench.AnswerAsync(
            RuntimeUiSampleData.ChangeTooWarm(new WarmChip("CPU", 45.6, 44.5), new WarmChip("GPU", 31, 30)));
        bench.AssertLocked(Sentence(string.Create(
            CultureInfo.CurrentCulture,
            $"CPU {45.6:0.#} °C, works below {44.5:0.#} °C; GPU 31 °C, works below 30 °C")));

        bench.CpuTemperature = 99;
        bench.GpuTemperature = 88;
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.AssertOpen();
    }

    /// <summary>The service holds its verdict still for some seconds. The app adds nothing to that.</summary>
    [TestMethod]
    public async Task TheChoiceFollowsTheVerdictAndNothingElse()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        var changes = new List<bool>();
        bench.Small.PropertyChanged += (_, _) =>
        {
            bool isOpen = bench.Small.SelectSilentCommand.CanExecute(null);
            if (changes.Count == 0 || changes[^1] != isOpen)
            {
                changes.Add(isOpen);
            }
        };

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 75, 75)));
        string? before = bench.Small.ModeBlockedReason;
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 75, 75)));
        Assert.AreEqual(before, bench.Small.ModeBlockedReason);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 74, 75)));
        bench.AssertLocked(MomentAgo);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.AssertOpen();

        CollectionAssert.AreEqual(new[] { true, false, true }, changes);
    }

    [TestMethod]
    public async Task OnlyAChipThatIsStillTooWarmIsNamed()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Cpu, new WarmChip("GPU", 74.96, 75)));
        bench.AssertLocked(Sentence("CPU 92 °C, works below 90 °C"));

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 75.04, 75)));
        bench.AssertLocked(Sentence("GPU 75 °C, works below 75 °C"));

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(
            new WarmChip("CPU", 89, 90),
            new WarmChip("GPU", 74.96, 75)));
        bench.AssertLocked(MomentAgo);

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm());
        bench.AssertLocked(MomentAgo);
    }

    [DataTestMethod]
    [DataRow("cannot tell")]
    [DataRow("a word from a newer service")]
    [DataRow("an older service")]
    [DataRow("old readings")]
    [DataRow("no reading yet")]
    public async Task WithoutAClearYesNothingIsSent(string trouble)
    {
        using Bench bench = await Bench.OpenAsync("Balanced", hasReadings: trouble != "no reading yet");
        switch (trouble)
        {
            case "cannot tell":
                await bench.AnswerAsync(RuntimeUiSampleData.ChangeCannotTell);
                break;
            case "a word from a newer service":
                await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed with { Verdict = "Perhaps" });
                break;
            case "an older service":
                await bench.AnswerAsync(null);
                break;
            case "old readings":
                bench.HoldsReadings = true;
                await bench.PollFor(3);
                bench.AssertOpen();
                await bench.PollFor(0.5);
                break;
        }

        bench.AssertLocked(CannotTell);
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            panel.SelectBalancedCommand.Execute(null);
            panel.SelectSilentCommand.Execute(null);
            panel.SelectCustomCommand.Execute(null);
            panel.ApplyCustomCommand.Execute(null);
        }

        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count);

        bench.HoldsReadings = false;
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.AssertOpen();
    }

    /// <summary>It takes the question and does not answer, so no poll ends and only time passes.</summary>
    [TestMethod]
    public async Task AServiceThatFallsSilentLocksTheChoiceWithoutANewAnswer()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        bench.Small.SelectCustomCommand.Execute(null);
        bench.AssertOpen();
        bench.Client.StatusGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int select = 0;
        int apply = 0;
        bench.Small.SelectSilentCommand.CanExecuteChanged += (_, _) => Count(
            bench.Small.SelectSilentCommand.CanExecute(null),
            ref select);
        bench.Small.ApplyCustomCommand.CanExecuteChanged += (_, _) => Count(
            bench.Small.ApplyCustomCommand.CanExecute(null),
            ref apply);
        bench.Connection.Start();
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);
        bench.Advance(4);

        await UiTestWait.UntilAsync(() =>
            Volatile.Read(ref select) > 0 && Volatile.Read(ref apply) > 0);
        Assert.IsTrue(bench.Connection.ServiceAnswers, "That lock comes only much later.");
        Assert.AreEqual(CannotTell, bench.Small.ApplyNote);

        static void Count(bool isOpen, ref int locked)
        {
            if (!isOpen)
            {
                Interlocked.Increment(ref locked);
            }
        }
    }

    /// <summary>The app still has the older yes. The service's no is shown as what it is.</summary>
    [DataTestMethod]
    [DataRow("Silent")]
    [DataRow("Custom")]
    public async Task ARefusalAtTheLastMomentIsShownAsARefusal(string mode)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        if (mode == "Custom")
        {
            bench.Small.SelectCustomCommand.Execute(null);
        }

        bench.Client.Status = bench.Client.Status with
        {
            PerformanceChange = RuntimeUiSampleData.ChangeTooWarm(Gpu)
        };
        (mode == "Custom"
            ? (System.Windows.Input.ICommand)bench.Small.ApplyCustomCommand
            : bench.Small.SelectSilentCommand).Execute(null);
        await bench.AppliedAsync();
        await bench.PollFor(10);

        Assert.AreEqual(1, bench.Client.PerformanceRequests.Count);
        const string reason =
            "Too warm to change this now: GPU 78 °C, works below 75 °C. Nothing was changed.";
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            Assert.IsTrue(panel.OperationIsError);
            Assert.AreEqual(StatusTone.Danger, panel.OperationTone);
            Assert.AreEqual($"{mode} was not applied. Still on Balanced.", panel.OperationBrief);
            Assert.AreEqual(
                $"{mode} was not applied. The laptop is still on Balanced. {reason}",
                panel.OperationMessage);
            Assert.AreEqual(ChoiceMark.InUse, panel.DynamicMark);
            Assert.AreEqual(ChoiceMark.InUse, panel.BalancedMark);
        }

        bench.AssertLocked(Sentence("GPU 78 °C, works below 75 °C"));
    }

    /// <summary>Such a pair can be chosen, so that the reason can be read.</summary>
    [DataTestMethod]
    [DataRow("NotMeasured", NotMeasured)]
    [DataRow("SomethingNew", NotPossible)]
    [DataRow(null, NotPossible)]
    public async Task LevelsThatAreNotInTheListAreNotSent(string? why, string reason)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(Without(why, new CustomLevels("Boost", "High")));
        foreach (CompactControlViewModel panel in new[] { bench.Small, bench.Full })
        {
            Assert.IsTrue(panel.SelectCustomCommand.CanExecute(null));
            panel.SelectCustomCommand.Execute(null);
            Assert.IsTrue(panel.Performance.TrySelectCpuLevel("Boost"));
            Assert.IsTrue(panel.Performance.TrySelectGpuLevel("High"));
            Assert.IsFalse(panel.ApplyCustomCommand.CanExecute(null));
            panel.ApplyCustomCommand.Execute(null);
            Assert.AreEqual(reason, panel.ApplyNote);
            Assert.IsNull(panel.ModeBlockedReason);
            Assert.IsTrue(panel.SelectSilentCommand.CanExecute(null));

            Assert.IsTrue(panel.Performance.TrySelectGpuLevel("Medium"));
            Assert.IsTrue(panel.ApplyCustomCommand.CanExecute(null));
            Assert.IsNull(panel.ApplyNote);
            Assert.IsTrue(panel.Performance.TrySelectGpuLevel("High"));
        }

        Assert.AreEqual(0, bench.Client.PerformanceRequests.Count);
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.Small.ApplyCustomCommand.Execute(null);
        await bench.AppliedAsync();
        Assert.AreEqual(
            new ApplyPerformanceProfileRequest("Custom", "Boost", "High"),
            bench.Client.PerformanceRequests.Single());
    }

    /// <summary>Somebody else can have put the laptop on it. Only the way out of it is judged.</summary>
    [TestMethod]
    public async Task APairInUseThatIsNotInTheListLocksNoWayOutOfIt()
    {
        using Bench bench = await Bench.OpenAsync("Custom");
        await bench.AnswerAsync(Without("NotMeasured", new CustomLevels("Medium", "Low")));
        Assert.AreEqual("These levels are already on.", bench.Small.ApplyNote);
        Assert.IsTrue(bench.Small.SelectBalancedCommand.CanExecute(null));
        Assert.IsTrue(bench.Small.Performance.TrySelectCpuLevel("High"));
        Assert.IsTrue(bench.Small.ApplyCustomCommand.CanExecute(null));
    }

    /// <summary>A later service can judge a change in other states too.</summary>
    [TestMethod]
    public async Task WhileDynamicDoesNotRunOnlyAnAnswerOfTheServiceLocks()
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Gpu));
        bench.Small.StopDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !bench.Small.StopDynamicCommand.IsRunning);
        await bench.PollFor(1);
        Assert.AreEqual("Stopped", bench.Connection.RuntimeStateName);
        Assert.IsNull(bench.Connection.Status?.PerformanceChange);
        bench.AssertOpen();

        bench.HoldsReadings = true;
        await bench.PollFor(5);
        Assert.IsTrue(bench.Connection.IsTelemetryStale);
        bench.AssertOpen();
        bench.HoldsReadings = false;

        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Gpu));
        bench.AssertLocked(Sentence("GPU 78 °C, works below 75 °C"));
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeAllowed);
        bench.AssertOpen();
    }

    [DataTestMethod]
    [DataRow("Starting", "Dynamic is starting")]
    [DataRow("Stopping", "Dynamic is stopping")]
    [DataRow("EmergencyHandoff", "Locked after an emergency")]
    [DataRow("Faulted", "Press Stop Dynamic first")]
    [DataRow("lost", "Not connected")]
    [DataRow("silent", "The service does not answer right now.")]
    public async Task EveryOtherLockKeepsItsOwnReason(string state, string reason)
    {
        using Bench bench = await Bench.OpenAsync("Balanced");
        await bench.AnswerAsync(RuntimeUiSampleData.ChangeTooWarm(Gpu));
        if (state == "silent")
        {
            bench.Advance(26);
            bench.Small.Refresh();
        }
        else
        {
            bench.Client.IsOnline = state != "lost";
            bench.Client.Status = bench.Client.Status with
            {
                State = state == "lost" ? "Running" : state
            };
            await bench.PollFor(0.5);
        }

        StringAssert.Contains(bench.Connection.PerformanceBlockedReason, reason);
        StringAssert.Contains(bench.Small.ApplyNote, reason);
        Assert.IsNull(bench.Small.ModeBlockedReason);
        Assert.IsFalse(bench.Small.SelectSilentCommand.CanExecute(null));
    }

    private static PerformanceChangeVerdict Without(string? why, CustomLevels levels) =>
        RuntimeUiSampleData.ChangeAllowed with
        {
            CustomLevelsAllowed =
            [
                .. RuntimeUiSampleData.ChangeAllowed.CustomLevelsAllowed.Where(pair => pair != levels)
            ],
            CustomLevelsReason = why
        };

    /// <summary>Both windows on a service that runs Dynamic, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        private Bench(string mode)
        {
            var fans = new RuntimeModeDto(mode, "Manual", mode, "Manual");
            Client.PerformanceState = new PerformanceStateDto(fans, "Medium", "Low", 3400, 3400);
            Client.FanState = new FanStateDto(fans, 3400, 3400);
            Client.Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "Thermal/default",
                effectiveFanTargetRpm: 3400);
            Connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                now: Now,
                ageCheckInterval: TimeSpan.FromMilliseconds(10));
            Shell = new ShellViewModel(
                Connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal RuntimeConnection Connection { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        internal double CpuTemperature { get; set; } = 61.5;

        internal double GpuTemperature { get; set; } = 52;

        /// <summary>The service answers, but always with the same readings.</summary>
        internal bool HoldsReadings { get; set; }

        internal static async Task<Bench> OpenAsync(string mode, bool hasReadings = true)
        {
            var bench = new Bench(mode) { HoldsReadings = !hasReadings };
            bench.Connection.SetWindowOnScreen(true);
            if (!hasReadings)
            {
                bench.Client.RejectReadsWith = "No sample yet.";
            }

            await bench.PollFor(1);
            bench.Client.RejectReadsWith = null;
            Assert.AreEqual(hasReadings, bench.Connection.Telemetry is not null);
            return bench;
        }

        /// <summary>The next status of the service, with this verdict.</summary>
        internal Task AnswerAsync(PerformanceChangeVerdict? change)
        {
            Client.Status = Client.Status with { PerformanceChange = change };
            return PollFor(0.5);
        }

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                if (!HoldsReadings)
                {
                    Client.TelemetrySample = RuntimeUiSampleData.Telemetry(
                        cpuTemperature: CpuTemperature,
                        gpuTemperature: GpuTemperature,
                        timestamp: Now());
                    Client.Status = Client.Status with
                    {
                        LatestAuthoritativeTelemetry = Client.TelemetrySample
                    };
                }

                await Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        internal Task AppliedAsync() =>
            UiTestWait.UntilAsync(() => !Shell.Performance.ApplyCommand.IsRunning);

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        /// <summary>Nothing can be pressed, and the reason is there once.</summary>
        internal void AssertLocked(string reason)
        {
            foreach (CompactControlViewModel panel in new[] { Small, Full })
            {
                Assert.IsFalse(panel.SelectBalancedCommand.CanExecute(null));
                Assert.IsFalse(panel.SelectSilentCommand.CanExecute(null));
                Assert.IsFalse(panel.SelectCustomCommand.CanExecute(null));
                Assert.IsFalse(panel.ApplyCustomCommand.CanExecute(null));
                CollectionAssert.AreEqual(
                    new[] { reason },
                    new[] { panel.ModeBlockedReason, panel.ApplyNote }.OfType<string>().ToArray());
                Assert.AreEqual(panel.IsLevelsOpen, panel.ApplyNote is not null);
            }
        }

        internal void AssertOpen()
        {
            foreach (CompactControlViewModel panel in new[] { Small, Full })
            {
                Assert.IsTrue(panel.SelectBalancedCommand.CanExecute(null));
                Assert.IsTrue(panel.SelectSilentCommand.CanExecute(null));
                Assert.IsTrue(panel.SelectCustomCommand.CanExecute(null));
                Assert.IsNull(panel.ModeBlockedReason);
                Assert.IsNull(panel.ApplyNote);
            }
        }

        public void Dispose()
        {
            // A test that fails while something is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            _ = SpinWait.SpinUntil(
                () => !Shell.Performance.ApplyCommand.IsRunning &&
                    !Shell.FansThermal.StopDynamicCommand.IsRunning,
                TimeSpan.FromSeconds(3));
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
