namespace BladeControl.Runtime;

/// <summary>Whether the service writes its record to the disk.</summary>
/// <param name="Wanted">What the switch says. It outlives a restart of Windows.</param>
/// <param name="Writing">
/// True once a line is really on the disk, and false again when the disk no longer answers. Wanted
/// without this and without <paramref name="WhyNot"/> means that it is still being turned on.
/// </param>
/// <param name="Since">
/// Since when the service has been writing without a break. New after each start of the service
/// and after each failure. Null while it does not write.
/// </param>
/// <param name="LastWritten">When a line last reached the disk, or null when none did yet.</param>
/// <param name="WhyNot">
/// One of the words below when the record is wanted and not written, otherwise null. A newer
/// service may know more words than these.
/// </param>
/// <param name="WhyNotDetail">The type of the error behind it, when there is one.</param>
public sealed record RecordStatus(
    bool Wanted,
    bool Writing,
    DateTimeOffset? Since = null,
    DateTimeOffset? LastWritten = null,
    string? WhyNot = null,
    string? WhyNotDetail = null)
{
    /// <summary>There is too little room on the disk.</summary>
    public const string DiskFull = "DiskFull";

    /// <summary>The folder belongs to somebody else.</summary>
    public const string ForeignFolder = "ForeignFolder";

    /// <summary>The folder is a link to another place.</summary>
    public const string Link = "Link";

    /// <summary>Others than the service and administrators may write in the folder.</summary>
    public const string OthersMayWrite = "OthersMayWrite";

    /// <summary>Old files cannot be deleted, and without that there would be too many.</summary>
    public const string CannotDelete = "CannotDelete";

    /// <summary>The disk does not answer.</summary>
    public const string DiskSilent = "DiskSilent";

    /// <summary>Windows refused it for another reason.</summary>
    public const string Refused = "Refused";
}
