using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// What the interface says, and what it lets someone press, when cooling is not simply working.
/// Each of these used to tell the person something the runtime would contradict.
/// </summary>
[TestClass]
public sealed class CoolingMessageTests
{
    private const string Heat =
        "Emergency handoff to Balanced + Auto completed: CPU Package temperature held at or above " +
        "95 C for 10 consecutive samples (latest 100.0 C).";

    private const string RestartAdvice = "Choose Restart, not Shut down.";

    [TestMethod]
    public async Task AfterAnEmergencyNothingSuggestsStartingDynamicAgain()
    {
        using ShellViewModel shell = await OpenAsync(Emergency("EmergencyHandoff", Heat));
        using var compact = new CompactControlViewModel(shell);
        string text = shell.FirstLine.Message.FullText;
        Assert.IsFalse(text.Contains("start", StringComparison.Ordinal) &&
            !text.Contains("restart", StringComparison.Ordinal), text);
        StringAssert.Contains(text, "until you restart Windows");
        StringAssert.Contains(text, RestartAdvice);

        Assert.IsFalse(compact.StartDynamicCommand.CanExecute(null));
        StringAssert.Contains(shell.FansThermal.StartBlockedReason!, RestartAdvice);
        StringAssert.Contains(shell.Performance.ApplyBlockedReason!, RestartAdvice);
        StringAssert.Contains(shell.Row("Runtime state").Detail!, "Restart Windows");
    }

    [DataTestMethod]
    [DataRow(
        "Emergency handoff to Balanced + Auto completed: CPU Package temperature held at or above 95 C for 10 consecutive samples (latest 100.0 C).",
        "Too hot.",
        "CPU stayed at 95 °C or more.")]
    [DataRow(
        "Emergency handoff to Balanced + Auto completed: GPU core temperature reached 78.5 C, within 2 C of the 80 C hardware shutdown limit.",
        "Too hot.",
        "GPU reached 78.5 °C.")]
    [DataRow(
        "Emergency firmware handoff required: CPU Package temperature held at or above 97 C for 4 consecutive samples (latest 98.0 C).",
        "Too hot.",
        "CPU stayed at 97 °C or more.")]
    [DataRow(
        "Emergency firmware handoff required: GPU core temperature held at or above the 77 C hardware slowdown limit for 4 consecutive samples (latest 78.0 C).",
        "Too hot.",
        "GPU stayed at 77 °C or more.")]
    [DataRow(
        "Emergency firmware handoff required: CPU Package temperature is stale (age 3.2 s, limit 3.0 s).",
        "Temperature readings stopped.",
        "CPU temperature was missing or out of date.")]
    [DataRow(
        "Emergency firmware handoff required: GPU core temperature is unavailable: no sample.",
        "Temperature readings stopped.",
        "GPU temperature was missing or out of date.")]
    [DataRow(
        "Emergency handoff to Silent + Auto completed: Razer watchdog read failed: timeout.",
        "Fan control stopped for safety.",
        "Diagnostics has the reason.")]
    public async Task TheEmergencyMessageSaysWhatHappenedAndNeverGuessesHeat(
        string reason,
        string cause,
        string detail)
    {
        using ShellViewModel shell = await OpenAsync(Emergency("EmergencyHandoff", reason));

        Assert.AreEqual($"{cause} The laptop now controls the fans.", shell.FirstLine.Title);
        Assert.AreEqual(detail, shell.FirstLine.Detail);
        Assert.AreEqual(StatusTone.Warning, shell.FirstLine.Tone);
    }

