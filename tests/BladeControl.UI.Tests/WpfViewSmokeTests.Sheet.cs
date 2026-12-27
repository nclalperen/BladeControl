using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BladeControl.Runtime;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Tests;

/// <summary>The one long sheet beside the panel, in the real full window.</summary>
public sealed partial class WpfViewSmokeTests
{
    private const string Heat =
        "Emergency firmware handoff required: CPU Package temperature reached 100.0 C, at or " +
        "above the 100 C immediate limit.";

    private static readonly (double Width, double Height) Smallest =
        (FullWindowPlacement.SmallestWidth, FullWindowPlacement.SmallestHeight);

    private static readonly string[] Restart =
        ["Save your work.", "Open Start, then Power.", "Choose Restart, not Shut down."];

    [TestMethod]
    public void EveryWordAndBothButtonsOfThePanelBringTheirPlaceIntoView() => AssertPassed("Places");

    [TestMethod]
    public void WhatToDoStandsBesideEveryTroubleAndNamesStopOnlyWhereItCouldHelp() =>
        AssertPassed("What to do");

    [TestMethod]
    public void TheCurveAndAllFourChartsAreInViewWithoutScrolling() => AssertPassed("One view");

    [TestMethod]
    public void AChartOutOfViewDoesNotDrawAndShowsTheNewestReadingsOnceItIsBack() =>
        AssertPassed("Rest");

    [TestMethod]
    public void DiagnosticsIsReadAgainWhenItComesIntoView() => AssertPassed("Read again");

    [TestMethod]
    public void OnDiagnosticsNoLineEndsBetweenANumberAndItsUnit() => AssertPassed("Units");

    [TestMethod]
    public void EveryEventShowsItsDayAndTimeOnOneLineAndItsButtonNamesThem() => AssertPassed("Event days");

    [TestMethod]
    public void TheChartsAndTheEventsSayWhatTheAppKeepsAndNoMore() => AssertPassed("Record words");

    [TestMethod]
    public void TheWheelMovesTheSheetOnceTheEventsAreAtTheirEnd() => AssertPassed("Wheel");

    [TestMethod]
    public void TheWheelScrollsTheSheetAndNeverChangesAClosedDropDown() => AssertPassed("Drop-downs");

    [TestMethod]
    public void SettingsSaysWhichVersionTheAppAndTheServiceAre() => AssertPassed("About");

    [TestMethod]
    public void SettingsSaysWhatClosingDoesWithAndWithoutTheTick() => AssertPassed("Closing");

    [TestMethod]
    public void TheRecordCardStandsBeforeAboutAndDoesWhatItSays() => AssertPassed("Record card");

    private static void AssertSettingsSaysWhatClosingDoes() => InTheFullWindow(
        new FakeRuntimeUiClient(),
        (full, _) =>
        {
            CheckBox box = AllDescendants(View<SettingsView>(full)).OfType<CheckBox>()
                .Single(item => Equals(item.Content, "Close to notification area"));
            string words = "Ticked: closing this window hides it and opens the small panel, and " +
                "BladeControl stays in the notification area. Not ticked: closing it exits " +
                "BladeControl. The BladeControl service runs on in either case.";
            foreach (bool ticked in new[] { true, false })
            {
                box.IsChecked = ticked;
                Settle(full);
                Assert.IsTrue(AllDescendants(View<SettingsView>(full)).OfType<TextBlock>()
                    .Any(text => text.IsVisible && text.Text == words));
                Assert.IsNull(box.ToolTip, "It would say the same another way.");
            }
        },
        Smallest);

