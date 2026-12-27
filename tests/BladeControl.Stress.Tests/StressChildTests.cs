using System.IO.Pipes;

namespace BladeControl.Stress.Tests;

/// <summary>What the child does with the lines of its owner, inside this process.</summary>
[TestClass]
public sealed class StressChildTests
{
    private static readonly TimeSpan OverAtTheLatest = TimeSpan.FromSeconds(30);
    private static readonly StressRequest OneMinute =
        new(StressLoadKind.Cpu, TimeSpan.FromMinutes(1));

    /// <summary>Neither the load nor the turn is taken for a child that is only asked who it is.</summary>
    [TestMethod]
    public void WithoutAnOrderItOnlySaysWhoItIsAndEndsWithItsInput()
    {
        using var child = new ChildHere(new PretendLoads());

        StressHello hello = child.Read<ChildWord.Hello>().Said;
        child.Send(StressLines.Beat());
        child.CloseInput();
        child.WaitForTheEnd();

        Assert.AreEqual(StressVersion.Own, hello.Version);
        Assert.AreEqual(0, hello.NeverHere.Count);
        Assert.AreEqual(0, child.Loads.Created.Count);
        Assert.AreEqual(0, child.Turn.Taken);
    }

    [DataTestMethod]
    [DataRow("nonsense")]
    [DataRow("")]
    [DataRow("[]")]
    [DataRow("""{"type":"later"}""")]
    [DataRow("""{"type":"go"}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":59,"strength":100,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":901,"strength":100,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":60,"strength":9,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":60,"strength":101,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"cpu","seconds":60,"strength":100,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"0","seconds":60,"strength":100,"dryRun":true}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":60,"strength":100}""")]
    [DataRow("""{"type":"go","load":"Cpu","seconds":60,"strength":100,"dryRun":"no"}""")]
    [DataRow("""{"type":"stop","why":"Tired"}""")]
    public void ALineThatIsNotUnderstoodEndsItWithoutLoad(string line)
    {
        using var child = new ChildHere(new PretendLoads());
        _ = child.Read<ChildWord.Hello>();

        child.Send(line);

        Assert.AreEqual(StressEndReason.BadOrder, child.Read<ChildWord.Ended>().Said.Reason);
        child.WaitForTheEnd();
        Assert.AreEqual(0, child.Loads.Created.Count);
    }

    [TestMethod]
    public void ALineThatIsTooLongIsNotUnderstood()
    {
        using var child = new ChildHere(new PretendLoads());
        _ = child.Read<ChildWord.Hello>();

        child.Send(StressLines.Beat() + new string(' ', StressLines.LongestLine));

        Assert.AreEqual(StressEndReason.BadOrder, child.Read<ChildWord.Ended>().Said.Reason);
        child.WaitForTheEnd();
    }

    /// <summary>Every word of the owner, right after the order.</summary>
    [DataTestMethod]
    [DataRow("User", "StoppedByUser")]
    [DataRow("Hidden", "Hidden")]
    [DataRow("ModeChange", "ModeChanged")]
    [DataRow("SignOut", "SignOut")]
    public void AStopEndsTheTestForItsReason(string why, string reason)
    {
        using var child = new ChildHere(new PretendLoads());
        _ = child.Read<ChildWord.Hello>();
        child.Send(StressLines.Go(OneMinute, dryRun: true));
        _ = child.Read<ChildWord.State>();

        child.Send($$"""{"type":"stop","why":"{{why}}","unknown":1}""");

        StressEnded ended = child.Read<ChildWord.Ended>().Said;
        child.WaitForTheEnd();
        Assert.AreEqual(reason, ended.Reason.ToString());
        Assert.IsTrue(ended.LoadGone);
        Assert.IsFalse(child.WasEndedHard);
        Assert.AreEqual(1, child.Turn.Taken);
        Assert.AreEqual(1, child.Turn.GivenBack);
    }