    [TestMethod]
    public async Task AnUnconfirmedHandoffNeverSaysWhoControlsTheFans()
    {
        using ShellViewModel shell = await OpenAsync(Emergency("Faulted", Heat));

        Assert.AreEqual(
            "BladeControl can't confirm who controls the fans.",
            shell.FirstLine.Title);
        StringAssert.Contains(shell.FirstLine.Action!, RestartAdvice);
        Assert.AreEqual(StatusTone.Danger, shell.FirstLine.Tone);
        Assert.IsFalse(shell.FirstLine.Message.FullText.Contains(
            "laptop now controls", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DynamicCannotBeStartedWhileFixedIsInForce()
    {
        using ShellViewModel shell = await OpenAsync(Fixed(3500, 3500));
        using var compact = new CompactControlViewModel(shell);

        Assert.IsFalse(shell.Connection.CanStartThermalControl);
        Assert.IsFalse(compact.StartDynamicCommand.CanExecute(null));
        StringAssert.Contains(compact.DynamicBlockedReason!, "Return to Firmware");

        // The way out has to stay open.
        Assert.IsTrue(compact.SelectFirmwareCommand.CanExecute(null));
        compact.SelectFirmwareCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.FansThermal.ApplyFirmwareAutoCommand.IsRunning);
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        Assert.IsTrue(shell.Connection.CanStartThermalControl);
        Assert.IsNull(shell.FansThermal.StartBlockedReason);
    }

    [TestMethod]
    public async Task FixedSlidersStartFromTheSpeedInForce()
    {
        using ShellViewModel shell = await OpenAsync(Fixed(3500, 3500));
        using var compact = new CompactControlViewModel(shell);

        Assert.AreEqual(3500, shell.FansThermal.Fan1Target);
        Assert.AreEqual(3500, shell.FansThermal.Fan2Target);
        Assert.AreEqual(3500, compact.FanTarget);
        Assert.IsTrue(shell.FansThermal.LinkFans);
    }

    [TestMethod]
    public async Task FixedSlidersKeepTwoDifferentSpeedsApart()
    {
        using ShellViewModel shell = await OpenAsync(Fixed(3500, 4200));

        Assert.AreEqual(3500, shell.FansThermal.Fan1Target);
        Assert.AreEqual(4200, shell.FansThermal.Fan2Target);
        Assert.IsFalse(shell.FansThermal.LinkFans);
    }

    [TestMethod]
    public async Task AnUnappliedSliderSurvivesPollingButNotReopeningFixed()
    {
        using ShellViewModel shell = await OpenAsync(Fixed(3500, 3500));
        FansThermalViewModel fans = shell.FansThermal;

        fans.Fan1Target = 4100;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(4100, fans.Fan1Target, "A poll must not fight someone moving the slider.");

        fans.Mode = CoolingMode.DynamicCurve;
        fans.Mode = CoolingMode.Fixed;
        Assert.AreEqual(3500, fans.Fan1Target);
    }

    [TestMethod]
    public async Task AFailedPerformanceChangeSaysWhatTheLaptopIsStillOn()
    {
        var client = new FakeRuntimeUiClient { RejectCommandsWith = "Firmware refused." };
        using ShellViewModel shell = await OpenAsync(client);

        shell.Performance.TrySelectMode("Silent");
        shell.Performance.ApplyCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.Performance.ApplyCommand.IsRunning);

        Assert.AreEqual(
            "Silent was not applied. The laptop is still on Balanced. Firmware refused.",
            shell.Performance.StatusMessage);
        Assert.IsTrue(shell.Performance.StatusIsError);

        string first = shell.Performance.StatusMessage!;
        using var compact = new CompactControlViewModel(shell);
        compact.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.Performance.ApplyCommand.IsRunning);
        Assert.AreEqual(2, client.PerformanceRequests.Count);
        Assert.AreEqual(first, compact.OperationMessage);
    }

    [TestMethod]
    public async Task AFailedFanChangeLeavesTheTickWhereTheServiceSays()
    {
        FakeRuntimeUiClient client = Fixed(3500, 3500);
        client.RejectCommandsWith = "Firmware refused.";
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        compact.SelectFirmwareCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.FansThermal.ApplyFirmwareAutoCommand.IsRunning);

