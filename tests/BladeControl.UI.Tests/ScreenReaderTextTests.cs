using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>What a screen reader says for things that are drawn rather than labelled.</summary>
[TestClass]
public sealed class ScreenReaderTextTests
{
    [TestMethod]
    public async Task EveryListedItemReadsAsWordsRatherThanItsTypeName()
    {
        using ShellViewModel shell = await OpenAsync(new FakeRuntimeUiClient());
        shell.SelectedPage = shell.Diagnostics;

        // Events are read on every other poll.
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                "Dashboard", "Performance", "Fans & Thermal", "Monitoring", "Diagnostics", "Settings"
            },
            shell.Pages.Select(page => page.ToString()).ToArray());
        CollectionAssert.AreEqual(
            new[] { "Balanced", "Silent", "Custom" },
            shell.Performance.Modes.Select(mode => mode.ToString()).ToArray());
        Assert.AreEqual(
            $"60 °C, {Display.Rpm(3300)}",
            new ThermalCurvePointViewModel(60, 3300).ToString());
        Assert.AreEqual("Temperatures", shell.Monitoring.Temperatures.ToString());

        DiagnosticGroup[] groups = [.. shell.Diagnostics.Groups];
        Assert.AreNotEqual(0, groups.Length);
        foreach (DiagnosticGroup group in groups)
        {
            Assert.AreEqual(group.Title, group.ToString());
        }

        Assert.AreEqual(
            "Razer HID: Yes. Ready",
            new DiagnosticItem("Razer HID", "Yes", "Ready").ToString());
        Assert.AreEqual(
            "Razer HID: not available",
            new DiagnosticItem("Razer HID", Display.Unavailable).ToString());

        string text = shell.Diagnostics.FilteredEvents.First().ToString()!;
        StringAssert.Contains(text, shell.Diagnostics.FilteredEvents.First().Message);
        Assert.IsFalse(text.Contains("ViewModel", StringComparison.Ordinal), text);
    }

    [TestMethod]
    public void AChartReadsItsLatestLowestAndHighestValues()
    {
        var cpu = new MetricSeries("cpu", "CPU package", "°C", 8);
        var gpu = new MetricSeries("gpu", "GPU", "°C", 8);
        var cpuLine = new ChartSeriesViewModel(cpu, ChartLine.Cpu);
        var gpuLine = new ChartSeriesViewModel(gpu, ChartLine.Gpu);
        var chart = new ChartViewModel("Temperatures", "°C", cpuLine, gpuLine);
        Assert.AreEqual("Temperatures chart. No readings yet.", chart.Summary);

        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(1);
        cpu.Append(start, 50);
        cpu.Append(start.AddSeconds(5), 64);
        cpu.Append(start.AddSeconds(10), 61.5);
        gpu.Append(start, 40);
        gpu.Append(start.AddSeconds(10), null);

        // A lost reading is said, not papered over with the last good value.
        Assert.AreEqual(
            $"Temperatures chart, last 10 seconds. CPU package {61.5:0.0} °C, lowest {50:0.0}, " +
                $"highest {64:0.0}. GPU no reading now, lowest {40:0.0}, highest {40:0.0}.",
            chart.Summary);
        Assert.AreEqual($"CPU package {61.5:0.0} °C", cpuLine.ToString());
        Assert.AreEqual("GPU no reading", gpuLine.ToString());

        gpuLine.IsVisible = false;
        Assert.IsFalse(chart.Summary.Contains("GPU", StringComparison.Ordinal));
        cpuLine.IsVisible = false;
        Assert.AreEqual("Temperatures chart. Every line is hidden.", chart.Summary);
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task AnEmergencyIsAnnouncedOnceAndStaysKnownWhenTheServiceIsLost(string state)
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        Assert.IsNull(shell.EmergencyAnnouncement);

        var raised = new List<string?>();
        shell.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        client.Status = client.Status with
        {
            State = state,
            EmergencyStatus = "CPU Package temperature reached 100.0 C",
            LastFailureReason = "CPU Package temperature reached 100.0 C"
        };
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        string words = state == "Faulted" ? "Faulted" : "Emergency";
        Assert.AreEqual(words, shell.Dashboard.RuntimeState);
        CollectionAssert.Contains(raised, nameof(ShellViewModel.EmergencyAnnouncement));
        Assert.AreEqual(shell.FirstLine.Message.FullText, shell.EmergencyAnnouncement);
        Assert.AreEqual(shell.EmergencyAnnouncement, compact.EmergencyAnnouncement);

        // The words must not change from poll to poll, or it would be read out every second.
        string? first = shell.EmergencyAnnouncement;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(first, shell.EmergencyAnnouncement);

        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual($"Last reported · {words}", shell.RuntimeStateLabel);
        Assert.AreEqual(shell.RuntimeStateLabel, shell.Dashboard.RuntimeState);
        string lost = shell.EmergencyAnnouncement!;
        StringAssert.StartsWith(lost, "Not connected to the BladeControl service.");
        Assert.AreEqual(lost, compact.EmergencyAnnouncement);

        // Both windows keep the emergency on screen, as history: nobody knows who has the fans.
        foreach (string text in new[] { lost, compact.FirstLine.Message.FullText })
        {
            StringAssert.Contains(text, "Last reported emergency: Too hot. CPU reached 100 °C.");
            Assert.IsFalse(text.Contains("now controls the fans", StringComparison.Ordinal), text);
        }

        Assert.IsTrue(compact.FirstLine.IsFilled);
        StringAssert.StartsWith(
            compact.FirstLine.Action!,
            "Last reported emergency: Too hot.");

        // Back again, after the restart it asked for.
        client.Status = RuntimeUiSampleData.Status();
        client.IsOnline = true;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsNull(shell.EmergencyAnnouncement);
        Assert.AreEqual("Connected to the BladeControl service again.", compact.ResultAnnouncement);
        Assert.IsFalse(compact.FirstLine.IsFilled);
    }

    [TestMethod]
    public async Task LosingTheServiceIsAnnouncedButNeverHavingHadItIsNot()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(
            shell.FirstLine.Message.FullText,
            shell.EmergencyAnnouncement);
        Assert.IsFalse(shell.EmergencyAnnouncement!.Contains("emergency", StringComparison.Ordinal));

        var late = new FakeRuntimeUiClient { IsOnline = false };
        using ShellViewModel never = await OpenAsync(late);
        Assert.IsNull(never.EmergencyAnnouncement);
        late.IsOnline = true;
        await never.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsTrue(never.Connection.IsOnline);
        Assert.IsNull(never.ResultAnnouncement);
    }

    [TestMethod]
    public async Task ARefusalIsAnnouncedOnceWithItsFinalWording()
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        using var compact = new CompactControlViewModel(shell);
        client.RejectCommandsWith = "The firmware did not confirm the change.";
        var said = new List<string>();
        compact.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CompactControlViewModel.ResultAnnouncement) &&
                compact.ResultAnnouncement is { } text)
            {
                said.Add(text);
            }
        };

        compact.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => said.Count > 0);

        Assert.AreEqual(1, said.Count, string.Join(" | ", said));
        StringAssert.StartsWith(said[0], "Silent was not applied. The laptop is still on");
        Assert.AreEqual(shell.Performance.StatusMessage, said[0]);
    }

    [TestMethod]
    public void EveryCellOfTheCurveTableHasAName()
    {
        var point = new ThermalCurvePointViewModel(60, 3300);
        var raised = new List<string?>();
        point.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        Assert.AreEqual("Temperature, 60 °C", point.TemperatureName);
        Assert.AreEqual($"Target, {Display.Rpm(3300)}", point.TargetName);
        Assert.AreEqual("Validation, no problem", point.ValidationName);

        point.TemperatureCelsius = 61;
        point.Rpm = 3400;
        CollectionAssert.Contains(raised, nameof(point.TemperatureName));
        CollectionAssert.Contains(raised, nameof(point.TargetName));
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
}
