using System.Reflection;

namespace BladeControl.UI.Services;

/// <summary>Which build a program is: its number, and after a "+" the commit it was built from.</summary>
public sealed record AppVersion(string Whole)
{
    /// <summary>This app, as its own built file says. No text in the code has a number.</summary>
    public static AppVersion Own { get; } = Of(typeof(AppVersion).Assembly);

    /// <summary>For people: without the commit.</summary>
    public string Short => Whole.Split('+', 2)[0];

    /// <summary>Read in the same way as the service reads its own.</summary>
    public static AppVersion Of(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return new AppVersion(
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
            assembly.GetName().Version?.ToString() ??
            "unknown");
    }
}
