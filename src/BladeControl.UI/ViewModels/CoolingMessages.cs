using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What to tell someone after an emergency: what is true now, what caused it, what to do.
/// </summary>
/// <remarks>
/// After an emergency the runtime refuses every fan and performance change until Windows restarts,
/// also over a new start of its service, so that is the only advice that can work. Restart rather
/// than Shut down because Windows' fast startup can keep the service's session across a shutdown.
/// </remarks>
public sealed partial record EmergencyMessage(
    string Title,
    string Detail,
    string Action,
    StatusTone Tone)
{
    private const string LaptopHasControl = "The laptop now controls the fans.";

    public string FullText => $"{Title} {Detail} {Action}";

    /// <summary>The message for the runtime's current state, or null when there is none.</summary>
    /// <remarks>
    /// EmergencyHandoff is reported only once firmware Auto has been verified. A Faulted runtime
    /// that also reports an emergency is one that tried and could not verify it, so that message
    /// must not claim to know who has the fans.
    /// </remarks>
    public static EmergencyMessage? For(RuntimeConnection connection)
    {
        if (!connection.IsOnline || connection.Status is not { } status)
        {
            return null;
        }

        if (status.State is "EmergencyHandoff")
        {
            (string cause, string detail) = Explain(status.EmergencyStatus);
            return new EmergencyMessage(
                $"{cause} {LaptopHasControl}",
                detail,
                "Fan control is locked until you restart Windows. Choose Restart, not Shut down.",
                StatusTone.Warning);
        }

        return status.State is "Faulted" && !string.IsNullOrWhiteSpace(status.EmergencyStatus)
            ? new EmergencyMessage(
                "BladeControl can't confirm who controls the fans.",
                Explain(status.EmergencyStatus).Detail,
                "Restart Windows. Choose Restart, not Shut down.",
                StatusTone.Danger)
            : null;
    }

    /// <summary>
    /// The emergency that was in force when the connection was lost, or null when there was none.
    /// It is history, so unlike <see cref="For"/> it never says who has the fans.
    /// </summary>
    public static EmergencyMessage? LastReported(RuntimeConnection connection)
    {
        if (connection.IsOnline ||
            connection.Status is not { State: "EmergencyHandoff" or "Faulted" } status ||
            (status.State is "Faulted" && string.IsNullOrWhiteSpace(status.EmergencyStatus)))
        {
            return null;
        }

        return AsHistory(status);
    }

    internal static EmergencyMessage AsHistory(RuntimeStatusDto status)
    {
        (string cause, string detail) = Explain(status.EmergencyStatus);
        return new EmergencyMessage(
            $"Last reported emergency: {cause}",
            detail,
            "Restart Windows. Choose Restart, not Shut down.",
            StatusTone.Warning);
    }

    // The runtime reports the cause only as a sentence. Anything not recognised here is called a
    // safety stop: saying "too hot" when a sensor failed would send someone after the wrong thing.
    private static (string Cause, string Detail) Explain(string? reason)
    {
        reason ??= string.Empty;
        if (TemperatureReached().Match(reason) is { Success: true } reached)
        {
            return ("Too hot.",
                $"{reached.Groups["part"].Value} reached {Degrees(reached)}.");
        }

        if (TemperatureHeld().Match(reason) is { Success: true } held)
        {
            return ("Too hot.",
                $"{held.Groups["part"].Value} stayed at {Degrees(held)} or more.");
        }

        if (reason.Contains("Telemetry provider failure", StringComparison.Ordinal))
        {
            return ("Temperature readings stopped.",
                "BladeControl could not read the temperatures.");
        }

        return ReadingLost().Match(reason) is { Success: true } lost
            ? ("Temperature readings stopped.",
                $"{lost.Groups["part"].Value} temperature was missing or out of date.")
            : ("Fan control stopped for safety.", "Diagnostics has the reason.");
    }

    private static string Degrees(Match match) =>
        $"{WholeDegrees().Replace(match.Groups["value"].Value, string.Empty)} °C";

    [GeneratedRegex(@"\b(?<part>CPU|GPU) (Package|core) temperature reached (?<value>[\d.,]+) C\b")]
    private static partial Regex TemperatureReached();

    [GeneratedRegex(@"\b(?<part>CPU|GPU) (Package|core) temperature held at or above (the )?(?<value>[\d.,]+) C\b")]
    private static partial Regex TemperatureHeld();

    [GeneratedRegex(@"\b(?<part>CPU|GPU) (Package|core) temperature is (unavailable|invalid|stale)\b")]
    private static partial Regex ReadingLost();

    [GeneratedRegex(@"[.,]0$")]
    private static partial Regex WholeDegrees();
}

