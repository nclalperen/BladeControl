using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Screenshots;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class WpfViewSmokeTests
{
    /// <summary>Only one app can exist in a test run, so these tests share one run of it.</summary>
    private static readonly Lazy<Dictionary<string, Exception?>> Run = new(OpenTheApp);

    [TestMethod]
    public void ShellAndEveryPageCreateTheirVisualTreesWithoutBindingFailures() => AssertPassed("Pages");

    /// <summary>
    /// Asks the views, not the view models: a line or a box taken out of a window turns this red.
    /// </summary>
    [TestMethod]
    public void BothWindowsShowTheWarningsOnEveryPageAndWithoutScrolling() =>
        AssertPassed("Warnings");

    [TestMethod]
    public void TheButtonsAtTheBottomOfTheSmallPanelLeadToTheirPages() =>
        AssertPassed("Links");

    [TestMethod]
    public void TheGraphIsBackOnceTheSuccessIsGone() =>
        AssertPassed("Success");

    /// <summary>
    /// A mode, level or fan control on a page as well as in the panel would be a second place that
    /// changes the laptop. Asked in every state in which one of them comes or goes.
    /// </summary>
    [TestMethod]
    public void TheFullWindowHasEveryControlOnceAndInThePanel() => AssertPassed("Once");

    [TestMethod]
    public void TheFourWordsAtTheTopSwitchThePages() => AssertPassed("Words");

    [TestMethod]
    public void LinkFansSetsTheTwoFansApartInTheFullWindowOnly() => AssertPassed("Link fans");

    [TestMethod]
    public void TheButtonsAtTheBottomOfThePanelInTheFullWindowDoWhatTheySay() =>
        AssertPassed("Full links");

    [TestMethod]
    public void TheCurvePageHasThePictureAndOpensTheTable() => AssertPassed("Curve");

    [TestMethod]
    public void TheDotAtTheTopRightHasTheColourOfTheState() => AssertPassed("Dot");

    /// <summary>
    /// By Enter, by Space and by a screen reader, in both windows. The reason can be read beside what
    /// is locked and is its help text.
    /// </summary>
    [TestMethod]
    public void NoChangeOfTheModeLeavesAWindowWhileTheServiceWouldRefuseIt() => AssertPassed("Too warm");

    [TestMethod]
    public void APanelThatIsOpenStaysInItsPlaceWhenItComesToTheFront() => AssertPassed("Front");

    private static void AssertPassed(string part)
    {
        Exception? failure = Run.Value["Start"] ?? Run.Value.GetValueOrDefault(part);
        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(Run.Value.ContainsKey(part), $"{part} did not run.");
    }

    private static void AssertThePanelLeadsToThePages(BladeControl.UI.CompactControlWindow window)
    {
        var asked = new List<string>();
        window.FullWindowRequested += page => asked.Add(page?.Key ?? "the last one");
        foreach (string name in new[] { "Settings", "Diagnostics", "Full window" })
        {
            Click(window, name);
        }

        CollectionAssert.AreEqual(new[] { "Settings", "Diagnostics", "the last one" }, asked);
    }

    private static void Click(Window window, string name)
    {
        Button button = AllDescendants(window).OfType<Button>()
            .Single(item => item.IsVisible && Equals(item.Content, name));
        Assert.IsTrue(button.IsEnabled, $"\"{name}\" is locked.");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        button.Command?.Execute(null);
    }

    /// <summary>A full window over this service, off the screen.</summary>
    private static void InTheFullWindow(
        FakeRuntimeUiClient fake,
        Action<BladeControl.UI.MainWindow, ShellViewModel> look,
        (double Width, double Height)? size = null,
        AppVersion? version = null,
        IRecordFolder? folder = null)
    {
        var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher());
        connection.SetWindowOnScreen(true);
        connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { }, version, folder);
        var full = new BladeControl.UI.MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        full.Show();
        try
        {
            if (size is { } wanted)
            {
                RoomForWindows.Allow(full);
                RoomForWindows.Resize(full, wanted.Width, wanted.Height);
                shell.SetAdvancedVisibility(true);
            }

            Settle(full);
            look(full, shell);
        }
        finally
        {
            full.CloseExplicitly();
        }
    }

    private static void Settle(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static string NameOf(Control control) =>
        System.Windows.Automation.AutomationProperties.GetName(control) is { Length: > 0 } name
            ? name
            : (control as ContentControl)?.Content as string ?? string.Empty;

    private static void AssertEveryControlIsThereOnce()
    {
        string[] always = ["Balanced", "Silent", "Custom", "Firmware", "Fixed", "Dynamic", "Refresh"];
        string[] sometimes =
        [
            "CPU level", "GPU level", "Fan target in RPM", "Fan 1 target in RPM",
            "Fan 2 target in RPM", "Link fans", "Apply", "Apply Fixed", "Undo", "Show levels",
            "Show speed", "Show Dynamic", "Start Dynamic Cooling"
        ];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string state in new[]
        {
            "Firmware", "Custom", "Custom changed", "Fixed chosen", "Dynamic chosen", "Dynamic",
            "nobody known", "Fault", "Offline"
        })
        {
            var fake = new FakeRuntimeUiClient();
            Arrange(fake, state);
            InTheFullWindow(fake, (full, shell) =>
            {
                switch (state)
                {
                    case "Custom changed":
                        Assert.IsTrue(shell.Performance.TrySelectCpuLevel("High"));
                        break;
                    case "Fixed chosen":
                        shell.FansThermal.Mode = CoolingMode.Fixed;
                        break;
                    case "Dynamic chosen":
                        shell.FansThermal.Mode = CoolingMode.DynamicCurve;
                        break;
                }

                foreach (PageViewModel page in shell.Pages)
                {
                    shell.SelectedPage = page;
                    Settle(full);
                    Control[] shown = [.. AllDescendants(full).OfType<Control>()
                        .Where(item => item.IsVisible && NameOf(item).Length > 0)];
                    foreach (string name in always.Concat(sometimes))
                    {
                        Control[] found = [.. shown.Where(item => NameOf(item) == name)];
                        Assert.IsTrue(
                            found.Length == 1 || (found.Length == 0 && sometimes.Contains(name)),
                            $"{state}, {page.Key}: \"{name}\" is there {found.Length} times.");
                        Assert.IsTrue(
                            found.All(item => IsIn<PanelView>(item)),
                            $"{state}, {page.Key}: \"{name}\" is not in the panel.");
                        if (found.Length > 0)
                        {
                            seen.Add(name);
                        }
                    }

                    // The words of the pages that are gone, for the same things.
                    foreach (string name in new[]
                    {
                        "Firmware Auto", "Dynamic Curve", "Use Firmware Auto", "Stop Dynamic Cooling",
                        "Start built-in default", "Apply fixed targets", "Performance mode",
                        "Apply performance policy", "Restore selection"
                    })
                    {
                        Assert.IsFalse(
                            shown.Any(item => NameOf(item) == name),
                            $"{state}, {page.Key}: \"{name}\" is still there.");
                    }

                    int stops = shown.OfType<Button>()
                        .Count(item => NameOf(item).StartsWith("Stop", StringComparison.Ordinal));
                    Assert.AreEqual(
                        state is "Dynamic" or "Fault" ? 1 : 0,
                        stops,
                        $"{state}, {page.Key}: Stop");
                }
            });
        }

        CollectionAssert.AreEquivalent(
            always.Concat(sometimes).Except(
            [
                "Fan 1 target in RPM", "Fan 2 target in RPM", "Show levels", "Show speed", "Show Dynamic"
            ]).ToArray(),
            seen.Except(["Show levels", "Show speed", "Show Dynamic"]).ToArray(),
            "One of them was never seen, so nothing was checked.");
    }

    private static void Arrange(FakeRuntimeUiClient fake, string state)
    {
        switch (state)
        {
            case "Custom" or "Custom changed":
                fake.PerformanceState = fake.PerformanceState with
                {
                    Mode = new RuntimeModeDto("Custom", "Auto", "Custom", "Auto")
                };
                break;
            case "Dynamic":
                fake.Status = RuntimeUiSampleData.Status(
                    state: "Running",
                    sessionId: Guid.NewGuid(),
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400);
                break;
            case "nobody known":
                var mode = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Manual");
                fake.PerformanceState = fake.PerformanceState with { Mode = mode };
                fake.FanState = new FanStateDto(mode, 0, 0);
                break;
            case "Fault":
                fake.Status = RuntimeUiSampleData.Status(
                    state: "Faulted",
                    lastFailureReason: "No answer.");
                break;
            case "Offline":
                fake.IsOnline = false;
                break;
        }
    }

    /// <summary>
    /// It says the same as the words beside it. Those are in <see cref="HonestStatesTests"/>, but the
    /// colour of the dot is only here.
    /// </summary>
    private static void AssertTheDotFollowsTheState()
    {
        foreach ((string state, StatusTone tone) in new[]
        {
            ("Firmware", StatusTone.Neutral),
            ("Dynamic", StatusTone.Good),
            ("nobody known", StatusTone.Warning),
            ("Starting", StatusTone.Warning),
            ("Stopping", StatusTone.Warning),
            ("EmergencyHandoff", StatusTone.Warning),
            ("Fault", StatusTone.Danger),
            ("Lost", StatusTone.Danger)
        })
        {
            var fake = new FakeRuntimeUiClient();
            Arrange(fake, state);
            if (state is "Starting" or "Stopping" or "EmergencyHandoff")
            {
                fake.Status = RuntimeUiSampleData.Status(state: state);
            }

            InTheFullWindow(fake, (full, shell) =>
            {
                if (state == "Lost")
                {
                    fake.IsOnline = false;
                    shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                    Settle(full);
                }

                TextBlock words = AllDescendants(full).OfType<TextBlock>().Single(text =>
                    System.Windows.Data.BindingOperations.GetBinding(text, TextBlock.TextProperty)
                        ?.Path.Path == nameof(ShellViewModel.StateText));
                var dot = AllDescendants(VisualTreeHelper.GetParent(words))
                    .OfType<System.Windows.Shapes.Ellipse>().Single();
                object wanted = new BladeControl.UI.Converters.StatusToneBrushConverter().Convert(
                    tone,
                    typeof(Brush),
                    string.Empty,
                    System.Globalization.CultureInfo.InvariantCulture);
                Assert.AreEqual(wanted.ToString(), dot.Fill.ToString(), $"{state}: {shell.StateText}");
            });
        }
    }

    private static bool IsIn<T>(DependencyObject? element)
    {
        while (element is not (null or T))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    private static void AssertTheCurvePageHasItsPictureAndItsTable()
    {
        foreach (string state in new[] { "Stopped", "Running", "EmergencyHandoff", "Faulted", "Offline" })
        {
            var fake = new FakeRuntimeUiClient();
            fake.Status = RuntimeUiSampleData.Status(state: state == "Offline" ? "Stopped" : state);
            InTheFullWindow(fake, (full, shell) =>
            {
                if (state == "Offline")
                {
                    fake.IsOnline = false;
                    shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                    Settle(full);
                }

                FansThermalView page = AllDescendants(full).OfType<FansThermalView>().Single();
                Assert.IsTrue(
                    AllDescendants(page).OfType<CurveChart>().Single().IsVisible,
                    $"{state}: the picture");
                Assert.AreEqual(
                    state == "Running" ? 2 : 0,
                    AllDescendants(page).OfType<LimitBar>().Count(bar => bar.IsVisible),
                    $"{state}: the rows");
                Assert.IsFalse(
                    AllDescendants(page).OfType<ItemsControl>()
                        .Any(item => NameOf(item) == "Latest readings"),
                    "The chart says its title and its value itself.");

                DataGrid table = AllDescendants(page).OfType<DataGrid>().Single();
                Assert.IsFalse(table.IsVisible, $"{state}: closed at first");
                var button = AllDescendants(page).OfType<System.Windows.Controls.Primitives.ToggleButton>()
                    .Single(item => NameOf(item) == "Curve points");
                Assert.IsTrue(button is { IsEnabled: true, IsTabStop: true }, state);
                button.IsChecked = true;
                Settle(full);
                Assert.IsTrue(table.IsVisible, $"{state}: opened");
                Assert.AreEqual(5, table.Items.Count, state);
                foreach (string name in new[]
                {
                    "Reload", "Copy JSON", "Add point", "Remove selected", "Apply edited curve"
                })
                {
                    Button action = AllDescendants(page).OfType<Button>().Single(item => NameOf(item) == name);
                    Assert.IsTrue(action.IsVisible, $"{state}: {name}");
                    Assert.AreEqual(
                        name != "Apply edited curve" && (name != "Reload" || state != "Offline"),
                        action.IsEnabled,
                        $"{state}: {name}");
                }
            });
        }
    }

    private static void AssertTheWordsSwitchThePages() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            ListBox words = AllDescendants(full).OfType<ListBox>()
                .Single(item => NameOf(item) == "Pages");
            ListBoxItem[] items = [.. AllDescendants(words).OfType<ListBoxItem>()];
            CollectionAssert.AreEqual(
                new[] { "Curve", "Charts", "Diagnostics", "Settings" },
                items.Select(item => AllDescendants(item).OfType<TextBlock>().Single().Text).ToArray());
            double top = items[0].TranslatePoint(new Point(0, 0), full).Y;
            Type[] views =
            [
                typeof(FansThermalView), typeof(MonitoringView), typeof(DiagnosticsView),
                typeof(SettingsView)
            ];
            for (int index = 0; index < items.Length; index++)
            {
                Assert.AreEqual(top, items[index].TranslatePoint(new Point(0, 0), full).Y, 0.5);
                items[index].IsSelected = true;
                Settle(full);
                Assert.AreSame(shell.Pages[index], shell.SelectedPage);
                Assert.IsTrue(
                    AllDescendants(full).Any(item => item.GetType() == views[index]),
                    views[index].Name);
            }
        });

    private static void AssertLinkFansSetsThemApart()
    {
        var fake = new FakeRuntimeUiClient();
        InTheFullWindow(fake, (full, shell) =>
        {
            using var model = new CompactControlViewModel(shell);
            var compact = new BladeControl.UI.CompactControlWindow(model) { ShowActivated = false };
            compact.Show();
            try
            {
                shell.FansThermal.Mode = CoolingMode.Fixed;
                Settle(full);
                Settle(compact);
                Assert.IsFalse(
                    AllDescendants(compact).OfType<CheckBox>().Any(item => item.IsVisible),
                    "The small panel has no such box.");
                CheckBox link = AllDescendants(full).OfType<CheckBox>()
                    .Single(item => item.IsVisible && NameOf(item) == "Link fans");
                Assert.IsTrue(link.IsChecked);
                CollectionAssert.AreEqual(new[] { "Fan target in RPM" }, Sliders(full).Keys.ToArray());

                link.IsChecked = false;
                Settle(full);
                Dictionary<string, Slider> two = Sliders(full);
                CollectionAssert.AreEqual(
                    new[] { "Fan 1 target in RPM", "Fan 2 target in RPM" },
                    two.Keys.ToArray());
                two["Fan 1 target in RPM"].Value = 3000;
                two["Fan 2 target in RPM"].Value = 4000;
                Settle(compact);
                Assert.AreEqual(2, Sliders(compact).Count, "Different speeds are shown there too.");
                Click(full, "Apply Fixed");
                while (shell.FansThermal.ApplyFixedCommand.IsRunning)
                {
                    Settle(full);
                }

                ApplyFanProfileRequest sent = fake.FanRequests.Single();
                Assert.AreEqual((3000, 4000), (sent.Fan1Rpm, sent.Fan2Rpm));

                link.IsChecked = true;
                Settle(full);
                CollectionAssert.AreEqual(new[] { "Fan target in RPM" }, Sliders(full).Keys.ToArray());
                Assert.AreEqual(shell.FansThermal.Fan1Target, shell.FansThermal.Fan2Target);
            }
            finally
            {
                compact.CloseExplicitly();
            }
        });

        static Dictionary<string, Slider> Sliders(Window window) => AllDescendants(window)
            .OfType<Slider>()
            .Where(item => item.IsVisible)
            .ToDictionary(NameOf);
    }

    private static void AssertThePanelOfTheFullWindowLeadsToThePages() =>
        InTheFullWindow(new FakeRuntimeUiClient(), (full, shell) =>
        {
            int asked = 0;
            full.CompactRequested += () => asked++;
            Click(full, "Settings");
            Assert.AreSame(shell.Settings, shell.SelectedPage);
            Click(full, "Diagnostics");
            Assert.AreSame(shell.Diagnostics, shell.SelectedPage);
            Assert.AreEqual(0, asked);
            Click(full, "Small panel");
            Assert.AreEqual(1, asked);
        });

    private static Dictionary<string, Exception?> OpenTheApp()
    {
        Exception? failure = null;
        var results = new Dictionary<string, Exception?>(StringComparer.Ordinal);
        var thread = new Thread(() =>
        {
            BladeControl.UI.App? application = null;
            ShellViewModel? shell = null;
            BladeControl.UI.MainWindow? window = null;
            CompactControlViewModel? compactViewModel = null;
            BladeControl.UI.CompactControlWindow? compactWindow = null;
            try
            {
                application = LoadTheAppWithoutStartingIt();
                var fake = new FakeRuntimeUiClient();
                var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher());
                connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                shell = new ShellViewModel(
                    connection,
                    new UiSettings { MinimizeToTray = false },
                    isDesignPreview: true,
                    _ => { });
                window = new BladeControl.UI.MainWindow(
                    shell,
                    new UiSettings { MinimizeToTray = false })
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10_000,
                    Top = -10_000,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();
                compactViewModel = new CompactControlViewModel(shell);
                compactWindow = new BladeControl.UI.CompactControlWindow(compactViewModel)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10_000,
                    Top = -10_000,
                    ShowActivated = false
                };
                compactWindow.Show();
                Assert.AreSame(shell.Connection, compactViewModel.Connection);
                compactWindow.Hide();
                Assert.AreEqual(0, fake.StopThermalRequestCount);
                compactWindow.Show();

                Try("Pages", () =>
                {
                    foreach (PageViewModel page in shell.Pages)
                    {
                        shell.SelectedPage = page;
                        window.UpdateLayout();
                        application.Dispatcher.Invoke(
                            () => { },
                            DispatcherPriority.ApplicationIdle);

                        if (page is SettingsViewModel)
                        {
                            AssertTheSettingsAreThere(window, shell);
                        }

                        if (page is FansThermalViewModel)
                        {
                            AssertFansThermalEditorsUseTheThemedTextBox(window, application);
                        }
                    }
                });
                Try("Links", () => AssertThePanelLeadsToThePages(compactWindow));
                Try("Warnings", AssertWarningsAreInTheWindows);
                Try("Success", AssertASuccessGivesTheGraphItsPlaceBack);
                Try("Once", AssertEveryControlIsThereOnce);
                Try("Words", AssertTheWordsSwitchThePages);
                Try("Link fans", AssertLinkFansSetsThemApart);
                Try("Curve", AssertTheCurvePageHasItsPictureAndItsTable);
                Try("Full links", AssertThePanelOfTheFullWindowLeadsToThePages);
                Try("Places", AssertEveryWordBringsItsPlaceIntoView);
                Try("What to do", AssertWhatToDoIsSaidInEveryTrouble);
                Try("One view", AssertTheCurveAndTheChartsAreInViewTogether);
                Try("Rest", AssertChartsOutOfViewRest);
                Try("Read again", AssertDiagnosticsIsReadAgainWhenItComesIntoView);
                Try("Units", AssertANumberKeepsItsUnit);
                Try("Event days", AssertEveryEventShowsItsDay);
                Try("Record words", AssertTheChartsAndTheEventsSayWhatTheAppKeeps);
                Try("Wheel", AssertTheWheelGoesOnBelowTheEvents);
                Try("Drop-downs", AssertTheWheelNeverChangesAClosedDropDown);
                Try("About", AssertSettingsSaysWhichVersionItIs);
                Try("Closing", AssertSettingsSaysWhatClosingDoes);
                Try("Record card", AssertTheRecordCardDoesWhatItSays);
                Try("Dot", AssertTheDotFollowsTheState);
                Try("Too warm", AssertNothingIsSentWhileItIsTooWarm);
                Try("Front", AssertAnOpenPanelStaysInItsPlace);
                Try("Message hint", AssertTheHintOfAMessageGoesWithIt);
                Try("Hint text", AssertAnOpenHintGoesWithItsText);
                Try("Hint never", AssertAHintWithoutATextDoesNotOpen);
                Try("Hint hidden", AssertAnOpenHintGoesWhenItsElementIsHidden);
                Try("Hint taken", AssertAnOpenHintGoesWhenItsElementIsTakenAway);
                Try("Hints", AssertEveryHintShowsItsText);
                Try("Stress none", AssertWithoutATestNothingIsThere);
                Try("Stress words", AssertFiveWordsSwitchFivePlaces);
                Try("Stress state", AssertTheStateStaysOnOneLineWithFiveWords);
                Try("Stress both", AssertBothWindowsShowTheSameTest);
                Try("Stress focus", AssertStopTestTakesTheFocusAndGivesItBack);
                Try("Stress keys", AssertArrowsAndTabStartNothing);
                Try("Stress grey", AssertTheGreyChoicesSayWhy);
                Try("Stress off", AssertTheGraphicsCardIsOff);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window?.CloseExplicitly();
                compactWindow?.CloseExplicitly();
                compactViewModel?.Dispose();
                shell?.Dispose();
                application?.Shutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(240)), "WPF smoke test timed out.");
        results["Start"] = failure;
        return results;

        void Try(string part, Action look)
        {
            try
            {
                look();
                results[part] = null;
            }
            catch (Exception exception)
            {
                results[part] = exception;
            }
        }
    }

    private static void AssertAnOpenPanelStaysInItsPlace()
    {
        var connection = new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        using var shell = new ShellViewModel(connection, new UiSettings(), isDesignPreview: false, _ => { });
        using var model = new CompactControlViewModel(shell);
        var panel = new BladeControl.UI.CompactControlWindow(model);
        panel.ShowAndActivate();
        try
        {
            Settle(panel);
            double first = panel.Left;
            double top = panel.Top;
            panel.Left = first - 60;
            Settle(panel);
            panel.ComeToFront();
            Settle(panel);
            Assert.IsTrue(panel.IsVisible);
            Assert.AreEqual((first - 60, top), (panel.Left, panel.Top));

            panel.WindowState = WindowState.Minimized;
            panel.ComeToFront();
            Settle(panel);
            Assert.AreEqual(WindowState.Normal, panel.WindowState);
            Assert.AreEqual((first - 60, top), (panel.Left, panel.Top));

            panel.Hide();
            panel.ComeToFront();
            Settle(panel);
            Assert.IsTrue(panel.IsVisible);
            Assert.AreEqual((first, top), (panel.Left, panel.Top));
        }
        finally
        {
            panel.CloseExplicitly();
        }
    }

    /// <summary>
    /// Constructing the app queues its start, which would read the real settings, make an icon and
    /// hold the place of the one open app. So that one operation is taken back.
    /// </summary>
    private static BladeControl.UI.App LoadTheAppWithoutStartingIt()
    {
        DispatcherHooks hooks = Dispatcher.CurrentDispatcher.Hooks;
        int cancelled = 0;
        void Cancel(object sender, DispatcherHookEventArgs posted)
        {
            if (posted.Operation.Abort())
            {
                cancelled++;
            }
        }

        hooks.OperationPosted += Cancel;
        BladeControl.UI.App application;
        try
        {
            application = new BladeControl.UI.App();
        }
        finally
        {
            hooks.OperationPosted -= Cancel;
        }

        Assert.AreEqual(1, cancelled, "Only the start of the app is queued here.");
        application.InitializeComponent();
        return application;
    }

    private static void AssertWarningsAreInTheWindows()
    {
        // The longest warnings about Fixed are the ones with an older service.
        var fake = new FakeRuntimeUiClient { IsOldService = true };
        var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher());
        connection.SetWindowOnScreen(true);
        Poll();
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var compactViewModel = new CompactControlViewModel(shell);
        var full = new BladeControl.UI.MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            Width = 1000,
            Height = 692,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        var compact = new BladeControl.UI.CompactControlWindow(compactViewModel) { ShowActivated = false };
        full.Show();
        compact.Show();
        try
        {
            const string onlyChosen = "Fixed does not watch temperature.";
            shell.SelectedPage = shell.FansThermal;
            Assert.IsFalse(Shows(full, onlyChosen, scrolls: false));
            Assert.IsFalse(Shows(compact, onlyChosen, scrolls: false));
            shell.FansThermal.Mode = CoolingMode.Fixed;
            Assert.IsTrue(Shows(full, onlyChosen, scrolls: false), "full window, Fixed only chosen");
            Assert.IsTrue(Shows(compact, onlyChosen, scrolls: false), "small panel, Fixed only chosen");
            Assert.IsTrue(
                Shows(full, "The laptop controls the fans.", scrolls: false),
                "What is only chosen does not hide who controls the fans.");
            shell.FansThermal.Mode = CoolingMode.FirmwareAuto;

            fake.Status = RuntimeUiSampleData.Status(
                currentProfile: "Fan/Fixed",
                effectiveFanTargetRpm: 3500);
            var manual = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
            fake.PerformanceState = fake.PerformanceState with { Mode = manual };
            fake.FanState = new FanStateDto(manual, 3500, 3500);
            connection.RefreshProfilesNowAsync(CancellationToken.None).GetAwaiter().GetResult();
            Everywhere($"Fixed {Display.Rpm(3500)}. Not watching temperature.");
            Everywhere(FixedMessage.Detail);

            fake.Status = RuntimeUiSampleData.Status(state: "Faulted", lastFailureReason: "No answer.");
            Everywhere("BladeControl can't confirm who controls the fans.");
            Everywhere("Restart Windows. Choose Restart, not Shut down.");
            Everywhere($"A Fixed speed may still be on. Not watching temperature. {FixedMessage.Detail}");

            fake.Status = RuntimeUiSampleData.Status(
                state: "EmergencyHandoff",
                emergencyStatus: "CPU Package temperature reached 100.0 C");
            Everywhere("Too hot. The laptop now controls the fans.");
            Everywhere("CPU reached 100 °C.");
            Everywhere(
                "Fan control is locked until you restart Windows. Choose Restart, not Shut down.");

            fake.IsOnline = false;
            Everywhere("Not connected to the BladeControl service.");
        }
        finally
        {
            full.CloseExplicitly();
            compact.CloseExplicitly();
        }

        void Poll() => connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();

        void Everywhere(string words)
        {
            Poll();
            Assert.IsTrue(Shows(compact, words, scrolls: false), $"small panel: {words}");
            foreach (PageViewModel page in shell.Pages)
            {
                shell.SelectedPage = page;
                Assert.IsTrue(Shows(full, words, scrolls: false), $"{page.Key}: {words}");
            }
        }
    }

    /// <summary>
    /// After "Fixed was applied." there is no room for the graph, so it has to wait for the end of
    /// the message. With a service that watches the Fixed, the sentence about the white marks stands
    /// there too.
    /// </summary>
    private static void AssertASuccessGivesTheGraphItsPlaceBack()
    {
        AssertASuccessGivesTheGraphItsPlaceBack(isOldService: true);
        AssertASuccessGivesTheGraphItsPlaceBack(isOldService: false);
    }

    private static void AssertASuccessGivesTheGraphItsPlaceBack(bool isOldService)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var fake = new FakeRuntimeUiClient(() => now) { IsOldService = isOldService };
        var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher(), now: () => now);
        connection.SetWindowOnScreen(true);
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var panel = new CompactControlViewModel(shell);
        PollFor(12);
        var full = new BladeControl.UI.MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        var compact = new BladeControl.UI.CompactControlWindow(panel) { ShowActivated = false };
        full.Show();
        compact.Show();
        try
        {
            Assert.IsTrue(ShowsGraph(), "before");

            panel.SelectFixedCommand.Execute(null);
            panel.ApplyFixedCommand.Execute(null);
            while (panel.ApplyFixedCommand.IsRunning)
            {
                compact.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            const string brief = "Fixed was applied.";
            string whole = shell.FansThermal.StatusMessage!;
            PollFor(7.5);
            Assert.IsTrue(ShowsAnywhere(compact, brief), "small panel, message");
            foreach (PageViewModel page in shell.Pages)
            {
                shell.SelectedPage = page;
                Assert.IsTrue(Shows(full, whole, scrolls: false), $"{page.Key}, whole message");
            }

            Assert.IsFalse(ShowsGraph(), "There is room for the message alone.");

            PollFor(0.5);
            Assert.IsFalse(ShowsAnywhere(compact, brief), "small panel, message over");
            Assert.IsFalse(ShowsAnywhere(full, whole), "full window, message over");
            Assert.IsTrue(ShowsGraph(), "after");
        }
        finally
        {
            full.CloseExplicitly();
            compact.CloseExplicitly();
        }

        bool ShowsGraph()
        {
            compact.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            compact.UpdateLayout();
            return AllDescendants(compact).OfType<HistoryGraph>().Any(graph => graph.IsVisible);
        }

        void PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                now += TimeSpan.FromSeconds(0.5);
                fake.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: now);
                connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
        }
    }

    private static bool ShowsAnywhere(Window window, string words) =>
        Shows(window, words, scrolls: true) || Shows(window, words, scrolls: false);

    /// <summary>Whether a window shows these words, in or outside the part of it that scrolls.</summary>
    private static bool Shows(Window window, string words, bool scrolls)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        return AllDescendants(window).OfType<TextBlock>().Any(text =>
            text.IsVisible &&
            text.Text == words &&
            IsInAScrollViewer(text) == scrolls);
    }

    private static bool IsInAScrollViewer(DependencyObject? element)
    {
        while (element is not (null or ScrollViewer))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    private static IEnumerable<DependencyObject> AllDescendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject nested in AllDescendants(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Changes each setting on its page, as a person would, and asks the shell.</summary>
    private static void AssertTheSettingsAreThere(
        BladeControl.UI.MainWindow window,
        ShellViewModel shell)
    {
        ComboBox Box(string name) => AllDescendants(window).OfType<ComboBox>().Single(item =>
            item.IsVisible && System.Windows.Automation.AutomationProperties.GetName(item) == name);
        CheckBox Check(string name) => AllDescendants(window).OfType<CheckBox>()
            .Single(item => item.IsVisible && Equals(item.Content, name));

        UiSettings before = shell.CaptureSettings(1100, 720, false);
        Box("Launch mode").SelectedItem = UiLaunchMode.Full;
        Box("Compact close").SelectedItem = CompactCloseBehavior.Exit;
        CheckBox start = Check("Start BladeControl with Windows");
        start.IsChecked = !before.StartWithWindows;
        CheckBox tray = Check("Close to notification area");
        tray.IsChecked = !before.MinimizeToTray;
        Assert.AreEqual(
            before with
            {
                LaunchMode = UiLaunchMode.Full,
                CompactCloseBehavior = CompactCloseBehavior.Exit,
                StartWithWindows = !before.StartWithWindows,
                MinimizeToTray = !before.MinimizeToTray
            },
            shell.CaptureSettings(1100, 720, false));
    }

    private static void AssertFansThermalEditorsUseTheThemedTextBox(
        BladeControl.UI.MainWindow window,
        BladeControl.UI.App application)
    {
        FansThermalView? view = FindVisualDescendant<FansThermalView>(window);
        Assert.IsNotNull(view, "Asking for Curve must load its real compiled view.");

        DataGrid? curveEditor = FindVisualDescendant<DataGrid>(view!);
        Assert.IsNotNull(curveEditor, "The real Curve place must contain its curve editor grid.");

        var expectedStyle = (Style)application.FindResource("DataGridEditorTextBoxStyle");
        DataGridTextColumn[] textColumns = curveEditor!.Columns.OfType<DataGridTextColumn>().ToArray();
        DataGridTextColumn[] editableColumns = textColumns.Where(column => !column.IsReadOnly).ToArray();
        DataGridTextColumn[] readOnlyColumns = textColumns.Where(column => column.IsReadOnly).ToArray();

        Assert.AreNotEqual(
            0,
            editableColumns.Length,
            "The real curve editor must expose editable text columns.");
        Assert.AreNotEqual(
            0,
            readOnlyColumns.Length,
            "The probe must include a read-only text column so it does not over-require editor styling.");

        foreach (DataGridTextColumn column in editableColumns)
        {
            Assert.AreSame(
                expectedStyle,
                column.EditingElementStyle,
                $"Editable column '{column.Header}' must opt into DataGridEditorTextBoxStyle; " +
                "DataGridTextColumn otherwise installs WPF's light default editor style.");
        }
    }

    private static T? FindVisualDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T match)
        {
            return match;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            T? descendant = FindVisualDescendant<T>(VisualTreeHelper.GetChild(root, index));
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }
}
