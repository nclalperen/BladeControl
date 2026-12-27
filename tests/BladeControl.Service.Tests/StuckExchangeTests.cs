using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;

namespace BladeControl.Service.Tests;

/// <summary>
/// An exchange with the laptop that never comes back: the service goes on answering, says what it
/// knows, and gives the fans back as soon as that is possible again.
/// </summary>
/// <remarks>
/// The limit for exchanges, the client, the runtime and its dispatcher are the real ones. Only the
/// laptop, the sensors and the clock are pretend ones. The clock moves only while somebody waits, so
/// nothing here depends on how fast it runs. An exchange that hangs is let go at the end of each test,
/// and whatever could wait for it for ever has a limit of its own.
/// </remarks>
[TestClass]
public sealed class StuckExchangeTests
{
    private const int LongestTest = 120_000;

    // What is on.
    private const string Nothing = "nothing";
    private const string Dynamic = "Dynamic";
    private const string Fixed = "Fixed";
    private const string LeftInManual = "fans in Manual from something else";

    // What makes BladeControl talk to the laptop.
    private const string Check = "the regular check";
    private const string Heat = "heat";
    private const string Stop = "Stop";
    private const string Firmware = "Firmware";
    private const string NewFixed = "a press of Fixed";
    private const string Start = "a press of Dynamic";

    // The exchange that hangs.
    private const string Any = "the first one";

    // Not "the first one" for a press: the loop goes on until the press ends it, and could make it.
    private const string Look = "a reading of a level, which only a look at everything makes";
    private const string SpeedOrder = "an order for a speed";
    private const string SpeedReading = "a reading of a speed";
    private const string Manual1 = "Manual for fan 1";
    private const string Manual2 = "Manual for fan 2";
    private const string Auto1 = "Auto for fan 1";
    private const string Auto2 = "Auto for fan 2";

    private const string NotBack =
        "The exchange with the laptop did not come back within 2 seconds.";

    private const string NotSent = "Not sent";

    // --- It cannot be cut ----------------------------------------------------------------------

