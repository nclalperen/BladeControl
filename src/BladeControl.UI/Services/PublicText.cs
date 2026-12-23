namespace BladeControl.UI.Services;

/// <summary>Only the outline that the tests need.</summary>
public sealed class PublicText
{
    public PublicText(
        string? userFolder,
        IEnumerable<string?> computerNames,
        string? domain,
        string? userName) => _ = (userFolder, computerNames, domain, userName);

    public string Clean(string text) => text;
}