    /// <summary>A second order is no order.</summary>
    [TestMethod]
    public void OneChildRunsOneTest()
    {
        using var child = new ChildHere(new PretendLoads());
        _ = child.Read<ChildWord.Hello>();
        child.Send(StressLines.Go(OneMinute, dryRun: true));
        _ = child.Read<ChildWord.State>();

        child.Send(StressLines.Go(OneMinute, dryRun: true));

        Assert.AreEqual(StressEndReason.BadOrder, child.Read<ChildWord.Ended>().Said.Reason);
        child.WaitForTheEnd();
    }

    [TestMethod]
    public void AnotherTestIsRefused()
    {
        using var child = new ChildHere(new PretendLoads());
        child.Turn.IsTakenByAnother = true;
        _ = child.Read<ChildWord.Hello>();

        child.Send(StressLines.Go(OneMinute, dryRun: true));

        Assert.AreEqual(
            StressRefusal.AlreadyRunning, child.Read<ChildWord.Refused>().Said.Reason);
        child.WaitForTheEnd();
    }

    [TestMethod]
    public void ALoadThatNeverStopsEndsTheProcessAfterItsLastWord()
    {
        using var child = new ChildHere(new PretendLoads { AreStuck = true, IsInThisProcess = true });
        _ = child.Read<ChildWord.Hello>();
        child.Send(StressLines.Go(OneMinute, dryRun: true));
        _ = child.Read<ChildWord.State>();

        child.Send(StressLines.Stop(StressStopRequest.User));

        StressEnded ended = child.Read<ChildWord.Ended>().Said;
        child.WaitForTheEnd();
        Assert.AreEqual(StressEndReason.StoppedByUser, ended.Reason);
        Assert.IsFalse(ended.LoadGone);
        Assert.IsTrue(child.WasEndedHard);
    }

    /// <summary>The order says whether it is a dry run, and only the order.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheLoadIsMadeAsOrdered(bool dryRun)
    {
        using var child = new ChildHere(new PretendLoads());
        _ = child.Read<ChildWord.Hello>();
        child.Send(StressLines.Go(
            new StressRequest(StressLoadKind.Cpu, TimeSpan.FromMinutes(1), 10), dryRun));
        Assert.AreEqual(10, child.Read<ChildWord.State>().Said.WantedStrength);
        child.Send(StressLines.Stop(StressStopRequest.User));
        child.WaitForTheEnd();

        CollectionAssert.AreEqual(
            new[] { (StressLoadKind.Cpu, dryRun) }, child.Loads.Created);
    }

    /// <summary>"Done when" 4, at the only place that makes a load.</summary>
    [TestMethod]
    public void ADryRunOnlyGetsTheLoadThatMakesNone()
    {
        var loads = new StressLoads();
        foreach (StressLoadKind part in new[] { StressLoadKind.Cpu, StressLoadKind.Gpu })
        {
            using IStressLoad load = loads.Create(part, dryRun: true);
            Assert.IsInstanceOfType<PretendLoad>(load);
        }
    }

    /// <summary>
    /// Until the load on the graphics card joins, a dry run is refused as well. The join has to
    /// change this test.
    /// </summary>
    [TestMethod]
    public void WithoutItsLoadTheGraphicsCardIsRefused()
    {
        var loads = new StressLoads();
        Assert.AreEqual(
            StressRefusal.NoSuitableGraphicsCard, loads.WhyNever(StressLoadKind.Gpu)!.Reason);
        Assert.ThrowsException<NotSupportedException>(
            () => loads.Create(StressLoadKind.Gpu, dryRun: false));
        Assert.IsNull(GraphicsJoin.IsRescueOff());

        foreach (StressLoadKind load in new[] { StressLoadKind.Gpu, StressLoadKind.Both })
        {
            using var child = new ChildHere(loads);
            StressHello hello = child.Read<ChildWord.Hello>().Said;
            CollectionAssert.Contains(
                hello.NeverHere.ToArray(),
                new StressNever(StressLoadKind.Gpu, StressRefusal.NoSuitableGraphicsCard));
            child.Send(StressLines.Go(new StressRequest(load, TimeSpan.FromMinutes(1)), true));
            Assert.AreEqual(
                StressRefusal.NoSuitableGraphicsCard,
                child.Read<ChildWord.Refused>().Said.Reason);
            child.WaitForTheEnd();
            Assert.AreEqual(0, child.Turn.Taken);
        }
    }