    /// <summary>
    /// Nothing more is sent while it is out, and everything is answered. Once it is back, each fan gets
    /// the "Auto" it was not sent, without a press and only once.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Check, Any)]
    [DataRow(Fixed, Check, Any)]
    [DataRow(Dynamic, Heat, SpeedOrder)]
    [DataRow(Dynamic, Heat, SpeedReading)]
    [DataRow(Fixed, Heat, SpeedOrder)]
    [DataRow(Dynamic, Stop, Look)]
    [DataRow(Dynamic, Stop, Auto1)]
    [DataRow(Dynamic, Stop, Auto2)]
    [DataRow(Fixed, Stop, Look)]
    [DataRow(Fixed, Stop, Auto1)]
    [DataRow(Fixed, Stop, Auto2)]
    [DataRow(Fixed, Firmware, Auto1)]
    [DataRow(Fixed, Firmware, Auto2)]
    [DataRow(Fixed, NewFixed, SpeedOrder)]
    [DataRow(Nothing, NewFixed, Manual1)]
    [DataRow(Nothing, NewFixed, Manual2)]
    [DataRow(Nothing, NewFixed, SpeedOrder)]
    [DataRow(Nothing, Start, Manual1)]
    [DataRow(Nothing, Start, SpeedOrder)]
    [DataRow(LeftInManual, Firmware, Auto1)]
    public async Task NothingMoreIsSentUntilItIsBackAndThenTheLaptopGetsItsFans(
        string on,
        string trigger,
        string what)
    {
        await using var rig = new Rig();
        await rig.Begin(on);
        Task<RuntimeIpcResponse>? askedMeanwhile = null;
        rig.Laptop.Hangs = () => askedMeanwhile = rig.Ask(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Laptop.HangAt = what;

        Task<RuntimeIpcResponse>? press = rig.Do(trigger);
        await Until(() => rig.Laptop.IsHanging);
        int received = rig.Laptop.Received.Count;
        await Until(() => rig.Runtime.State == RuntimeState.Faulted);
        if (press is not null)
        {
            _ = await press;
        }

        Assert.IsTrue((await askedMeanwhile!).Succeeded);
        _ = Answered(await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));
        var stop = (StopThermalControlResultDto)Answered(
            await rig.Ask(RuntimeIpcOperation.StopThermalControl));
        Assert.IsFalse(stop.Succeeded);
        Assert.IsFalse((await rig.Ask(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Auto", null, null))).Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.IsTrue(rig.Laptop.IsHanging, "All this while it is still out.");
        Assert.AreEqual(received, rig.Laptop.Received.Count, "Nothing more was sent.");
        Assert.IsTrue(
            rig.Laptop.WaitedFor <= TimeSpan.FromSeconds(4.5),
            $"All of that waited {rig.Laptop.WaitedFor} for the laptop.");

        rig.Laptop.LetGo();

        bool locks = trigger is Check or Heat;
        await Until(() => rig.Runtime.State != RuntimeState.Faulted);
        Assert.AreEqual(
            locks ? RuntimeState.EmergencyHandoff : RuntimeState.Stopped,
            rig.Runtime.State);
        rig.Laptop.AssertFansAreInAuto();

        // Where the order for the first fan hung, the second one was never taken from Auto.
        rig.Laptop.AssertAutoWasSent(1, what == Manual1 ? 0 : 1);
        Assert.IsFalse(rig.Laptop.Overlapped);

        RuntimeIpcResponse start = await rig.Ask(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"));
        Assert.AreEqual(!locks, start.Succeeded, "It ends no lock.");
    }

    /// <summary>
    /// The "Auto" that hung was never carried out. It counts as sent all the same, so only the other fan
    /// gets one. The rest is up to a press.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task AnAutoThatHungIsNotSentAgainWithoutAPress(string on)
    {
        await using var rig = new Rig();
        rig.Laptop.TakesHungOrders = false;
        await rig.Begin(on);
        rig.Laptop.HangAt = Auto1;
        _ = await rig.Do(Stop)!;
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);

        // The same handover asked for once more, while it is still out.
        _ = Answered(await rig.Ask(RuntimeIpcOperation.StopThermalControl));
        rig.Laptop.LetGo();
        await Until(() => rig.Events.Any(line =>
            line.StartsWith("BladeControl tried again by itself.", StringComparison.Ordinal)));

        rig.Laptop.AssertAutoWasSent(1, 1);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, "Fan 1 is still in Manual.");
        int received = rig.Laptop.Received.Count;
        _ = Answered(await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));
        Assert.AreEqual(received, rig.Laptop.Received.Count, "One look was all.");

        var stop = (StopThermalControlResultDto)Answered(
            await rig.Ask(RuntimeIpcOperation.StopThermalControl));

        Assert.IsTrue(stop.Succeeded, stop.Message);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        rig.Laptop.AssertFansAreInAuto();
    }

    /// <summary>Something else gave the fans back meanwhile, so there is nothing to send.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task FansThatAreInAutoByThenAreSentNothing()
    {
        await using var rig = new Rig();
        await rig.Begin(Dynamic);
        rig.Laptop.HangAt = Any;
        await Until(() => rig.Runtime.State == RuntimeState.Faulted);

        rig.Laptop.SetFans(RazerFanMode.Auto);
        rig.Laptop.LetGo();

        await Until(() => rig.Runtime.State == RuntimeState.EmergencyHandoff);
        rig.Laptop.AssertAutoWasSent(0, 0);
    }

    // --- It can be cut -------------------------------------------------------------------------

    /// <summary>It is a failed exchange like any other then, and the handover goes its usual way.</summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Check, Any, RuntimeState.EmergencyHandoff)]
    [DataRow(Fixed, Check, Any, RuntimeState.EmergencyHandoff)]
    [DataRow(Dynamic, Heat, SpeedOrder, RuntimeState.EmergencyHandoff)]
    [DataRow(Dynamic, Heat, SpeedReading, RuntimeState.EmergencyHandoff)]
    [DataRow(Fixed, Heat, SpeedOrder, RuntimeState.EmergencyHandoff)]
    [DataRow(Dynamic, Stop, Look, RuntimeState.Stopped)]
    [DataRow(Dynamic, Stop, Auto2, RuntimeState.Stopped)]
    [DataRow(Fixed, Stop, Look, RuntimeState.Stopped)]
    [DataRow(Fixed, Firmware, Auto2, RuntimeState.Stopped)]
    [DataRow(Fixed, NewFixed, SpeedOrder, RuntimeState.Stopped)]
    [DataRow(Nothing, NewFixed, Manual1, RuntimeState.Stopped)]
    [DataRow(Nothing, NewFixed, SpeedOrder, RuntimeState.Stopped)]

    // As before: a start that has written something and fails is a fault, also with the fans back.
    [DataRow(Nothing, Start, Manual1, RuntimeState.Faulted)]
    public async Task OneThatIsCutIsAFailedExchangeLikeAnyOther(
        string on,
        string trigger,
        string what,
        RuntimeState ends)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = 1;
        await rig.Begin(on);
        rig.Laptop.HangAt = what;

        Task<RuntimeIpcResponse>? press = rig.Do(trigger);
        await Until(() => rig.Laptop.HangsSince is not null && !rig.Laptop.IsHanging);
        if (press is not null)
        {
            _ = await press;
        }

        await Until(() => rig.Runtime.State == ends && rig.Laptop.FansAreInAuto);
        rig.Laptop.AssertAutoWasSent(1, 1);
        Assert.IsFalse(rig.Laptop.Overlapped);
        Assert.IsFalse(
            rig.Events.Any(line => line.Contains(NotSent, StringComparison.Ordinal)),
            "Nothing was refused.");
    }

