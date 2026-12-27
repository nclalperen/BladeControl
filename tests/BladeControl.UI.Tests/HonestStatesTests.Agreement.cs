using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>What one window says in one place, no other place in it contradicts.</summary>
public sealed partial class HonestStatesTests
{
    // --- A service that is still starting -----------------------------------------------

    /// <summary>The first line says "Connecting", so nothing else may say that it is offline.</summary>
    [TestMethod]
    public async Task WhileTheServiceStartsNothingSaysOfflineAndLaterEverythingDoes()
    {
        long ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        var connection = new RuntimeConnection(
            new FakeRuntimeUiClient { IsOnline = false },
            new ImmediateUiDispatcher(),
            now: () => new DateTimeOffset(Interlocked.Read(ref ticks), TimeSpan.Zero),
            startupGracePeriod: TimeSpan.FromMinutes(5));
        using var shell = new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
        using var panel = new CompactControlViewModel(shell);
        connection.Start();
        await LookAgain();

        Assert.IsTrue(connection.IsAwaitingRuntimeStartup);
        Assert.AreEqual("Connecting to the BladeControl service.", shell.FirstLine.Title);
        string[] wrong = [.. Texts().Where(SaysOffline)];
        Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        Assert.AreEqual("runtime starting", panel.FanCaption);
        Assert.AreNotEqual(StatusTone.Danger, panel.FanTone);
        Assert.AreEqual("Graph paused — Runtime Core is starting", shell.Monitoring.StaleLabel);
        Assert.AreEqual("Starting", shell.Row("Connection").Value);
        Assert.AreEqual(StatusTone.Warning, shell.Row("Connection").Tone);
        Assert.AreEqual(
            "Connecting to the BladeControl service.",
            shell.Row("Thermal ownership ready").Detail);

        // It never came. Then every one of them says so.
        Interlocked.Add(ref ticks, TimeSpan.FromMinutes(6).Ticks);
        await LookAgain();
        Assert.IsFalse(connection.IsAwaitingRuntimeStartup);
        Assert.AreEqual("Not connected to the BladeControl service.", shell.FirstLine.Title);
        Assert.AreEqual("runtime offline", panel.FanCaption);
        Assert.AreEqual(StatusTone.Danger, panel.FanTone);
        Assert.AreEqual("Runtime offline", panel.FooterText);
        Assert.AreEqual("Runtime offline", shell.ConnectionLabel);
        Assert.AreEqual("Graph paused — Runtime Core is offline", shell.Monitoring.StaleLabel);
        Assert.AreEqual("Offline", shell.Row("Connection").Value);
        Assert.AreEqual(StatusTone.Danger, shell.Row("Connection").Tone);
        StringAssert.Contains(shell.Row("Runtime state").Detail!, "offline");
        StringAssert.Contains(shell.Row("Fan target").Detail!, "offline");

        async Task LookAgain()
        {
            await connection.PollOnceAsync(CancellationToken.None);
            panel.Refresh();
            shell.Monitoring.Refresh();
            shell.Diagnostics.Refresh();
        }

        IEnumerable<string> Texts() =>
        [
            shell.FirstLine.Message.FullText, shell.ConnectionLabel, shell.StateText,
            shell.RuntimeStateLabel, panel.ConnectionText, panel.FooterText, panel.FanValue,
            panel.FanCaption, panel.ReadingsNote ?? string.Empty, panel.ApplyNote ?? string.Empty,
            shell.Monitoring.StaleLabel, shell.Monitoring.SourceLabel, shell.FansThermal.CurveNote,
            .. shell.Diagnostics.Groups.SelectMany(group => group.Items.Select(item =>
                $"{group.Title}: {item.Label}: {item.Value} {item.Detail}")),
            shell.Diagnostics.BuildDiagnosticsText()
        ];

        static bool SaysOffline(string text) =>
            text.Contains("offline", StringComparison.OrdinalIgnoreCase);
    }

    // --- Two Fixed speeds ---------------------------------------------------------------

