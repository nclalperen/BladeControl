using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    /// <summary>How long a message that only says something worked stays on screen.</summary>
    public static readonly TimeSpan SuccessMessageTime = TimeSpan.FromSeconds(8);

    /// <summary>
    /// How long after a change or a start an end of Dynamic with a lock is still put down to it.
    /// </summary>
    /// <remarks>
    /// The service asks three times for the GPU's limits, five seconds apart, before it gives up: about
    /// 10 seconds after a change and 15 after a start. To that come the reading itself and one poll.
    /// Three looks without limits lock only when BladeControl sees heat or something else fails too.
    /// </remarks>
    public static readonly TimeSpan LateEndTime = TimeSpan.FromSeconds(20);

    private static long s_statusRevision;
    private string? _statusMessage;
    private string? _briefMessage;
    private Claim? _claim;
    private bool _claimHolds = true;
    private ChangeDuringDynamic? _change;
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
        _change = null;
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
        _briefMessage = null;
        _statusMessage = null;
        _claim = null;
        _change = null;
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

        if (_change is { WasGivingBack: true, AddToFailure: not null })
        {
            // No fault yet. The refusal stays, and what became of Dynamic is added to it.
            return;
        }

        if (_statusMessage is null)
        {
            // It is for a command that is under way to tell.
            _change = null;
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
            _briefMessage = null;
            _statusMessage = null;
            _claim = null;
            _change = null;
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
        if (_change is not { } change)
        {
            return false;
        }

        if (IsPast(change))
        {
            _change = null;
            return false;
        }

        bool isNoFaultYet = Connection.IsNoFaultYet;
        if (isNoFaultYet && change.AddToFailure is not null)
        {
            // Once the laptop has the fans it can be said what mode it is on.
            if (HasEndedWithoutLock(change))
            {
                _change = change with { WasGivingBack = true };
            }

            return false;
        }

        if (!change.IsTold &&
            ((Connection.IsLocked && !isNoFaultYet) || HasEndedWithoutLock(change)))
        {
            // Before the message, so that this page has the last word.
            EndClaimed?.Invoke();
        }

        if (!Connection.IsLocked || isNoFaultYet)
        {
            return TellEndWithoutLock(change);
        }

        if (change.AddToFailure is not null)
        {
            // The first line says what happened, and nothing that worked stands beside it.
            _change = null;
            return false;
        }

        string ended = change.Ended();
        string? reason = Connection.Status?.EmergencyStatus ?? Connection.Status?.LastFailureReason;
        StatusIsError = true;
        Report(
            $"{ended} {reason}".TrimEnd(),
            ended,

            // The reason can say that Stop tries again, which is over with the fault.
            Connection.StopCouldEndFault
                ? new Claim(() => Connection.RuntimeStateName is "Faulted", ended, ended)
                : null);
        _change = change with { IsTold = true, WasGivingBack = false };
        return true;
    }

    /// <summary>The end of Dynamic belongs to the last command of this page, and to no other.</summary>
    internal event Action? EndClaimed;

    /// <summary>
    /// Another page has a newer command that an end of Dynamic belongs to. The success of this page
    /// goes, and does not turn into an error.
    /// </summary>
    internal void LeaveEndToOtherPage()
    {
        if (_change is not { IsTold: false })
        {
            return;
        }

        _change = null;
        if (!_statusIsError)
        {
            ClearStatus(keepsOrder: true);
        }
    }

    /// <summary>
    /// The service can end Dynamic without locking anything. Its status then says why, and the words are
    /// those of the first line. An older one has the reason in its event list only.
    /// </summary>
    private bool TellEndWithoutLock(ChangeDuringDynamic change)
    {
        if (change.IsTold || !HasEndedWithoutLock(change))
        {
            return false;
        }

        _change = null;
        EndingWithoutLock? ending = Connection.LastEnding;
        if (ending?.Because == DynamicEnding.OutsideChange)
        {
            // That did not come from the change here, and the first line says what it was. A refusal
            // stays as it is.
            if (change.AddToFailure is null)
            {
                ClearStatus(keepsOrder: true);
            }

            return true;
        }

        if (change.AddToFailure is { } addToFailure)
        {
            addToFailure();
            return true;
        }

        if (ending is not null)
        {
            TellEnding(change, ending);
            return true;
        }

        const string Reason = "Diagnostics has the reason in its event list.";
        string ended = change.Ended();
        Guid? session = Connection.Status?.SessionId;
        StatusIsError = true;
        Report(
            $"{ended} Nothing is locked. Start Dynamic again when you want it. {Reason}",
            ended,

            // By the session too: Dynamic can have run and stopped again since.
            new Claim(
                () => Connection.IsOnline &&
                    Connection.RuntimeStateName is "Stopped" &&
                    Connection.Status?.SessionId == session,
                $"{ended} {Reason}",
                ended));
        return true;
    }

    /// <summary>
    /// Why Dynamic ended, in the words of the first line. The advice to start it again is there only
    /// while that is the last thing that happened: not before the laptop has the fans, and not once
    /// something is on again.
    /// </summary>
    private void TellEnding(ChangeDuringDynamic change, EndingWithoutLock ending)
    {
        bool isNoFaultYet = Connection.IsNoFaultYet;
        string ended = change.Ended();
        (string cause, string? advice, _) = FixedMessage.WhyEnded(ending.Who, ending.Because);
        string without = $"{ended} {cause}";
        string with = FirstLineMessage.Join(ended, cause, advice);
        StatusIsError = true;
        if (advice is null)
        {
            Report(without, ended);
        }
        else if (isNoFaultYet)
        {
            Report(without, ended, new Claim(() => !IsLastThing(), with, ended));
        }
        else
        {
            Report(with, ended, new Claim(IsLastThing, without, ended));
        }

        if (isNoFaultYet)
        {
            // It can still turn into a fault, which has more to say.
            _change = change with { IsTold = true, WasGivingBack = true };
        }

        bool IsLastThing() => Connection.IsOnline &&
            Connection.RuntimeStateName is "Stopped" &&
            !Connection.IsFixedInForce &&
            Connection.LastEnding == ending;
    }

    /// <summary>
    /// Whether what ends Dynamic now can no longer belong to the change: that was too long ago, or its
    /// message is gone and there was a Stop or another command since, or the end is no lock.
    /// </summary>
    private bool IsPast(ChangeDuringDynamic change) =>
        !change.IsTold &&
        !change.WasGivingBack &&
        (RuntimeConnection.Elapsed(_reportedAt, Connection.Now) >= LateEndTime ||
            (change.IsMessageGone &&
                (Connection.StopsAsked != change.StopsBefore ||
                    Connection.CommandsSent != change.CommandsSent ||
                    Connection.RuntimeStateName is "Stopped" ||
                    Connection.StopCouldEndFault)));

    /// <summary>
    /// Never after a Stop, in either window or by the command line: that is an ordinary end. Also while
    /// the fans are still on their way back to the laptop.
    /// </summary>
    private bool HasEndedWithoutLock(ChangeDuringDynamic change) =>
        !change.IsMessageGone &&
        Connection.IsOnline &&
        Connection.StopsAsked == change.StopsBefore &&
        (Connection.IsNoFaultYet
            ? Connection.LastEnding is { Who: "Dynamic" }
            : Connection.RuntimeStateName is "Stopped" && !WasStoppedElsewhere(change));

    /// <summary>
    /// The service would say so if it had ended this Dynamic by itself. An older one never says it, and
    /// one that has started anew does not know.
    /// </summary>
    private bool WasStoppedElsewhere(ChangeDuringDynamic change) =>
        Connection.CanWatchFixed &&
        Connection.Status?.DynamicEnding is null &&
        Connection.Status?.SessionId is { } session &&
        session == change.SessionId;

    /// <summary>
    /// Takes a message that only says something worked off the screen once it was there long
    /// enough. An error stays until the next command, however old it is.
    /// </summary>
    /// <param name="isOtherCommandRunning">
    /// Whether a command of another page is under way, which an end of Dynamic may belong to.
    /// </param>
    /// <returns>
    /// True when it did. <see cref="ResultAnnouncement"/> can have changed then, which is left to
    /// the shell to raise: from here it would pass for news and silence what is.
    /// </returns>
    internal bool EndOldSuccess(bool isOtherCommandRunning)
    {
        bool isOld = RuntimeConnection.Elapsed(_reportedAt, Connection.Now) >= SuccessMessageTime;
        if (_change is { } change)
        {
            if (change.WasGivingBack && Connection.StopCouldEndFault && !Connection.IsNoFaultYet)
            {
                // The service has given up, and it is a fault now. Not over a newer command.
                _change = change with { WasGivingBack = false };
                if (change.AddToFailure is not null)
                {
                    // As if the fault had come at once.
                    _change = null;
                    FollowLock(isOtherCommandRunning);
                }
                else if (Connection.StopsAsked == change.StopsBefore &&
                    Connection.CommandsSent == change.CommandsSent)
                {
                    _ = TellEnd();
                }

                return false;
            }

            if (change.IsMessageGone)
            {
                if (IsPast(change))
                {
                    _change = null;
                }

                return false;
            }

            if (!change.IsTold && HasEndedWithoutLock(change))
            {
                // The mode is being read again after the end, and the message names it.
                if (!isOtherCommandRunning && (!Connection.IsReadingFans || isOld))
                {
                    _ = TellEnd();
                }

                return false;
            }

            // Stopped in the ordinary way, so no later trouble ends Dynamic. And a refusal stays on
            // screen, but what comes long after it does not belong to it.
            if (Connection.RuntimeStateName is "Stopped" || (change.AddToFailure is not null && isOld))
            {
                _change = null;
            }
        }

        if (_statusMessage is null || _statusIsError || !isOld)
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
        _change = WithoutMessage(_change);
        Raise(nameof(StatusMessage));
        Raise(nameof(BriefStatusMessage));
        Raise(nameof(HasStatusMessage));
        return true;
    }

    /// <summary>
    /// What is left of a change once its message is gone. An end with a lock is still told: the service
    /// may take longer than the message stands. One without a lock is not.
    /// </summary>
    private static ChangeDuringDynamic? WithoutMessage(ChangeDuringDynamic? change) =>
        change is { AddToFailure: null } ? change with { IsMessageGone = true } : null;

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

    /// <summary>A change made while Dynamic ran, for as long as an end of Dynamic is put down to it.</summary>
    /// <param name="Ended">Says that Dynamic ended, with the mode if that is known to be on.</param>
    /// <param name="StopsBefore">How often Stop had been pressed when the change was sent.</param>
    private sealed record ChangeDuringDynamic(Func<string> Ended, long StopsBefore)
    {
        /// <summary>Says the refusal again with the end in it. Null when the change was taken.</summary>
        public Action? AddToFailure { get; init; }

        /// <summary>How many commands had been sent, this one included.</summary>
        public long CommandsSent { get; init; }

        /// <summary>Its success is off the screen, so only an end with a lock is still told.</summary>
        public bool IsMessageGone { get; init; }

        /// <summary>The Dynamic that ran. The service keeps the name after it ended.</summary>
        public Guid? SessionId { get; init; }

        /// <summary>The end is on screen. Only a new lock has more to say.</summary>
        public bool IsTold { get; init; }

        /// <summary>
        /// The end came while the service was still giving the fans back, which can yet fail.
        /// </summary>
        public bool WasGivingBack { get; init; }
    }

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
    /// answers that the change was applied, but that is no success. It locks itself with it, unless
    /// the laptop has just been paused. While the fans are on their way back then, no mode can be read,
    /// but nothing speaks against the one that was just confirmed.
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
                : () => IsInUse() || Connection.IsNoFaultYet
                    ? $"{mode} was applied, but Dynamic ended."
                    : "Dynamic ended after the change.");

        bool IsInUse() => InUse.Performance(Connection) is { } state &&
            state.Mode.Zone1PerformanceMode == mode &&
            (mode != "Custom" || (state.CpuLevel == cpuLevel && state.GpuLevel == gpuLevel));
    }

    /// <summary>Runs a cooling change, whose failure message also says who has the fans.</summary>
    /// <param name="change">Which one.</param>
    /// <param name="command">The one request to send.</param>
    /// <param name="ended">For a start: what to say when Dynamic ends again at once.</param>
    /// <param name="test">What it does with a stress test that runs.</param>
    protected Task RunCoolingCommandAsync(
        CoolingChange change,
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        string? ended = null,
        AtChange test = AtChange.EndsFirst) =>
        RunCommandAsync(
            command,
            change.Failure,
            () => CurrentStateMessage.Cooling(Connection) is { } now ? (now, now) : null,
            () => change.IsInUse(Connection) ? change.WorkedAnyway : null,
            namesWhoHasTheFans: true,
            describeEnd: ended is null ? null : () => ended,
            test: test);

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

        // Not green: the fans stay as they are for now. Heat can come between the last status and the
        // press, so only the service's own sentence tells it.
        if (result.Message == ServiceSentence.SpeedCountsLater)
        {
            return RuntimeCommandOutcome.Ok($"{what} was applied. {result.Message}") with { IsNews = true };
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
    /// What to say, as an error, when the command worked but the service ended Dynamic with it or
    /// while its success still stands. Null when Dynamic ran neither before nor after it.
    /// </param>
    /// <param name="test">What it does with a stress test that runs.</param>
    protected async Task RunCommandAsync(
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        string failure,
        Func<(string Full, string Brief)?> describeCurrent,
        Func<string?> describeWorkedAnyway,
        bool namesWhoHasTheFans = false,
        bool changesPerformance = false,
        Func<string>? describeEnd = null,
        AtChange test = AtChange.EndsFirst)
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
                describeEnd,
                test).ConfigureAwait(true);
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
        Func<string>? describeEnd,
        AtChange test)
    {
        ClearStatus();
        ChangeDuringDynamic? change = describeEnd is null
            ? null
            : new ChangeDuringDynamic(describeEnd, Connection.StopsAsked);
        RuntimeCommandOutcome outcome = await Connection
            .ExecuteAsync(command, Lifetime, changesPerformance, test).ConfigureAwait(true);
        if (change is not null)
        {
            change = change with
            {
                CommandsSent = Connection.CommandsSent,
                SessionId = Connection.Status?.SessionId
            };
        }

        failure = outcome.Failure ?? failure;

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
                _change = outcome.ChangedNothing ? null : change;
                if (!TellEnd() && _statusMessage is null)
                {
                    // The success is over already. It was dropped for a lock, or it stood its time
                    // while the laptop was still being read.
                    _change = _lockedDuringCommand ? null : WithoutMessage(_change);
                }
            }
            else
            {
                ReportFailure(known, ended: null);

                // Where a start failed, no Dynamic ran that could end.
                _change = change is null || !changesPerformance || _statusMessage is null
                    ? null
                    : change with { AddToFailure = () => ReportFailure(known: true, "Dynamic ended.") };
                _ = TellEnd();
            }
        }

        Refresh();

        // The error is marked again here: Refresh or another change on this page can have cleared it
        // since, and a refusal without it would look like a success.
        void ReportFailure(bool known, string? ended)
        {
            if (describeWorkedAnyway() is { } worked)
            {
                StatusIsError = true;
                const string Error = "The change reported an error.";
                Report(
                    FirstLineMessage.Join(worked, ended, outcome.Message),
                    FirstLineMessage.Join(worked, ended),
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
                    FirstLineMessage.Join(failure, current.Full, ended, outcome.Message),
                    FirstLineMessage.Join(failure, current.Brief, ended),
                    namesWhoHasTheFans
                        ? new Claim(
                            () => describeCurrent() == current,
                            $"{failure} {outcome.Message}",
                            failure)
                        : null);
            }
            else if (ended is not null)
            {
                StatusIsError = true;
                Report(
                    FirstLineMessage.Join(failure, ended, outcome.Message),
                    FirstLineMessage.Join(failure, ended));
            }
            else if (namesWhoHasTheFans && Connection.StopEndsFixed && Connection.StopCouldEndFault)
            {
                // The service's words are about this fault, as that Stop tries again.
                StatusIsError = true;
                Report(
                    $"{failure} {outcome.Message}",
                    failure,
                    new Claim(
                        () => Connection.RuntimeStateName is "Faulted",
                        $"{failure} Diagnostics has the reason in its event list.",
                        failure));
            }
        }
    }
}
