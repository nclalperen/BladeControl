using System.Reflection;
using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>What the one long sheet beside the panel says, asked without a window.</summary>
[TestClass]
public sealed partial class SheetTests
{
    private const string Heat =
        "Emergency firmware handoff required: CPU Package temperature reached 100.0 C, at or " +
        "above the 100 C immediate limit.";

    /// <summary>As it was when Diagnostics still was a page of its own.</summary>
    [TestMethod]
    public async Task EveryRowOfTheOldDiagnosticsPageIsStillThere()
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "Thermal/default",
                effectiveFanTargetRpm: 3400,
                telemetry: RuntimeUiSampleData.Telemetry(),
                health: RuntimeUiSampleData.HealthyTelemetry,
                scheduler: RuntimeUiSampleData.Scheduler(completedCycles: 20),
                watchdog: RuntimeUiSampleData.Watchdog())
        };
        using ShellViewModel shell = await OpenAsync(client);
        shell.SelectedPage = shell.Diagnostics;

        string[] rows = [.. shell.Diagnostics.Groups
            .SelectMany(group => group.Items.Select(item => $"{group.Title}: {item.Label}"))];
        const string qualification = "Most recent thermal ownership qualification";
        CollectionAssert.AreEqual(
            new[]
            {
                "Readings: Freshness",
                "Readings: CPU package temperature",
                "Readings: CPU package power",
                "Readings: CPU utilization",
                "Readings: NVIDIA GPU temperature",
                "Readings: NVIDIA GPU power",
                "Readings: NVIDIA GPU utilization",
                "Readings: Session telemetry",
                "Cooling and performance: Thermal session",
                "Cooling and performance: Fan target",
                "Cooling and performance: Real fan speed",
                "Cooling and performance: Firmware fan mode",
                "Cooling and performance: Reported fan state",
                "Cooling and performance: Watchdog fan mode",
                "Cooling and performance: Performance",
                "Cooling and performance: Performance last read",
                "Runtime: Connection",
                "Runtime: Pipe",
                "Runtime: Runtime state",
                "Runtime: Session ID",
                "Runtime: Active profile",
                "Runtime: App version",
                "Runtime: Runtime version",
                "Runtime: Protocol version",
                "Runtime: Total events",
                "Runtime: Last failure",
                "Runtime: Emergency status",
                "Runtime: Record",
                "Razer: HID available",
                "Razer: Watchdog zone 1",
                "Razer: Watchdog zone 2",
                "Razer: Watchdog zones agree",
                "Razer: Watchdog known Auto",
                "Razer: Watchdog balanced manual",
                "Razer: Firmware-reported fan state · last direct profile read",
                $"{qualification}: Thermal ownership ready",
                $"{qualification}: GPU thermal limits",
                $"{qualification}: CPU provider trust",
                $"{qualification}: CPU temperature",
                $"{qualification}: GPU temperature",
                $"{qualification}: GPU selection",
                $"{qualification}: Razer HID",
                $"{qualification}: Evaluated",
                "Telemetry: CPU package sensor",
                "Telemetry: CPU provider provenance",
                "Telemetry: GPU sensor",
                "Telemetry: GPU selection deterministic",
                "Telemetry: Selected GPU",
                "Telemetry: GPU PCI ID",
                "Telemetry: Telemetry origin",
                "Telemetry: LibreHardwareMonitor",
                "Telemetry: ACPI thermal zones",
                "PawnIO: Installed",
                "PawnIO: Version",
                "PawnIO: File version",
                "PawnIO: Service state",
                "PawnIO: Authenticode",
                "PawnIO: Windows trusted signer",
                "PawnIO: Embedded signer",
                "PawnIO: Timestamp signer",
                "PawnIO: SHA256",
                "PawnIO: Safe for thermal ownership",
                "Scheduler: Requested period",
                "Scheduler: Latest start-to-start",
                "Scheduler: Cycle execution",
                "Scheduler: Deadline lateness",
                "Scheduler: Completed cycles",
                "Scheduler: Overruns",
                "Scheduler: Maximum overrun",
                "Scheduler: Skipped deadlines",
                "Scheduler: Scheduler health",
                "Scheduler: Last acquisition"
            },
            rows,
            string.Join(Environment.NewLine, rows));
        string copied = shell.Diagnostics.BuildDiagnosticsText();
        foreach (DiagnosticItem item in shell.Diagnostics.Groups.SelectMany(group => group.Items))
        {
            StringAssert.Contains(copied, $"  {item.Label}: {item.Value}");
        }
    }

    /// <summary>
    /// The service cannot say after a fault what it said before it, so nothing from before it is
    /// shown as what is on now.
    /// </summary>
    [TestMethod]
    public async Task AfterAFaultTheProfileAndTheFansFromBeforeItAreCalledLast()
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(currentProfile: "Fan/Fixed", effectiveFanTargetRpm: 3500)
        };
        var manual = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
        client.PerformanceState = client.PerformanceState with { Mode = manual, Fan1Rpm = 3500, Fan2Rpm = 3500 };
        client.FanState = new FanStateDto(manual, 3500, 3500);
        using ShellViewModel shell = await OpenAsync(client);
        const string fans = "Firmware-reported fan state · last direct profile read";
        Assert.AreEqual("Fan/Fixed", shell.Row("Active profile").Value);
        StringAssert.StartsWith(shell.Row(fans).Value, "Fan 1 ");

        client.Status = client.Status with { State = "Faulted", LastFailureReason = "No answer." };
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        DiagnosticItem profile = shell.Row("Last reported active profile");
        Assert.AreEqual("Fan/Fixed", profile.Value);
        Assert.AreEqual(StatusTone.Muted, profile.Tone);
        StringAssert.Contains(profile.Detail!, "not a claim about current hardware state");
        StringAssert.StartsWith(shell.Row(fans).Value, "Last reported · Fan 1 ");
        Assert.AreEqual(Display.Unavailable, shell.Row("Performance last read").Value);
        Assert.AreEqual(Display.Unavailable, shell.Row("Reported fan state").Value);
        Assert.AreEqual(Display.Unavailable, shell.Row("Firmware fan mode").Value);
    }

    [TestMethod]
    public async Task AFaultSaysOnDiagnosticsWhereItsReasonIs()
    {
        var client = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(state: "Faulted", lastFailureReason: "No answer.")
        };
        using ShellViewModel shell = await OpenAsync(client);
        Assert.AreEqual("Runtime Core faulted; see Last failure.", shell.Row("Runtime state").Detail);
        Assert.AreEqual("No answer.", shell.Row("Last failure").Value);

        // Without a reason there is nothing to point to.
        client.Status = RuntimeUiSampleData.Status(state: "Faulted");
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual("Runtime Core faulted.", shell.Row("Runtime state").Detail);
    }

    /// <summary>
    /// In trouble every reading is refused, and what to do is said already. In every other state the
    /// box is the only one that says it.
    /// </summary>
    [DataTestMethod]
    [DataRow("Faulted", false)]
    [DataRow("EmergencyHandoff", false)]
    [DataRow("Stopped", true)]
    public async Task AFailedReadHasNoBoxOfItsOwnBesideAnEmergencyOrAFault(string state, bool says)
    {
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        client.Status = RuntimeUiSampleData.Status(state: state);
        client.RejectReadsWith = "Runtime read rejected.";
        _ = await shell.Connection.RefreshDiagnosticsNowAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.IsNotNull(shell.Connection.LastReadError, "Nothing failed, so this proves nothing.");
        Assert.AreEqual(says, shell.HasConnectionNotice);
    }

    /// <summary>
    /// Nobody has tried whether a restart makes them free again, so no text may say so. Asked in every
    /// state, of every text of every view model.
    /// </summary>
    [TestMethod]
    public async Task NothingPromisesFixedOrDynamicAfterARestart()
    {
        foreach (string state in new[] { "Stopped", "Starting", "Running", "Stopping", "Faulted", "EmergencyHandoff" })
        {
            foreach (string? emergency in new[] { null, Heat })
            {
                foreach (bool stops in new[] { true, false })
                {
                    foreach (bool online in new[] { true, false })
                    {
                        var client = new FakeRuntimeUiClient
                        {
                            Status = RuntimeUiSampleData.Status(state: state, emergencyStatus: emergency) with
                            {
                                StopWouldHandOver = stops
                            }
                        };
                        using ShellViewModel shell = await OpenAsync(client);
                        using var panel = new CompactControlViewModel(shell, isInFullWindow: true);
                        client.IsOnline = online;
                        await shell.Connection.PollOnceAsync(CancellationToken.None);
                        shell.Diagnostics.Refresh();
                        foreach (string text in Texts(shell, panel))
                        {
                            Assert.IsFalse(
                                Promise().IsMatch(text),
                                $"{state}, emergency: {emergency is not null}, stops: {stops}, " +
                                    $"online: {online}: {text}");
                        }
                    }
                }
            }
        }
    }

    /// <summary>Drawn on the chart, and said to people who cannot see it.</summary>
    [TestMethod]
    public async Task TheChartsMarkTheMomentOfTheEmergencyWhileItIsOnThem()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client);
        shell.Monitoring.Clear();
        shell.Monitoring.Append(RuntimeUiSampleData.Telemetry(timestamp: now.AddSeconds(-30)));
        StringAssert.DoesNotMatch(shell.Monitoring.Temperatures.Summary, EmergencyAt());

        client.Append("EmergencyHandoff", Heat);
        client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: now.AddSeconds(5));
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        foreach (ChartViewModel chart in shell.Monitoring.Charts)
        {
            StringAssert.Matches(chart.Summary, EmergencyAt());
        }

        // A second word about the same emergency does not move it.
        string first = EmergencyAt().Match(shell.Monitoring.Temperatures.Summary).Value;
        await Task.Delay(1100);
        client.Append("EmergencyHandoff", Heat);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        StringAssert.Contains(shell.Monitoring.Temperatures.Summary, first);

        for (int later = 10; later <= 160; later += 2)
        {
            shell.Monitoring.Append(RuntimeUiSampleData.Telemetry(timestamp: now.AddSeconds(later)));
        }

        StringAssert.DoesNotMatch(shell.Monitoring.Temperatures.Summary, EmergencyAt());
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

    private static IEnumerable<string> Texts(ShellViewModel shell, CompactControlViewModel panel)
    {
        foreach (object model in new object[]
        {
            shell, panel, shell.FirstLine, shell.FirstLine.Message, shell.FansThermal, shell.Performance,
            shell.Monitoring, shell.Diagnostics, shell.Settings
        })
        {
            foreach (PropertyInfo property in model.GetType().GetProperties()
                .Where(item => item.GetIndexParameters().Length == 0))
            {
                // A record writes all its texts, so what the shell holds as one is read too.
                if (property.GetValue(model) is { } value &&
                    (value is string || property.Name is "WhatToDo"))
                {
                    yield return value.ToString()!;
                }
            }
        }

        foreach (DiagnosticItem item in shell.Diagnostics.Groups.SelectMany(group => group.Items))
        {
            yield return $"{item.Value}. {item.Detail}";
        }

        yield return CurvePicture.WordsFor(shell.Connection);
    }

    /// <summary>A restart, and in the same sentence one of the two as what it brings.</summary>
    [GeneratedRegex(
        @"restart[^.]*\b(Fixed|Dynamic)\b|\b(Fixed|Dynamic)\b[^.]*(again|free|open|unlock)[^.]*restart",
        RegexOptions.IgnoreCase)]
    private static partial Regex Promise();

    [GeneratedRegex(@"Emergency at \d")]
    private static partial Regex EmergencyAt();
}
