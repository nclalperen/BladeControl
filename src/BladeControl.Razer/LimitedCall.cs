using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace BladeControl.Razer;

/// <summary>
/// Makes calls into Windows or a driver that may never return, and waits for each only so long.
/// </summary>
/// <remarks>
/// <para>One of these belongs to one thing that is asked, such as a sensor. Each call runs on a
/// thread of its own, so one that hangs holds up nobody. It cannot be ended from here: the thread
/// stays until the call comes back or the process ends.</para>
/// <para>While a call is still out, a new one is refused at once and not started. So nothing
/// overlaps, and a driver that hangs costs one thread and not one for each try. An answer that
/// comes too late is thrown away.</para>
/// </remarks>
internal sealed class LimitedCall(ICallWaiting? waiting = null)
{
    /// <summary>For how long to wait before looking at the clock again.</summary>
    internal static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A step that took longer than this was a time in which BladeControl itself did not run, for
    /// example because the laptop slept. The call could not come back then, so it counts as one
    /// ordinary step.
    /// </summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(500);

    private readonly ICallWaiting _waiting = waiting ?? new SystemCallWaiting();

    /// <summary>The call that is out, or null.</summary>
    private string? _out;

    /// <param name="what">The name of the call for messages, such as "GPU reading".</param>
    /// <param name="call">
    /// Must not write to anything its caller reads: it can still be running long after this returns.
    /// </param>
    /// <param name="limit">What the call may use, and what is left of it afterwards.</param>
    /// <param name="late">
    /// Gets an answer that came too late, for one that has to be closed. A new call is refused until
    /// this is done.
    /// </param>
    /// <exception cref="CallNotBackException">
    /// It did not come back in time or was not started. Every other exception is the call's own.
    /// </exception>
    internal T Run<T>(string what, Func<T> call, CallLimit limit, Action<T>? late = null)
    {
        // For the proof only: as before, the caller itself waits for as long as the call takes.
        if (_waiting is not null)
        {
            return call();
        }

        if (limit.Left <= TimeSpan.Zero)
        {
            throw new CallNotBackException(
                $"The {what} was not started: the {limit} were used up before it.",
                wasStarted: false);
        }

        if (Interlocked.CompareExchange(ref _out, what, null) is { } before)
        {
            throw new CallNotBackException(
                $"The {what} was not started: the {before} before it has not come back.",
                wasStarted: false);
        }

        // Decides between an answer and the end of the limit when both come at the same moment.
        var decision = new object();
        bool isBack = false;
        bool isGivenUp = false;
        T? answer = default;
        ExceptionDispatchInfo? failure = null;
        using var back = new ManualResetEvent(false);
        var thread = new Thread(() =>
        {
            T? result = default;
            ExceptionDispatchInfo? thrown = null;
            try
            {
                result = call();
            }
            catch (Exception exception)
            {
                // Out of a thread it would end the process. It is thrown again where it is awaited.
                thrown = ExceptionDispatchInfo.Capture(exception);
            }

            lock (decision)
            {
                if (!isGivenUp)
                {
                    answer = result;
                    failure = thrown;
                    isBack = true;

                    // Before the signal, because the next call may follow it at once.
                    Volatile.Write(ref _out, null);
                    _ = back.Set();
                    return;
                }
            }

            if (thrown is null)
            {
                try
                {
                    late?.Invoke(result!);
                }
                catch (Exception)
                {
                    // Nobody waits for this any more.
                }
            }

            Volatile.Write(ref _out, null);
        })
        {
            IsBackground = true,
            Name = $"BladeControl {what}"
        };
        try
        {
            thread.Start();
        }
        catch
        {
            Volatile.Write(ref _out, null);
            throw;
        }

        WaitFor(back, limit);
        lock (decision)
        {
            if (!isBack)
            {
                isGivenUp = true;
                throw new CallNotBackException(
                    $"The {what} did not come back within {limit}.",
                    wasStarted: true);
            }
        }

        failure?.Throw();
        return answer!;
    }

    private void WaitFor(WaitHandle back, CallLimit limit)
    {
        while (limit.Left > TimeSpan.Zero)
        {
            TimeSpan step = limit.Left < Step ? limit.Left : Step;
            TimeSpan began = _waiting.Now;
            bool isBack = _waiting.Wait(back, step);
            TimeSpan took = _waiting.Now - began;
            if (took > LongestStep || (!isBack && took < step))
            {
                took = step;
            }

            limit.Use(took);
            if (isBack)
            {
                return;
            }
        }
    }
}

/// <summary>How long a call may take. Several calls in a row can share one.</summary>
internal sealed class CallLimit(TimeSpan whole)
{
    private readonly TimeSpan _whole = whole;

    internal TimeSpan Left { get; private set; } = whole;

    internal void Use(TimeSpan time) => Left = time < Left ? Left - time : TimeSpan.Zero;

    /// <summary>The whole of it, for messages.</summary>
    public override string ToString() =>
        _whole.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " seconds";
}

/// <summary>A call did not come back in time, or was not started because of that.</summary>
internal sealed class CallNotBackException(string message, bool wasStarted) : Exception(message)
{
    /// <summary>False when nothing was asked, so nothing can have happened either.</summary>
    internal bool WasStarted { get; } = wasStarted;
}

/// <summary>The clock and the waiting of <see cref="LimitedCall"/>. Tests have their own.</summary>
internal interface ICallWaiting
{
    /// <summary>A clock that is never set, and that goes on while the laptop sleeps.</summary>
    TimeSpan Now { get; }

    /// <summary>Waits for a call.</summary>
    /// <returns>True when the call is back, false when the time is over.</returns>
    bool Wait(WaitHandle back, TimeSpan time);
}

internal sealed class SystemCallWaiting : ICallWaiting
{
    public TimeSpan Now => Stopwatch.GetElapsedTime(0);

    public bool Wait(WaitHandle back, TimeSpan time) => back.WaitOne(time);
}
