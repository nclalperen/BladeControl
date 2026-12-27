using System.Reflection;

namespace BladeControl.Stress.Gpu;

/// <summary>Says which program may put load on a real graphics card: only the command line.</summary>
/// <remarks>
/// A test that takes the wrong way must not heat the machine it runs on. The names of test
/// programs are not known beforehand, so the one program that may is named instead.
/// </remarks>
internal static class RealCardGate
{
    internal const string OnlyProgram = "BladeControl.Cli";

    internal const string Refusal =
        "Only BladeControl's own command line can put load on the graphics card.";

    internal static bool IsOpen => IsOpenFor(Assembly.GetEntryAssembly()?.GetName().Name);

    internal static bool IsOpenFor(string? program) =>
        string.Equals(program, OnlyProgram, StringComparison.Ordinal);
}
