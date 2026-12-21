using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// A keyboard shortcut or other software can change the performance mode while Dynamic runs, and
/// Dynamic goes on. The app must then name the mode in force, not the last one it set or read.
/// </summary>
[TestClass]
public sealed class OutsidePerformanceChangeTests
{
    private const string Reason =
        "CPU Package temperature reached 100.0 C, at or above the 100 C immediate limit.";

    [TestMethod]
    public async Task TheModeInForceIsShownWhenItChangesDuringDynamic()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        Assert.IsTrue(compact.IsBalancedSelected);

        ChangeOutside(client, "Silent", "Medium");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Silent", shell.Dashboard.PerformanceMode);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsFalse(compact.IsBalancedSelected);
        Assert.IsFalse(shell.Performance.HasPendingChanges);
    }

    [TestMethod]
    public async Task NewCustomLevelsAreShownWhenOnlyTheyChange()
    {
        FakeRuntimeUiClient client = Running();
        client.PerformanceState = State(client, "Custom", "Low");
        using ShellViewModel shell = await OpenAsync(client);

        ChangeOutside(client, "Custom", "Medium");
        await PollTwiceAsync(shell);

        StringAssert.Contains(shell.Performance.CurrentSummary, "CPU Medium");
        Assert.AreEqual("Medium", shell.Performance.SelectedCpuLevel);
    }

    [TestMethod]
    public async Task AChoiceNotYetAppliedIsKept()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        Assert.IsTrue(shell.Performance.TrySelectMode("Custom"));

        ChangeOutside(client, "Silent", "Medium");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Custom", shell.Performance.SelectedMode);
    }

    [TestMethod]
    public async Task TheModeIsReadAgainWhenASessionIsStoppedElsewhere()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);

        client.PerformanceState = State(client, "Silent", "Medium");
        client.Status = RuntimeUiSampleData.Status(state: "Stopped");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
    }

    /// <summary>
    /// The runtime refuses every read after an emergency, so its own sentence is the only thing
    /// that still names the mode.
    /// </summary>
    [TestMethod]
    public async Task AfterAnEmergencyTheModeIsTheOneTheRuntimeSaysItLeft()
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        client.Status = RuntimeUiSampleData.Status(
            state: "EmergencyHandoff",
            emergencyStatus: $"Emergency handoff to Silent + Auto completed: {Reason}");
        await PollTwiceAsync(shell);

        Assert.AreEqual("Silent", shell.Performance.CurrentSummary);
        Assert.AreEqual("Silent", shell.Dashboard.PerformanceMode);
        Assert.AreEqual(Display.Unavailable, shell.Dashboard.CpuPerformanceLevel);
        Assert.IsTrue(compact.IsSilentSelected);
        Assert.IsFalse(compact.IsBalancedSelected);
        Assert.AreEqual("CPU reached 100 °C.", compact.EmergencyDetail);
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff", "Emergency handoff to Balanced + Auto completed: ")]
    [DataRow("Faulted", "Emergency handoff to firmware Auto failed: ")]
    public async Task AnEmergencyThatNamesNoOtherModeKeepsWhatWasRead(string state, string prefix)
    {
        FakeRuntimeUiClient client = Running();
        using ShellViewModel shell = await OpenAsync(client);
        string cpuLevel = shell.Dashboard.CpuPerformanceLevel;

        client.Status = RuntimeUiSampleData.Status(
            state: state,
            emergencyStatus: prefix + Reason);
        await PollTwiceAsync(shell);

        Assert.AreEqual("Balanced", shell.Performance.CurrentSummary);
        Assert.AreEqual(cpuLevel, shell.Dashboard.CpuPerformanceLevel);
    }

    private static FakeRuntimeUiClient Running() => new()
    {
        Status = RuntimeUiSampleData.Status(
            state: "Running",
            sessionId: Guid.NewGuid(),
            currentProfile: "Thermal/default",
            effectiveFanTargetRpm: 3400)
    };

    private static PerformanceStateDto State(FakeRuntimeUiClient client, string mode, string cpu) =>
        client.PerformanceState with
        {
            Mode = new RuntimeModeDto(mode, "Manual", mode, "Manual"),
            CpuLevel = cpu
        };

    private static void ChangeOutside(FakeRuntimeUiClient client, string mode, string cpu)
    {
        client.PerformanceState = State(client, mode, cpu);
        client.Append("RecoveryResult", $"Performance state changed. The session continues in {mode}.");
    }

    private static async Task<ShellViewModel> OpenAsync(FakeRuntimeUiClient client)
    {
        var shell = new ShellViewModel(
            new RuntimeConnection(client, new ImmediateUiDispatcher()),
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
        await PollTwiceAsync(shell);
        return shell;
    }

    // Events are read on every second poll.
    private static async Task PollTwiceAsync(ShellViewModel shell)
    {
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
    }
}
