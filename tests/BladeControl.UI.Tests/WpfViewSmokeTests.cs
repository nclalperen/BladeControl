using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WpfViewSmokeTests
{
    /// <summary>Only one app can exist in a test run, so these tests share one run of it.</summary>
    private static readonly Lazy<(Exception? Pages, Exception? Warnings, Exception? Links)> Run = new(OpenTheApp);

    [TestMethod]
    public void ShellAndEveryPageCreateTheirVisualTreesWithoutBindingFailures() =>
        Assert.IsNull(Run.Value.Pages, Run.Value.Pages?.ToString());

    /// <summary>
    /// Asks the views, not the view models: a line or a box taken out of a window turns this red.
    /// </summary>
    [TestMethod]
    public void BothWindowsShowTheWarningsOnEveryPageAndWithoutScrolling() =>
        Assert.IsNull(Run.Value.Warnings, Run.Value.Warnings?.ToString());

    [TestMethod]
    public void TheButtonsAtTheBottomOfTheSmallPanelLeadToTheirPages() =>
        Assert.IsNull(Run.Value.Links, Run.Value.Links?.ToString());

    private static void AssertThePanelLeadsToThePages(BladeControl.UI.CompactControlWindow window)
    {
        var asked = new List<string>();
        window.FullWindowRequested += page => asked.Add(page?.Key ?? "the last one");
        foreach (string name in new[] { "Settings", "Diagnostics", "Full window" })
        {
            Button button = AllDescendants(window).OfType<Button>()
                .Single(item => item.IsVisible && Equals(item.Content, name));
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }

        CollectionAssert.AreEqual(new[] { "Settings", "Diagnostics", "the last one" }, asked);
    }

    private static (Exception? Pages, Exception? Warnings, Exception? Links) OpenTheApp()
    {
        Exception? failure = null;
        Exception? warnings = null;
        Exception? links = null;
        var thread = new Thread(() =>
        {
            BladeControl.UI.App? application = null;
            ShellViewModel? shell = null;
            BladeControl.UI.MainWindow? window = null;
            CompactControlViewModel? compactViewModel = null;
            BladeControl.UI.CompactControlWindow? compactWindow = null;
            try
            {
                application = new BladeControl.UI.App();
                application.InitializeComponent();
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

                try
                {
                    AssertThePanelLeadsToThePages(compactWindow);
                }
                catch (Exception exception)
                {
                    links = exception;
                }

                try
                {
                    AssertWarningsAreInTheWindows();
                }
                catch (Exception exception)
                {
                    warnings = exception;
                }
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
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "WPF smoke test timed out.");
        return (failure, warnings ?? failure, links ?? failure);
    }

    private static void AssertWarningsAreInTheWindows()
    {
        var fake = new FakeRuntimeUiClient();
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
            Assert.IsFalse(Shows(full, onlyChosen, scrolls: true));
            Assert.IsFalse(Shows(compact, onlyChosen, scrolls: false));
            shell.FansThermal.Mode = CoolingMode.Fixed;
            Assert.IsTrue(Shows(full, onlyChosen, scrolls: true), "Fans page, Fixed only chosen");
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
        Assert.IsNotNull(view, "Selecting the Fans & Thermal page must load its real compiled view.");

        DataGrid? curveEditor = FindVisualDescendant<DataGrid>(view!);
        Assert.IsNotNull(curveEditor, "The real Fans & Thermal view must contain its curve editor grid.");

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
