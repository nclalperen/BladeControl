using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The app looks every few seconds who has the fans. That must not push older events out of the
/// log, and must not change anything on the laptop.
/// </summary>
/// <remarks>These drive the production Razer client over a simulated HID device.</remarks>
[TestClass]
public sealed class RegularLookTests
{
    /// <summary>How many calls one full read of the laptop takes, each a line in the log.</summary>
    private const int CallsPerRead = 6;

    [TestMethod]
    public async Task TenLooksLeaveNoLineInTheEventLogAndARefreshStillDoes()
    {
        await using Rig rig = new();
        IReadOnlyList<RuntimeEvent> before = rig.Runtime.GetStatus().RecentEvents;
        long total = rig.Runtime.GetStatus().TotalEventCount;
        int published = 0;
        rig.Runtime.EventPublished += _ => published++;
        int calls = rig.Transport.Requests.Count;

        for (int look = 0; look < 10; look++)
        {
            var state = (PerformanceStateDto)await rig.AskAsync(
                RuntimeIpcOperation.LookAtPerformanceState);
            Assert.AreEqual("Silent", state.Mode.Zone1PerformanceMode);
            Assert.AreEqual("Auto", state.Mode.Zone2FanMode);
        }

        Assert.AreEqual(calls + (10 * CallsPerRead), rig.Transport.Requests.Count);
        Assert.AreEqual(0, rig.Transport.WriteCount);
        Assert.AreEqual(total, rig.Runtime.GetStatus().TotalEventCount);
        CollectionAssert.AreEqual(
            before.ToArray(),
            rig.Runtime.GetStatus().RecentEvents.ToArray());
        Assert.AreEqual(0, published);

        // What Refresh asks for.
        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);
        Assert.AreEqual(total + CallsPerRead, rig.Runtime.GetStatus().TotalEventCount);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetFanState);
        Assert.AreEqual(total + (2 * CallsPerRead), rig.Runtime.GetStatus().TotalEventCount);
    }

    [TestMethod]
    public async Task AfterALookThatFailedTheLogGoesOn()
    {
        await using Rig rig = new();
        long total = rig.Runtime.GetStatus().TotalEventCount;
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);

        RuntimeIpcResponse failed = await rig.SendAsync(
            RuntimeIpcOperation.LookAtPerformanceState);

        Assert.IsFalse(failed.Succeeded);
        Assert.AreEqual(total, rig.Runtime.GetStatus().TotalEventCount);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, "A failed look is not a fault.");
        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);
        Assert.AreEqual(total + CallsPerRead, rig.Runtime.GetStatus().TotalEventCount);
    }

    [TestMethod]
    public async Task ALookAlsoReadsTheFans()
    {
        await using Rig rig = new();
        long total = rig.Runtime.GetStatus().TotalEventCount;
        Assert.AreEqual(new FanSpeed(WhyNot: "NotReadYet"), rig.Runtime.GetStatus().FanSpeed);

        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));

        CollectionAssert.AreEqual(
            new[] { 1, 2 },
            rig.Transport.FanSpeedRequests.Select(request => (int)request.Arguments[1]).ToArray());
        var status = (RuntimeStatusDto)await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        Assert.AreEqual(new FanSpeed(3800, 3700, 10), status.FanSpeed);
        Assert.AreEqual(total, status.TotalEventCount, "The fans leave no line either.");
        Assert.AreEqual(0, rig.Transport.WriteCount);
    }

    /// <summary>
    /// The app asks for it after a command. The question itself has its lines, the fans have none.
    /// </summary>
    [TestMethod]
    public async Task AQuestionForThePerformanceStateReadsTheFansToo()
    {
        await using Rig rig = new();
        long total = rig.Runtime.GetStatus().TotalEventCount;

        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);

        CollectionAssert.AreEqual(
            new[] { 1, 2 },
            rig.Transport.FanSpeedRequests.Select(request => (int)request.Arguments[1]).ToArray());
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(new FanSpeed(3800, 3700, 0), status.FanSpeed);
        Assert.AreEqual(total + CallsPerRead, status.TotalEventCount);
        Assert.AreEqual(0, rig.Transport.WriteCount);
    }

    [TestMethod]
    public async Task AFailedFanReadingDoesNotSpoilTheAnswerAboutThePerformanceState()
    {
        await using Rig rig = new();
        rig.Transport.AnswerFanSpeed = _ => throw new IOException("injected");

        var state = (PerformanceStateDto)await rig.AskAsync(
            RuntimeIpcOperation.GetPerformanceState);

        Assert.AreEqual("Silent", state.Mode.Zone1PerformanceMode);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(new FanSpeed(WhyNot: "ReadFailed"), status.FanSpeed);
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.LastFailureReason);
    }

    [TestMethod]
    public async Task ALookRightAfterAQuestionReadsNoFanAgain()
    {
        await using Rig rig = new();
        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);
        Assert.AreEqual(2, rig.Transport.FanSpeedRequests.Count);

        rig.Clock.Advance(TimeSpan.FromSeconds(1.9));
        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.AreEqual(2, rig.Transport.FanSpeedRequests.Count);

        rig.Clock.Advance(TimeSpan.FromSeconds(0.1));
        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.AreEqual(4, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task AfterAFailedQuestionForThePerformanceStateNoFanIsRead()
    {
        await using Rig rig = new();
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);

        RuntimeIpcResponse failed = await rig.SendAsync(RuntimeIpcOperation.GetPerformanceState);

        Assert.IsFalse(failed.Succeeded);
        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>
    /// Only after the performance state was read. Nothing else brings it about, and no timer.
    /// </summary>
    [TestMethod]
    public async Task WithoutSuchAReadingNoFanIsRead()
    {
        await using Rig rig = new();

        _ = await rig.AskAsync(RuntimeIpcOperation.GetFanState);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task AFailedFanReadingDoesNotSpoilTheLook()
    {
        await using Rig rig = new();
        rig.Transport.AnswerFanSpeed = _ => throw new IOException("injected");

        var state = (PerformanceStateDto)await rig.AskAsync(
            RuntimeIpcOperation.LookAtPerformanceState);

        Assert.AreEqual("Silent", state.Mode.Zone1PerformanceMode);
        Assert.AreEqual(1, rig.Transport.FanSpeedRequests.Count, "Fan 2 is not asked any more.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(new FanSpeed(WhyNot: "ReadFailed"), status.FanSpeed);
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.LastFailureReason);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);
    }

    /// <summary>Not the exchange fails here, but what stands around it.</summary>
    [TestMethod]
    public async Task AnErrorBesideTheFanReadingDoesNotSpoilTheLook()
    {
        await using Rig rig = new();

        // A look does not ask for the time of day. The next one who does is the fan reading.
        rig.Transport.AfterRequest = _ => rig.Clock.FailNextTimeOfDay();

        var state = (PerformanceStateDto)await rig.AskAsync(
            RuntimeIpcOperation.LookAtPerformanceState);

        Assert.IsNull(rig.Clock.BeforeTimeOfDay, "The error came.");
        Assert.AreEqual("Silent", state.Mode.Zone1PerformanceMode);
        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
        rig.Transport.AfterRequest = null;
        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.AreEqual(2, rig.Transport.FanSpeedRequests.Count, "The gate is free again.");
    }

    [TestMethod]
    public async Task RightAfterWakingALookReadsNoFan()
    {
        await using Rig rig = new();
        rig.Clock.Pause(TimeSpan.FromMinutes(2));

        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);

        rig.Clock.Advance(TimeSpan.FromSeconds(16));
        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.AreEqual(2, rig.Transport.FanSpeedRequests.Count);
    }

    /// <summary>
    /// A speed that could not be taken back. The state says Stopped, but the fans still are to be
    /// given back.
    /// </summary>
    [TestMethod]
    public async Task WhileAFixedMayStillBeOnALookReadsNoFan()
    {
        await using Rig rig = new();
        rig.Transport.FailWriteNumbers.UnionWith([3, 4]);
        _ = rig.Runtime.ApplyFanProfile(SessionKind.Fixed2000);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsFalse(status.FixedProtection.IsWatching);
        Assert.IsTrue(status.StopWouldHandOver);

        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    [TestMethod]
    public async Task OnceTheServiceEndsALookReadsNoFan()
    {
        await using Rig rig = new();
        _ = await rig.Runtime.StopForServiceEndAsync();

        _ = rig.Runtime.LookAtPerformanceState();

        Assert.AreEqual(0, rig.Transport.FanSpeedRequests.Count);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;

        internal Rig()
        {
            var telemetry = new FakeRuntimeTelemetry(Clock);
            Runtime = new BladeRuntime(
                telemetry,
                telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock);
            Assert.IsTrue(Runtime.InitializeHost());
            _dispatcher = new RuntimeIpcDispatcher(Runtime);
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; } = new(
            RazerPerformanceMode.Silent,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);

        internal BladeRuntime Runtime { get; }

        internal async Task<RuntimeIpcResponse> SendAsync(RuntimeIpcOperation operation) =>
            await _dispatcher.DispatchAsync(
                new RuntimeIpcRequest(1, Guid.NewGuid(), operation, null));

        internal async Task<object> AskAsync(RuntimeIpcOperation operation)
        {
            RuntimeIpcResponse response = await SendAsync(operation);
            Assert.IsTrue(response.Succeeded, response.Error);
            return response.Data!;
        }

        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
        }
    }
}
