using BladeControl.Stress;

namespace BladeControl.Cli.Tests;

/// <summary><c>stress</c> on a stand-in for the child process, and what it says.</summary>
[TestClass]
public sealed class StressCommandTests
{
    [DataTestMethod]
    [DataRow("")]
    [DataRow("fan")]
    [DataRow("cpu gpu")]
    [DataRow("--minutes 5")]
    [DataRow("cpu --minutes")]
    [DataRow("cpu --minutes 0")]
    [DataRow("cpu --minutes 16")]
    [DataRow("cpu --minutes 2.5")]
    [DataRow("cpu --minutes 5 --minutes 5")]
    [DataRow("cpu --load 9")]
    [DataRow("cpu --load 101")]
    [DataRow("cpu --to-heat-protection")]
    public void WrongUsageStartsNothing(string line)
    {
        var desk = new Desk();

        Assert.AreEqual(2, desk.Run(line));

        Assert.AreEqual(0, desk.Starts);
        StringAssert.Contains(desk.Error.ToString(), StressCommand.Usage);
        Assert.AreEqual(string.Empty, desk.Output.ToString());
    }

    [TestMethod]
    public void HelpStartsNothing()
    {
        foreach (string line in new[] { "--help", "-h", "cpu --help" })
        {
            var desk = new Desk();
            Assert.AreEqual(0, desk.Run(line));
            Assert.AreEqual(0, desk.Starts);
            StringAssert.Contains(desk.Output.ToString(), "--dry-run");
            Assert.IsFalse(desk.Output.ToString().Contains("stress-child", StringComparison.Ordinal));
        }
    }

    /// <summary>Nothing is started or asked, and no word is about a restart or this card.</summary>
    [TestMethod]
    public void LoadOnTheGraphicsCardIsSwitchedOff()
    {
        foreach (string line in new[] { "gpu", "both", "gpu --dry-run", "BOTH --minutes 1 --dry-run" })
        {
            var desk = new Desk { GraphicsLoadIsOff = true };

            Assert.AreEqual(1, desk.Run(line), line);

            Assert.AreEqual(0, desk.Starts);
            Assert.AreEqual(0, desk.MarksRead);
            Assert.AreEqual(string.Empty, desk.Output.ToString());
            Assert.AreEqual(
                "Load on the graphics card is switched off in this version.",
                Lines(desk.Error).Single());
        }

        Assert.IsTrue(GraphicsLoadSwitch.IsOff);
    }

    [TestMethod]
    public void TheHelpOffersNoLoadOnTheGraphicsCard()
    {
        Assert.AreEqual(
            "BladeControl.Cli stress cpu [--minutes 1-15] [--load 10-100] [--dry-run]",
            StressCommand.Usage);
        var help = new Desk();
        _ = help.Run("--help");
        StringAssert.Contains(
            help.Output.ToString(), "Load on the graphics card is switched off in this version.");

        var nothing = new Desk();
        _ = nothing.Run("--minutes 5");
        Assert.AreEqual("What to put load on is missing: cpu.", Lines(nothing.Error)[0]);
    }

    [DataTestMethod]
    [DataRow("cpu", StressLoadKind.Cpu, 5, 100, false)]
    [DataRow("gpu --minutes 1 --load 10", StressLoadKind.Gpu, 1, 10, false)]
    [DataRow("BOTH --Dry-Run --load 100 --minutes 15", StressLoadKind.Both, 15, 100, true)]
    public void TheOrderIsWhatWasTyped(
        string line,
        StressLoadKind load,
        int minutes,
        int strength,
        bool dryRun)
    {
        var desk = new Desk();
        desk.Child.EndsAt(1, Ended(StressEndReason.TimeOver));

        Assert.AreEqual(0, desk.Run(line));

        (StressRequest request, bool isDry) = desk.Child.Orders.Single();
        Assert.AreEqual(load, request.Load);
        Assert.AreEqual(minutes, request.Duration.TotalMinutes);
        Assert.AreEqual(strength, request.Strength);
        Assert.AreEqual(dryRun, isDry);
        Assert.AreEqual(dryRun, desk.Output.ToString().Contains("Dry run", StringComparison.Ordinal));
        Assert.IsTrue(desk.Child.IsDisposed);
    }