public enum FirstLineButton
{
    None,
    Stop,
    Reconnect
}

/// <summary>
/// Who controls the fans, or that nobody can say. Both windows show it first, on every page.
/// </summary>
/// <remarks>
/// It names someone only when <see cref="InUse"/> does, so it can never say more than the ticks. An
/// answer that is too old names nobody.
/// </remarks>
/// <param name="Sign">
/// One word for an emergency, a fault or a lost service. With one, colour fills the whole line.
/// </param>
/// <param name="FixedWarning">
/// That a Fixed speed ignores heat, where the words before it do not say so already.
/// </param>
public sealed record FirstLineMessage(
    string Title,
    string? Detail = null,
    string? Action = null,
    StatusTone Tone = StatusTone.Neutral,
    string? Sign = null,
    FirstLineButton Button = FirstLineButton.None,
    string? FixedWarning = null)
{
    private const string NotKnown = "Not known who controls the fans.";

    private const string CannotRead = "BladeControl can't read them right now.";

    /// <summary>What a screen reader says when the service falls silent in an emergency.</summary>
    internal const string Silent = $"{NotKnown} {CannotRead}";

    private const string Reading = "Reading who controls the fans.";

    private const string PressFirmware = "Press Firmware to give them back to the laptop.";

    /// <summary>
    /// The service tries again by itself for some seconds, so this is no fault yet. It says what the
    /// service does, not that the laptop will answer.
    /// </summary>
    private static readonly FirstLineMessage GivingBack = new(
        "Giving the fans back to the laptop.",
        $"{FixedMessage.WasInterrupted} The laptop has not confirmed yet that it has the fans. " +
            "Wait a few seconds.",
        Tone: StatusTone.Warning,
        Button: FirstLineButton.Stop);

    /// <summary>A Fixed speed that this line does not name may still hold the fans.</summary>
    public bool MayFixedBeOn { get; private init; }

    public string FullText => Join(Title, Detail, Action, FixedWarning);

    /// <param name="connection">What is known.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static FirstLineMessage For(RuntimeConnection connection, bool isChanging = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        FirstLineMessage line = connection.IsOnline
            ? Online(connection, isChanging)
            : Offline(connection);
        return !connection.MayFixedBeOn || connection.IsFixedInForce ||
            connection.IsGivingBack || connection.IsAfterWaking
            ? line
            : line with
            {
                Tone = line.Sign is null ? StatusTone.Warning : line.Tone,
                FixedWarning = connection.WasFixedWatched
                    ? FixedMessage.NobodyKnows
                    : $"{FixedMessage.Title(connection)} {FixedMessage.Detail}",
                MayFixedBeOn = true
            };
    }

    internal static string Join(params string?[] sentences) =>
        string.Join(' ', sentences.Where(sentence => !string.IsNullOrWhiteSpace(sentence)));

    private static FirstLineMessage Offline(RuntimeConnection connection)
    {
        if (connection.IsStillConnecting)
        {
            return new FirstLineMessage("Connecting to the BladeControl service.");
        }

        return new FirstLineMessage(
            "Not connected to the BladeControl service.",
            "It can't tell you who controls the fans. Diagnostics has the technical reason.",
            EmergencyMessage.LastReported(connection)?.FullText ??
                (connection.RuntimeStateName is "Faulted"
                    ? "Last reported: a fault. BladeControl could not confirm who controls the fans."
                    : null),
            StatusTone.Danger,
            "Service lost",
            FirstLineButton.Reconnect);
    }

    private static FirstLineMessage Online(RuntimeConnection connection, bool isChanging) =>
        connection.RuntimeStateName switch
        {
            "EmergencyHandoff" => Emergency(connection),
            "Faulted" when connection.IsGivingBack => GivingBack,
            "Running" or "Faulted" when connection.IsAfterWaking =>
                new FirstLineMessage(Reading, Button: FirstLineButton.Stop),
            "Faulted" => Fault(connection),
            _ when connection.IsAfterWaking => new FirstLineMessage(Reading),
            "Starting" when connection.ServiceAnswers =>
                new FirstLineMessage("Dynamic is starting.", "Wait a moment."),
            "Stopping" when connection.ServiceAnswers =>
                new FirstLineMessage("Dynamic is stopping.", "Wait a moment."),
            "Running" when connection.ServiceAnswers => new FirstLineMessage(
                "Dynamic controls the fans.",
                "Speed follows the temperature.",
                Button: FirstLineButton.Stop),
            "Running" => new FirstLineMessage(
                NotKnown,
                CannotRead,
                Tone: StatusTone.Warning,
                Button: FirstLineButton.Stop),
            "Stopped" => connection.IsFixedInForce
                ? Fixed(connection, isChanging)
                : Stopped(connection, isChanging),
            _ => new FirstLineMessage(NotKnown, CannotRead, Tone: StatusTone.Warning)
        };

    private static FirstLineMessage Stopped(RuntimeConnection connection, bool isChanging) =>
        InUse.Cooling(connection) == CoolingMode.FirmwareAuto
            ? FixedMessage.Ended(connection) is { } ended
                ? new FirstLineMessage(ended.Title, ended.Detail, Tone: ended.Tone)
                : new FirstLineMessage(
                    "The laptop controls the fans.",
                    "Firmware is on. BladeControl leaves the fans alone.")
        : connection.IsReadingFans || InUse.IsSettling(connection, isChanging)
            ? new FirstLineMessage(Reading)
        : new FirstLineMessage(
            NotKnown,
            connection.KnownState is not null ? PressFirmware : CannotRead,
            Tone: StatusTone.Warning);

    private static FirstLineMessage Fixed(RuntimeConnection connection, bool isChanging) =>
        InUse.NamesFixed(connection)
            ? FixedMessage.Watched(connection) is { } watched
                ? new FirstLineMessage(watched.Title, watched.Detail, Tone: watched.Tone)
                : new FirstLineMessage(
                    FixedMessage.Title(connection),
                    FixedMessage.Detail,
                    Tone: StatusTone.Warning)
            : connection.WasFixedWatched && !connection.ServiceAnswers
                ? new FirstLineMessage(
                    NotKnown,
                    FixedMessage.NobodyKnows,
                    Tone: StatusTone.Warning)
            : InUse.IsSettling(connection, isChanging) && connection.FixedTargetsInForce is not null
                ? new FirstLineMessage(Reading)
            : connection.IsFixedWatched
                ? new FirstLineMessage(
                    NotKnown,
                    FixedMessage.MayStillBeOn,
                    PressFirmware,
                    StatusTone.Warning)
            : new FirstLineMessage(
                NotKnown,
                "A Fixed speed may still be on, and it does not watch temperature.",
                PressFirmware,
                StatusTone.Warning,
                FixedWarning: FixedMessage.Detail);

    private static FirstLineMessage Emergency(RuntimeConnection connection)
    {
        // Who has the fans was confirmed at the handover. A service that no longer answers cannot
        // vouch for it.
        EmergencyMessage message = EmergencyMessage.For(connection)!;
        return connection.ServiceAnswers
            ? Filled(message, "Emergency")
            : new FirstLineMessage(
                NotKnown,
                CannotRead,
                EmergencyMessage.AsHistory(connection.Status!).FullText,
                message.Tone,
                "Emergency",
                FirstLineButton.Stop);
    }

    private static FirstLineMessage Fault(RuntimeConnection connection) =>
        Filled(
            EmergencyMessage.For(connection) ?? new EmergencyMessage(
                "BladeControl can't confirm who controls the fans.",
                "Diagnostics has the reason.",
                connection.StopWouldHandOver
                    ? $"{connection.StopName} asks the laptop once more to take them. If this stays, " +
                        "restart Windows."
                    : "Restart Windows. Choose Restart, not Shut down.",
                StatusTone.Danger),
            "Fault");

    private static FirstLineMessage Filled(EmergencyMessage message, string sign) => new(
        message.Title,
        message.Detail,
        message.Action,
        message.Tone,
        sign,
        FirstLineButton.Stop);
}

