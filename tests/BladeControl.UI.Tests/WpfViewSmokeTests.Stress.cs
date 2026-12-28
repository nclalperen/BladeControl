using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using BladeControl.Runtime;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Screenshots;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Tests;

/// <summary>The stress test in the real windows, and that it is nowhere without one.</summary>
public sealed partial class WpfViewSmokeTests
{
    [TestMethod]
    public void WithoutATestNothingOfItIsThere() => AssertPassed("Stress none");

    [TestMethod]
    public void FiveWordsAtTheTopSwitchFivePlaces() => AssertPassed("Stress words");

    [TestMethod]
    public void TheStateStaysOnOneLineBesideFiveWords() => AssertPassed("Stress state");

    [TestMethod]
    public void BothWindowsShowTheSameStressTest() => AssertPassed("Stress both");

    [TestMethod]
    public void StopTestTakesTheFocusAndGivesItBack() => AssertPassed("Stress focus");

    [TestMethod]
    public void ArrowsAndTabStartNoStressTest() => AssertPassed("Stress keys");

    [TestMethod]
    public void AGreyChoiceSaysWhy() => AssertPassed("Stress grey");

    [TestMethod]
    public void TheGraphicsCardIsGreyFromTheStart() => AssertPassed("Stress off");

    private static void AssertWithoutATestNothingIsThere() => WithBothWindows(null, (full, compact, shell) =>
    {
        Assert.IsNull(shell.Stress);
        CollectionAssert.AreEqual(new[] { "Curve", "Charts", "Diagnostics", "Settings" }, WordsOf(full));
        StressTestView place = View<StressTestView>(full);
        Assert.IsFalse(place.IsVisible);
        Assert.AreEqual(0, place.ActualHeight);
        Assert.AreEqual(
            "Curve, charts, diagnostics and settings",
            AutomationProperties.GetName(View<SheetView>(full)));
        foreach (Window window in new Window[] { full, compact })
        {
            StressStripView strip = View<StressStripView>(window);
            Assert.IsFalse(strip.IsVisible);
            Assert.AreEqual(0, strip.ActualHeight);
            Assert.IsFalse(AllDescendants(window).OfType<Button>().Any(button =>
                button.IsVisible && button.Content is "Start test" or "Stop test"));
        }
    });

    private static void AssertFiveWordsSwitchFivePlaces() => WithBothWindows(ToldTest(), (full, _, shell) =>
    {
        CollectionAssert.AreEqual(
            new[] { "Curve", "Charts", "Stress test", "Diagnostics", "Settings" },
            WordsOf(full));
        Assert.AreEqual(
            "Curve, charts, stress test, diagnostics and settings",
            AutomationProperties.GetName(View<SheetView>(full)));
        ScrollViewer sheet = SheetOf(full);
        FrameworkElement[] places =
        [
            View<FansThermalView>(full), View<MonitoringView>(full), View<StressTestView>(full),
            View<DiagnosticsView>(full), View<SettingsView>(full)
        ];
        ListBoxItem[] items = [.. AllDescendants(Words(full)).OfType<ListBoxItem>()];
        for (int index = 0; index < places.Length; index++)
        {
            items[index].IsSelected = true;
            Settle(full);
            Assert.AreSame(shell.Pages[index], shell.SelectedPage);
            Assert.AreSame(shell.Pages[index], places[index].DataContext);
            AssertInView(sheet, places[index], shell.Pages[index].Key);
        }

        // Settings is last, also for someone who scrolls.
        sheet.ScrollToEnd();
        Settle(full);
        Assert.AreSame(shell.Settings, shell.SelectedPage);
    });

