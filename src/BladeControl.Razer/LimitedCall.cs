using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace BladeControl.Razer;

/// <summary>
/// Makes calls into Windows or a driver that may never return, and waits for each only so long.
/// </summary>
/// <remarks>
/// <para>One of these belongs to one thing that is asked, such as a sensor. Each call runs on a
/// thread of its own, so one that hangs holds up nobody. No thread is ended from here: it stays until
/// the call comes back or the process ends. A caller that knows how can ask for the call to be cut
/// short.</para>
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

    /// <summary>How often a call that is over its limit is cut.</summary>
    internal static readonly TimeSpan TimeBetweenCuts = TimeSpan.FromMilliseconds(100);

    /// <summary>For how long that is tried at most, on top of the limit.</summary>
    internal static readonly TimeSpan LongestCutting = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A step that took longer than this was a time in which BladeControl itself did not run, for
    /// example because the laptop slept. The call could not come back then, so it counts as one
    /// ordinary step.
    /// </summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(500);

    private readonly ICallWaiting _waiting = waiting ?? new SystemCallWaiting();

    /// <summary>How the thread of a call is started. Another way is for tests.</summary>
    internal Action<Thread> StartThread { get; init; } = thread => thread.Start();

    /// <summary>Guards the two below, which always change together.</summary>
    private readonly object _outLock = new();

    /// <summary>
    /// Set while no call is out. Never disposed, because a call can come back at any time.
    /// </summary>
    private readonly ManualResetEvent _nothingIsOut = new(true);

    /// <summary>The call that is out, or null.</summary>
    private string? _out;

    /// <summary>Whether a call has not come back yet. Nothing new is started then.</summary>
    internal bool HasOneOut
    {
        get
        {
            lock (_outLock)
            {
                return _out is not null;
            }
        }
    }

    /// <summary>Waits for the call that is out, if there is one.</summary>
    /// <returns>True when nothing is out any more.</returns>
    internal bool WaitForAnOlderCall(CallLimit atMost) =>
        !HasOneOut || WaitFor(_nothingIsOut, atMost, atMost);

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
    /// <param name="cut">
    /// Asks for this one call to be cut short. It is used once the limit is over, again and again until
    /// the call is back or <see cref="LongestCutting"/> is over. The call has failed all the same, but
    /// the next one does not have to wait for it. Must neither wait nor throw.
    /// </param>
    /// <param name="longestCutting">Less than <see cref="LongestCutting"/>, where time is short.</param>
    /// <exception cref="CallNotBackException">
    /// It did not come back in time or was not started. Every other exception is the call's own.
    /// </exception>
    internal T Run<T>(
        string what,
        Func<T> call,
        CallLimit limit,
        Action<T>? late = null,
        bool waitsForAnOlderCall = true,
        Action? cut = null,
        TimeSpan? longestCutting = null)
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
            StartThread(thread);
        }
        catch
        {
            NothingIsOut();
            throw;
        }

        _ = WaitFor(back, limit, limit);
        lock (decision)
        {
            isGivenUp = !isBack;
        }

        if (isGivenUp)
        {
            if (cut is not null)
            {
                CutUntilNothingIsOut(
                    cut,
                    new CallLimit(longestCutting ?? LongestCutting, partOf: limit));
            }

            throw new CallNotBackException(
                $"The {what} did not come back within {limit}.",
                wasStarted: true);
        }

        failure?.Throw();
        return answer!;
    }

    /// <summary>Only for the call that was just given up: nothing else can be out then.</summary>
    private void CutUntilNothingIsOut(Action cut, CallLimit cutting)
    {
        do
        {
            cut();
        }
        while (!WaitFor(_nothingIsOut, cutting, new CallLimit(TimeBetweenCuts)) &&
            cutting.Left > TimeSpan.Zero);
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
/// <param name="whole">The time it begins with.</param>
/// <param name="partOf">A longer limit for several of them, which this one uses up as well.</param>
internal sealed class CallLimit(TimeSpan whole, CallLimit? partOf = null)
{
    private readonly TimeSpan _whole = whole;

    internal TimeSpan Left { get; private set; } = whole;

    internal void Use(TimeSpan time)
    {
        Left = time < Left ? Left - time : TimeSpan.Zero;
        partOf?.Use(time);
    }

    /// <summary>The whole of it, for messages.</summary>
    public override string ToString() =>
        _whole.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " seconds";
}

/// <summary>A call did not come back in time, or was not started because of that.</summary>
internal sealed class CallNotBackException(string message, bool wasStarted) : Exception(message)
{
    /// <summary>False when nothing was asked, so nothing can have happened either.</summary>
    internal bool WasStarted { get; } = wasStarted;

    /// <summary>
    /// Nothing was asked, and only because the service ends and its time is used up. That says nothing
    /// about the laptop.
    /// </summary>
    internal bool IsForLackOfTime { get; init; }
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
