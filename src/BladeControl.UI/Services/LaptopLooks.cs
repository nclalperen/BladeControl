using BladeControl.Runtime;

namespace BladeControl.UI.Services;

/// <summary>
/// What the app may say from its own readings of the laptop: who has the fans, which mode is on,
/// and which GPU limits belong to that mode. And when it has to look again.
/// </summary>
/// <remarks>
/// <para>Only for a service that is Stopped. In every other state its status says who has the
/// fans, and it is not asked.</para>
/// <para>The readiness report names GPU limits but no mode, and the driver can lag behind a
/// change. So the limits count only if the same mode and levels were seen right before the report
/// and right after it, and the report was asked for some seconds after the last change.</para>
/// <para>Readings come from the poll loop and from the pages, so everything is locked.</para>
/// </remarks>
internal sealed class LaptopLooks
{
    private readonly object _sync = new();
    private readonly Func<DateTimeOffset> _now;

    private bool _windowOnScreen;

    /// <summary>Counts readings in the order in which they were asked for.</summary>
    private long _readings;

    /// <summary>Readings up to this one say nothing about the laptop as it is now.</summary>
    private long _voidUpTo;
    private DateTimeOffset? _lastAskedAt;

    private PerformanceStateDto? _state;
    private DateTimeOffset _stateAskedAt;
    private long _stateReading;

    /// <summary>Since the last answer a reading got none, so that answer is not "right before".</summary>
    private bool _lastReadingFailed;

    /// <summary>A window was opened, and no reading asked for since has ended.</summary>
    private bool _justOpened;

    /// <summary>The last reading got no answer, and nothing has changed since.</summary>
    private bool _noAnswer;

    private ModeAndLevels? _mode;
    private DateTimeOffset _modeChangedAt;

    /// <summary>Goes up with every change, so that a report from before it is recognised.</summary>
    private long _modeGeneration;

    private bool _reportWanted;

    /// <summary>A report got no answer. It is asked for again after the next look.</summary>
    private bool _reportMissed;
    private HandoverLimits? _limits;

    /// <summary>Limits from a report that no later look has confirmed yet.</summary>
    private HandoverLimits? _unconfirmedLimits;
    private long _unconfirmedAfterReading;

    /// <summary>Since when the limits are missing. Null while no window was open yet.</summary>
    private DateTimeOffset? _waitingSince;

    /// <summary>
    /// A look or a report failed since then, or the driver named no limits. A new mode or a newly opened
    /// window begins anew.
    /// </summary>
    private bool _waitFailed;

    public LaptopLooks(Func<DateTimeOffset> now)
    {
        _now = now;
    }

    /// <summary>A reading that was asked for, and when.</summary>
    public readonly record struct Reading(long Number, DateTimeOffset AskedAt);

    /// <summary>A report that was asked for right after a look at this mode.</summary>
    public readonly record struct Report(long ModeGeneration);

    private readonly record struct ModeAndLevels(
        string Zone1Mode,
        string Zone2Mode,
        string CpuLevel,
        string GpuLevel)
    {
        public static ModeAndLevels Of(PerformanceStateDto state) => new(
            state.Mode.Zone1PerformanceMode,
            state.Mode.Zone2PerformanceMode,
            state.CpuLevel,
            state.GpuLevel);
    }

    /// <summary>The last reading, or null when there is none or it is too old.</summary>
    public PerformanceStateDto? Known
    {
        get
        {
            lock (_sync)
            {
                return KnownLocked;
            }
        }
    }

    /// <summary>
    /// Nothing is known yet, but an answer is on its way or about to be asked for. False once one
    /// failed or became too old.
    /// </summary>
    public bool IsReading
    {
        get
        {
            lock (_sync)
            {
                return IsReadingLocked;
            }
        }
    }

    /// <summary>The limits that belong to <see cref="Known"/>, or null when not known.</summary>
    public HandoverLimits? GpuLimits
    {
        get
        {
            lock (_sync)
            {
                return KnownLocked is null ? null : _limits;
            }
        }
    }

    /// <summary>
    /// <see cref="GpuLimits"/> are only not known yet: a look, a report or the look that confirms it is
    /// under way or about to be asked for. False once one failed, the driver named none, or they have
    /// been missing for too long.
    /// </summary>
    public bool AreLimitsOnTheirWay
    {
        get
        {
            lock (_sync)
            {
                if (!_windowOnScreen || _waitFailed || _waitingSince is not { } since ||
                    Since(since) > RuntimeConnection.OldestKnownAnswer)
                {
                    return false;
                }

                return KnownLocked is null ? IsReadingLocked : _limits is null;
            }
        }
    }

    /// <summary>True when it is time for the next regular look.</summary>
    public bool IsDue
    {
        get
        {
            lock (_sync)
            {
                return _windowOnScreen &&
                    (_lastAskedAt is not { } last ||
                     Since(last) >= RuntimeConnection.LookInterval);
            }
        }
    }

    /// <summary>True when a report asked for now could name the limits that are missing.</summary>
    public bool WantsReport
    {
        get
        {
            lock (_sync)
            {
                return _reportWanted && ReportWouldCount;
            }
        }
    }

    private PerformanceStateDto? KnownLocked =>
        _state is not null && Since(_stateAskedAt) <= RuntimeConnection.OldestKnownAnswer
            ? _state
            : null;

    private bool IsReadingLocked =>
        KnownLocked is null && !_noAnswer && (_state is null || _justOpened);

