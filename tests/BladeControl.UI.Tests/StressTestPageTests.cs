using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>The place of the stress test on the sheet: what can be chosen, and why nothing starts.</summary>
[TestClass]
public sealed class StressTestPageTests
{
    private const string Battery = "Plug the laptop in first.";

    private const string Boost =
        "The test does not run with CPU Boost. Apply another CPU level first.";

    private const string FansNotKnown =
        "BladeControl can't confirm who controls the fans. Choose Firmware first.";

    private const string Offline =
        "Not connected to the BladeControl service. The test needs it to watch the temperatures.";

    private const string OldService =
        "The service is another version. Restart Windows. If this stays, install BladeControl again.";

    private const string StillEnding = "The last test is still ending.";

    /// <summary>The second sentence stands only here, and never in the strip.</summary>
    private const string Rescue =
        "BladeControl puts no load on the graphics card here, because it is not sure that Windows " +
        "would free the card if it hangs. After a change of the Windows setting TdrLevel, restart " +
        "Windows before you test.";

    /// <summary>
    /// The state changes after the page was built, so a page that is not told of it stays open here.
    /// </summary>
    [DataTestMethod]
    [DataRow("Offline", Offline)]
    [DataRow("OldService", OldService)]
    [DataRow("Emergency", "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.")]
    [DataRow("Starting", "Dynamic is starting. Wait a moment.")]
    [DataRow("FansNotKnown", FansNotKnown)]
    [DataRow("NoProcessor", "BladeControl can't read the processor's temperature right now.")]
    [DataRow("OldReadings", "BladeControl can't read the processor's temperature right now.")]
    [DataRow("Boost", Boost)]
    public async Task EachReasonLocksTheButton(string state, string reason)
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        AssertOpen(page);
        int told = 0;
        page.StartCommand.CanExecuteChanged += (_, _) => told++;

        await BringAsync(bench, state);

