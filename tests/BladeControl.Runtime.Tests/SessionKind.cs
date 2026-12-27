using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Dynamic or a Fixed that is watched, for tests that hold for both. Their cases stand once, in a
/// base class, and run in one class for each kind. Three of them also run with a Dynamic that heat
/// does not lock.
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

    /// <summary>
    /// Dynamic with the switch for the lock off. Only for a runtime that was built with
    /// <see cref="HeatLocksDynamic"/>.
    /// </summary>
    internal static SessionKind DynamicWithoutTheLock { get; } = new("Dynamic");

    /// <summary>As the event list names it.</summary>
    internal string Name { get; }

    internal bool IsFixed => this == Fixed;

    /// <summary>What a runtime for this kind is built with.</summary>
    internal bool HeatLocksDynamic => this != DynamicWithoutTheLock;

    /// <summary>Whether heat that hands the fans to the laptop locks as well.</summary>
    internal bool HeatLocks => HeatLocksDynamic && !IsFixed;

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

    /// <summary>
    /// The state once the laptop had to take over because of heat.
    /// </summary>
    internal RuntimeState StateAfterHeat =>
        HeatLocks ? RuntimeState.EmergencyHandoff : RuntimeState.Stopped;

    /// <summary>The beginning of what the event list says when heat ended it without a lock.</summary>
    internal string HeatEndedIt =>
        $"The CPU or the GPU got too hot. {Name} ended and the laptop has the fans. " +
        "Nothing is locked. ";

    /// <summary>What the status says once heat has ended it and the laptop has the fans.</summary>
    internal void AssertEndedByHeat(BladeRuntime runtime)
    {
        RuntimeStatus status = runtime.GetStatus();
        Assert.AreEqual(StateAfterHeat, status.State);
        Assert.IsFalse(status.StopWouldHandOver);
        Assert.IsFalse(status.FixedProtection.IsWatching);
        Assert.IsNull(status.LastFailureReason);
        Assert.AreEqual(HeatLocks, status.EmergencyStatus is not null);
        if (IsFixed)
        {
            Assert.IsNull(status.DynamicEnding);
            Assert.AreEqual("Emergency", status.FixedProtection.EndedBecause);
            Assert.IsNotNull(status.FixedProtection.EndedAt);
        }
        else
        {
            Assert.AreEqual(HeatLocks ? null : "Emergency", status.DynamicEnding?.EndedBecause);
            Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
        }
    }

    /// <summary>What the status says about why BladeControl ended it, or null.</summary>
    internal string? EndedBecause(BladeRuntime runtime) => IsFixed
        ? runtime.GetStatus().FixedProtection.EndedBecause
        : runtime.GetStatus().DynamicEnding?.EndedBecause;
}
