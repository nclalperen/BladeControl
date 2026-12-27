using System.Globalization;
using System.Reflection;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The line at the top of both windows. It says who controls the fans, and never more than the
/// service has confirmed.
/// </summary>
[TestClass]
public sealed class FirstLineTests
{
    private const string Heat =
        "CPU Package temperature held at or above 95 C for 10 consecutive samples (latest 100.0 C).";

    private const string Laptop =
        "The laptop controls the fans. Firmware is on. BladeControl leaves the fans alone.";

    private const string Dynamic = "Dynamic controls the fans. Speed follows the temperature.";

    private const string IgnoresHeat =
        "The fans will not speed up if the laptop gets hot. Its own slowdown and shutdown " +
        "protection still works.";

    private const string FixedInDoubt =
        "Not known who controls the fans. A Fixed speed may still be on, and it does not watch " +
        "temperature. Press Firmware to give them back to the laptop. " + IgnoresHeat;

    private const string NotRead =
        "Not known who controls the fans. BladeControl can't read them right now.";

    private const string PressFirmware =
        "Not known who controls the fans. Press Firmware to give them back to the laptop.";

    private const string TooHot =
        "Too hot. The laptop now controls the fans. CPU stayed at 95 °C or more. Fan control is " +
        "locked until you restart Windows. Choose Restart, not Shut down.";

    private const string UnconfirmedEmergency =
        "BladeControl can't confirm who controls the fans. CPU stayed at 95 °C or more. Restart " +
        "Windows. Choose Restart, not Shut down.";

    private const string FaultStopCanEnd =
        "BladeControl can't confirm who controls the fans. Diagnostics has the reason. Stop " +
        "Dynamic asks the laptop once more to take them. If this stays, restart Windows.";

    private const string FaultStopFixedCanEnd =
        "BladeControl can't confirm who controls the fans. Diagnostics has the reason. Stop " +
        "Fixed asks the laptop once more to take them. If this stays, restart Windows.";

    private const string FaultRestartEnds =
        "BladeControl can't confirm who controls the fans. Diagnostics has the reason. Restart " +
        "Windows. Choose Restart, not Shut down.";

    private const string Lost =
        "Not connected to the BladeControl service. It can't tell you who controls the fans. " +
        "Diagnostics has the technical reason.";

    private const string LastEmergency =
        "Last reported emergency: Too hot. CPU stayed at 95 °C or more. Restart Windows. Choose " +
        "Restart, not Shut down.";

    private const string MayFixedBeOn =
        "A Fixed speed may still be on. Not watching temperature. " + IgnoresHeat;

