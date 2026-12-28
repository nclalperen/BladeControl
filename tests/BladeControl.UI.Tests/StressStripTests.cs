using System.Text.RegularExpressions;
using System.Windows.Input;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>What the strip in the panel shows of the test, for how long, and what is spoken.</summary>
[TestClass]
public sealed partial class StressStripTests
{
    [TestMethod]
    public async Task TheStripFollowsTheTest()
    {
        using StressBench bench = await StressBench.OpenAsync(switchedOff: []);
        StressStripViewModel strip = bench.Strip;
        Assert.IsFalse(strip.IsShown);

        bench.Test.Start(StressLoad.Both, 5);
        AssertRunning("Stress test, CPU and GPU", "Starting the test.");
        ScriptedStressChild child = bench.Script.Child;
        child.Say(ScriptedStressChild.Hello());
        AssertRunning("Stress test, CPU and GPU", "Starting the test.");
        child.Say(ScriptedStressChild.State(cpu: 40, gpu: 60, strength: 60));
        AssertRunning("Stress test, CPU and GPU: 3:12 left", "At 40 %, still climbing.");
        child.Say(ScriptedStressChild.State(StressPhase.Holding, 100, 61, cpu: 100, gpu: 100));
        AssertRunning("Stress test, CPU and GPU: 1:01 left", "At full strength.");
        child.Say(ScriptedStressChild.State(
            StressPhase.HeldBack, 100, 60, StressHeldBy.GpuHeat, cpu: 100, gpu: 60));
        AssertRunning(
            "Stress test, CPU and GPU: 1:00 left",
            "At 60 %. Held back, because the GPU is hot.");
        strip.StopCommand.Execute(null);
        AssertRunning("Stress test, CPU and GPU", "Stopping the test.");

        child.Say(ScriptedStressChild.Ended(StressEndReason.OnBattery));
        Assert.IsTrue(strip.IsShown);
        Assert.AreEqual("The test was stopped, because the laptop switched to battery.", strip.Title);
        Assert.IsNull(strip.Detail);
        Assert.AreEqual(StatusTone.Warning, strip.Tone);
        Assert.IsFalse(strip.ShowsStop);

        void AssertRunning(string title, string detail)
        {
            Assert.IsTrue(strip.IsShown);
            Assert.AreEqual(title, strip.Title);
            Assert.AreEqual(detail, strip.Detail);
            Assert.AreEqual(StatusTone.Neutral, strip.Tone);
            Assert.IsTrue(strip.ShowsStop);
        }
    }

    [TestMethod]
    public async Task StopIsOpenWhileACommandRuns()
    {
        using StressBench bench = await StressBench.OpenAsync("Fixed");
        ScriptedStressChild child = bench.Script.Run();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.CommandGate = gate;
        AsyncRelayCommand command = bench.Panel.ApplyFixedCommand;
        command.Execute(null);
        Assert.IsTrue(bench.Connection.IsCommandInFlight);

        Assert.IsTrue(bench.Strip.ShowsStop);
        Assert.IsTrue(bench.Strip.StopCommand.CanExecute(null));
        bench.Strip.StopCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { StressStopWhy.User }, child.Stops);
        child.Say(ScriptedStressChild.Ended(StressEndReason.StoppedByUser));
        Assert.IsTrue(bench.Connection.IsCommandInFlight);
        Assert.AreEqual(StressEndReason.StoppedByUser, bench.Script.EndReason);

