using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What is really in use, in the service's own words. Null means not known, and then nothing may
/// have a tick.
/// </summary>
public static class InUse
{
    public static CoolingMode? Cooling(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.ServiceAnswers)
        {
            return null;
        }

        return connection.RuntimeStateName switch
        {
            "Running" => CoolingMode.DynamicCurve,

            // Reported only once the handover was confirmed. Nothing is read after it.
            "EmergencyHandoff" => CoolingMode.FirmwareAuto,

            // The service checks the fans itself while it watches, more often than the app looks. So
            // its word is enough, as with Dynamic, until a fresh look speaks against it.
            "Stopped" when connection.IsFixedWatched =>
                IsFixedDoubtful(connection) ? null : CoolingMode.Fixed,
            "Stopped" when connection.KnownState?.Mode is { } fans => connection.IsFixedInForce
                ? connection.FixedTargetsInForce is not null && AreBoth(fans, "Manual")
                    ? CoolingMode.Fixed
                    : null
                : AreBoth(fans, "Auto")
                    ? CoolingMode.FirmwareAuto
                    : null,
            _ => null
        };
    }

    /// <summary>The mode and levels in use. Null also when the two halves of the laptop disagree.</summary>
    public static PerformanceStateDto? Performance(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        PerformanceStateDto? state = connection.RuntimeStateName switch
        {
            "Stopped" => connection.KnownState,
            "Running" => connection.PerformanceInSession,
            "EmergencyHandoff" when connection.ServiceAnswers =>
                connection.Status?.PerformanceAfterEmergency,
            _ => null
        };
        return state?.Mode is { } mode && mode.Zone1PerformanceMode == mode.Zone2PerformanceMode
            ? state
            : null;
    }

    /// <summary>
    /// The service reports a Fixed, but no speed for it, or a fan was read that is not in Manual.
    /// </summary>
    public static bool IsFixedDoubtful(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.IsFixedInForce &&
            (connection.FixedTargetsInForce is null ||
             connection.KnownState?.Mode is { } fans && !AreBoth(fans, "Manual"));
    }

    /// <summary>
    /// Whether the app may name the Fixed that the service reports. While a new look is on its way
    /// the service's word is enough, unless the last look spoke against it.
    /// </summary>
    public static bool NamesFixed(RuntimeConnection connection) =>
        Cooling(connection) == CoolingMode.Fixed ||
        (connection.IsFixedInForce && connection.IsReadingFans && !IsFixedDoubtful(connection));

    /// <summary>
    /// The app has just changed something and read the fans, but not yet the status that says what
    /// was asked of them. That the two do not fit is no reason for alarm then.
    /// </summary>
    /// <param name="connection">What is known.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static bool IsSettling(RuntimeConnection connection, bool isChanging)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return isChanging && connection.ServiceAnswers && connection.KnownState is not null;
    }

    /// <summary>
    /// What is in use is only not known yet: the app is reading it, or waits for the service. The first
    /// line says "Reading" in the same moments, or "Connecting" before the first answer.
    /// </summary>
    /// <param name="connection">What is known.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static bool IsBeingRead(RuntimeConnection connection, bool isChanging)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.IsStillConnecting ||
            connection.IsAfterWaking ||
            connection.IsReadingFans ||
            connection.IsReadingPerformanceInSession ||
            (IsSettling(connection, isChanging) && Cooling(connection) is null);
    }

    /// <summary>
    /// Whether the fan target the service reported may be shown as the one in force. Never while
    /// the first line says that nobody knows who controls the fans.
    /// </summary>
    public static bool HasCurrentTarget(RuntimeConnection connection) =>
        Cooling(connection) == CoolingMode.DynamicCurve || NamesFixed(connection);

    /// <summary>
    /// The fan target in force, or both when the fans have two, and an em dash without one. The
    /// service's status has the higher one only. While heat holds the fans up it is that speed.
    /// </summary>
    public static string Target(RuntimeConnection connection) =>
        !HasCurrentTarget(connection) ? Display.Unavailable
        : connection.FixedRaisedTo is { } raisedTo ? Display.Rpm(raisedTo)
        : connection.FixedTargetsInForce is { } fixedAt ? Display.Rpm(fixedAt.Fan1, fixedAt.Fan2)
        : Display.Rpm(connection.Status?.CurrentEffectiveFanTargetRpm);

    /// <summary>A Fixed is in force that holds the two fans at different speeds.</summary>
    public static bool IsFixedAtTwoSpeeds(RuntimeConnection connection) =>
        connection.FixedTargetsInForce is { } speeds && speeds.Fan1 != speeds.Fan2;

    private static bool AreBoth(RuntimeModeDto mode, string fans) =>
        mode.Zone1FanMode == fans && mode.Zone2FanMode == fans;
}

/// <summary>The few words beside a row of choices.</summary>
public static class StateNote
{
    private const string Reading = "Reading…";

    /// <summary>
    /// Why nothing can be changed, that it is being read or not known what is in use, or what is not
    /// applied.
    /// </summary>
    /// <param name="connection">What is known.</param>
    /// <param name="isKnown">Whether it is known what is in use in this row.</param>
    /// <param name="isChosen">Something is chosen in this row that is not in use.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static string? For(
        RuntimeConnection connection,
        bool isKnown,
        bool isChosen,
        bool isChanging)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Lock(connection) ??
            (isKnown ? isChosen ? "Not applied yet" : null
            : !connection.IsOnline ? ReadingOrNotKnown(connection, isChanging)
            : connection.RuntimeStateName switch
            {
                "Starting" => "Dynamic is starting",
                "Stopping" => "Dynamic is stopping",
                _ => connection.IsCommandInFlight
                    ? "Changing…"
                    : ReadingOrNotKnown(connection, isChanging)
            });
    }

    /// <summary>For how long it stays unknown what is in use, after an emergency or a fault.</summary>
    public static string? Unknown(RuntimeConnection connection, bool isKnown)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return isKnown || !connection.IsLocked || connection.StopCouldHaveEndedFault ? null
            : connection.StopCouldEndFault ? "Not known while this lasts"
            : "Not known until you restart Windows";
    }

    private static string ReadingOrNotKnown(RuntimeConnection connection, bool isChanging) =>
        InUse.IsBeingRead(connection, isChanging) ? Reading : "Not known";

    private static string? Lock(RuntimeConnection connection) =>
        !connection.IsLocked ? null
        : connection.IsGivingBack ? "Wait a moment"
        : connection.StopCouldEndFault ? $"Press {connection.StopName} first"
        : connection.StopCouldHaveEndedFault ? connection.IsAfterWaking ? Reading : "Not known"
        : "Locked, restart Windows";
}
