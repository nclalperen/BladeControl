using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// While Dynamic cannot start, the app says in one sentence what is missing and in a second one what
/// to do. The service's own reasons are for Diagnostics.
/// </summary>
[TestClass]
public sealed class MissingForDynamicTests
{
    private const string Checking = "Checking whether Dynamic can start.";

    private const string NoFanControl =
        "BladeControl can't reach the laptop's fan control. " +
        "Restart Windows. If this stays, this laptop may not be supported.";

    private const string NoPawnIo =
        "Dynamic needs the driver PawnIO to read the processor's temperature. It is not installed. " +
        "Install PawnIO from its maker, then restart Windows.";

    private const string UntrustedPawnIo =
        "Windows does not confirm that the installed PawnIO driver is genuine. " +
        "Install PawnIO again from its maker. Diagnostics has the details.";

    private const string TooWarm =
        "It is too warm to start Dynamic now: CPU 92 °C. " +
        "Firmware is on. Start Dynamic once the laptop is cooler.";

    private const string NoCpuTemperature =
        "BladeControl can't read the processor's temperature right now. " +
        "Wait a moment. If this stays, restart Windows.";

    private const string NoGpuTemperature =
        "BladeControl can't read the graphics card's temperature right now. " +
        "Wait a moment. If this stays, restart Windows.";

    private const string NoLimits =
        "BladeControl does not know this graphics card's heat limits, so it can't protect it. " +
        "Firmware is on. It works without them.";

    private const string SomethingElse = "Dynamic can't start right now. Diagnostics has the reason.";

    private const string CpuTooHot = "CPU Package temperature reached 92.0 C.";
    private const string GpuTooHot = "GPU core temperature reached 88.4 C.";

    /// <summary>What can be wrong, in the order in which it is said.</summary>
    private static readonly (Func<RuntimeDoctorReportDto, RuntimeDoctorReportDto> Break, string Says)[] Rows =
    [
        (report => report with { RazerHidAvailable = false }, NoFanControl),
        (report => report with
        {
            PawnIoProvenance = report.PawnIoProvenance! with
            {
                Installed = false,
                IsSafeForThermalOwnership = false
            },
            CpuProviderProvenanceSafe = false
        }, NoPawnIo),
        (report => report with
        {
            PawnIoProvenance = report.PawnIoProvenance! with { IsSafeForThermalOwnership = false },
            CpuProviderProvenanceSafe = false
        }, UntrustedPawnIo),
        (report => report with
        {
            CpuPackageTemperatureHealthy = false,
            Reasons = [CpuTooHot, .. report.Reasons ?? []]
        }, TooWarm),
        (report => report with { CpuPackageTemperatureHealthy = false }, NoCpuTemperature),
        (report => report with { GpuTemperatureHealthy = false }, NoGpuTemperature),
        (report => report with { GpuThermalLimitsKnown = false }, NoLimits),
        (report => report, SomethingElse)
    ];

    public static IEnumerable<object[]> RowNumbers => Enumerable.Range(0, Rows.Length)
        .Select(row => new object[] { row });

    [DataTestMethod]
    [DynamicData(nameof(RowNumbers))]
    public async Task EachCauseHasItsSentenceAndWhatToDo(int row)
    {
        using ShellViewModel shell = await OpenAsync(Rows[row].Break(NotReady("Runtime Core says no.")));
        AssertSays(shell, Rows[row].Says);
    }

    [DataTestMethod]
    [DynamicData(nameof(RowNumbers))]
    public async Task OfSeveralCausesTheFirstIsSaid(int row)
    {
        // This one and everything below it.
        RuntimeDoctorReportDto report = NotReady("Runtime Core says no.");
        for (int below = Rows.Length - 1; below >= row; below--)
        {
            report = Rows[below].Break(report);
        }

        using ShellViewModel shell = await OpenAsync(report);
        AssertSays(shell, Rows[row].Says);
    }

    [TestMethod]
    public async Task AGraphicsCardThatIsNotChosenHasNoTemperatureEither()
    {
        using ShellViewModel shell = await OpenAsync(
            NotReady("NVML GPU selection is unavailable or ambiguous.") with
            {
                GpuSelectionDeterministic = false
            });
        AssertSays(shell, NoGpuTemperature);
    }

