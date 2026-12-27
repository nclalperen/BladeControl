using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>Which card gets the load, shown with invented lists.</summary>
[TestClass]
public sealed class GraphicsAdapterPickerTests
{
    [TestMethod]
    public void TheNvidiaCardIsTakenWhereverItStands()
    {
        AssertPicked(Cards.Nvidia);
        AssertPicked(Cards.Intel, Cards.Nvidia, Cards.Software);
        AssertPicked(Cards.Nvidia, Cards.Intel);
    }

    [TestMethod]
    public void NoOtherCardIsTakenInItsPlace()
    {
        const string None = "No NVIDIA graphics card was found.";
        AssertRefused(None);
        AssertRefused(None, Cards.Intel);
        AssertRefused(None, Cards.Software);
        AssertRefused(None, Cards.Intel, Cards.Software);
    }

    [TestMethod]
    public void ASoftwareCardIsNotTakenWhateverItCallsItself() =>
        AssertRefused(
            "No NVIDIA graphics card was found.",
            Cards.Nvidia with { IsSoftware = true });

    [TestMethod]
    public void TwoNvidiaCardsAreRefused() =>
        AssertRefused(
            "More than one NVIDIA graphics card was found.",
            Cards.Nvidia,
            Cards.Nvidia with { Key = 9, DeviceId = 0x2684 });

    [TestMethod]
    public void ACardWhoseTemperatureNobodyWatchesIsRefused()
    {
        const string Other = "The graphics card found is not the one whose temperature is watched.";
        AssertRefused(Other, Cards.Nvidia with { DeviceId = 0x2684 });
        AssertRefused(Other, Cards.Nvidia with { SubSystemId = 1 });
    }

    [TestMethod]
    public void ItNeeds512MegabytesOfFreeMemory()
    {
        const ulong Enough = 512UL * 1024 * 1024;
        AssertRefused(
            "Less than 512 MB of graphics memory is free. Close other programs first.",
            Cards.Nvidia with { FreeMemory = Enough - 1 });
        AssertPicked(Cards.Nvidia with { FreeMemory = Enough });
        AssertPicked(Cards.Nvidia with { FreeMemory = null });
    }

    private static void AssertPicked(params GraphicsAdapter[] adapters)
    {
        GraphicsAdapter? picked =
            GraphicsAdapterPicker.Pick(adapters, Cards.Watched, out string? reason);

        Assert.IsNull(reason);
        Assert.AreEqual(Cards.Nvidia.Key, picked!.Key);
    }

    private static void AssertRefused(string expected, params GraphicsAdapter[] adapters)
    {
        GraphicsAdapter? picked =
            GraphicsAdapterPicker.Pick(adapters, Cards.Watched, out string? reason);

        Assert.IsNull(picked);
        Assert.AreEqual(expected, reason);
    }
}