    [TestMethod]
    public void ItSaysOneLineEveryFiveSecondsAndThenHowItEnded()
    {
        var desk = new Desk();
        desk.Child.Latest = new StressState(
            StressPhase.HeldBack, 60, 60, null, 100, 40, StressHeldBackBy.CpuHeat, 88.4, 61);
        desk.Child.EndsAt(21, Ended(StressEndReason.TimeOver) with { Detail = "More about it." });

        Assert.AreEqual(0, desk.Run("cpu --minutes 1"));

        string[] lines = Lines(desk.Output);
        CollectionAssert.AreEqual(
            new[]
            {
                "Stress test: CPU, 1 minute, load up to 100 %. Ctrl+C stops it.",
                "Dynamic controls the fans. Holds back at CPU 88 °C, GPU 85 °C. " +
                    "Stops at CPU 93 °C, GPU 87 °C.",
                "  time   load    CPU    GPU",
                "  0:05   60 %     88     61  held back, because the CPU is hot",
                "  0:10   60 %     88     61  held back, because the CPU is hot",
                "  0:15   60 %     88     61  held back, because the CPU is hot",
                "  0:20   60 %     88     61  held back, because the CPU is hot",
                "The test ran for 1 minute. Warmest: CPU 88 °C, GPU 61 °C.",
                "Load at the end: 60 %.",
                "More about it."
            },
            lines);
        Assert.AreEqual(string.Empty, desk.Error.ToString());
    }

    [TestMethod]
    public void ADryRunSaysInEveryLineAndAtTheEndThatThereWasNoLoad()
    {
        var desk = new Desk();
        desk.Child.Latest = new StressState(
            StressPhase.HeldBack, 60, 60, null, 100, 40, StressHeldBackBy.CpuHeat, 88.4, 61);
        desk.Child.EndsAt(11, Ended(StressEndReason.TimeOver));

        Assert.AreEqual(0, desk.Run("cpu --minutes 1 --dry-run"));

        CollectionAssert.AreEqual(
            new[]
            {
                "Dry run: everything is checked and watched, but there is no load.",
                "Dynamic controls the fans. Holds back at CPU 88 °C, GPU 85 °C. " +
                    "Stops at CPU 93 °C, GPU 87 °C.",
                "  time            load    CPU    GPU",
                "  0:05  would be  60 %     88     61  held back, because the CPU is hot",
                "  0:10  would be  60 %     88     61  held back, because the CPU is hot",
                "The test ran for 1 minute. Warmest: CPU 88 °C, GPU 61 °C.",
                "Dry run: there was no load. At the end it would be 60 %."
            },
            Lines(desk.Output)[1..]);
    }

    /// <summary>Whatever ended it, and also when its process does not go away.</summary>
    [TestMethod]
    public void NoEndOfADryRunSpeaksOfALoadThatWasThere()
    {
        foreach (StressEndReason reason in Enum.GetValues<StressEndReason>())
        {
            foreach (bool isGone in new[] { true, false })
            {
                var desk = new Desk();
                desk.Child.EndsAt(1, Ended(reason), isGone);

                int exitCode = desk.Run("cpu --dry-run");

                string[] said = Lines(exitCode == 0 ? desk.Output : desk.Error);
                Assert.AreEqual("Dry run: there was no load.", said[^1], $"{reason}");
                Assert.IsFalse(said.Any(line =>
                    line.Contains("no load any more", StringComparison.Ordinal) ||
                    line.Contains("the load has stopped", StringComparison.Ordinal)));
            }
        }
    }