/// <summary>One step of <see cref="WhatToDo"/>, with its number.</summary>
public sealed record WhatToDoStep(int Number, string Text)
{
    // Screen readers read a listed item by its text.
    public override string ToString() => $"{Number}. {Text}";
}

/// <summary>
/// The steps out of an emergency, a fault or a lost service, beside the first line that says what
/// happened.
/// </summary>
/// <remarks>
/// A restart was tried once, on 27 December 2026, and it opened the lock. Nothing here says so: once is
/// too little for a promise.
/// </remarks>
/// <param name="Steps">What to do, one after the other.</param>
/// <param name="Note">What to know beside the steps.</param>
/// <param name="Tone">As the first line, so that both have one colour.</param>
public sealed record WhatToDo(IReadOnlyList<WhatToDoStep> Steps, string? Note, StatusTone Tone)
{
    public static WhatToDo? For(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        FirstLineMessage line = FirstLineMessage.For(connection);
        if (line.Sign is null)
        {
            return null;
        }

        if (!connection.IsOnline)
        {
            return Create(
                line.Tone,
                "Diagnostics has the technical reason.",
                "Press Reconnect.",
                "If that does not help, restart Windows.");
        }

        // Only then does a new Stop do anything. In every other fault it would change nothing.
        bool stopTriesAgain = connection.RuntimeStateName is "Faulted" && connection.StopWouldHandOver;
        return connection.StopCouldEndFault
            ? Create(
                line.Tone,
                null,
                $"Press {connection.StopName}.",
                "If the red stays: save your work and restart Windows.",
                "Choose Restart, not Shut down.")
            : Create(
                line.Tone,
                stopTriesAgain
                    ? $"{connection.StopName} asks the laptop once more to take the fans. It does not " +
                        "replace the restart."
                    : null,
                "Save your work.",
                "Open Start, then Power.",
                "Choose Restart, not Shut down.");
    }

