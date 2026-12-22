using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The small panel that holds still: one part open at a time, one short message, one slider for
/// both fans unless they have different speeds, and nothing sent that nobody asked for.
/// </summary>
[TestClass]
public sealed class SmallPanelTests
{
    /// <summary>Longer than anything the panel has room for.</summary>
    private static readonly string LongReason =
        string.Join(' ', Enumerable.Repeat("The firmware did not confirm the change.", 8));

    [TestMethod]
    public async Task OnlyOnePartIsOpenAndItIsTheOneAskedForLast()
    {
        using ShellViewModel shell = await OpenAsync(new FakeRuntimeUiClient());
        using var panel = new CompactControlViewModel(shell);
        Assert.AreEqual(PanelPart.None, panel.OpenPart);

        panel.SelectFixedCommand.Execute(null);
        Assert.AreEqual(PanelPart.Fixed, panel.OpenPart);
        panel.SelectCustomCommand.Execute(null);
        Assert.AreEqual(PanelPart.Levels, panel.OpenPart);
        Assert.IsTrue(panel.Fans.HasFixedNotice, "The warning does not fold away with the speed.");
        panel.SelectDynamicCommand.Execute(null);
        Assert.AreEqual(PanelPart.Dynamic, panel.OpenPart);

        // Back and forth without choosing anything anew.
        panel.ShowLevelsCommand.Execute(null);
        Assert.AreEqual(PanelPart.Levels, panel.OpenPart);
        panel.ShowCoolingCommand.Execute(null);
        Assert.AreEqual(PanelPart.Dynamic, panel.OpenPart);
        Assert.AreEqual(ChoiceMark.Chosen, panel.CustomMark);
        Assert.AreEqual(ChoiceMark.Chosen, panel.DynamicMark);
    }

    [TestMethod]
    public async Task ThePartAskedForLastIsOpenInBothWindows()
    {
        using ShellViewModel shell = await OpenAsync(new FakeRuntimeUiClient());
        using var small = new CompactControlViewModel(shell);
        small.SelectCustomCommand.Execute(null);
        small.SelectDynamicCommand.Execute(null);

        // The full window opens only now.
        using var full = new CompactControlViewModel(shell, isInFullWindow: true);
        Assert.AreEqual(PanelPart.Dynamic, full.OpenPart);
        full.ShowLevelsCommand.Execute(null);
        Assert.AreEqual(PanelPart.Levels, small.OpenPart);
    }

    [TestMethod]
    public async Task ARefusedFixedLeavesTheLevelsOpen()
    {
        FakeRuntimeUiClient client = InCustom();
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        shell.Performance.SelectedCpuLevel = "High";
        panel.SelectFixedCommand.Execute(null);
        Assert.AreEqual(PanelPart.Fixed, panel.OpenPart);

        client.RejectCommandsWith = LongReason;
        await RunAsync(panel.ApplyFixedCommand);
        Assert.AreEqual(PanelPart.Levels, panel.OpenPart);
        Assert.AreEqual("High", shell.Performance.SelectedCpuLevel, "The change still waits.");
        Assert.AreEqual(
            "Fixed was not applied. The laptop controls the fans.",
            panel.OperationBrief);
    }