    [DataTestMethod]
    [DataRow("firmware", Laptop, "", null, StatusTone.Neutral)]
    [DataRow("fixed without a speed", FixedInDoubt, "", null, StatusTone.Warning)]
    [DataRow("fixed, fan 1 in Auto", FixedInDoubt, "", null, StatusTone.Warning)]
    [DataRow("fixed, fan 2 in Auto", FixedInDoubt, "", null, StatusTone.Warning)]
    [DataRow("fixed, old look", FixedInDoubt, "", null, StatusTone.Warning)]
    [DataRow("fixed, no answer", FixedInDoubt, "", null, StatusTone.Warning)]
    [DataRow("starting", "Dynamic is starting. Wait a moment.", "", null, StatusTone.Neutral)]
    [DataRow("dynamic", Dynamic, "Stop", null, StatusTone.Neutral)]
    [DataRow("dynamic, no answer", NotRead, "Stop", null, StatusTone.Warning)]
    [DataRow("stopping", "Dynamic is stopping. Wait a moment.", "", null, StatusTone.Neutral)]
    [DataRow("one fan in Manual", PressFirmware, "", null, StatusTone.Warning)]
    [DataRow("both fans in Manual", PressFirmware, "", null, StatusTone.Warning)]
    [DataRow("old look", NotRead, "", null, StatusTone.Warning)]
    [DataRow("failed look", NotRead, "", null, StatusTone.Warning)]
    [DataRow("no answer", NotRead, "", null, StatusTone.Warning)]
    [DataRow("unknown state", NotRead, "", null, StatusTone.Warning)]
    [DataRow("emergency", TooHot, "Stop", "Emergency", StatusTone.Warning)]
    [DataRow(
        "emergency, no answer", NotRead + " " + LastEmergency, "Stop", "Emergency",
        StatusTone.Warning)]
    [DataRow("emergency, unconfirmed", UnconfirmedEmergency, "Stop", "Fault", StatusTone.Danger)]
    [DataRow("fault, stop again", FaultStopCanEnd, "Stop", "Fault", StatusTone.Danger)]
    [DataRow("fault", FaultRestartEnds, "Stop", "Fault", StatusTone.Danger)]
    [DataRow(
        "fault after fixed", FaultRestartEnds + " " + MayFixedBeOn, "Stop", "Fault",
        StatusTone.Danger)]
    [DataRow(
        "fault after fixed, stop again", FaultStopFixedCanEnd + " " + MayFixedBeOn, "Stop", "Fault",
        StatusTone.Danger)]
    [DataRow("lost", Lost, "Reconnect", "Service lost", StatusTone.Danger)]
    [DataRow(
        "lost after an emergency", Lost + " " + LastEmergency, "Reconnect", "Service lost",
        StatusTone.Danger)]
    [DataRow(
        "lost after a fault",
        Lost + " Last reported: a fault. BladeControl could not confirm who controls the fans.",
        "Reconnect", "Service lost", StatusTone.Danger)]
    [DataRow(
        "lost after fixed", Lost + " " + MayFixedBeOn, "Reconnect", "Service lost",
        StatusTone.Danger)]
    public async Task WithAnOlderServiceEachStateHasItsWordsAndItsButton(
        string state,
        string words,
        string button,
        string? sign,
        StatusTone tone)
    {
        using Bench bench = await Bench.InAsync(state, isOldService: true);
        FirstLineViewModel line = bench.Shell.FirstLine;

        Assert.AreEqual(words, line.Message.FullText);
        Assert.AreEqual(
            words,
            string.Join(' ', new[] { line.Title, line.Detail, line.Action, line.FixedWarning }
                .Where(text => !string.IsNullOrEmpty(text))),
            "What is drawn is the whole message.");
        Assert.AreEqual(button == "Stop", line.ShowsStop || line.ShowsFilledStop);
        Assert.AreEqual(button == "Reconnect", line.ShowsReconnect);
        Assert.AreEqual(button.Length > 0, line.HasButton);
        Assert.AreEqual(sign, line.Sign);
        Assert.AreEqual(sign is not null, line.IsFilled);
        Assert.AreEqual(tone, line.Tone);
        Assert.AreSame(line, bench.Compact.FirstLine, "Both windows show the same line.");
    }

    [TestMethod]
    public async Task WithAnOlderServiceAConfirmedFixedKeepsItsWarning()
    {
        using Bench bench = await Bench.InAsync("fixed", isOldService: true);

        Assert.AreEqual(
            $"Fixed {Display.Rpm(3500)}. Not watching temperature. {IgnoresHeat}",
            bench.Shell.FirstLine.Message.FullText);
        Assert.AreEqual(StatusTone.Warning, bench.Shell.FirstLine.Tone);
        Assert.IsFalse(bench.Shell.FirstLine.HasButton);
    }