    public override string ToString() =>
        FirstLineMessage.Join([.. Steps.Select(step => step.ToString()), Note]);

    private static WhatToDo Create(StatusTone tone, string? note, params string[] steps) => new(
        [.. steps.Select((text, index) => new WhatToDoStep(index + 1, text))],
        note,
        tone);
}

/// <summary>
/// Sentences of the service that the app looks for. Its answers carry nothing else that would tell
/// these cases from others.
/// </summary>
public static class ServiceSentence
{
    /// <summary>
    /// How the reason begins when a pause of the laptop ended something (LockExcuse.Describe). While a
    /// fault has it, no press has failed since.
    /// </summary>
    public const string WasInterrupted = "BladeControl was interrupted for ";

    /// <summary>A new speed of a Fixed was taken, but heat holds the fans up.</summary>
    public const string SpeedCountsLater = "The new speed counts as soon as the laptop is cooler.";

    /// <summary>A Stop in a fault in which nothing was left to stop.</summary>
    public const string NothingToHandOver =
        "Nothing was handed over, because BladeControl had already found both fans in Auto.";

    /// <summary>
    /// How the line begins that the service writes some seconds after a start or a change of the mode
    /// (BladeRuntime.ConfirmGpuLimits). It tells of no change: that one had a line of its own before.
    /// </summary>
    public const string LimitsConfirmed = "GPU thermal limits confirmed for ";
}