    [DataTestMethod]
    [DataRow(CpuTooHot, null, "CPU 92 °C")]
    [DataRow(null, GpuTooHot, "GPU 88.4 °C")]
    [DataRow(CpuTooHot, GpuTooHot, "CPU 92 °C, GPU 88.4 °C")]
    public async Task EveryChipThatIsTooHotIsNamed(string? cpu, string? gpu, string chips)
    {
        using ShellViewModel shell = await OpenAsync(
            NotReady([.. new[] { cpu, gpu }.OfType<string>()]) with
            {
                CpuPackageTemperatureHealthy = cpu is null,
                GpuTemperatureHealthy = gpu is null
            });
        AssertSays(
            shell,
            $"It is too warm to start Dynamic now: {InLocalNumbers(chips)}. " +
                "Firmware is on. Start Dynamic once the laptop is cooler.");
    }

    /// <summary>A service that writes its numbers with a comma is understood too.</summary>
    [TestMethod]
    public async Task ACommaInTheNumberIsRead()
    {
        using ShellViewModel shell = await OpenAsync(
            NotReady("CPU Package temperature reached 92,4 C.") with
            {
                CpuPackageTemperatureHealthy = false
            });
        StringAssert.Contains(
            shell.FansThermal.StartBlockedReason!,
            InLocalNumbers("CPU 92.4 °C."));
    }

    /// <summary>Other software can hold the fans without the service knowing.</summary>
    [TestMethod]
    public async Task WithoutLimitsFirmwareIsTheAdviceWhereItIsNotKnownToBeOn()
    {
        FakeRuntimeUiClient client = WithOneFanInManual(RuntimeUiSampleData.DoctorWithoutLimits);
        using ShellViewModel shell = await OpenAsync(client);
        AssertSays(
            shell,
            "BladeControl does not know this graphics card's heat limits, so it can't protect it. " +
                "Choose Firmware. It works without them.");
    }

    /// <summary>Other software can hold the fans without the service knowing.</summary>
    [TestMethod]
    public async Task FirmwareIsNotCalledOnWhenItIsNotKnownToBe()
    {
        FakeRuntimeUiClient client = WithOneFanInManual(
            NotReady(CpuTooHot) with { CpuPackageTemperatureHealthy = false });
        using ShellViewModel shell = await OpenAsync(client);
        AssertSays(
            shell,
            "It is too warm to start Dynamic now: CPU 92 °C. " +
                "Start Dynamic once the laptop is cooler.");
    }

    [TestMethod]
    public async Task WithoutAReportItIsStillBeingChecked()
    {
        var client = new FakeRuntimeUiClient { RejectReadsWith = "The laptop did not answer." };
        using ShellViewModel shell = await OpenAsync(client);
        Assert.IsNull(shell.Connection.Doctor);
        AssertSays(shell, Checking);
    }

    [TestMethod]
    public async Task TheSentenceGoesOnceDynamicCanStart()
    {
        var client = new FakeRuntimeUiClient { Doctor = RuntimeUiSampleData.DoctorsNotReady[0] };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        panel.SelectDynamicCommand.Execute(null);
        Assert.IsNotNull(panel.DynamicBlockedReason);

        client.Doctor = RuntimeUiSampleData.Doctor();
        Assert.IsTrue(await shell.Connection.RefreshDiagnosticsNowAsync(CancellationToken.None));
        Assert.IsNull(panel.DynamicBlockedReason);
        Assert.IsTrue(panel.StartDynamicCommand.CanExecute(null));
    }

