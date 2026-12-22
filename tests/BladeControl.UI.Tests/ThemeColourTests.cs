using System.Collections;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Screenshots;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The colours and letters the owner chose ("C - One screen"): eight colours and shades of them,
/// all in the theme, none of them too faint to read, whatever state a control is in.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed partial class ThemeColourTests
{
    /// <summary>The eight of the drawing, and the brush that carries each.</summary>
    private static readonly (string Key, string Colour)[] TheEight =
    [
        ("WindowBackgroundBrush", "#0C1E24"),
        ("SurfaceBrush", "#17343C"),
        ("SurfaceRaisedBrush", "#204650"),
        ("TextPrimaryBrush", "#F4F1E8"),
        ("CpuBrush", "#7BE3C0"),
        ("GpuBrush", "#C3B1FF"),
        ("WarningBrush", "#FFC24A"),
        ("DangerBrush", "#FF806C")
    ];

    /// <summary>Every surface a control stands on somewhere in the two windows.</summary>
    private static readonly string[] Surfaces =
        ["WindowBackgroundBrush", "SidebarBackgroundBrush", "SurfaceBrush"];

    [TestMethod]
    public void TheThemeHoldsTheEightColoursAndOnlyShadesOfThem() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        foreach ((string key, string colour) in TheEight)
        {
            Assert.AreEqual(ColorConverter.ConvertFromString(colour), Colour(theme, key), key);
        }

        double[] hues = [.. TheEight.Select(item => Hue(Colour(theme, item.Key))!.Value)];
        string[] strangers = [.. AllColours(theme)
            .Where(item => Hue(item.Colour) is { } hue &&
                hues.All(chosen => Apart(hue, chosen) > 12))
            .Select(item => $"{item.Key} {item.Colour}")];
        Assert.AreEqual(0, strangers.Length, string.Join(", ", strangers));

        static double Apart(double one, double other)
        {
            double difference = Math.Abs(one - other) % 360;
            return Math.Min(difference, 360 - difference);
        }
    });

    [TestMethod]
    public void NoColourIsWrittenIntoAWindowAControlOrAViewModel()
    {
        string root = Path.Combine(FindRepositoryRoot(), "src", "BladeControl.UI");
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(root, file);
            string first = name.Split(Path.DirectorySeparatorChar)[0];
            Regex? forbidden = Path.GetExtension(file) switch
            {
                _ when first is "Themes" or "bin" or "obj" => null,
                ".xaml" => ColourInMarkup(),
                ".cs" => ColourInCode(),
                _ => null
            };
            found.AddRange(forbidden is null
                ? []
                : forbidden.Matches(File.ReadAllText(file)).Select(match => $"{name}: {match.Value}"));
        }

        Assert.AreEqual(0, found.Count, string.Join(Environment.NewLine, found));
    }

    [DataTestMethod]
    [DataRow("TextPrimaryBrush")]
    [DataRow("TextSecondaryBrush")]
    [DataRow("TextMutedBrush")]
    [DataRow("GoodBrush")]
    [DataRow("NeutralBrush")]
    [DataRow("MutedBrush")]
    [DataRow("WarningTextBrush")]
    [DataRow("DangerTextBrush")]
    public void TextCanBeReadOnEverySurface(string text) => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        foreach (string surface in Surfaces.Concat(
            ["SurfaceRaisedBrush", "WarningBackgroundBrush", "DangerBackgroundBrush",
                "GoodBackgroundBrush", "NeutralBackgroundBrush", "MutedBackgroundBrush",
                "ChartPlotBackgroundBrush"]))
        {
            double ratio = Contrast.Ratio(Colour(theme, text), Colour(theme, surface));
            Assert.IsTrue(ratio >= Contrast.ForText, $"{text} on {surface}: {ratio:0.0} to 1");
        }
    });

    /// <summary>
    /// What guards the laptop must read at least as well as in the look before this one. The
    /// numbers are what the old theme gave: #E6B450 and #FF6B6B on its own surfaces.
    /// </summary>
    [DataTestMethod]
    [DataRow("WarningTextBrush", "WindowBackgroundBrush", 10.0)]
    [DataRow("WarningTextBrush", "SurfaceBrush", 9.4)]
    [DataRow("WarningTextBrush", "WarningBackgroundBrush", 7.6)]
    [DataRow("DangerTextBrush", "WindowBackgroundBrush", 6.9)]
    [DataRow("DangerTextBrush", "SurfaceBrush", 6.5)]
    [DataRow("DangerTextBrush", "DangerBackgroundBrush", 5.9)]
    public void WarningsAndFaultsReadAtLeastAsWellAsBefore(
        string text,
        string surface,
        double before) => OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();
            double ratio = Contrast.Ratio(Colour(theme, text), Colour(theme, surface));
            Assert.IsTrue(ratio >= before, $"{ratio:0.00} to 1, was {before:0.0}");
        });

    [TestMethod]
    public void EveryControlCanBeReadInEveryState() => OnStaThread(() =>
        MeasureOn(Surfaces, OneOfEach));

    /// <summary>Stop and Reconnect on a line that a warning or a fault fills with colour.</summary>
    [TestMethod]
    public void TheButtonOnAFilledLineCanBeReadInEveryState() => OnStaThread(() =>
        MeasureOn(
            ["WarningBrush", "DangerBrush"],
            theme => [new Button { Content = "Stop Dynamic", Style = (Style)theme["FilledLineButtonStyle"] }]));

    /// <summary>
    /// Around a choice a dashed edge says "chosen, not applied". A locked button is thin and has no
    /// frame at all, so that nobody reads one as the other.
    /// </summary>
    [TestMethod]
    public void OnlyWhatIsChosenAndNotAppliedHasADashedEdge() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        var panel = new StackPanel();
        foreach (Control control in OneOfEach(theme).Append(
            new Button { Content = "Stop Dynamic", Style = (Style)theme["FilledLineButtonStyle"] }))
        {
            _ = panel.Children.Add(control);
        }

        var window = new Window
        {
            Width = 400,
            Height = 1500,
            Content = panel,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        window.Resources.MergedDictionaries.Add(theme);
        var wrong = new List<string>();
        try
        {
            window.Show();
            foreach (bool enabled in new[] { true, false })
            {
                foreach (Control control in panel.Children.OfType<Control>())
                {
                    control.IsEnabled = enabled;
                }

                window.UpdateLayout();
                foreach (Control control in panel.Children.OfType<Control>())
                {
                    Look(control, enabled ? "open" : "locked");
                }
            }
        }
        finally
        {
            window.Close();
        }

        Assert.AreEqual(0, wrong.Count, string.Join(Environment.NewLine, wrong));

        void Look(Control control, string state)
        {
            string name = $"{control.GetType().Name} {(control as ContentControl)?.Content}, {state}";
            if (Below(control).OfType<System.Windows.Shapes.Shape>()
                    .Any(shape => shape.IsVisible && shape.StrokeDashArray.Count > 0) &&
                Choice.GetMark(control) != ChoiceMark.Chosen)
            {
                wrong.Add($"{name}: a dashed edge");
            }

            if (control is Button { IsEnabled: false } button)
            {
                if (button.FontWeight != FontWeights.Normal)
                {
                    wrong.Add($"{name}: as heavy as one that can be pressed");
                }

                if (Below(button).OfType<Border>().Any(border =>
                    border.BorderBrush is SolidColorBrush { Color.A: > 0 } ||
                    border.Background is SolidColorBrush { Color.A: > 0 }))
                {
                    wrong.Add($"{name}: a frame or a filling");
                }
            }
        }

        static IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, index);
                yield return child;
                foreach (DependencyObject nested in Below(child))
                {
                    yield return nested;
                }
            }
        }
    });

    private static void MeasureOn(
        IEnumerable<string> surfaces,
        Func<ResourceDictionary, IEnumerable<Control>> controls)
    {
        ResourceDictionary theme = LoadTheme();
        var problems = new List<string>();
        foreach (string surface in surfaces)
        {
            var panel = new StackPanel { Background = (Brush)theme[surface] };
            var window = new Window
            {
                Width = 400,
                Height = 1500,
                Content = panel,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            window.Resources.MergedDictionaries.Add(theme);
            window.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            foreach (Control control in controls(theme))
            {
                _ = panel.Children.Add(control);
            }

            try
            {
                window.Show();
                Measure("");
                Contrast.SetMouseOver(panel, true);
                Measure("under the mouse");
                Contrast.SetPressed(panel, true);
                Measure("pressed");
                Contrast.SetPressed(panel, false);
                Contrast.SetMouseOver(panel, false);
                foreach (Control control in panel.Children.OfType<Control>())
                {
                    control.IsEnabled = false;
                }

                Measure("locked");
            }
            finally
            {
                window.Close();
            }

            void Measure(string state)
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                problems.AddRange(Contrast.Problems(panel, Colour(theme, surface))
                    .Select(problem => $"{surface}, {state}: {problem}"));
            }
        }

        Assert.AreEqual(0, problems.Count, string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<Control> OneOfEach(ResourceDictionary theme)
    {
        foreach (string style in new[]
        {
            "PrimaryButtonStyle", "SecondaryButtonStyle", "DangerButtonStyle", "GhostButtonStyle",
            "CompactPrimaryButtonStyle", "CompactSecondaryButtonStyle", "CompactGhostButtonStyle",
            "CompactIconButtonStyle"
        })
        {
            yield return new Button { Content = style, Style = (Style)theme[style] };
        }

        foreach (ChoiceMark mark in Enum.GetValues<ChoiceMark>())
        {
            foreach (bool open in new[] { false, true })
            {
                var segment = new RadioButton
                {
                    Content = $"Segment {mark}",
                    IsChecked = open,
                    Style = (Style)theme["SegmentToggleStyle"]
                };
                Choice.SetMark(segment, mark);
                yield return segment;
                var locked = new RadioButton
                {
                    Content = $"Locked segment {mark}",
                    IsChecked = open,
                    Style = (Style)theme["SegmentToggleStyle"]
                };
                Choice.SetMark(locked, mark);
                Choice.SetIsLocked(locked, true);
                yield return locked;
            }

            var level = new ListBoxItem
            {
                Content = $"Level {mark}",
                IsEnabled = true,
                Style = (Style)theme["CompactPolicyItemStyle"]
            };
            Choice.SetMark(level, mark);
            yield return level;
        }

        foreach (bool chosen in new[] { false, true })
        {
            yield return new RadioButton
            {
                Content = "Segment",
                IsChecked = chosen,
                Style = (Style)theme["SegmentToggleStyle"]
            };
            yield return new ToggleButton { Content = "Toggle", IsChecked = chosen };
            yield return new CheckBox { Content = "Check", IsChecked = chosen };
            yield return new ComboBoxItem { Content = "Entry", IsSelected = chosen };
            yield return new ListBoxItem
            {
                Content = "Page",
                IsSelected = chosen,
                Style = (Style)theme["NavigationItemStyle"]
            };
            yield return new ListBoxItem
            {
                Content = "Level",
                IsSelected = chosen,

                // The style asks the level itself, and here there is none.
                IsEnabled = true,
                Style = (Style)theme["CompactPolicyItemStyle"]
            };
        }

        yield return new CheckBox { Content = "Mixed", IsThreeState = true, IsChecked = null };
        yield return new TextBox { Text = "3000" };
        yield return new ComboBox { ItemsSource = new[] { "Chosen" }, SelectedIndex = 0 };
        yield return new Slider { Maximum = 10, Value = 5 };
        yield return new Expander { Header = "More" };
        yield return new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" };
    }

    /// <summary>CPU and GPU must differ without their colours, in every chart.</summary>
    [TestMethod]
    public void TheGpuLineIsDashedAndTheCpuLineIsNot() => OnStaThread(() =>
    {
        Assert.IsTrue(DrawnShare("CpuBrush", gpu: false) > 0.95, "The CPU line must be solid.");
        double share = DrawnShare("GpuBrush", gpu: true);
        Assert.IsTrue(share is > 0.3 and < 0.85, $"The GPU line must be dashed, but covers {share:P0}.");
    });

    /// <summary>The fonts are parts of Windows, so a machine without one needs a second choice.</summary>
    [DataTestMethod]
    [DataRow("HeadingFontFamily", "Bahnschrift")]
    [DataRow("TextFontFamily", "Segoe UI Variable Text")]
    public void TheLettersNameASecondChoice(string key, string first) => OnStaThread(() =>
    {
        string[] names = ((FontFamily)LoadTheme()[key]).Source.Split(',', StringSplitOptions.TrimEntries);
        Assert.AreEqual(first, names[0]);
        Assert.AreEqual("Segoe UI", names[^1]);
    });

    /// <summary>
    /// Draws one reading that never changes, so its line is level, and says how much of the length
    /// of that line is drawn.
    /// </summary>
    private static double DrawnShare(string brush, bool gpu)
    {
        const int Width = 420;
        const int Height = 220;
        const int Legend = 62;
        ResourceDictionary theme = LoadTheme();
        var connection = new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        using var shell = new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: true,
            _ => { });
        DateTimeOffset start = DateTimeOffset.UtcNow.AddSeconds(-60);
        for (int second = 0; second <= 60; second++)
        {
            shell.Monitoring.Append(RuntimeUiSampleData.Telemetry(
                cpuTemperature: 50,
                gpuTemperature: 50,
                timestamp: start.AddSeconds(second)));
        }

        ChartViewModel chart = shell.Monitoring.Temperatures;
        chart.Series[gpu ? 0 : 1].IsVisible = false;
        var host = new Border { Width = Width, Height = Height };
        host.Resources.MergedDictionaries.Add(theme);
        host.Child = new TelemetryChart { Chart = chart };
        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
        host.UpdateLayout();

        var picture = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(host);
        byte[] pixels = new byte[Width * Height * 4];
        picture.CopyPixels(pixels, Width * 4, 0);

        Color line = Colour(theme, brush);
        Color behind = Colour(theme, "ChartPlotBackgroundBrush");
        double most = 0;
        for (int y = Legend; y < Height; y++)
        {
            int[] drawn = [.. Enumerable.Range(0, Width).Where(x => IsLine(((y * Width) + x) * 4))];
            if (drawn.Length > 0 && drawn[^1] - drawn[0] > Width / 2)
            {
                most = Math.Max(most, drawn.Length / (double)(drawn[^1] - drawn[0] + 1));
            }
        }

        return most;

        bool IsLine(int at)
        {
            Color pixel = Color.FromRgb(pixels[at + 2], pixels[at + 1], pixels[at]);
            return Distance(pixel, line) < Distance(pixel, behind) / 2;
        }

        static double Distance(Color one, Color other) => Math.Sqrt(
            Math.Pow(one.R - other.R, 2) +
            Math.Pow(one.G - other.G, 2) +
            Math.Pow(one.B - other.B, 2));
    }

    private static Color Colour(ResourceDictionary theme, string key) =>
        theme[key] is SolidColorBrush brush
            ? brush.Color
            : throw new AssertFailedException($"The theme has no {key}.");

    private static IEnumerable<(string Key, Color Colour)> AllColours(ResourceDictionary theme)
    {
        foreach (DictionaryEntry entry in theme)
        {
            if (entry.Value is SolidColorBrush { Color.A: > 0 } brush)
            {
                yield return ((string)entry.Key, brush.Color);
            }
            else if (entry.Value is Color colour)
            {
                yield return ((string)entry.Key, colour);
            }
        }
    }

    /// <summary>Null for white, black and grey, which have none.</summary>
    private static double? Hue(Color colour)
    {
        int most = Math.Max(colour.R, Math.Max(colour.G, colour.B));
        int least = Math.Min(colour.R, Math.Min(colour.G, colour.B));
        double range = most - least;
        if (range < 4)
        {
            return null;
        }

        double sixth = most == colour.R ? (colour.G - colour.B) / range
            : most == colour.G ? 2 + ((colour.B - colour.R) / range)
            : 4 + ((colour.R - colour.G) / range);
        return ((sixth * 60) + 360) % 360;
    }

    private static ResourceDictionary LoadTheme()
    {
        if (!UriParser.IsKnownScheme("pack"))
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        }

        Application.ResourceAssembly ??= typeof(TelemetryChart).Assembly;
        return new ResourceDictionary
        {
            Source = new Uri(
                "pack://application:,,,/BladeControl.UI;component/Themes/DarkTheme.xaml",
                UriKind.Absolute)
        };
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ??
            throw new InvalidOperationException("Could not locate BladeControl.sln from the test output.");
    }

    private static void OnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "Theme test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }

    // A number, or a colour by its name. "Transparent" is no colour.
    [GeneratedRegex(
        """=\s*"\#[0-9A-Fa-f]{3,8}"|(Foreground|Background|Fill|Stroke|Color|\w*Brush)="(?!Transparent")[A-Za-z]+"|Property="(Foreground|Background|Fill|Stroke|\w*Brush)"\s+Value="(?!Transparent")[A-Za-z]+"|FontFamily="[^{]""")]
    private static partial Regex ColourInMarkup();

    [GeneratedRegex(
        """(?:"\#[0-9A-Fa-f]{6,8}")|Color\.From\w+|\b(Colors|Brushes)\.(?!Transparent\b)\w+|new FontFamily\(""")]
    private static partial Regex ColourInCode();
}