    private static void AssertTheStateStaysOnOneLineWithFiveWords()
    {
        // One fan in Auto and one in Manual: the longest state there is.
        var fake = new FakeRuntimeUiClient();
        fake.PerformanceState = fake.PerformanceState with
        {
            Mode = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Manual")
        };
        WithBothWindows(
            ToldTest(),
            (full, _, shell) =>
            {
                const string longest = "Not known who controls the fans";
                Assert.AreEqual(longest, shell.StateText);
                TextBlock state = AllDescendants(full).OfType<TextBlock>().Single(text =>
                    text.IsVisible && text.Text == longest && LiveRegion.GetSubject(text) is null &&
                    !IsIn<PanelView>(text) && !IsIn<FirstLineView>(text) && !IsIn<SheetView>(text));
                Assert.IsTrue(
                    state.ActualHeight < 2 * state.FontSize,
                    $"The state is {state.ActualHeight:0.#} high.");
                ListBox words = Words(full);
                double end = words.TranslatePoint(new Point(words.ActualWidth, 0), full).X;
                double begin = state.TranslatePoint(new Point(0, 0), full).X;
                Assert.IsTrue(end <= begin, $"The words end at {end:0}, the state begins at {begin:0}.");
                foreach (ListBoxItem item in AllDescendants(words).OfType<ListBoxItem>())
                {
                    double right = item.TranslatePoint(new Point(item.ActualWidth, 0), words).X;
                    Assert.IsTrue(right <= words.ActualWidth + 0.5, $"{item.DataContext} is cut off.");
                }
            },
            fake);
    }

    private static void AssertBothWindowsShowTheSameTest()
    {
        StressTest test = ToldTest();
        WithBothWindows(test, (full, compact, shell) =>
        {
            foreach ((Window starts, Window stops) in new[] { ((Window)full, (Window)compact), (full, full) })
            {
                Click(starts, "Start test");
                Assert.IsTrue(test.IsRunning);
                test.Beat();
                StressStripViewModel strip = shell.StressStrip!;
                Assert.AreEqual("Stress test, CPU: 5:00 left", strip.Title);
                foreach (Window window in new Window[] { full, compact })
                {
                    Assert.IsTrue(Shows(window, strip.Title!, scrolls: false), $"{window.GetType().Name}, first line");
                    Assert.IsTrue(Shows(window, strip.Detail!, scrolls: false), $"{window.GetType().Name}, second line");
                }

                Click(stops, "Stop test");
                test.Beat();
                test.Beat();
                Assert.IsFalse(test.IsRunning);
                StringAssert.StartsWith(strip.Title, "You stopped the test.");
                foreach (Window window in new Window[] { full, compact })
                {
                    Assert.IsTrue(Shows(window, strip.Title!, scrolls: false), $"{window.GetType().Name}, end");
                    Assert.IsFalse(AllDescendants(window).OfType<Button>().Any(button =>
                        button.IsVisible && button.Content as string == "Stop test"));
                }

                Assert.IsTrue(Shows(full, strip.Title!, scrolls: true), "The place on the sheet has it too.");
            }
        });
    }

    private static void AssertStopTestTakesTheFocusAndGivesItBack()
    {
        var fake = new FakeRuntimeUiClient();
        StressTest test = ToldTest();
        WithBothWindows(
            test,
            (full, _, shell) =>
            {
                shell.Show(shell.Stress!);
                full.Activate();
                Settle(full);
                Button start = ButtonIn(full, "Start test");
                Assert.AreSame(start, Keyboard.Focus(start), "The window did not take the keyboard.");
                start.Command.Execute(null);
                Settle(full);
                Button stop = ButtonIn(full, "Stop test");
                Assert.IsFalse(start.IsEnabled);
                Assert.AreSame(stop, Keyboard.FocusedElement);

                stop.Command.Execute(null);
                Settle(full);
                Assert.AreSame(stop, Keyboard.FocusedElement, "It is still there.");
                test.Beat();
                test.Beat();
                Settle(full);
                Assert.IsFalse(stop.IsVisible);
                Assert.AreEqual(
                    "Dynamic",
                    (Keyboard.FocusedElement as ChoiceButton)?.Content,
                    "The focus is lost.");
                Assert.AreEqual(0, fake.StartThermalRequests.Count);
            },
            fake);
    }