    private static void AssertSettingsSaysWhichVersionItIs()
    {
        const string app = "BladeControl 0.1.8-test";
        const string another = "The service is another version: 0.1.7. Restart Windows. If this stays, " +
            "install BladeControl again.";
        const string result = "Diagnostics copied to the clipboard.";
        var fake = new FakeRuntimeUiClient();
        fake.Status = fake.Status with { RuntimeBuild = "0.1.7+b" };
        InTheFullWindow(fake, (full, shell) =>
        {
            ScrollViewer sheet = SheetOf(full);
            sheet.ScrollToEnd();
            Settle(full);
            SettingsView view = View<SettingsView>(full);
            Button button = AllDescendants(view).OfType<Button>()
                .Single(item => Equals(item.Content, "Copy diagnostics"));
            Button onDiagnostics = AllDescendants(View<DiagnosticsView>(full)).OfType<Button>()
                .Single(item => Equals(item.Content, "Copy diagnostics"));
            Assert.AreSame(onDiagnostics.Command, button.Command);

            // In the order in which a screen reader comes to them.
            string[] read = [.. ReadOut(UIElementAutomationPeer.CreatePeerForElement(view)!)
                .SkipWhile(name => name != "ABOUT")];
            CollectionAssert.AreEqual(new[] { "ABOUT", app, another, "Copy diagnostics" }, read);
            Assert.AreEqual(
                ((SolidColorBrush)Application.Current.FindResource("WarningTextBrush")).Color,
                ((SolidColorBrush)Text(another).Foreground).Color);

            double before = TopIn(sheet, button);
            button.Command.Execute(button.CommandParameter);
            Settle(full);
            Assert.AreEqual(before, TopIn(sheet, button), 0.5, "The button moved.");
            TextBlock said = Text(result);
            Assert.IsTrue(TopIn(sheet, said) >= before - 1, "It is above the button.");
            Assert.IsTrue(
                TopIn(sheet, said) + said.ActualHeight <= before + button.ActualHeight + 1,
                "It is below the button.");
            Assert.IsFalse(
                AllDescendants(View<DiagnosticsView>(full)).OfType<TextBlock>()
                    .Any(text => text.IsVisible && text.Text == result));

            TextBlock Text(string words) => AllDescendants(view).OfType<TextBlock>()
                .Single(text => text.IsVisible && text.Text == words);
        }, Smallest, new AppVersion("0.1.8-test+a"));
    }

    private static void AssertTheRecordCardDoesWhatItSays()
    {
        const string refused = "Could not turn the record on. The service is busy.";
        const string first = "When ticked, the service writes down its readings, the orders it gets and " +
            "what it sends to the fans, also while BladeControl is closed. The record also shows when the " +
            "laptop slept and when its screen was on. Every user of this laptop can read it.";
        const string second = "The record is in C:\\ProgramData\\BladeControl, never takes more than 50 MB, " +
            "and can be deleted with administrator rights once it is switched off.";
        var fake = new FakeRuntimeUiClient { RefusesRecordWith = "The service is busy." };
        fake.Status = fake.Status with
        {
            Record = new RecordStatus(true, false, WhyNot: RecordStatus.ForeignFolder)
        };
        const string path = "C:\\Users\\Somebody\\AppData\\Local\\BladeControl\\records\\" +
            "BladeControl record 2026-12-27 002410.txt";
        const string saved =
            "Saved. The path is on the clipboard. Read the file before you share it.";
        const string noTrouble = "No trouble in the record. The file gets up to the last 10 minutes.";
        var folder = new SampleRecordFolder
        {
            Look = new RecordLook(true, null, null, null),
            Saved = new SavedRecord(path, null, null)
        };
        InTheFullWindow(fake, (full, _) =>
        {
            const string state =
                "Not recording: the folder C:\\ProgramData\\BladeControl belongs to somebody else.";
            ScrollViewer sheet = SheetOf(full);
            sheet.ScrollToEnd();
            Settle(full);

            // At this place, and not at the end wherever that will be: WPF would follow it.
            sheet.ScrollToVerticalOffset(sheet.VerticalOffset);
            Settle(full);
            SettingsView view = View<SettingsView>(full);
            CheckBox box = AllDescendants(view).OfType<CheckBox>()
                .Single(item => Equals(item.Content, "Write a record to disk"));
            Button again = AllDescendants(view).OfType<Button>()
                .Single(item => Equals(item.Content, "Try again"));
            AssertReads("Write a record to disk", state, "Try again", first, second);
            Assert.IsNull(box.IsChecked, "It is on and does not write: a dash.");
            Assert.AreEqual(state, AutomationProperties.GetHelpText(box));

            // The refusal comes below the button, so that nothing moves under the finger.
            double before = TopIn(sheet, again);
            again.Command.Execute(null);
            Settle(full);
            AssertReads("Write a record to disk", state, "Try again", refused, first, second);
            Assert.AreEqual(before, TopIn(sheet, again), 0.5, "The button moved.");
            CollectionAssert.AreEqual(new[] { true }, fake.RecordRequests);

            // A press on the dash turns it off, and one on the empty box turns it on.
            fake.RefusesRecordWith = null;
            Toggle();
            CollectionAssert.AreEqual(new[] { true, false }, fake.RecordRequests);
            Assert.AreEqual(false, box.IsChecked);
            Assert.IsFalse(again.IsVisible);
            AssertReads("Write a record to disk", "Off.", first, second);

            // The box follows the service and not the press.
            fake.RefusesRecordWith = "The service is busy.";
            Toggle();
            Assert.AreEqual(false, box.IsChecked, "It was refused.");
            AssertReads("Write a record to disk", "Off.", refused, first, second);
            fake.RefusesRecordWith = null;
            fake.RecordWhenOn = new RecordStatus(true, false);
            Toggle();
            CollectionAssert.AreEqual(new[] { true, false, true, true }, fake.RecordRequests);
            Assert.IsNull(box.IsChecked, "Nothing is on the disk yet.");
            AssertReads("Write a record to disk", "Turning on…", first, second);

            // The result comes below the button too.
            Button save = AllDescendants(view).OfType<Button>()
                .Single(item => Equals(item.Content, "Save the record"));
            Assert.AreEqual(noTrouble, AutomationProperties.GetHelpText(save));
            Assert.IsTrue(save.IsEnabled);
            sheet.ScrollToVerticalOffset(sheet.VerticalOffset);
            Settle(full);
            before = TopIn(sheet, save);
            save.Command.Execute(null);
            Settle(full);
            Assert.AreEqual(before, TopIn(sheet, save), 0.5, "The button moved.");
            AssertReadsAll(
                "Write a record to disk",
                "Turning on…",
                first,
                second,
                "Save the record",
                noTrouble,
                saved,
                path);
            Assert.AreEqual(4, fake.RecordRequests.Count, "Saving asks the service nothing.");

            // A path without a space in reach is broken into lines too, so nothing is cut off.
            TextBlock where = AllDescendants(view).OfType<TextBlock>().Single(text => text.Text == path);
            Assert.AreEqual(TextWrapping.Wrap, where.TextWrapping);

            void AssertReads(params string[] names) =>
                AssertReadsAll([.. names, "Save the record", noTrouble]);

            void AssertReadsAll(params string[] names) => CollectionAssert.AreEqual(
                names,
                ReadOut(UIElementAutomationPeer.CreatePeerForElement(view)!)
                    .SkipWhile(name => name != "RECORD").Skip(1)
                    .TakeWhile(name => name != "ABOUT")
                    .ToArray());

            // As a screen reader presses it, which goes the way of a click.
            void Toggle()
            {
                ((IToggleProvider)new CheckBoxAutomationPeer(box)).Toggle();
                Settle(full);
            }
        }, Smallest, folder: folder);
    }

