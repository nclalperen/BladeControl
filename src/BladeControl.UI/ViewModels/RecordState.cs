using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>What the service's record does, as far as the app knows.</summary>
public enum RecordKind
{
    /// <summary>The app still connects, or the laptop has just woken.</summary>
    NotKnownYet,

    /// <summary>The service does not answer.</summary>
    NoAnswer,

    /// <summary>This service writes no record.</summary>
    CannotRecord,

    /// <summary>It really writes.</summary>
    On,

    /// <summary>It should write, and says why it does not.</summary>
    NotRecording,

    /// <summary>It should write, and nothing has reached the disk yet.</summary>
    TurningOn,

    /// <summary>It should not write any more, and still does.</summary>
    TurningOff,

    /// <summary>It neither writes nor should.</summary>
    Off
}

/// <summary>
/// The service's record in the words of Settings and of Diagnostics. Both come from here, so they
/// cannot differ.
/// </summary>
/// <param name="Kind">
/// By the service's last word, also while an order of the app is on its way.
/// </param>
/// <param name="Box">The tick box: a tick only while something is written, null for a dash.</param>
/// <param name="CanSwitch">Whether the box can be pressed.</param>
/// <param name="Words">The sentence under the box.</param>
/// <param name="Tone">Its colour. Never a good one: a record is nothing to praise.</param>
/// <param name="Row">The value of the row on Diagnostics.</param>
/// <param name="RowDetail">What stands under that value, or null.</param>
public sealed record RecordState(
    RecordKind Kind,
    bool? Box,
    bool CanSwitch,
    string Words,
    StatusTone Tone,
    string Row,
    string? RowDetail)
{
    private const string Folder = "the folder C:\\ProgramData\\BladeControl";

    public static RecordState For(RuntimeConnection connection, AppVersion app)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(app);
        if (connection.RecordOrder is { } on)
        {
            // The box stays as it was, and open: one that gets locked loses the keyboard.
            string words = on ? "Turning on…" : "Turning off…";
            return ByLastWord(connection, app) with
            {
                CanSwitch = true,
                Words = words,
                Tone = StatusTone.Neutral,
                Row = words,
                RowDetail = null
            };
        }

        if (connection.IsStillConnecting || connection.IsAfterWaking)
        {
            return new RecordState(
                RecordKind.NotKnownYet,
                null,
                false,
                "Not known yet.",
                StatusTone.Muted,
                "Not known yet",
                null);
        }

        return connection.ServiceAnswers ? ByLastWord(connection, app) : NoAnswer;
    }

    private static RecordState NoAnswer { get; } = new(
        RecordKind.NoAnswer,
        null,
        false,
        "Not known: the service does not answer.",
        StatusTone.Muted,
        "Not known",
        "The service does not answer.");

    private static RecordState ByLastWord(RuntimeConnection connection, AppVersion app)
    {
        if (connection.Status is not { } status)
        {
            return NoAnswer;
        }

        if (status.Record is not { } record)
        {
            const string Cannot = "This service can't write a record.";
            bool isAnother = string.IsNullOrWhiteSpace(status.RuntimeBuild) ||
                VersionCheck.IsAnother(app, status.RuntimeBuild);
            return new RecordState(
                RecordKind.CannotRecord,
                false,
                false,
                isAnother ? $"{Cannot} ABOUT says what to do." : Cannot,
                StatusTone.Muted,
                "Not available",
                Cannot);
        }

        return record switch
        {
            { Wanted: true, Writing: true } => On(record),
            { Wanted: true } when !string.IsNullOrWhiteSpace(record.WhyNot) =>
                NotRecording(record.WhyNot, record.WhyNotDetail),
            { Wanted: true } => new RecordState(
                RecordKind.TurningOn,
                null,
                true,
                "Turning on…",
                StatusTone.Neutral,
                "Turning on…",
                null),
            { Writing: true } => new RecordState(
                RecordKind.TurningOff,
                false,
                true,
                "Turning off…",
                StatusTone.Neutral,
                "Turning off…",
                null),
            _ => new RecordState(
                RecordKind.Off,
                false,
                true,
                "Off.",
                StatusTone.Neutral,
                "Off",
                null)
        };
    }

    private static RecordState On(RecordStatus record)
    {
        string? since = record.Since is { } start ? Display.DayAndTime(start) : null;
        string last = record.LastWritten is { } written
            ? $" Last written {Display.DayAndTime(written)}."
            : string.Empty;
        string detail = (since is null ? last : $"Since {since}.{last}").Trim();
        return new RecordState(
            RecordKind.On,
            true,
            true,
            (since is null ? "On." : $"On since {since}.") + last,
            StatusTone.Neutral,
            "On",
            detail.Length == 0 ? null : detail);
    }

    private static RecordState NotRecording(string whyNot, string? type)
    {
        string? known = whyNot switch
        {
            RecordStatus.DiskFull => "less than 500 MB are free on the disk",
            RecordStatus.ForeignFolder => $"{Folder} belongs to somebody else",
            RecordStatus.Link => $"{Folder} is a link to another place",
            RecordStatus.OthersMayWrite => $"others may write in {Folder}",
            RecordStatus.CannotDelete => "old files of the record can't be deleted",
            RecordStatus.DiskSilent => "the disk does not answer",
            RecordStatus.Refused => "Windows refuses it",
            _ => null
        };
        string reason = known ?? "the service names a reason that this app does not know";

        // Diagnostics also has the service's own word where the app has none for it.
        string brackets = string.Join(
            ", ",
            new[] { known is null ? whyNot : null, type }.Where(word => !string.IsNullOrWhiteSpace(word)));
        return new RecordState(
            RecordKind.NotRecording,
            null,
            true,
            $"Not recording: {reason}.",
            StatusTone.Warning,
            "Not recording",
            $"{char.ToUpperInvariant(reason[0])}{reason[1..]}" +
                (brackets.Length == 0 ? "." : $" ({brackets})."));
    }
}
