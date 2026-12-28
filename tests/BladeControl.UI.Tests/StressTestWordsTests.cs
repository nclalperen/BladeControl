using System.Reflection;
using BladeControl.Runtime;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>Every fixed word of the child has its sentence, and no sentence says what is not true.</summary>
[TestClass]
public sealed class StressTestWordsTests
{
    private const string FromTheFuture = "AWordFromTheFuture";

    private const string UnknownEnd = "The test ended because of an error. There is no load any more.";

    private const string UnknownRefusal = "The test can't start right now.";

    /// <summary>With 93 °C as the limit, 88 °C and 61 °C as the warmest, and Dynamic at the start.</summary>
    private static readonly Dictionary<string, (string Sentence, StatusTone Tone)> s_ends = new()
    {
        [StressEndReason.TimeOver] =
            ("The test ran for 5 minutes. Warmest: CPU 88 °C, GPU 61 °C.", StatusTone.Neutral),
        [StressEndReason.StoppedByUser] =
            ("You stopped the test. Warmest: CPU 88 °C, GPU 61 °C.", StatusTone.Neutral),
        [StressEndReason.ModeChanged] =
            ("The test was stopped for a change of the performance or the cooling.",
                StatusTone.Neutral),
        [StressEndReason.FanControlEnded] =
            ("The test was stopped, because Dynamic ended.", StatusTone.Neutral),
        [StressEndReason.CpuHeat] =
            ("Too hot to go on: CPU 93 °C. The test was stopped.", StatusTone.Warning),
        [StressEndReason.GpuHeat] =
            ("Too hot to go on: GPU 93 °C. The test was stopped.", StatusTone.Warning),
        [StressEndReason.Emergency] =
            ("The test was stopped by an emergency.", StatusTone.Neutral),
        [StressEndReason.Fault] = ("The test was stopped by a fault.", StatusTone.Neutral),
        [StressEndReason.NoContact] =
            ("The test was stopped, because the BladeControl service did not answer.",
                StatusTone.Warning),
        [StressEndReason.NoReadings] =
            ("The test was stopped, because there were no new temperatures.", StatusTone.Warning),
        [StressEndReason.SlowReadings] =
            ("The test was stopped, because reading the temperatures took too long.",
                StatusTone.Warning),
        [StressEndReason.OnBattery] =
            ("The test was stopped, because the laptop switched to battery.", StatusTone.Warning),
        [StressEndReason.Sleep] =
            ("The test was stopped, because BladeControl was interrupted, for example by a sleep.",
                StatusTone.Warning),
        [StressEndReason.Locked] =
            ("The test was stopped, because Windows was locked or the user was switched.",
                StatusTone.Warning),
        [StressEndReason.SignOut] =
            ("The test was stopped, because you signed out of Windows.", StatusTone.Warning),
        [StressEndReason.OwnerSilent] =
            ("The test was stopped, because BladeControl did not respond for a moment.",
                StatusTone.Warning),
        [StressEndReason.Hidden] =
            ("The test was stopped, because no BladeControl window was on the screen.",
                StatusTone.Warning),
        [StressEndReason.LoadFault] =
            ("The load reported an error, so the test was stopped. There is no load any more.",
                StatusTone.Danger),
        [StressEndReason.GuardLate] = (UnknownEnd, StatusTone.Danger),
        [StressEndReason.LoadStuck] = (UnknownEnd, StatusTone.Danger),
        [StressEndReason.BadOrder] = (UnknownEnd, StatusTone.Danger),
        [StressEndReason.ProcessLost] = (UnknownEnd, StatusTone.Danger)
    };

    /// <summary>
    /// With 84 °C read where it has to be below 80 °C, in an emergency, and while the app itself has a
    /// service.
    /// </summary>
    private static readonly Dictionary<string, string> s_refusals = new()
    {
        [StressRefusal.ServiceMissing] = "The service does not answer right now.",
        [StressRefusal.ServiceTooOld] =
            "The service is another version. Restart Windows. If this stays, install BladeControl again.",
        [StressRefusal.Emergency] =
            "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.",
        [StressRefusal.Fault] =
            "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.",
        [StressRefusal.Busy] =
            "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.",
        [StressRefusal.FixedUnwatched] =
            "BladeControl can't confirm who controls the fans. Choose Firmware first.",
        [StressRefusal.NoReadings] = "BladeControl can't read the temperatures right now.",
        [StressRefusal.CpuTooWarm] = "Too warm to start: CPU 84 °C, works below 80 °C.",
        [StressRefusal.GpuTooWarm] = "Too warm to start: GPU 84 °C, works below 80 °C.",
        [StressRefusal.OnBattery] = "Plug the laptop in first.",
        [StressRefusal.AlreadyRunning] = "A stress test is already running.",
        [StressRefusal.NoSuitableProcessor] = "BladeControl can't put load on this processor.",
        [StressRefusal.NoSuitableGraphicsCard] =
            "BladeControl can't put load on this graphics card.",
        [StressRefusal.GraphicsRescueOff] =
            "BladeControl puts no load on the graphics card here, because it is not sure that Windows " +
            "would free the card if it hangs.",
        [StressRefusal.GraphicsLoadOff] =
            "Load on the graphics card is switched off in this version.",
        [StressRefusal.CpuBoost] =
            "The test does not run with CPU Boost. Apply another CPU level first.",
        [StressRefusal.Sleep] =
            "The test did not start, because BladeControl was interrupted, for example by a sleep.",
        [StressRefusal.Locked] =
            "The test did not start, because Windows was locked or the user was switched.",
        [StressRefusal.ProgramMissing] =
            "The program for the test is missing, did not start, or is another version. " +
            "Install BladeControl again.",
        [StressRefusal.OtherVersion] =
            "The program for the test is missing, did not start, or is another version. " +
            "Install BladeControl again."
    };

