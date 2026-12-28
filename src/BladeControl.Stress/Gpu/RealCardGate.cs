using System.Reflection;

namespace BladeControl.Stress.Gpu;

/// <summary>Says whether a real graphics card may get load.</summary>
/// <remarks>
/// In this version none may, see <see cref="GraphicsLoadSwitch"/>. Behind that switch: only from
/// the command line, and only where Windows resets a card that hangs.
/// A test that takes the wrong way must not heat the machine it runs on. The names of test
/// programs are not known beforehand, so the one program that may is named instead.
/// </remarks>
internal static class RealCardGate
{
    internal const string OnlyProgram = "BladeControl.Cli";

    internal const string Refusal =
        "Only BladeControl's own command line can put load on the graphics card.";

    /// <summary>Why not in this program on this machine, as a sentence for the user, or null.</summary>
    internal static string? WhyShut() => GraphicsLoadSwitch.IsOff
        ? GraphicsLoadSwitch.WhyOff
        : WhyShutFor(Assembly.GetEntryAssembly()?.GetName().Name, WindowsGraphicsRescue.Read());

    /// <summary>The same behind the switch.</summary>
    internal static string? WhyShutFor(string? program, GraphicsRescueState rescue)
    {
        if (!string.Equals(program, OnlyProgram, StringComparison.Ordinal))
        {
            return Refusal;
        }

        return rescue == GraphicsRescueState.On
            ? null
            : $"The graphics card gets no load. {WindowsGraphicsRescue.Describe(rescue)}";
    }
}