        gate.SetResult();
        await StressBench.DoneAsync(command);
    }

    [TestMethod]
    public async Task TheCountdownIsNeverSpoken()
    {
        using StressBench bench = await StressBench.OpenAsync();
        List<string> spoken = Listen(bench.Strip);
        bench.Test.Start(StressLoad.Cpu, 5);
        ScriptedStressChild child = bench.Script.Child;
        child.Say(ScriptedStressChild.Hello());
        for (int left = 300; left > 200; left--)
        {
            child.Say((left / 10 % 3) switch
            {
                0 => ScriptedStressChild.State(secondsLeft: left, cpu: left % 100),
                1 => ScriptedStressChild.State(StressPhase.Holding, 100, left),
                _ => ScriptedStressChild.State(
                    StressPhase.HeldBack, left % 100, left, StressHeldBy.CpuHeat, left % 100)
            });
        }

        bench.Strip.StopCommand.Execute(null);
        child.Say(ScriptedStressChild.Ended(StressEndReason.StoppedByUser));
        child.Vanish();
        bench.Script.Beat(20);

        CollectionAssert.AreEqual(
            new[]
            {
                "Stress test started: CPU, 5 minutes.",
                "Stress test held back, because the CPU is hot.",
                "You stopped the test. Warmest: CPU 88\u00A0°C, GPU 61\u00A0°C."
            },
            spoken);
        Assert.IsFalse(spoken.Any(words => Countdown().IsMatch(words)));
    }

    [DataTestMethod]
    [DataRow(StressEndReason.TimeOver, false)]
    [DataRow(StressEndReason.StoppedByUser, false)]
    [DataRow(StressEndReason.ModeChanged, true)]
    public async Task GoodEndsGoAfterEightSeconds(string reason, bool isForOwnChange)
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        if (isForOwnChange)
        {
            bench.Test.Stop(StressStopWhy.ModeChange);
        }

        child.Say(ScriptedStressChild.Ended(reason));
        child.Vanish();
        Assert.IsTrue(bench.Strip.IsShown);
        Assert.AreEqual(StatusTone.Neutral, bench.Strip.Tone);
        bench.Script.Beat(15);
        Assert.IsTrue(bench.Strip.IsShown);
        Assert.IsTrue(bench.Test.NeedsBeat);
        bench.Script.Beat();
        Assert.IsFalse(bench.Strip.IsShown);
        Assert.IsFalse(bench.Test.NeedsBeat);
        Assert.AreEqual(reason, bench.Script.EndReason, "The place on the sheet keeps it.");
    }

    [DataTestMethod]
    [DataRow(StressEndReason.OnBattery)]
    [DataRow(StressEndReason.FanControlEnded)]
    [DataRow(StressEndReason.CpuHeat)]
    [DataRow(StressEndReason.LoadFault)]
    [DataRow(StressEndReason.ModeChanged)]
    public async Task OtherEndsStayUntilTheNextCommand(string reason)
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        child.Say(ScriptedStressChild.Ended(reason));
        child.Vanish();
        bench.Script.Beat(40);
        await bench.PollAsync();
        Assert.IsTrue(bench.Strip.IsShown);

        AsyncRelayCommand command = bench.Shell.FansThermal.ApplyFirmwareAutoCommand;
        command.Execute(null);
        Assert.IsFalse(bench.Strip.IsShown);
        await StressBench.DoneAsync(command);
        Assert.IsFalse(bench.Strip.IsShown);

        // And until the next test.
        bench.Script.Run().Say(ScriptedStressChild.Ended(reason));
        bench.Script.Child.Vanish();
        Assert.IsTrue(bench.Strip.IsShown);
        bench.Test.Start(StressLoad.Cpu, 5);
        Assert.AreEqual("Starting the test.", bench.Strip.Detail);
    }

    /// <summary>There is no room for both, and what the change did is the news.</summary>
    [TestMethod]
    public async Task AnEndForAChangeLeavesTheRoomToItsResult()
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        bench.Panel.SelectSilentCommand.Execute(null);
        child.Say(ScriptedStressChild.Ended(StressEndReason.ModeChanged));
        child.Vanish();
        await StressBench.DoneAsync(bench.Panel.ApplyCustomCommand);

        Assert.AreEqual("Silent was applied.", bench.Panel.OperationBrief);
        Assert.IsFalse(bench.Strip.IsShown);
        Assert.AreEqual(StressEndReason.ModeChanged, bench.Script.EndReason);
    }

    /// <summary>As with any new command. Beside a test that runs there is no room for it.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StartTestTakesAnOlderMessageAway(bool isOfTheFans)
    {
        const string reason = "The service does not take it.";
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = bench.Shell.Stress ??
            throw new InvalidOperationException("There is no test.");
        bench.Client.RejectCommandsWith = reason;
        for (int time = 1; time <= 2; time++)
        {
            await RefuseAsync();
            Assert.IsTrue(bench.Panel.OperationIsError);
            StringAssert.Contains(bench.Panel.OperationMessage ?? string.Empty, reason);
            StringAssert.Contains(bench.Shell.ResultAnnouncement ?? string.Empty, reason);
            string message = bench.Panel.OperationMessage ?? string.Empty;

            Assert.IsTrue(page.StartCommand.CanExecute(null));
            page.StartCommand.Execute(null);
            Assert.AreEqual("Starting the test.", bench.Strip.Detail);
            Assert.IsNull(bench.Panel.OperationMessage);
            Assert.IsFalse(bench.Panel.HasOperationMessage);
            Assert.IsFalse(bench.Panel.HasWholeMessage);
            Assert.IsNull(bench.Shell.ResultAnnouncement, "The same words are news the next time.");

            // A second start while one runs is none, and takes nothing away.
            await RefuseAsync();
            Assert.AreEqual(message, bench.Panel.OperationMessage);
            Assert.IsTrue(bench.Test.IsRunning);
            bench.Test.Start(StressLoad.Cpu, 5);
            Assert.AreEqual(message, bench.Panel.OperationMessage);
            bench.Script.Child.Vanish();
        }

        Assert.AreEqual(2, bench.Script.ChildrenMade);

        Task RefuseAsync()
        {
            AsyncRelayCommand command = isOfTheFans
                ? bench.Shell.FansThermal.ApplyFirmwareAutoCommand
                : bench.Panel.ApplyCustomCommand;
            ICommand press = isOfTheFans ? command : bench.Panel.SelectSilentCommand;
            press.Execute(null);
            return StressBench.DoneAsync(command);
        }
    }

    /// <summary>The laptop is still being read, and what the refusal has to say is not old.</summary>
    [TestMethod]
    public async Task StartTestLeavesTheMessageOfACommandThatIsNotOver()
    {
        using StressBench bench = await StressBench.OpenAsync();
        bench.Client.RejectCommandsWith = "The service does not take it.";
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.ReadGate = gate;
        AsyncRelayCommand command = bench.Panel.ApplyCustomCommand;
        bench.Panel.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => bench.Panel.HasOperationMessage);
        Assert.IsTrue(command.IsRunning);

        bench.Test.Start(StressLoad.Cpu, 5);
        Assert.IsTrue(bench.Test.IsRunning);
        Assert.IsTrue(bench.Panel.HasOperationMessage);

        bench.Client.ReadGate = null;
        gate.SetResult();
        await StressBench.DoneAsync(command);
        Assert.IsTrue(bench.Panel.HasOperationMessage);
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task InAnEmergencyOnlyARunningTestShows(string state)
    {
        using StressBench bench = await StressBench.OpenAsync("Dynamic");
        ScriptedStressChild child = bench.Script.Run();
        bench.Client.Status = bench.Client.Status with
        {
            State = state,
            CurrentProfile = null,
            EmergencyStatus = state == "EmergencyHandoff" ? "Emergency handoff completed." : null,
            LastFailureReason = "The fans did not answer."
        };
        await bench.PollAsync();
        Assert.IsTrue(bench.Strip.IsShown);
        Assert.IsTrue(bench.Strip.ShowsStop);

        string reason = state == "Faulted" ? StressEndReason.Fault : StressEndReason.Emergency;
        child.Say(ScriptedStressChild.Ended(reason));
        child.Vanish();
        Assert.IsFalse(bench.Strip.IsShown);
        StringAssert.StartsWith(
            bench.Strip.Announcement ?? string.Empty,
            "The test was stopped by a");

        // Only that nobody can confirm the end of the load is shown all the same.
        child = bench.Script.Run();
        bench.Script.Beat(10);
        Assert.IsTrue(bench.Strip.IsShown);
        Assert.AreEqual(StressTestWords.CannotConfirm, bench.Strip.Title);
        Assert.AreEqual(StatusTone.Danger, bench.Strip.Tone);
        Assert.IsFalse(bench.Strip.ShowsStop);
        child.Vanish();
        Assert.IsFalse(bench.Strip.IsShown);
        Assert.AreEqual(
            "The test ended because of an error. There is no load any more.",
            bench.Strip.Announcement);
    }

    [TestMethod]
    public async Task TheSameRefusalIsSpokenTwice()
    {
        using StressBench bench = await StressBench.OpenAsync();
        List<string> spoken = Listen(bench.Strip);
        for (int press = 1; press <= 2; press++)
        {
            bench.Test.Start(StressLoad.Cpu, 5);
            bench.Script.Child.Say(ScriptedStressChild.Hello());
            bench.Script.Child.Say(new StressRefused(StressRefusal.OnBattery, null, null, null));
            bench.Script.Child.Vanish();
            Assert.IsFalse(bench.Strip.IsShown);
            Assert.AreEqual(press, spoken.Count);
            Assert.AreEqual("The test did not start. Plug the laptop in first.", spoken[^1]);
        }
    }

    /// <summary>Every text that is news, as the control that speaks would get it.</summary>
    private static List<string> Listen(StressStripViewModel strip)
    {
        var spoken = new List<string>();
        strip.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(StressStripViewModel.Announcement) &&
                strip.Announcement is { } words)
            {
                spoken.Add(words);
            }
        };
        return spoken;
    }

    [GeneratedRegex(@"\d:\d\d|\bleft\b|%")]
    private static partial Regex Countdown();
}
