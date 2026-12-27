namespace BladeControl.Razer;

/// <summary>Gives every exchange with the laptop a limit, so that one that hangs holds up nobody.</summary>
/// <remarks>
/// <para>An exchange has <see cref="LongestExchange"/>. Then it has failed like any other one that got
/// no answer, whatever comes later, and Windows is asked to cut it. If that works, the next exchange
/// goes its usual way. Whether the laptop took what was cut, nobody knows.</para>
/// <para>While one is still out, nothing more is sent: two at once could mix up the answers, and an
/// old order could arrive after a new one. The first exchange after it waits a moment, because one that
/// is only slow is often back soon. If it waited in vain, all further ones are refused at once until
/// the old one is back.</para>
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
    internal static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(15);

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

    public RazerDeviceInfo DeviceInfo => _transport.DeviceInfo;

    public bool HasOneOut => _calls.HasOneOut;

    /// <exception cref="CallNotBackException">
    /// It did not come back in time, or was not sent. Every other exception is the exchange's own.
    /// </exception>
    public RazerTransportResponse Exchange(RazerTransportRequest request)
    {
        lock (_oneAtATime)
        {
            if (LongestExchange > TimeSpan.Zero)
            {
                return Send(() => _transport.Exchange(request));
            }

            CallLimit? leftForTheEnd = _leftForTheEnd;
            WaitForTheOneBefore(leftForTheEnd);
            CallLimit limit = Limit(LongestExchange, leftForTheEnd);
            if (limit.Left <= TimeSpan.Zero)
            {
                throw new CallNotBackException(
                    "Not sent: the service ends, and its time for the laptop is used up.",
                    wasStarted: false);
            }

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
                    cut: one.Cut);
            }
            catch (Exception exception) when (
                exception is not CallNotBackException && !one.HasBegun)
            {
                // Windows had no thread or no event for it. Nothing was sent, and nothing is out. A
                // handover must not fail because of that, so it goes the way without a limit.
                return Send(() => _transport.Exchange(request));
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
        if (_calls.HasOneOut &&
            (_waitedInVain ||
             !_calls.WaitForAnOlderCall(
                 Limit(LimitedCall.LongestWaitForAnOlderCall, leftForTheEnd))))
        {
            _waitedInVain = true;
            throw new CallNotBackException(
                "Not sent: the exchange before it has not come back.",
                wasStarted: false);
        }

        _waitedInVain = false;
    }

    private static CallLimit Limit(TimeSpan whole, CallLimit? leftForTheEnd) => new(
        leftForTheEnd is { } end && end.Left < whole ? end.Left : whole,
        leftForTheEnd);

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
