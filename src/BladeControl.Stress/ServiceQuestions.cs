using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Asks the service again and again, and never waits for it.</summary>
/// <remarks>
/// There is never a second question before the first has ended. The service answers one at a time,
/// and a line of waiting questions would only make the answers older.
/// </remarks>
internal sealed class ServiceQuestions : IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    /// <summary>After that the start goes on without the limits, and the lowest count.</summary>
    internal static readonly TimeSpan LimitsWithin = TimeSpan.FromSeconds(1.5);

    private readonly IStressService _service;
    private readonly CancellationTokenSource _end = new();
    private readonly CancellationTokenSource _endOfLimits;
    private Task<ServiceAnswer>? _status;
    private Task<HandoverLimits?>? _limits;
    private TimeSpan? _askedAt;

    internal ServiceQuestions(IStressService service)
    {
        _service = service;
        _endOfLimits = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
    }

    /// <summary>Whether the limits were asked for and the question has ended, however it did.</summary>
    internal bool LimitsAreAnswered { get; private set; }

    internal HandoverLimits? GpuLimits { get; private set; }

    /// <summary>What was wrong with the last question that failed.</summary>
    internal string? LastError { get; private set; }

    /// <summary>
    /// Returns an answer that has come since the last look, or null, and asks again when it is
    /// time.
    /// </summary>
    internal ServiceAnswer? Look(TimeSpan now, bool needsGpuLimits)
    {
        ServiceAnswer? answer = null;
        if (_status is { IsCompleted: true } status)
        {
            _status = null;
            answer = ResultOf(status);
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
                _endOfLimits.Cancel();
            }
        }

        if (_status is not null || _limits is not null)
        {
            return answer;
        }

        // The limits come first when they are needed: the start waits for them.
        if (needsGpuLimits && !LimitsAreAnswered)
        {
            _askedAt = now;
            _limits = Ask(_service.AskGpuLimitsAsync, _endOfLimits.Token);
        }
        else if (!(now - _askedAt < Interval))
        {
            _askedAt = now;
            _status = Ask(_service.AskAsync, _end.Token);
        }

        return answer;
    }

    /// <summary>Gives up what is still asked, and does not wait for it.</summary>
    public void Dispose() => _end.Cancel();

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
