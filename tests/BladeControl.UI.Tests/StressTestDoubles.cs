using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>A child that says only what it is told to. It writes down every order.</summary>
internal sealed class ScriptedStressChild : IStressTestChild
{
    internal const string Version = "0.2.0-test+0123456789ab";

    private bool _isGone;

    public event Action<StressMessage>? Received;

    public event Action? Gone;

    internal List<StressOrder> Orders { get; } = [];

    internal int Kills { get; private set; }

    internal bool IsDisposed { get; private set; }

    /// <summary>False: the program is missing.</summary>
    internal bool Begins { get; init; } = true;

    /// <summary>False: Windows does not end it.</summary>
    internal bool DiesWhenKilled { get; init; }

    public string? WhyGone { get; init; }

    /// <summary>When set, it says this from within <see cref="TryBegin"/>.</summary>
    internal StressHello? SaysAtOnce { get; init; }

    internal int Beats => Orders.OfType<StressBeat>().Count();

    internal string[] Stops => [.. Orders.OfType<StressStop>().Select(stop => stop.Why)];

    public bool TryBegin()
    {
        if (SaysAtOnce is { } hello)
        {
            Say(hello);
        }

        return Begins;
    }

    public void Send(StressOrder order) => Orders.Add(order);

    public void Kill()
    {
        Kills++;
        if (DiesWhenKilled)
        {
            Vanish();
        }
    }

    public void Dispose() => IsDisposed = true;

    internal static StressHello Hello(string version = Version, int protocol = StressTest.Protocol) =>
        new(protocol, version, []);

    /// <summary>One line about a test for the CPU, as far as nothing else is given.</summary>
    internal static StressState State(
        string phase = StressPhase.Climbing,
        int strength = 40,
        int secondsLeft = 192,
        string? heldBackBy = null,
        int? cpu = 40,
        int? gpu = null) =>
        new(phase, strength, cpu, gpu, 100, secondsLeft, heldBackBy, 80, 60);

    internal static StressEnded Ended(string reason, bool loadGone = true) =>
        new(reason, 120, 100, 88, 61, null, loadGone, null);

    internal void Say(StressMessage message) => Received?.Invoke(message);

    internal void Vanish()
    {
        if (!_isGone)
        {
            _isGone = true;
            Gone?.Invoke();
        }
    }
}

/// <summary>The one test with scripted children. The newest child is <see cref="Child"/>.</summary>
internal sealed class StressScript
{
    private readonly List<ScriptedStressChild> _children = [];

    /// <param name="create">Makes a child that is not the ordinary one.</param>
    /// <param name="switchedOff">Empty for a test that puts load on the graphics card too.</param>
    internal StressScript(
        Func<ScriptedStressChild>? create = null,
        IReadOnlyList<StressNeverHere>? switchedOff = null)
    {
        Test = new StressTest(
            () =>
            {
                ScriptedStressChild child = create?.Invoke() ?? new ScriptedStressChild();
                _children.Add(child);
                return child;
            },
            ScriptedStressChild.Version,
            switchedOff);
    }

    internal StressTest Test { get; }

    internal ScriptedStressChild Child => _children[^1];

    internal int ChildrenMade => _children.Count;

    internal string? EndReason => Test.End?.Message.Reason;

    /// <summary>Starts a test and has its load running.</summary>
    internal ScriptedStressChild Run(string load = StressLoad.Cpu, int minutes = 5)
    {
        Test.Start(load, minutes);
        Child.Say(ScriptedStressChild.Hello());
        Child.Say(ScriptedStressChild.State());
        Assert.IsNotNull(Test.State);
        return Child;
    }

    internal void Beat(int times = 1)
    {
        for (int beat = 0; beat < times; beat++)
        {
            Test.Beat();
        }
    }

    /// <summary>Beats, and the child says every second how it stands, as a real one does.</summary>
    internal void BeatWithAnswers(int times)
    {
        for (int beat = 1; beat <= times; beat++)
        {
            Test.Beat();
            if (beat % 2 == 0)
            {
                Child.Say(ScriptedStressChild.State());
            }
        }
    }
}

/// <summary>The view models of the app with a scripted test, on a clock of their own.</summary>
internal sealed class StressBench : IDisposable
{
    private long _ticks = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero).UtcTicks;

    internal StressBench(bool hasTest = true, IReadOnlyList<StressNeverHere>? switchedOff = null)
    {
        Script = new StressScript(switchedOff: switchedOff);
        Connection = new RuntimeConnection(
            Client,
            new ImmediateUiDispatcher(),
            now: Now,
            ageCheckInterval: TimeSpan.FromMilliseconds(10));
        Connection.SetWindowOnScreen(true);
        Shell = new ShellViewModel(
            Connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { },
            stressTest: hasTest ? Script.Test : null);
        Panel = new CompactControlViewModel(Shell);
    }

    internal FakeRuntimeUiClient Client { get; } = new();

    internal StressScript Script { get; }

    internal StressTest Test => Script.Test;

    internal RuntimeConnection Connection { get; }

    internal ShellViewModel Shell { get; }

    internal CompactControlViewModel Panel { get; }

    internal StressStripViewModel Strip =>
        Shell.StressStrip ?? throw new InvalidOperationException("There is no test.");

    /// <summary>How many requests that change something have reached the service.</summary>
    internal int Requests => Client.PerformanceRequests.Count + Client.FanRequests.Count +
        Client.StartThermalRequests.Count + Client.StopThermalRequestCount;

    /// <param name="cooling">"Firmware", "Fixed" or "Dynamic".</param>
    /// <param name="hasTest">False for an app without a stress test.</param>
    /// <param name="switchedOff">Empty for a test that puts load on the graphics card too.</param>
    internal static async Task<StressBench> OpenAsync(
        string cooling = "Firmware",
        bool hasTest = true,
        IReadOnlyList<StressNeverHere>? switchedOff = null)
    {
        var bench = new StressBench(hasTest, switchedOff);
        if (cooling != "Firmware")
        {
            string mode = bench.Client.PerformanceState.Mode.Zone1PerformanceMode;
            var fans = new RuntimeModeDto(mode, "Manual", mode, "Manual");
            bench.Client.PerformanceState = bench.Client.PerformanceState with
            {
                Mode = fans,
                Fan1Rpm = 3400,
                Fan2Rpm = 3400
            };
            bench.Client.FanState = new FanStateDto(fans, 3400, 3400);
            bench.Client.Status = cooling == "Dynamic"
                ? RuntimeUiSampleData.Status(
                    state: "Running",
                    sessionId: Guid.NewGuid(),
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400)
                : bench.Client.Status with
                {
                    CurrentProfile = "Fan/Fixed",
                    CurrentEffectiveFanTargetRpm = 3400,
                    StopWouldHandOver = true
                };
        }

        await bench.PollAsync();
        await bench.PollAsync();
        return bench;
    }

    internal async Task PollAsync()
    {
        Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
        Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
        Client.Status = Client.Status with { LatestAuthoritativeTelemetry = Client.TelemetrySample };
        await Connection.PollOnceAsync(CancellationToken.None);
    }

    /// <summary>Until the command is over, reading the laptop again included.</summary>
    internal static Task DoneAsync(AsyncRelayCommand command) =>
        UiTestWait.UntilAsync(() => !command.IsRunning);

    public void Dispose()
    {
        // A command that a failed test left waiting must not go on after it.
        _ = Client.CommandGate?.TrySetResult();
        Panel.Dispose();
        Shell.Dispose();
    }

    private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
}