/// <summary>What a first line, or a box, says about a cooling mode.</summary>
public sealed record CoolingWords(string Title, string Detail, StatusTone Tone);

/// <summary>
/// Says plainly what Fixed does when the laptop gets hot, wherever Fixed is chosen, in force or over.
/// </summary>
/// <remarks>
/// With a service that watches it, heat speeds both fans up. With an older one Fixed ignores heat, and
/// so it does wherever the service says that it does not watch.
/// </remarks>
public static class FixedMessage
{
    internal const string MayStillBeOn = "A Fixed speed may still be on.";

    /// <summary>The service's word for an end because the graphics card named no usable limits.</summary>
    internal const string LimitsUnknown = "LimitsUnknown";

    /// <summary>The service watched it, but is silent or gone.</summary>
    internal const string NobodyKnows =
        $"{MayStillBeOn} Not known if anything watches the temperature.";

    /// <summary>Not that the laptop slept: a very busy moment looks the same.</summary>
    internal const string WasInterrupted = "BladeControl was interrupted, for example by a sleep.";

    /// <summary>
    /// What comes after the laptop itself had to take over from Dynamic. Heat that ends a Fixed locks
    /// nothing.
    /// </summary>
    internal const string Locks = "fan control normally locks";

    /// <summary>One line in the small panel. That they go back again is said once they are raised.</summary>
    private const string SpeedsUp = "If the laptop gets too hot, both fans speed up.";

    public const string Detail =
        "The fans will not speed up if the laptop gets hot. Its own slowdown and shutdown " +
        "protection still works.";

    public static string Title(RuntimeConnection connection) =>
        !connection.MayFixedBeOn
            ? "Fixed does not watch temperature."
            : $"{InForce(connection)}. Not watching temperature.";