    /// <summary>
    /// The registry does not say whether Windows was restarted since. Only a test that runs says
    /// it, before its first line.
    /// </summary>
    [DataTestMethod]
    [DataRow("gpu", true)]
    [DataRow("both", true)]
    [DataRow("gpu --dry-run", true)]
    [DataRow("cpu", false)]
    public void LoadOnTheGraphicsCardBeginsWithTheRestartOfWindows(string line, bool isSaid)
    {
        var desk = new Desk();
        desk.Child.Latest = new StressState(
            StressPhase.Holding, 60, null, 60, 60, 40, null, 70, 61);
        desk.Child.EndsAt(11, Ended(StressEndReason.TimeOver));
        Assert.AreEqual(0, desk.Run(line));

        string[] said = Lines(desk.Output);
        Assert.AreEqual(isSaid ? 1 : 0, said.Count(IsAboutTheRestart));
        if (isSaid)
        {
            Assert.IsTrue(
                Array.FindIndex(said, IsAboutTheRestart) <
                Array.FindIndex(said, text => text.StartsWith("  time", StringComparison.Ordinal)));
        }

        var refused = new Desk();
        refused.Child.EndsAt(1, new StressRefused(StressRefusal.OnBattery));
        Assert.AreEqual(1, refused.Run(line));
        Assert.IsFalse(Lines(refused.Output).Any(IsAboutTheRestart));

        static bool IsAboutTheRestart(string text) =>
            text.StartsWith(
                "After a change of TdrLevel, restart Windows first.", StringComparison.Ordinal);
    }

    [TestMethod]
    public void AChildThatNeverSaidHelloMayAlsoNotHaveStarted()
    {
        foreach (StressRefusal reason in
            new[] { StressRefusal.ProgramMissing, StressRefusal.OtherVersion })
        {
            Assert.AreEqual(
                "The program for the test is missing, did not start, or is another version. " +
                "Install BladeControl again.",
                StressTexts.Describe(new StressRefused(reason)));
        }
    }

    [TestMethod]
    public void ADryRunSaysInOneLineWhyARealTestWouldBeRefused()
    {
        foreach (string load in new[] { "gpu", "both", "cpu" })
        {
            foreach (string dryRun in new[] { " --dry-run", string.Empty })
            {
                var desk = new Desk();
                desk.Child.NeverHere =
                    [new StressNever(StressLoadKind.Gpu, StressRefusal.GraphicsRescueOff)];
                desk.Child.EndsAt(1, Ended(StressEndReason.TimeOver));

                Assert.AreEqual(0, desk.Run(load + dryRun));

                string[] said = Lines(desk.Output)
                    .Where(line => line.StartsWith(
                        "A real test would be refused: BladeControl puts no load on the graphics " +
                        "card here, because",
                        StringComparison.Ordinal))
                    .ToArray();
                Assert.AreEqual(load != "cpu" && dryRun.Length > 0 ? 1 : 0, said.Length);
            }
        }
    }

    /// <summary>The owner's sign of life, from the thread that the user sees working.</summary>
    [TestMethod]
    public void ItBeatsTwiceASecond()
    {
        var desk = new Desk();
        desk.Child.EndsAt(30, Ended(StressEndReason.TimeOver));

        _ = desk.Run("cpu");

        List<double> beats = desk.Child.BeatsAt;
        Assert.IsTrue(beats.Count >= 55, $"{beats.Count} beats");
        for (int index = 1; index < beats.Count; index++)
        {
            Assert.IsTrue(beats[index] - beats[index - 1] <= 0.551);
        }
    }

    [TestMethod]
    public void CtrlCStopsAtOnceAndIsAGoodEnd()
    {
        var desk = new Desk { StopAskedAt = 12 };
        desk.Child.AnswersAStop = true;

        Assert.AreEqual(0, desk.Run("cpu"));

        Assert.AreEqual(12, desk.Child.StoppedAt!.Value, 0.051);
        Assert.AreEqual(StressStopRequest.User, desk.Child.StoppedWhy);
        StringAssert.Contains(desk.Output.ToString(), "You stopped the test.");
    }

    [TestMethod]
    public void CtrlCBeforeTheOrderStartsNothing()
    {
        var early = new Desk { StopAskedAt = 0 };
        Assert.AreEqual(0, early.Run("cpu"));
        Assert.AreEqual(0, early.Starts);

        var desk = new Desk { StopAskedAt = 1 };
        desk.Child.SaysHello = false;
        Assert.AreEqual(0, desk.Run("cpu"));
        Assert.AreEqual(0, desk.Child.Orders.Count);
        Assert.IsTrue(desk.Child.IsDisposed);
        StringAssert.Contains(desk.Output.ToString(), "Nothing was started.");
    }

