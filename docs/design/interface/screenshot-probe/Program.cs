using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace ScreenshotProbe;

/// <summary>
/// Renders the real windows with synthetic data to PNG, and writes the names and roles a
/// screen reader would receive. Uses only FakeRuntimeUiClient, so nothing can reach hardware.
/// </summary>
internal static class Program
{
    private const double Scale = 2;
    private static string s_output = "screens";

    [STAThread]
    private static int Main(string[] args)
    {
        s_output = Path.GetFullPath(args.Length > 0 ? args[0] : "screens");
        Directory.CreateDirectory(s_output);
        var app = new App();
        app.InitializeComponent();

        // Constructing App queues its OnStartup, so this must be run with --design: that makes
        // the app's own composition pick the synthetic client rather than the production pipe.
        if (!Environment.GetCommandLineArgs().Contains("--design"))
        {
            throw new InvalidOperationException("Run with: <output folder> --design");
        }

        foreach (Scenario scenario in Scenario.All)
        {
            Capture(scenario);
        }

        Console.WriteLine($"Wrote {Directory.GetFiles(s_output).Length} files to {s_output}");
        Environment.Exit(0);
        return 0;
    }

    private static void Capture(Scenario scenario)
    {
        var fake = new FakeRuntimeUiClient();
        scenario.Arrange(fake);
        var connection = new RuntimeConnection(fake, new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        Wait(connection.PollOnceAsync(CancellationToken.None));
        var settings = new UiSettings { MinimizeToTray = false };
        var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        SeedHistory(shell);
        var compactModel = new CompactControlViewModel(shell);
        scenario.After?.Invoke(shell);
        if (scenario.Offline)
        {
            fake.IsOnline = false;
            Wait(connection.PollOnceAsync(CancellationToken.None));
        }

        var compact = new CompactControlWindow(compactModel) { Left = 40, Top = 40 };
        compact.Show();
        Settle();
        Save(compact, $"compact-{scenario.Name}");
        if (scenario.Name == "firmware")
        {
            Describe(compact, "compact");
            CaptureFocus(compact, "Silent", "compact-focus-segment");
        }

        compact.CloseExplicitly();
        if (scenario.FullApp)
        {
            var full = new MainWindow(shell, settings) { Left = 0, Top = 0 };
            full.Show();
            shell.SetAdvancedVisibility(true);
            foreach (PageViewModel page in shell.Pages)
            {
                shell.SelectedPage = page;
                Settle();
                Save(full, $"full-{scenario.Name}-{page.Key.ToLowerInvariant()}");
                if (scenario.Name == "firmware")
                {
                    Describe(full, $"full-{page.Key.ToLowerInvariant()}");
                }
            }

            full.CloseExplicitly();
        }

        compactModel.Dispose();
        shell.Dispose();
    }

    private static void SeedHistory(ShellViewModel shell)
    {
        DateTimeOffset end = DateTimeOffset.UtcNow;
        for (int index = 238; index >= 1; index--)
        {
            double t = (238 - index) / 238d;
            shell.Monitoring.Append(RuntimeUiSampleData.Telemetry(
                56 + (9 * t) + (2.2 * Math.Sin(index / 9d)),
                47 + (6 * t) + (1.1 * Math.Sin(index / 14d)),
                30 + (8 * Math.Sin(index / 17d)),
                14 + (6 * Math.Sin(index / 7d)),
                21 + (4 * Math.Sin(index / 23d)),
                6 + (4 * Math.Sin(index / 11d)),
                end.AddMilliseconds(-500 * index)));
        }
    }

    private static void CaptureFocus(Window window, string content, string name)
    {
        window.Activate();
        Control? target = Descendants(window).OfType<RadioButton>()
            .FirstOrDefault(item => Equals(item.Content, content));
        if (target is null)
        {
            return;
        }

        // The focus visual only appears after keyboard input, so say the last device was a key.
        target.Focus();
        Keyboard.Focus(target);
        var key = new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Tab)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        InputManager.Current.ProcessInput(key);
        Settle();
        bool focused = target.IsKeyboardFocused;
        string style = target.FocusVisualStyle is null ? "none" : "WPF default";
        File.WriteAllText(
            Path.Combine(s_output, name + ".txt"),
            $"target={content} IsKeyboardFocused={focused} next={Keyboard.FocusedElement} FocusVisualStyle={style}\n");
        Save(window, name);
    }

