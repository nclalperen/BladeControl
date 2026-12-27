namespace BladeControl.Razer;

/// <summary>Gives every exchange with the laptop a limit, so that one that hangs holds up nobody.</summary>
/// <remarks>
/// <para>An exchange has <see cref="LongestExchange"/>. Then it has failed like any other one that got
/// no answer, whatever comes later, and Windows is asked to cut it. If that works, the next exchange
/// goes its usual way. Whether the laptop took what was cut, nobody knows.</para>
/// <para>While one is still out, nothing more is sent: two at once could mix up the answers, and an
/// old order could arrive after a new one. The first exchange after it waits a moment, because one that
/// is only slow is often back soon. If it waited in vain, all further ones are refused at once until
/// the old one is back. Only a handover at the end of the service waits with all the time that is
/// left.</para>
/// <para>Nothing is ever sent again from here.</para>
/// </remarks>
internal sealed class LimitedExchanges(
    IRazerTransport transport,
    ICallCutter? cutter = null,
    LimitedCall? calls = null) : IRazerTransport
{
    /// <summary>About 65 times what one normally takes.</summary>
    internal static readonly TimeSpan LongestExchange = TimeSpan.FromSeconds(2);

    /// <summary>
    /// What all exchanges have together once the service ends, with the waiting and the cutting. The
    /// service has 25 seconds for its end, and the sensors need some of them.
    /// </summary>
    internal static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(11);

    /// <summary>
    /// How much of that a check or a command that is still going on has to leave for giving the fans
    /// back.
    /// </summary>
    internal static readonly TimeSpan LeastForTheHandover = TimeSpan.FromSeconds(5);

    /// <summary>
    /// What the questions of that handover have to leave once the laptop has become slow: enough for one
    /// "Auto" to each fan. The look before it has six questions and could use up everything. Once both
    /// were sent, a look before a second "Auto" leaves half of what there is for that one instead.
    /// </summary>
    internal static readonly TimeSpan LeastForTheOrders = 2 * LongestExchange;

    /// <summary>One normally takes about 31 milliseconds.</summary>
    internal static readonly TimeSpan SlowExchange = TimeSpan.FromSeconds(0.5);

    /// <summary>The end of the service does not wait longer for the handle to the laptop.</summary>
    internal static readonly TimeSpan LongestClosing = TimeSpan.FromSeconds(1);

    private readonly IRazerTransport _transport =
        transport ?? throw new ArgumentNullException(nameof(transport));
    private readonly LimitedCall _calls = calls ?? new LimitedCall();

    /// <summary>Held by the caller of an exchange, not by its thread.</summary>
    private readonly object _oneAtATime = new();

    /// <summary>Guards the two below. Never held during an exchange.</summary>
    private readonly object _closing = new();
    private bool _isClosed;

    /// <summary>True while a thread uses the handle to the laptop, however long that takes.</summary>
    private bool _isInUse;

    /// <summary>True when the exchange that is out was already waited for in vain.</summary>
    private bool _waitedInVain;

    /// <summary>What is left for the end of the service, or null before it.</summary>
    private volatile CallLimit? _leftForTheEnd;

    /// <summary>Whether the last exchange since the end began was a slow one.</summary>
    private bool _isSlow;

    public RazerDeviceInfo DeviceInfo => _transport.DeviceInfo;

    public bool HasOneOut => _calls.HasOneOut;

    /// <summary>Set and read by the one caller whose turn it is.</summary>
    public bool IsForAHandover { get; set; }

    /// <summary>The same.</summary>
    public bool IsBeforeASecondAuto { get; set; }

    /// <exception cref="CallNotBackException">
    /// It did not come back in time, or was not sent. Every other exception is the exchange's own.
    /// </exception>
    public RazerTransportResponse Exchange(RazerTransportRequest request)
    {
        lock (_oneAtATime)
        {
            CallLimit? leftForTheEnd = _leftForTheEnd;
            WaitForTheOneBefore(leftForTheEnd);
            TimeSpan leftBefore = leftForTheEnd?.Left ?? TimeSpan.Zero;
            CallLimit limit = Limit(LongestExchange, leftForTheEnd, request.IsAQuestion);

            // A check or a command begins none that would be given up early: that would look like a laptop
            // that hangs, and would lock.
            if (limit.Left <= TimeSpan.Zero ||
                (leftForTheEnd is not null && !IsForAHandover && limit.Left < LongestExchange))
            {
                throw new CallNotBackException(
                    "Not sent: the service ends, and there is no time left for this.",
                    wasStarted: false)
                {
                    IsForLackOfTime = true
                };
            }

            // Cutting only makes way for the next exchange. At the very end there is none.
            TimeSpan? longestCutting = leftForTheEnd is null
                ? null
                : Longer(
                    Shorter(LimitedCall.LongestCutting, leftForTheEnd.Left - limit.Left),
                    LimitedCall.TimeBetweenCuts);
            var one = new OneExchange(cutter);
            try
            {
                return _calls.Run(
                    "exchange with the laptop",
                    () =>
                    {
                        one.HasBegun = true;
                        return Send(() => one.Make(() => _transport.Exchange(request)));
                    },
                    limit,
                    waitsForAnOlderCall: false,
                    cut: one.Cut,
                    longestCutting: longestCutting);
            }
            catch (Exception exception) when (
                exception is not CallNotBackException && !one.HasBegun)
            {
                // Windows had no thread or no event for it. Nothing was sent, and nothing is out. A
                // handover must not fail because of that, so it goes the way without a limit.
                return Send(() => _transport.Exchange(request));
            }
            finally
            {
                _isSlow = leftForTheEnd is not null &&
                    leftBefore - leftForTheEnd.Left > SlowExchange;
            }
        }
    }

    public void BeginTheEnd() =>
        _leftForTheEnd ??= new CallLimit(LongestEnd);

    /// <summary>Closes the handle to the laptop, but never under an exchange that is still out.</summary>
    /// <remarks>
    /// Windows may give the number of a closed handle to something else, and closing does not end the
    /// exchange. So its own thread closes it as soon as it is back. If it never is, Windows does at the
    /// end of the process.
    /// </remarks>
    public void Dispose()
    {
        lock (_closing)
        {
            if (_isClosed)
            {
                return;
            }

            _isClosed = true;
            if (_isInUse)
            {
                return;
            }
        }

        try
        {
            _ = _calls.Run(
                "closing of the laptop",
                () =>
                {
                    _transport.Dispose();
                    return true;
                },
                new CallLimit(LongestClosing),
                waitsForAnOlderCall: false);
        }
        catch (Exception)
        {
            // The end must not wait for it or fail because of it. Windows closes what is left open.
        }
    }

    private void WaitForTheOneBefore(CallLimit? leftForTheEnd)
    {
        // Nobody tries again after the end of the service. So the handover waits as long as it can,
        // also after an earlier wait in vain.
        bool isTheLastChance = leftForTheEnd is not null && IsForAHandover;
        if (_calls.HasOneOut &&
            ((_waitedInVain && !isTheLastChance) ||
             !_calls.WaitForAnOlderCall(isTheLastChance
                 ? new CallLimit(leftForTheEnd!.Left, leftForTheEnd)
                 : Limit(LimitedCall.LongestWaitForAnOlderCall, leftForTheEnd))))
        {
            _waitedInVain = true;
            throw new CallNotBackException(
                "Not sent: the exchange before it has not come back.",
                wasStarted: false);
        }

        _waitedInVain = false;
    }

    private CallLimit Limit(TimeSpan whole, CallLimit? leftForTheEnd, bool isAQuestion = false)
    {
        if (leftForTheEnd is null)
        {
            return new CallLimit(whole);
        }

        // What is no handover can also need the cutting on top of its limit.
        TimeSpan isKept = !IsForAHandover
            ? LeastForTheHandover + LimitedCall.LongestCutting
            : IsBeforeASecondAuto
                ? leftForTheEnd.Left / 2
                : isAQuestion && _isSlow
                    ? LeastForTheOrders
                    : TimeSpan.Zero;
        return new CallLimit(
            Shorter(whole, Longer(leftForTheEnd.Left - isKept, TimeSpan.Zero)),
            leftForTheEnd);
    }

    private static TimeSpan Shorter(TimeSpan one, TimeSpan other) => one < other ? one : other;

    private static TimeSpan Longer(TimeSpan one, TimeSpan other) => one > other ? one : other;

    private RazerTransportResponse Send(Func<RazerTransportResponse> exchange)
    {
        lock (_closing)
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            _isInUse = true;
        }

        try
        {
            return exchange();
        }
        finally
        {
            bool closes;
            lock (_closing)
            {
                _isInUse = false;
                closes = _isClosed;
            }

            if (closes)
            {
                _transport.Dispose();
            }
        }
    }

    /// <summary>
    /// One exchange and the means to cut it. Each has its own, so a cut that comes too late can hit
    /// no other one.
    /// </summary>
    private sealed class OneExchange(ICallCutter? cutter)
    {
        private volatile ICuttableCall? _cuttable;
        private volatile bool _hasBegun;

        /// <summary>False means for certain that nothing was sent.</summary>
        internal bool HasBegun
        {
            get => _hasBegun;
            set => _hasBegun = value;
        }

        internal RazerTransportResponse Make(Func<RazerTransportResponse> exchange)
        {
            try
            {
                _cuttable = cutter?.Begin();
            }
            catch (Exception)
            {
                // Then it cannot be cut. That is no reason not to make it.
            }

            try
            {
                return exchange();
            }
            finally
            {
                try
                {
                    _cuttable?.Dispose();
                }
                catch (Exception)
                {
                    // The answer matters more.
                }
            }
        }

        internal void Cut()
        {
            try
            {
                _cuttable?.Cut();
            }
            catch (Exception)
            {
                // Whether it worked shows only when the exchange comes back.
            }
        }
    }
}

/// <summary>Can end a call into Windows early. Tests have their own.</summary>
internal interface ICallCutter
{
    /// <summary>Is called on the thread that makes the one call, right before it.</summary>
    /// <returns>What can cut it, or null when that is not possible.</returns>
    ICuttableCall? Begin();
}

/// <summary>
/// The one call that a thread is making. The thread disposes it right after the call; from then on
/// <see cref="Cut"/> does nothing.
/// </summary>
internal interface ICuttableCall : IDisposable
{
    /// <summary>Asks for the call to be ended and does not wait for that.</summary>
    void Cut();
}
