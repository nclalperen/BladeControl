using System.Diagnostics;
using System.Runtime.InteropServices;
using BladeControl.Runtime;

namespace BladeControl.Stress.Tests;

/// <summary>
/// This test program as a process of its own: the child of a stress test, or its owner. No part it
/// can play makes any load.
/// </summary>
internal static class TestProcess
{
    /// <summary>The child as it is, on a pretend service and with the load that makes none.</summary>
    internal const string Child = "child";

    /// <summary>The same with a load that never ends.</summary>
    internal const string StuckChild = "stuck-child";

    /// <summary>Hears and says nothing, not even that its input closed.</summary>
    internal const string DeafChild = "deaf-child";

    /// <summary>Takes the order, says one state and then nothing more.</summary>
    internal const string SilentChild = "silent-child";

    /// <summary>
    /// Behind the name of a child: its owner is a test that sends no sign of life. See
    /// <see cref="ChildOfASilentOwner"/>.
    /// </summary>
    internal const string WithoutBeats = "without-beats";

    /// <summary>Owns one of the children, and says which process that is.</summary>
    internal const string Owner = "owner";

    private static readonly TimeSpan BetweenBeats = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PlentyOfTime = TimeSpan.FromMinutes(1);

    /// <summary>The program that runs this assembly.</summary>
    internal static string Program { get; } = Path.GetFullPath(Path.Combine(
        RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));

    internal static string[] Arguments(params string[] part) =>
        [Path.Combine(AppContext.BaseDirectory, "BladeControl.Stress.Tests.dll"), .. part];

    /// <summary>Real processes belong on GitHub's machines, and never on somebody's laptop.</summary>
    internal static void OnlyOnGitHub()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Starts real processes, so it runs only on GitHub.");
        }
    }

    private static int Main(string[] args)
    {
        switch (args)
        {
            case [Child]:
                RunChild(new PretendLoads());
                return 0;
            case [StuckChild]:
                RunChild(new PretendLoads { AreStuck = true });
                return 0;
            case [Child, WithoutBeats]:
                RunChildOfASilentOwner(new PretendLoads());
                return 0;
            case [StuckChild, WithoutBeats]:
                RunChildOfASilentOwner(new PretendLoads { AreStuck = true });
                return 0;
            case [DeafChild]:
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case [SilentChild]:
                BeSilent();
                return 0;
            case [Owner, string child]:
                Own(child);
                return 0;
            default:
                Console.Error.WriteLine("The tests start this program.");
                return 2;
        }
    }

    /// <summary>
    /// A child for a test that sends no sign of life. Its clock is moved only by the guard's own
    /// looks, and stands still before the guard would miss a sign. What else would end it after a
    /// while has plenty of time. So nothing depends on how fast the machine is.
    /// </summary>
    internal static StressChild ChildOfASilentOwner(
        IMachineSignals machine,
        IOneStressTest oneTest,
        IStressLoads loads,
        Action endProcess)
    {
        var clock = new ManualClock();
        long began = clock.GetTimestamp();
        TimeSpan standsStillFrom = StressRules.LongestOwnerSilence - TimeSpan.FromSeconds(1);
        return new StressChild(new RealTimeService(clock), machine, oneTest, loads, endProcess)
        {
            Clock = clock,
            Wait = by =>
            {
                if (clock.GetElapsedTime(began) < standsStillFrom)
                {
                    clock.Advance(by);
                }

                Thread.Sleep(by);
            },
            LastWordWithin = PlentyOfTime,
            EndsWithin = PlentyOfTime
        };
    }

    private static void RunChildOfASilentOwner(PretendLoads loads) =>
        ChildOfASilentOwner(
            new PretendMachine(), new PretendTurn(), loads, StressChild.EndThisProcess)
        .Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

    private static void RunChild(PretendLoads loads) =>
        new StressChild(
            new RealTimeService(TimeProvider.System),
            new PretendMachine(),
            new PretendTurn(),
            loads,
            StressChild.EndThisProcess)
        .Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

    private static void BeSilent()
    {
        Console.Out.Write(StressLines.Hello(new StressHello(StressVersion.Own, [])) + "\n");
        Console.Out.Flush();
        string? line;
        do
        {
            line = Console.In.ReadLine();
            if (line is null)
            {
                return;
            }
        }
        while (StressLines.ReadOwner(line) is not OwnerWord.Go);

        Console.Out.Write(StressLines.State(new StressState(
            StressPhase.Climbing, 0, 0, null, 100, 60, null, 60, 50)) + "\n");
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    private static void Own(string child)
    {
        using StressOwner owner = StressOwner.Start(Program, Arguments(child), StressVersion.Own);
        bool isOrdered = false;
        bool isTold = false;
        while (!owner.Result.IsCompleted)
        {
            if (!isOrdered && owner.Hello.IsCompleted)
            {
                isOrdered = true;
                owner.Go(new StressRequest(StressLoadKind.Cpu, TimeSpan.FromMinutes(1)), dryRun: true);
            }

            if (!isTold && (owner.Latest is not null || child == DeafChild))
            {
                isTold = true;
                Console.WriteLine(owner.ProcessId);
            }

            owner.Beat();
            Thread.Sleep(BetweenBeats);
        }
    }
}

