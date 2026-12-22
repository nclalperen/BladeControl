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

    private sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;

        internal Rig()
        {
            var clock = new VirtualRuntimeClock();
            var telemetry = new FakeRuntimeTelemetry(clock);
            Runtime = new BladeRuntime(
                telemetry,
                telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                clock);
            Assert.IsTrue(Runtime.InitializeHost());
            _dispatcher = new RuntimeIpcDispatcher(Runtime);
        }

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
