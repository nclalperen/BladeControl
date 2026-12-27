using System.Reflection;

namespace BladeControl.Stress;

/// <summary>Which build this is, commit included, as BladeControl says it elsewhere.</summary>
public static class StressVersion
{
    public static string Own { get; } =
        typeof(StressVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(StressVersion).Assembly.GetName().Version?.ToString()
        ?? "unknown";
}
