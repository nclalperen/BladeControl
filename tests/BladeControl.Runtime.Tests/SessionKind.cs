using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Dynamic or a Fixed that is watched, for tests that hold for both. Their cases stand once, in a
/// base class, and run in one class for each kind.
/// </summary>
internal sealed class SessionKind
{
    internal static readonly FanControlProfile Fixed2000 =
        FanControlProfile.Fixed(new FanRpm(2000), new FanRpm(2000));

    private SessionKind(string name)
    {
        Name = name;
    }

    internal static SessionKind Dynamic { get; } = new("Dynamic");

    internal static SessionKind Fixed { get; } = new("Fixed");

    /// <summary>As the event list names it.</summary>
    internal string Name { get; }

    internal bool IsFixed => this == Fixed;

    /// <summary>A CPU temperature that brings about a fan write.</summary>
    internal double CpuForAFanWrite => IsFixed ? 90 : 75;

    /// <summary>
    /// What the status names for the GPU where Dynamic acts at these temperatures. Fixed has full
    /// fans 3 C earlier, and the laptop takes over at the same two.
    /// </summary>
    internal HandoverLimits GpuLimits(HandoverLimits ofDynamic) => IsFixed
        ? ofDynamic with { FullFans = ofDynamic.FullFans - 3 }
        : ofDynamic;

    /// <summary>Switches it on.</summary>
    internal void Start(BladeRuntime runtime)
    {
        if (IsFixed)
        {
            FanControlApplyResult result = runtime.ApplyFanProfile(Fixed2000);
            Assert.IsTrue(result.Succeeded, result.Verification.Message);
        }
        else
        {
            runtime.StartThermalControl();
        }
    }

    /// <summary>
    /// The state of the runtime, where a Fixed that is watched counts as running. The runtime
    /// calls it Stopped, because Dynamic is.
    /// </summary>
    internal RuntimeState StateOf(BladeRuntime runtime) =>
        IsFixed && runtime.State == RuntimeState.Stopped &&
        runtime.GetStatus().FixedProtection.IsWatching
            ? RuntimeState.Running
            : runtime.State;

    /// <summary>What the status says about why BladeControl ended it, or null.</summary>
    internal string? EndedBecause(BladeRuntime runtime) => IsFixed
        ? runtime.GetStatus().FixedProtection.EndedBecause
        : runtime.GetStatus().DynamicEnding?.EndedBecause;
}