    /// <summary>The service's status has the higher speed only, but the fans were read.</summary>
    [DataTestMethod]
    [DataRow(
        3500, 3500, "3,500",
        "Dynamic's curve is not in use. The fans stay on the flat line until it gets too hot.")]
    [DataRow(
        3500, 4200, "3,500 and 4,200",
        "Dynamic's curve is not in use. The fans stay on the flat lines until it gets too " +
            "hot: 3,500 and 4,200 RPM.")]
    [DataRow(
        4200, 3500, "4,200 and 3,500",
        "Dynamic's curve is not in use. The fans stay on the flat lines until it gets too " +
            "hot: 4,200 and 3,500 RPM.")]
    public async Task WhereverTheFixedSpeedIsNamedBothAre(int fan1, int fan2, string speeds, string caption)
    {
        using Bench bench = await Bench.InAsync("fixed", change: status => status with
        {
            CurrentEffectiveFanTargetRpm = Math.Max(fan1, fan2)
        }, speeds: (fan1, fan2), arrange: WithoutRealSpeed);
        await bench.PollFor(2);
        ChartViewModel chart = bench.Shell.Monitoring.FanTarget;

        Assert.AreEqual($"Fixed · {speeds} RPM", bench.Panel.FooterText);
        Assert.AreEqual(speeds, bench.Panel.FanValue);
        Assert.AreEqual("RPM, asked for", bench.Panel.FanCaption);
        Assert.AreEqual(StatusTone.Good, bench.Panel.FanTone);
        Assert.AreEqual($"{speeds} RPM", bench.Shell.FansThermal.EffectiveFanTarget);
        Assert.AreEqual($"{speeds} RPM", bench.Shell.Row("Fan target").Value);
        Assert.AreEqual($"{speeds} RPM", chart.Series[0].LatestText);
        StringAssert.EndsWith(
            chart.Summary,
            $"Fan target {speeds} RPM, lowest {3500:N0}, highest {Math.Max(fan1, fan2):N0}.");
        Assert.AreEqual(caption, bench.Shell.FansThermal.CurveNote);

        bench.FallSilent();
        Assert.AreEqual(Display.Unavailable, chart.Series[0].LatestText);
        Assert.AreEqual(Display.Unavailable, bench.Shell.FansThermal.EffectiveFanTarget);
    }

    // --- What the service said before it fell silent ------------------------------------

    /// <summary>
    /// Nothing that came from the service looks good while it is silent or lost, in no group.
    /// </summary>
    [DataTestMethod]
    [DataRow("firmware", false)]
    [DataRow("firmware", true)]
    [DataRow("fixed", false)]
    [DataRow("fixed", true)]
    [DataRow("dynamic", false)]
    [DataRow("dynamic", true)]
    [DataRow("emergency", false)]
    [DataRow("emergency", true)]
    [DataRow("fault", false)]
    [DataRow("fault", true)]
    [DataRow("fault, stop again", false)]
    [DataRow("fault, stop again", true)]
    public async Task WithoutTheServiceNothingOnDiagnosticsLooksGood(string state, bool isLost)
    {
        using Bench bench = await Bench.InAsync(state);
        DiagnosticsViewModel diagnostics = bench.Shell.Diagnostics;
        diagnostics.Refresh();
        Assert.AreEqual("Most recent thermal ownership qualification", diagnostics.Qualification.Title);
        Assert.AreNotEqual(0, Good().Length, "Nothing looked good before, so this proves nothing.");

        if (isLost)
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(1);
        }
        else
        {
            bench.FallSilent();
        }

        diagnostics.Refresh();
        Assert.IsFalse(bench.Shell.Connection.ServiceAnswers);
        Assert.AreEqual(
            isLost ? Display.Unavailable : "Yes",
            diagnostics.Row("GPU thermal limits").Value,
            "The report stays while the service is silent, and goes once it is lost.");
        Assert.AreEqual(0, Good().Length, string.Join(Environment.NewLine, Good()));
        Assert.AreEqual(
            isLost
                ? "Thermal ownership qualification"
                : "Last reported thermal ownership qualification",
            diagnostics.Qualification.Title);

