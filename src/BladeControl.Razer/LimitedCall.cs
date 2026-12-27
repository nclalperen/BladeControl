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
/// <para>While a call is still out, a new one waits a moment for it and is then refused and not
/// started. So nothing overlaps, and a driver that hangs costs one thread and not one for each try.
/// The moment is there because one that is only slow is often back very soon. An answer that comes
/// too late is thrown away.</para>
/// </remarks>
internal sealed class LimitedCall(ICallWaiting? waiting = null)
{
    /// <summary>For how long to wait before looking at the clock again.</summary>
    internal static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    /// <summary>How long a new call waits at most for an older one that is still out.</summary>
    internal static readonly TimeSpan LongestWaitForAnOlderCall = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A step that took longer than this was a time in which BladeControl itself did not run, for
    /// example because the laptop slept. The call could not come back then, so it counts as one
    /// ordinary step.
    /// </summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(500);

    private readonly ICallWaiting _waiting = waiting ?? new SystemCallWaiting();

    /// <summary>Guards the two below, which always change together.</summary>
    private readonly object _outLock = new();

    /// <summary>
    /// Set while no call is out. Never disposed, because a call can come back at any time.
    /// </summary>
    private readonly ManualResetEvent _nothingIsOut = new(true);

    /// <summary>The call that is out, or null.</summary>
    private string? _out;

    /// <param name="what">The name of the call for messages, such as "GPU reading".</param>
    /// <param name="call">
    /// Must not write to anything its caller reads: it can still be running long after this returns.
    /// </param>
    /// <param name="limit">
    /// What the call may use, and what is left of it afterwards. Waiting for an older call uses it too.
    /// </param>
    /// <param name="late">
    /// Gets an answer that came too late, for one that has to be closed. A new call is refused until
    /// this is done.
    /// </param>
    /// <param name="waitsForAnOlderCall">
    /// False where time is short: then an older call that is still out refuses this one at once.
    /// </param>
    /// <exception cref="CallNotBackException">
    /// It did not come back in time or was not started. Every other exception is the call's own.
    /// </exception>
    internal T Run<T>(
        string what,
        Func<T> call,
        CallLimit limit,
        Action<T>? late = null,
        bool waitsForAnOlderCall = true)
    {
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
                    NothingIsOut();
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

            NothingIsOut();
        })
        {
            IsBackground = true,
            Name = $"BladeControl {what}"
        };

        // As late as this, so that nothing can fail between it and the start of the call. The call
        // would count as out for ever.
        TakeTheTurn(what, limit, waitsForAnOlderCall);
        try
        {
            thread.Start();
        }
        catch
        {
            NothingIsOut();
            throw;
        }

        _ = WaitFor(back, limit, limit);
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

    /// <summary>Marks this call as the one that is out, or refuses it.</summary>
    private void TakeTheTurn(string what, CallLimit limit, bool waitsForAnOlderCall)
    {
        var turn = new CallLimit(waitsForAnOlderCall ? LongestWaitForAnOlderCall : TimeSpan.Zero);
        while (true)
        {
            if (limit.Left <= TimeSpan.Zero)
            {
                throw new CallNotBackException(
                    $"The {what} was not started: the {limit} were used up before it.",
                    wasStarted: false);
            }

            string before;
            lock (_outLock)
            {
                if (_out is null)
                {
                    _out = what;
                    _ = _nothingIsOut.Reset();
                    return;
                }

                before = _out;
            }

            if (!WaitFor(_nothingIsOut, limit, turn))
            {
                throw new CallNotBackException(
                    $"The {what} was not started: the {before} before it has not come back.",
                    wasStarted: false);
            }
        }
    }

    private void NothingIsOut()
    {
        lock (_outLock)
        {
            _out = null;
            _ = _nothingIsOut.Set();
        }
    }

    /// <summary>Waits until the first of the two limits is used up, and counts for both.</summary>
    /// <returns>True when it is back.</returns>
    private bool WaitFor(WaitHandle back, CallLimit limit, CallLimit turn)
    {
        while (limit.Left > TimeSpan.Zero && turn.Left > TimeSpan.Zero)
        {
            TimeSpan left = limit.Left < turn.Left ? limit.Left : turn.Left;
            TimeSpan step = left < Step ? left : Step;
            TimeSpan began = _waiting.Now;
            bool isBack = _waiting.Wait(back, step);
            TimeSpan took = _waiting.Now - began;
            if (took > LongestStep || (!isBack && took < step))
            {
                took = step;
            }

            limit.Use(took);
            if (turn != limit)
            {
                turn.Use(took);
            }

            if (isBack)
            {
                return true;
            }
        }

        return false;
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
