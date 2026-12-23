namespace BladeControl.UI.Services;

/// <summary>Which build a program is. Only the outline that the tests need.</summary>
public sealed record AppVersion(string Whole)
{
    public static AppVersion Own { get; } = new("unknown");

    public string Short => Whole;
}
