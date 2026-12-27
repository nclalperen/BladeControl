using System.Diagnostics;

namespace BladeControl.Stress.Tests;

/// <summary>The child as a real process, and what is left of it in every bad case.</summary>
/// <remarks>
/// None of them makes load. The times are written down, and the limits are wide, because GitHub's
/// machines are sometimes slow.
/// </remarks>
[TestClass]
public sealed class StressProcessTests
{
    private static readonly TimeSpan GoneAtTheLatest = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OverAtTheLatest = TimeSpan.FromSeconds(60);
    private static readonly StressRequest OneMinute =
        new(StressLoadKind.Cpu, TimeSpan.FromMinutes(1));

    public required TestContext TestContext { get; set; }

    [TestInitialize]
    public void OnlyOnGitHub() => TestProcess.OnlyOnGitHub();

    [TestMethod]
    public void TheOwnerOrdersATestHearsOfItAndStopsIt()
    {
        using StressOwner owner = Start(TestProcess.Child);
        Beat(owner, () => owner.Hello.IsCompleted);
        Assert.IsNotNull(owner.Hello.Result, Outcome(owner));
        Assert.AreEqual(StressVersion.Own, owner.Hello.Result.Version);
        Assert.IsNull(owner.Latest);

        owner.Go(OneMinute, dryRun: true);
        Beat(owner, () => owner.Latest is { Strength: > 0 });
        var watch = Stopwatch.StartNew();
        owner.Stop(StressStopRequest.User);
        Beat(owner, () => owner.Result.IsCompleted);
        TestContext.WriteLine($"From the stop to the end: {watch.Elapsed.TotalSeconds:0.000} s");

        StressOutcome outcome = owner.Result.Result;
        Assert.IsNull(outcome.Refused, $"{outcome.Refused}");
        Assert.AreEqual(StressEndReason.StoppedByUser, outcome.Ended!.Reason);
        Assert.IsTrue(outcome.Ended.LoadGone);
        Assert.IsTrue(outcome.IsGone);
        Assert.AreEqual("Slowest temperature reading: 0.40 s.", outcome.Ended.Detail);
    }

    /// <summary>
    /// E14. The deaf one never hears that its input closed, so only the job can end it.
    /// </summary>
    [DataTestMethod]
    [DataRow(TestProcess.Child)]
    [DataRow(TestProcess.DeafChild)]
    [DataRow(TestProcess.StuckChild)]
    public void WhenTheOwnerIsKilledTheChildIsGone(string part)
    {
        using var owner = new RawProcess(TestProcess.Owner, part);
        int id = int.Parse(owner.ReadLine()!, System.Globalization.CultureInfo.InvariantCulture);
        using Process child = Process.GetProcessById(id);
        try
        {
            // Opened now, so that no other process can be meant later.
            _ = child.SafeHandle;
            Assert.IsFalse(child.HasExited);

            var watch = Stopwatch.StartNew();
            owner.Process.Kill();
            Assert.IsTrue(child.WaitForExit(GoneAtTheLatest), "The child outlived its owner.");
            TestContext.WriteLine($"{part}: gone after {watch.Elapsed.TotalSeconds:0.000} s");
        }
        finally
        {
            End(child);
        }
    }

    /// <summary>Without the job, before the order and after it.</summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WhenItsInputClosesTheChildEnds(bool isOrdered)
    {
        using var child = new RawProcess(TestProcess.Child, TestProcess.WithoutBeats);
        _ = child.ReadUntil<ChildWord.Hello>();
        if (isOrdered)
        {
            child.Send(StressLines.Go(OneMinute, dryRun: true));
            _ = child.ReadUntil<ChildWord.State>();
        }

        var watch = Stopwatch.StartNew();
        child.Process.StandardInput.Close();
        Assert.IsTrue(child.Process.WaitForExit(GoneAtTheLatest), "The child stayed.");
        TestContext.WriteLine(
            $"ordered: {isOrdered}, gone after {watch.Elapsed.TotalSeconds:0.000} s");
    }