    private static void AssertArrowsAndTabStartNothing()
    {
        StressTest test = ToldTest(switchedOff: []);
        WithBothWindows(test, (full, _, shell) =>
        {
            StressTestViewModel page = shell.Stress!;
            shell.Show(page);
            Settle(full);
            Control[] controls =
            [
                .. AllDescendants(View<StressTestView>(full)).OfType<Control>()
                    .Where(item => item is ChoiceButton or Button)
            ];
            CollectionAssert.AreEqual(
                new[] { "CPU", "GPU", "CPU and GPU", "2 min", "5 min", "10 min", "Start test" },
                controls.Select(NameOf).ToArray());
            foreach (Control control in controls)
            {
                foreach (Key key in new[] { Key.Right, Key.Down, Key.Left, Key.Up, Key.Tab })
                {
                    PressAndLetGo(control, key);
                    Settle(full);
                    Assert.IsFalse(test.IsRunning, $"{NameOf(control)}, {key}");
                    Assert.IsTrue(page.IsCpu && page.Is5Minutes, $"{NameOf(control)}, {key}");
                }
            }

            // Space and Enter choose, and start nothing either.
            PressAndLetGo(controls[2], Key.Space);
            PressAndLetGo(controls[5], Key.Enter);
            Settle(full);
            Assert.IsTrue(page.IsBoth && page.Is10Minutes);
            Assert.IsFalse(test.IsRunning);
        });
    }

    private static void AssertTheGreyChoicesSayWhy()
    {
        const string card =
            "BladeControl puts no load on the graphics card here, because it is not sure that Windows " +
            "would free the card if it hangs.";
        const string rescue =
            card + " After a change of the Windows setting TdrLevel, restart Windows before you test.";
        const string runs = "The test is running. Stop it with Stop test in the panel.";
        var test = new StressTest(
            () => new MadeUpStressTest
            {
                NeverHere = [new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff)]
            },
            AppVersion.Own.Whole,
            switchedOff: []);
        WithBothWindows(test, (full, _, shell) =>
        {
            shell.Stress!.IsBoth = true;
            shell.Show(shell.Stress);
            Settle(full);
            Assert.IsTrue(Choice("GPU").IsEnabled, "Nobody has pressed yet.");
            Assert.IsTrue(Choice("CPU and GPU") is { IsEnabled: true, IsChecked: true });

            Click(full, "Start test");
            Settle(full);
            Assert.IsFalse(test.IsRunning);
            Assert.IsTrue(Choice("CPU") is { IsEnabled: true, IsChecked: true });
            Assert.AreEqual(string.Empty, HelpOf(Choice("CPU")));
            foreach (string name in new[] { "GPU", "CPU and GPU" })
            {
                Assert.IsTrue(Choice(name) is { IsEnabled: false, IsChecked: false }, name);
                Assert.AreEqual(rescue, HelpOf(Choice(name)), name);
                Assert.AreEqual(rescue, Choice(name).ToolTip, name);
                Assert.IsTrue(ToolTipService.GetShowOnDisabled(Choice(name)), name);
            }

            Assert.IsTrue(Shows(full, rescue, scrolls: true));
            Assert.AreEqual(string.Empty, HelpOf(ButtonIn(full, "Start test")));

            Click(full, "Start test");
            Settle(full);
            foreach (string name in new[] { "CPU", "2 min", "5 min", "10 min" })
            {
                Assert.IsFalse(Choice(name).IsEnabled, name);
                Assert.AreEqual(runs, HelpOf(Choice(name)), name);
            }

            Assert.AreEqual(card, HelpOf(Choice("GPU")), "No restart of Windows beside a load.");
            Assert.AreEqual(runs, HelpOf(ButtonIn(full, "Start test")));
            Assert.IsTrue(Shows(full, runs, scrolls: true));

            ChoiceButton Choice(string name) => AllDescendants(View<StressTestView>(full))
                .OfType<ChoiceButton>()
                .Single(item => NameOf(item) == name);
        });