    [TestMethod]
    public void WithoutTheLimitsItStillAsksForTheTest()
    {
        var desk = new Desk { Marks = null };
        desk.Child.EndsAt(0, new StressRefused(StressRefusal.ServiceMissing, "No such pipe."));

        Assert.AreEqual(1, desk.Run("cpu"));

        CollectionAssert.AreEqual(
            new[]
            {
                "Not connected to the BladeControl service. The test needs it to watch the temperatures.",
                "No such pipe."
            },
            Lines(desk.Error));
    }

    [TestMethod]
    public void EveryEndHasItsExitCodeAndASentence()
    {
        foreach (StressEndReason reason in Enum.GetValues<StressEndReason>())
        {
            var desk = new Desk();
            desk.Child.EndsAt(1, Ended(reason));
            int expected = reason switch
            {
                StressEndReason.TimeOver or StressEndReason.StoppedByUser => 0,
                StressEndReason.LoadFault or StressEndReason.GuardLate or
                    StressEndReason.LoadStuck or StressEndReason.ProcessLost or
                    StressEndReason.BadOrder => 1,
                _ => 3
            };

            Assert.AreEqual(expected, desk.Run("cpu"), $"{reason}");

            string said = Lines(expected == 0 ? desk.Output : desk.Error)[expected == 0 ? 2 : 0];
            AssertSentence(said, $"{reason}");
        }
    }

    [TestMethod]
    public void EveryRefusalHasASentence()
    {
        foreach (StressRefusal reason in Enum.GetValues<StressRefusal>())
        {
            var desk = new Desk();
            desk.Child.EndsAt(0, new StressRefused(reason, null, 84.4, 80));

            Assert.AreEqual(1, desk.Run("cpu"), $"{reason}");

            AssertSentence(Lines(desk.Error).Single(), $"{reason}");
        }
    }

    [TestMethod]
    public void HeatIsToldWithItsReadings()
    {
        var hot = new Desk();
        hot.Child.EndsAt(1, Ended(StressEndReason.CpuHeat) with { CpuHighest = 94.2, LimitCelsius = 93 });
        _ = hot.Run("cpu");
        Assert.AreEqual("Too hot to go on: CPU 94 °C. The test was stopped.", Lines(hot.Error)[0]);

        var warm = new Desk();
        warm.Child.EndsAt(0, new StressRefused(StressRefusal.CpuTooWarm, null, 84.4, 80));
        _ = warm.Run("cpu");
        Assert.AreEqual("Too warm to start: CPU 84 °C, works below 80 °C.", Lines(warm.Error)[0]);
    }