    [TestMethod]
    public async Task EveryWordOfTheMessagesHasItsSentence()
    {
        string[] reasons = WordsOf(typeof(StressEndReason));
        CollectionAssert.AreEquivalent(reasons, s_ends.Keys.ToArray());
        foreach (string reason in reasons)
        {
            StressTestEnd end = End(reason);
            Assert.AreEqual(Unbroken(s_ends[reason].Sentence), StressTestWords.Ended(end));
            Assert.AreEqual(s_ends[reason].Tone, StressTestWords.ToneOf(end), reason);
            Assert.AreEqual(
                s_ends[reason].Sentence.Contains("no load any more", StringComparison.Ordinal),
                StressTestWords.SaysThereIsNoLoad(reason),
                reason);
        }

        using StressBench bench = await InAnEmergencyAsync();
        string[] refusals = WordsOf(typeof(StressRefusal));
        CollectionAssert.AreEquivalent(refusals, s_refusals.Keys.ToArray());
        foreach (string reason in refusals)
        {
            Assert.AreEqual(
                Unbroken(s_refusals[reason]),
                StressTestWords.WhyNot(new StressRefused(reason, 84, 80, null), bench.Connection));
        }

        CollectionAssert.AreEquivalent(
            new[] { "Climbing", "Holding", "HeldBack", "Stopping" },
            WordsOf(typeof(StressPhase)));
        Assert.AreEqual("At 40 %, still climbing.", Detail(StressPhase.Climbing));
        Assert.AreEqual("At full strength.", Detail(StressPhase.Holding));
        Assert.AreEqual("At 40 %. Held back for now.", Detail(StressPhase.HeldBack));
        Assert.AreEqual("Stopping the test.", Detail(StressPhase.Stopping));

        var causes = new Dictionary<string, string>
        {
            [StressHeldBy.CpuHeat] = "the CPU is hot",
            [StressHeldBy.GpuHeat] = "the GPU is hot",
            [StressHeldBy.SlowReading] = "readings are slow"
        };
        CollectionAssert.AreEquivalent(WordsOf(typeof(StressHeldBy)), causes.Keys.ToArray());
        foreach ((string word, string cause) in causes)
        {
            Assert.AreEqual(
                $"At 40 %. Held back, because {cause}.",
                Detail(StressPhase.HeldBack, word));
            Assert.AreEqual(
                $"Stress test held back, because {cause}.",
                StressTestWords.HeldBack(
                    ScriptedStressChild.State(StressPhase.HeldBack, heldBackBy: word)));
        }

        var loads = new Dictionary<string, string>
        {
            [StressLoad.Cpu] = "CPU",
            [StressLoad.Gpu] = "GPU",
            [StressLoad.Both] = "CPU and GPU"
        };
        CollectionAssert.AreEquivalent(WordsOf(typeof(StressLoad)), loads.Keys.ToArray());
        foreach ((string load, string name) in loads)
        {
            Assert.AreEqual($"Stress test, {name}", StressTestWords.Title(load, null));
            Assert.AreEqual(
                $"Stress test, {name}: 3:12 left",
                StressTestWords.Title(load, ScriptedStressChild.State()));
            Assert.AreEqual(
                $"Stress test started: {name}, 5 minutes.",
                StressTestWords.Started(load, 5));
        }
    }

