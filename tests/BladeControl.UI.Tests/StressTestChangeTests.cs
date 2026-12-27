using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>A change of the mode, the levels or the cooling while a test runs.</summary>
[TestClass]
public sealed class StressTestChangeTests
{
    private const string ForAChange =
        "The test was stopped for a change of the performance or the cooling.";

    [DataTestMethod]
    [DataRow("Silent")]
    [DataRow("Balanced")]
    [DataRow("Custom")]
    [DataRow("Fixed")]
    [DataRow("Dynamic")]
    public async Task AChangeWaitsForTheLoadToEnd(string change)
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();

        AsyncRelayCommand command = Press(bench, change);
        CollectionAssert.AreEqual(new[] { StressStopWhy.ModeChange }, child.Stops);
        Assert.IsTrue(bench.Connection.IsCommandInFlight);
        Assert.AreEqual("Stopping the test.", bench.Strip.Detail);
        bench.Script.Beat(3);
        Assert.AreEqual(0, bench.Requests, "The load has not ended yet.");

        child.Say(ScriptedStressChild.Ended(StressEndReason.ModeChanged));
        await StressBench.DoneAsync(command);
        Assert.AreEqual(1, bench.Requests);
        Assert.IsFalse(bench.Panel.OperationIsError, bench.Panel.OperationMessage);
    }

    [DataTestMethod]
    [DataRow("Dynamic", "Stop")]
    [DataRow("Fixed", "Firmware")]
    [DataRow("Firmware", "Firmware")]
    public async Task AWayOutDoesNotWait(string cooling, string wayOut)
    {
        using StressBench bench = await StressBench.OpenAsync(cooling);
        ScriptedStressChild child = bench.Script.Run();

        await StressBench.DoneAsync(Press(bench, wayOut));

        Assert.AreEqual(1, bench.Requests);
        CollectionAssert.AreEqual(new[] { StressStopWhy.ModeChange }, child.Stops);
        Assert.IsTrue(bench.Test.IsStopping, "It has not even answered.");
    }

    [TestMethod]
    public async Task ANewSpeedOfTheSameFixedLeavesItRunning()
    {
        using StressBench bench = await StressBench.OpenAsync("Fixed");
        ScriptedStressChild child = bench.Script.Run();
        bench.Panel.FanTarget = 4200;

        AsyncRelayCommand command = bench.Panel.ApplyFixedCommand;
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await StressBench.DoneAsync(command);

        Assert.AreEqual(4200, bench.Client.FanRequests.Single().Fan1Rpm);
        Assert.AreEqual(0, child.Stops.Length);
        Assert.IsTrue(bench.Test.IsRunning);
        Assert.IsFalse(bench.Test.IsStopping);
    }

    [TestMethod]
    public async Task OnlyChoosingLeavesItRunning()
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();

        bench.Panel.SelectCustomCommand.Execute(null);
        Assert.IsTrue(bench.Shell.Performance.TrySelectCpuLevel("High"));
        bench.Panel.UndoCommand.Execute(null);
        bench.Panel.SelectFixedCommand.Execute(null);
        bench.Panel.FanTarget = 4200;
        bench.Panel.SelectDynamicCommand.Execute(null);

        Assert.AreEqual(0, child.Stops.Length);
        Assert.AreEqual(0, bench.Requests);
        Assert.IsFalse(bench.Test.IsStopping);
    }

    [TestMethod]
    public async Task ATestThatHangsHoldsNoChangeUp()
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        AsyncRelayCommand command = Press(bench, "Silent");
        bench.Script.Beat(4);
        Assert.AreEqual(1, child.Kills);
        bench.Script.Beat();
        Assert.AreEqual(0, bench.Requests);
        Assert.IsTrue(command.IsRunning);

        bench.Script.Beat();
        await StressBench.DoneAsync(command);
        Assert.AreEqual("Silent", bench.Client.PerformanceRequests.Single().Mode);
        Assert.IsFalse(bench.Test.CannotConfirm);
        bench.Script.Beat(2);
        Assert.IsTrue(bench.Test.CannotConfirm);

        // The next change has nothing left to wait for.
        await StressBench.DoneAsync(Press(bench, "Balanced"));
        Assert.AreEqual(2, bench.Requests);
    }

    /// <summary>
    /// The wait for the end of the test makes the fan speed in the answer no older, by either clock.
    /// </summary>
    [TestMethod]
    public async Task TheAnswerCountsFromTheEndOfTheWait()
    {
        var now = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        TimeSpan steady = TimeSpan.FromHours(1);
        var client = new FakeRuntimeUiClient { RealFans = new FanSpeed(3100, 3200, 2) };
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            now: () => now,
            steadyClock: () => steady);
        await connection.PollOnceAsync(CancellationToken.None);
        var test = new EndsWhenTold();
        connection.RunningTest = test;

        Task<RuntimeCommandOutcome> command = connection.ExecuteAsync(async (service, token) =>
        {
            connection.AcceptCommandStatus(await service.GetStatusAsync(token));
            return RuntimeCommandOutcome.Ok(string.Empty);
        });
        Assert.IsFalse(command.IsCompleted, "It does not wait for the test.");
        now += TimeSpan.FromSeconds(2);
        steady += TimeSpan.FromSeconds(2);
        test.End.SetResult();

        Assert.IsTrue((await command).Succeeded);
        Assert.AreEqual(TimeSpan.FromSeconds(2), connection.FanSpeedAge);
    }

    /// <summary>The app closes while a change still waits: it does not go out any more.</summary>
    [TestMethod]
    public async Task AChangeThatWaitsAtTheExitIsNotSent()
    {
        using StressBench bench = await StressBench.OpenAsync();
        _ = bench.Script.Run();
        AsyncRelayCommand command = Press(bench, "Silent");
        await bench.Shell.DisposeAsync();
        await StressBench.DoneAsync(command);
        Assert.AreEqual(0, bench.Requests);
    }

    /// <summary>
    /// The sentence of the test stays true when the service then refuses the change, or answers that
    /// nothing had to be changed.
    /// </summary>
    [DataTestMethod]
    [DataRow("Silent", true)]
    [DataRow("Balanced", false)]
    [DataRow("Firmware", false)]
    public async Task ARefusedChangeLeavesATrueSentence(string change, bool isRefused)
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        bench.Client.RejectCommandsWith = isRefused ? "The firmware did not confirm the change." : null;

        AsyncRelayCommand command = Press(bench, change);
        child.Say(ScriptedStressChild.Ended(StressEndReason.ModeChanged));
        await StressBench.DoneAsync(command);

        Assert.AreEqual(isRefused, bench.Panel.OperationIsError);
        StringAssert.Contains(
            bench.Panel.OperationMessage ?? string.Empty,
            isRefused ? "was not applied" : "Nothing was changed.");
        StressTestEnd end = bench.Test.End ?? throw new AssertFailedException("It has not ended.");
        Assert.IsTrue(end.IsForOwnChange);
        Assert.AreEqual(ForAChange, StressTestWords.Ended(end));
        Assert.AreEqual(ForAChange, bench.Strip.Announcement);
    }

    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    public async Task TooWarmSaysStopTheTestFirst(string cooling)
    {
        using StressBench bench = await StressBench.OpenAsync(cooling);
        _ = bench.Script.Run();
        await TooWarmAsync(bench);
        Assert.AreEqual(TooWarm("Stop the test first."), bench.Panel.ModeLockedHelp);

        // The other sentences are about something else, and stay.
        await AnswerAsync(bench, RuntimeUiSampleData.ChangeTooWarm(new WarmChip("CPU", 89, 90)));
        Assert.AreEqual(
            "It was too warm a moment ago. This works again in a few seconds.",
            bench.Panel.ModeLockedHelp);
        await AnswerAsync(bench, RuntimeUiSampleData.ChangeCannotTell);
        StringAssert.StartsWith(
            bench.Panel.ModeLockedHelp ?? string.Empty,
            "BladeControl can't tell right now if a change is safe.");
    }

    [DataTestMethod]
    [DataRow("Dynamic", true, "Or stop Dynamic, and start it again once the laptop is cooler.")]
    [DataRow("Dynamic", false, "Or stop Dynamic, and start it again once the laptop is cooler.")]
    [DataRow("Fixed", true, "Or choose Firmware, and Fixed again once the laptop is cooler.")]
    [DataRow("Fixed", false, "Or choose Firmware, and Fixed again once the laptop is cooler.")]
    public async Task WithoutATestTheSentencesStay(string cooling, bool hasTest, string wayOut)
    {
        using StressBench bench = await StressBench.OpenAsync(cooling, hasTest);
        await TooWarmAsync(bench);
        Assert.AreEqual(TooWarm(wayOut), bench.Panel.ModeLockedHelp);
    }

    private sealed class EndsWhenTold : IEndsBeforeAChange
    {
        public bool IsRunning => !End.Task.IsCompleted;

        internal TaskCompletionSource End { get; } = new();

        public Task EndForChangeAsync() => End.Task;
    }

    private static Task TooWarmAsync(StressBench bench) =>
        AnswerAsync(bench, RuntimeUiSampleData.ChangeTooWarm(new WarmChip("CPU", 92.3, 90)));

    private static Task AnswerAsync(StressBench bench, PerformanceChangeVerdict change)
    {
        bench.Client.Status = bench.Client.Status with { PerformanceChange = change };
        return bench.PollAsync();
    }

    private static string TooWarm(string wayOut) => string.Create(
        CultureInfo.CurrentCulture,
        $"Too warm to change this now: CPU {92.3:0.#}\u00A0°C, works below 90\u00A0°C. {wayOut}");

    /// <summary>Presses what a person would, and hands back the command that runs then.</summary>
    private static AsyncRelayCommand Press(StressBench bench, string change)
    {
        CompactControlViewModel panel = bench.Panel;
        switch (change)
        {
            case "Silent":
                Assert.IsTrue(panel.SelectSilentCommand.CanExecute(null));
                panel.SelectSilentCommand.Execute(null);
                return panel.ApplyCustomCommand;
            case "Balanced":
                Assert.IsTrue(panel.SelectBalancedCommand.CanExecute(null));
                panel.SelectBalancedCommand.Execute(null);
                return panel.ApplyCustomCommand;
            case "Firmware":
                Assert.IsTrue(panel.SelectFirmwareCommand.CanExecute(null));
                panel.SelectFirmwareCommand.Execute(null);
                return panel.Fans.ApplyFirmwareAutoCommand;
            case "Custom":
                panel.SelectCustomCommand.Execute(null);
                return Execute(panel.ApplyCustomCommand);
            case "Fixed":
                panel.SelectFixedCommand.Execute(null);
                return Execute(panel.ApplyFixedCommand);
            case "Dynamic":
                panel.SelectDynamicCommand.Execute(null);
                return Execute(panel.StartDynamicCommand);
            default:
                return Execute(panel.StopDynamicCommand);
        }

        static AsyncRelayCommand Execute(AsyncRelayCommand command)
        {
            Assert.IsTrue(command.CanExecute(null));
            command.Execute(null);
            return command;
        }
    }
}