        AssertLocked(page, reason);
        Assert.IsTrue(told > 0, "The button was not told.");
        page.StartCommand.Execute(null);
        Assert.AreEqual(0, bench.Script.ChildrenMade);
    }

    [TestMethod]
    public async Task OfTwoReasonsTheFirstIsSaid()
    {
        using var bench = new StressBench();
        StressTestViewModel page = PageOf(bench);
        AssertLocked(page, "Connecting to the BladeControl service.");
        await bench.PollAsync();
        await bench.PollAsync();
        AssertOpen(page);

        // Each one stays, and the next goes before it.
        page.StartCommand.Execute(null);
        bench.Script.Child.Say(ScriptedStressChild.Hello() with
        {
            NeverHere =
            [
                new StressNeverHere(StressLoad.Cpu, StressRefusal.NoSuitableProcessor),
                new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff)
            ]
        });
        bench.Script.Child.Say(new StressRefused(StressRefusal.NoSuitableProcessor, null, null, null));
        bench.Script.Child.Vanish();
        AssertLocked(page, "BladeControl can't put load on this processor.");
        Assert.AreEqual(Rescue, page.NeverHereNote);
        foreach ((string state, string reason) in new[]
        {
            ("Boost", Boost),
            ("NoProcessor", "BladeControl can't read the processor's temperature right now."),
            ("FansNotKnown", FansNotKnown),
            ("Starting", "Dynamic is starting. Wait a moment."),
            ("OldService", OldService),
            ("Offline", Offline)
        })
        {
            await BringAsync(bench, state);
            AssertLocked(page, reason);
        }

        // A test needs a laptop that can run one.
        using StressBench other = await StressBench.OpenAsync();
        page = PageOf(other);
        await BringAsync(other, "Offline");
        AssertLocked(page, Offline);
        _ = other.Script.Run();
        AssertLocked(page, "The test is running. Stop it with Stop test in the panel.");
        other.Script.Beat(10);
        AssertLocked(page, StressTestWords.CannotConfirm);
        Assert.IsNull(page.LastTitle, "Nobody knows yet how it ended.");
    }

    [TestMethod]
    public async Task AServiceThatFallsSilentLocksItToo()
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = gate;
        Task[] waiting = [.. Enumerable.Range(0, 60).Select(_ => bench.PollAsync())];

        // In the app the look at the age of the answers does this.
        page.Refresh();
        AssertLocked(page, "The service does not answer right now.");

        bench.Client.StatusGate = null;
        gate.SetResult();
        await Task.WhenAll(waiting);
        await bench.PollAsync();
        AssertOpen(page);
    }

    /// <summary>The service answers, but the first look at the laptop is still on its way.</summary>
    [TestMethod]
    public async Task WhileTheFansAreReadItSaysSo()
    {
        using var bench = new StressBench();
        StressTestViewModel page = PageOf(bench);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.ReadGate = gate;
        Task poll = bench.PollAsync();
        await UiTestWait.UntilAsync(() => bench.Client.IsReadHeld);
        AssertLocked(page, "Reading who controls the fans.");

        bench.Client.ReadGate = null;
        gate.SetResult();
        await poll;
        await bench.PollAsync();
        AssertOpen(page);
    }

    /// <summary>A fault has the words that lock the fans too, word for word.</summary>
    [TestMethod]
    public async Task AFaultHasTheWordsOfTheFans()
    {
        using StressBench bench = await StressBench.OpenAsync("Dynamic");
        AssertOpen(PageOf(bench));
        bench.Client.Status = bench.Client.Status with
        {
            State = "Faulted",
            CurrentProfile = null,
            LastFailureReason = "The fans did not answer."
        };
        await bench.PollAsync();
        string? reason = bench.Connection.StaticProfileBlockedReason;
        Assert.IsNotNull(reason);
        AssertLocked(PageOf(bench), reason);
    }

    [TestMethod]
    public async Task AReadingIsNeededOnlyOfWhatIsTested()
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        await BringAsync(bench, "NoGraphics");
        AssertOpen(page);
        page.IsGpu = true;
        AssertLocked(page, "BladeControl can't read the graphics card's temperature right now.");
        page.IsBoth = true;
        Assert.IsFalse(page.StartCommand.CanExecute(null));
        page.IsCpu = true;
        AssertOpen(page);
    }

    /// <summary>What was said after the press was about that press. Another choice is another question.</summary>
    [DataTestMethod]
    [DataRow("load")]
    [DataRow("time")]
    [DataRow("press")]
    public async Task ARefusalGoesWithAnotherChoice(string what)
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        page.StartCommand.Execute(null);
        ScriptedStressChild child = bench.Script.Child;
        child.Say(ScriptedStressChild.Hello());
        child.Say(new StressRefused(StressRefusal.OnBattery, null, null, null));
        Assert.AreEqual(Battery, page.Reason, "Not that a test which never ran is ending.");
        Assert.IsFalse(page.StartCommand.CanExecute(null), "Its process is still there.");

        child.Vanish();
        await bench.PollAsync();
        Assert.AreEqual(Battery, page.Reason);
        Assert.IsNull(page.LockReason);
        Assert.IsTrue(page.StartCommand.CanExecute(null));
        Assert.IsNull(page.LastTitle, "No test ran.");

        // The choice that is chosen already is no other one.
        page.IsCpu = true;
        page.Is5Minutes = true;
        Assert.AreEqual(Battery, page.Reason);
        switch (what)
        {
            case "load":
                page.IsBoth = true;
                break;
            case "time":
                page.Is10Minutes = true;
                break;
            default:
                page.StartCommand.Execute(null);
                Assert.AreEqual("The test is running. Stop it with Stop test in the panel.", page.Reason);
                return;
        }

        AssertOpen(page);
        await bench.PollAsync();
        AssertOpen(page);

        // The next one is news again, although it is the same.
        page.StartCommand.Execute(null);
        Assert.AreEqual(what == "load" ? StressLoad.Both : StressLoad.Cpu, bench.Test.Load);
        Assert.AreEqual(what == "time" ? 10 : 5, bench.Test.Minutes);
        bench.Script.Child.Say(ScriptedStressChild.Hello());
        bench.Script.Child.Say(new StressRefused(StressRefusal.OnBattery, null, null, null));
        bench.Script.Child.Vanish();
        Assert.AreEqual(Battery, page.Reason);
    }

    /// <summary>"Stop test" is gone with the end, so nothing may still point to it.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ATestThatIsOverButStillThereIsStillEnding(bool hadBegun)
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        page.StartCommand.Execute(null);
        ScriptedStressChild child = bench.Script.Child;
        if (hadBegun)
        {
            child.Say(ScriptedStressChild.Hello());
            child.Say(ScriptedStressChild.State());
            AssertLocked(page, "The test is running. Stop it with Stop test in the panel.");
            child.Say(ScriptedStressChild.Ended(StressEndReason.TimeOver));
        }
        else
        {
            bench.Strip.StopCommand.Execute(null);
        }

        Assert.IsTrue(bench.Test.IsRunning);
        Assert.IsFalse(bench.Strip.ShowsStop);
        AssertLocked(page, StillEnding);
        Assert.IsFalse(page.CanChooseCpu);
        Assert.AreEqual(StillEnding, page.CpuHelp);
        Assert.AreEqual("Last test: CPU, 5 min", page.LastTitle);

        child.Vanish();
        AssertOpen(page);
        Assert.IsTrue(page.CanChooseCpu);
        Assert.IsNull(page.CpuHelp);
        Assert.AreEqual("Last test: CPU, 5 min", page.LastTitle);
        Assert.AreEqual(StatusTone.Neutral, page.LastTone);
        StringAssert.StartsWith(
            page.LastSentence,
            hadBegun ? "The test ran for 5 minutes." : "You stopped the test.");
    }

    /// <summary>Two sentences begin with these words themselves.</summary>
    [DataTestMethod]
    [DataRow(
        StressRefusal.Sleep,
        "The test did not start, because BladeControl was interrupted, for example by a sleep.")]
    [DataRow(
        StressRefusal.Locked,
        "The test did not start, because Windows was locked or the user was switched.")]
    [DataRow(StressRefusal.OnBattery, "The test did not start. Plug the laptop in first.")]
    public async Task ThatItDidNotStartIsSaidOnce(string reason, string spoken)
    {
        using StressBench bench = await StressBench.OpenAsync();
        PageOf(bench).StartCommand.Execute(null);
        bench.Script.Child.Say(ScriptedStressChild.Hello());
        bench.Script.Child.Say(new StressRefused(reason, null, null, null));
        Assert.AreEqual(spoken, bench.Strip.Announcement);
    }

    [TestMethod]
    public async Task WhatIsNeverPossibleIsKnownAfterThePress()
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        page.IsBoth = true;
        for (int visit = 0; visit < 2; visit++)
        {
            bench.Shell.Show(page);
            bench.Shell.Show(bench.Shell.Settings);
        }

        Assert.AreEqual(0, bench.Script.ChildrenMade, "Nobody has pressed Start test yet.");
        AssertOpen(page);
        Assert.IsTrue(page.CanChooseBoth);

        page.StartCommand.Execute(null);
        ScriptedStressChild child = bench.Script.Child;
        child.Say(ScriptedStressChild.Hello() with
        {
            NeverHere = [new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff)]
        });
        child.Say(new StressRefused(StressRefusal.GraphicsRescueOff, null, null, null));
        child.Vanish();

        Assert.IsTrue(page.IsCpu);
        Assert.IsFalse(page.IsBoth);
        Assert.IsTrue(page.CanChooseCpu);
        Assert.IsFalse(page.CanChooseGpu);
        Assert.IsFalse(page.CanChooseBoth);
        Assert.AreEqual(Rescue, page.GpuHelp);
        Assert.AreEqual(Rescue, page.BothHelp);
        Assert.AreEqual(Rescue, page.Reason);
        Assert.IsNull(page.NeverHereNote, "The sentence stands once.");
        Assert.IsNull(page.LockReason);
        Assert.IsTrue(page.StartCommand.CanExecute(null));

        // The refusal goes with another choice. That the card is grey stays, and so does its reason.
        page.Is10Minutes = true;
        AssertOpen(page);
        Assert.AreEqual(Rescue, page.NeverHereNote);
        Assert.AreEqual(1, bench.Script.ChildrenMade);

        // Nothing asks for a restart of Windows beside a load.
        child = bench.Script.Run();
        string why = Rescue[..Rescue.IndexOf(" After a change", StringComparison.Ordinal)];
        Assert.AreEqual(why, page.NeverHereNote);
        Assert.AreEqual(why, page.GpuHelp);
        Assert.AreEqual(why, page.BothHelp);
        child.Say(ScriptedStressChild.Ended(StressEndReason.TimeOver));
        child.Vanish();
        Assert.AreEqual(Rescue, page.NeverHereNote);
        Assert.AreEqual(Rescue, page.GpuHelp);
    }

    /// <summary>The card can only have been slow, or have given an error once.</summary>
    [TestMethod]
    public async Task ACardThatDidNotSuitCanBeTriedAgain()
    {
        const string noCard = "BladeControl can't put load on this graphics card.";
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        page.IsGpu = true;
        for (int press = 1; press <= 2; press++)
        {
            page.StartCommand.Execute(null);
            Assert.AreEqual(press, bench.Script.ChildrenMade);
            bench.Script.Child.Say(ScriptedStressChild.Hello() with
            {
                NeverHere = [new StressNeverHere(StressLoad.Gpu, StressRefusal.NoSuitableGraphicsCard)]
            });
            bench.Script.Child.Say(
                new StressRefused(StressRefusal.NoSuitableGraphicsCard, null, null, null));
            bench.Script.Child.Vanish();

            Assert.AreEqual(noCard, page.Reason);
            Assert.IsNull(page.LockReason);
            Assert.IsNull(page.NeverHereNote);
            Assert.IsTrue(page.IsGpu);
            Assert.IsTrue(page.CanChooseGpu);
            Assert.IsTrue(page.CanChooseBoth);
            Assert.IsTrue(page.StartCommand.CanExecute(null));
        }
    }

    [TestMethod]
    public async Task TheEndKeepsItsColourUntilTheNextTest()
    {
        using StressBench bench = await StressBench.OpenAsync();
        StressTestViewModel page = PageOf(bench);
        ScriptedStressChild child = bench.Script.Run(StressLoad.Both, 10);
        Assert.IsNull(page.LastTitle);
        child.Say(ScriptedStressChild.Ended(StressEndReason.OnBattery));
        child.Vanish();
        bench.Script.Beat(40);
        AsyncRelayCommand command = bench.Shell.FansThermal.ApplyFirmwareAutoCommand;
        command.Execute(null);
        await StressBench.DoneAsync(command);
        Assert.IsFalse(bench.Strip.IsShown);
        Assert.AreEqual("Last test: CPU and GPU, 10 min", page.LastTitle);
        Assert.AreEqual("The test was stopped, because the laptop switched to battery.", page.LastSentence);
        Assert.AreEqual(StatusTone.Warning, page.LastTone);

        bench.Test.Start(StressLoad.Cpu, 2);
        Assert.IsNull(page.LastTitle);
        Assert.IsNull(page.LastSentence);
    }

    private static StressTestViewModel PageOf(StressBench bench) =>
        bench.Shell.Stress ?? throw new InvalidOperationException("There is no place for the test.");

    private static void AssertOpen(StressTestViewModel page)
    {
        Assert.IsNull(page.Reason);
        Assert.IsNull(page.LockReason);
        Assert.IsTrue(page.StartCommand.CanExecute(null));
    }

    private static void AssertLocked(StressTestViewModel page, string reason)
    {
        Assert.AreEqual(reason, page.Reason);
        Assert.AreEqual(reason, page.LockReason);
        Assert.IsFalse(page.StartCommand.CanExecute(null));
    }

    private static async Task BringAsync(StressBench bench, string state)
    {
        FakeRuntimeUiClient client = bench.Client;
        ThermalTelemetrySampleDto sample = client.TelemetrySample;
        PerformanceStateDto laptop = client.PerformanceState;
        switch (state)
        {
            case "Offline":
                client.IsOnline = false;
                break;
            case "OldService":
                client.IsOldService = true;
                break;
            case "Emergency":
                client.Status = client.Status with
                {
                    State = "EmergencyHandoff",
                    EmergencyStatus = "Emergency handoff to Balanced + Auto completed."
                };
                break;
            case "Starting":
                client.Status = client.Status with { State = "Starting" };
                break;
            case "FansNotKnown":
                client.PerformanceState = laptop with { Mode = laptop.Mode with { Zone2FanMode = "Manual" } };
                break;
            case "NoProcessor":
                client.TelemetrySample = sample with
                {
                    CpuPackageTemperatureCelsius = RuntimeUiSampleData.Metric(null)
                };
                break;
            case "OldReadings":
                client.TelemetrySample = RuntimeUiSampleData.Telemetry(
                    timestamp: sample.Timestamp.AddSeconds(-4));
                break;
            case "NoGraphics":
                client.TelemetrySample = sample with
                {
                    GpuTemperatureCelsius = RuntimeUiSampleData.Metric(null)
                };
                break;
            case "Boost":
                client.PerformanceState = laptop with
                {
                    Mode = laptop.Mode with
                    {
                        Zone1PerformanceMode = "Custom",
                        Zone2PerformanceMode = "Custom"
                    },
                    CpuLevel = "Boost"
                };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }

        if (state is "FansNotKnown" or "Boost")
        {
            Assert.IsTrue(await bench.Connection.RefreshProfilesNowAsync(CancellationToken.None));
        }
        else
        {
            // Without a new reading, which would have every temperature again.
            await bench.Connection.PollOnceAsync(CancellationToken.None);
        }
    }
}