    [TestMethod]
    public async Task AnUnknownWordHasOneToo()
    {
        StressTestEnd end = End(FromTheFuture);
        Assert.AreEqual(UnknownEnd, StressTestWords.Ended(end));
        Assert.AreEqual(StatusTone.Danger, StressTestWords.ToneOf(end));
        Assert.IsTrue(StressTestWords.SaysThereIsNoLoad(FromTheFuture));

        using StressBench bench = await StressBench.OpenAsync();
        foreach (string word in new[] { FromTheFuture, StressTest.NoAnswer, StressRefusal.Busy })
        {
            // With nothing in the way by the app's own word, "busy" is over already.
            Assert.AreEqual(
                UnknownRefusal,
                StressTestWords.WhyNot(new StressRefused(word, null, null, null), bench.Connection));
        }

        Assert.AreEqual("At 40 %.", Detail(FromTheFuture));
        Assert.AreEqual("At 40 %. Held back for now.", Detail(StressPhase.HeldBack, FromTheFuture));
        Assert.AreEqual(
            "Stress test held back.",
            StressTestWords.HeldBack(
                ScriptedStressChild.State(StressPhase.HeldBack, heldBackBy: FromTheFuture)));
    }

    /// <summary>What a child does not know is left out. No sentence has a hole.</summary>
    [TestMethod]
    public async Task ANumberThatIsMissingIsLeftOut()
    {
        StressEnded nothing = new(StressEndReason.TimeOver, 1, 1, null, null, null, true, null);
        Assert.AreEqual("The test ran for 5 minutes.", Say(nothing));
        Assert.AreEqual(
            Unbroken("The test ran for 5 minutes. Warmest: GPU 70 °C."),
            Say(nothing with { GpuHighest = 70.4 }));
        Assert.AreEqual(
            "Too hot to go on. The test was stopped.",
            Say(nothing with { Reason = StressEndReason.CpuHeat }));
        Assert.AreEqual(
            "The test was stopped, because Fixed ended.",
            Say(nothing with { Reason = StressEndReason.FanControlEnded }, "Fixed"));
        Assert.AreEqual(
            "The test was stopped, because fan control ended.",
            Say(nothing with { Reason = StressEndReason.FanControlEnded }));

        using StressBench bench = await StressBench.OpenAsync();
        Assert.AreEqual(
            "Too warm to start. Wait until the laptop is cooler.",
            StressTestWords.WhyNot(
                new StressRefused(StressRefusal.GpuTooWarm, null, null, null),
                bench.Connection));

        static string Say(StressEnded message, string? fanControl = null) =>
            StressTestWords.Ended(new StressTestEnd("Cpu", 5, message, false, fanControl));
    }

    [DataTestMethod]
    [DataRow(StressPhase.HeldBack, StressHeldBy.GpuHeat, 100, 47, 47)]
    [DataRow(StressPhase.HeldBack, StressHeldBy.CpuHeat, 100, 47, 100)]
    [DataRow(StressPhase.HeldBack, StressHeldBy.CpuHeat, 47, 100, 47)]
    [DataRow(StressPhase.HeldBack, StressHeldBy.SlowReading, 100, 47, 47)]
    [DataRow(StressPhase.Climbing, null, 100, 47, 47)]
    [DataRow(StressPhase.Climbing, null, 47, 100, 47)]
    [DataRow(StressPhase.HeldBack, StressHeldBy.GpuHeat, 47, null, 100)]
    [DataRow(StressPhase.Climbing, null, null, 47, 100)]
    public void TheNumberBelongsToTheChipThatIsNamed(
        string phase,
        string? heldBackBy,
        int? cpu,
        int? gpu,
        int shown)
    {
        StressState state = ScriptedStressChild.State(
            phase, strength: 100, heldBackBy: heldBackBy, cpu: cpu, gpu: gpu);
        StringAssert.StartsWith(StressTestWords.Detail(state), $"At {shown} %");
    }

    /// <summary>
    /// Since 26 December one reading of 100 °C is no emergency, and heat that ends Fixed takes nothing
    /// away for good.
    /// </summary>
    [TestMethod]
    public async Task NoSentenceSaysWhatIsNotTrue()
    {
        using StressBench bench = await StressBench.OpenAsync();
        string[] sentences =
        [
            StressTestWords.CannotConfirm,
            StressTestWords.Starting,
            StressTestWords.Stopping,
            .. WordsOf(typeof(StressEndReason)).Select(word => StressTestWords.Ended(End(word))),
            .. WordsOf(typeof(StressRefusal)).Select(word => StressTestWords.WhyNot(
                new StressRefused(word, 84, 80, null), bench.Connection)),
            .. WordsOf(typeof(StressPhase)).Select(word => Detail(word)),
            .. WordsOf(typeof(StressHeldBy)).Select(word => Detail(StressPhase.HeldBack, word))
        ];
        Assert.IsTrue(sentences.Length > 45, $"Only {sentences.Length} sentences.");
        foreach (string sentence in sentences)
        {
            StringAssert.EndsWith(sentence, ".");
            foreach (string untrue in new[] { "both are hot", "locks", "always", "100" })
            {
                Assert.IsFalse(
                    sentence.Contains(untrue, StringComparison.OrdinalIgnoreCase),
                    $"\"{untrue}\" in: {sentence}");
            }
        }
    }

