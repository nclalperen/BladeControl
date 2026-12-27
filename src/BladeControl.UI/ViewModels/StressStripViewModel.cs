using BladeControl.UI.Services;
using BladeControl.UI.Stress;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// The strip about the stress test in the panel of both windows: how it stands with Stop test beside it,
/// or for a while how it ended.
/// </summary>
/// <remarks>It is no page: a page runs commands and has messages of its own.</remarks>
public sealed class StressStripViewModel : ObservableObject, IDisposable
{
    private readonly StressTest _test;
    private readonly RuntimeConnection _connection;
    private readonly Func<bool> _isPanelTaken;

    private bool _isShown;
    private string? _title;
    private string? _detail;
    private StatusTone _tone;
    private bool _showsStop;
    private string? _announcement;

    private bool _saidStarted;
    private bool _saidHeldBack;
    private StressTestEnd? _seenEnd;
    private long _commandsAtEnd;
    private StressRefused? _seenRefusal;
    private string? _refusalWords;

    /// <param name="test">The one test of the app.</param>
    /// <param name="connection">Tells of commands, and of an emergency or a fault.</param>
    /// <param name="isPanelTaken">
    /// A command is not over yet, or its message stands in the panel. Null for never.
    /// </param>
    public StressStripViewModel(
        StressTest test,
        RuntimeConnection connection,
        Func<bool>? isPanelTaken = null)
    {
        _test = test ?? throw new ArgumentNullException(nameof(test));
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _isPanelTaken = isPanelTaken ?? (() => false);

        // Never locked by a command that is under way: that can be the one which waits for this test.
        StopCommand = new RelayCommand(() => _test.Stop(StressStopWhy.User));
        _test.Changed += Refresh;
        Refresh();
    }

    public bool IsShown
    {
        get => _isShown;
        private set => Set(ref _isShown, value);
    }

    /// <summary>The first line, or the one sentence there is.</summary>
    public string? Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    /// <summary>The second line, or null.</summary>
    public string? Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public StatusTone Tone
    {
        get => _tone;
        private set => Set(ref _tone, value);
    }

    public bool ShowsStop
    {
        get => _showsStop;
        private set => Set(ref _showsStop, value);
    }

    public RelayCommand StopCommand { get; }

    /// <summary>
    /// What a screen reader has to say. The time that is left and the strength are not in it: they change
    /// all the time.
    /// </summary>
    public string? Announcement
    {
        get => _announcement;
        private set => Set(ref _announcement, value);
    }

    public void Dispose() => _test.Changed -= Refresh;

    /// <summary>Also to be called when a command or the state of the service may have changed.</summary>
    public void Refresh()
    {
        Remember();
        if (_test.CannotConfirm)
        {
            Show(StressTestWords.CannotConfirm, null, StatusTone.Danger, showsStop: false);
        }
        else if (_test.End is { } end)
        {
            if (Stands(end))
            {
                Show(StressTestWords.Ended(end), null, StressTestWords.ToneOf(end), showsStop: false);
            }
            else
            {
                Hide();
            }
        }
        else if (_test.IsRunning && _test.Refusal is null)
        {
            StressState? state = _test.IsStopping ? null : _test.State;
            Show(
                StressTestWords.Title(_test.Load, state),
                state is not null ? StressTestWords.Detail(state)
                    : _test.IsStopping ? StressTestWords.Stopping
                    : StressTestWords.Starting,
                StatusTone.Neutral,
                showsStop: true);
        }
        else
        {
            Hide();
        }

        Announce();
    }

    /// <summary>
    /// Whether the sentence of an end stands in the strip now. In an emergency or a fault the first line
    /// says what happened, and there is no room for more.
    /// </summary>
    private bool Stands(StressTestEnd end) =>
        !_connection.IsLocked &&
        end.Message.Reason switch
        {
            StressEndReason.Emergency or StressEndReason.Fault => false,
            StressEndReason.TimeOver or StressEndReason.StoppedByUser => _test.IsEndNew,

            // The result of that change says enough.
            StressEndReason.ModeChanged when end.IsForOwnChange =>
                _test.IsEndNew && !_connection.IsCommandInFlight && !_isPanelTaken(),
            _ => _connection.CommandsSent == _commandsAtEnd
        };

    private void Remember()
    {
        if (!ReferenceEquals(_seenEnd, _test.End))
        {
            _seenEnd = _test.End;
            _commandsAtEnd = _connection.CommandsSent;
        }

        if (!ReferenceEquals(_seenRefusal, _test.Refusal))
        {
            // Once: its words can name a state of the service that is over a moment later.
            _seenRefusal = _test.Refusal;
            _refusalWords = _seenRefusal is null
                ? null
                : StressTestWords.WhyNot(_seenRefusal, _connection);
        }
    }

    private void Announce()
    {
        if (_test.IsStarting)
        {
            // Empty first, or the same refusal a second time would be no change and stay unsaid.
            _saidStarted = false;
            _saidHeldBack = false;
            Announcement = null;
        }
        else if (_test.CannotConfirm)
        {
            Announcement = StressTestWords.CannotConfirm;
        }
        else if (_test.End is { } end)
        {
            Announcement = StressTestWords.Ended(end);
        }
        else if (_refusalWords is { } words)
        {
            Announcement = StressTestWords.DidNotStart(words);
        }
        else if (_test.IsStopping || _test.State is not { } state)
        {
            // Whoever pressed knows it, and how it ended is said in a moment.
        }
        else if (!_saidStarted)
        {
            _saidStarted = true;
            Announcement = StressTestWords.Started(_test.Load, _test.Minutes);
        }
        else if (!_saidHeldBack && state.Phase == StressPhase.HeldBack)
        {
            _saidHeldBack = true;
            Announcement = StressTestWords.HeldBack(state);
        }
    }

    private void Show(string title, string? detail, StatusTone tone, bool showsStop)
    {
        Title = title;
        Detail = detail;
        Tone = tone;
        ShowsStop = showsStop;
        IsShown = true;
    }

    private void Hide()
    {
        IsShown = false;
        Title = null;
        Detail = null;
        Tone = StatusTone.Neutral;
        ShowsStop = false;
    }
}