    [TestMethod]
    public async Task ARefusalIsShortAndItsReasonStaysOnThePage()
    {
        FakeRuntimeUiClient client = new() { RejectCommandsWith = LongReason };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        Assert.IsNull(panel.OperationBrief);

        panel.SelectCustomCommand.Execute(null);
        await RunAsync(panel.ApplyCustomCommand);
        Assert.AreEqual("Custom was not applied. Still on Balanced.", panel.OperationBrief);
        Assert.IsTrue(panel.OperationIsError);
        StringAssert.EndsWith(shell.Performance.StatusMessage!, LongReason);
        StringAssert.EndsWith(panel.ResultAnnouncement!, LongReason);

        client.RejectCommandsWith = null;
        panel.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !panel.ApplyCustomCommand.IsRunning);
        Assert.AreEqual("Silent was applied.", panel.OperationBrief);
        Assert.IsFalse(panel.OperationIsError);
    }

    [TestMethod]
    public async Task TheShortMessageNamesNobodyOnceThatIsNotKnown()
    {
        FakeRuntimeUiClient client = new() { RejectCommandsWith = LongReason };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        panel.SelectFixedCommand.Execute(null);
        await RunAsync(panel.ApplyFixedCommand);
        Assert.AreEqual("Fixed was not applied. The laptop controls the fans.", panel.OperationBrief);

        client.Status = client.Status with { State = "Starting" };
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual("Fixed was not applied.", panel.OperationBrief);
    }

    [TestMethod]
    public async Task ALongReasonWhyDynamicCannotStartIsShortInThePanel()
    {
        var client = new FakeRuntimeUiClient();
        client.Doctor = client.Doctor with { ThermalOwnershipReady = false, Reasons = [LongReason] };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        panel.SelectDynamicCommand.Execute(null);

        Assert.AreEqual(LongReason, panel.DynamicBlockedReason);
        Assert.AreEqual(
            "Dynamic can't start here. Diagnostics has the reason.",
            panel.ApplyNote);
    }

    [TestMethod]
    public async Task UndoTakesBackACustomThatIsNotAppliedAndNothingElse()
    {
        FakeRuntimeUiClient client = new() { RejectCommandsWith = LongReason };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        Assert.IsFalse(panel.UndoCommand.CanExecute(null));

        panel.SelectFixedCommand.Execute(null);
        await RunAsync(panel.ApplyFixedCommand);
        panel.SelectCustomCommand.Execute(null);
        Assert.IsTrue(panel.UndoCommand.CanExecute(null));
        panel.UndoCommand.Execute(null);

        Assert.IsTrue(panel.IsBalancedSelected);
        Assert.AreEqual(ChoiceMark.NotInUse, panel.CustomMark);
        Assert.AreEqual(PanelPart.None, panel.OpenPart);
        Assert.IsFalse(panel.UndoCommand.CanExecute(null));
        Assert.IsTrue(panel.OperationIsError, "An error about the fans is still news.");
        Assert.AreEqual(0, client.PerformanceRequests.Count);
    }

    [TestMethod]
    public async Task UndoBringsBackTheLevelsInUse()
    {
        FakeRuntimeUiClient client = InCustom();
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        Assert.IsFalse(panel.UndoCommand.CanExecute(null));
        shell.Performance.SelectedGpuLevel = "High";
        panel.UndoCommand.Execute(null);

        Assert.AreEqual("Low", shell.Performance.SelectedGpuLevel);
        Assert.AreEqual(PanelPart.Levels, panel.OpenPart);
        Assert.AreEqual(0, client.PerformanceRequests.Count);
    }

    [TestMethod]
    public async Task OneSliderForTheSameSpeedAndOneForEachFanForTwo()
    {
        using (ShellViewModel same = await OpenAsync(InFixed(3500, 3500)))
        {
            using var one = new CompactControlViewModel(same);
            Assert.AreEqual(PanelPart.Fixed, one.OpenPart);
            Assert.IsFalse(one.ShowsTwoFans);
        }

        FakeRuntimeUiClient client = InFixed(3500, 4200);
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        Assert.IsTrue(panel.ShowsTwoFans);
        Assert.AreEqual(3500, panel.Fan1Target);
        Assert.AreEqual(4200, panel.Fan2Target);

        panel.Fan1Target = 3700;
        Assert.AreEqual(3700, panel.Fan1Target);
        Assert.AreEqual(4200, panel.Fan2Target, "Each slider moves its own fan.");
        Assert.AreEqual(0, client.FanRequests.Count);

        await RunAsync(panel.ApplyFixedCommand);
        Assert.AreEqual(new ApplyFanProfileRequest("Fixed", 3700, 4200), client.FanRequests.Single());
    }

    /// <summary>A slider that vanishes under the mouse would leave the other fan where it was.</summary>
    [TestMethod]
    public async Task TheTwoSlidersStayUntilTheSameSpeedIsApplied()
    {
        using ShellViewModel shell = await OpenAsync(InFixed(3500, 4200));
        using var panel = new CompactControlViewModel(shell);
        panel.Fan1Target = 4200;
        Assert.IsTrue(panel.ShowsTwoFans);
        panel.Fan1Target = 4300;
        Assert.AreEqual(4200, panel.Fan2Target);
        panel.Fan1Target = 4200;

        await RunAsync(panel.ApplyFixedCommand);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsFalse(panel.ShowsTwoFans);
        panel.FanTarget = 3000;
        Assert.AreEqual(3000, shell.FansThermal.Fan2Target);
    }

    [TestMethod]
    public async Task OpeningThePanelSendsNothingAndChangesNoSpeed()
    {
        FakeRuntimeUiClient client = InFixed(3500, 4200);
        using ShellViewModel shell = await OpenAsync(client);
        using (var first = new CompactControlViewModel(shell))
        {
            Assert.IsTrue(first.ShowsTwoFans);

            // What a slider does when it is given the speed that it already has.
            first.FanTarget = first.FanTarget;
            first.Fan1Target = first.Fan1Target;
            first.Fan2Target = first.Fan2Target;
        }

        using var again = new CompactControlViewModel(shell);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual((3500, 4200), (shell.FansThermal.Fan1Target, shell.FansThermal.Fan2Target));
        Assert.IsTrue(again.ShowsTwoFans);
        Assert.AreEqual(0, client.FanRequests.Count);
        Assert.AreEqual(0, client.PerformanceRequests.Count);
        Assert.AreEqual(0, client.StartThermalRequests.Count);
    }

    /// <summary>The service reports a Fixed, but one fan was read in Auto.</summary>
    [DataTestMethod]
    [DataRow("Manual", "Fixed is on. Return to Firmware first, then start Dynamic.")]
    [DataRow("Auto", "A Fixed speed may still be on. Return to Firmware first, then start Dynamic.")]
    public async Task FixedIsCalledOnOnlyWhenTheServiceConfirmsIt(string fan2, string expected)
    {
        FakeRuntimeUiClient client = InFixed(3500, 3500);
        SetFans(client, "Manual", fan2, 3500, 3500);
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        Assert.AreEqual(expected, panel.DynamicBlockedReason);
        Assert.AreEqual(expected, shell.FansThermal.StartBlockedReason);
    }

    [TestMethod]
    public async Task TheLastPageHoldsTheSettings()
    {
        using ShellViewModel shell = await OpenAsync(new FakeRuntimeUiClient());
        Assert.AreEqual("Settings", shell.Pages[^1].Key);
        shell.SelectedPage = shell.Pages[^1];
        Assert.AreEqual("Settings", shell.CaptureSettings(1100, 720, false).SelectedPage);
        CollectionAssert.AreEqual(Enum.GetValues<UiLaunchMode>(), shell.Settings.LaunchModes.ToArray());
        CollectionAssert.AreEqual(
            Enum.GetValues<CompactCloseBehavior>(),
            shell.Settings.CloseBehaviors.ToArray());
    }

    private static async Task RunAsync(AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        command.Execute(null);
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    private static FakeRuntimeUiClient InCustom()
    {
        var client = new FakeRuntimeUiClient();
        client.PerformanceState = client.PerformanceState with
        {
            Mode = new RuntimeModeDto("Custom", "Auto", "Custom", "Auto")
        };
        return client;
    }

    private static FakeRuntimeUiClient InFixed(int fan1, int fan2)
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                currentProfile: "Fan/Fixed",
                effectiveFanTargetRpm: Math.Max(fan1, fan2))
        };
        SetFans(client, "Manual", "Manual", fan1, fan2);
        return client;
    }

    private static void SetFans(
        FakeRuntimeUiClient client,
        string zone1,
        string zone2,
        int fan1,
        int fan2)
    {
        var mode = new RuntimeModeDto("Balanced", zone1, "Balanced", zone2);
        client.FanState = new FanStateDto(mode, fan1, fan2);
        client.PerformanceState = client.PerformanceState with
        {
            Mode = mode,
            Fan1Rpm = fan1,
            Fan2Rpm = fan2
        };
    }

    private static async Task<ShellViewModel> OpenAsync(FakeRuntimeUiClient client)
    {
        var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        connection.SetWindowOnScreen(true);
        await connection.PollOnceAsync(CancellationToken.None);
        return new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
    }
}