/// <summary>A child process with nothing between it and the test: no job, and nobody who ends it.</summary>
internal sealed class RawProcess : IDisposable
{
    private static readonly TimeSpan ALineWithin = TimeSpan.FromSeconds(30);

    internal RawProcess(params string[] part)
        : this(TestProcess.Program, TestProcess.Arguments(part))
    {
    }

    private RawProcess(string program, string[] arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = StressLines.Encoding,
            StandardOutputEncoding = StressLines.Encoding
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process = Process.Start(start)!;
    }

    internal Process Process { get; }

    internal void Send(string line)
    {
        Process.StandardInput.Write(line + "\n");
        Process.StandardInput.Flush();
    }

    internal string? ReadLine()
    {
        Task<string?> line = Process.StandardOutput.ReadLineAsync();
        Assert.IsTrue(line.Wait(ALineWithin), "The process said nothing.");
        return line.Result;
    }

    /// <summary>Reads until the child says something of this kind.</summary>
    internal T ReadUntil<T>()
        where T : ChildWord
    {
        while (true)
        {
            string? line = ReadLine();
            Assert.IsNotNull(line, $"It ended without {typeof(T).Name}.");
            if (StressLines.ReadChild(line) is T word)
            {
                return word;
            }
        }
    }

    public void Dispose()
    {
        if (!Process.HasExited)
        {
            Process.Kill();
        }

        Process.Dispose();
    }
}

/// <summary>A service whose readings go on with a clock. Dynamic runs, and nothing gets warm.</summary>
internal sealed class RealTimeService(TimeProvider clock) : IStressService
{
    private static readonly TimeSpan BetweenReadings = TimeSpan.FromMilliseconds(500);

    private readonly long _since = clock.GetTimestamp();

    public Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken)
    {
        double reading = Math.Floor(clock.GetElapsedTime(_since) / BetweenReadings);
        return Task.FromResult(
            new ServiceAnswer(Answers.Dynamic, Answers.Reading(60, 50, reading)));
    }

    public Task<PerformanceInForce?> LookAtPerformanceAsync(CancellationToken cancellationToken) =>
        Task.FromResult<PerformanceInForce?>(Answers.BalancedMode);

    public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<HandoverLimits?>(Answers.Balanced);
}

/// <summary>Gives out loads that make none, and remembers what was asked of it.</summary>
internal sealed class PretendLoads : IStressLoads
{
    internal bool AreStuck { get; init; }

    /// <summary>Whether the tests themselves run in this process, which has to end one day.</summary>
    internal bool IsInThisProcess { get; init; }

    internal List<(StressLoadKind Part, bool DryRun)> Created { get; } = [];

    public StressRefused? WhyNever(StressLoadKind part) => null;

    public IStressLoad Create(StressLoadKind part, bool dryRun)
    {
        Created.Add((part, dryRun));
        return AreStuck ? new StuckLoad(IsInThisProcess) : new PretendLoad(TimeProvider.System);
    }

    public IGpuThermometer? CreateGpuThermometer() => null;

    /// <summary>
    /// Works on whatever it is told. Its thread only sleeps, and keeps its process from ending in
    /// good order.
    /// </summary>
    private sealed class StuckLoad(bool isBackground) : IStressLoad
    {
        private long _looks;

        public StressLoadReport Report => new(TimeSpan.Zero, ++_looks, null);

        public string? WhyNotPossible() => null;

        public void Start(TimeSpan deadline) =>
            new Thread(() => Thread.Sleep(Timeout.Infinite))
            {
                IsBackground = isBackground
            }.Start();

        public void Allow(int strength)
        {
        }

        public void RequestStop()
        {
        }

        public bool WaitUntilGone(TimeSpan atMost)
        {
            Thread.Sleep(atMost);
            return false;
        }

        public void Dispose()
        {
        }
    }
}