    /// <summary>What a screen reader comes to, one after the other.</summary>
    private static IEnumerable<string> ReadOut(AutomationPeer peer)
    {
        if (peer.IsControlElement() && peer.GetName() is { Length: > 0 } name)
        {
            yield return name;
        }

        // Not into a button: its words are its name.
        if (peer is ButtonAutomationPeer or ComboBoxAutomationPeer or CheckBoxAutomationPeer)
        {
            yield break;
        }

        foreach (string nested in (peer.GetChildren() ?? []).SelectMany(ReadOut))
        {
            yield return nested;
        }
    }

    private static void AssertEveryWordBringsItsPlaceIntoView() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            ScrollViewer sheet = SheetOf(full);
            FrameworkElement[] places =
            [
                View<FansThermalView>(full), View<MonitoringView>(full), View<DiagnosticsView>(full),
                View<SettingsView>(full)
            ];
            ListBox words = AllDescendants(full).OfType<ListBox>()
                .Single(item => NameOf(item) == "Pages");
            ListBoxItem[] items = [.. AllDescendants(words).OfType<ListBoxItem>()];
            FrameworkElement[] still =
            [
                words, AllDescendants(full).OfType<FirstLineView>().Single(),
                AllDescendants(full).OfType<PanelView>().Single()
            ];
            Point[] before = [.. still.Select(item => item.TranslatePoint(new Point(0, 0), full))];

            for (int index = 0; index < items.Length; index++)
            {
                items[index].IsSelected = true;
                Look("chosen");

                // The word that is marked already leads back too, with the keyboard and the mouse.
                sheet.ScrollToVerticalOffset(sheet.VerticalOffset + 40);
                Settle(full);
                Press(items[index], Key.Enter);
                Look("Enter");

                ScrollAwayFrom(index);
                Click(items[index]);
                Look("clicked");

                void Look(string how)
                {
                    Settle(full);
                    string what = $"{shell.Pages[index].Key}, {how}";
                    Assert.AreSame(shell.Pages[index], shell.SelectedPage, what);
                    Assert.IsTrue(items[index].IsSelected, $"{what}: the word is not marked");
                    AssertInView(sheet, places[index], what);
                    CollectionAssert.AreEqual(
                        before,
                        still.Select(item => item.TranslatePoint(new Point(0, 0), full)).ToArray(),
                        $"{what}: something beside the sheet moved");
                }
            }