    /// <summary>What nobody could find out about the rescue speaks against the load.</summary>
    [TestMethod]
    public void AnUnknownGraphicsRescueRefusesLoadOnTheGraphicsCardOnly()
    {
        foreach (bool? isOff in new bool?[] { null, true })
        {
            Assert.AreEqual(StressRefusal.GraphicsRescueOff, Run(StressLoadKind.Gpu, isOff));
            Assert.AreEqual(StressRefusal.GraphicsRescueOff, Run(StressLoadKind.Both, isOff));
            Assert.IsNull(Run(StressLoadKind.Cpu, isOff));
        }

        Assert.IsNull(Run(StressLoadKind.Gpu, false));

        static StressRefusal? Run(StressLoadKind load, bool? isOff)
        {
            var world = new PretendWorld();
            world.Machine.Signals = new MachineSignals(GraphicsRescueOff: isOff);
            return world.Run(load).Refused?.Reason;
        }
    }

    /// <summary>The child on a thread of this process, with pipes as its input and output.</summary>
    private sealed class ChildHere : IDisposable
    {
        private readonly AnonymousPipeServerStream _toChild = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _fromChild = new(PipeDirection.In);
        private readonly AnonymousPipeClientStream _input;
        private readonly AnonymousPipeClientStream _output;
        private readonly StreamReader _reader;
        private readonly Task _run;
        private volatile bool _wasEndedHard;

        internal ChildHere(IStressLoads loads)
        {
            _input = new AnonymousPipeClientStream(PipeDirection.In, _toChild.ClientSafePipeHandle);
            _output = new AnonymousPipeClientStream(PipeDirection.Out, _fromChild.ClientSafePipeHandle);
            _reader = new StreamReader(_fromChild, StressLines.Encoding);
            AllLoads = loads;
            var child = new StressChild(
                new RealTimeService(),
                new PretendMachine(),
                Turn,
                loads,
                () => _wasEndedHard = true);
            _run = Task.Factory.StartNew(
                () => child.Run(_input, _output),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        internal PretendTurn Turn { get; } = new();

        internal PretendLoads Loads => (PretendLoads)AllLoads;

        internal bool WasEndedHard => _wasEndedHard;

        private IStressLoads AllLoads { get; }

        internal void Send(string line)
        {
            _toChild.Write(StressLines.Encoding.GetBytes(line + "\n"));
            _toChild.Flush();
        }

        internal void CloseInput() => _toChild.Dispose();

        internal T Read<T>()
            where T : ChildWord
        {
            while (true)
            {
                Task<string?> line = _reader.ReadLineAsync();
                Assert.IsTrue(line.Wait(OverAtTheLatest), "The child said nothing.");
                Assert.IsNotNull(line.Result, $"It ended without {typeof(T).Name}.");
                Assert.IsTrue(line.Result.Length <= StressLines.LongestLine);
                if (StressLines.ReadChild(line.Result) is T word)
                {
                    return word;
                }
            }
        }

        internal void WaitForTheEnd() =>
            Assert.IsTrue(_run.Wait(OverAtTheLatest), "The child does not come to an end.");

        public void Dispose()
        {
            _toChild.Dispose();
            _ = _run.Wait(OverAtTheLatest);
            _output.Dispose();
            _fromChild.Dispose();
        }
    }
}
