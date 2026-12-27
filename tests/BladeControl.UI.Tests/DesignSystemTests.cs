using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Guards the shared design system: the tokens pages bind to, the compact styles' link to
/// their full-size counterparts, and TelemetryChart taking its colours from the theme.
/// These assert structure and resolution, never rendered pixel values.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DesignSystemTests
{
    private static readonly string[] RequiredBrushKeys =
    [
        "WindowBackgroundBrush", "SurfaceBrush", "SurfaceRaisedBrush", "SurfaceHoverBrush",
        "TransparentBrush", "BorderBrush", "BorderStrongBrush",
        "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush",
        "AccentBrush", "AccentSoftBrush",
        "GoodBrush", "WarningBrush", "DangerBrush", "NeutralBrush", "MutedBrush",
        "GoodBackgroundBrush", "WarningBackgroundBrush", "DangerBackgroundBrush",
        "NeutralBackgroundBrush", "MutedBackgroundBrush",
        "ChartPlotBackgroundBrush", "ChartPlotBorderBrush", "ChartGridBrush",
        "CpuBrush", "GpuBrush", "FanTargetBrush", "WarningTextBrush", "DangerTextBrush"
    ];

    private static readonly string[] RequiredCornerRadiusKeys =
    [
        "ControlCornerRadius", "PanelCornerRadius", "CardCornerRadius",
        "WindowCornerRadius"
    ];

    private static readonly string[] RequiredThicknessKeys =
    [
        "PageContentMargin", "CardGapMargin", "SectionGapMargin",
        "LabelValueMargin", "MetricValueMargin", "ValueCaptionMargin"
    ];

    /// <summary>
    /// Every interactive control the theme styles must also style the surface a user reads
    /// text off, not only the one they click.
    /// </summary>
    /// <remarks>
    /// ComboBox styled the closed field but not ComboBoxItem, so the popup fell back to system
    /// defaults: in a dark theme that renders near-black text on a near-black list. The items
    /// were present, selectable, and effectively invisible. Styling the closed control is the
    /// easy half; the popup is where the text actually has to be read.
    /// </remarks>
    [TestMethod]
    public void ComboBoxPopupItemsAreStyledAndNotLeftToSystemDefaults() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();

        var itemStyle = theme[typeof(ComboBoxItem)] as Style;
        Assert.IsNotNull(
            itemStyle,
            "ComboBoxItem must be styled, or the dropdown inherits unreadable system colours.");

        Setter? foreground = itemStyle!.Setters.OfType<Setter>()
            .FirstOrDefault(setter => setter.Property == Control.ForegroundProperty);
        Setter? background = itemStyle.Setters.OfType<Setter>()
            .FirstOrDefault(setter => setter.Property == Control.BackgroundProperty);

        Assert.IsNotNull(foreground, "Popup items need an explicit foreground.");
        Assert.IsNotNull(background, "Popup items need an explicit background.");

        var closed = theme[typeof(ComboBox)] as Style;
        Setter? closedForeground = closed!.Setters.OfType<Setter>()
            .FirstOrDefault(setter => setter.Property == Control.ForegroundProperty);

        // Compare the colour, not the brush: the two setters parse to separate SolidColorBrush
        // instances, so reference equality would fail even when they render identically.
        Assert.AreEqual(
            ((SolidColorBrush)closedForeground!.Value).Color,
            ((SolidColorBrush)foreground!.Value).Color,
            "The popup must read the same way as the field it drops out of.");
    });

    /// <summary>
    /// Every control that draws its own chrome must carry an implicit style, so none of them
    /// falls back to the system default in a dark application.
    /// </summary>
    /// <remarks>
    /// WPF compound controls create several more controls inside their templates and popup
    /// trees. The failures caught here have all rendered as system-white chrome: scrollbar
    /// tracks, checkbox glyphs, tooltip and context-menu surfaces, the Expander disclosure
    /// button, the closed ComboBox, and the DataGrid editor and headers. Recolouring the outer
    /// owner cannot reach those parts, so this asserts a Template rather than merely a style.
    /// <para>ScrollViewer is deliberately absent from the list. It draws no chrome of its own:
    /// what a user sees are its ScrollBars, templated above, plus the small square where a
    /// vertical and a horizontal bar meet. Every ScrollViewer in this application sets
    /// <c>HorizontalScrollBarVisibility="Disabled"</c>, so that square is unreachable. A
    /// template was written for it and then removed — giving the bar its own grid column
    /// narrowed the content enough that a Diagnostics label ran into its own value, which is a
    /// visible defect traded for chrome nobody can see. If a surface ever scrolls horizontally,
    /// template it then, and check the layout when doing so.</para>
    /// </remarks>
    [TestMethod]
    public void EveryChromeBearingControlIsTemplatedAndNotLeftToSystemDefaults() =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();

            Type[] mustBeTemplated =
            [
                typeof(ScrollBar),
                typeof(CheckBox), typeof(Slider), typeof(ToggleButton),
                typeof(TextBox), typeof(ComboBox), typeof(ComboBoxItem), typeof(Expander),
                typeof(ToolTip), typeof(ContextMenu), typeof(MenuItem), typeof(Separator),
                typeof(DataGridColumnHeader), typeof(DataGridRowHeader), typeof(DataGridCell)
            ];

            foreach (Type control in mustBeTemplated)
            {
                var style = theme[control] as Style;
                Assert.IsNotNull(
                    style,
                    $"{control.Name} has no implicit style, so it renders with light system " +
                    "chrome against this theme's dark surfaces.");

                bool templated = style!.Setters.OfType<Setter>().Any(
                    setter => setter.Property == Control.TemplateProperty);
                Assert.IsTrue(
                    templated,
                    $"{control.Name} must be templated, not merely recoloured — the parts that " +
                    "read as bright holes in a dark surface are drawn by the default template.");
            }
        });

    /// <summary>
    /// The keyed checkbox variant must extend the themed one rather than replace it, so it
    /// keeps the dark box glyph and changes only what "subtle" means.
    /// </summary>
    [TestMethod]
    public void SubtleCheckBoxKeepsTheThemedBoxGlyph() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();

        var subtle = theme["SubtleCheckBoxStyle"] as Style;
        Assert.IsNotNull(subtle, "SubtleCheckBoxStyle must exist.");
        Assert.IsNotNull(
            subtle!.BasedOn,
            "SubtleCheckBoxStyle must be BasedOn the implicit CheckBox style. Standing alone " +
            "it silently drops the template and the system's white box comes back.");
        Assert.AreEqual(
            typeof(CheckBox),
            subtle.BasedOn!.TargetType,
            "SubtleCheckBoxStyle must extend the CheckBox style, not some other control's.");
    });

    /// <summary>
    /// A box whose state is not known must not look like an empty one, and it is mostly locked then.
    /// </summary>
    [TestMethod]
    public void AnUnknownTickHasADashAlsoWhileItIsLocked() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        var box = new CheckBox { Style = (Style)theme["SubtleCheckBoxStyle"], Content = "Box" };
        var window = new Window
        {
            Width = 260,
            Height = 120,
            Content = box,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false
        };
        window.Resources.MergedDictionaries.Add(theme);
        try
        {
            window.Show();
            foreach (bool isOpen in new[] { true, false })
            {
                box.IsEnabled = isOpen;
                foreach (bool? state in new bool?[] { null, false, true })
                {
                    box.IsChecked = state;
                    window.UpdateLayout();
                    string what = $"{(isOpen ? "open" : "locked")}, {state?.ToString() ?? "not known"}";
                    Assert.AreEqual(state is null, Mark("Dash").IsVisible, $"The dash: {what}");
                    Assert.AreEqual(state == true, Mark("Tick").IsVisible, $"The tick: {what}");
                }

                Assert.AreEqual(
                    ((SolidColorBrush)theme[isOpen ? "AccentBrush" : "TextMutedBrush"]).Color,
                    ((SolidColorBrush)Mark("Dash").Stroke).Color,
                    "A locked dash is as quiet as a locked tick.");
            }
        }
        finally
        {
            window.Close();
        }

        System.Windows.Shapes.Path Mark(string name) =>
            (System.Windows.Shapes.Path)box.Template.FindName(name, box);
    });

    /// <summary>
    /// The DataGrid editor must opt back into the implicit TextBox style because WPF assigns
    /// DataGridTextColumn.DefaultEditingElementStyle directly and otherwise skips it.
    /// </summary>
    /// <remarks>
    /// This catches the actual curve-editor failure: entering a cell created a stock white
    /// TextBox, and conversion failures used the stock square validation outline. A keyed style
    /// that copied only colours would still lose both templates, so the BasedOn link is the
    /// discriminating assertion.
    /// </remarks>
    [TestMethod]
    public void DataGridEditorVariantKeepsTheThemedTextBoxAndValidationChrome() =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();
            var textBox = (Style)theme[typeof(TextBox)];
            var editor = theme["DataGridEditorTextBoxStyle"] as Style;

            Assert.IsNotNull(editor, "The curve editor needs a keyed in-cell TextBox style.");
            Assert.AreSame(
                textBox,
                editor!.BasedOn,
                "DataGridEditorTextBoxStyle must extend the implicit TextBox style so WPF's " +
                "sealed light default cannot replace its template.");
            Assert.IsInstanceOfType<ControlTemplate>(
                EffectiveSetterValue(editor, Control.TemplateProperty),
                "The in-cell editor must retain the dark TextBox template.");
            Assert.IsInstanceOfType<ControlTemplate>(
                EffectiveSetterValue(editor, Validation.ErrorTemplateProperty),
                "Invalid numeric input must retain the themed validation outline.");
        });

    /// <summary>
    /// The actual TextBox fallback menu uses private framework subclasses, so implicit styles
    /// for ContextMenu and MenuItem cannot theme it. The TextBox must provide public controls
    /// explicitly, with the standard commands still routed to the edited field.
    /// </summary>
    [TestMethod]
    public void TextBoxRightClickMenuUsesThePublicThemedControlsAndKeepsCommandTargets() =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();
            var textBox = new TextBox { Text = "editable" };
            var window = new Window
            {
                Width = 260,
                Height = 120,
                Content = textBox,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false
            };
            window.Resources.MergedDictionaries.Add(theme);

            try
            {
                window.Show();
                window.UpdateLayout();

                ContextMenu? menu = textBox.ContextMenu;
                Assert.IsNotNull(
                    menu,
                    "A null ContextMenu lets WPF create its private, unthemeable editor menu.");
                Assert.AreEqual(
                    typeof(ContextMenu),
                    menu!.GetType(),
                    "The real editor menu must use the public ContextMenu type that the theme styles.");

                menu.PlacementTarget = textBox;
                menu.IsOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.AreSame(
                    theme[typeof(ContextMenu)],
                    menu.Style,
                    "The opened editor menu must resolve the implicit dark ContextMenu style.");

                MenuItem[] items = menu.Items.OfType<MenuItem>().ToArray();
                Assert.AreEqual(
                    3,
                    menu.Items.Count,
                    ".NET 8's stock plain-TextBox menu is exactly Cut, Copy and Paste, with no " +
                    "additional commands or separators.");
                CollectionAssert.AreEqual(
                    new object[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste },
                    items.Select(item => item.Command).ToArray(),
                    "Replacing WPF's private menu must retain the standard editing commands.");

                foreach (MenuItem item in items)
                {
                    Assert.AreEqual(
                        typeof(MenuItem),
                        item.GetType(),
                        "Editor commands must use the public MenuItem type that the theme styles.");
                    Assert.AreSame(
                        theme[typeof(MenuItem)],
                        item.Style,
                        "Every real editor command must resolve the implicit dark MenuItem style.");
                    Assert.AreSame(
                        textBox,
                        item.CommandTarget,
                        "Cut, Copy and Paste must still target the TextBox across the popup tree.");
                }

                menu.IsOpen = false;
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>
    /// ComboBox owns keyboard focus; its template ToggleButton is only a mouse hit target.
    /// Leaving that child focusable inserts a second Tab stop for every ComboBox.
    /// </summary>
    [TestMethod]
    public void ComboBoxTemplateContributesExactlyOneKeyboardTabStop() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        var before = new Button { Content = "Before" };
        var comboBox = new ComboBox
        {
            ItemsSource = new[] { "Alpha", "Beta" },
            SelectedIndex = 0
        };
        var after = new Button { Content = "After" };
        var panel = new StackPanel();
        _ = panel.Children.Add(before);
        _ = panel.Children.Add(comboBox);
        _ = panel.Children.Add(after);

        var window = new Window
        {
            Width = 280,
            Height = 180,
            Content = panel,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false
        };
        window.Resources.MergedDictionaries.Add(theme);

        try
        {
            window.Show();
            _ = window.Activate();
            window.UpdateLayout();
            _ = comboBox.ApplyTemplate();

            var toggle = comboBox.Template.FindName("DropDownToggle", comboBox) as ToggleButton;
            Assert.IsNotNull(toggle, "The ComboBox template must expose its drop-down toggle.");
            Assert.IsFalse(toggle!.Focusable, "The template toggle must not steal keyboard focus.");
            Assert.IsFalse(toggle.IsTabStop, "The template toggle must not add a second Tab stop.");
            Assert.AreEqual(
                ClickMode.Press,
                toggle.ClickMode,
                "The popup should open on the standard ComboBox press gesture.");

            Assert.IsTrue(before.Focus(), "The focus probe could not focus its leading control.");
            Assert.IsTrue(
                before.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)),
                "Tab navigation could not move from the leading control.");
            Assert.AreSame(comboBox, Keyboard.FocusedElement, "The ComboBox must be the next Tab stop.");
            Assert.IsTrue(
                comboBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)),
                "Tab navigation could not move past the ComboBox.");
            Assert.AreSame(
                after,
                Keyboard.FocusedElement,
                "Tab must leave the ComboBox in one step instead of stopping on its template child.");
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public void ThemeDefinesEveryTokenThePagesBindTo() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();

        foreach (string key in RequiredBrushKeys)
        {
            Assert.IsInstanceOfType<Brush>(theme[key], $"{key} must be a brush.");
        }

        foreach (string key in RequiredCornerRadiusKeys)
        {
            Assert.IsInstanceOfType<CornerRadius>(theme[key], $"{key} must be a CornerRadius.");
        }

        foreach (string key in RequiredThicknessKeys)
        {
            Assert.IsInstanceOfType<Thickness>(theme[key], $"{key} must be a Thickness.");
        }
    });

    [TestMethod]
    public void CompactStylesExtendTheirFullSizeCounterpartsRatherThanForkingTheTheme() =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();

            AssertBasedOn(theme, "CompactPrimaryButtonStyle", "PrimaryButtonStyle");
            AssertBasedOn(theme, "CompactSecondaryButtonStyle", "SecondaryButtonStyle");
            AssertBasedOn(theme, "CompactGhostButtonStyle", "GhostButtonStyle");
            AssertBasedOn(theme, "CompactIconButtonStyle", "GhostButtonStyle");
            AssertBasedOn(theme, "CompactTitleTextStyle", "SectionTitleTextStyle");
            AssertBasedOn(theme, "CompactMetricTextStyle", "MetricTextStyle");
            AssertBasedOn(theme, "CompactCaptionTextStyle", "CaptionTextStyle");
            AssertBasedOn(theme, "CompactStatusTextStyle", "CaptionTextStyle");
        });

    /// <summary>
    /// A named TextBlock style replaces the implicit one instead of extending it, so any
    /// compact text style that forgets Display formatting silently re-rasterises its glyphs.
    /// </summary>
    [TestMethod]
    public void CompactTextStylesKeepDisplayFormattingLikeTheImplicitTextBlockStyle() =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();
            string[] keys =
            [
                "CompactTitleTextStyle", "CompactMetricTextStyle",
                "CompactCaptionTextStyle", "CompactStatusTextStyle"
            ];

            foreach (string key in keys)
            {
                var style = (Style)theme[key];
                Assert.AreEqual(
                    TextFormattingMode.Display,
                    EffectiveSetterValue(style, TextOptions.TextFormattingModeProperty),
                    $"{key} must restate TextFormattingMode=Display.");
            }
        });

    /// <summary>
    /// The chart must not carry its own copy of the palette; a re-added static brush, pen or
    /// colour constant would drift away from DarkTheme.xaml exactly as it did before.
    /// </summary>
    [TestMethod]
    public void TelemetryChartHoldsNoPrivatePaletteConstants()
    {
        FieldInfo[] offenders = typeof(TelemetryChart)
            .GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field => field.FieldType == typeof(Brush) ||
                field.FieldType == typeof(Pen) ||
                field.FieldType == typeof(Color) ||
                typeof(Brush).IsAssignableFrom(field.FieldType))
            .ToArray();

        Assert.AreEqual(
            0,
            offenders.Length,
            "TelemetryChart must resolve colours from the theme, but declares: " +
                string.Join(", ", offenders.Select(field => field.Name)));
    }

    /// <summary>
    /// Proves resolution actually reaches the theme: the same control renders differently
    /// when a theme brush changes, which is what "follows future palette changes" means.
    /// </summary>
    [TestMethod]
    public void TelemetryChartRendersFromTheThemeSoPaletteChangesReachIt() => OnStaThread(() =>
    {
        byte[] baseline = RenderChart(theme => theme);
        byte[] repainted = RenderChart(theme =>
        {
            theme["WindowBackgroundBrush"] = Brushes.Magenta;
            return theme;
        });

        Assert.AreEqual(baseline.Length, repainted.Length);
        CollectionAssert.AreNotEqual(
            baseline,
            repainted,
            "Changing a theme brush must change what TelemetryChart draws.");
    });

    private static byte[] RenderChart(Func<ResourceDictionary, ResourceDictionary> configure)
    {
        var host = new Border { Width = 320, Height = 200 };
        host.Resources.MergedDictionaries.Add(configure(LoadTheme()));
        var chart = new TelemetryChart();
        host.Child = chart;

        host.Measure(new Size(320, 200));
        host.Arrange(new Rect(0, 0, 320, 200));
        host.UpdateLayout();

        var target = new RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
        target.Render(host);
        byte[] pixels = new byte[320 * 200 * 4];
        target.CopyPixels(pixels, 320 * 4, 0);
        return pixels;
    }

    [DataTestMethod]
    [DataRow(95.0, 90.0)]
    [DataRow(77.0, 75.0)]
    [DataRow(100.0, null)]
    [DataRow(null, null)]
    public void ALineHasItsMarkAndItsYellowPartWhereTheServiceSaid(double? mark, double? fullFans) =>
        OnStaThread(() =>
        {
            ResourceDictionary theme = LoadTheme();
            var bar = new LimitBar
            {
                Line = new TakeoverLine(ChartLine.Cpu, 61.5, false, mark, fullFans, "words")
            };
            var host = new Border { Child = bar };
            host.Resources.MergedDictionaries.Add(theme);
            host.Measure(new Size(192, 17));
            host.Arrange(new Rect(0, 0, 192, 17));

            // 60 degrees on 180 units, after 6 for half a sign at the edge.
            Rect? white = PlaceOf("TextPrimaryBrush");
            Rect? yellow = PlaceOf("WarningBrush");
            Assert.AreEqual(mark is not null, white is not null);
            Assert.AreEqual(fullFans is not null, yellow is not null);
            if (mark is { } at && white is { } drawn)
            {
                Assert.AreEqual(6 + ((at - 40) * 3), drawn.Left + (drawn.Width / 2), 1);
            }

            if (fullFans is { } from && yellow is { } part)
            {
                Assert.AreEqual(6 + ((from - 40) * 3), part.Left, 0.5);
                Assert.AreEqual(186, part.Right, 0.5);
            }

            Rect? PlaceOf(string brush) => VisualTreeHelper.GetDrawing(bar)?.Children
                .OfType<GeometryDrawing>()
                .Where(drawing => drawing.Brush == theme[brush])
                .Select(drawing => (Rect?)drawing.Bounds)
                .SingleOrDefault();
        });

    /// <summary>
    /// On 400 by 226 the plot is 360 wide and 200 high, so a degree is 5.8 wide after 46, and 1,000
    /// RPM are 66.7 high above 208.
    /// </summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheCurvesGoThroughTheServicesPoints(bool isInUse) => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        BladeControl.Runtime.StoredThermalCurveDocument curve =
            Ipc.RuntimeUiSampleData.DefaultCurve();
        var chart = new CurveChart
        {
            Picture = isInUse
                ? new CurvePicture(
                    curve.Cpu,
                    curve.Gpu,
                    true,
                    new(90, 95, 100),
                    new(75, 77, 79),
                    new AskedFor(4100, 75, "words"))
                : new CurvePicture(curve.Cpu, curve.Gpu, Fixed: (3500, 4200))
        };
        var host = new Border { Child = chart };
        host.Resources.MergedDictionaries.Add(theme);
        host.Measure(new Size(400, 226));
        host.Arrange(new Rect(0, 0, 400, 226));
        GeometryDrawing[] drawn =
            [.. VisualTreeHelper.GetDrawing(chart)!.Children.OfType<GeometryDrawing>()];

        foreach ((string brush, IReadOnlyList<BladeControl.Runtime.StoredThermalCurvePoint> points) in new[]
        {
            ("CpuBrush", curve.Cpu), ("GpuBrush", curve.Gpu)
        })
        {
            GeometryDrawing line = drawn.Single(item => item.Pen?.Brush == theme[brush]);
            Assert.AreEqual(isInUse ? 2.5 : 1.25, line.Pen.Thickness, brush);
            Assert.AreEqual(brush == "GpuBrush", line.Pen.DashStyle.Dashes.Count > 0);
            foreach (BladeControl.Runtime.StoredThermalCurvePoint point in points)
            {
                Assert.IsTrue(
                    line.Geometry.StrokeContains(
                        new Pen(Brushes.Black, 1),
                        At(point.TemperatureCelsius, point.Rpm)),
                    $"{brush} at {point.TemperatureCelsius}");
            }

            // Flat before the first point and after the last, as the service does it.
            Assert.IsTrue(line.Geometry.StrokeContains(new Pen(Brushes.Black, 1), At(41, 3000)));
            Assert.IsTrue(line.Geometry.StrokeContains(new Pen(Brushes.Black, 1), At(99, 5000)));
        }

        GeometryDrawing[] yellow =
            [.. drawn.Where(item => item.Pen?.Brush == theme["WarningBrush"])];
        GeometryDrawing[] white = [.. drawn.Where(item => item.Brush == theme["TextPrimaryBrush"])];
        GeometryDrawing[] flat =
            [.. drawn.Where(item => item.Pen?.Brush == theme["TextPrimaryBrush"])];
        if (isInUse)
        {
            CollectionAssert.AreEqual(
                new[] { Math.Round(At(90, 0).X), Math.Round(At(75, 0).X) },
                yellow.Select(item => Math.Floor(item.Geometry.Bounds.Left)).ToArray(),
                "Where full fans begin.");
            Rect dot = white.Single().Bounds;
            Assert.AreEqual(At(75, 4100).X, dot.Left + (dot.Width / 2), 0.5);
            Assert.AreEqual(At(75, 4100).Y, dot.Top + (dot.Height / 2), 0.5);
            Assert.AreEqual(0, flat.Length);
        }
        else
        {
            Assert.AreEqual(0, yellow.Length);
            Assert.AreEqual(0, white.Length);
            CollectionAssert.AreEqual(
                new[] { Math.Round(At(0, 3500).Y), Math.Round(At(0, 4200).Y) },
                flat.Select(item => Math.Round(item.Geometry.Bounds.Top)).ToArray(),
                "A flat line for each fan.");
        }

        static Point At(double temperature, double rpm) =>
            new(46 + ((temperature - 40) * 5.8), 208 - ((rpm - 2000) / 1000 * 200 / 3));
    });

    /// <summary>Whatever the speeds are, both curves keep a name that can be read.</summary>
    [TestMethod]
    public void NoLineGoesThroughTheNameOfACurve() => OnStaThread(() =>
    {
        ResourceDictionary theme = LoadTheme();
        BladeControl.Runtime.StoredThermalCurveDocument curve =
            Ipc.RuntimeUiSampleData.DefaultCurve();
        var chart = new CurveChart();
        var host = new Border { Child = chart };
        host.Resources.MergedDictionaries.Add(theme);
        for (int rpm = 2000; rpm <= 5000; rpm += 100)
        {
            AssertNamesAreFree(new CurvePicture(curve.Cpu, curve.Gpu, Fixed: (rpm, rpm)));
            AssertNamesAreFree(new CurvePicture(curve.Cpu, curve.Gpu, Fixed: (rpm, 4200)));
        }

        for (int step = 0; step <= 20; step++)
        {
            foreach (double fullFans in new[] { 75d, 87d })
            {
                AssertNamesAreFree(new CurvePicture(
                    curve.Cpu,
                    curve.Gpu,
                    true,
                    new(90, 95, 100),
                    new(fullFans, fullFans + 2, fullFans + 4),
                    new AskedFor(3000 + (step * 100), 50 + (step * 1.9), "words")));
            }
        }

        void AssertNamesAreFree(CurvePicture picture)
        {
            chart.Picture = picture;
            chart.InvalidateVisual();
            host.Measure(new Size(520, 210));
            host.Arrange(new Rect(0, 0, 520, 210));
            host.UpdateLayout();
            Drawing[] drawn = [.. Parts(VisualTreeHelper.GetDrawing(chart)!)];
            Rect[] names = [.. drawn.OfType<GlyphRunDrawing>()
                .Where(text => text.ForegroundBrush == theme["CpuBrush"] ||
                    text.ForegroundBrush == theme["GpuBrush"])
                .Select(text => text.Bounds)];
            Assert.AreEqual(2, names.Length);
            foreach (GeometryDrawing line in drawn.OfType<GeometryDrawing>().Where(item =>
                item.Pen?.Brush == theme["TextPrimaryBrush"] ||
                item.Pen?.Brush == theme["TextMutedBrush"] ||
                item.Pen?.Brush == theme["BorderBrush"] ||
                item.Pen?.Brush == theme["WarningBrush"]))
            {
                Assert.IsFalse(
                    names.Any(name => name.IntersectsWith(line.Bounds)),
                    $"A line at {line.Bounds} goes through a name, with {picture.Fixed} {picture.Now}");
            }

            // A name right beside the dot would read as the name of the dot.
            foreach (GeometryDrawing dot in drawn.OfType<GeometryDrawing>().Where(item =>
                item.Brush == theme["TextPrimaryBrush"] && item.Geometry is EllipseGeometry))
            {
                Assert.IsFalse(
                    names.Any(name => name.IntersectsWith(Rect.Inflate(dot.Bounds, 12, 12))),
                    $"A name stands beside the dot, with {picture.Now}");
            }
        }

        static IEnumerable<Drawing> Parts(Drawing drawing) => drawing is DrawingGroup group
            ? group.Children.SelectMany(Parts)
            : [drawing];
    });

    /// <summary>What may go goes in its order, and comes back.</summary>
    [TestMethod]
    public void WhenItGetsTightTheGraphGoesFirst() => OnStaThread(() =>
    {
        var stack = new RoomStack();
        FrameworkElement wanted = Part(100);
        FrameworkElement lines = Part(50);
        FrameworkElement words = Part(20);
        FrameworkElement space = Part(17);
        FrameworkElement lessSpace = Part(7);
        FrameworkElement graph = Part(80);
        RoomStack.SetUpTo(lines, 1);
        RoomStack.SetFrom(words, 2);
        RoomStack.SetUpTo(space, 2);
        RoomStack.SetFrom(lessSpace, 3);
        RoomStack.SetUpTo(graph, 0);

        AssertShows(247, 247, wanted, lines, space, graph);
        AssertShows(246, 167, wanted, lines, space);
        AssertShows(166, 137, wanted, words, space);
        AssertShows(136, 127, wanted, words, lessSpace);
        AssertShows(90, 127, wanted, words, lessSpace);
        AssertShows(300, 247, wanted, lines, space, graph);
        Assert.AreEqual(80 + 53, graph.RenderSize.Height, "The graph gets what is left over.");

        FrameworkElement Part(double height)
        {
            var part = new Border { MinHeight = height };
            stack.Children.Add(part);
            return part;
        }

        void AssertShows(double room, double height, params FrameworkElement[] shown)
        {
            stack.Room = room;
            stack.Measure(new Size(300, double.PositiveInfinity));
            stack.Arrange(new Rect(0, 0, 300, Math.Max(room, stack.DesiredSize.Height)));
            Assert.AreEqual(height, stack.DesiredSize.Height, $"{room}");
            CollectionAssert.AreEqual(
                shown,
                stack.Children.Cast<FrameworkElement>()
                    .Where(part => part.Visibility == Visibility.Visible)
                    .ToArray(),
                $"{room}");
        }
    });

    /// <summary>
    /// With less room the parts are too high for a moment. The scroll bar of that moment goes again, also
    /// when a sentence beside it takes a line more.
    /// </summary>
    [TestMethod]
    public void NoScrollBarStaysWhereEverythingFitsWithoutIt() => OnStaThread(() =>
    {
        var stack = new RoomStack { Room = 120 };
        var graph = new Border { MinHeight = 40 };
        RoomStack.SetUpTo(graph, 0);
        _ = stack.Children.Add(new Border { MinHeight = 60 });
        _ = stack.Children.Add(new Sentence());
        _ = stack.Children.Add(graph);
        var viewer = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        LayOut(120);
        Assert.AreEqual(Visibility.Collapsed, viewer.ComputedVerticalScrollBarVisibility);
        Assert.AreEqual(120, stack.DesiredSize.Height);

        LayOut(80);
        Assert.AreEqual(Visibility.Visible, viewer.ComputedVerticalScrollBarVisibility);
        stack.Room = 80;
        viewer.UpdateLayout();
        Assert.AreEqual(Visibility.Collapsed, viewer.ComputedVerticalScrollBarVisibility);
        Assert.AreEqual(80, stack.DesiredSize.Height);

        void LayOut(double height)
        {
            viewer.Measure(new Size(300, height));
            viewer.Arrange(new Rect(0, 0, 300, height));
            viewer.UpdateLayout();
        }
    });

    /// <summary>One line at the whole width of 300, and two beside a scroll bar.</summary>
    private sealed class Sentence : FrameworkElement
    {
        protected override Size MeasureOverride(Size availableSize) =>
            new(0, availableSize.Width < 295 ? 40 : 20);
    }

    /// <summary>
    /// The caption style wraps, because captions carry the qualifying prose.
    /// </summary>
    /// <remarks>
    /// Captions are where every surface explains what a reading means and why a control is
    /// unavailable — including the sentence saying a fan value is a command rather than a
    /// tachometer reading. None of the text styles set TextWrapping, so those sentences were
    /// clipped at the panel edge, and a clipped qualifier reads as a stronger claim than the
    /// full one. Eyebrows and metrics are excluded deliberately: short labels and single values
    /// are broken by wrapping, not saved by it.
    /// </remarks>
    [TestMethod]
    public void CaptionTextWrapsAndShortLabelStylesDoNot()
    {
        ResourceDictionary theme = LoadTheme();

        var caption = (Style)theme["CaptionTextStyle"];
        Assert.AreEqual(
            TextWrapping.Wrap,
            Setter(caption, TextBlock.TextWrappingProperty),
            "Caption prose must wrap rather than clip.");

        foreach (string key in new[] { "EyebrowTextStyle", "MetricTextStyle" })
        {
            Assert.IsNull(
                Setter((Style)theme[key], TextBlock.TextWrappingProperty),
                $"{key} labels a single short value and must not wrap.");
        }
    }

    /// <summary>The value a style sets for a property, or null if it sets none.</summary>
    private static object? Setter(Style style, DependencyProperty property)
    {
        for (Style? current = style; current is not null; current = current.BasedOn)
        {
            foreach (SetterBase entry in current.Setters)
            {
                if (entry is Setter setter && setter.Property == property)
                {
                    return setter.Value;
                }
            }
        }

        return null;
    }

    private static ResourceDictionary LoadTheme()
    {
        // These tests load the theme without constructing an Application (only one may
        // exist per AppDomain, and WpfViewSmokeTests owns that one). Registering the pack
        // scheme and naming the resource assembly is what an Application would otherwise
        // do, and resolves to the same assembly it would pick.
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

    private static void AssertBasedOn(ResourceDictionary theme, string compact, string expected)
    {
        var compactStyle = (Style)theme[compact];
        var expectedStyle = (Style)theme[expected];
        Assert.AreSame(
            expectedStyle,
            compactStyle.BasedOn,
            $"{compact} must be BasedOn {expected} so both surfaces share one identity.");
    }

    private static object? EffectiveSetterValue(Style? style, DependencyProperty property)
    {
        for (Style? current = style; current is not null; current = current.BasedOn)
        {
            foreach (SetterBase setterBase in current.Setters)
            {
                if (setterBase is Setter setter && setter.Property == property)
                {
                    return setter.Value;
                }
            }
        }

        return null;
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
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "Design-system test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }
}