    /// <summary>
    /// Every state with every way the fans can be read, fresh and too old, with a service that
    /// answers and one that hangs. Someone is named only when the ticks name the same one.
    /// </summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NobodyIsNamedWhoIsNotConfirmed(bool isOldService)
    {
        foreach (string state in new[]
        {
            "Stopped", "Starting", "Running", "Stopping", "EmergencyHandoff", "Faulted", "Odd"
        })
        {
            foreach (string? profile in new[] { null, "Fan/Fixed" })
            {
                foreach (string fans in new[] { "Auto Auto", "Auto Manual", "Manual Auto", "Manual Manual" })
                {
                    foreach (string trouble in new[] { "", "old look", "no answer", "offline" })
                    {
                        using var bench = new Bench();
                        bench.Client.IsOldService = isOldService;
                        string[] fan = fans.Split(' ');
                        Set(bench.Client, "Stopped", null, 0, "Auto", "Auto");
                        await bench.PollFor(1);

                        // Something outside the app moves the fans or the service.
                        Set(bench.Client, state, profile, profile is null ? 0 : 3500, fan[0], fan[1]);
                        await bench.PollFor(11);
                        await bench.Suffer(trouble);

                        string words = bench.Shell.FirstLine.Message.FullText;
                        CoolingMode? inUse = InUse.Cooling(bench.Shell.Connection);
                        string where = $"{state}, {profile}, {fans}, {trouble}: {words}";
                        Assert.AreEqual(
                            inUse == CoolingMode.FirmwareAuto,
                            words.Contains("The laptop controls the fans.", StringComparison.Ordinal) ||
                                words.Contains("The laptop now controls the fans.", StringComparison.Ordinal),
                            where);
                        Assert.AreEqual(
                            inUse == CoolingMode.DynamicCurve,
                            words.Contains("Dynamic controls the fans.", StringComparison.Ordinal),
                            where);
                        Assert.AreEqual(
                            inUse == CoolingMode.Fixed,
                            words.Contains($"Fixed {Display.Rpm(3500)}", StringComparison.Ordinal),
                            where);
                        if (bench.Shell.Connection.MayFixedBeOn)
                        {
                            Assert.AreEqual(
                                !bench.Shell.Connection.WasFixedWatched,
                                words.Contains(IgnoresHeat, StringComparison.Ordinal),
                                where);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// While the line says that nobody knows who has the fans, no other text in either window may
    /// name someone, or show a fan target as the one in force.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, false)]
    public async Task NothingElseNamesSomeoneWhileTheLineDoesNot(bool isOldService, bool saysFanSpeed)
    {
        var wrong = new SortedSet<string>(StringComparer.Ordinal);
        int looked = 0;
        foreach ((string state, string? profile) in new (string, string?)[]
        {
            ("Stopped", null), ("Stopped", "Fan/Fixed"), ("Starting", null),
            ("Running", "Thermal/default"), ("Stopping", null), ("EmergencyHandoff", null),
            ("Faulted", null), ("Odd", null)
        })
        {
            foreach (string fans in new[] { "Auto Auto", "Auto Manual", "Manual Manual" })
            {
                foreach (string trouble in new[] { "", "old look", "failed look", "no answer" })
                {
                    using var bench = new Bench();
                    bench.Client.IsOldService = isOldService;
                    bench.Client.SaysFanSpeed = saysFanSpeed;
                    string[] fan = fans.Split(' ');
                    Set(bench.Client, "Stopped", null, 0, "Auto", "Auto");
                    await bench.PollFor(1);

                    // Also where the service still names the speed that it commanded last.
                    Set(bench.Client, state, profile, 3500, fan[0], fan[1]);
                    await bench.PollFor(11);
                    await bench.Suffer(trouble);

                    string title = bench.Shell.FirstLine.Title;
                    if (title is not ("Not known who controls the fans." or
                        "BladeControl can't confirm who controls the fans."))
                    {
                        continue;
                    }

                    looked++;
                    foreach ((string place, string text) in Texts(bench))
                    {
                        bool saysNotConfirmed = saysFanSpeed
                            ? place == "Compact.FanCaption" && text == $"{3500:N0} not confirmed"
                            : place == "Compact.FanValue" &&
                                bench.Compact.FanCaption == "target · not confirmed";
                        if (NamesSomeone(text) && !saysNotConfirmed)
                        {
                            wrong.Add($"{state} {profile}, {trouble}: {place}: {text}");
                        }
                    }

                    if (trouble == "no answer")
                    {
                        foreach (string label in new[]
                        {
                            bench.Shell.RuntimeStateLabel, bench.Shell.Row("Thermal session").Value,
                            bench.Compact.DynamicState
                        })
                        {
                            if (label != Display.Unavailable &&
                                !label.StartsWith("Last reported · ", StringComparison.Ordinal))
                            {
                                wrong.Add($"{state} {profile}: shown as the state now: {label}");
                            }
                        }
                    }
                }
            }
        }

        Assert.IsTrue(looked >= 30, $"Only {looked} states were looked at.");
        Assert.AreEqual(0, wrong.Count, string.Join(Environment.NewLine, wrong));
    }

    [DataTestMethod]
    [DataRow("dynamic")]
    [DataRow("fixed")]
    public async Task TheTargetComesBackWithTheAnswer(string state)
    {
        using Bench bench = await Bench.InAsync(state);
        string target = bench.Shell.Row("Fan target").Value;
        string footer = bench.Compact.FooterText;
        ChartSeriesViewModel series = bench.Shell.Monitoring.FanTarget.Series[0];
        Assert.AreEqual(target, series.LatestText);

        await bench.Suffer("no answer");
        Assert.AreEqual(Display.Unavailable, bench.Shell.Row("Fan target").Value);
        Assert.AreEqual(Display.Unavailable, bench.Shell.FansThermal.EffectiveFanTarget);
        Assert.AreEqual(Display.Unavailable, series.LatestText);
        Assert.IsTrue(series.Series.HasData, "The line that was drawn is history and stays.");
        Assert.AreEqual(StatusTone.Warning, bench.Compact.FooterTone);
        Assert.AreEqual(StatusTone.Warning, bench.Compact.FanTone);

        await bench.PollFor(11);
        Assert.AreEqual(target, bench.Shell.Row("Fan target").Value);
        Assert.AreEqual(target, series.LatestText);
        Assert.AreEqual(footer, bench.Compact.FooterText);
    }

    /// <summary>The result of a command stays on screen, and it can say who has the fans.</summary>
    [TestMethod]
    public async Task AnOldRefusalStopsNamingSomeoneOnceThatIsNotKnown()
    {
        using Bench bench = await Bench.InAsync("firmware");
        bench.Client.RejectCommandsWith = "The laptop did not answer.";
        FansThermalViewModel fans = bench.Shell.FansThermal;
        fans.Mode = CoolingMode.Fixed;
        fans.ApplyFixedCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !fans.ApplyFixedCommand.IsRunning);
        const string full =
            "Fixed was not applied. The laptop controls the fans. The laptop did not answer.";
        Assert.AreEqual(full, fans.StatusMessage);
        string? spoken = bench.Shell.ResultAnnouncement;

        await bench.Suffer("no answer");
        const string rest = "Fixed was not applied. The laptop did not answer.";
        Assert.AreEqual(rest, fans.StatusMessage);
        Assert.AreEqual(rest, bench.Compact.OperationMessage);
        Assert.AreEqual(spoken, bench.Shell.ResultAnnouncement, "Nothing new is spoken.");

        await bench.PollFor(11);
        Assert.AreEqual(full, fans.StatusMessage);
    }

    private static bool NamesSomeone(string text)
    {
        // Where a sample of the past comes from says nothing of now.
        string rest = text
            .Replace("who controls the fans", string.Empty, StringComparison.Ordinal)
            .Replace("Latest sample: read while Fixed is on", string.Empty, StringComparison.Ordinal);
        return new[]
        {
            "owns cooling", "controls the fans", "holds a", "Dynamic is running",
            "Dynamic is already running", "Dynamic · ", "Fixed · ", "dynamic target", "Fixed is on",
            "the laptop decides", "RPM, asked for", "raised the fans", "raised to", "raised by heat",
            3500.ToString("N0", CultureInfo.CurrentCulture)
        }.Any(name => rest.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every text of the view models, but for the speeds someone chose, what the laptop itself
    /// reports as its fan speed, which names nobody, and the key of an emergency, which is neither
    /// drawn nor spoken.
    /// </summary>
    private static IEnumerable<(string Place, string Text)> Texts(Bench bench)
    {
        foreach ((string name, object model) in new (string, object)[]
        {
            ("Shell", bench.Shell), ("Compact", bench.Compact),
            ("Fans", bench.Shell.FansThermal), ("Performance", bench.Shell.Performance),
            ("Monitoring", bench.Shell.Monitoring)
        })
        {
            foreach (PropertyInfo property in model.GetType().GetProperties()
                .Where(item => item.PropertyType == typeof(string) &&
                    item.GetIndexParameters().Length == 0 &&
                    item.Name is not ("CoolingLine" or
                        nameof(ShellViewModel.EmergencySubject))))
            {
                if (property.GetValue(model) is string text)
                {
                    yield return ($"{name}.{property.Name}", text);
                }
            }
        }

        yield return ("Chart", bench.Shell.Monitoring.FanTarget.Series[0].LatestText);
        bench.Shell.Diagnostics.Refresh();
        foreach (DiagnosticItem item in bench.Shell.Diagnostics.Runtime.Items
            .Concat(bench.Shell.Diagnostics.Groups
                .Single(group => group.Title == "Cooling and performance").Items)
            .Where(item => item.Label != "Reported fan state"))
        {
            yield return ($"Diagnostics, {item.Label}", $"{item.Value} {item.Detail}");
        }
    }

    [TestMethod]
    public async Task AChangeFromOutsideReachesTheLineWithTheNextLook()
    {
        using Bench bench = await Bench.InAsync("firmware");
        Set(bench.Client, "Stopped", null, 0, "Auto", "Manual");
        await bench.PollFor(10.5);
        Assert.AreEqual(PressFirmware, bench.Shell.FirstLine.Message.FullText);

        Set(bench.Client, "Running", "Thermal/default", 3400, "Manual", "Manual");
        await bench.PollFor(0.5);
        Assert.AreEqual(Dynamic, bench.Shell.FirstLine.Message.FullText);
    }

    [TestMethod]
    public async Task UntilTheFansWereReadItSaysThatItIsReading()
    {
        const string reading = "Reading who controls the fans.";
        using Bench bench = await Bench.InAsync("dynamic");

        // Dynamic has just stopped, and nobody has looked at the fans since.
        Set(bench.Client, "Stopped", null, 0, "Auto", "Auto");
        bench.Shell.Connection.AcceptCommandStatus(
            bench.Client.Complete(bench.Client.Status));
        Assert.AreEqual(reading, bench.Shell.FirstLine.Message.FullText);
        await bench.PollFor(0.5);
        Assert.AreEqual(Laptop, bench.Shell.FirstLine.Message.FullText);

        // Open again after an hour: the old answer counts for nothing, and a new one is due.
        bench.Shell.Connection.SetWindowOnScreen(false);
        bench.Advance(3600);
        bench.Shell.Connection.AcceptCommandStatus(
            bench.Client.Complete(bench.Client.Status));
        Assert.AreEqual(NotRead, FirstLineMessage.For(bench.Shell.Connection).FullText);
        bench.Shell.Connection.SetWindowOnScreen(true);
        Assert.AreEqual(reading, bench.Shell.FirstLine.Message.FullText);
        await bench.PollFor(0.5);
        Assert.AreEqual(Laptop, bench.Shell.FirstLine.Message.FullText);
    }

    [TestMethod]
    public async Task WithAnOlderServiceAFixedKeepsItsWordsUntilTheFansWereRead()
    {
        using Bench bench = await Bench.InAsync("fixed", isOldService: true);
        bench.Shell.Connection.SetWindowOnScreen(false);
        bench.Advance(3600);
        bench.Shell.Connection.AcceptCommandStatus(
            bench.Client.Complete(bench.Client.Status));
        bench.Shell.Connection.SetWindowOnScreen(true);

        StringAssert.StartsWith(
            bench.Shell.FirstLine.Message.FullText,
            $"Fixed {Display.Rpm(3500)}. Not watching temperature.");
        Assert.AreEqual(StatusTone.Warning, bench.Shell.FirstLine.Tone);
    }

    [DataTestMethod]
    [DataRow("dynamic", Dynamic)]
    [DataRow("fault, stop again", FaultStopCanEnd)]
    public async Task AChangeBeingAppliedIsSaidWithoutHidingWhoHasTheFans(string state, string words)
    {
        using Bench bench = await Bench.InAsync(state);
        FirstLineViewModel line = bench.Shell.FirstLine;
        Assert.AreEqual(string.Empty, line.Note);
        bench.Client.CommandGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsTrue(line.StopCommand.CanExecute(null));
        line.StopCommand.Execute(null);
        Assert.AreEqual("A change is still being applied.", line.Note);
        Assert.AreEqual(words, line.Message.FullText);
        Assert.IsTrue(line.HasButton);
        Assert.IsFalse(line.StopCommand.CanExecute(null));

        bench.Client.CommandGate.SetResult();
        await UiTestWait.UntilAsync(() => !line.StopCommand.IsRunning && line.Note == string.Empty);
        Assert.AreEqual(1, bench.Client.StopThermalRequestCount);
    }

    [DataTestMethod]
    [DataRow("dynamic", Dynamic)]
    [DataRow("fault, stop again", FaultStopCanEnd)]
    [DataRow("emergency", TooHot)]
    public async Task ReadingsThatAreTooOldAreSaidWithoutHidingWhoHasTheFans(
        string state,
        string words)
    {
        using Bench bench = await Bench.InAsync(state);
        bench.OldReadings = true;
        await bench.PollFor(5);

        Assert.AreEqual(
            "The temperature readings are too old to rely on.",
            bench.Shell.FirstLine.Note);
        Assert.AreEqual(StatusTone.Warning, bench.Shell.FirstLine.NoteTone);
        Assert.AreEqual(words, bench.Shell.FirstLine.Message.FullText);
    }

    [TestMethod]
    public async Task WhileTheServiceIsStillStartingItOnlyConnects()
    {
        var client = new FakeRuntimeUiClient { IsOnline = false };
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            startupGracePeriod: TimeSpan.FromMinutes(5));
        connection.Start();
        await connection.PollOnceAsync(CancellationToken.None);

        FirstLineMessage line = FirstLineMessage.For(connection);
        Assert.AreEqual("Connecting to the BladeControl service.", line.FullText);
        Assert.AreEqual(FirstLineButton.None, line.Button);
        Assert.IsNull(line.Sign);
    }

    [TestMethod]
    public async Task AnAttemptToConnectAgainDoesNotHideTheTrouble()
    {
        using Bench bench = await Bench.InAsync("lost after an emergency");
        FirstLineViewModel line = bench.Shell.FirstLine;
        bench.Client.StatusGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        line.ReconnectCommand.Execute(null);

        Assert.AreEqual(Lost + " " + LastEmergency, line.Message.FullText);
        Assert.AreEqual("Trying to connect again.", line.Note);
        Assert.IsTrue(line.ShowsReconnect);

        bench.Client.StatusGate.SetResult();
        bench.Client.StatusGate = null;
        await UiTestWait.UntilAsync(
            () => !line.ReconnectCommand.IsRunning && line.Note == string.Empty);
        Assert.AreEqual(Lost + " " + LastEmergency, line.Message.FullText);
    }

    /// <summary>One text on screen, for a screen reader and in Windows' own message.</summary>
    [DataTestMethod]
    [DataRow("emergency")]
    [DataRow("emergency, unconfirmed")]
    [DataRow("fault, stop again")]
    [DataRow("fault")]
    [DataRow("fault after fixed")]
    [DataRow("lost")]
    [DataRow("lost after an emergency")]
    public async Task WhatIsSpokenAndWhatWindowsShowsAreTheWordsOfTheLine(string state)
    {
        using Bench bench = await Bench.InAsync(state, isOldService: state == "fault after fixed");
        string words = bench.Shell.FirstLine.Message.FullText;
        Assert.AreEqual(words, bench.Shell.EmergencyAnnouncement);
        Assert.AreEqual(words, bench.Compact.EmergencyAnnouncement);
        Assert.AreEqual(
            !state.StartsWith("lost", StringComparison.Ordinal),
            bench.Shell.EmergencySubject is not null,
            "Only an emergency or a fault is spoken once however its words change.");

        TroubleNotice? notice = TroubleNotice.For(bench.Shell.Connection);
        if (state.StartsWith("lost", StringComparison.Ordinal))
        {
            Assert.IsNull(notice, "Windows is told of emergencies and faults only.");
            return;
        }

        StringAssert.StartsWith(words, $"{notice!.Title} {notice.Text}");
        Assert.IsTrue(notice.Text.Length <= 255, $"{notice.Text.Length}: {notice.Text}");
        Assert.AreEqual(
            state == "fault after fixed",
            notice.Text.Contains("A Fixed speed may still be on.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AStopThatFailedIsExplainedOnEveryPage()
    {
        using Bench bench = await Bench.InAsync("dynamic");
        bench.Client.RejectCommandsWith = "The laptop did not answer.";
        bench.Shell.SelectedPage = bench.Shell.Monitoring;
        bench.Shell.FirstLine.StopCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !bench.Shell.FirstLine.StopCommand.IsRunning);

        foreach (PageViewModel page in bench.Shell.Pages)
        {
            bench.Shell.SelectedPage = page;
            Assert.AreEqual(
                "Dynamic did not stop. Dynamic is running. The laptop did not answer.",
                bench.Compact.OperationMessage,
                page.Key);
            Assert.IsTrue(bench.Compact.HasOperationReason, "It is longer than the panel's line.");
        }
    }

    private static void Set(
        FakeRuntimeUiClient client,
        string state,
        string? profile,
        int speed,
        string fan1,
        string fan2)
    {
        client.Status = RuntimeUiSampleData.Status(
            state: state,
            currentProfile: profile,
            effectiveFanTargetRpm: speed == 0 ? null : speed,
            emergencyStatus: state == "EmergencyHandoff"
                ? $"Emergency handoff to Balanced + Auto completed: {Heat}"
                : null);
        RuntimeModeDto mode = client.PerformanceState.Mode with
        {
            Zone1FanMode = fan1,
            Zone2FanMode = fan2
        };
        client.PerformanceState = client.PerformanceState with
        {
            Mode = mode,
            Fan1Rpm = speed,
            Fan2Rpm = speed
        };
        client.FanState = new FanStateDto(mode, speed, speed);
    }

    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench()
        {
            var connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                now: Now);
            connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Compact = new CompactControlViewModel(Shell);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Compact { get; }

        internal bool OldReadings { get; set; }

        internal static async Task<Bench> InAsync(string state, bool isOldService = false)
        {
            var bench = new Bench();
            bench.Client.IsOldService = isOldService;
            string[] parts = state.Split(", ");
            switch (parts[0])
            {
                case "fixed without a speed":
                    Set(bench.Client, "Stopped", "Fan/Fixed", 0, "Manual", "Manual");
                    break;
                case "fixed":
                case "fault after fixed":
                case "lost after fixed":
                    Set(
                        bench.Client,
                        "Stopped",
                        "Fan/Fixed",
                        3500,
                        state == "fixed, fan 1 in Auto" ? "Auto" : "Manual",
                        state == "fixed, fan 2 in Auto" ? "Auto" : "Manual");
                    break;
                case "dynamic":
                    Set(bench.Client, "Running", "Thermal/default", 3400, "Manual", "Manual");
                    break;
                case "one fan in Manual":
                    Set(bench.Client, "Stopped", null, 0, "Auto", "Manual");
                    break;
                case "both fans in Manual":
                    Set(bench.Client, "Stopped", null, 0, "Manual", "Manual");
                    break;
            }

            await bench.PollFor(1);
            string? then = parts[0] switch
            {
                "starting" => "Starting",
                "stopping" => "Stopping",
                "unknown state" => "Odd",
                "emergency" or "lost after an emergency" => "EmergencyHandoff",
                "fault" or "fault after fixed" or "lost after a fault" => "Faulted",
                _ => null
            };
            if (state == "emergency, unconfirmed")
            {
                then = "Faulted";
            }

            if (then is not null)
            {
                bench.Client.Status = RuntimeUiSampleData.Status(
                    state: then,
                    sessionId: parts[0] == "fault" ? Guid.NewGuid() : null,
                    emergencyStatus: parts[0].EndsWith("emergency", StringComparison.Ordinal)
                        ? $"Emergency firmware handoff required: {Heat}"
                        : null,
                    lastFailureReason: then == "Faulted" ? "The fans could not be read back." : null);
                bench.Client.Status = bench.Client.Status with
                {
                    StopWouldHandOver = parts is [_, "stop again"]
                };
                await bench.PollFor(1);
            }

            await bench.Suffer(
                parts[0].StartsWith("lost", StringComparison.Ordinal) ? "offline"
                : parts is [_, "old look"] ? "old look"
                : parts is [_, "no answer"] ? "no answer"
                : parts[0]);
            return bench;
        }

        internal async Task Suffer(string trouble)
        {
            switch (trouble)
            {
                case "old look":
                    // Nobody looks while no window is open.
                    Shell.Connection.SetWindowOnScreen(false);
                    await PollFor(26);
                    break;
                case "failed look":
                    Client.RejectReadsWith = "The laptop did not answer.";
                    await PollFor(26);
                    break;
                case "no answer":
                    // The service hangs. The app notices by the clock, not by an answer.
                    Advance(26);
                    Shell.Connection.SetWindowOnScreen(false);
                    Shell.Connection.SetWindowOnScreen(true);
                    break;
                case "offline":
                    Client.IsOnline = false;
                    await PollFor(1);
                    break;
            }
        }

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                if (!OldReadings)
                {
                    Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                }

                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        public void Dispose()
        {
            // A test that fails while something is held must not end the whole run with it.
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            _ = SpinWait.SpinUntil(
                () => !Shell.FansThermal.StopDynamicCommand.IsRunning &&
                    !Shell.ReconnectCommand.IsRunning,
                TimeSpan.FromSeconds(3));
            Compact.Dispose();
            Shell.Dispose();
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
