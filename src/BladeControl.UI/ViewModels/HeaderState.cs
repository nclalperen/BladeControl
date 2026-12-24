using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// Who controls the fans, in the few words at the top right of the full window and under the name in
/// the small panel. Both take them from here, so that they cannot say two things.
/// </summary>
public sealed record HeaderState(string Text, StatusTone Tone)
{
    /// <summary>
    /// The words while Dynamic is not running, while the service is silent, and while it gives the fans
    /// back by itself. Null in every other state: then each window has its own.
    /// </summary>
    /// <param name="connection">What is known.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static HeaderState? For(RuntimeConnection connection, bool isChanging)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string? state = connection.RuntimeStateName;
        if (!connection.IsOnline || string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        if (connection.IsGivingBack)
        {
            return new HeaderState("Giving the fans back", StatusTone.Warning);
        }

        var reading = new HeaderState("Reading who controls the fans", StatusTone.Neutral);
        if (connection.IsAfterWaking)
        {
            return reading;
        }

        bool isSettling = InUse.IsSettling(connection, isChanging);
        if (connection.IsFixedInForce)
        {
            return InUse.NamesFixed(connection) && connection.FixedRaisedTo is { } raisedTo
                ? new HeaderState(
                    FixedMessage.IsAlreadyThatFast(connection)
                        ? $"Fixed · {Display.Rpm(raisedTo)}"
                        : $"Fixed · raised to {Display.Rpm(raisedTo)}",
                    StatusTone.Warning)
                : InUse.NamesFixed(connection) && connection.FixedTargetsInForce is { } targets
                ? new HeaderState($"Fixed · {Display.Rpm(targets.Fan1, targets.Fan2)}", StatusTone.Neutral)
                : isSettling && connection.FixedTargetsInForce is not null ? reading
                : new HeaderState("Fixed may still be on", StatusTone.Warning);
        }

        // A fault never said who has the fans, so it stays as it is.
        var notKnown = new HeaderState("Not known who controls the fans", StatusTone.Warning);
        if (!connection.ServiceAnswers && state is not "Faulted")
        {
            return notKnown;
        }

        return state is not "Stopped" ? null
            : InUse.Cooling(connection) == CoolingMode.FirmwareAuto
                ? new HeaderState("Firmware · the laptop decides", StatusTone.Neutral)
            : connection.IsReadingFans || isSettling ? reading
            : notKnown;
    }
}