    private static void Settle()
    {
        for (int pass = 0; pass < 3; pass++)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void Save(Window window, string name)
    {
        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        int width = (int)Math.Ceiling(content.ActualWidth * Scale);
        int height = (int)Math.Ceiling(content.ActualHeight * Scale);
        var bitmap = new RenderTargetBitmap(width, height, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(s_output, name + ".png"));
        encoder.Save(stream);
    }

    private static void Describe(Window window, string name)
    {
        var text = new StringBuilder();
        Walk(UIElementAutomationPeer.CreatePeerForElement(window), 0, text);
        File.WriteAllText(Path.Combine(s_output, name + ".uia.txt"), text.ToString());
    }

    private static void Walk(AutomationPeer peer, int depth, StringBuilder text)
    {
        text.Append(' ', depth * 2)
            .Append(peer.GetAutomationControlType()).Append(" | ")
            .Append(Read(peer.GetName)).Append(" | focusable=")
            .Append(Read(() => peer.IsKeyboardFocusable().ToString())).Append(" enabled=")
            .Append(Read(() => peer.IsEnabled().ToString())).Append(" offscreen=")
            .Append(Read(() => peer.IsOffscreen().ToString())).AppendLine();
        foreach (AutomationPeer child in peer.GetChildren() ?? [])
        {
            Walk(child, depth + 1, text);
        }
    }

    // A list item whose container has not been generated throws from WPF's own peer.
    private static string Read(Func<string> value)
    {
        try
        {
            return value();
        }
        catch (NullReferenceException)
        {
            return "<not generated>";
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }
}

internal sealed record Scenario(
    string Name,
    Action<FakeRuntimeUiClient> Arrange,
    bool FullApp = false,
    bool Offline = false,
    Action<ShellViewModel>? After = null)
{
    private static readonly RuntimeModeDto Manual = new("Balanced", "Manual", "Balanced", "Manual");

    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("firmware", _ => { }, FullApp: true),
        new("custom", fake => fake.PerformanceState = fake.PerformanceState with
        {
            Mode = new RuntimeModeDto("Custom", "Auto", "Custom", "Auto")
        }),
        new("fixed", fake =>
        {
            fake.Status = fake.Status with
            {
                CurrentProfile = "Fan/Fixed",
                CurrentEffectiveFanTargetRpm = 3500
            };
            fake.FanState = new FanStateDto(Manual, 3500, 3500);
        }, FullApp: true),
        new("dynamic", fake => fake.Status = fake.Status with
        {
            State = "Running",
            SessionId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            StartTimestamp = DateTimeOffset.UtcNow.AddMinutes(-3),
            CurrentProfile = "default",
            CurrentEffectiveFanTargetRpm = 3400,
            Scheduler = RuntimeUiSampleData.Scheduler(360, 0, 500, 370, 390)
        }, FullApp: true),
        new("emergency", fake => fake.Status = fake.Status with
        {
            State = "EmergencyHandoff",
            EmergencyStatus = "Emergency firmware handoff required: CPU Package temperature reached 100.0 C, at or above the 100 C immediate limit."
        }, FullApp: true),
        new("rejected-levels", fake =>
        {
            fake.PerformanceState = fake.PerformanceState with
            {
                Mode = new RuntimeModeDto("Custom", "Auto", "Custom", "Auto")
            };
            fake.RejectCommandsWith = "CPU level must be Low or Medium.";
        }, FullApp: true, After: shell =>
        {
            shell.Performance.TrySelectCpuLevel("Boost");
            shell.Performance.ApplyCommand.Execute(null);
        }),
        new("offline", _ => { }, FullApp: true, Offline: true)
    ];
}