    /// <summary>E18. Nobody but the child itself ends it here.</summary>
    [TestMethod]
    public void ALoadThatNeverStopsEndsItsOwnProcess()
    {
        using var child = new RawProcess(TestProcess.StuckChild, TestProcess.WithoutBeats);
        _ = child.ReadUntil<ChildWord.Hello>();
        child.Send(StressLines.Go(OneMinute, dryRun: true));
        _ = child.ReadUntil<ChildWord.State>();

        var watch = Stopwatch.StartNew();
        child.Send(StressLines.Stop(StressStopRequest.User));
        StressEnded ended = child.ReadUntil<ChildWord.Ended>().Said;
        TestContext.WriteLine($"Last word after {watch.Elapsed.TotalSeconds:0.000} s");
        Assert.IsTrue(child.Process.WaitForExit(GoneAtTheLatest), "The process stayed.");
        TestContext.WriteLine($"Gone after {watch.Elapsed.TotalSeconds:0.000} s");

        Assert.AreEqual(StressEndReason.StoppedByUser, ended.Reason);
        Assert.IsFalse(ended.LoadGone);
        Assert.IsNull(child.ReadLine(), "Something came after the last word.");
    }

    [TestMethod]
    public void TheOwnerEndsAChildThatFallsSilent()
    {
        using StressOwner owner = Start(TestProcess.SilentChild);
        Beat(owner, () => owner.Hello.IsCompleted);
        owner.Go(OneMinute, dryRun: true);
        Beat(owner, () => owner.Latest is not null);
        var watch = Stopwatch.StartNew();
        Beat(owner, () => owner.Result.IsCompleted);
        TestContext.WriteLine($"Ended after {watch.Elapsed.TotalSeconds:0.000} s of silence");

        StressOutcome outcome = owner.Result.Result;
        Assert.AreEqual(StressEndReason.ProcessLost, outcome.Ended!.Reason);
        Assert.IsTrue(outcome.IsGone);
        Assert.IsTrue(watch.Elapsed > TimeSpan.FromSeconds(2), "It did not wait.");
    }

    /// <summary>R11.</summary>
    [TestMethod]
    public void AnotherVersionAndAMissingProgramAreRefusedWithoutAnOrder()
    {
        using StressOwner other = StressOwner.Start(
            TestProcess.Program, TestProcess.Arguments(TestProcess.Child), "0.0.1+other");
        Beat(other, () => other.Result.IsCompleted);
        Assert.AreEqual(StressRefusal.OtherVersion, other.Result.Result.Refused!.Reason);
        Assert.IsNull(other.Hello.Result);
        Assert.IsTrue(other.Result.Result.IsGone);

        using StressOwner missing = StressOwner.Start(
            Path.Combine(AppContext.BaseDirectory, "NoSuchProgram.exe"), [], StressVersion.Own);
        Assert.IsTrue(missing.Result.IsCompleted);
        Assert.AreEqual(StressRefusal.ProgramMissing, missing.Result.Result.Refused!.Reason);
    }

    private static StressOwner Start(string part) =>
        StressOwner.Start(TestProcess.Program, TestProcess.Arguments(part), StressVersion.Own);

    private static void Beat(StressOwner owner, Func<bool> until)
    {
        var watch = Stopwatch.StartNew();
        while (!until())
        {
            Assert.IsTrue(watch.Elapsed < OverAtTheLatest, "It never came.");
            Assert.IsFalse(
                owner.Result.IsCompleted && !until(), $"It ended early: {Outcome(owner)}");
            owner.Beat();
            Thread.Sleep(50);
        }
    }

    private static string Outcome(StressOwner owner) =>
        owner.Result.IsCompleted ? $"{owner.Result.Result}" : "not yet";

    private static void End(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }
    }
}
