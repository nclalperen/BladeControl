namespace BladeControl.UI.Services;

/// <summary>
/// The folder with the service's own record, as far as the app needs it: what is in it, and one file of
/// it for somebody else to read. Nothing here asks the service.
/// </summary>
public interface IRecordFolder
{
    /// <summary>Reads the names in the folder and no content. It throws only for a cancellation.</summary>
    Task<RecordLook> LookAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes the last trouble and the last ten minutes into one file of the user's own. It throws only
    /// for a cancellation.
    /// </summary>
    Task<SavedRecord> SaveAsync(CancellationToken cancellationToken);
}

/// <summary>What the names in the folder say.</summary>
/// <param name="HasRecord">Whether there is anything to save.</param>
/// <param name="TroubleWord">The service's word for the last trouble, or null without one.</param>
/// <param name="TroubleAt">When it was, in local time.</param>
/// <param name="WhyNot">Why the folder can't be read, or null.</param>
public sealed record RecordLook(bool HasRecord, string? TroubleWord, DateTime? TroubleAt, string? WhyNot);

/// <summary>How the saving went.</summary>
/// <param name="Path">The file, or null when nothing was saved.</param>
/// <param name="GrowsUntil">
/// When the 5 minutes after the trouble end, in local time, if they were not over yet.
/// </param>
/// <param name="WhyNot">Why nothing was saved, or null.</param>
public sealed record SavedRecord(string? Path, DateTime? GrowsUntil, string? WhyNot);

/// <summary>Answers at once with what it was given, for the design preview, the pictures and the tests.</summary>
public sealed class SampleRecordFolder : IRecordFolder
{
    public RecordLook Look { get; set; } = new(false, null, null, null);

    public SavedRecord Saved { get; set; } = new(null, null, "this is a design preview");

    public Task<RecordLook> LookAsync(CancellationToken cancellationToken) => Task.FromResult(Look);

    public Task<SavedRecord> SaveAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);
}