        Assert.IsTrue(compact.IsFixedSelected);
        Assert.AreEqual(
            $"Firmware was not applied. The fans are on Fixed {Display.Rpm(3500)}. " +
                "Firmware refused.",
            compact.OperationMessage);
    }

    /// <summary>
    /// A Fixed that failed halfway is remembered without a speed. One fan back in Auto is not
    /// the laptop controlling the fans.
    /// </summary>
    [TestMethod]
    public async Task AFixedThatFailedWithOneFanInAutoDoesNotNameTheLaptop()
    {
        FakeRuntimeUiClient client = Cooling("Fan/Fixed", "Auto", "Manual");
        client.RejectCommandsWith = "Firmware refused.";
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);

        compact.SelectFirmwareCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.FansThermal.ApplyFirmwareAutoCommand.IsRunning);

        Assert.AreEqual(1, client.FanRequests.Count);
        Assert.AreEqual(
            "Firmware was not applied. Firmware refused.",
            compact.OperationMessage);
    }

    [DataTestMethod]
    [DataRow(null, "Auto", "Auto", true, DisplayName = "both fans in Auto")]
    [DataRow(null, "Auto", "Manual", false, DisplayName = "only fan 1 in Auto")]
    [DataRow(null, "Manual", "Auto", false, DisplayName = "only fan 2 in Auto")]
    [DataRow("Fan/Fixed", "Auto", "Manual", false, DisplayName = "failed Fixed, fan 1 in Auto")]
    [DataRow("Fan/Fixed", "Auto", "Auto", false, DisplayName = "failed Fixed, both in Auto")]
    public async Task TheLaptopIsNamedOnlyWithBothFansInAutoAndNoFixed(
        string? profile,
        string zone1,
        string zone2,
        bool named)
    {
        using ShellViewModel shell = await OpenAsync(Cooling(profile, zone1, zone2));
        Assert.IsNotNull(shell.Connection.Fan);

        Assert.AreEqual(
            named ? "The laptop controls the fans." : null,
            CurrentStateMessage.Cooling(shell.Connection));
    }

    [TestMethod]
    public async Task WithAnOlderServiceFixedSaysItIgnoresHeatWhereverItIsChosenOrInForce()
    {
        const string protection = "Its own slowdown and shutdown protection still works.";

        using (ShellViewModel firmware = await OpenAsync(new FakeRuntimeUiClient { IsOldService = true }))
        {
            Assert.IsFalse(firmware.FansThermal.HasFixedNotice);
            Assert.IsNull(FixedPartOf(firmware));

            // Chosen but not applied: the warning has to come before the command, and must not
            // read as though Fixed were already on.
            firmware.FansThermal.Mode = CoolingMode.Fixed;
            Assert.IsTrue(firmware.FansThermal.HasFixedNotice);
            Assert.AreEqual(
                "Fixed does not watch temperature.",
                firmware.FansThermal.FixedNoticeTitle);
            StringAssert.Contains(firmware.FansThermal.FixedNoticeDetail, protection);
            Assert.IsNull(FixedPartOf(firmware));
        }

        FakeRuntimeUiClient older = Fixed(3500, 3500);
        older.IsOldService = true;
        using ShellViewModel shell = await OpenAsync(older);
        shell.FansThermal.Mode = CoolingMode.DynamicCurve;
        Assert.IsFalse(shell.FansThermal.HasFixedNotice, "In force, the first line says it.");
        Assert.AreEqual(
            $"Fixed {Display.Rpm(3500)}. Not watching temperature.",
            shell.FirstLine.Title,
            "Looking elsewhere does not turn it off.");
        Assert.AreEqual(StatusTone.Warning, shell.FirstLine.Tone);
        StringAssert.Contains(FixedPartOf(shell)!, protection);
    }

    /// <summary>What the first line says about Fixed ignoring heat, or null.</summary>
    private static string? FixedPartOf(ShellViewModel shell) =>
        shell.FirstLine.Message.FullText is { } words &&
        words.Contains("Fixed", StringComparison.Ordinal)
            ? words
            : null;

    [TestMethod]
    public async Task ATickedFirmwareDoesNotClaimTheFansWhenTheServiceSaysOtherwise()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        StringAssert.StartsWith(compact.FirmwareDetail!, "Firmware owns cooling");

        // Started from the command line while this panel was open.
        client.Status = client.Status with
        {
            State = "Running",
            CurrentProfile = "Thermal/default",
            CurrentEffectiveFanTargetRpm = 3400
        };
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual("Dynamic is running.", compact.FirmwareDetail);

        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsFalse(compact.HasFirmwareDetail);
    }

    /// <summary>
    /// Other software can take one fan while the service is stopped. Firmware loses its tick then.
    /// </summary>
    [DataTestMethod]
    [DataRow("Manual", "Auto")]
    [DataRow("Auto", "Manual")]
    public async Task ATickedFirmwareDoesNotClaimAFanThatWasReadAsManual(string zone1, string zone2)
    {
        FakeRuntimeUiClient client = Cooling(null, "Auto", "Auto");
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        StringAssert.StartsWith(compact.FirmwareDetail!, "Firmware owns cooling");

        SetFans(client, zone1, zone2, 3000, 3000);
        await shell.Connection.RefreshProfilesNowAsync(CancellationToken.None);

        Assert.AreEqual(ChoiceMark.NotInUse, compact.FirmwareMark);
        Assert.IsNull(compact.FirmwareDetail);
        Assert.IsFalse(compact.HasFirmwareDetail);
    }

    [TestMethod]
    public async Task WithoutAConnectionItSaysItCannotTellWhoControlsTheFans()
    {
        FakeRuntimeUiClient client = Fixed(3500, 3500);
        using ShellViewModel shell = await OpenAsync(client);
        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        const string expected =
            "Not connected to the BladeControl service. It can't tell you who controls the fans.";
        Assert.AreEqual(expected, shell.Performance.ApplyBlockedReason);
        Assert.AreEqual(expected, shell.FansThermal.StartBlockedReason);
        Assert.AreEqual("Not connected to the BladeControl service.", shell.FirstLine.Title);
        StringAssert.Contains(shell.FirstLine.Detail!, "can't tell you who controls the fans");
    }

    private static async Task<ShellViewModel> OpenAsync(FakeRuntimeUiClient client)
    {
        var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);
        return new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
    }

    private static FakeRuntimeUiClient Emergency(string state, string reason) => new()
    {
        Status = RuntimeUiSampleData.Status(
            state: state,
            emergencyStatus: reason,
            lastFailureReason: state == "Faulted" ? reason : null)
    };

    /// <summary>A stopped runtime with no speed to name, and the fans as they were read.</summary>
    private static FakeRuntimeUiClient Cooling(string? profile, string zone1, string zone2)
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(currentProfile: profile)
        };
        SetFans(client, zone1, zone2, 3000, 3000);
        return client;
    }

    private static FakeRuntimeUiClient Fixed(int fan1, int fan2)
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

    /// <summary>One laptop: both of its answers say the same about the fans.</summary>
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
}
