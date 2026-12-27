using System.Globalization;
using System.Runtime.InteropServices;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// The service's record in Settings. The switch shows always the service's word, never what was pressed.
/// What can be saved comes from the folder alone, so it is there with the switch off and without a
/// service too.
/// </summary>
public sealed class RecordViewModel : ObservableObject
{
    /// <summary>Between two looks into the folder.</summary>
    private static readonly TimeSpan LookInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AfterTrouble = TimeSpan.FromMinutes(5);

    private readonly RuntimeConnection _connection;
    private readonly AppVersion _app;
    private readonly IRecordFolder? _folder;
    private readonly Action<string>? _copyToClipboard;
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

    /// <summary>What the folder said last. Null before the first answer.</summary>
    private RecordLook? _look;
    private Task? _looking;
    private DateTimeOffset _lookedAt;
    private bool _isSaving;
    private bool _canSave;
    private string _saveWords = string.Empty;
    private string? _saveResult;
    private StatusTone _saveResultTone;
    private string? _savedPath;

    /// <param name="connection">The service.</param>
    /// <param name="app">This app, to tell whether the service belongs to it.</param>
    /// <param name="folder">Where the record is. Null when there is none to look into.</param>
    /// <param name="copyToClipboard">Gets the path of a saved file.</param>
    /// <param name="say">Has a screen reader say this.</param>
    /// <param name="lifetime">Ends when the app closes.</param>
    public RecordViewModel(
        RuntimeConnection connection,
        AppVersion app,
        IRecordFolder? folder,
        Action<string>? copyToClipboard,
        Action<string> say,
        CancellationToken lifetime)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _folder = folder;
        _copyToClipboard = copyToClipboard;
        _say = say ?? throw new ArgumentNullException(nameof(say));
        _lifetime = lifetime;
        _state = RecordState.For(connection, app);
        _lastKnown = IsKnown(_state.Kind) ? _state.Kind : null;
        _canTryAgain = _state.Kind == RecordKind.NotRecording;
        _switch = new AsyncRelayCommand(() => OrderAsync(_next), () => !_isOrdering);
        TryAgainCommand = new AsyncRelayCommand(
            TryAgainAsync,
            () => !_isOrdering && _state.Kind == RecordKind.NotRecording);
        _look = folder is null ? new RecordLook(false, null, null, null) : null;
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _canSave);
        FollowFolder();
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

    /// <summary>Writes the last trouble and the last ten minutes into one file.</summary>
    public AsyncRelayCommand SaveCommand { get; }

    /// <summary>What there is to save, beside the button.</summary>
    public string SaveWords
    {
        get => _saveWords;
        private set => Set(ref _saveWords, value);
    }

    /// <summary>How the last saving went, until the next one.</summary>
    public string? SaveResult
    {
        get => _saveResult;
        private set
        {
            if (Set(ref _saveResult, value))
            {
                Raise(nameof(HasSaveResult));
            }
        }
    }

    public bool HasSaveResult => _saveResult is not null;

    public StatusTone SaveResultTone
    {
        get => _saveResultTone;
        private set => Set(ref _saveResultTone, value);
    }

    /// <summary>The saved file, as long as <see cref="SaveResult"/> stands there.</summary>
    public string? SavedPath
    {
        get => _savedPath;
        private set
        {
            if (Set(ref _savedPath, value))
            {
                Raise(nameof(HasSavedPath));
            }
        }
    }

    public bool HasSavedPath => _savedPath is not null;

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

    /// <summary>
    /// Asks what is in the folder, without waiting for it. One question at a time: a disk that does not
    /// answer gets no second one.
    /// </summary>
    internal void Look()
    {
        if (_folder is null || _isSaving || _looking is { IsCompleted: false })
        {
            return;
        }

        _lookedAt = _connection.Now;
        _looking = LookAsync(_folder);
    }

    /// <summary>Called about once a second while the card can be seen.</summary>
    internal void LetTimePass()
    {
        if (RuntimeConnection.Elapsed(_lookedAt, _connection.Now) >= LookInterval)
        {
            Look();
        }

        // The five minutes after a trouble end without anything new in the folder.
        FollowFolder();
    }

    private async Task LookAsync(IRecordFolder folder)
    {
        try
        {
            _look = await folder.LookAsync(_lifetime).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
            return;
        }

        FollowFolder();
    }

    private void FollowFolder()
    {
        SaveWords = _isSaving ? "Saving…" : _look switch
        {
            null => "Looking for a record…",
            { WhyNot: { } whyNot } => $"The record can't be read: {whyNot}.",
            { HasRecord: false } => "Nothing recorded yet.",
            { TroubleAt: { } at } look => LastTrouble(look.TroubleWord, at),
            _ => "No trouble in the record. The file gets up to the last 10 minutes."
        };
        bool canSave = !_isSaving && _look is { HasRecord: true, WhyNot: null };
        if (canSave != _canSave)
        {
            _canSave = canSave;
            SaveCommand.RaiseCanExecuteChanged();
        }
    }

    private string LastTrouble(string? word, DateTime at)
    {
        string what = word switch
        {
            "emergency" => "emergency, ",
            "ended" => "Fixed or Dynamic ended by itself, ",
            "fault" => "a fault, ",
            _ => string.Empty
        };
        TimeSpan since = _connection.Now.ToLocalTime().DateTime - at;
        return $"Last trouble: {what}{Display.DayAndTime(at)}." +
            (since >= TimeSpan.Zero && since < AfterTrouble
                ? " The 5 minutes after it are not over yet."
                : string.Empty);
    }

    private async Task SaveAsync()
    {
        if (_folder is null)
        {
            return;
        }

        _isSaving = true;
        SaveResult = null;
        SavedPath = null;
        FollowFolder();

        // The folder does one thing at a time, and a look is over soon.
        if (_looking is { } looking)
        {
            await looking.ConfigureAwait(true);
        }

        SavedRecord saved = await _folder.SaveAsync(_lifetime).ConfigureAwait(true);
        _isSaving = false;
        SayHowItWent(saved);
        FollowFolder();
        Look();
    }

    private void SayHowItWent(SavedRecord saved)
    {
        string words;
        if (saved.Path is { } path)
        {
            string how = saved.GrowsUntil is { } end
                ? "Saved, but the 5 minutes after the trouble are not over: save it again after " +
                    $"{NextMinute(end).ToString("HH:mm", CultureInfo.CurrentCulture)}."
                : "Saved.";
            words = $"{how} {CopyPath(path)} Read the file before you share it.";
            SaveResultTone = StatusTone.Neutral;
        }
        else
        {
            words = $"Not saved: {saved.WhyNot}.";
            SaveResultTone = StatusTone.Warning;
        }

        SaveResult = words;
        SavedPath = saved.Path;
        _say(words);
    }

    private string CopyPath(string path)
    {
        try
        {
            _copyToClipboard?.Invoke(path);
            return "The path is on the clipboard.";
        }
        catch (Exception exception) when (exception is COMException or ExternalException)
        {
            return "The path is not on the clipboard, another program holds it.";
        }
    }

    /// <summary>A time without seconds that is not too early.</summary>
    private static DateTime NextMinute(DateTime time) =>
        time.Ticks % TimeSpan.TicksPerMinute is var rest and not 0
            ? time.AddTicks(TimeSpan.TicksPerMinute - rest)
            : time;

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