    /// <summary>What is known before the press. The first that fits is said.</summary>
    [TestMethod]
    public async Task WhatLocksTheButtonIsSaidInItsOrder()
    {
        using (var connecting = new StressBench())
        {
            Assert.AreEqual("Connecting to the BladeControl service.", Why(connecting));
            connecting.Client.IsOnline = false;
            await connecting.PollAsync();
            Assert.AreEqual(
                "Not connected to the BladeControl service. " +
                    "The test needs it to watch the temperatures.",
                Why(connecting));
            Assert.AreEqual(
                Why(connecting),
                StressTestWords.WhyNot(
                    new StressRefused(StressRefusal.ServiceMissing, null, null, null),
                    connecting.Connection));
        }

        using StressBench bench = await StressBench.OpenAsync(switchedOff: []);
        Assert.IsNull(Why(bench));

        bench.Client.IsOldService = true;
        await bench.PollAsync();
        Assert.AreEqual(s_refusals[StressRefusal.ServiceTooOld], Why(bench));
        bench.Client.IsOldService = false;

        PerformanceStateDto before = bench.Client.PerformanceState;
        bench.Client.PerformanceState = before with
        {
            Mode = new RuntimeModeDto("Custom", "Auto", "Custom", "Auto"),
            CpuLevel = "Boost"
        };
        await bench.PollAsync();
        Assert.IsTrue(await bench.Connection.RefreshProfilesNowAsync(CancellationToken.None));
        Assert.AreEqual(s_refusals[StressRefusal.CpuBoost], Why(bench));
        Assert.AreEqual(s_refusals[StressRefusal.CpuBoost], Why(bench, StressLoad.Both));
        Assert.IsNull(Why(bench, StressLoad.Gpu), "The CPU gets no load then.");

        bench.Test.Start(StressLoad.Gpu, 5);
        bench.Script.Child.Say(ScriptedStressChild.Hello() with
        {
            NeverHere = [new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff)]
        });
        bench.Script.Child.Say(new StressRefused(StressRefusal.GraphicsRescueOff, null, null, null));
        bench.Script.Child.Vanish();
        Assert.AreEqual(
            s_refusals[StressRefusal.GraphicsRescueOff] +
                " After a change of the Windows setting TdrLevel, restart Windows before you test.",
            Why(bench, StressLoad.Gpu));
        Assert.IsFalse(
            bench.Strip.Announcement?.Contains("TdrLevel", StringComparison.Ordinal),
            "That is said only where the choices are.");
        Assert.AreEqual(s_refusals[StressRefusal.CpuBoost], Why(bench, StressLoad.Both));

        _ = bench.Script.Run();
        Assert.AreEqual("The test is running. Stop it with Stop test in the panel.", Why(bench));
        bench.Script.Beat(10);
        Assert.AreEqual(StressTestWords.CannotConfirm, Why(bench));

        static string? Why(StressBench bench, string load = StressLoad.Cpu) =>
            StressTestWords.WhyLocked(bench.Test, bench.Connection, load);
    }

    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    public async Task FanControlDoesNotLockTheButton(string cooling)
    {
        using StressBench bench = await StressBench.OpenAsync(cooling, switchedOff: []);
        Assert.IsNull(StressTestWords.WhyLocked(bench.Test, bench.Connection, StressLoad.Both));

        // And what was on at the start is what has ended.
        bench.Script.Run().Say(ScriptedStressChild.Ended(StressEndReason.FanControlEnded));
        Assert.AreEqual($"The test was stopped, because {cooling} ended.", bench.Strip.Title);
    }

    private static async Task<StressBench> InAnEmergencyAsync()
    {
        StressBench bench = await StressBench.OpenAsync();
        bench.Client.Status = bench.Client.Status with
        {
            State = "EmergencyHandoff",
            EmergencyStatus = "Emergency handoff to Balanced + Auto completed."
        };
        await bench.PollAsync();
        return bench;
    }

    private static StressTestEnd End(string reason) => new(
        StressLoad.Cpu,
        5,
        new StressEnded(reason, 300, 100, 88, 61, 93, true, null),
        false,
        "Dynamic");

    private static string Detail(string phase, string? heldBackBy = null) =>
        StressTestWords.Detail(ScriptedStressChild.State(phase, heldBackBy: heldBackBy));

    /// <summary>No line ends between a number and its unit.</summary>
    private static string Unbroken(string sentence) =>
        sentence.Replace(" °C", "\u00A0°C", StringComparison.Ordinal);

    private static string[] WordsOf(Type words) =>
    [
        .. words.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
    ];
}
