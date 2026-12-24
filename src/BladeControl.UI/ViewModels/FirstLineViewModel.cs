using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>The line at the top of both windows: who controls the fans, and Stop.</summary>
public sealed class FirstLineViewModel : ObservableObject
{
    private readonly RuntimeConnection _connection;
    private readonly Func<bool> _isChanging;

    /// <param name="connection">What is known.</param>
    /// <param name="stop">Stops Dynamic, or a Fixed that ended in a fault.</param>
    /// <param name="reconnect">Asks for the service again.</param>
    /// <param name="isChanging">
    /// Whether a change of the app is not over yet, reading the laptop included.
    /// </param>
    public FirstLineViewModel(
        RuntimeConnection connection,
        AsyncRelayCommand stop,
        AsyncRelayCommand reconnect,
        Func<bool>? isChanging = null)
    {
        _isChanging = isChanging ?? (() => false);
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        StopCommand = stop ?? throw new ArgumentNullException(nameof(stop));
        ReconnectCommand = reconnect ?? throw new ArgumentNullException(nameof(reconnect));
        Message = FirstLineMessage.For(connection, _isChanging());
    }

    public AsyncRelayCommand StopCommand { get; }

    public AsyncRelayCommand ReconnectCommand { get; }

    public FirstLineMessage Message { get; private set; }

    public string? Sign => Message.Sign;

    public string Title => Message.Title;

    public string? Detail => Message.Detail;

    public string? Action => Message.Action;

    public string? FixedWarning => Message.FixedWarning;

    public StatusTone Tone => Message.Tone;

    /// <summary>An emergency, a fault or a lost service: colour fills the whole line.</summary>
    public bool IsFilled => Message.Sign is not null;

    /// <summary>What the person has to know beside who controls the fans.</summary>
    public string? Note => FirstLineMessage.Join(Change, OldReadings);

    public StatusTone NoteTone => OldReadings is not null ? StatusTone.Warning : StatusTone.Neutral;

    public bool HasOldReadings => _connection.IsOnline && _connection.IsTelemetryStale;

    public bool ShowsStop => Message.Button == FirstLineButton.Stop && !IsFilled;

    public bool ShowsFilledStop => Message.Button == FirstLineButton.Stop && IsFilled;

    /// <summary>The name of the button that stops, also for a screen reader.</summary>
    public string StopName => _connection.StopName;

    public bool ShowsReconnect => Message.Button == FirstLineButton.Reconnect;

    public bool HasButton => Message.Button != FirstLineButton.None;

    private string? Change =>
        _connection.IsCommandInFlight ? "A change is still being applied."
        : ShowsReconnect && ReconnectCommand.IsRunning ? "Trying to connect again."
        : null;

    /// <summary>
    /// Not while a filled line carries the long warning about Fixed: there is no room for both, and
    /// the panel of the same window says from when the readings are. After a sleep everything is old, and
    /// new readings come with the service's first answer.
    /// </summary>
    private string? OldReadings =>
        HasOldReadings && !_connection.IsAfterWaking && !(IsFilled && FixedWarning is not null) ? Display.ReadingsTooOld : null;

    public void Refresh()
    {
        Message = FirstLineMessage.For(_connection, _isChanging());
        RaiseAll(
            nameof(Message),
            nameof(Sign),
            nameof(Title),
            nameof(Detail),
            nameof(Action),
            nameof(FixedWarning),
            nameof(Tone),
            nameof(IsFilled),
            nameof(Note),
            nameof(NoteTone),
            nameof(HasOldReadings),
            nameof(ShowsStop),
            nameof(ShowsFilledStop),
            nameof(StopName),
            nameof(ShowsReconnect),
            nameof(HasButton));
    }
}