    /// <summary>The words of the service are on Diagnostics, whole, and nowhere else.</summary>
    [TestMethod]
    public async Task NoReasonOfTheServiceIsShownOutsideDiagnostics()
    {
        Assert.AreNotEqual(0, RuntimeUiSampleData.DoctorsNotReady.Count);
        foreach (RuntimeDoctorReportDto report in RuntimeUiSampleData.DoctorsNotReady)
        {
            Assert.IsFalse(report.ThermalOwnershipReady);
            Assert.AreNotEqual(0, report.Reasons!.Count);
            using ShellViewModel shell = await OpenAsync(report);
            foreach (bool isInFullWindow in new[] { false, true })
            {
                using var panel = new CompactControlViewModel(shell, isInFullWindow);
                panel.SelectDynamicCommand.Execute(null);
                Assert.IsFalse(panel.StartDynamicCommand.CanExecute(null));
                foreach (string? shown in new[]
                {
                    panel.DynamicBlockedReason, panel.ApplyNote, panel.ModeBlockedReason,
                    panel.OperationMessage, panel.OperationBrief, panel.CoolingLine,
                    shell.FansThermal.StartBlockedReason, shell.FansThermal.Note,
                    shell.FirstLine.Title
                })
                {
                    foreach (string word in new[]
                    {
                        "provenance", "qualif", "NVML", "HID", "Runtime Core"
                    }.Concat(report.Reasons))
                    {
                        Assert.IsFalse(
                            shown?.Contains(word, StringComparison.OrdinalIgnoreCase) == true,
                            $"\"{word}\" in \"{shown}\"");
                    }
                }
            }

            Assert.AreEqual(
                string.Join(" ", report.Reasons),
                shell.Row("Thermal ownership ready").Detail);
        }
    }

    /// <summary>What the service says to a start that was sent is newer than any report.</summary>
    [TestMethod]
    public async Task ARefusedStartKeepsTheReasonOfTheService()
    {
        const string reason = "Too warm to start Dynamic now.";
        var client = new FakeRuntimeUiClient { RejectCommandsWith = reason };
        using ShellViewModel shell = await OpenAsync(client);
        using var panel = new CompactControlViewModel(shell);
        panel.SelectDynamicCommand.Execute(null);
        client.Doctor = RuntimeUiSampleData.DoctorsNotReady[0];
        panel.StartDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !panel.StartDynamicCommand.IsRunning);
        StringAssert.Contains(panel.OperationMessage!, reason);
    }

    /// <summary>The service opens the sensor of the CPU's power through PawnIO too.</summary>
    [TestMethod]
    public async Task TheSampleServiceReadsNoCpuPowerWithoutAPawnIoItTrusts()
    {
        foreach (RuntimeDoctorReportDto report in RuntimeUiSampleData.DoctorsNotReady)
        {
            bool isTrusted = report.PawnIoProvenance!.IsSafeForThermalOwnership;
            using ShellViewModel shell = await OpenAsync(report);
            TelemetryMetricDto<double> power = shell.Connection.Telemetry!.CpuPackagePowerWatts;
            Assert.AreEqual(isTrusted, power.HasValue);
            Assert.AreEqual(
                isTrusted,
                shell.Row("CPU package power").Value != Display.Unavailable);
        }
    }

    private static FakeRuntimeUiClient WithOneFanInManual(RuntimeDoctorReportDto report)
    {
        var client = new FakeRuntimeUiClient { Doctor = report };
        RuntimeModeDto mode = client.PerformanceState.Mode with { Zone2FanMode = "Manual" };
        client.PerformanceState = client.PerformanceState with { Mode = mode };
        client.FanState = client.FanState with { Mode = mode };
        return client;
    }

    private static RuntimeDoctorReportDto NotReady(params string[] reasons) =>
        RuntimeUiSampleData.Doctor(thermalOwnershipReady: false, reasons: reasons);

    private static string InLocalNumbers(string words) => words.Replace(
        ".4",
        CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator + "4",
        StringComparison.Ordinal);

    /// <summary>Both windows and the page say the same.</summary>
    private static void AssertSays(ShellViewModel shell, string words)
    {
        Assert.IsFalse(shell.Connection.CanStartThermalControl);
        Assert.AreEqual(words, shell.FansThermal.StartBlockedReason);
        foreach (bool isInFullWindow in new[] { false, true })
        {
            using var panel = new CompactControlViewModel(shell, isInFullWindow);
            Assert.AreEqual(words, panel.DynamicBlockedReason);
        }
    }

    private static Task<ShellViewModel> OpenAsync(RuntimeDoctorReportDto report) =>
        OpenAsync(new FakeRuntimeUiClient { Doctor = report });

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