        static string HelpOf(UIElement element) => PeerOf(element).GetHelpText();
    }

    /// <summary>As someone finds it who opens the place, while a test runs, and after it.</summary>
    private static void AssertTheGraphicsCardIsOff()
    {
        const string off = "Load on the graphics card is switched off in this version.";
        StressTest test = ToldTest();
        WithBothWindows(test, (full, compact, shell) =>
        {
            shell.Show(shell.Stress!);
            AssertOff("at rest", isRunning: false);

            Click(full, "Start test");
            test.Beat();
            Assert.AreEqual(StressLoad.Cpu, test.Load);
            AssertOff("while it runs", isRunning: true);

            Click(compact, "Stop test");
            test.Beat();
            test.Beat();
            AssertOff("after it", isRunning: false);

            void AssertOff(string when, bool isRunning)
            {
                Settle(full);
                Settle(compact);
                Assert.AreEqual(isRunning, test.IsRunning, when);
                StressTestView place = View<StressTestView>(full);
                ChoiceButton[] choices = [.. AllDescendants(place).OfType<ChoiceButton>()];
                ChoiceButton cpu = choices.Single(item => NameOf(item) == "CPU");
                Assert.AreEqual(!isRunning, cpu.IsEnabled, when);
                Assert.IsTrue(cpu.IsChecked, when);
                foreach (string name in new[] { "GPU", "CPU and GPU" })
                {
                    ChoiceButton choice = choices.Single(item => NameOf(item) == name);
                    Assert.IsTrue(choice is { IsEnabled: false, IsChecked: false }, $"{name}, {when}");
                    Assert.AreEqual(off, PeerOf(choice).GetHelpText(), $"{name}, {when}");
                    Assert.AreEqual(off, choice.ToolTip, $"{name}, {when}");
                    Assert.IsTrue(ToolTipService.GetShowOnDisabled(choice), $"{name}, {when}");
                }

                Assert.AreEqual(
                    1,
                    AllDescendants(place).OfType<TextBlock>().Count(text => text.IsVisible && text.Text == off),
                    when);
                foreach (FrameworkElement part in new FrameworkElement[]
                {
                    place, View<StressStripView>(full), View<StressStripView>(compact)
                }.SelectMany(AllDescendants).OfType<FrameworkElement>())
                {
                    string words = string.Join(
                        ' ',
                        (part as TextBlock)?.Text,
                        part.ToolTip as string,
                        AutomationProperties.GetHelpText(part));
                    foreach (string wrong in new[] { "TdrLevel", "restart", "this graphics card" })
                    {
                        Assert.IsFalse(words.Contains(wrong, StringComparison.OrdinalIgnoreCase), words);
                    }
                }
            }
        });
    }

    private static StressTest ToldTest(IReadOnlyList<StressNeverHere>? switchedOff = null) =>
        new(() => new MadeUpStressTest(), AppVersion.Own.Whole, switchedOff);

    private static ListBox Words(Window full) => AllDescendants(full).OfType<ListBox>()
        .Single(item => NameOf(item) == "Pages");

    private static string[] WordsOf(Window full) =>
    [
        .. AllDescendants(Words(full)).OfType<ListBoxItem>()
            .Select(item => AllDescendants(item).OfType<TextBlock>().Single().Text)
    ];

    private static Button ButtonIn(Window window, string name) => AllDescendants(window).OfType<Button>()
        .Single(item => item.IsVisible && Equals(item.Content, name));

    /// <summary>
    /// Both windows over one shell, the full one at its smallest. The clock stands still, so that a slow
    /// machine makes no reading old.
    /// </summary>
    private static void WithBothWindows(
        StressTest? test,
        Action<BladeControl.UI.MainWindow, BladeControl.UI.CompactControlWindow, ShellViewModel> look,
        FakeRuntimeUiClient? fake = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var connection = new RuntimeConnection(
            fake ?? new FakeRuntimeUiClient(),
            new ImmediateUiDispatcher(),
            now: () => now);
        connection.SetWindowOnScreen(true);
        connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(
            connection,
            settings,
            isDesignPreview: false,
            _ => { },
            stressTest: test);
        using var panel = new CompactControlViewModel(shell);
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
            RoomForWindows.Allow(full);
            RoomForWindows.Resize(full, Smallest.Width, Smallest.Height);
            shell.SetAdvancedVisibility(true);
            Settle(full);
            Settle(compact);
            look(full, compact, shell);
        }
        finally
        {
            full.CloseExplicitly();
            compact.CloseExplicitly();
        }
    }
}
