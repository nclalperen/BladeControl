using BladeControl.UI.Stress;

namespace BladeControl.UI.Tests;

/// <summary>From the press on Start to the moment when the process is gone for certain.</summary>
[TestClass]
public sealed class StressTestSessionTests
{
    [DataTestMethod]
    [DataRow(StressTest.Protocol, ScriptedStressChild.Version, true)]
    [DataRow(StressTest.Protocol + 1, ScriptedStressChild.Version, false)]
    [DataRow(StressTest.Protocol, "0.2.0-test+ba9876543210", false)]
    public void GoIsSentOnlyAfterTheRightHello(int protocol, string version, bool isRight)
    {
        var script = new StressScript();
        script.Test.Start(StressLoad.Both, 10);
        script.Beat(3);
        Assert.IsTrue(script.Test.IsStarting);
        Assert.AreEqual(0, script.Child.Orders.Count, "Not even a beat before the hello.");

        script.Child.Say(ScriptedStressChild.Hello(version, protocol));

        if (isRight)
        {
            Assert.AreEqual(new StressGo("Both", 600, 100, false), script.Child.Orders.Single());
            Assert.AreEqual(0, script.Child.Kills);
        }
        else
        {
            Assert.AreEqual(0, script.Child.Orders.Count);
            Assert.AreEqual(1, script.Child.Kills);
            Assert.AreEqual(StressRefusal.OtherVersion, script.Test.Refusal?.Reason);
        }
    }

    [TestMethod]
    public void AChildThatAnswersAtOnceIsNotForgotten()
    {
        var script = new StressScript(() => new ScriptedStressChild
        {
            SaysAtOnce = ScriptedStressChild.Hello()
        });
        script.Test.Start(StressLoad.Cpu, 2);
        Assert.AreEqual(new StressGo("Cpu", 120, 100, false), script.Child.Orders.Single());
        script.Child.Say(ScriptedStressChild.State());
        Assert.IsFalse(script.Test.IsStarting);
    }

    [TestMethod]
    public void AMissingProgramIsARefusal()
    {
        var script = new StressScript(() => new ScriptedStressChild { Begins = false });
        script.Test.Start(StressLoad.Cpu, 5);
        Assert.AreEqual(StressRefusal.ProgramMissing, script.Test.Refusal?.Reason);
        Assert.IsFalse(script.Test.IsRunning);
        Assert.IsFalse(script.Test.NeedsBeat);
    }