        string[] Good() =>
        [
            .. diagnostics.Groups.SelectMany(group => group.Items
                .Where(item => item.Tone == StatusTone.Good)
                .Select(item => $"{group.Title}: {item}"))
        ];
    }

    // --- What the watchdog saw ----------------------------------------------------------

    /// <summary>"No" has a meaning of its own, also once it is of the past.</summary>
    [DataTestMethod]
    [DataRow(true, "Yes", "Auto confirmed by a firmware read rather than inferred.")]
    [DataRow(false, "No", "When the watchdog last looked, it did not confirm both fans in Auto.")]
    public async Task ThePastKnownAutoSaysWhatItsAnswerMeans(bool isAuto, string value, string detail)
    {
        using Bench bench = await Bench.InAsync("emergency", change: status => status with
        {
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(isAuto)
        });

        DiagnosticItem row = bench.Shell.Row("Last watchdog known Auto");
        Assert.AreEqual(value, row.Value);
        Assert.AreEqual(detail, row.Detail);
        Assert.AreEqual(StatusTone.Muted, row.Tone);
    }

    /// <summary>
    /// While Dynamic runs the service's check passes only with both fans in Manual
    /// (BladeRuntime.RunWatchdog), so "No" to Auto is as it should be.
    /// </summary>
    [TestMethod]
    public async Task WhileDynamicRunsTheWatchdogSeesManualAndThatIsNoBadNews()
    {
        using Bench bench = await Bench.InAsync("dynamic", change: status => status with
        {
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(isAuto: false),
            LastRazerWatchdogObservedAt = status.StartTimestamp?.AddSeconds(5)
        });

        Assert.AreEqual("Manual", bench.Shell.Row("Watchdog fan mode").Value);
        Assert.AreEqual("Balanced / Manual", bench.Shell.Row("Watchdog zone 1").Value);
        DiagnosticItem auto = bench.Shell.Row("Watchdog known Auto");
        Assert.AreEqual("No", auto.Value);
        Assert.AreEqual("While Dynamic or Fixed is on, the fans are in Manual.", auto.Detail);
        Assert.AreEqual(StatusTone.Neutral, auto.Tone);
    }

    /// <summary>
    /// The first check comes five seconds after a start (BladeRuntime.StartThermalControl). Until then
    /// the service still reports what it saw before the session.
    /// </summary>
    [TestMethod]
    public async Task WhatTheWatchdogSawBeforeTheSessionIsCalledLast()
    {
        using Bench bench = await Bench.InAsync("dynamic", change: status => status with
        {
            // The sample service looks five seconds after a start, so this one is not over yet.
            StartTimestamp = DateTimeOffset.UtcNow.AddHours(1),
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(),
            LastRazerWatchdogObservedAt = DateTimeOffset.UtcNow
        });

        DiagnosticItem mode = bench.Shell.Row("Last watchdog fan mode");
        Assert.AreEqual("Auto", mode.Value);
        Assert.AreEqual(StatusTone.Muted, mode.Tone);
        Assert.AreEqual(StatusTone.Muted, bench.Shell.Row("Last watchdog known Auto").Tone);
    }

    /// <summary>
    /// Right after the press "Auto" from the service's start (BladeRuntime.GiveBackFansLeftInManual)
    /// still stands beside a Fixed, and Manual stays after Dynamic. Each says when that was.
    /// </summary>
    [DataTestMethod]
    [DataRow("fixed", true, "Auto")]
    [DataRow("emergency", false, "Manual")]
    [DataRow("fault", false, "Manual")]
    public async Task ARetainedObservationSaysWhenItWasMade(string state, bool isAuto, string value)
    {
        var at = new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero);
        using Bench bench = await Bench.InAsync(state, change: status => status with
        {
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(isAuto),
            LastRazerWatchdogObservedAt = at
        });

        DiagnosticItem mode = bench.Shell.Row("Last watchdog fan mode");
        Assert.AreEqual(value, mode.Value);
        Assert.AreEqual(
            $"Seen {at.ToLocalTime():yyyy-MM-dd HH:mm:ss}. The watchdog looks when the service starts " +
                "and while Dynamic or Fixed is on, and at no other time.",
            mode.Detail);
        Assert.AreEqual(StatusTone.Muted, mode.Tone);
    }

    /// <summary>
    /// BladeRuntime.RunWatchdog: Manual, in the mode that is on. Only that in Balanced is Balanced Manual
    /// (RuntimeRazerModeState).
    /// </summary>
    [DataTestMethod]
    [DataRow("Balanced", true)]
    [DataRow("Silent", false)]
    public async Task TheSampleServicesWatchdogSeesWhatTheServicesDoes(string mode, bool isBalanced)
    {
        var client = new FakeRuntimeUiClient();
        Assert.IsTrue(client.Status.LastRazerWatchdogState!.IsKnownAuto, "At the service's start.");
        _ = await client.StartThermalControlAsync("default", CancellationToken.None);
        _ = await client.ApplyPerformanceProfileAsync(
            new ApplyPerformanceProfileRequest(mode, null, null),
            CancellationToken.None);
        RuntimeStatusDto justStarted = await client.GetStatusAsync(CancellationToken.None);
        Assert.IsTrue(justStarted.LastRazerWatchdogState!.IsKnownAuto, "It has not looked yet.");

        client.Status = client.Status with { StartTimestamp = DateTimeOffset.UtcNow.AddSeconds(-10) };
        client.Status = client.Status with
        {
            LastRazerWatchdogObservedAt = client.Status.StartTimestamp?.AddSeconds(-1)
        };
        RuntimeStatusDto status = await client.GetStatusAsync(CancellationToken.None);
        Assert.AreEqual(
            new RuntimeRazerModeStateDto(mode, "Manual", mode, "Manual", true, isBalanced, false, false),
            status.LastRazerWatchdogState);
        Assert.IsTrue(status.LastRazerWatchdogObservedAt > status.StartTimestamp);

        StopThermalControlResultDto stopped = await client.StopThermalControlAsync(CancellationToken.None);
        Assert.AreEqual("Manual", stopped.FinalStatus.LastRazerWatchdogState?.Zone1FanMode);
    }
}
