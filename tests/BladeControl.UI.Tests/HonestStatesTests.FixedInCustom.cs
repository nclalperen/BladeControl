using System.Globalization;
using BladeControl.UI.Ipc;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Both windows say that the fans need time, and that in Custom a low Fixed may stay faster than it was
/// set, where Firmware can be quieter.
/// </summary>
public sealed partial class HonestStatesTests
{
    private static string FasterInCustom =>
        $"In Custom, Fixed may stay near {3800:N0} RPM. Firmware can be quieter.";

    private static string FansNeedTime =>
        $"The fans need time: from {2000:N0} to {5000:N0} RPM can take more than a minute.";

    [DataTestMethod]
    [DataRow(2000, false)]
    [DataRow(2000, true)]
    [DataRow(3700, false)]
    [DataRow(3700, true)]
    public async Task ALowFixedInCustomSaysThatTheFansCanBeFaster(int rpm, bool isInForce)
    {
        using Bench bench = await FixedOpenAsync("custom", rpm, rpm, isInForce);

        AssertInCustom(bench, hasPlace: true, isSaid: true);
    }

    [DataTestMethod]
    [DataRow(3800, false)]
    [DataRow(3800, true)]
    [DataRow(5000, false)]
    [DataRow(5000, true)]
    public async Task FromThirtyEightHundredOnItIsNotSaidAndItsPlaceStays(int rpm, bool isInForce)
    {
        using Bench bench = await FixedOpenAsync("custom", rpm, rpm, isInForce);

        AssertInCustom(bench, hasPlace: true, isSaid: false);
    }

