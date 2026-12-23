using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The event count and the event list of one status, while other threads add events.
/// </summary>
/// <remarks>
/// A client that follows the events takes a list that is ahead of its count for a service that
/// has restarted, and stops following a session that runs well.
/// </remarks>
[TestClass]
public sealed class EventCountTests
{
    private const int StatusRequests = 5000;

    [TestMethod]
    public async Task StatusNeverHoldsAnEventBeyondItsOwnCount()
    {
        // One thread adds events, so their order cannot be what fails here.
        await AskWhileEventsAreAddedAsync(writers: 1, status =>
        {
            long highest = status.RecentEvents.Max(item => item.Sequence);
            return highest == status.TotalEventCount
                ? null
                : $"the count is {status.TotalEventCount}, the highest event is {highest}";
        });
    }

    [TestMethod]
    public async Task EventsStandInTheOrderOfTheirNumbers()
    {
        await AskWhileEventsAreAddedAsync(writers: 4, status =>
        {
            for (int index = 1; index < status.RecentEvents.Count; index++)
            {
                long previous = status.RecentEvents[index - 1].Sequence;
                long current = status.RecentEvents[index].Sequence;
                if (current != previous + 1)
                {
                    return $"event {current} stands right after event {previous}";
                }
            }

            return null;
        });
    }

    /// <summary>
    /// Asks for the status again and again while <paramref name="writers"/> threads add events
    /// the way a finished Razer exchange does: without waiting for the runtime.
    /// </summary>
    private static async Task AskWhileEventsAreAddedAsync(
        int writers,
        Func<RuntimeStatus, string?> findFault)
    {
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime(eventCapacity: 256);
        Assert.IsTrue(runtime.InitializeHost());
        rig.Hardware.EmitExchanges(1);
        long before = runtime.GetStatus().TotalEventCount;

        using var enough = new CancellationTokenSource();
        Task[] adding = Enumerable.Range(0, writers)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    while (!enough.IsCancellationRequested)
                    {
                        rig.Hardware.EmitExchanges(1);
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default))
            .ToArray();

        string? fault = null;
        int asked = 0;
        try
        {
            Assert.IsTrue(
                SpinWait.SpinUntil(
                    () => runtime.GetStatus().TotalEventCount > before,
                    TimeSpan.FromSeconds(30)),
                "No event was added from another thread.");
            while (fault is null && asked < StatusRequests)
            {
                asked++;
                fault = findFault(runtime.GetStatus());
            }
        }
        finally
        {
            enough.Cancel();
            await Task.WhenAll(adding);
        }

        Assert.IsNull(fault, $"Status request {asked}: {fault}.");
    }
}
