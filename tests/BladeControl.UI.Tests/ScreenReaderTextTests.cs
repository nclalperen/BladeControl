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
            new[] { "Dashboard", "Performance", "Fans & Thermal", "Monitoring", "Diagnostics" },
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
        var cpuLine = new ChartSeriesViewModel(cpu, "#FFFFFF");
        var gpuLine = new ChartSeriesViewModel(gpu, "#FFFFFF");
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
    public async Task AnEmergencyIsAnnouncedOnceAndOnlyWhileItIsCurrent(string state)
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

        CollectionAssert.Contains(raised, nameof(ShellViewModel.EmergencyAnnouncement));
        Assert.AreEqual(shell.Dashboard.RuntimeAlert, shell.EmergencyAnnouncement);
        Assert.AreEqual(shell.EmergencyAnnouncement, compact.EmergencyAnnouncement);

        // The words must not change from poll to poll, or it would be read out every second.
        string? first = shell.EmergencyAnnouncement;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(first, shell.EmergencyAnnouncement);

        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsNull(shell.EmergencyAnnouncement);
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
