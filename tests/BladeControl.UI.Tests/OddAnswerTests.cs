using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The laptop sometimes answers a question without values, and the service takes that for Balanced,
/// Auto or the level Low. One such answer must not reach the screen, and a real change still must.
/// </summary>
[TestClass]
public sealed class OddAnswerTests
{
    private const string OneHalf = "one half empty";
    private const string BothHalves = "both halves empty";
    private const string Level = "a level empty";

    /// <summary>What the laptop is really in: nothing in it is what an empty answer looks like.</summary>
    private static readonly PerformanceStateDto Real = new(
        new RuntimeModeDto("Custom", "Auto", "Custom", "Auto"),
        "Medium",
        "Medium",
        0,
        0);

    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task OneOddAnswerAtTheRegularLookChangesNothing(string kind)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        Assert.IsNotNull(bench.Connection.GpuLimits);
        string before = bench.Screen();
        StringAssert.Contains(before, "Custom");

        bench.Client.NextAnswers.Enqueue(() => Odd(kind));
        for (int poll = 0; poll < 20; poll++)
        {
            await bench.PollFor(0.5);
            Assert.AreEqual(before, bench.Screen());
        }

        Assert.AreEqual(0, bench.Client.NextAnswers.Count, "It was asked for.");
    }

    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task OneOddAnswerToRefreshChangesNothing(string kind)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        string before = bench.Screen();
        bench.WatchAnswers();

        bench.Client.NextAnswers.Enqueue(() => Odd(kind));
        await RunAsync(bench.Shell.Performance.RefreshCommand);

        Assert.AreEqual(0, bench.Client.NextAnswers.Count, "It was asked for.");
        Assert.AreEqual(before, bench.Screen());
        Assert.IsNull(bench.Connection.LastReadError);
        bench.AssertOnlySeen(Real);
    }

    /// <summary>
    /// From Balanced to Custom, so that an answer without values looks just like the state before.
    /// </summary>
    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task OneOddAnswerRightAfterACommandIsNotShown(string kind)
    {
        using Bench bench = await Bench.OpenAsync(client => client.PerformanceState = Real with
        {
            Mode = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto")
        });
        await bench.PollFor(12);
        Assert.AreEqual("Balanced", bench.ModeInUse);
        PerformanceViewModel performance = bench.Shell.Performance;
        Assert.IsTrue(performance.TrySelectMode("Custom"));
        Assert.IsTrue(performance.TrySelectCpuLevel(Real.CpuLevel));
        Assert.IsTrue(performance.TrySelectGpuLevel(Real.GpuLevel));
        bench.WatchAnswers();

        bench.Client.NextAnswers.Enqueue(() => Odd(kind));
        await RunAsync(performance.ApplyCommand);

        Assert.AreEqual(0, bench.Client.NextAnswers.Count, "It was asked for.");
        Assert.AreEqual("Custom", bench.ModeInUse);
        bench.AssertOnlySeen(Real);
    }

    /// <summary>After a command the first answer is new, so the odd one can be the second.</summary>
    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task AnOddSecondAnswerAfterACommandIsNoFailedReading(string kind)
    {
        using Bench bench = await Bench.OpenAsync(client => client.PerformanceState = Real with
        {
            Mode = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto")
        });
        await bench.PollFor(12);
        PerformanceViewModel performance = bench.Shell.Performance;
        Assert.IsTrue(performance.TrySelectMode("Custom"));
        Assert.IsTrue(performance.TrySelectCpuLevel(Real.CpuLevel));
        Assert.IsTrue(performance.TrySelectGpuLevel(Real.GpuLevel));
        bench.WatchAnswers();
        int questions = bench.Client.PerformanceStateRequestCount;

        bench.EnqueueOddSecond(Real, kind);
        await RunAsync(performance.ApplyCommand);

        Assert.AreEqual(questions + 3, bench.Client.PerformanceStateRequestCount);
        Assert.AreEqual("Custom", bench.ModeInUse);
        bench.AssertOnlySeen(Real);
        bench.AssertNoReadFailed();
    }

    /// <summary>The message that stays names the mode that the laptop is still on.</summary>
    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task AnOddSecondAnswerAfterARefusedCommandLeavesNothingOut(string kind)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        PerformanceViewModel performance = bench.Shell.Performance;
        Assert.IsTrue(performance.TrySelectMode("Silent"));
        bench.Client.RejectCommandsWith = "The laptop did not answer.";
        bench.WatchAnswers();
        int questions = bench.Client.PerformanceStateRequestCount;

        bench.EnqueueOddSecond(Real, kind);
        await RunAsync(performance.ApplyCommand);

        Assert.AreEqual(questions + 3, bench.Client.PerformanceStateRequestCount);
        StringAssert.Contains(performance.StatusMessage, "The laptop is still on Custom");
        Assert.AreEqual("Custom", bench.ModeInUse);
        bench.AssertOnlySeen(Real);
        bench.AssertNoReadFailed();
    }

    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task ARealChangeIsShownAtOnceAlsoWithAnOddSecondAnswer(string kind)
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        PerformanceStateDto silent = Real with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
        };
        int questions = bench.Client.LookRequestCount;

        bench.Client.PerformanceState = silent;
        bench.EnqueueOddSecond(silent, kind);
        await bench.PollFor(10);

        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(questions + 3, bench.Client.LookRequestCount);
    }

    [DataTestMethod]
    [DataRow(OneHalf)]
    [DataRow(BothHalves)]
    [DataRow(Level)]
    public async Task AnOddAnswerToTheFirstQuestionIsNotShown(string kind)
    {
        using Bench bench = await Bench.OpenAsync(client =>
        {
            client.PerformanceState = Real;
            client.NextAnswers.Enqueue(() => Odd(kind));
        });

        Assert.AreEqual(Real, bench.Connection.KnownState);
        Assert.AreEqual("Custom", bench.ModeInUse);
    }

    /// <summary>The look asks a second time, and no more than that.</summary>
    [TestMethod]
    public async Task ARealChangeIsShownByTheLookThatFindsIt()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        int questions = bench.Client.LookRequestCount;

        bench.Client.PerformanceState = Real with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
        };
        await bench.PollFor(10);

        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(questions + 2, bench.Client.LookRequestCount);
    }

    [TestMethod]
    public async Task HalvesThatReallyDifferAreShown()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        int questions = bench.Client.LookRequestCount;

        bench.Client.PerformanceState = Odd(OneHalf);
        await bench.PollFor(10);

        Assert.IsNull(bench.ModeInUse);
        Assert.AreEqual("Not known", bench.Shell.Performance.Note);
        Assert.AreEqual(questions + 2, bench.Client.LookRequestCount);
        Assert.AreEqual(
            "The laptop named two different modes. BladeControl cannot set one while that lasts.",
            bench.Shell.Performance.ModeBlockedReason);
    }

    [TestMethod]
    public async Task AModeTheAppDoesNotKnowIsCalledThat()
    {
        using Bench bench = await Bench.OpenAsync(client => client.PerformanceState = Real with
        {
            Mode = new RuntimeModeDto("Unknown", "Auto", "Unknown", "Auto")
        });

        Assert.AreEqual(
            "The laptop is in a mode that BladeControl does not know. BladeControl cannot change it.",
            bench.Shell.Performance.ModeBlockedReason);
        Assert.IsFalse(bench.Shell.Performance.CanApply);
    }

    [TestMethod]
    public async Task ThreeDifferentAnswersAtTheRegularLookCountAsNone()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        string before = bench.Screen();
        int questions = bench.Client.LookRequestCount;

        EnqueueThreeDifferent(bench.Client);
        await bench.PollFor(10);

        Assert.AreEqual(before, bench.Screen(), "The last answer stands until it is too old.");
        Assert.AreEqual(questions + 3, bench.Client.LookRequestCount);

        await bench.PollFor(10);
        Assert.AreEqual(before, bench.Screen());
        Assert.AreEqual(questions + 4, bench.Client.LookRequestCount);
    }

    [TestMethod]
    public async Task ThreeDifferentAnswersToRefreshCountAsNone()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        bench.WatchAnswers();

        EnqueueThreeDifferent(bench.Client);
        Assert.IsFalse(await bench.Connection.RefreshProfilesNowAsync(CancellationToken.None));
        Assert.IsNotNull(bench.Connection.LastReadError);
        Assert.AreEqual(0, bench.Client.NextAnswers.Count);

        await bench.PollFor(0.5);
        Assert.IsNull(bench.Connection.LastReadError, "The next poll reads again.");
        Assert.AreEqual("Custom", bench.ModeInUse);
        bench.AssertOnlySeen(Real);
    }

    /// <summary>What was asked before the command says nothing about after it, however often.</summary>
    [TestMethod]
    public async Task ACommandBetweenTwoQuestionsMakesTheReadingVoid()
    {
        using Bench bench = await Bench.OpenAsync();
        await bench.PollFor(12);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.CommandGate = gate;
        int questions = bench.Client.LookRequestCount;
        Task<RuntimeCommandOutcome>? command = null;

        bench.Client.NextAnswers.Enqueue(() => Odd(OneHalf));
        bench.Client.NextAnswers.Enqueue(() =>
        {
            command = bench.Connection.ExecuteAsync(
                async (runtime, token) =>
                {
                    _ = await runtime.ApplyPerformanceProfileAsync(
                        new ApplyPerformanceProfileRequest("Silent", null, null),
                        token);
                    return RuntimeCommandOutcome.Ok("done");
                },
                changesPerformance: true);
            return Real;
        });
        await bench.PollFor(10);

        Assert.IsNotNull(command, "The second question was asked.");
        Assert.AreEqual(questions + 3, bench.Client.LookRequestCount);
        Assert.IsNull(bench.Connection.KnownState);
        Assert.IsNull(bench.ModeInUse);

        gate.SetResult();
        Assert.IsTrue((await command).Succeeded);
        await bench.PollFor(0.5);
        Assert.AreEqual("Silent", bench.ModeInUse);
    }

    private static PerformanceStateDto Odd(string kind) => kind switch
    {
        OneHalf => Real with { Mode = new RuntimeModeDto("Balanced", "Auto", "Custom", "Auto") },
        BothHalves => Real with { Mode = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto") },
        _ => Real with { CpuLevel = "Low" }
    };

    private static void EnqueueThreeDifferent(FakeRuntimeUiClient client)
    {
        client.NextAnswers.Enqueue(() => Odd(OneHalf));
        client.NextAnswers.Enqueue(() => Odd(BothHalves));
        client.NextAnswers.Enqueue(() => Odd(Level));
    }

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    /// <summary>The app with a window open, on a sample service, with a clock of its own.</summary>
    private sealed class Bench : IDisposable
    {
        private readonly List<PerformanceStateDto?> _seen = [];
        private readonly List<string?> _readErrors = [];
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
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal RuntimeConnection Connection => Shell.Connection;

        internal string? ModeInUse => Shell.Performance.Modes
            .SingleOrDefault(mode => mode.Mark == ChoiceMark.InUse)?.Value;

        internal static async Task<Bench> OpenAsync(Action<FakeRuntimeUiClient>? arrange = null)
        {
            var bench = new Bench();
            bench.Client.PerformanceState = Real;
            arrange?.Invoke(bench.Client);
            bench.Connection.SetWindowOnScreen(true);
            await bench.PollFor(1);
            return bench;
        }

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                await Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>Everything that an answer about mode, levels and fans can change.</summary>
        internal string Screen()
        {
            PerformanceViewModel performance = Shell.Performance;
            FansThermalViewModel fans = Shell.FansThermal;
            string marks = string.Join(
                ", ",
                performance.Modes.Concat(performance.CpuLevels).Concat(performance.GpuLevels)
                    .Select(option => $"{option.Value} {option.Mark}"));
            return string.Join(
                Environment.NewLine,
                marks,
                $"Firmware {fans.FirmwareMark}, Fixed {fans.FixedMark}, Dynamic {fans.DynamicMark}",
                $"Selected: {performance.SelectedMode}",
                $"Notes: {performance.Note} | {fans.Note} | {performance.ModeBlockedReason}",
                $"First line: {Shell.FirstLine.Tone} {Shell.FirstLine.Message.FullText}",
                $"Limits: {Connection.GpuLimits}, on their way: {Connection.AreGpuLimitsOnTheirWay}");
        }

        /// <summary>The next answer is a good one and only the one after it is odd.</summary>
        internal void EnqueueOddSecond(PerformanceStateDto good, string kind)
        {
            Client.NextAnswers.Enqueue(() => good);
            Client.NextAnswers.Enqueue(() => Odd(kind));
        }

        /// <summary>Takes down from now on every state that is shown, also for a moment.</summary>
        internal void WatchAnswers() => Connection.PropertyChanged += (_, change) =>
        {
            _readErrors.Add(Connection.LastReadError);
            if (change.PropertyName == nameof(RuntimeConnection.Performance))
            {
                _seen.Add(Connection.Performance);
            }
        };

        internal void AssertOnlySeen(PerformanceStateDto state)
        {
            foreach (PerformanceStateDto? seen in _seen)
            {
                Assert.AreEqual(state, seen);
            }
        }

        /// <summary>Since <see cref="WatchAnswers"/>, also for a moment.</summary>
        internal void AssertNoReadFailed()
        {
            Assert.AreNotEqual(0, _readErrors.Count, "Something was shown.");
            Assert.IsTrue(_readErrors.TrueForAll(error => error is null));
        }

        public void Dispose()
        {
            // A test that fails while a command is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            Shell.Dispose();
        }
    }
}