    /// <summary>As a binding has it: a value is only read again when its name is raised.</summary>
    [TestMethod]
    public async Task TheSentenceFollowsTheSliderAtOnce()
    {
        using Bench bench = await FixedOpenAsync("custom", 3700, 3700, isInForce: false);
        var shown = new Dictionary<CompactControlViewModel, (string? Note, bool Has)>();
        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            shown[window] = (window.CustomNote, window.HasCustomNote);
            window.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CompactControlViewModel.CustomNote))
                {
                    shown[window] = (window.CustomNote, shown[window].Has);
                }
                else if (args.PropertyName == nameof(CompactControlViewModel.HasCustomNote))
                {
                    shown[window] = (shown[window].Note, window.HasCustomNote);
                }
            };
        }

        foreach (CompactControlViewModel moved in WindowsOf(bench))
        {
            foreach (int rpm in new[] { 3700, 3800, 3700 })
            {
                moved.FanTarget = rpm;
                foreach (CompactControlViewModel window in WindowsOf(bench))
                {
                    Assert.AreEqual(rpm < 3800 ? FasterInCustom : null, shown[window].Note, $"{rpm}");
                    Assert.AreEqual(rpm < 3800, shown[window].Has, $"{rpm}");
                    Assert.IsTrue(window.HasPlaceForCustomNote, $"{rpm}");
                }
            }
        }
    }

    [DataTestMethod]
    [DataRow(2000, 4200, false)]
    [DataRow(4200, 2000, false)]
    [DataRow(2000, 4200, true)]
    [DataRow(4200, 2000, true)]
    public async Task WithTwoSpeedsTheLowerOneCounts(int fan1, int fan2, bool isInForce)
    {
        using Bench bench = await FixedOpenAsync("custom", fan1, fan2, isInForce);

        Assert.AreEqual(fan1, bench.Panel.Fan1Target);
        Assert.AreEqual(fan2, bench.Panel.Fan2Target);
        AssertInCustom(bench, hasPlace: true, isSaid: true);
    }

    [DataTestMethod]
    [DataRow("Balanced")]
    [DataRow("Silent")]
    [DataRow("Custom only chosen")]
    [DataRow("the last look is too old")]
    [DataRow("the look after a change failed")]
    [DataRow("offline")]
    public async Task OnlyCustomInUseBringsIt(string state)
    {
        string mode = state switch
        {
            "Balanced" or "Custom only chosen" => "firmware",
            "Silent" => "silent",
            _ => "custom"
        };
        using Bench bench = await FixedOpenAsync(mode, 2000, 2000, isInForce: false);
        AssertInCustom(bench, hasPlace: mode == "custom", isSaid: mode == "custom");
        switch (state)
        {
            case "Custom only chosen":
                bench.Panel.SelectCustomCommand.Execute(null);
                bench.Panel.SelectFixedCommand.Execute(null);
                Assert.IsTrue(bench.Panel.IsCustomSelected);
                break;
            case "the last look is too old":
                bench.Client.RejectReadsWith = "The laptop did not answer.";
                await bench.PollFor(26);
                Assert.IsNull(InUse.Performance(bench.Shell.Connection));
                break;
            case "the look after a change failed":
                bench.Client.RejectReadsWith = "The laptop did not answer.";
                await RunAsync(bench.Panel.ApplyFixedCommand);
                await bench.PollFor(2);
                Assert.IsNull(InUse.Performance(bench.Shell.Connection));
                break;
            case "offline":
                bench.Client.IsOnline = false;
                await bench.PollFor(1);
                bench.Shell.FansThermal.Mode = CoolingMode.Fixed;
                Assert.IsFalse(bench.Shell.Connection.IsOnline);
                break;
        }

        AssertInCustom(bench, hasPlace: false, isSaid: false);
    }

    /// <summary>The app forgets its last look with every change, but nothing may move because of it.</summary>
    [DataTestMethod]
    [DataRow("the command")]
    [DataRow("the reading after it")]
    public async Task WhileFixedIsBeingAppliedTheSentenceStays(string held)
    {
        using Bench bench = await FixedOpenAsync("custom", 2000, 2000, isInForce: false);
        int gone = 0;
        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            window.PropertyChanged += (_, _) =>
            {
                if (!window.HasPlaceForCustomNote || window.CustomNote != FasterInCustom)
                {
                    Interlocked.Increment(ref gone);
                }
            };
        }

        TaskCompletionSource gate = Gate();
        AsyncRelayCommand apply = bench.Panel.ApplyFixedCommand;
        try
        {
            if (held == "the command")
            {
                bench.Client.CommandGate = gate;
                apply.Execute(null);
                await UiTestWait.UntilAsync(() => bench.Shell.Connection.IsCommandInFlight);
            }
            else
            {
                bench.Client.ReadGate = gate;
                apply.Execute(null);
                await UiTestWait.UntilAsync(() => bench.Client.IsReadHeld);
            }

            Assert.IsNull(InUse.Performance(bench.Shell.Connection), "Nothing newer is known.");
            AssertInCustom(bench, hasPlace: true, isSaid: true);
        }
        finally
        {
            bench.Client.CommandGate = null;
            bench.Client.ReadGate = null;
            gate.TrySetResult();
            await UiTestWait.UntilAsync(() => !apply.IsRunning);
        }

        await bench.PollFor(1);
        Assert.IsTrue(bench.Shell.Connection.IsFixedInForce);
        AssertInCustom(bench, hasPlace: true, isSaid: true);
        Assert.AreEqual(0, gone, "It went for a moment.");
    }

    [DataTestMethod]
    [DataRow("firmware", false)]
    [DataRow("firmware", true)]
    [DataRow("silent", false)]
    [DataRow("silent", true)]
    [DataRow("custom", false)]
    [DataRow("custom", true)]
    public async Task TheFansNeedTimeInEveryMode(string mode, bool isOldService)
    {
        foreach (bool isInForce in new[] { false, true })
        {
            using Bench bench = await FixedOpenAsync(mode, 3500, 3500, isInForce, isOldService);
            foreach (CompactControlViewModel window in WindowsOf(bench))
            {
                Assert.AreEqual(FansNeedTime, window.ApplyNote, $"In force: {isInForce}");
            }
        }
    }

    [TestMethod]
    public async Task AReasonStandsInItsPlace()
    {
        using Bench dynamic = await Bench.InAsync("dynamic");
        dynamic.Panel.SelectFixedCommand.Execute(null);
        foreach (CompactControlViewModel window in WindowsOf(dynamic))
        {
            Assert.IsTrue(window.IsFixedOpen);
            Assert.AreEqual("Stop Dynamic before changing the fans.", window.ApplyNote);
        }

        using Bench missing = await Bench.InAsync("firmware");
        missing.Client.Doctor = RuntimeUiSampleData.DoctorWithoutPawnIo;
        Assert.IsTrue(await missing.Shell.Connection.RefreshDiagnosticsNowAsync(CancellationToken.None));
        missing.Panel.SelectFixedCommand.Execute(null);
        foreach (CompactControlViewModel window in WindowsOf(missing))
        {
            Assert.IsTrue(window.IsFixedOpen);
            Assert.IsTrue(window.HasWhyNotFixed);
            Assert.IsNull(window.ApplyNote);
        }
    }

    [TestMethod]
    public async Task TheNumbersFollowTheCountry()
    {
        using Bench bench = await FixedOpenAsync("custom", 3500, 3500, isInForce: false);
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            foreach (CompactControlViewModel window in WindowsOf(bench))
            {
                Assert.AreEqual(
                    "The fans need time: from 2.000 to 5.000 RPM can take more than a minute.",
                    window.ApplyNote);
                Assert.AreEqual(
                    "In Custom, Fixed may stay near 3.800 RPM. Firmware can be quieter.",
                    window.CustomNote);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static CompactControlViewModel[] WindowsOf(Bench bench) => [bench.Panel, bench.Full];

    /// <summary>Fixed is open in this mode, with these speeds chosen or already on.</summary>
    private static async Task<Bench> FixedOpenAsync(
        string mode,
        int fan1,
        int fan2,
        bool isInForce,
        bool isOldService = false)
    {
        Bench bench = await Bench.InAsync(mode);
        if (isOldService)
        {
            bench.Client.IsOldService = true;
            await bench.PollFor(1);
        }

        bench.Panel.SelectFixedCommand.Execute(null);
        bench.Shell.FansThermal.LinkFans = fan1 == fan2;
        bench.Shell.FansThermal.Fan1Target = fan1;
        bench.Shell.FansThermal.Fan2Target = fan2;
        if (isInForce)
        {
            await RunAsync(bench.Panel.ApplyFixedCommand);
        }

        await bench.PollFor(1);
        Assert.AreEqual(isInForce, bench.Shell.Connection.IsFixedInForce);
        return bench;
    }

    private static void AssertInCustom(Bench bench, bool hasPlace, bool isSaid)
    {
        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            Assert.IsTrue(window.IsFixedOpen);
            Assert.AreEqual(hasPlace, window.HasPlaceForCustomNote);
            Assert.AreEqual(isSaid, window.HasCustomNote);
            Assert.AreEqual(isSaid ? FasterInCustom : null, window.CustomNote);
        }
    }
}
