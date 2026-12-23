using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// How old anything is in the pictures depends on <see cref="ToolClock"/> alone. The app's clock used
/// to run on with the real one: on a slow machine the readings became too old between the last drawing
/// and the check of it, and the check missed a sentence that nobody had drawn yet.
/// </summary>
internal static class ClockCheck
{
    /// <summary>Nothing a state speaks of lies further back.</summary>
    private static readonly TimeSpan LongestPast = TimeSpan.FromMinutes(5);

    private static readonly SortedSet<string> Found = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Problems => Found;

    /// <summary>The app's clock stands still while real time passes.</summary>
    public static void InspectStandsStill(string scenario, RuntimeConnection connection)
    {
        if (RunsOn(connection))
        {
            Found.Add($"{scenario}: the app's clock runs on by itself");
        }
    }

    /// <summary>Every time the sample service names comes from the tool's clock.</summary>
    public static void InspectTimes(string scenario, FakeRuntimeUiClient service)
    {
        RuntimeStatusDto status = service.Status;
        foreach ((string what, DateTimeOffset? at) in new[]
        {
            ("the start of the session", status.StartTimestamp),
            ("what the watchdog saw", status.LastRazerWatchdogObservedAt),
            ("the readings", status.LatestAuthoritativeTelemetry?.Timestamp),
            ("the qualification", service.Doctor.QualificationTimestamp)
        })
        {
            InspectTime(scenario, what, at);
        }
    }

    /// <summary>
    /// The same for its events. The watchdog looks only while Dynamic runs, so what it saw is older
    /// than an emergency.
    /// </summary>
    public static void InspectEvents(
        string scenario,
        IReadOnlyList<RuntimeEventDto> events,
        FakeRuntimeUiClient service)
    {
        foreach (RuntimeEventDto item in events)
        {
            if (item.Kind == "EmergencyHandoff" &&
                service.Status.LastRazerWatchdogObservedAt >= item.Timestamp)
            {
                Found.Add($"{scenario}: the watchdog looked after the emergency");
            }

            InspectTime(scenario, $"the event {item.Kind}", item.Timestamp);
        }
    }

    /// <summary>Finds the clock that this tool had before, or it proves nothing.</summary>
    public static IEnumerable<string> Run()
    {
        TimeSpan passed = TimeSpan.FromSeconds(2);
        using var connection = new RuntimeConnection(
            new FakeRuntimeUiClient(),
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher),
            now: () => DateTimeOffset.UtcNow + passed);
        if (!RunsOn(connection))
        {
            yield return "a clock that runs on by itself is not found";
        }
    }

    private static bool RunsOn(RuntimeConnection connection)
    {
        DateTimeOffset before = connection.Now;
        Thread.Sleep(20);
        return connection.Now != before;
    }

    private static void InspectTime(string scenario, string what, DateTimeOffset? at)
    {
        if (at is { } time && (time > ToolClock.Now || time < ToolClock.Start - LongestPast))
        {
            Found.Add($"{scenario}: the time of {what} does not come from the tool's clock");
        }
    }
}
