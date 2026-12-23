using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    /// <summary>How long a message that only says something worked stays on screen.</summary>
    public static readonly TimeSpan SuccessMessageTime = TimeSpan.FromSeconds(8);

    private static long s_statusRevision;
    private string? _statusMessage;
    private string? _briefMessage;
    private Claim? _claim;
    private bool _claimHolds = true;
    private Func<string?>? _describeEnd;
    private string? _spokenResult;
    private long _statusMessageRevision;
    private DateTimeOffset _reportedAt;
    private bool _statusIsError;
    private bool _statusIsNews;
    private int _commandsRunning;
    private bool _lockedDuringCommand;
    private bool _isInView;

    protected PageViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        string key,
        string title)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Lifetime = lifetime;
        Key = key;
        Title = title;
    }

    public RuntimeConnection Connection { get; }

    public string Key { get; }

    public string Title { get; }

    // Screen readers read a listed item by its text.
    public override string ToString() => Title;

    /// <summary>Whether someone can see it now. It is read again each time it comes into view.</summary>
    public bool IsInView
    {
        get => _isInView;
        internal set
        {
            if (Set(ref _isInView, value) && value)
            {
                Activate();
            }
        }
    }

    /// <summary>Last operation result. The runtime's own reason is always kept, word for word.</summary>
    public string? StatusMessage
    {
        get => _claim is { } claim && !_claimHolds ? claim.WithoutIt : _statusMessage;
        protected set => Report(value, null);
    }

    /// <summary>
    /// <see cref="StatusMessage"/> without the runtime's own words, for the small panel. The same
    /// as the message where nothing shorter was given.
    /// </summary>
    public string? BriefStatusMessage =>
        _claim is { } claim && !_claimHolds ? claim.BriefWithoutIt : _briefMessage ?? _statusMessage;

    private void Report(string? message, string? brief, Claim? claim = null, bool isNews = false)
    {
        // Before the message, as with an error: whoever reacts to it asks for its colour.
        StatusIsNews = isNews;
        _claim = claim;
        _claimHolds = true;
        _describeEnd = null;
        _briefMessage = brief;
        _reportedAt = Connection.Now;
        if (!string.Equals(_statusMessage, message, StringComparison.Ordinal))
        {
            _statusMessage = message;
            _spokenResult = null;
            AdvanceStatusRevision();
            Raise(nameof(StatusMessage));
            Raise(nameof(HasStatusMessage));
            Raise(nameof(ResultAnnouncement));
        }

        Raise(nameof(BriefStatusMessage));
    }

    /// <summary>
    /// The operation result a screen reader has to say. Null while a command runs: a refusal gets
    /// its full wording only after the laptop's state has been read again, and must be said once.
    /// </summary>
    public string? ResultAnnouncement =>
        _commandsRunning > 0 ? null : _spokenResult ?? _statusMessage;

    /// <summary>
    /// Application-wide presentation order for page operation messages. Compact mode projects
    /// results from more than one page, so page priority cannot tell it which result happened
    /// most recently.
    /// </summary>
    public long StatusMessageRevision => _statusMessageRevision;

    public bool StatusIsError
    {
        get => _statusIsError;
        protected set => Set(ref _statusIsError, value);
    }

    /// <summary>
    /// The message is neither a success nor an error: it worked, but changed nothing, or something
    /// else than was asked for.
    /// </summary>
    public bool StatusIsNews
    {
        get => _statusIsNews;
        private set => Set(ref _statusIsNews, value);
    }

    public bool HasStatusMessage => !string.IsNullOrEmpty(_statusMessage);

    protected CancellationToken Lifetime { get; }

    /// <summary>Called on the UI thread after every runtime poll tick.</summary>
    public virtual void Refresh()
    {
    }

    /// <summary>Called when the page becomes the selected page.</summary>
    public virtual void Activate()
    {
    }

    /// <param name="keepsOrder">
    /// True when nothing took the place of the message. The panel shows the newest message of all,
    /// so without it a mere look at the laptop would hide a cooling failure that still stands.
    /// </param>
    public void ClearStatus(bool keepsOrder = false)
    {
        bool hadMessage = _statusMessage is not null;
        bool hadResult = hadMessage || _spokenResult is not null;
        _statusMessage = null;
        _claim = null;
        _describeEnd = null;
        _spokenResult = null;
        if (!keepsOrder)
        {
            AdvanceStatusRevision();
        }

        if (hadMessage)
        {
            Raise(nameof(StatusMessage));
            Raise(nameof(BriefStatusMessage));
            Raise(nameof(HasStatusMessage));
        }

        if (hadResult)
        {
            Raise(nameof(ResultAnnouncement));
        }

        StatusIsError = false;
        StatusIsNews = false;
    }

    /// <summary>
    /// Has a screen reader say how something went that the page itself already shows.
    /// </summary>
    protected void Announce(string result)
    {
        // Empty first, or the same words a second time would be no change and stay unsaid.
        _spokenResult = string.Empty;
        Raise(nameof(ResultAnnouncement));
        _spokenResult = result;
        Raise(nameof(ResultAnnouncement));
    }

    /// <summary>True until a command of this page has also read what became of the laptop.</summary>
    internal bool IsCommandRunning => _commandsRunning > 0;

    /// <summary>
    /// The runtime locked itself after an emergency or a fault. No success stays beside that: the
    /// one of a change made while Dynamic ran turns into the error that Dynamic ended, and any other
    /// goes, on screen and for a screen reader.
    /// </summary>
    /// <remarks>
    /// A fault takes older errors too: they can name a mode that is no longer known. The refusal of
    /// a command still running stays, because that command may be what caused the fault.
    /// </remarks>
    /// <param name="isOtherCommandRunning">
    /// Whether a command of another page is under way, which then has more to do with it.
    /// </param>
    internal void FollowLock(bool isOtherCommandRunning)
    {
        _lockedDuringCommand = _commandsRunning > 0;
        if (!isOtherCommandRunning && TellEnd())
        {
            return;
        }

        bool faulted = Connection.RuntimeStateName is "Faulted";
        bool dropsMessage = _statusMessage is not null &&
            (!_statusIsError || (faulted && !_lockedDuringCommand));
        bool dropsResult = dropsMessage || (faulted && _spokenResult is not null);
        if (dropsResult)
        {
            // Never the refusal to keep: that one is the message, and is spoken from there.
            _spokenResult = null;
        }

        if (dropsMessage)
        {
            // The revision stays: nothing new happened here, and a newer one would make the
            // compact panel prefer this page over the one whose message is kept.
            _statusMessage = null;
            _claim = null;
            _describeEnd = null;
            Raise(nameof(StatusMessage));
            Raise(nameof(BriefStatusMessage));
            Raise(nameof(HasStatusMessage));
            StatusIsError = false;
            StatusIsNews = false;
        }

        if (dropsResult)
        {
            Raise(nameof(ResultAnnouncement));
        }
    }

    /// <summary>
    /// Says as an error that Dynamic ended, when the message on this page is about a change that
    /// this belongs to. A fault after the emergency says it anew: the mode is not known any more.
    /// </summary>
    private bool TellEnd()
    {
        if (_describeEnd is not { } describe || describe() is not { } ended)
        {
            return false;
        }

        string? reason = Connection.Status?.EmergencyStatus ?? Connection.Status?.LastFailureReason;
        StatusIsError = true;
        Report($"{ended} {reason}".TrimEnd(), ended);
        _describeEnd = describe;
        return true;
    }

    /// <summary>
    /// Takes a message that only says something worked off the screen once it was there long
    /// enough. An error stays until the next command, however old it is.
    /// </summary>
    /// <returns>
    /// True when it did. <see cref="ResultAnnouncement"/> can have changed then, which is left to
    /// the shell to raise: from here it would pass for news and silence what is.
    /// </returns>
    internal bool EndOldSuccess()
    {
        if (Connection.RuntimeStateName is "Stopped")
        {
            // Dynamic was stopped in the ordinary way, so no later trouble ends it.
            _describeEnd = null;
        }

        if (_statusMessage is null ||
            _statusIsError ||
            RuntimeConnection.Elapsed(_reportedAt, Connection.Now) < SuccessMessageTime)
        {
            return false;
        }

        if (_commandsRunning > 0)
        {
            // Not spoken yet: that waits until the laptop's state has been read again.
            _spokenResult = _statusMessage;
        }

        // The revision stays, or the compact panel would prefer this page over a newer message.
        _briefMessage = null;
        _statusMessage = null;
        _describeEnd = null;
        Raise(nameof(StatusMessage));
        Raise(nameof(BriefStatusMessage));
        Raise(nameof(HasStatusMessage));
        return true;
    }

    /// <summary>
    /// The message of a failure stays on screen long after its command. What it says about who
    /// controls the fans goes when that is no longer so, or no longer known; what failed and why
    /// stays. Nothing is spoken again.
    /// </summary>
    internal void FollowClaim()
    {
        bool holds = _claim is not { } claim || claim.Holds();
        if (holds != _claimHolds)
        {
            _claimHolds = holds;
            Raise(nameof(StatusMessage));
            Raise(nameof(BriefStatusMessage));
        }
    }

    /// <summary>The part of a message that can stop being true, and the message without it.</summary>
    private sealed record Claim(Func<bool> Holds, string WithoutIt, string BriefWithoutIt);

    private void AdvanceStatusRevision()
    {
        _statusMessageRevision = Interlocked.Increment(ref s_statusRevision);
        Raise(nameof(StatusMessageRevision));
    }

    /// <summary>
    /// Runs a performance change, whose failure message also says what the laptop is on.
    /// </summary>
    /// <remarks>
    /// The service can take a change and end Dynamic with it, when the laptop does not qualify in
    /// the new state, or shortly after it, when the laptop is too warm for the new limits. It
    /// answers that the change was applied, but that is no success.
    /// </remarks>
    protected Task RunPerformanceCommandAsync(
        string mode,
        string? cpuLevel,
        string? gpuLevel,
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command)
    {
        string? before = CurrentStateMessage.Performance(Connection);
        bool ranDynamic = Connection.RuntimeStateName is "Running";
        return RunCommandAsync(
            command,
            $"{mode} was not applied.",
            () => CurrentStateMessage.Performance(Connection) is { } now
                ? ($"The laptop is {(now == before ? "still" : "now")} on {now}.",
                    $"{(now == before ? "Still" : "Now")} on {now}.")
                : null,
            () => IsInUse() ? $"{mode} is on, but the change reported an error." : null,
            changesPerformance: true,
            describeEnd: !ranDynamic
                ? null
                : () => !Connection.IsLocked ? null
                    : IsInUse() ? $"{mode} was applied, but Dynamic ended."
                    : "Dynamic ended after the change.");

        bool IsInUse() => InUse.Performance(Connection) is { } state &&
            state.Mode.Zone1PerformanceMode == mode &&
            (mode != "Custom" || (state.CpuLevel == cpuLevel && state.GpuLevel == gpuLevel));
    }

    /// <summary>Runs a cooling change, whose failure message also says who has the fans.</summary>
    protected Task RunCoolingCommandAsync(
        CoolingChange change,
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command) =>
        RunCommandAsync(
            command,
            change.Failure,
            () => CurrentStateMessage.Cooling(Connection) is { } now ? (now, now) : null,
            () => change.IsInUse(Connection) ? change.WorkedAnyway : null,
            namesWhoHasTheFans: true);

    /// <summary>
    /// What came of a change of the mode or the fans. A success is said in the app's own words,
    /// because the service names its outcome; the reason of a refusal is the service's.
    /// </summary>
    protected static RuntimeCommandOutcome Describe(RuntimeCommandResultDto result, string what)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Succeeded)
        {
            if (result is { Outcome: "Refused", Message: { } reason } &&
                !string.IsNullOrWhiteSpace(reason))
            {
                // The service said no before it did anything, in a whole sentence.
                return RuntimeCommandOutcome.Fail(reason);
            }

            string outcome = result.Outcome ?? "Applied";
            return RuntimeCommandOutcome.Fail(string.IsNullOrWhiteSpace(result.Message)
                ? $"{outcome}."
                : $"{outcome} — {result.Message}");
        }

        return result.Outcome is "NoChangesRequired"
            ? RuntimeCommandOutcome.Ok($"{what} was already on. Nothing was changed.") with { ChangedNothing = true }
            : RuntimeCommandOutcome.Ok($"{what} was applied.");
    }

    /// <summary>
    /// Issues one state-changing runtime command, surfaces its result, and re-reads the
    /// resulting hardware state. A failure is reported and never retried automatically.
    /// </summary>
    /// <param name="command">The one request to send.</param>
    /// <param name="failure">What did not happen, such as "Silent was not applied."</param>
    /// <param name="describeCurrent">
    /// What the laptop is on instead, read after the failure, in a sentence and in a few words, or
    /// null when that is not known.
    /// </param>
    /// <param name="describeWorkedAnyway">
    /// What to say in place of <paramref name="failure"/> when what was asked for is in use after
    /// all, or null when it is not.
    /// </param>
    /// <param name="namesWhoHasTheFans">
    /// Whether those two say who has the fans, which holds only as long as it is known.
    /// </param>
    /// <param name="changesPerformance">Whether it changes the mode or the levels.</param>
    /// <param name="describeEnd">
    /// What to say, as an error, when the command worked but the service locked itself with it or
    /// while its success still stands, or null when it did not.
    /// </param>
    protected async Task RunCommandAsync(
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        string failure,
        Func<(string Full, string Brief)?> describeCurrent,
        Func<string?> describeWorkedAnyway,
        bool namesWhoHasTheFans = false,
        bool changesPerformance = false,
        Func<string?>? describeEnd = null)
    {
        _commandsRunning++;
        _lockedDuringCommand = false;
        try
        {
            await RunAndReportAsync(
                command,
                failure,
                describeCurrent,
                describeWorkedAnyway,
                namesWhoHasTheFans,
                changesPerformance,
                describeEnd).ConfigureAwait(true);
        }
        finally
        {
            _commandsRunning--;
            Raise(nameof(ResultAnnouncement));
        }
    }

    private async Task RunAndReportAsync(
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        string failure,
        Func<(string Full, string Brief)?> describeCurrent,
        Func<string?> describeWorkedAnyway,
        bool namesWhoHasTheFans,
        bool changesPerformance,
        Func<string?>? describeEnd)
    {
        ClearStatus();
        RuntimeCommandOutcome outcome = await Connection
            .ExecuteAsync(command, Lifetime, changesPerformance).ConfigureAwait(true);
        // Publish severity before making the message visible. CompactControlViewModel listens to
        // each child notification; the opposite order briefly rendered a new failure in the
        // previous success tone until the second notification arrived.
        StatusIsError = !outcome.Succeeded;
        if (!outcome.Succeeded)
        {
            Report($"{failure} {outcome.Message}", failure);
        }
        else if (_lockedDuringCommand && !outcome.IsNews)
        {
            // The first line says what happened.
            Report(null, null);
        }
        else
        {
            Report(outcome.Message, outcome.Brief, isNews: outcome.IsNews);
        }

        if (Connection.IsOnline)
        {
            bool known = await Connection.RefreshProfilesNowAsync(Lifetime).ConfigureAwait(true);

            // The status names a Fixed, so with the one from before the command the new reading
            // of the fans would not make sense. A refused command can have changed it as well.
            await Connection.PollOnceAsync(Lifetime).ConfigureAwait(true);
            if (outcome.Succeeded)
            {
                // What changed nothing cannot have ended Dynamic either.
                _describeEnd = outcome.ChangedNothing ? null : describeEnd;
                if (!TellEnd() && _statusMessage is null)
                {
                    // The success is over already, so what comes later is not put down to it.
                    _describeEnd = null;
                }
            }
            else
            {
                // The error is marked again below: Refresh or another change on this page
                // can have cleared it since, and a refusal without it would look like a success.
                if (describeWorkedAnyway() is { } worked)
                {
                    StatusIsError = true;
                    const string Error = "The change reported an error.";
                    Report(
                        $"{worked} {outcome.Message}",
                        worked,
                        namesWhoHasTheFans
                            ? new Claim(
                                () => describeWorkedAnyway() is not null,
                                $"{Error} {outcome.Message}",
                                Error)
                            : null);
                }
                else if (known && describeCurrent() is { } current)
                {
                    StatusIsError = true;
                    Report(
                        $"{failure} {current.Full} {outcome.Message}",
                        $"{failure} {current.Brief}",
                        namesWhoHasTheFans
                            ? new Claim(
                                () => describeCurrent() == current,
                                $"{failure} {outcome.Message}",
                                failure)
                            : null);
                }
            }
        }

        Refresh();
    }
}