    /// <summary>As with any "Auto" that fails: the laptop is asked, and a press tries again.</summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AnAutoForFan1ThatIsCutIsNotSentAgain(bool wasTaken)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = 1;
        rig.Laptop.TakesHungOrders = wasTaken;
        await rig.Begin(Dynamic);
        rig.Laptop.HangAt = Auto1;

        _ = await rig.Do(Stop)!;

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        rig.Laptop.AssertAutoWasSent(1, 0);
        Assert.AreEqual(
            RazerCommands.GetPerformanceBoostLevelCommandId,
            rig.Laptop.Received[^1].CommandId,
            "The last thing was a look at the laptop.");

        Assert.IsTrue(((StopThermalControlResultDto)Answered(
            await rig.Ask(RuntimeIpcOperation.StopThermalControl))).Succeeded);
        rig.Laptop.AssertFansAreInAuto();
    }

    // --- Slow is not stuck ---------------------------------------------------------------------

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Check, Any)]
    [DataRow(Fixed, Check, Any)]
    [DataRow(Dynamic, Heat, SpeedOrder)]
    [DataRow(Dynamic, Heat, SpeedReading)]
    [DataRow(Fixed, Heat, SpeedOrder)]
    public async Task AnAnswerAfter1900MillisecondsCounts(string on, string trigger, string what)
    {
        await using var rig = new Rig();
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(1.9);
        await rig.Begin(on);
        RuntimeState before = rig.Runtime.State;
        rig.Laptop.HangAt = what;

        _ = rig.Do(trigger);

        await Until(() =>
            rig.Runtime.State != before ||
            rig.Clock.MonotonicNow > rig.Laptop.HangsSince + TimeSpan.FromSeconds(15));
        Assert.AreEqual(before, rig.Runtime.State, rig.Runtime.GetStatus().LastFailureReason);
        Assert.IsTrue(on != Fixed || rig.Runtime.GetStatus().FixedProtection.IsWatching);
        rig.Laptop.AssertAutoWasSent(0, 0);
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Stop, Look)]
    [DataRow(Dynamic, Stop, Auto1)]
    [DataRow(Fixed, Stop, Auto2)]
    [DataRow(Fixed, Firmware, Look)]
    [DataRow(Fixed, Firmware, Auto1)]
    [DataRow(Nothing, NewFixed, Manual1)]
    [DataRow(Nothing, Start, SpeedOrder)]
    public async Task APressWithAnAnswerAfter1900MillisecondsWorks(
        string on,
        string trigger,
        string what)
    {
        await using var rig = new Rig();
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(1.9);
        await rig.Begin(on);
        rig.Laptop.HangAt = what;

        RuntimeIpcResponse answer = await rig.Do(trigger)!;

        Assert.IsTrue(answer.Succeeded, answer.Error);
        Assert.IsNotNull(rig.Laptop.HangsSince, "It was slow.");
        int autos = trigger is Stop or Firmware ? 1 : 0;
        rig.Laptop.AssertAutoWasSent(autos, autos);
        Assert.AreEqual(autos == 1, rig.Laptop.FansAreInAuto);
        Assert.AreEqual(
            trigger == Start ? RuntimeState.Running : RuntimeState.Stopped,
            rig.Runtime.State);
    }

    /// <summary>
    /// It has failed, and nobody can cut it. It is back while it is cut or while the next exchange waits
    /// for it. So it stays the only failure, and the reason names it.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Check, Any, 2.3)]
    [DataRow(Dynamic, Check, Any, 3.0)]
    [DataRow(Dynamic, Check, Any, 3.8)]
    [DataRow(Fixed, Check, Any, 2.3)]
    [DataRow(Fixed, Check, Any, 3.8)]
    [DataRow(Dynamic, Heat, SpeedOrder, 2.3)]
    [DataRow(Dynamic, Heat, SpeedOrder, 3.0)]
    [DataRow(Dynamic, Heat, SpeedOrder, 3.8)]
    [DataRow(Dynamic, Stop, Look, 2.3)]
    [DataRow(Dynamic, Stop, Look, 3.8)]
    [DataRow(Dynamic, Stop, Auto2, 3.8)]
    [DataRow(Nothing, NewFixed, Manual1, 2.3)]
    [DataRow(Nothing, NewFixed, Manual1, 3.8)]
    public async Task ASlowExchangeStaysOneFailure(
        string on,
        string trigger,
        string what,
        double seconds)
    {
        await using var rig = new Rig();
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(seconds);
        await rig.Begin(on);
        rig.Laptop.HangAt = what;

        Task<RuntimeIpcResponse>? press = rig.Do(trigger);
        RuntimeState ends = press is null ? RuntimeState.EmergencyHandoff : RuntimeState.Stopped;
        if (press is not null)
        {
            _ = await press;
        }

        await Until(() =>
            rig.Laptop.HangsSince is not null &&
            rig.Runtime.State == ends &&
            rig.Laptop.FansAreInAuto);

        rig.Laptop.AssertAutoWasSent(1, 1);
        Assert.IsFalse(rig.Laptop.Overlapped);
        Assert.IsFalse(
            rig.Events.Any(line => line.Contains(NotSent, StringComparison.Ordinal)),
            "Nothing was refused.");
        if (press is null)
        {
            StringAssert.Contains(rig.Runtime.GetStatus().EmergencyStatus, NotBack);
        }
    }

    // --- The end and the start of the service --------------------------------------------------

    /// <summary>
    /// The end is asked for in the middle of a regular check, and no exchange comes back by itself. The
    /// reading before the check and the closing of the sensors have 2 seconds each on top.
    /// </summary>
    /// <param name="cutByTry">The try that cuts an exchange, or 0 when none does.</param>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, 0)]
    [DataRow(Dynamic, 1)]
    [DataRow(Dynamic, 9)]
    [DataRow(Fixed, 0)]
    [DataRow(Fixed, 1)]
    [DataRow(Fixed, 9)]
    public async Task TheEndOfTheServiceIsInTimeWithEveryExchangeHanging(string on, int cutByTry)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = cutByTry;
        await rig.Begin(on);
        var ended = new TaskCompletionSource<Task>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Laptop.Hangs = () =>
        {
            if (ended.Task.IsCompleted)
            {
                return;
            }

            // The host says so at once. The rest waits for the check.
            rig.Runtime.BeginTheEnd();
            _ = ended.TrySetResult(Task.Run(rig.EndTheService));
        };
        rig.Laptop.HangEvery = true;

        await InTime(await InTime(ended.Task));

        TimeSpan took = rig.Laptop.WaitedFor;
        Assert.IsTrue(took < TimeSpan.FromSeconds(25 - 4), $"It took {took}.");
        Assert.IsFalse(rig.Laptop.Overlapped);
        Assert.AreEqual(cutByTry == 0 ? 0 : 1, rig.Laptop.TimesClosed, "Never under an exchange.");

        rig.Laptop.LetGoForGood();
        await Until(() => rig.Laptop.TimesClosed == 1);
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task AtTheEndOfTheServiceOneThatIsCutDoesNotKeepTheFansFromTheLaptop(string on)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = 1;
        await rig.Begin(on);
        rig.Laptop.HangAt = Look;

        await InTime(Task.Run(rig.EndTheService));

        Assert.IsNotNull(rig.Laptop.HangsSince);
        rig.Laptop.AssertFansAreInAuto();
        rig.Laptop.AssertAutoWasSent(1, 1);
        Assert.AreEqual(1, rig.Laptop.TimesClosed);
    }

    /// <summary>A crash has left the fans in Manual, and the laptop does not answer any more.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task AStartThatHangsEndsTheServiceInsteadOfHoldingItUp()
    {
        await using var rig = new Rig(begins: false);
        rig.Laptop.SetFans(RazerFanMode.Manual);
        rig.Laptop.HangEvery = true;

        Assert.IsFalse(await InTime(Task.Run(rig.Runtime.InitializeHost)));
        await InTime(Task.Run(rig.EndTheService));

        Assert.AreEqual(1, rig.Laptop.Received.Count);
        Assert.IsTrue(rig.Clock.MonotonicNow < TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ASlowAnswerAtTheStartStillGivesTheFansBack()
    {
        await using var rig = new Rig(begins: false);
        rig.Laptop.SetFans(RazerFanMode.Manual);
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(1.9);
        rig.Laptop.HangAt = Any;

        Assert.IsTrue(await InTime(Task.Run(rig.Runtime.InitializeHost)));

        rig.Laptop.AssertFansAreInAuto();
    }

    // --- The pretend laptop --------------------------------------------------------------------

    private static readonly TimeSpan LongestRealWait = TimeSpan.FromSeconds(15);

    private static object Answered(RuntimeIpcResponse response)
    {
        Assert.IsTrue(response.Succeeded, response.Error);
        Assert.IsNotNull(response.Data);
        return response.Data;
    }

    private static async Task<T> InTime<T>(Task<T> task) => await task.WaitAsync(LongestRealWait);

    private static async Task InTime(Task task) => await task.WaitAsync(LongestRealWait);

    private static async Task Until(Func<bool> isSo)
    {
        DateTime giveUpAt = DateTime.UtcNow + LongestRealWait;
        while (!isSo())
        {
            Assert.IsTrue(DateTime.UtcNow < giveUpAt, "It never came to that.");
            await Task.Delay(5);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly LimitedExchanges _exchanges;
        private readonly RuntimeIpcDispatcher _dispatcher;
        private readonly List<string> _events = [];
        private bool _hasEnded;

        internal Rig(bool begins = true)
        {
            Laptop = new PretendLaptop(Clock);
            Sensors = new FakeRuntimeTelemetry(Clock)
            {
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            _exchanges = new LimitedExchanges(Laptop, Laptop, new LimitedCall(Laptop));
            Runtime = new BladeRuntime(
                Sensors,
                Sensors,
                new RazerRuntimeHardwareController(new RazerClient(_exchanges)),
                new InProcessRuntimeOwnershipGate(),
                Clock);
            Runtime.EventPublished += item =>
            {
                lock (_events)
                {
                    _events.Add(item.Message);
                }
            };
            _dispatcher = new RuntimeIpcDispatcher(Runtime);

            // While something hangs, the loop only looks from time to time whether it is back. Its
            // pretend waiting takes no time at all, so it gets a little here.
            Clock.BeforeDelay = () =>
            {
                if (Laptop.IsHanging)
                {
                    Thread.Sleep(1);
                }
            };
            if (begins)
            {
                Assert.IsTrue(Runtime.InitializeHost());
            }
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal PretendLaptop Laptop { get; }

        internal FakeRuntimeTelemetry Sensors { get; }

        internal BladeRuntime Runtime { get; }

        internal IReadOnlyList<string> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        internal async Task Begin(string on)
        {
            if (on == LeftInManual)
            {
                Laptop.SetFans(RazerFanMode.Manual);
            }
            else if (on != Nothing)
            {
                RuntimeIpcResponse response = await Do(on == Dynamic ? Start : NewFixed)!;
                Assert.IsTrue(response.Succeeded, response.Error);
            }

            Laptop.ForgetWhatWasReceived();
        }

        /// <summary>The press, or null when the loop finds it by itself.</summary>
        internal Task<RuntimeIpcResponse>? Do(string trigger)
        {
            switch (trigger)
            {
                case Check:
                    return null;
                case Heat:
                    Sensors.FixedCpuTemperature = Runtime.State == RuntimeState.Running ? 85 : 91;
                    return null;
                case Stop:
                    return Ask(RuntimeIpcOperation.StopThermalControl);
                case Firmware:
                    return Ask(
                        RuntimeIpcOperation.ApplyFanProfile,
                        new ApplyFanProfileRequest("Auto", null, null));
                case NewFixed:
                    // Another speed than the one before, or there would be nothing to write.
                    int rpm = Runtime.GetStatus().FixedProtection.IsWatching ? 4000 : 3500;
                    return Ask(
                        RuntimeIpcOperation.ApplyFanProfile,
                        new ApplyFanProfileRequest("Fixed", rpm, rpm));
                default:
                    return Ask(
                        RuntimeIpcOperation.StartThermalControl,
                        new StartThermalControlRequest("default"));
            }
        }

        /// <summary>On a thread of its own, so that a missing limit fails the test only.</summary>
        internal Task<RuntimeIpcResponse> Ask(
            RuntimeIpcOperation operation,
            object? payload = null) => InTime(Task.Run(async () =>
                await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                    RuntimeIpcDispatcher.ProtocolVersion,
                    Guid.NewGuid(),
                    operation,
                    payload is null ? null : JsonSerializer.SerializeToElement(payload)))));

        /// <summary>In the order of <see cref="RuntimeWindowsHost"/>.</summary>
        internal async Task EndTheService()
        {
            _hasEnded = true;
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
            _exchanges.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            Laptop.LetGoForGood();
            if (!_hasEnded)
            {
                await InTime(Task.Run(EndTheService));
            }
        }
    }

    /// <summary>
    /// A laptop in Balanced that carries out orders and can hang in an exchange, with the waiting for
    /// it and the means to cut it. The clock moves only while an exchange that hangs is waited for, each
    /// time a little more than was asked for, as with a real one.
    /// </summary>
    private sealed class PretendLaptop(VirtualRuntimeClock clock)
        : IRazerTransport, ICallWaiting, ICallCutter
    {
        private readonly object _sync = new();
        private readonly List<RazerPacket> _received = [];
        private readonly byte[] _fanModes = [RazerFanMode.Auto.Value, RazerFanMode.Auto.Value];
        private readonly byte[] _performanceModes =
            [RazerPerformanceMode.Balanced.Value, RazerPerformanceMode.Balanced.Value];
        private readonly byte[] _speeds = [20, 20];

        // Not disposed, because an exchange can still be using them at the end of a test.
        private readonly ManualResetEvent _hangs = new(false);
        private readonly ManualResetEvent _isOver = new(false);
        private volatile bool _wasCut;
        private volatile bool _neverHangs;
        private int _tries;
        private int _inside;
        private int _timesClosed;

        public RazerDeviceInfo DeviceInfo { get; } = new("pretend", 0x1532, 0x029F, 1, 2, 91);

        public TimeSpan Now => clock.MonotonicNow;

        /// <summary>The next exchange of this kind hangs. Null for none.</summary>
        internal string? HangAt { get; set; }

        internal bool HangEvery { get; set; }

        /// <summary>Null for never.</summary>
        internal TimeSpan? ComesBackAfter { get; set; }

        /// <summary>Which try of Windows cuts an exchange, or 0 when none does.</summary>
        internal int IsCutByTry { get; set; }

        /// <summary>Whether an order that hung is carried out when it comes back.</summary>
        internal bool TakesHungOrders { get; set; } = true;

        /// <summary>Runs when it begins to hang.</summary>
        internal Action? Hangs { get; set; }

        internal TimeSpan? HangsSince { get; private set; }

        /// <summary>The time that was spent waiting for exchanges, and not in the loop.</summary>
        internal TimeSpan WaitedFor { get; private set; }

        internal bool IsHanging => _hangs.WaitOne(0);

        /// <summary>Whether two exchanges were ever under way at once.</summary>
        internal bool Overlapped { get; private set; }

        internal int TimesClosed => Volatile.Read(ref _timesClosed);

        internal IReadOnlyList<RazerPacket> Received
        {
            get
            {
                lock (_sync)
                {
                    return [.. _received];
                }
            }
        }

        internal bool FansAreInAuto
        {
            get
            {
                lock (_sync)
                {
                    return _fanModes.All(mode => mode == RazerFanMode.Auto.Value);
                }
            }
        }

        public RazerTransportResponse Exchange(RazerTransportRequest request)
        {
            RazerPacket packet = RazerPacketCodec.DecodeHidFeatureReport(request.FeatureReport.Span);
            if (Interlocked.Increment(ref _inside) > 1)
            {
                Overlapped = true;
            }

            try
            {
                if (HangsAt(packet))
                {
                    Hang();
                    if (!TakesHungOrders)
                    {
                        throw new InvalidOperationException("The order was lost.");
                    }
                }

                RazerTransportResponse answer = CarryOut(packet);
                return _wasCut ? throw new InvalidOperationException("It was cut.") : answer;
            }
            finally
            {
                _wasCut = false;
                _ = Interlocked.Decrement(ref _inside);
            }
        }

        public void Dispose() => Interlocked.Increment(ref _timesClosed);

        public bool Wait(WaitHandle back, TimeSpan time)
        {
            if (WaitHandle.WaitAny([back, _hangs], LongestRealWait) == 0)
            {
                return true;
            }

            TimeSpan step = time + TimeSpan.FromMilliseconds(5);
            if (HangsSince + ComesBackAfter - Now is { } left && left > TimeSpan.Zero && left < step)
            {
                step = left;
            }

            clock.Advance(step);
            WaitedFor += step;
            return back.WaitOne(0);
        }

        public ICuttableCall Begin() => new CallOfThisThread(this);

        internal void SetFans(RazerFanMode mode)
        {
            lock (_sync)
            {
                Array.Fill(_fanModes, mode.Value);
            }
        }

        internal void ForgetWhatWasReceived()
        {
            lock (_sync)
            {
                _received.Clear();
            }
        }

        internal void LetGo()
        {
            // First this, so that whoever waits for the exchange now waits until it is really over.
            _ = _hangs.Reset();
            _ = _isOver.Set();
        }

        internal void LetGoForGood()
        {
            _neverHangs = true;
            LetGo();
        }

        internal void AssertFansAreInAuto() => Assert.IsTrue(FansAreInAuto);

        internal void AssertAutoWasSent(int toFan1, int toFan2) => Assert.AreEqual(
            (toFan1, toFan2),
            (Received.Count(packet => IsFor(packet, Auto1)),
             Received.Count(packet => IsFor(packet, Auto2))));

        private static bool IsFor(RazerPacket packet, string? what) => what switch
        {
            Any => true,
            Look => packet.CommandId == RazerCommands.GetPerformanceBoostLevelCommandId,
            SpeedOrder => packet.CommandId == RazerCommands.SetFanRpmCommandId,
            SpeedReading => packet.CommandId == RazerCommands.GetFanRpmCommandId,
            Manual1 => SetsFan(packet, RazerZone.Zone1, RazerFanMode.Manual),
            Manual2 => SetsFan(packet, RazerZone.Zone2, RazerFanMode.Manual),
            Auto1 => SetsFan(packet, RazerZone.Zone1, RazerFanMode.Auto),
            Auto2 => SetsFan(packet, RazerZone.Zone2, RazerFanMode.Auto),
            _ => false
        };

        private static bool SetsFan(RazerPacket packet, RazerZone zone, RazerFanMode mode) =>
            packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
            packet.Arguments[1] == (byte)zone &&
            packet.Arguments[3] == mode.Value;

        private bool HangsAt(RazerPacket packet)
        {
            lock (_sync)
            {
                _received.Add(packet);
                if (_neverHangs || !(HangEvery || IsFor(packet, HangAt)))
                {
                    return false;
                }

                HangAt = null;
                _tries = 0;
                _ = _isOver.Reset();
                return true;
            }
        }

        private void Hang()
        {
            Hangs?.Invoke();
            HangsSince = clock.MonotonicNow;
            if (ComesBackAfter is { } after)
            {
                ComeBackAt(after);
            }

            if (!_neverHangs)
            {
                _ = _hangs.Set();
                _ = _isOver.WaitOne(TimeSpan.FromMilliseconds(LongestTest));
            }
        }

        /// <summary>
        /// Whoever moves the clock past that moment first waits until the exchange is really over, as it
        /// would be on a laptop. It has a thread of its own.
        /// </summary>
        private void ComeBackAt(TimeSpan after)
        {
            Thread exchange = Thread.CurrentThread;
            int beats = 0;
            _ = clock.StartBeat(after, () =>
            {
                // The first beat comes at once.
                if (++beats == 2)
                {
                    LetGo();
                    _ = exchange.Join(LongestRealWait);
                }
            });
        }

        private void Cut()
        {
            if (IsCutByTry != 0 && ++_tries == IsCutByTry)
            {
                _wasCut = true;
                LetGo();
            }
        }

        private RazerTransportResponse CarryOut(RazerPacket packet)
        {
            byte[] arguments = packet.Arguments.ToArray();
            int zone = arguments[1] == (byte)RazerZone.Zone1 ? 0 : 1;
            lock (_sync)
            {
                switch (packet.CommandId)
                {
                    case RazerCommands.SetFanRpmCommandId:
                        _speeds[zone] = arguments[2];
                        break;
                    case RazerCommands.WriteBackPerformanceAndFanModeCommandId:
                        _performanceModes[zone] = arguments[2];
                        _fanModes[zone] = arguments[3];
                        break;
                    case RazerCommands.GetFanRpmCommandId:
                        arguments[2] = _speeds[zone];
                        break;
                    case RazerCommands.GetPerformanceAndFanModeCommandId:
                        arguments[2] = _performanceModes[zone];
                        arguments[3] = _fanModes[zone];
                        break;
                    case RazerCommands.GetPerformanceBoostLevelCommandId:
                        // Medium for the CPU, Low for the graphics card.
                        arguments[2] = packet.Arguments[1] == (byte)RazerPerformanceCluster.Cpu
                            ? (byte)1
                            : (byte)0;
                        break;
                }
            }

            return new RazerTransportResponse(RazerPacketCodec.EncodeHidFeatureReport(
                new RazerPacket(
                    (byte)RazerResponseStatus.Success,
                    packet.TransactionId,
                    packet.RemainingPackets,
                    packet.ProtocolType,
                    packet.DataSize,
                    packet.CommandClass,
                    packet.CommandId,
                    arguments,
                    crc: 0,
                    reserved: 0)));
        }

        private sealed class CallOfThisThread(PretendLaptop laptop) : ICuttableCall
        {
            private volatile bool _isOver;

            public void Cut()
            {
                if (!_isOver)
                {
                    laptop.Cut();
                }
            }

            public void Dispose() => _isOver = true;
        }
    }
}
