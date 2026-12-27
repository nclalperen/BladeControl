using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Asks the service again and again, and never waits for it.</summary>
/// <remarks>
/// There is never a second question before the first has ended. The service answers one at a time,
/// and a line of waiting questions would only make the answers older. So a look at the mode, which
/// can take long, is only sent when the temperatures have just come and came quickly.
/// </remarks>
internal sealed class ServiceQuestions : IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    /// <summary>After that the start goes on without the limits, and the lowest count.</summary>
    internal static readonly TimeSpan LimitsWithin = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// How often the mode and the levels are read. Each time costs some exchanges with the laptop's
    /// controller. The app looks as often.
    /// </summary>
    internal static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(5);

    /// <summary>
    /// For so long slow readings can put off a look that is due, while the laptop has the fans.
    /// With Dynamic or Fixed there is no such end: the look would hold up the next readings, and
    /// only two seconds may pass without one there.
    /// </summary>
    internal static readonly TimeSpan LongestPutOff = TimeSpan.FromSeconds(30);

    internal const string ModeNotRead = "The performance mode could not be read.";

    private readonly IStressService _service;
    private readonly CancellationTokenSource _end = new();
    private CancellationTokenSource? _endOfLimits;
    private Task<ServiceAnswer>? _status;
    private Task<HandoverLimits?>? _limits;
    private Task<PerformanceInForce?>? _look;
    private TimeSpan? _askedAt;
    private TimeSpan? _lookedAt;

    internal ServiceQuestions(IStressService service)
    {
        _service = service;
    }

    /// <summary>Whether the limits were asked for and the question has ended, however it did.</summary>
    internal bool LimitsAreAnswered { get; private set; }

    internal HandoverLimits? GpuLimits { get; private set; }

    /// <summary>How many looks at the mode have failed since the last good one.</summary>
    internal int FailedLooks { get; private set; }

    /// <summary>What was wrong with the last question that failed.</summary>
    internal string? LastError { get; private set; }

    /// <summary>
    /// Returns what has come since the last call, which is one of the two at most. Asks nothing.
    /// </summary>
    internal (ServiceAnswer? Answer, PerformanceInForce? Performance) Collect(TimeSpan now)
    {
        ServiceAnswer? answer = null;
        PerformanceInForce? performance = null;
        if (_status is { IsCompleted: true } status)
        {
            _status = null;
            answer = ResultOf(status);
        }

        if (_look is { IsCompleted: true } look)
        {
            _look = null;
            if (look.IsCompletedSuccessfully && look.Result is null)
            {
                LastError = ModeNotRead;
            }

            performance = ResultOf(look);
            FailedLooks = performance is null ? FailedLooks + 1 : 0;
        }

        if (_limits is { } limits)
        {
            if (limits.IsCompleted)
            {
                _limits = null;
                LimitsAreAnswered = true;
                GpuLimits = ResultOf(limits);
            }
            else if (now - _askedAt >= LimitsWithin)
            {
                _endOfLimits?.Cancel();
            }
        }

        return (answer, performance);
    }

    /// <summary>
    /// Asks the next question when it is time for one and none is open. To be called when the
    /// answers that have come are judged.
    /// </summary>
    /// <param name="now">The time since the order.</param>
    /// <param name="needsGpuLimits">Whether the start waits for them.</param>
    /// <param name="needsTheMode">Whether the start waits for it.</param>
    /// <param name="newReadingTook">
    /// How long the reading took that has just come, or null when none has.
    /// </param>
    /// <param name="mayForceALook">
    /// Whether a look that is long overdue is sent after a slow reading too.
    /// </param>
    internal void AskNext(
        TimeSpan now,
        bool needsGpuLimits,
        bool needsTheMode,
        TimeSpan? newReadingTook,
        bool mayForceALook)
    {
        if (_status is not null || _limits is not null || _look is not null)
        {
            return;
        }

        if (needsGpuLimits)
        {
            _askedAt = now;

            // A new one each time: the last question may have been given up.
            _endOfLimits = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            _limits = Ask(_service.AskGpuLimitsAsync, _endOfLimits.Token);
        }
        else if (needsTheMode
            ? MayLookForTheStart(now)
            : ShouldLook(now, newReadingTook, mayForceALook))
        {
            _lookedAt = now;
            _look = Ask(_service.LookAtPerformanceAsync, _end.Token);
        }
        else if (!(now - _askedAt < Interval))
        {
            _askedAt = now;
            _status = Ask(_service.AskAsync, _end.Token);
        }
    }

    /// <summary>Another mode has other limits, so they have to be asked for again.</summary>
    internal void ForgetGpuLimits()
    {
        LimitsAreAnswered = false;
        GpuLimits = null;
    }

    /// <summary>Gives up what is still asked, and does not wait for it.</summary>
    public void Dispose() => _end.Cancel();

    /// <summary>
    /// At once after a good look that no longer counts, and later after one that failed.
    /// </summary>
    private bool MayLookForTheStart(TimeSpan now) =>
        FailedLooks == 0 || !(now - _lookedAt < BetweenLooks);

    /// <summary>
    /// Only right after a new reading, so that the most time is left until the next one is missed,
    /// and only after a quick one, because then the service is not behind.
    /// </summary>
    private bool ShouldLook(TimeSpan now, TimeSpan? newReadingTook, bool mayForce)
    {
        if (newReadingTook is not { } took || now - _lookedAt < BetweenLooks)
        {
            return false;
        }

        return took < StressRules.UnhurriedReading ||
            (mayForce && now - _lookedAt > BetweenLooks + LongestPutOff);
    }

    private static Task<T> Ask<T>(
        Func<CancellationToken, Task<T>> question,
        CancellationToken cancellationToken)
    {
        try
        {
            return question(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<T>(exception);
        }
    }

    private T? ResultOf<T>(Task<T> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            return task.Result;
        }

        LastError = task.Exception?.GetBaseException().Message ?? "The question was given up.";
        return default;
    }
}