    private bool ReportWouldCount =>
        _windowOnScreen &&
        KnownLocked is not null &&
        !_lastReadingFailed &&
        Since(_modeChangedAt) >= RuntimeConnection.LimitsSettleTime;

    public void SetWindowOnScreen(bool onScreen)
    {
        lock (_sync)
        {
            if (_windowOnScreen == onScreen)
            {
                return;
            }

            _windowOnScreen = onScreen;
            if (onScreen)
            {
                _lastAskedAt = null;
                _justOpened = true;
                _noAnswer = false;
                _reportWanted = _limits is null;
                BeginWait();
            }
            else
            {
                // The next look may be hours away, and that is not "right after" the report.
                _unconfirmedLimits = null;
            }
        }
    }

    public Reading BeginReading()
    {
        lock (_sync)
        {
            DateTimeOffset now = _now();
            _lastAskedAt = now;
            return new Reading(++_readings, now);
        }
    }

    /// <summary>Takes in an answer.</summary>
    /// <returns>False when something newer is known already, or the answer was overtaken.</returns>
    public bool Accept(Reading reading, PerformanceStateDto state)
    {
        lock (_sync)
        {
            if (reading.Number <= _voidUpTo || reading.Number <= _stateReading)
            {
                return false;
            }

            _state = state;
            _stateAskedAt = reading.AskedAt;
            _stateReading = reading.Number;
            _lastReadingFailed = false;
            _justOpened = false;
            _noAnswer = false;
            _reportWanted |= _reportMissed;
            _reportMissed = false;

            ModeAndLevels mode = ModeAndLevels.Of(state);
            if (_mode != mode)
            {
                // The first look belongs to the wait that is under way, unless that one failed.
                if (_mode is not null || _waitFailed)
                {
                    BeginWait();
                }

                _mode = mode;
                _modeChangedAt = _now();
                _modeGeneration++;
                _limits = null;
                _unconfirmedLimits = null;
                _reportWanted = true;
            }
            else if (_unconfirmedLimits is not null && reading.Number > _unconfirmedAfterReading)
            {
                _limits = _unconfirmedLimits;
                _unconfirmedLimits = null;
            }

            _waitFailed &= _limits is null;
            return true;
        }
    }

    /// <summary>A reading got no usable answer, so nothing vouches for a report before it.</summary>
    public void Fail(Reading reading)
    {
        lock (_sync)
        {
            if (reading.Number <= _stateReading)
            {
                return;
            }

            _lastReadingFailed = true;
            if (reading.Number > _voidUpTo)
            {
                _justOpened = false;
                _noAnswer = true;
                _waitFailed = true;
            }

            if (_unconfirmedLimits is not null && reading.Number > _unconfirmedAfterReading)
            {
                _unconfirmedLimits = null;
                _reportWanted = _limits is null;
            }
        }
    }

    /// <summary>
    /// The app is changing something, so every reading so far is about the time before.
    /// </summary>
    public void ForgetState()
    {
        lock (_sync)
        {
            ForgetStateLocked();
        }
    }

    /// <summary>
    /// The app itself stood still for a while, and the last look is too old now. That nobody looked
    /// since is no failure, so the fans are only being read again.
    /// </summary>
    public void ForgetOldState()
    {
        lock (_sync)
        {
            if (_state is not null && KnownLocked is null)
            {
                ForgetStateLocked();
            }

            // Nobody waited meanwhile. What had failed before stays so.
            if (!_waitFailed)
            {
                BeginWait();
            }
        }
    }

    /// <summary>
    /// The mode may have changed unseen. The next look counts as a change, whatever it shows.
    /// </summary>
    public void ForgetMode()
    {
        lock (_sync)
        {
            ForgetStateLocked();
            BeginWait();
            _mode = null;
            _modeGeneration++;
            _limits = null;
            _unconfirmedLimits = null;
            _reportWanted = false;
            _reportMissed = false;
        }
    }

    /// <summary>
    /// To be called when a report is asked for, for whatever reason. Null when what it says about
    /// the limits cannot be tied to a mode.
    /// </summary>
    public Report? BeginReport()
    {
        lock (_sync)
        {
            if (!ReportWouldCount)
            {
                return null;
            }

            _reportWanted = false;
            return new Report(_modeGeneration);
        }
    }

    public void AcceptReport(Report report, HandoverLimits? limits)
    {
        lock (_sync)
        {
            if (report.ModeGeneration != _modeGeneration || !_windowOnScreen)
            {
                return;
            }

            if (_limits != limits)
            {
                if (_limits is not null)
                {
                    BeginWait();
                }

                _limits = null;
            }

            _waitFailed |= limits is null;
            _unconfirmedLimits = limits;
            _unconfirmedAfterReading = _readings;
        }
    }

    public void FailReport(Report report)
    {
        lock (_sync)
        {
            if (report.ModeGeneration == _modeGeneration && _limits is null)
            {
                _reportMissed = true;
                _waitFailed = true;
            }
        }
    }

    private void ForgetStateLocked()
    {
        if (_limits is not null)
        {
            // They were known, and are hidden only until the next look.
            BeginWait();
        }

        _voidUpTo = _readings;
        _noAnswer = false;
        _state = null;
        _lastAskedAt = null;
    }

    private void BeginWait()
    {
        _waitingSince = _now();
        _waitFailed = false;
    }

    private TimeSpan Since(DateTimeOffset moment) =>
        RuntimeConnection.Elapsed(moment, _now());
}