    /// <summary>While Fixed is chosen and not on.</summary>
    /// <param name="connection">What is known.</param>
    /// <param name="fan1">The speed chosen for the first fan.</param>
    /// <param name="fan2">The speed chosen for the second fan.</param>
    public static CoolingWords Chosen(RuntimeConnection connection, int fan1, int fan2)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.CanWatchFixed
            ? new CoolingWords("Fixed keeps one speed.", WhenTooHot(fan1, fan2), StatusTone.Neutral)
            : new CoolingWords(Title(connection), Detail, StatusTone.Warning);
    }

    /// <summary>A Fixed that is on and watched. Null when it is not.</summary>
    public static CoolingWords? Watched(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.IsFixedWatched || connection.FixedTargetsInForce is not { } chosen)
        {
            return null;
        }

        string title = $"{InForce(connection)}.";
        if (connection.FixedRaisedTo is { } raisedTo)
        {
            return IsAlreadyThatFast(connection)
                ? new CoolingWords(
                    $"{title} The laptop got too hot.",
                    "The fans can't run faster. If it gets hotter and stays so, the laptop takes over " +
                        "and Fixed ends.",
                    StatusTone.Warning)
                : new CoolingWords(
                    Raised(raisedTo),
                    $"They go back to {Display.Rpm(chosen.Fan1, chosen.Fan2)} once the laptop is cooler.",
                    StatusTone.Warning);
        }

        return new CoolingWords(title, WhenTooHot(chosen.Fan1, chosen.Fan2), StatusTone.Neutral);
    }

    /// <summary>What heat does to a watched Fixed. At the highest speed nothing can speed up.</summary>
    private static string WhenTooHot(int fan1, int fan2) =>
        Math.Min(fan1, fan2) >= RuntimeUiPolicy.MaximumFanRpm
            ? "This is the highest speed. If the laptop gets too hot and stays so, it takes over and " +
                "Fixed ends."
            : SpeedsUp;

    /// <summary>
    /// Dynamic or Fixed has ended without a lock, and nothing was started since. Null otherwise.
    /// </summary>
    public static CoolingWords? Ended(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.LastEnding is { } ending
            ? Ended(ending.Who, ending.Because, ending.At, connection.Now)
            : null;
    }

    /// <summary>
    /// A cooling mode that ended without a lock, once the laptop was read with both fans in Auto.
    /// </summary>
    /// <param name="who">"Fixed" or "Dynamic".</param>
    /// <param name="because">The service's one word for it. It may know more of them than the app.</param>
    /// <param name="at">When, or null when the service does not say.</param>
    /// <param name="now">The day is named when it is another one.</param>
    /// <param name="zone">Null for the laptop's own.</param>
    public static CoolingWords Ended(
        string who,
        string because,
        DateTimeOffset? at,
        DateTimeOffset now,
        TimeZoneInfo? zone = null)
    {
        string when = at is { } time ? $" {Display.At(time, now, zone)}" : string.Empty;
        (string cause, string? advice, StatusTone tone) = WhyEnded(who, because);
        return new CoolingWords(
            $"{who} ended{when}. The laptop controls the fans.",
            FirstLineMessage.Join(cause, advice),
            tone);
    }

    /// <summary>
    /// Why something ended without a lock, and apart from it how to go on, which holds only while
    /// nothing is on. Null where the cause says it all.
    /// </summary>
    internal static (string Cause, string? Advice, StatusTone Tone) WhyEnded(string who, string because)
    {
        string again = who is "Dynamic"
            ? "Start Dynamic again when you want it."
            : "Choose Fixed again if you want it.";
        return because switch
        {
            FixedProtection.Heat when who is "Fixed" => (
                "It got too hot for this speed again and again. Choose a higher speed or Dynamic once " +
                    "it is cooler.",
                null,
                StatusTone.Warning),
            FixedProtection.Emergency when who is "Fixed" => (
                "The laptop got too hot. Nothing is locked.",
                "Choose Fixed again once it is cooler.",
                StatusTone.Warning),
            FixedProtection.Pause => (WasInterrupted, again, StatusTone.Neutral),

            // Not which mode is on now, and not that the laptop was warm: neither is always true.
            FixedProtection.OutsideChange => (
                "The mode or a level was changed outside BladeControl. Nothing is locked.",
                again,
                StatusTone.Warning),
            LimitsUnknown => (
                "The graphics card did not name its temperature limits. Nothing is locked.",
                again,
                StatusTone.Warning),
            _ => (
                "Nothing is locked. Diagnostics has the reason in its event list.",
                null,
                StatusTone.Warning)
        };
    }

    /// <summary>
    /// It got too hot, but both fans were chosen as fast as heat would make them, so nothing was raised.
    /// </summary>
    internal static bool IsAlreadyThatFast(RuntimeConnection connection) =>
        connection.FixedRaisedTo is { } raisedTo &&
        connection.FixedTargetsInForce is { } chosen &&
        Math.Min(chosen.Fan1, chosen.Fan2) >= raisedTo;

    internal static string Raised(int raisedTo) =>
        $"Heat has raised the fans to {Display.Rpm(raisedTo)}.";

    /// <summary>"Fixed 3,500 RPM", or both speeds when they differ.</summary>
    public static string InForce(RuntimeConnection connection) =>
        !InUse.NamesFixed(connection) || connection.FixedTargetsInForce is not { } targets
            ? "A Fixed speed may still be on"
            : targets.Fan1 == targets.Fan2
                ? $"Fixed {Display.Rpm(targets.Fan1)}"
                : $"Fixed {Display.Rpm(targets.Fan1)} and {Display.Rpm(targets.Fan2)}";
}

