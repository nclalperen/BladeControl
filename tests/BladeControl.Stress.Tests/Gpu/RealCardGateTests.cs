using System.Runtime.InteropServices;
using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>No test reaches a real card, and what Windows itself answers without opening one.</summary>
[TestClass]
public sealed class RealCardGateTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void OnlyTheCommandLineMayOpenARealCard()
    {
        Assert.IsNull(RealCardGate.WhyShutFor("BladeControl.Cli", GraphicsRescueState.On));
        foreach (string? other in new[] { "BladeControl.Service", "BladeControl.UI", "testhost", null })
        {
            Assert.AreEqual(
                RealCardGate.Refusal, RealCardGate.WhyShutFor(other, GraphicsRescueState.On));
        }

    }

    /// <summary>Whatever the program and the setting of Windows: the door asks the switch first.</summary>
    [TestMethod]
    public void InThisVersionTheDoorIsShutForEverybody()
    {
        Assert.IsTrue(GraphicsLoadSwitch.IsOff);
        Assert.AreEqual(
            "Load on the graphics card is switched off in this version.", RealCardGate.WhyShut());
    }

    [TestMethod]
    public void WithoutWindowsRescueNotEvenTheCommandLineMay()
    {
        Assert.AreEqual(
            "The graphics card gets no load. Windows does not reset a hanging graphics card on this "
            + "computer (TdrLevel, TdrDebugMode). After a change of these settings Windows has to be "
            + "restarted.",
            RealCardGate.WhyShutFor("BladeControl.Cli", GraphicsRescueState.Off));
        Assert.AreEqual(
            "The graphics card gets no load. It is not known whether Windows resets a hanging "
            + "graphics card on this computer.",
            RealCardGate.WhyShutFor("BladeControl.Cli", GraphicsRescueState.Unknown));
    }

    [TestMethod]
    public void TheLoadOfTheProductRefusesInATest()
    {
        using var load = new GraphicsStressLoad(Cards.Watched);
        Assert.AreEqual(GraphicsLoadSwitch.WhyOff, load.WhyNotPossible());

        load.Start(TimeSpan.FromMinutes(1));

        Assert.IsTrue(load.WaitUntilGone(TimeSpan.FromSeconds(60)));
        Assert.AreEqual(GraphicsLoadSwitch.WhyOff, load.Report.Fault);
    }

    [TestMethod]
    public void TheLastDoorIsShutAsWell()
    {
        // The pointer leads nowhere: whoever used it would crash.
        GraphicsLoadException exception = Assert.ThrowsException<GraphicsLoadException>(() =>
            Direct3DDevice.OpenRealCard(GraphicsLibraries.OfWindows, 1));
        Assert.AreEqual(GraphicsLoadSwitch.WhyOff, exception.Message);

        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            Direct3DDevice.OpenRealCard(GraphicsLibraries.OfWindows, 0));
    }

    [TestMethod]
    public void WindowsListsItsSoftwareCardAsOne()
    {
        IReadOnlyList<GraphicsAdapter> adapters = new WindowsGraphicsCards().List();
        foreach (GraphicsAdapter adapter in adapters)
        {
            TestContext.WriteLine(adapter.ToString());
        }

        Assert.IsTrue(adapters.All(adapter => adapter.Name.Length > 0));
        Assert.IsTrue(adapters.Any(adapter => adapter.IsSoftware && adapter.VendorId == 0x1414));
    }

    [TestMethod]
    public void TheStructuresHaveTheSizesOfWindows()
    {
        Assert.AreEqual(312, Marshal.SizeOf<DxgiAdapterDescription>());
        Assert.AreEqual(32, Marshal.SizeOf<DxgiVideoMemory>());
        Assert.AreEqual(24, Marshal.SizeOf<Direct3DBufferDescription>());
        Assert.AreEqual(16, Marshal.SizeOf<Direct3DMapped>());
        Assert.AreEqual(32, Marshal.SizeOf<HeatSettings>());
    }

    [TestMethod]
    public void WindowsRescueForAHungCardIsNotSwitchedOff() =>
        Assert.AreEqual(0u, Direct3DConstants.DeviceFlags & 0x100);

    [TestMethod]
    public void AMissingFileOfWindowsIsNamed()
    {
        Assert.IsNull(GraphicsLibraries.OfWindows.WhyMissing());

        string empty = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var libraries = new GraphicsLibraries(empty);
        Assert.AreEqual(
            "The graphics card cannot be loaded, because the Windows file dxgi.dll is missing or "
            + "damaged.",
            libraries.WhyMissing());
        GraphicsLoadException exception = Assert.ThrowsException<GraphicsLoadException>(() =>
            libraries.Function(GraphicsLibraries.Compiler, "D3DCompile"));
        StringAssert.Contains(exception.Message, "d3dcompiler_47.dll");
    }

    [DataTestMethod]
    [DataRow(GraphicsCardLoss.Removed, "taken away")]
    [DataRow(GraphicsCardLoss.Hung, "had to reset")]
    [DataRow(GraphicsCardLoss.Reset, "had to reset")]
    [DataRow(GraphicsCardLoss.DriverError, "driver reported a fault")]
    [DataRow(unchecked((int)0x887A0001), "0x887A0001")]
    public void ALostCardIsPutIntoWords(int code, string expected) =>
        StringAssert.Contains(GraphicsCardLoss.Describe(code), expected);

    [TestMethod]
    public void ACardThatIsThereIsNotLost() => Assert.IsNull(GraphicsCardLoss.Describe(0));
}