    [TestMethod]
    public void EveryBeatSendsOneBeat()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        for (int beat = 1; beat <= 5; beat++)
        {
            script.Beat();
            Assert.AreEqual(beat, child.Beats);
        }
    }

    /// <summary>Hours can lie between two beats. Nobody counts them.</summary>
    [TestMethod]
    public void ALateTickSendsNoMore()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Beat(5);
        Thread.Sleep(1600);
        Assert.AreEqual(5, child.Beats);
        child.Say(ScriptedStressChild.State());
        script.Beat();
        Assert.AreEqual(6, child.Beats);
        Assert.AreEqual(0, child.Kills);
    }

    [TestMethod]
    public void TheTestStopsAfterFiveSecondsOutOfSight()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Test.SetWindowOnScreen(false);
        script.BeatWithAnswers(9);
        Assert.AreEqual(0, child.Stops.Length);
        script.Beat();
        CollectionAssert.AreEqual(new[] { StressStopWhy.Hidden }, child.Stops);
        child.Say(ScriptedStressChild.Ended(StressEndReason.Hidden));
        Assert.AreEqual(StressEndReason.Hidden, script.EndReason);
    }

    [TestMethod]
    public void ChangingTheWindowDoesNotStopIt()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        for (int change = 0; change < 4; change++)
        {
            script.Test.SetWindowOnScreen(false);
            script.BeatWithAnswers(8);
            script.Test.SetWindowOnScreen(true);
            script.BeatWithAnswers(2);
        }

        Assert.AreEqual(0, child.Stops.Length);
        Assert.IsTrue(script.Test.IsRunning);
    }

    [DataTestMethod]
    [DataRow(StressStopWhy.User, 6)]
    [DataRow(StressStopWhy.ModeChange, 4)]
    public void AStopThatIsNotAnsweredKills(string why, int beats)
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Test.Stop(why);
        script.BeatWithAnswers(beats - 1);
        Assert.AreEqual(0, child.Kills);
        Assert.IsTrue(script.Test.IsStopping);
        script.Beat();
        Assert.AreEqual(1, child.Kills);
        Assert.AreEqual(beats, child.Beats, "It is told until the end that the app is there.");
    }

    [TestMethod]
    public void SilenceKills()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Beat(5);
        child.Say(ScriptedStressChild.State());
        script.Beat(5);
        Assert.AreEqual(0, child.Kills);
        script.Beat();
        Assert.AreEqual(1, child.Kills);
        child.Vanish();
        Assert.AreEqual(StressEndReason.ProcessLost, script.EndReason);
    }

    [TestMethod]
    public void AKillThatIsNotConfirmedIsSaidInRed()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Beat(6);
        Assert.AreEqual(1, child.Kills);
        script.Beat();
        Assert.IsFalse(script.Test.CannotConfirm);
        script.Beat();
        Assert.IsTrue(script.Test.CannotConfirm);
        Assert.IsNull(script.Test.End, "Nobody knows that it has ended.");

        script.Beat(100);
        Assert.IsTrue(script.Test.CannotConfirm);
        Assert.IsTrue(script.Test.NeedsBeat);
    }

    [TestMethod]
    public void AGoneProcessTakesTheRedSentenceBack()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        child.Say(ScriptedStressChild.Ended(StressEndReason.TimeOver, loadGone: false));
        Assert.AreEqual(1, child.Kills, "At once.");
        Assert.IsNull(script.Test.End);
        Assert.IsTrue(script.Test.IsStopping);
        script.Beat(2);
        Assert.IsTrue(script.Test.CannotConfirm);

        child.Vanish();
        Assert.IsFalse(script.Test.CannotConfirm);
        Assert.IsFalse(script.Test.IsRunning);
        Assert.AreEqual(StressEndReason.TimeOver, script.EndReason);
        Assert.IsTrue(child.IsDisposed);
    }

    [TestMethod]
    public void OnlyTheFirstStopCounts()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Test.Stop(StressStopWhy.User);
        script.Test.Stop(StressStopWhy.User);
        script.Test.Stop(StressStopWhy.Hidden);
        script.Test.SetWindowOnScreen(false);
        script.BeatWithAnswers(5);
        CollectionAssert.AreEqual(new[] { StressStopWhy.User }, child.Stops);
    }

    [TestMethod]
    public void StopBeforeGoMakesNoLoad()
    {
        var script = new StressScript();
        script.Test.Start(StressLoad.Cpu, 5);
        script.Test.Stop(StressStopWhy.User);
        Assert.AreEqual(1, script.Child.Kills);

        // Its hello was on the way already.
        script.Child.Say(ScriptedStressChild.Hello());
        script.Beat();
        Assert.AreEqual(0, script.Child.Orders.Count);
    }

    [DataTestMethod]
    [DataRow(StressStopWhy.User, StressEndReason.StoppedByUser)]
    [DataRow(StressStopWhy.Hidden, StressEndReason.Hidden)]
    [DataRow(StressStopWhy.ModeChange, StressEndReason.ModeChanged)]
    [DataRow(StressStopWhy.SignOut, StressEndReason.SignOut)]
    public void AStopBeforeGoSaysItsOwnReason(string why, string reason)
    {
        var script = new StressScript(() => new ScriptedStressChild { DiesWhenKilled = true });
        script.Test.Start(StressLoad.Cpu, 5);
        script.Test.Stop(why);
        Assert.AreEqual(reason, script.EndReason);
        Assert.IsNull(script.Test.Refusal);
        Assert.IsFalse(script.Test.IsRunning);
    }

    /// <summary>
    /// The child says that the load is gone. Whether that holds after an error is known only once the
    /// process is gone too.
    /// </summary>
    [TestMethod]
    public void NoLoadAnyMoreIsSaidOnlyWhenTheProcessIsGone()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        child.Say(ScriptedStressChild.Ended(StressEndReason.LoadFault));
        script.Beat(5);
        Assert.IsNull(script.Test.End);
        Assert.IsTrue(script.Test.IsStopping);
        Assert.AreEqual(0, child.Kills);

        script.Beat();
        Assert.AreEqual(1, child.Kills);
        script.Beat(2);
        Assert.IsTrue(script.Test.CannotConfirm);
        child.Vanish();
        Assert.AreEqual(StressEndReason.LoadFault, script.EndReason);
    }

    /// <summary>Its load is gone by its own word, so nothing more is said when the process lingers.</summary>
    [TestMethod]
    public void AnOrdinaryEndIsSaidAtOnceAndAProcessThatLingersIsKilledQuietly()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        child.Say(ScriptedStressChild.Ended(StressEndReason.TimeOver));
        Assert.AreEqual(StressEndReason.TimeOver, script.EndReason);
        Assert.IsTrue(script.Test.IsRunning, "Nothing else starts beside it.");
        script.Beat(5);
        Assert.AreEqual(0, child.Kills);
        script.Beat();
        Assert.AreEqual(1, child.Kills);
        script.Beat(10);
        Assert.IsFalse(script.Test.CannotConfirm);
        Assert.AreEqual(0, child.Beats, "It has ended, so nobody tells it anything.");
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AChildThatNeverAnswersIsARefusal(bool saysHello)
    {
        var script = new StressScript(() => new ScriptedStressChild { DiesWhenKilled = true });
        script.Test.Start(StressLoad.Cpu, 5);
        if (saysHello)
        {
            script.Child.Say(ScriptedStressChild.Hello());
        }

        script.Beat(19);
        Assert.IsNull(script.Test.Refusal);
        script.Beat();
        Assert.AreEqual(StressTest.NoAnswer, script.Test.Refusal?.Reason);
        Assert.IsNull(script.Test.End);
    }

    [TestMethod]
    public void AProcessThatIsGoneBeforeTheFirstStateIsARefusal()
    {
        var script = new StressScript();
        script.Test.Start(StressLoad.Cpu, 5);
        script.Child.Say(ScriptedStressChild.Hello());
        script.Child.Vanish();
        Assert.AreEqual(StressTest.NoAnswer, script.Test.Refusal?.Reason);
        Assert.IsNull(script.Test.End);
    }

    /// <summary>The guard waits for two new readings first, and the hello can take its time too.</summary>
    [TestMethod]
    public void TheFirstAnswerMayTakeTenSecondsAfterGo()
    {
        var script = new StressScript();
        script.Test.Start(StressLoad.Cpu, 5);
        script.Beat(19);
        script.Child.Say(ScriptedStressChild.Hello());
        script.Beat(19);
        script.Child.Say(ScriptedStressChild.State());
        Assert.AreEqual(0, script.Child.Kills);
        script.Beat(5);
        Assert.AreEqual(0, script.Child.Kills);
        script.Beat();
        Assert.AreEqual(1, script.Child.Kills, "From the first line on three seconds count.");
    }

    [TestMethod]
    public void NothingStartsWhileTheLoadIsNotConfirmedGone()
    {
        var script = new StressScript();
        ScriptedStressChild child = script.Run();
        script.Test.Start(StressLoad.Gpu, 2);
        Assert.AreEqual(1, script.ChildrenMade, "While one runs.");
        Assert.AreEqual(StressLoad.Cpu, script.Test.Load);

        script.Beat(8);
        Assert.IsTrue(script.Test.CannotConfirm);
        script.Test.Start(StressLoad.Gpu, 2);
        script.Test.AskWhatIsPossible();
        Assert.AreEqual(1, script.ChildrenMade);
        Assert.IsTrue(script.Test.CannotConfirm);

        child.Vanish();
        script.Test.Start(StressLoad.Gpu, 2);
        Assert.AreEqual(2, script.ChildrenMade);
        Assert.IsNull(script.Test.End);
    }

    [TestMethod]
    public void AskingWhatIsPossibleNeverStartsALoad()
    {
        var never = new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff);
        var script = new StressScript();
        script.Test.AskWhatIsPossible();
        ScriptedStressChild asked = script.Child;
        Assert.IsFalse(script.Test.IsRunning);
        script.Beat(3);
        asked.Say(ScriptedStressChild.Hello() with { NeverHere = [never] });

        Assert.AreEqual(0, asked.Orders.Count);
        Assert.IsTrue(asked.IsDisposed);
        Assert.IsFalse(script.Test.NeedsBeat);
        Assert.AreEqual(never, script.Test.NeverHere?.Single());
        Assert.IsNull(script.Test.End);
        Assert.IsNull(script.Test.Refusal);

        // A start does not wait for the answer.
        script.Test.AskWhatIsPossible();
        asked = script.Child;
        script.Test.Start(StressLoad.Cpu, 5);
        Assert.IsTrue(asked.IsDisposed);
        Assert.AreNotSame(asked, script.Child);
        asked.Say(ScriptedStressChild.Hello());
        Assert.AreEqual(0, script.Child.Orders.Count);
        Assert.IsTrue(script.Test.IsStarting);
    }

    [TestMethod]
    public void AChildThatIsOnlyAskedAndSaysNothingDoesNotStay()
    {
        var script = new StressScript();
        script.Test.AskWhatIsPossible();
        script.Beat(19);
        Assert.IsFalse(script.Child.IsDisposed);
        script.Beat();
        Assert.IsTrue(script.Child.IsDisposed);
        Assert.IsNull(script.Test.Refusal);
        Assert.IsFalse(script.Test.NeedsBeat);
    }

    /// <summary>The story of the design preview, second by second as far as it says something new.</summary>
    [DataTestMethod]
    [DataRow(StressLoad.Cpu, 88.0, 61.0)]
    [DataRow(StressLoad.Gpu, 61.0, 74.0)]
    [DataRow(StressLoad.Both, 88.0, 74.0)]
    public void TheMadeUpTestRunsItsStory(string load, double cpuHighest, double gpuHighest)
    {
        using var test = new StressTest(
            () => new MadeUpStressTest { Version = ScriptedStressChild.Version },
            ScriptedStressChild.Version);
        test.Start(load, 2);
        AssertAt(StressPhase.Climbing, 7, 7, 120);
        Beat(26);
        AssertAt(StressPhase.Climbing, 60, 60, 107);
        Beat(1);
        AssertAt(StressPhase.HeldBack, 47, load == StressLoad.Both ? 60 : 47, 107);
        Assert.AreEqual(
            load == StressLoad.Gpu ? StressHeldBy.GpuHeat : StressHeldBy.CpuHeat,
            test.State?.HeldBackBy);
        Beat(30);
        AssertAt(StressPhase.Climbing, 53, load == StressLoad.Both ? 60 : 53, 92);
        Beat(21);
        AssertAt(StressPhase.Holding, 100, 100, 81);
        Beat(161);
        Assert.IsNull(test.End);
        Beat(1);
        Assert.AreEqual(
            new StressEnded(
                StressEndReason.TimeOver, 120, 100, cpuHighest, gpuHighest, null, true, null),
            test.End?.Message);
        Assert.IsFalse(test.IsRunning);

        void Beat(int times)
        {
            for (int beat = 0; beat < times; beat++)
            {
                test.Beat();
            }
        }

        void AssertAt(string phase, int cpu, int gpu, int secondsLeft)
        {
            StressState state = test.State ?? throw new AssertFailedException("Nothing was said.");
            Assert.AreEqual(phase, state.Phase);
            Assert.AreEqual(load == StressLoad.Gpu ? null : (int?)cpu, state.CpuStrength);
            Assert.AreEqual(load == StressLoad.Cpu ? null : (int?)gpu, state.GpuStrength);
            Assert.AreEqual(secondsLeft, state.SecondsLeft);
        }
    }

    [TestMethod]
    public void TheMadeUpTestStopsWithinASecond()
    {
        using var test = new StressTest(
            () => new MadeUpStressTest { Version = ScriptedStressChild.Version },
            ScriptedStressChild.Version);
        test.Start(StressLoad.Cpu, 5);
        test.Beat();
        test.Stop(StressStopWhy.User);
        Assert.AreEqual(StressPhase.Stopping, test.State?.Phase);
        test.Beat();
        Assert.IsNull(test.End);
        test.Beat();
        Assert.AreEqual(StressEndReason.StoppedByUser, test.End?.Message.Reason);
        Assert.IsFalse(test.IsRunning);
    }
}
