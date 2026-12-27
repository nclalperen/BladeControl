using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;

namespace BladeControl.UI.Tests;

/// <summary>
/// The app's side of a real process. The process is the test program of the stress test, which speaks the
/// real lines and makes no load, whatever it is told. The real program is started by no test.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class StressChildProcessTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly string s_dotnet = Path.GetFullPath(Path.Combine(
        RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));

    /// <summary>What was posted to the thread of the test. It is run there, one after the other.</summary>
    private readonly BlockingCollection<Action> _posted = new();
    private readonly List<StressChildProcess> _children = [];
    private readonly List<Process> _watched = [];

    /// <summary>In order. Null is that the process is gone.</summary>
    private readonly List<StressMessage?> _said = [];
    private readonly HashSet<int> _threads = [];

    /// <summary>Called every half second of real time, as the app's timer does.</summary>
    private Action? _beat;

    [TestInitialize]
    public void OnlyOnGitHub()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Starts real processes, and does so only on GitHub.");
        }
    }

    [TestCleanup]
    public void EndWhatThisTestStarted()
    {
        foreach (StressChildProcess child in _children)
        {
            child.Dispose();
        }

        foreach (Process process in _watched)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(Patience);
            }

            process.Dispose();
        }
    }

    [TestMethod]
    public void ARealProcessIsOrderedStoppedAndGone()
    {
        using var test = new StressTest(() => Make("child"), AppVersion.Own.Whole);
        _beat = test.Beat;
        test.Start(StressLoad.Cpu, 2);
        Process process = Watch(_children.Single());

        // More than the first one: the signs of life arrive, or it would end the test.
        WaitUntil(
            () => _said.OfType<StressState>().Count() >= 5 || test.Refusal is not null || test.End is not null,
            "It says nothing of the test.");
        Assert.IsNull(test.Refusal, $"{test.Refusal}");
        Assert.IsNull(test.End, $"{test.End}");

        test.Stop(StressStopWhy.User);
        WaitUntil(() => !test.IsRunning, "It does not end.");
        Assert.IsTrue(process.HasExited);
        Assert.AreEqual(StressEndReason.StoppedByUser, test.End?.Message.Reason, $"{test.End}");
        Assert.IsTrue(test.End?.Message.LoadGone);

        Assert.IsInstanceOfType(_said[0], typeof(StressHello));
        Assert.IsTrue(_said.Take(1..^2).All(message => message is StressState), string.Join('\n', _said));
        Assert.IsInstanceOfType(_said[^2], typeof(StressEnded));
        Assert.IsNull(_said[^1]);
        Assert.AreEqual(Environment.CurrentManagedThreadId, _threads.Single());
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void KillAndDisposeEndAProgramThatHearsNothing(bool disposes)
    {
        StressChildProcess child = Begin(Make("deaf-child"));
        Process process = Watch(child);
        Assert.IsFalse(process.HasExited);
        if (disposes)
        {
            child.Dispose();
        }
        else
        {
            child.Kill();
        }

        WaitUntil(() => process.HasExited, "It is still there.");
        if (!disposes)
        {
            WaitUntil(() => _said.Count > 0, "Nobody says that it is gone.");
            Assert.IsNull(_said.Single());
        }
    }

    /// <summary>The end can come at any moment of the start, also before Windows has a process.</summary>
    [TestMethod]
    public void NothingIsLeftOfAnEndDuringTheStart()
    {
        foreach (int after in new[] { 0, 0, 1, 2, 5, 10, 20, 40, 80, 160 })
        {
            _said.Clear();
            StressChildProcess child = Begin(Make("deaf-child"));
            if (after > 0)
            {
                Thread.Sleep(after);
            }

            child.Kill();
            WaitUntil(() => _said.Count > 0, $"Nobody says that it is gone, after {after} ms.");
            Assert.IsNull(_said.Single());
            Assert.IsFalse(IsThere(child.ProcessId), $"It is still there, after {after} ms.");
        }
    }

    [TestMethod]
    public void NothingIsRaisedAfterDispose()
    {
        StressChildProcess child = Begin(Make("silent-child"));
        Process process = Watch(child, runsWhatIsPosted: false);
        var clock = Stopwatch.StartNew();
        while (_posted.Count == 0)
        {
            Assert.IsTrue(clock.Elapsed < Patience, "It never says hello.");
            Thread.Sleep(20);
        }

        // Its hello waits, and has not been said yet.
        child.Dispose();
        Assert.IsTrue(process.WaitForExit(Patience), "It is still there.");
        clock.Restart();
        WaitUntil(() => clock.Elapsed > TimeSpan.FromSeconds(1), "A second does not pass.");
        Assert.AreEqual(0, _said.Count);
    }

    [TestMethod]
    public void GoneComesOnlyAfterTheRealExit()
    {
        StressChildProcess child = Make("silent-child");
        Process? process = null;
        bool? wasThere = null;
        child.Gone += () => wasThere = !process!.WaitForExit(0);
        _ = Begin(child);
        process = Watch(child);
        WaitUntil(() => _said.Count == 1, "It never says hello.");
        child.Send(new StressGo(StressLoad.Cpu, 120, 100, DryRun: false));
        WaitUntil(() => _said.Count == 2, "It does not take the order.");
        Assert.IsInstanceOfType(_said[1], typeof(StressState));
        Assert.IsNull(wasThere);

        child.Kill();
        WaitUntil(() => wasThere is not null, "Nobody says that it is gone.");
        Assert.IsFalse(wasThere);
    }

    [TestMethod]
    public void SendDoesNotWaitForAProgramThatDoesNotRead()
    {
        StressChildProcess child = Begin(Make("deaf-child"));
        _ = Watch(child);
        var clock = Stopwatch.StartNew();
        for (int beat = 0; beat < 100_000; beat++)
        {
            child.Send(new StressBeat());
        }

        child.Send(new StressStop(StressStopWhy.User));
        Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");

        child.Kill();
        WaitUntil(() => _said.Count > 0, "Nobody says that it is gone.");
        Assert.IsNull(_said.Single());
    }

    /// <summary>It would wait for a key for ever.</summary>
    [TestMethod]
    public void ABrokenLineEndsTheProgram()
    {
        StressChildProcess child = Begin(MakeCommand("echo hello&pause"));
        WaitUntil(() => _said.Count > 0, "Nobody says that it is gone.");
        Assert.IsNull(_said.Single());
        StringAssert.StartsWith(child.WhyGone, "A line was not understood. Exit code 0x");
        Assert.IsFalse(IsThere(child.ProcessId));
    }

    /// <summary>In the character set of a console this letter is one byte, which is no UTF-8.</summary>
    [TestMethod]
    public void ALineThatIsNoTextEndsTheProgramAndGoneComes()
    {
        StressChildProcess child = Begin(MakeCommand("echo \u00E4&pause"));
        WaitUntil(() => _said.Count > 0, "Nobody says that it is gone.");
        Assert.IsNull(_said.Single());
        Assert.IsNotNull(child.WhyGone);
        Assert.IsFalse(
            child.WhyGone.StartsWith("A line was not understood.", StringComparison.Ordinal),
            "It was read as a text.");
        Assert.IsFalse(IsThere(child.ProcessId));
    }

    [TestMethod]
    public void AProgramThatEndsAtOnceSaysItsExitCode()
    {
        using var test = new StressTest(() => Make(), AppVersion.Own.Whole);
        _beat = test.Beat;
        test.Start(StressLoad.Cpu, 5);
        WaitUntil(() => !test.IsRunning, "It does not end.");
        Assert.AreEqual(StressRefusal.ProgramMissing, test.Refusal?.Reason);
        Assert.AreEqual("The output ended. Exit code 0x00000002.", test.Refusal?.Detail);
        Assert.IsNull(test.End);
    }

    /// <summary>The test program of the stress test in one of its parts, or without one.</summary>
    private StressChildProcess Make(params string[] part)
    {
        // This file runs from tests/<project>/bin/<configuration>/<framework>.
        string output = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string framework = Path.GetFileName(output);
        string configuration = Path.GetFileName(Path.GetDirectoryName(output)!);
        string program = Path.GetFullPath(Path.Combine(
            output, "..", "..", "..", "..",
            "BladeControl.Stress.Tests", "bin", configuration, framework, "BladeControl.Stress.Tests.dll"));
        Assert.IsTrue(File.Exists(program), program);
        return Make(s_dotnet, [program, .. part]);
    }

    private StressChildProcess MakeCommand(string command) =>
        Make(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/c", command]);

    private StressChildProcess Make(string program, IEnumerable<string> arguments)
    {
        var child = new StressChildProcess(program, arguments, action => _posted.Add(action));
        _children.Add(child);
        child.Received += Hear;
        child.Gone += () => Hear(null);
        return child;
    }

    private void Hear(StressMessage? message)
    {
        _said.Add(message);
        _threads.Add(Environment.CurrentManagedThreadId);
    }

    private static StressChildProcess Begin(StressChildProcess child)
    {
        Assert.IsTrue(child.TryBegin());
        return child;
    }

    /// <summary>Holds the process, so that Windows can be asked about it after its end.</summary>
    private Process Watch(StressChildProcess child, bool runsWhatIsPosted = true)
    {
        var clock = Stopwatch.StartNew();
        while (child.ProcessId is null)
        {
            Assert.IsTrue(clock.Elapsed < Patience, "Windows starts no process.");
            Thread.Sleep(5);
        }

        Process process = Process.GetProcessById(child.ProcessId.Value);
        _watched.Add(process);
        _ = process.SafeHandle;
        if (runsWhatIsPosted)
        {
            RunWhatIsPosted();
        }

        return process;
    }

    private static bool IsThere(int? id)
    {
        if (id is not { } number)
        {
            return false;
        }

        try
        {
            using Process process = Process.GetProcessById(number);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void RunWhatIsPosted()
    {
        while (_posted.TryTake(out Action? action))
        {
            action();
        }
    }

    private void WaitUntil(Func<bool> done, string otherwise)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan next = StressTimer.Interval;
        while (!done())
        {
            Assert.IsTrue(clock.Elapsed < Patience, otherwise);
            RunWhatIsPosted();
            if (_beat is not null && clock.Elapsed >= next)
            {
                _beat();
                next = clock.Elapsed + StressTimer.Interval;
            }

            Thread.Sleep(10);
        }
    }
}
