using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// The switch of the service's record in Settings. What it shows is always the service's word, never
/// what was pressed.
/// </summary>
public sealed class RecordViewModel : ObservableObject
{
    private readonly RuntimeConnection _connection;
    private readonly AppVersion _app;
    private readonly Action<string> _say;
    private readonly CancellationToken _lifetime;
    private readonly AsyncRelayCommand _switch;
    private RecordState _state;

    /// <summary>What was known last, whatever the app does not know since.</summary>
    private RecordKind? _lastKnown;

    /// <summary>What was asked for last and has not come yet. It is spoken once it has.</summary>
    private bool? _awaited;
    private bool _next;
    private bool _isOrdering;
    private bool _triedAgain;
    private bool _canTryAgain;
    private string? _switchResult;

    /// <param name="connection">The service.</param>
    /// <param name="app">This app, to tell whether the service belongs to it.</param>
    /// <param name="say">Has a screen reader say this.</param>
    /// <param name="lifetime">Ends when the app closes.</param>
    public RecordViewModel(
        RuntimeConnection connection,
        AppVersion app,
        Action<string> say,
        CancellationToken lifetime)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _say = say ?? throw new ArgumentNullException(nameof(say));
        _lifetime = lifetime;
        _state = RecordState.For(connection, app);
        _lastKnown = IsKnown(_state.Kind) ? _state.Kind : null;
        _canTryAgain = _state.Kind == RecordKind.NotRecording;
        _switch = new AsyncRelayCommand(() => OrderAsync(_next), () => !_isOrdering);
        TryAgainCommand = new AsyncRelayCommand(
            TryAgainAsync,
            () => !_isOrdering && _state.Kind == RecordKind.NotRecording);
    }

    /// <summary>
    /// A press on an empty box turns the record on, and one on a tick or a dash turns it off. The box
    /// itself follows only the service.
    /// </summary>
    public bool? Box
    {
        get => _state.Box;
        set
        {
            if (value != _state.Box)
            {
                _next = value == true;
                _switch.Execute(null);
            }

            Raise();
        }
    }

    public bool CanSwitch => _state.CanSwitch;

    /// <summary>The state in one sentence.</summary>
    public string Words => _state.Words;

    public StatusTone Tone => _state.Tone;

    /// <summary>
    /// Whether "Try again" is there. After a press it stays until the record is on or off, only locked,
    /// so that nothing moves meanwhile.
    /// </summary>
    public bool CanTryAgain
    {
        get => _canTryAgain;
        private set => Set(ref _canTryAgain, value);
    }

    public AsyncRelayCommand TryAgainCommand { get; }

    /// <summary>Why the last press did nothing, until the next one. Null when it worked.</summary>
    public string? SwitchResult
    {
        get => _switchResult;
        private set
        {
            if (Set(ref _switchResult, value))
            {
                Raise(nameof(HasSwitchResult));
            }
        }
    }

    public bool HasSwitchResult => _switchResult is not null;

    /// <summary>Called at every change of the connection, so it only compares.</summary>
    public void Refresh()
    {
        RecordState state = RecordState.For(_connection, _app);
        if (state != _state)
        {
            _state = state;
            RaiseAll(nameof(Box), nameof(CanSwitch), nameof(Words), nameof(Tone));
            TryAgainCommand.RaiseCanExecuteChanged();
        }

        _triedAgain &= state.Kind is not (RecordKind.On or RecordKind.Off or RecordKind.CannotRecord);
        CanTryAgain = _triedAgain || state.Kind == RecordKind.NotRecording;
        if (!_isOrdering && IsKnown(state.Kind))
        {
            Follow(state);
        }
    }

    private static bool IsKnown(RecordKind kind) =>
        kind is not (RecordKind.NotKnownYet or RecordKind.NoAnswer);

    /// <summary>
    /// Has it said how the app's own press ended, once that is known, and that a record which was on
    /// has failed by itself. Nothing else is news here.
    /// </summary>
    private void Follow(RecordState state)
    {
        RecordKind? before = _lastKnown;
        _lastKnown = state.Kind;
        if ((_awaited == true && state.Kind == RecordKind.TurningOn) ||
            (_awaited == false && state.Kind == RecordKind.TurningOff))
        {
            return;
        }

        bool? awaited = _awaited;
        _awaited = null;
        string? news = state.Kind switch
        {
            RecordKind.On when awaited == true => "The record is on.",
            RecordKind.Off when awaited == false => "The record is off.",
            RecordKind.NotRecording
                when awaited == true || before is RecordKind.On or RecordKind.TurningOn => state.Words,
            _ => null
        };
        if (news is not null)
        {
            _say(news);
        }
    }

    private Task TryAgainAsync()
    {
        _triedAgain = true;
        return OrderAsync(on: true);
    }

    private async Task OrderAsync(bool on)
    {
        _isOrdering = true;
        _awaited = on;
        SwitchResult = null;
        TryAgainCommand.RaiseCanExecuteChanged();
        RuntimeCommandOutcome outcome = await _connection.SetRecordAsync(on, _lifetime)
            .ConfigureAwait(true);
        if (!outcome.Succeeded)
        {
            _awaited = null;
            string words = $"Could not turn the record {(on ? "on" : "off")}. {outcome.Message}";
            SwitchResult = words;
            _say(words);
        }

        _isOrdering = false;
        Refresh();
        TryAgainCommand.RaiseCanExecuteChanged();
    }
}
