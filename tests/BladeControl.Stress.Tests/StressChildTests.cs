using System.IO.Pipes;
using BladeControl.Stress.Gpu;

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
        var graphics = new PretendGraphics();
        var loads = new StressLoads(graphics);
        foreach (StressLoadKind part in new[] { StressLoadKind.Cpu, StressLoadKind.Gpu })
        {
            using IStressLoad load = loads.Create(part, dryRun: true);
            Assert.IsInstanceOfType<PretendLoad>(load);
        }

        Assert.AreEqual(0, graphics.LoadsCreated);
    }

    /// <summary>
    /// In this version every order for the card is refused, a dry run too, for one reason, and before
    /// anybody asks about the rescue or the card.
    /// </summary>
    [DataTestMethod]
    [DataRow(StressLoadKind.Gpu, false)]
    [DataRow(StressLoadKind.Gpu, true)]
    [DataRow(StressLoadKind.Both, false)]
    [DataRow(StressLoadKind.Both, true)]
    public void LoadOnTheCardIsSwitchedOff(StressLoadKind load, bool dryRun)
    {
        foreach (GraphicsRescueState rescue in Enum.GetValues<GraphicsRescueState>())
        {
            var graphics = new PretendGraphics { Rescue = rescue };
            var machine = new PretendMachine();
            machine.Signals = new MachineSignals(GraphicsRescueOff: GraphicsJoin.IsOff(rescue));
            using var child = new ChildHere(new StressLoads(graphics), machine);
            Assert.IsTrue(child.Read<ChildWord.Hello>().Said.NeverHere.Contains(
                new StressNever(StressLoadKind.Gpu, StressRefusal.GraphicsLoadOff)));

            child.Send(StressLines.Go(new StressRequest(load, TimeSpan.FromMinutes(1)), dryRun));

            Assert.AreEqual(
                new StressRefused(StressRefusal.GraphicsLoadOff),
                child.Read<ChildWord.Refused>().Said);
            child.WaitForTheEnd();
            Assert.AreEqual(0, graphics.RescueReads);
            Assert.AreEqual(0, graphics.Looks);
            Assert.AreEqual(0, graphics.LoadsCreated);
            Assert.AreEqual(0, graphics.ThermometersCreated);
            Assert.AreEqual(0, child.Turn.Taken);
        }
    }

    /// <summary>The processor's test does not hear of it.</summary>
    [TestMethod]
    public void ADryRunOnTheProcessorStartsAsBefore()
    {
        var graphics = new PretendGraphics();
        using var child = new ChildHere(new StressLoads(graphics));
        _ = child.Read<ChildWord.Hello>();

        child.Send(StressLines.Go(OneMinute, dryRun: true));
        StressState state = child.Read<ChildWord.State>().Said;
        child.Send(StressLines.Stop(StressStopRequest.User));

        Assert.AreEqual(StressEndReason.StoppedByUser, child.Read<ChildWord.Ended>().Said.Reason);
        child.WaitForTheEnd();
        Assert.IsNotNull(state.CpuStrength);
        Assert.IsNull(state.GpuStrength);
        Assert.AreEqual(0, graphics.LoadsCreated);
    }

    /// <summary>Off and not known both refuse, before anybody even looks at the card.</summary>
    [DataTestMethod]
    [DataRow(GraphicsRescueState.Off, StressLoadKind.Gpu)]
    [DataRow(GraphicsRescueState.Off, StressLoadKind.Both)]
    [DataRow(GraphicsRescueState.Unknown, StressLoadKind.Gpu)]
    [DataRow(GraphicsRescueState.Unknown, StressLoadKind.Both)]
    public void WithoutTheRescueNoLoadForTheCardIsMade(
        GraphicsRescueState rescue,
        StressLoadKind load)
    {
        var graphics = new PretendGraphics { Rescue = rescue };

        StressRefused refused = AssertRefused(graphics, load, StressRefusal.GraphicsRescueOff);

        Assert.AreEqual(WindowsGraphicsRescue.Describe(rescue), refused.Detail);
        Assert.AreEqual(0, graphics.Looks);
    }

    [TestMethod]
    public void WithoutASuitableCardNoLoadForItIsMade()
    {
        var graphics = new PretendGraphics { WhyNot = "It is not there." };

        StressRefused refused = AssertRefused(
            graphics, StressLoadKind.Gpu, StressRefusal.NoSuitableGraphicsCard);

        Assert.AreEqual("It is not there.", refused.Detail);
    }

    /// <summary>
    /// A dry run goes the whole way even where the same test with load is refused. It opens no card
    /// and makes no load for one. The cards may have been listed before the hello.
    /// </summary>
    [DataTestMethod]
    [DataRow(StressLoadKind.Gpu)]
    [DataRow(StressLoadKind.Both)]
    public void ADryRunNeedsNeitherTheRescueNorTheCard(StressLoadKind load)
    {
        foreach (GraphicsRescueState rescue in Enum.GetValues<GraphicsRescueState>())
        {
            var graphics = new PretendGraphics { Rescue = rescue, WhyNot = "It is not there." };
            var machine = new PretendMachine();
            machine.Signals = new MachineSignals(GraphicsRescueOff: GraphicsJoin.IsOff(rescue));
            using var child = new ChildHere(BehindTheSwitch(graphics), machine);
            Assert.AreEqual(1, child.Read<ChildWord.Hello>().Said.NeverHere.Count);

            child.Send(StressLines.Go(new StressRequest(load, TimeSpan.FromMinutes(1)), true));
            Assert.IsNotNull(child.Read<ChildWord.State>().Said.GpuStrength);
            child.Send(StressLines.Stop(StressStopRequest.User));

            Assert.AreEqual(
                StressEndReason.StoppedByUser, child.Read<ChildWord.Ended>().Said.Reason);
            child.WaitForTheEnd();
            Assert.AreEqual(0, graphics.LoadsCreated);
            Assert.AreEqual(0, graphics.ThermometersCreated);
        }
    }

    /// <summary>With load the guard looks at the card itself too. The load here makes none.</summary>
    [TestMethod]
    public void ARealOrderGetsTheCardsLoadAndThermometer()
    {
        var graphics = new PretendGraphics();
        using var child = new ChildHere(BehindTheSwitch(graphics));
        Assert.AreEqual(0, child.Read<ChildWord.Hello>().Said.NeverHere.Count);

        child.Send(StressLines.Go(
            new StressRequest(StressLoadKind.Gpu, TimeSpan.FromMinutes(1)), dryRun: false));
        _ = child.Read<ChildWord.State>();
        child.Send(StressLines.Stop(StressStopRequest.User));
        child.WaitForTheEnd();

        Assert.AreEqual(1, graphics.LoadsCreated);
        Assert.AreEqual(1, graphics.ThermometersCreated);
    }

    [TestMethod]
    public void OnlyARescueThatIsOnIsNotOff()
    {
        Assert.AreEqual(false, GraphicsJoin.IsOff(GraphicsRescueState.On));
        Assert.AreEqual(true, GraphicsJoin.IsOff(GraphicsRescueState.Off));
        Assert.IsNull(GraphicsJoin.IsOff(GraphicsRescueState.Unknown));
        Assert.IsNull(GraphicsJoin.IsOff((GraphicsRescueState)7));
    }

    [TestMethod]
    public void AThermometersValueCountsForLessThanThreeSeconds()
    {
        var clock = new ManualClock();
        double? celsius = 70;
        var thermometer = new GpuThermometer(
            () => celsius ?? throw new InvalidOperationException(), clock);
        Assert.IsNull(thermometer.Celsius);

        thermometer.ReadNow();
        clock.Advance(GpuThermometer.CountsFor - TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(70d, thermometer.Celsius);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.IsNull(thermometer.Celsius);

        thermometer.ReadNow();
        Assert.AreEqual(70d, thermometer.Celsius);
        celsius = null;
        thermometer.ReadNow();
        Assert.IsNull(thermometer.Celsius);
    }

    /// <summary>What counts again on the day the load comes back stays tested.</summary>
    private static StressLoads BehindTheSwitch(PretendGraphics graphics) =>
        new(graphics) { GraphicsLoadIsOff = false };

    private static StressRefused AssertRefused(
        PretendGraphics graphics,
        StressLoadKind load,
        StressRefusal reason)
    {
        using var child = new ChildHere(BehindTheSwitch(graphics));
        CollectionAssert.AreEqual(
            new[] { new StressNever(StressLoadKind.Gpu, reason) },
            child.Read<ChildWord.Hello>().Said.NeverHere.ToArray());

        child.Send(StressLines.Go(
            new StressRequest(load, TimeSpan.FromMinutes(1)), dryRun: false));

        StressRefused refused = child.Read<ChildWord.Refused>().Said;
        child.WaitForTheEnd();
        Assert.AreEqual(reason, refused.Reason);
        Assert.AreEqual(0, graphics.LoadsCreated);
        Assert.AreEqual(0, child.Turn.Taken);
        return refused;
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

    /// <summary>A graphics card that nobody can heat.</summary>
    private sealed class PretendGraphics : IGraphicsPart
    {
        private readonly GraphicsRescueState _rescue = GraphicsRescueState.On;

        public GraphicsRescueState Rescue
        {
            get
            {
                RescueReads++;
                return _rescue;
            }

            init => _rescue = value;
        }

        internal int RescueReads { get; private set; }

        internal string? WhyNot { get; init; }

        internal int Looks { get; private set; }

        internal int LoadsCreated { get; private set; }

        internal int ThermometersCreated { get; private set; }

        public string? WhyNoCard()
        {
            Looks++;
            return WhyNot;
        }

        public IStressLoad CreateLoad()
        {
            LoadsCreated++;
            return new PretendLoad(TimeProvider.System);
        }

        public IGpuThermometer CreateThermometer()
        {
            ThermometersCreated++;
            return new PretendThermometer { Celsius = 50 };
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

        internal ChildHere(IStressLoads loads, IMachineSignals? machine = null)
        {
            _input = new AnonymousPipeClientStream(PipeDirection.In, _toChild.ClientSafePipeHandle);
            _output = new AnonymousPipeClientStream(PipeDirection.Out, _fromChild.ClientSafePipeHandle);
            _reader = new StreamReader(_fromChild, StressLines.Encoding);
            AllLoads = loads;
            StressChild child = TestProcess.ChildOfASilentOwner(
                machine ?? new PretendMachine(),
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
