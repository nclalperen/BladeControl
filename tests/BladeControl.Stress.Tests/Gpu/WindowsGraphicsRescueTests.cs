using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>What <c>TdrLevel</c> and <c>TdrDebugMode</c> say, with an invented registry.</summary>
[TestClass]
public sealed class WindowsGraphicsRescueTests
{
    [DataTestMethod]
    [DataRow(null, null, GraphicsRescueState.On, DisplayName = "not set: Windows' own choice")]
    [DataRow(3, null, GraphicsRescueState.On)]
    [DataRow(3, 2, GraphicsRescueState.On)]
    [DataRow(null, 3, GraphicsRescueState.On)]
    [DataRow(0, null, GraphicsRescueState.Off, DisplayName = "level 0: detects nothing")]
    [DataRow(1, null, GraphicsRescueState.Off, DisplayName = "level 1: blue screen")]
    [DataRow(2, null, GraphicsRescueState.Off, DisplayName = "level 2: never built")]
    [DataRow(3, 1, GraphicsRescueState.Off, DisplayName = "mode 1: ignores every hang")]
    [DataRow("3", 1, GraphicsRescueState.Off)]
    [DataRow(3, 0, GraphicsRescueState.Unknown, DisplayName = "mode 0: waits for a debugger")]
    [DataRow(4, null, GraphicsRescueState.Unknown)]
    [DataRow("3", null, GraphicsRescueState.Unknown)]
    [DataRow(3, "2", GraphicsRescueState.Unknown)]
    public void TheValuesAreUnderstood(object? level, object? mode, GraphicsRescueState expected) =>
        Assert.AreEqual(
            expected,
            WindowsGraphicsRescue.Read((path, name) => (path, name) switch
            {
                (@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrLevel") => level,
                (@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDebugMode") => mode,
                _ => throw new AssertFailedException($"It read {path} {name}.")
            }));

    [TestMethod]
    public void WhatCannotBeReadIsNotKnown() =>
        Assert.AreEqual(
            GraphicsRescueState.Unknown,
            WindowsGraphicsRescue.Read((_, _) => throw new UnauthorizedAccessException()));

    [TestMethod]
    public void OneLineSaysThatItIsOff()
    {
        Assert.IsNull(WindowsGraphicsRescue.Describe(GraphicsRescueState.On));
        Assert.AreEqual(
            "Windows does not reset a hanging graphics card on this computer (TdrLevel, TdrDebugMode). "
            + "After a change of these settings Windows has to be restarted.",
            WindowsGraphicsRescue.Describe(GraphicsRescueState.Off));
        Assert.IsNotNull(WindowsGraphicsRescue.Describe(GraphicsRescueState.Unknown));
    }
}