    /// <summary>No sentence may promise it before Windows confirmed it.</summary>
    [TestMethod]
    public void OnlyAGoneProcessIsSaidToMakeNoLoad()
    {
        foreach (StressEndReason reason in Enum.GetValues<StressEndReason>())
        {
            var desk = new Desk();
            desk.Child.EndsAt(1, Ended(reason) with { LoadGone = false }, isGone: false);

            Assert.AreEqual(1, desk.Run("cpu"), $"{reason}");

            string said = desk.Error.ToString();
            StringAssert.Contains(
                said,
                "BladeControl can't confirm that the load has stopped. " +
                "Save your work and restart Windows.");
            Assert.IsFalse(said.Contains("no load any more", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void TheChildDoesNothingByHand()
    {
        using var error = new StringWriter();
        Assert.AreEqual(2, Program.RunStressChild([], hasOwner: false, error));
        Assert.AreEqual(2, Program.RunStressChild(["go"], hasOwner: true, error));
        Assert.AreEqual(2, Lines(error).Length);
        StringAssert.Contains(error.ToString(), "does nothing by hand");
    }

    private static StressEnded Ended(StressEndReason reason) =>
        new(reason, TimeSpan.FromSeconds(60), 60, 88, 61, null, LoadGone: true);

    private static string[] Lines(StringWriter writer) =>
        writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static void AssertSentence(string said, string about)
    {
        Assert.IsTrue(said.EndsWith('.'), $"{about}: {said}");
        Assert.IsFalse(said.Contains(about + ")", StringComparison.Ordinal), said);

        // Since the new heat rules neither is true.
        Assert.IsFalse(said.Contains("100", StringComparison.Ordinal), said);
        Assert.IsFalse(
            said.Contains("Fixed", StringComparison.Ordinal) &&
            said.Contains("lock", StringComparison.Ordinal),
            said);
    }

    /// <summary>The command with a stand-in for the child, on a clock that only it moves.</summary>
    private sealed class Desk
    {
        private readonly StandStillClock _clock = new();

        internal Desk()
        {
            Child = new PretendRun(() => _clock.Seconds);
        }

        internal PretendRun Child { get; }

        internal StressMarks? Marks { get; init; } = new(StressFans.Dynamic, 88, 85, 93, 87);

        /// <summary>Off here only for what lies behind the switch.</summary>
        internal bool GraphicsLoadIsOff { get; init; }

        internal int MarksRead { get; private set; }

        internal double StopAskedAt { get; init; } = double.MaxValue;

        internal int Starts { get; private set; }

        internal StringWriter Output { get; } = new();

        internal StringWriter Error { get; } = new();

        internal int Run(string line) => new StressCommand(
            () =>
            {
                Starts++;
                return Child;
            },
            () =>
            {
                MarksRead++;
                return Marks;
            },
            () => _clock.Seconds >= StopAskedAt,
            _clock,
            by =>
            {
                _clock.Advance(by);
                Child.PassTime();
                Assert.IsTrue(_clock.Seconds < 1200, "It does not come to an end.");
            },
            Output,
            Error)
        {
            GraphicsLoadIsOff = GraphicsLoadIsOff
        }.Run(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private sealed class StandStillClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        internal double Seconds => TimeSpan.FromTicks(_ticks).TotalSeconds;

        public override long GetTimestamp() => _ticks;

        internal void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private sealed class PretendRun(Func<double> now) : IStressRun
    {
        private readonly TaskCompletionSource<StressOutcome> _result = new();
        private double _endsAt = double.MaxValue;
        private StressOutcome? _outcome;

        public Task<StressHello?> Hello => SaysHello
            ? Task.FromResult<StressHello?>(new StressHello("test", NeverHere))
            : new TaskCompletionSource<StressHello?>().Task;

        public StressState? Latest { get; set; }

        public Task<StressOutcome> Result => _result.Task;

        internal bool SaysHello { get; set; } = true;

        internal StressNever[] NeverHere { get; set; } = [];

        internal bool AnswersAStop { get; set; }

        internal bool IsDisposed { get; private set; }

        internal double? StoppedAt { get; private set; }

        internal StressStopRequest? StoppedWhy { get; private set; }

        internal List<(StressRequest Request, bool DryRun)> Orders { get; } = [];

        internal List<double> BeatsAt { get; } = [];

        public void Go(StressRequest request, bool dryRun) => Orders.Add((request, dryRun));

        public void Beat() => BeatsAt.Add(now());

        public void Stop(StressStopRequest why)
        {
            StoppedAt = now();
            StoppedWhy = why;
            if (AnswersAStop)
            {
                EndsAt(now(), Ended(StressEndReason.StoppedByUser));
            }
        }

        public void Dispose() => IsDisposed = true;

        internal void EndsAt(double seconds, StressEnded ended, bool isGone = true)
        {
            _endsAt = seconds;
            _outcome = new StressOutcome(null, ended, isGone);
        }

        internal void EndsAt(double seconds, StressRefused refused)
        {
            _endsAt = seconds;
            _outcome = new StressOutcome(refused, null, true);
        }

        internal void PassTime()
        {
            if (now() >= _endsAt)
            {
                _ = _result.TrySetResult(_outcome!);
            }
        }
    }
}
