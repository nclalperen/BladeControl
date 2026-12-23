using System.Globalization;
using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What the event list says about sleep: the times in which the service did not run, and what
/// Windows told it. Both are only written down.
/// </summary>
[TestClass]
public sealed class StandstillReportTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 17, 0, 0, 0, TimeSpan.Zero);

    // --- When the service did not run ----------------------------------------------------------

    [TestMethod]
    public async Task OneStandstillGivesOneLineOnceFiveSecondsHavePassed()
    {
        await using Rig rig = new();
        rig.Clock.Advance(Seconds(10));
        rig.Clock.Pause(TimeSpan.FromMinutes(2));

        rig.Clock.Advance(Seconds(5));
        Assert.AreEqual(0, rig.Lines.Count, "Another one may still follow.");
        rig.Clock.Advance(Seconds(60));

        Assert.AreEqual(
            $"BladeControl did not run for 2 min, from {At(10)} to {At(130)}.",
            rig.Lines.Single());
    }

    [TestMethod]
    public async Task ANightInSlicesGivesOneLine()
    {
        await using Rig rig = new();
        rig.Clock.Advance(Seconds(10));
        rig.Clock.Nap(Seconds(1), Seconds(29));
        await rig.Clock.DelayAsync(TimeSpan.FromHours(8), CancellationToken.None);
        Assert.AreEqual(0, rig.Lines.Count, "The night is not over.");

        rig.StayAwake();
        rig.Clock.Advance(Seconds(60));

        Assert.AreEqual(
            $"BladeControl did not run 960 times, from {At(11)} to {At(28810)}: " +
            "7 h 44 min together, 29 s at the longest.",
            rig.Lines.Single());
    }

    [DataTestMethod]
    [DataRow(1.9, false)]
    [DataRow(2.0, true)]
    public async Task OnlyTwoSecondsOrMoreAreWrittenDown(double seconds, bool expected)
    {
        await using Rig rig = new();
        rig.Clock.Advance(Seconds(10));
        rig.Clock.Pause(Seconds(seconds));
        rig.Clock.Advance(Seconds(60));

        Assert.AreEqual(expected ? 1 : 0, rig.Lines.Count, rig.Describe());
        Assert.IsTrue(!expected || rig.Lines[0].Contains("for 2.0 s"), rig.Describe());
    }

    [TestMethod]
    public async Task ManyShortOnesDoNotAddUpToALine()
    {
        await using Rig rig = new();
        rig.Clock.Nap(Seconds(1), Seconds(1.9));
        await rig.Clock.DelayAsync(TimeSpan.FromMinutes(10), CancellationToken.None);
        rig.StayAwake();
        rig.Clock.Advance(Seconds(60));

        Assert.AreEqual(0, rig.Lines.Count, rig.Describe());
    }

    [TestMethod]
    public async Task TwoThatAreFarApartGiveTwoLines()
    {
        await using Rig rig = new();
        rig.Clock.Advance(Seconds(10));
        rig.Clock.Pause(Seconds(3));
        rig.Clock.Advance(Seconds(20));
        rig.Clock.Pause(Seconds(40));
        rig.Clock.Advance(Seconds(20));

        Assert.AreEqual(2, rig.Lines.Count, rig.Describe());
        StringAssert.StartsWith(rig.Lines[0], "BladeControl did not run for 3.0 s, ");
        StringAssert.StartsWith(rig.Lines[1], "BladeControl did not run for 40 s, ");
    }

    [TestMethod]
    public async Task WorkThatTakesLongIsNoStandstill()
    {
        await using Rig rig = new();
        rig.Clock.Advance(TimeSpan.FromHours(8));

        Assert.AreEqual(0, rig.Lines.Count, rig.Describe());
    }

    // --- Only written down ---------------------------------------------------------------------

    [TestMethod]
    public async Task ALineTouchesNeitherTheFansNorTheState()
    {
        await using Rig rig = new();
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(
            FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000))).Succeeded);
        int calls = rig.Hardware.Operations.Count;
        RuntimeState state = rig.Runtime.State;

        rig.Runtime.NotePowerNotice("a notice");
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        rig.Clock.Advance(Seconds(20));

        Assert.AreEqual(2, rig.Lines.Count, rig.Describe());
        Assert.AreEqual(calls, rig.Hardware.Operations.Count);
        Assert.AreEqual(state, rig.Runtime.State);
        Assert.IsNull(rig.Runtime.GetStatus().LastFailureReason);
        Assert.IsTrue(rig.Hardware.ModeState.IsOwnedManual, "Fixed still holds the fans.");
    }

    [TestMethod]
    public async Task ANoticeDoesNotWaitForARunningCommand()
    {
        await using Rig rig = new();
        using var inside = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        rig.Telemetry.BeforeRead = _ =>
        {
            inside.Set();
            _ = goOn.Wait(Seconds(60));
        };
        Task command = Task.Run(() => rig.Runtime.QualifyThermalOwnership());
        try
        {
            Assert.IsTrue(inside.Wait(Seconds(30)), "The command has not begun.");

            await Task.Run(() => rig.Runtime.NotePowerNotice("a notice")).WaitAsync(Seconds(30));

            Assert.AreEqual("a notice", rig.Lines.Single());
            Assert.IsFalse(command.IsCompleted);
        }
        finally
        {
            goOn.Set();
            await command;
        }
    }

    [TestMethod]
    public async Task AListenerThatFailsStopsNeitherTheNoticeNorTheBeat()
    {
        await using Rig rig = new();
        int failures = 0;
        rig.Runtime.EventPublished += _ =>
        {
            failures++;
            throw new InvalidOperationException("injected");
        };

        rig.Runtime.NotePowerNotice("a notice");
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        rig.Clock.Advance(Seconds(20));
        rig.Clock.Pause(TimeSpan.FromMinutes(3));
        rig.Clock.Advance(Seconds(20));

        Assert.AreEqual(3, failures);
        Assert.AreEqual(3, rig.Lines.Count, rig.Describe());
        Assert.AreEqual(1, rig.Clock.BeatsRunning);
    }

    [TestMethod]
    public async Task ANoticeAfterTheEndIsNoError()
    {
        Rig rig = new();
        await rig.DisposeAsync();

        rig.Runtime.NotePowerNotice("a late notice");

        Assert.AreEqual("a late notice", rig.Lines.Single());
        Assert.AreEqual(0, rig.Clock.BeatsRunning);
    }

    // --- The app and the command line ----------------------------------------------------------

    /// <summary>Both read the list this way, and print the kind and the message.</summary>
    [TestMethod]
    public async Task TheLineReachesTheAppAndTheCommandLine()
    {
        await using Rig rig = new();
        rig.Runtime.NotePowerNotice("a notice");
        await using var dispatcher = new RuntimeIpcDispatcher(rig.Runtime);

        RuntimeIpcResponse response = await dispatcher.DispatchAsync(new RuntimeIpcRequest(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            RuntimeIpcOperation.GetRuntimeEvents,
            JsonSerializer.SerializeToElement(new GetRuntimeEventsRequest(
                0,
                RuntimeIpcDispatcher.MaximumEventBatchSize))));

        Assert.IsTrue(response.Succeeded, response.Error);
        RuntimeEventDto item = ((RuntimeEventBatchDto)response.Data!).Events
            .Single(candidate => candidate.Kind == "PowerNotice");
        Assert.AreEqual("a notice", item.Message);
        Assert.IsNull(item.Succeeded, "Nothing that could be shown as a failure.");
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>The time of day on this computer, so many seconds after the start.</summary>
    private static string At(double seconds) => (Start + Seconds(seconds)).ToLocalTime()
        .ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture);

    private sealed class Rig : IAsyncDisposable
    {
        private readonly List<RuntimeEvent> _events = [];

        internal Rig()
        {
            Telemetry = new FakeRuntimeTelemetry(Clock);
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                Hardware,
                new SharedTestOwnershipGate(),
                Clock);
            Runtime.EventPublished += _events.Add;
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal FakeRuntimeHardware Hardware { get; } = new();

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal List<string> Lines => _events
            .OfType<PowerNoticeEvent>()
            .Select(item => item.Message)
            .ToList();

        internal void StayAwake() => Clock.Nap(TimeSpan.FromDays(1), TimeSpan.Zero);

        internal string Describe() => string.Join(Environment.NewLine, Lines);

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}
