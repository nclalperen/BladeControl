using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>What <c>TdrLevel</c> says, with an invented registry.</summary>
[TestClass]
public sealed class WindowsGraphicsRescueTests
{
    [DataTestMethod]
    [DataRow(null, GraphicsRescueState.On, DisplayName = "not set: Windows' own choice")]
    [DataRow(0, GraphicsRescueState.Off)]
    [DataRow(1, GraphicsRescueState.On)]
    [DataRow(3, GraphicsRescueState.On)]
    [DataRow(4, GraphicsRescueState.Unknown)]
    [DataRow("0", GraphicsRescueState.Unknown)]
    public void TheValueIsUnderstood(object? value, GraphicsRescueState expected) =>
        Assert.AreEqual(
            expected,
            WindowsGraphicsRescue.Read((path, name) =>
                (path, name) == (@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrLevel")
                    ? value
                    : throw new AssertFailedException($"It read {path} {name}.")));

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
            "Windows does not reset a hanging graphics card on this computer (TdrLevel is 0).",
            WindowsGraphicsRescue.Describe(GraphicsRescueState.Off));
        Assert.IsNotNull(WindowsGraphicsRescue.Describe(GraphicsRescueState.Unknown));
    }
}