/// <summary>What the laptop is on, for the second sentence of a failed command's message.</summary>
public static class CurrentStateMessage
{
    public static string? Performance(RuntimeConnection connection)
    {
        if (!connection.IsOnline || connection.Performance is not { } state ||
            state.Mode.Zone1PerformanceMode != state.Mode.Zone2PerformanceMode)
        {
            return null;
        }

        string mode = state.Mode.Zone1PerformanceMode;
        return mode == "Custom"
            ? $"{mode} · CPU {state.CpuLevel} · GPU {state.GpuLevel}"
            : mode;
    }

    /// <summary>Null when the runtime cannot vouch for who has the fans.</summary>
    public static string? Cooling(RuntimeConnection connection) =>
        InUse.Cooling(connection) switch
        {
            CoolingMode.DynamicCurve => "Dynamic is running.",
            CoolingMode.Fixed when connection.FixedRaisedTo is { } raisedTo &&
                !FixedMessage.IsAlreadyThatFast(connection) =>
                $"Fixed is on. {FixedMessage.Raised(raisedTo)}",
            CoolingMode.Fixed => $"The fans are on {FixedMessage.InForce(connection)}.",
            CoolingMode.FirmwareAuto => "The laptop controls the fans.",
            _ => null
        };

    /// <summary>The state the service reports, in a sentence, while the connection is online.</summary>
    public static string RuntimeState(RuntimeConnection connection) =>
        !connection.ServiceAnswers && connection.RuntimeStateName is not "Faulted"
            ? "The service does not answer. This is the last state it reported."
        : connection.IsFixedWatched
            ? InUse.NamesFixed(connection)
                ? "Runtime Core holds a Fixed fan target and watches the temperature."
                : $"Runtime Core watches the temperature. {FixedMessage.MayStillBeOn}"
        : connection.IsFixedInForce && !InUse.NamesFixed(connection)
            ? $"{Display.RuntimeStateDescription("Stopped")} A Fixed speed may still be on."
        : connection.RuntimeStateName is "Faulted" &&
            string.IsNullOrWhiteSpace(connection.Status?.LastFailureReason)
            ? "Runtime Core faulted."
        : Display.RuntimeStateDescription(
            connection.RuntimeStateName,
            connection.Status?.CurrentProfile);
}

/// <summary>
/// A change of the cooling: what to say when it failed, and when it reported an error although what
/// was asked for is now in use.
/// </summary>
public sealed record CoolingChange(
    string Failure,
    string WorkedAnyway,
    Func<RuntimeConnection, bool> IsInUse)
{
    public static CoolingChange Firmware { get; } = new(
        "Firmware was not applied.",
        "Firmware is on, but the change reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.FirmwareAuto);

    public static CoolingChange Start { get; } = new(
        "Dynamic did not start.",
        "Dynamic is running, but starting it reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.DynamicCurve);

    public static CoolingChange Stop { get; } = new(
        "Dynamic did not stop.",
        "Dynamic has stopped, but stopping it reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.FirmwareAuto);

    /// <summary>
    /// A Stop in a fault after Fixed. Not "Fixed did not stop": the service can say that it ended, but
    /// not who has the fans.
    /// </summary>
    public static CoolingChange StopFixed { get; } = new(
        "Stop Fixed did not work.",
        "Fixed has stopped, but stopping it reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.FirmwareAuto);

    /// <summary>After an emergency that the app did not see begin.</summary>
    public static CoolingChange StopFanControl { get; } = new(
        "Stop fan control did not work.",
        "Fan control has stopped, but stopping it reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.FirmwareAuto);

    public static CoolingChange Fixed(int fan1, int fan2) => new(
        "Fixed was not applied.",
        "Fixed is on, but the change reported an error.",
        connection => InUse.Cooling(connection) == CoolingMode.Fixed &&
            connection.FixedTargetsInForce == (fan1, fan2));
}
