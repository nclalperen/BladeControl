using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>The line at the top of both windows: who controls the fans, and Stop.</summary>
public sealed class FirstLineViewModel : ObservableObject
{
    private readonly RuntimeConnection _connection;

    public FirstLineViewModel(
        RuntimeConnection connection,
        AsyncRelayCommand stop,
        AsyncRelayCommand reconnect)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        StopCommand = stop ?? throw new ArgumentNullException(nameof(stop));
        ReconnectCommand = reconnect ?? throw new ArgumentNullException(nameof(reconnect));
        Message = FirstLineMessage.For(connection);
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

    public StatusTone NoteTone => HasOldReadings ? StatusTone.Warning : StatusTone.Neutral;

    public bool HasOldReadings => _connection.IsOnline && _connection.IsTelemetryStale;

    public bool ShowsStop => Message.Button == FirstLineButton.Stop && !IsFilled;

    public bool ShowsFilledStop => Message.Button == FirstLineButton.Stop && IsFilled;

    public bool ShowsReconnect => Message.Button == FirstLineButton.Reconnect;

    public bool HasButton => Message.Button != FirstLineButton.None;

    private string? Change =>
        _connection.IsCommandInFlight ? "A change is still being applied."
        : ShowsReconnect && ReconnectCommand.IsRunning ? "Trying to connect again."
        : null;

    private string? OldReadings => HasOldReadings
        ? "The temperature readings are too old to rely on."
        : null;

    public void Refresh()
    {
        Message = FirstLineMessage.For(_connection);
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
            nameof(ShowsReconnect),
            nameof(HasButton));
    }
}