            foreach ((string button, int index) in new[] { ("Diagnostics", 2), ("Settings", 3) })
            {
                ScrollAwayFrom(index);
                Click(full, button);
                Settle(full);
                AssertInView(sheet, places[index], button);

                // Pressed again, although it is the one that is marked.
                sheet.ScrollToVerticalOffset(Math.Max(0, sheet.VerticalOffset - 90));
                Settle(full);
                Click(full, button);
                Settle(full);
                AssertInView(sheet, places[index], $"{button}, again");
            }

            // The marked word follows the scrolling.
            sheet.ScrollToTop();
            Settle(full);
            Assert.AreSame(shell.FansThermal, shell.SelectedPage);
            sheet.ScrollToEnd();
            Settle(full);
            Assert.AreSame(shell.Settings, shell.SelectedPage);

            void ScrollAwayFrom(int index)
            {
                if (index < 2)
                {
                    sheet.ScrollToEnd();
                }
                else
                {
                    sheet.ScrollToTop();
                }

                Settle(full);
                Assert.AreNotSame(shell.Pages[index], shell.SelectedPage);
            }
        }, Smallest);

    private static void AssertWhatToDoIsSaidInEveryTrouble()
    {
        const string dynamicStop = "Stop Dynamic";
        const string fixedStop = "Stop Fixed";
        const string unseenStop = "Stop fan control";
        string[] stop =
        [
            "Press Stop Dynamic.",
            "If the red stays: save your work and restart Windows.",
            "Choose Restart, not Shut down."
        ];
        string[] stopFixed = ["Press Stop Fixed.", .. stop[1..]];
        string[] lost = ["Press Reconnect.", "If that does not help, restart Windows."];
        const string asksOnceMore =
            "Stop fan control asks the laptop once more to take the fans. It does not replace the restart.";
        const string reason = "Diagnostics has the technical reason.";
        foreach ((string state, string? emergency, bool stops, bool online, string[]? steps, string? note, string? button) in
            new (string, string?, bool, bool, string[]?, string?, string?)[]
            {
                ("Stopped", null, false, true, null, null, null),
                ("Running", null, true, true, null, null, dynamicStop),
                ("Starting", null, false, true, null, null, null),
                ("Stopping", null, false, true, null, null, null),
                ("EmergencyHandoff", Heat, false, true, Restart, null, unseenStop),
                ("EmergencyHandoff", Heat, true, true, Restart, null, unseenStop),
                ("Faulted", null, true, true, stop, null, dynamicStop),
                ("Faulted", null, true, true, stopFixed, null, fixedStop),
                ("Faulted", Heat, true, true, Restart, asksOnceMore, unseenStop),
                ("Faulted", null, false, true, Restart, null, dynamicStop),
                ("Faulted", null, false, true, Restart, null, fixedStop),
                ("Faulted", Heat, false, true, Restart, null, unseenStop),
                ("Stopped", null, false, false, lost, reason, null),
                ("Running", null, true, false, lost, reason, null),
                ("Faulted", null, true, false, lost, reason, null),
                ("EmergencyHandoff", Heat, false, false, lost, reason, null)
            })
        {
            string what = $"{state}, {(emergency is null ? "no " : "")}emergency, " +
                $"Stop {(stops ? "would" : "would not")} hand over, {(online ? "online" : "lost")}, {button}";
            var fake = new FakeRuntimeUiClient
            {
                // Without a session since its start, the service can only have ended a Fixed.
                Status = RuntimeUiSampleData.Status(
                    state: state,
                    sessionId: button == fixedStop ? null : Guid.NewGuid(),
                    emergencyStatus: emergency) with
                {
                    StopWouldHandOver = stops
                }
            };
            InTheFullWindow(fake, (full, shell) =>
            {
                fake.IsOnline = online;
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                Settle(full);

                FrameworkElement curve = View<FansThermalView>(full);
                FrameworkElement charts = View<MonitoringView>(full);
                Assert.AreEqual(
                    steps is not null,
                    TopIn(full, charts) < TopIn(full, curve),
                    $"{what}: which one comes first");

                // What a screen reader calls the button, which is also what stands on it in a fault.
                string[] stopButtons = [.. AllDescendants(full).OfType<Button>()
                    .Where(item => item.IsVisible && item.Command == shell.FirstLine.StopCommand)
                    .Select(item => UIElementAutomationPeer.CreatePeerForElement(item)!.GetName())];
                CollectionAssert.AreEqual(
                    button is null ? Array.Empty<string>() : [button],
                    stopButtons,
                    $"{what}: {string.Join(" | ", stopButtons)}");

                TextBlock? title = AllDescendants(full).OfType<TextBlock>()
                    .SingleOrDefault(text => text is { IsVisible: true, Text: "What to do" });
                Assert.AreEqual(steps is not null, title is not null, $"{what}: is it there");
                if (title is null || steps is null)
                {
                    return;
                }

                Border box = FilledAround(title);
                Assert.IsFalse(IsInAScrollViewer(box), $"{what}: it scrolls away");
                string[] said = [.. AllDescendants(box).OfType<TextBlock>()
                    .Where(text => text.IsVisible)
                    .Select(text => text.Text)];
                CollectionAssert.AreEqual(
                    new[] { "What to do" }
                        .Concat(steps.SelectMany((step, index) => new[] { $"{index + 1}", step }))
                        .Concat(note is null ? [] : [note])
                        .ToArray(),
                    said,
                    $"{what}: {string.Join(" | ", said)}");

                FirstLineView line = AllDescendants(full).OfType<FirstLineView>().Single();
                Border top = FilledAround(AllDescendants(line).OfType<TextBlock>()
                    .First(text => text.IsVisible));
                Assert.AreSame(top.Background, box.Background, $"{what}: the colour");
                Assert.AreEqual(top.ActualHeight, box.ActualHeight, 0.5, $"{what}: the height");
                Assert.AreEqual(TopIn(full, top), TopIn(full, box), 0.5, $"{what}: the place");
            }, Smallest);
        }
    }

    /// <summary>
    /// While Dynamic runs, because the picture has the two rows and the speed above it only then.
    /// </summary>
    private static void AssertTheCurveAndTheChartsAreInViewTogether()
    {
        var fake = new FakeRuntimeUiClient
        {
            Status = RuntimeUiSampleData.Status(
                state: "Running",
                sessionId: Guid.NewGuid(),
                currentProfile: "Thermal/default",
                effectiveFanTargetRpm: 3400,
                telemetry: RuntimeUiSampleData.Telemetry())
        };
        fake.AppendDecision(RuntimeUiSampleData.Decision(), RuntimeUiSampleData.Telemetry());
        InTheFullWindow(fake, (full, shell) =>
        {
            for (int poll = 0; poll < 3; poll++)
            {
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            Settle(full);
            ScrollViewer sheet = SheetOf(full);
            Assert.AreEqual(0, sheet.VerticalOffset);
            FrameworkElement[] parts =
            [
                AllDescendants(full).OfType<CurveChart>().Single(),
                .. AllDescendants(full).OfType<LimitBar>().Where(bar => IsIn<FansThermalView>(bar)),
                .. AllDescendants(full).OfType<TelemetryChart>()
            ];
            Assert.AreEqual(7, parts.Length);
            foreach (FrameworkElement part in parts)
            {
                double top = TopIn(sheet, part);
                Assert.IsTrue(
                    part.IsVisible && top >= 0 && top + part.ActualHeight <= sheet.ViewportHeight,
                    $"{part.GetType().Name} from {top:0} to {top + part.ActualHeight:0} of " +
                        $"{sheet.ViewportHeight:0}");
                Assert.IsFalse(IsAtRest(part), $"{part.GetType().Name} drew nothing.");
            }

            Assert.IsTrue(
                AllDescendants(full).OfType<TelemetryChart>().All(chart => chart.ActualHeight >= 120),
                "They are in view because they are too low to read.");
        }, (FullWindowPlacement.FirstWidth, FullWindowPlacement.FirstHeight));
    }

    private static void AssertChartsOutOfViewRest()
    {
        var fake = new FakeRuntimeUiClient();
        InTheFullWindow(fake, (full, shell) =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ScrollViewer sheet = SheetOf(full);
            TelemetryChart[] charts = [.. AllDescendants(full).OfType<TelemetryChart>()];
            CurveChart curve = AllDescendants(full).OfType<CurveChart>().Single();
            Read(60);
            foreach (PageViewModel page in shell.Pages)
            {
                shell.SelectedPage = page;
                Settle(full);
                Read(61);
                foreach (FrameworkElement chart in charts.Concat<FrameworkElement>([curve]))
                {
                    double top = TopIn(sheet, chart);
                    bool isSeen = top < sheet.ViewportHeight && top + chart.ActualHeight > 0;
                    Assert.AreEqual(
                        !isSeen,
                        IsAtRest(chart),
                        $"{page.Key}: {(chart as TelemetryChart)?.Chart?.Title ?? "the curve"} from " +
                            $"{top:0} of {sheet.ViewportHeight:0}");
                }
            }

            Assert.IsTrue(IsAtRest(charts[0]) && IsAtRest(curve), "At Settings none is in view.");
            Read(87.4);
            Assert.IsTrue(IsAtRest(charts[0]), "A new reading does not wake it.");

            shell.SelectedPage = shell.Monitoring;
            Settle(full);
            Assert.IsFalse(IsAtRest(charts[0]));
            ChartSeriesViewModel cpu = shell.Monitoring.Temperatures.Series[0];
            Assert.AreEqual(87.4, cpu.Series.Latest);
            Assert.IsTrue(
                AllDescendants(full).OfType<TextBlock>()
                    .Any(text => text.IsVisible && text.Text == cpu.LatestText),
                $"\"{cpu.LatestText}\" is not shown.");

            void Read(double cpuTemperature)
            {
                for (int sample = 0; sample < 4; sample++)
                {
                    now += TimeSpan.FromSeconds(0.5);
                    fake.TelemetrySample = RuntimeUiSampleData.Telemetry(
                        cpuTemperature: cpuTemperature,
                        timestamp: now);
                    shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                }

                Settle(full);
            }
        }, Smallest);
    }

    private static void AssertDiagnosticsIsReadAgainWhenItComesIntoView()
    {
        var fake = new FakeRuntimeUiClient();
        InTheFullWindow(fake, (full, shell) =>
        {
            ScrollViewer sheet = SheetOf(full);
            FrameworkElement place = View<DiagnosticsView>(full);
            Assert.IsTrue(TopIn(sheet, place) > sheet.ViewportHeight, "It is in view at the start.");
            fake.Status = fake.Status with { RuntimeBuild = "9.9.9+new" };
            shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            Settle(full);
            Assert.IsFalse(Says(), "It rests while nobody sees it.");

            // By the wheel or the bar, not by its word.
            sheet.ScrollToVerticalOffset(TopIn(sheet, place) - 200);
            Settle(full);
            Assert.IsTrue(Says());

            bool Says() => AllDescendants(place).OfType<TextBlock>()
                .Any(text => text.Text == "9.9.9+new");
        }, Smallest);
    }

    /// <summary>Shown with a space that does not break. The copy keeps the ordinary one.</summary>
    private static void AssertANumberKeepsItsUnit()
    {
        var fake = new FakeRuntimeUiClient();
        const string heat = "CPU Package temperature reached 100.0 C, at or above the 100 C limit.";
        fake.Append("EmergencyHandoff", heat);
        InTheFullWindow(fake, (full, shell) =>
        {
            for (int poll = 0; poll < 2; poll++)
            {
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            shell.SelectedPage = shell.Diagnostics;
            Settle(full);
            string[] shown = [.. AllDescendants(View<DiagnosticsView>(full)).OfType<TextBlock>()
                .Select(text => text.Text)];
            CollectionAssert.Contains(
                shown,
                "max operating 87\u00A0C, hardware slowdown 89\u00A0C, hardware shutdown 92\u00A0C");
            CollectionAssert.Contains(
                shown,
                "CPU Package temperature reached 100.0\u00A0C, at or above the 100\u00A0C limit.");
            string[] split = [.. shown.Where(text => NumberAndUnit().IsMatch(text))];
            Assert.AreEqual(0, split.Length, string.Join(Environment.NewLine, split));

            string copied = shell.Diagnostics.BuildDiagnosticsText();
            StringAssert.Contains(copied, "hardware slowdown 89 C,");
            StringAssert.Contains(copied, heat);
            Assert.IsFalse(copied.Contains('\u00A0'), "The copy has a space that does not break.");
        }, Smallest);
    }

    /// <summary>The keyboard stops at the button of a line, so its name has to tell the days apart too.</summary>
    private static void AssertEveryEventShowsItsDay() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            for (int poll = 0; poll < 2; poll++)
            {
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            shell.SelectedPage = shell.Diagnostics;
            Settle(full);
            ListBox events = AllDescendants(full).OfType<ListBox>()
                .Single(item => NameOf(item) == "Runtime events");
            ToggleButton[] lines = [.. AllDescendants(events).OfType<ToggleButton>()];
            Assert.IsTrue(lines.Length > 0, "There is no event.");
            foreach (ToggleButton line in lines)
            {
                var item = (RuntimeEventViewModel)line.DataContext;
                string when = item.Time.LocalDateTime.ToString("d MMM, HH:mm:ss.fff", CultureInfo.CurrentCulture);
                Assert.AreEqual($"{when}, {item.Kind}. {item.Message}", NameOf(line));

                TextBlock shown = AllDescendants(line).OfType<TextBlock>().First();
                Assert.AreEqual(when, shown.Text);

                // What it asked for: its place is as high as the message beside it.
                Assert.IsTrue(shown.DesiredSize.Height < shown.FontSize * 2, $"\"{when}\" is broken in two.");
                Assert.IsNull(LayoutInformation.GetLayoutClip(shown), $"\"{when}\" is cut off.");
            }
        }, Smallest);

    /// <summary>What a button says is what it empties: the app's own copy, and nothing of the service.</summary>
    private static void AssertTheChartsAndTheEventsSayWhatTheAppKeeps() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            shell.SelectedPage = shell.Diagnostics;
            shell.Diagnostics.AppendEvents([], gapDetected: true);
            Settle(full);

            AssertSays(shell.Monitoring.ClearCommand, "Clear charts");
            AssertSays(shell.Diagnostics.ClearEventsCommand, "Clear all events here");
            string[] shown = [.. AllDescendants(full).OfType<TextBlock>()
                .Where(item => item.IsVisible)
                .Select(item => item.Text)];
            CollectionAssert.Contains(
                shown,
                "Events are missing from this list, or the service started anew.");
            CollectionAssert.Contains(shown, shell.Diagnostics.EventSummary);

            void AssertSays(ICommand command, string words)
            {
                Button button = AllDescendants(full).OfType<Button>()
                    .Single(item => item.Command == command);
                Assert.IsTrue(button.IsVisible, words);
                Assert.AreEqual(words, button.Content);
                Assert.AreEqual(words, NameOf(button));
                Assert.IsNull(LayoutInformation.GetLayoutClip(button), $"\"{words}\" is cut off.");
            }
        }, Smallest);

    [GeneratedRegex(@"\d (°?C|W|%|RPM|ms|s)(?!\w)")]
    private static partial Regex NumberAndUnit();

    private static void AssertTheWheelGoesOnBelowTheEvents() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            for (int poll = 0; poll < 2; poll++)
            {
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            ScrollViewer sheet = SheetOf(full);
            ListBox events = AllDescendants(full).OfType<ListBox>()
                .Single(item => NameOf(item) == "Runtime events");
            events.BringIntoView();
            Settle(full);
            double before = sheet.VerticalOffset;
            Assert.IsTrue(before > 0);
            var turn = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            };
            events.RaiseEvent(turn);
            if (!turn.Handled)
            {
                events.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                {
                    RoutedEvent = UIElement.MouseWheelEvent
                });
            }

            Settle(full);
            Assert.IsTrue(sheet.VerticalOffset < before, "The sheet stands still.");
        }, Smallest);

    /// <summary>
    /// WPF changes a closed drop-down with the wheel only while it has the keyboard focus, as it does
    /// after something was chosen in it.
    /// </summary>
    private static void AssertTheWheelNeverChangesAClosedDropDown()
    {
        var fake = new FakeRuntimeUiClient();
        fake.Append("SessionStarted", "Dynamic started.");
        fake.Append("SessionStopped", "Dynamic stopped.");
        InTheFullWindow(fake, (full, shell) =>
        {
            for (int poll = 0; poll < 2; poll++)
            {
                shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            Settle(full);
            ScrollViewer sheet = SheetOf(full);
            ComboBox[] boxes = [.. AllDescendants(sheet).OfType<ComboBox>()];
            CollectionAssert.AreEquivalent(
                new[] { "Show events of kind", "Launch mode", "Compact close" },
                boxes.Select(NameOf).ToArray());
            full.Activate();
            foreach (ComboBox box in boxes)
            {
                string name = NameOf(box);
                Assert.IsTrue(box.Items.Count > 1, $"{name}: there is nothing to change to.");
                foreach ((int turn, int chosen) in new[] { (120, box.Items.Count - 1), (-120, 0) })
                {
                    box.SelectedIndex = chosen;
                    box.BringIntoView();
                    Settle(full);
                    _ = Keyboard.Focus(box);
                    Settle(full);
                    Assert.IsTrue(box.IsKeyboardFocusWithin, $"{name}: without the focus this proves nothing.");
                    if (turn < 0)
                    {
                        // Room to go down, also for a box near the end of the sheet.
                        sheet.ScrollToVerticalOffset(sheet.VerticalOffset - 150);
                        Settle(full);
                    }

                    double before = sheet.VerticalOffset;
                    Turn(box, turn);
                    Settle(full);
                    Assert.AreEqual(chosen, box.SelectedIndex, $"{name}: the wheel changed the choice.");
                    Assert.AreEqual(
                        Math.Sign(-turn),
                        Math.Sign(sheet.VerticalOffset - before),
                        $"{name}: the sheet went from {before:0} to {sheet.VerticalOffset:0}");
                }

                // The keyboard still changes it.
                Arrow(box, Key.Down, 1);
                Arrow(box, Key.Up, 0);

                // Open, the wheel belongs to its list.
                box.IsDropDownOpen = true;
                Settle(full);
                double still = sheet.VerticalOffset;
                Turn(box, -120);
                Settle(full);
                Assert.IsTrue(box.IsDropDownOpen, $"{name}: the wheel closed it.");
                Assert.AreEqual(0, box.SelectedIndex, $"{name}: changed while open");
                Assert.AreEqual(still, sheet.VerticalOffset, $"{name}: the sheet moved under the open list.");
                box.IsDropDownOpen = false;
                Settle(full);
            }
        }, Smallest);

        static void Arrow(ComboBox box, Key key, int wanted)
        {
            box.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(box)!,
                Environment.TickCount,
                key)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Assert.AreEqual(wanted, box.SelectedIndex, $"{NameOf(box)}: the key {key}");
        }

        static void Turn(UIElement element, int delta)
        {
            var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            };
            element.RaiseEvent(preview);
            if (!preview.Handled)
            {
                element.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent
                });
            }
        }
    }

    private static T View<T>(Window window)
        where T : FrameworkElement => AllDescendants(window).OfType<T>().Single();

    /// <summary>What scrolls all four places.</summary>
    private static ScrollViewer SheetOf(Window window)
    {
        ScrollViewer[] around = [.. new FrameworkElement[]
        {
            View<FansThermalView>(window), View<MonitoringView>(window), View<DiagnosticsView>(window),
            View<SettingsView>(window)
        }.Select(Around).Distinct()];
        Assert.AreEqual(1, around.Length, "The four places do not scroll together.");
        return around[0];

        static ScrollViewer Around(DependencyObject? element)
        {
            while (element is not (null or ScrollViewer))
            {
                element = VisualTreeHelper.GetParent(element);
            }

            return (ScrollViewer?)element ?? throw new AssertFailedException("It does not scroll.");
        }
    }

    private static double TopIn(UIElement around, UIElement part) =>
        part.TranslatePoint(new Point(0, 0), around).Y;

    /// <summary>
    /// A place that reaches further down than the window begins at its top. One at the very end of the
    /// sheet is whole.
    /// </summary>
    private static void AssertInView(ScrollViewer sheet, FrameworkElement place, string what)
    {
        double top = TopIn(sheet, place);
        bool begins = top >= -1 && top < 40;
        bool isWhole = top >= -1 && top + place.ActualHeight <= sheet.ViewportHeight + 1;
        Assert.IsTrue(
            begins || isWhole,
            $"{what}: from {top:0} to {top + place.ActualHeight:0} of {sheet.ViewportHeight:0}");
    }

    private static bool IsAtRest(UIElement drawing) =>
        VisualTreeHelper.GetDrawing(drawing) is not { Children.Count: > 0 };

    private static Border FilledAround(DependencyObject element)
    {
        DependencyObject? around = element;
        while (around is not (null or Border { Background: not null }))
        {
            around = VisualTreeHelper.GetParent(around);
        }

        return (Border?)around ?? throw new AssertFailedException("No colour is behind it.");
    }

    private static void Press(UIElement element, Key key) => element.RaiseEvent(new KeyEventArgs(
        Keyboard.PrimaryDevice,
        PresentationSource.FromVisual(element)!,
        Environment.TickCount,
        key)
    {
        RoutedEvent = Keyboard.PreviewKeyDownEvent
    });

    private static void Click(UIElement element)
    {
        foreach (RoutedEvent moment in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
        {
            element.RaiseEvent(new MouseButtonEventArgs(
                Mouse.PrimaryDevice,
                Environment.TickCount,
                MouseButton.Left)
            {
                RoutedEvent = moment
            });
        }
    }
}
