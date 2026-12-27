using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using BladeControl.Runtime;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Finds words and buttons that are cut off although there was room for them, and locked choices that
/// look as if they could be chosen.
/// </summary>
internal static partial class LayoutCheck
{
    private static readonly SortedSet<string> Found = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Problems => Found;

    /// <summary>The small panel has one height, is on the screen, and shows what it has to.</summary>
    public static void InspectSmallPanel(
        Window window,
        Scenario scenario,
        CompactControlViewModel panel)
    {
        string place = $"small panel, {scenario.Name}";
        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        double height = scenario.PanelHeight ?? CompactWindowPlacement.PanelHeight;
        if (Math.Abs(content.ActualHeight - height) > 0.5)
        {
            Found.Add($"{place}: {content.ActualHeight:0.#} high instead of {height}");
        }

        Rect screen = SystemParameters.WorkArea;
        if (screen.Height >= height &&
            (window.Top < screen.Top - 0.5 || window.Top + window.ActualHeight > screen.Bottom + 0.5))
        {
            Found.Add($"{place}: from {window.Top:0.#} to {window.Top + window.ActualHeight:0.#}, " +
                $"but the screen has {screen.Top:0.#} to {screen.Bottom:0.#}");
        }

        InspectPanel(window, window, place, scenario, panel);
    }

    /// <summary>
    /// In both windows the warning, the message, the button that applies something and the bottom
    /// line are whole and in view without scrolling, with nothing on top.
    /// </summary>
    /// <param name="window">The window the panel is in.</param>
    /// <param name="root">The panel in it.</param>
    /// <param name="place">Names it in a problem.</param>
    /// <param name="scenario">What it has to show.</param>
    /// <param name="panel">What the panel shows it from.</param>
    public static void InspectPanel(
        Window window,
        FrameworkElement root,
        string place,
        Scenario scenario,
        CompactControlViewModel panel)
    {
        foreach (string? words in new[]
        {
            panel.Fans.HasFixedNotice ? panel.Fans.FixedNoticeTitle : null,
            panel.Fans.HasFixedNotice ? panel.Fans.FixedNoticeDetail : null,
            panel.IsFixedOpen ? panel.ApplyNote : null,
            panel.OperationBrief,
            panel.ConnectionText
        })
        {
            if (words is not null &&
                !root.Descendants().OfType<TextBlock>().Any(text =>
                    text.Text == words && IsAlwaysInView(window, text) && WhatCovers(window, text) is null))
            {
                Found.Add($"{place}: \"{words}\" is not whole and in view");
            }
        }

        InspectFanTile(root, place, panel);
        InspectFixedWords(root, place, scenario, panel);
        InspectWhyNot(window, root, place, scenario);
        InspectNoRawReason(window, root, place, panel);
        InspectStressTest(window, root, place, panel);

        if (scenario.HasMessage is { } wanted && wanted != panel.HasOperationMessage)
        {
            Found.Add($"{place}: has {(wanted ? "no" : "a")} message");
        }

        string[] apply = ["Apply", "Apply Fixed", "Start Dynamic Cooling"];
        Button[] shown = [.. root.Descendants().OfType<Button>().Where(button => button.IsVisible)];
        string[] applies = [.. shown.Select(button => button.Content as string ?? string.Empty)
            .Where(name => apply.Contains(name))];
        if (applies.Length > 1 ||
            (scenario.Applies is not null && !applies.Contains(scenario.Applies)))
        {
            Found.Add($"{place}: shows [{string.Join(", ", applies)}] to apply, " +
                $"instead of only \"{scenario.Applies ?? "one"}\"");
        }

        foreach (string name in applies.Concat(["Settings", "Diagnostics", panel.OtherWindowText]))
        {
            Button? button = shown.FirstOrDefault(item => item.Content as string == name);
            if (button is null || !IsAlwaysInView(window, button))
            {
                Found.Add($"{place}: the button \"{name}\" is not whole and in view");
            }
            else if (WhatCovers(window, button) is { } top)
            {
                Found.Add($"{place}: the button \"{name}\" is under {top}");
            }
        }

        ScrollViewer[] scrollers = [.. root.Descendants().OfType<ScrollViewer>()
            .Where(item => item.IsVisible && item.ScrollableHeight > 0)];
        if (scenario.PanelHeight is null &&
            scrollers.Any(item => item.ScrollableHeight > (scenario.MiddleMayScroll ?? 0)))
        {
            Found.Add($"{place}: has to be scrolled although it has its whole height");
        }

        if (scenario.PanelHeight is not null &&
            scrollers.Any(item => item.ScrollableHeight > scenario.MostScroll + 0.5))
        {
            Found.Add($"{place}: scrolls by {scrollers[0].ScrollableHeight:0.#}, " +
                $"more than {scenario.MostScroll}");
        }

        Console.WriteLine($"room    {place}: " + (scrollers.Length > 0
            ? $"{scrollers[0].ScrollableHeight:0.#} too little"
            : $"{Empty(root):0.#} left"));
    }

    /// <summary>
    /// The real speed of both fans and the small words under it stand on one line each and are whole. The
    /// tile of a service that does not read that speed has words on two lines.
    /// </summary>
    private static void InspectFanTile(
        FrameworkElement root,
        string place,
        CompactControlViewModel panel)
    {
        if (!panel.ShowsRealFans)
        {
            return;
        }

        foreach (string name in new[]
        {
            nameof(CompactControlViewModel.FanValue),
            nameof(CompactControlViewModel.FanCaption)
        })
        {
            TextBlock? text = root.Descendants().OfType<TextBlock>().FirstOrDefault(item =>
                item.IsVisible && IsBoundTo(item, name));
            if (text is null)
            {
                Found.Add($"{place}: {name} is not shown");
            }
            else if (text.ActualHeight >= 2 * text.FontSize)
            {
                Found.Add($"{place}: \"{text.Text}\" takes more than one line, " +
                    $"{text.ActualHeight:0.#} high at size {text.FontSize:0.#}");
            }
            else if (CutOff(text) >= SmallestCut)
            {
                Found.Add($"{place}: \"{text.Text}\" is cut off by {CutOff(text):0.#}");
            }
        }
    }

    /// <summary>
    /// The sentence under the slider for Fixed is whole and takes the one line that is kept for it, and
    /// the one beside "Apply Fixed" is not higher than the button. More would be taken from the graph.
    /// </summary>
    private static void InspectFixedWords(
        FrameworkElement root,
        string place,
        Scenario scenario,
        CompactControlViewModel panel)
    {
        const double KeptForOneLine = 19;
        TextBlock? note = panel.CustomNote is { } words
            ? root.Descendants().OfType<TextBlock>().FirstOrDefault(text =>
                text.IsVisible && text.Text == words)
            : null;

        // It stands in the part that scrolls, on a screen that has no room for all of it.
        if (scenario.PanelHeight is null &&
            panel.CustomNote is not null &&
            (note is null || !IsWhole(note) || CutOff(note) >= SmallestCut))
        {
            Found.Add($"{place}: \"{panel.CustomNote}\" is not whole and in view");
        }

        // With the space above it, which takes from the same place.
        if (note is not null &&
            note.ActualHeight + note.Margin.Top + note.Margin.Bottom is var needed &&
            needed > KeptForOneLine)
        {
            Found.Add($"{place}: \"{note.Text}\" needs {needed:0.#}, " +
                $"more than the {KeptForOneLine} kept for it");
        }

        // A reason why nothing can be applied may be longer.
        if (panel.IsFixedOpen &&
            panel.Fans.ProfileBlockedReason is null &&
            root.Descendants().OfType<Button>().FirstOrDefault(button =>
                button.IsVisible && button.Content as string == "Apply Fixed") is { } apply &&
            VisualTreeHelper.GetParent(apply) is Grid row &&
            row.ActualHeight > apply.ActualHeight + 0.5)
        {
            Found.Add($"{place}: the row with \"Apply Fixed\" is {row.ActualHeight:0.#} high, " +
                $"its button only {apply.ActualHeight:0.#}");
        }
    }

    /// <summary>
    /// What keeps Dynamic or Fixed from starting is whole and in view, what to do comes right after it, also for
    /// a screen reader, and the locked button says both.
    /// </summary>
    private static void InspectWhyNot(
        Window window,
        FrameworkElement root,
        string place,
        Scenario scenario)
    {
        if (scenario.SaysWhyNot is not ({ } missing, { } toDo))
        {
            return;
        }

        foreach (string words in new[] { missing, toDo })
        {
            if (!root.Descendants().OfType<TextBlock>().Any(text =>
                text.Text == words && IsAlwaysInView(window, text) && WhatCovers(window, text) is null))
            {
                Found.Add($"{place}: \"{words}\" is not whole and in view");
            }
        }

        string[] read = [.. ReadOut(UIElementAutomationPeer.CreatePeerForElement(root))];
        int at = Array.IndexOf(read, missing);
        if (at < 0 || at + 1 >= read.Length || read[at + 1] != toDo)
        {
            Found.Add($"{place}: a screen reader does not read \"{toDo}\" right after \"{missing}\"");
        }

        Button? start = root.Descendants().OfType<Button>().FirstOrDefault(button =>
            button.IsVisible && button.Content as string == scenario.Applies);
        if (start is null || start.IsEnabled ||
            UIElementAutomationPeer.CreatePeerForElement(start).GetHelpText() != $"{missing} {toDo}")
        {
            Found.Add($"{place}: \"{scenario.Applies}\" is not locked, or does not say why");
        }
    }

    /// <summary>
    /// While Dynamic cannot start, the service's own reasons are on Diagnostics only. A message about
    /// something that was pressed may have the service's words.
    /// </summary>
    private static void InspectNoRawReason(
        Window window,
        FrameworkElement root,
        string place,
        CompactControlViewModel panel)
    {
        if (panel.HasOperationMessage ||
            panel.Connection is not { RuntimeStateName: "Stopped", Doctor.ThermalOwnershipReady: false } connection)
        {
            return;
        }

        string[] raw =
        [
            "provenance", "Provenance", "qualif", "Qualif", "NVML", "HID",
            .. connection.Doctor?.Reasons ?? []
        ];
        foreach (TextBlock text in window.Descendants().OfType<TextBlock>()
            .Where(text => text.IsVisible && !IsIn<DiagnosticsView>(text)))
        {
            foreach (string word in raw.Concat(text.IsDescendantOf(root) ? ["Runtime Core"] : [])
                .Where(word => text.Text.Contains(word, StringComparison.Ordinal)))
            {
                Found.Add($"{place}: \"{text.Text}\" has the service's own \"{word}\"");
            }
        }
    }

    /// <summary>
    /// While a stress test runs, its two lines and "Stop test" are whole and in view without scrolling, and
    /// the button is open whatever else is under way. Without one there is no such button. A load that may
    /// still run is always said. Judged by the test itself, not by what the panel shows it from.
    /// </summary>
    private static void InspectStressTest(
        Window window,
        FrameworkElement root,
        string place,
        CompactControlViewModel panel)
    {
        Button? stop = root.Descendants().OfType<Button>().FirstOrDefault(button =>
            button.IsVisible && button.Content as string == "Stop test");
        if (panel.Connection.RunningTest is not StressTest test)
        {
            if (root.Descendants().OfType<StressStripView>().Any(strip => strip.IsVisible))
            {
                Found.Add($"{place}: there is a strip for a stress test, but no test");
            }

            return;
        }

        bool runs = test is { IsRunning: true, End: null, Refusal: null, CannotConfirm: false };
        if (runs != (stop is not null))
        {
            Found.Add($"{place}: {(runs ? "a test runs, but there is no" : "no test runs, but there is a")} " +
                "button \"Stop test\"");
        }

        if (stop is not null &&
            (!stop.IsEnabled || !IsAlwaysInView(window, stop) || WhatCovers(window, stop) is not null))
        {
            Found.Add($"{place}: \"Stop test\" is not whole, open and in view");
        }

        StressState? state = test.IsStopping ? null : test.State;
        string detail = state is not null ? StressTestWords.Detail(state)
            : test.IsStopping ? StressTestWords.Stopping
            : StressTestWords.Starting;
        string?[] lines = test.CannotConfirm ? [StressTestWords.CannotConfirm]
            : runs ? [StressTestWords.Title(test.Load, state), detail]
            : [panel.StressStrip?.Title];
        foreach (string words in lines.OfType<string>())
        {
            if (!root.Descendants().OfType<TextBlock>().Any(text =>
                text.Text == words && IsAlwaysInView(window, text) && WhatCovers(window, text) is null))
            {
                Found.Add($"{place}: \"{words}\" is not whole and in view");
            }
        }
    }

    /// <summary>By the service's own word: Dynamic runs, or a Fixed is watched.</summary>
    private static bool HasALoop(RuntimeConnection connection) =>
        connection.RuntimeStateName == "Running" ||
        connection.Status?.FixedProtection?.IsWatching == true;

    /// <summary>The names a screen reader finds, one after the other.</summary>
    private static IEnumerable<string> ReadOut(AutomationPeer peer)
    {
        peer.ResetChildrenCache();
        if (peer.IsControlElement() && peer.GetName() is { Length: > 0 } name)
        {
            yield return name;
        }

        foreach (string below in (peer.GetChildren() ?? []).SelectMany(ReadOut))
        {
            yield return below;
        }
    }

    /// <summary>
    /// The panel says for each chip what the service lets it say in this state, and nothing
    /// else: a mark only at a number that holds now, yellow and "takes over" only while Dynamic
    /// runs or Fixed is watched, and nothing at all without the service. Judged by the service's answers, not by the
    /// view model.
    /// </summary>
    /// <param name="window">The panel, or the window it fills.</param>
    /// <param name="place">Names it in a problem.</param>
    /// <param name="scenario">What it has to show.</param>
    /// <param name="connection">What the service answered.</param>
    /// <param name="isSmallPanel">
    /// The scenarios speak of its height. The full window has more, so the graph may stay longer there.
    /// </param>
    public static void InspectLimits(
        FrameworkElement window,
        string place,
        Scenario scenario,
        RuntimeConnection connection,
        bool isSmallPanel = true)
    {
        bool runs = connection.ServiceAnswers && HasALoop(connection);
        (string Chip, double? Mark)[] chips =
        [
            ("CPU", runs
                ? connection.CpuLimits?.HandsOverIfItStays
                : connection.CpuLimits?.SlowsDownAt),
            ("GPU", connection.GpuLimits?.HandsOverIfItStays)
        ];
        if (scenario.IsInFirstSeconds != connection.AreGpuLimitsOnTheirWay &&
            (scenario.IsInFirstSeconds || scenario.Name is "gpu-limits-not-known"))
        {
            Found.Add($"{place}: the limits of the GPU are {(scenario.IsInFirstSeconds ? "not " : "")}" +
                "being read");
        }

        string withoutNumber = connection.AreGpuLimitsOnTheirWay ? "GPU: reading" : "GPU: not known";
        string does = runs ? "takes over" : "slows down";
        TextBlock[] texts = [.. window.Descendants().OfType<TextBlock>().Where(text => text.IsVisible)];
        LimitBar[] bars = [.. window.Descendants().OfType<LimitBar>().Where(bar => bar.IsVisible)];

        string[] said = [.. texts.Select(text => text.Text).Where(text =>
            text.Contains("takes over at", StringComparison.Ordinal) ||
            text.Contains("slows down at", StringComparison.Ordinal) ||
            text.Contains("PU: not known", StringComparison.Ordinal) ||
            text.Contains("GPU: reading", StringComparison.Ordinal))];
        string[] drawn = [.. chips.Select(chip =>
            chip.Mark is { } mark ? $"{does} at {mark}" : Without(chip.Chip))];
        string inWords = string.Join(" · ", chips.Select(chip =>
            chip.Mark is { } mark ? $"{chip.Chip} {does} at {mark}" : Without(chip.Chip)));
        string[] expected = !connection.ServiceAnswers ? []
            : bars.Length > 0 ? drawn
            : [inWords];
        if (!said.SequenceEqual(expected))
        {
            Found.Add($"{place}: says [{string.Join(", ", said)}] about the limits, " +
                $"instead of [{string.Join(", ", expected)}]");
        }

        if (bars.Length != 0 && bars.Length != chips.Length)
        {
            Found.Add($"{place}: draws {bars.Length} lines for the limits");
        }

        foreach ((LimitBar bar, (string chip, double? mark)) in bars.Zip(chips))
        {
            Brush[] brushes = [.. BrushesOf(VisualTreeHelper.GetDrawing(bar))];
            if (brushes.Contains(window.FindResource("TextPrimaryBrush")) != (mark is not null))
            {
                Found.Add($"{place}: the line for the {chip} has {(mark is null ? "a" : "no")} mark");
            }

            if (brushes.Contains(window.FindResource("WarningBrush")) != (runs && mark is not null))
            {
                Found.Add($"{place}: the line for the {chip} has {(runs ? "no" : "a")} yellow part");
            }
        }

        bool explains = texts.Any(text =>
            text.Text.StartsWith("If a chip stays at its white mark", StringComparison.Ordinal));
        if (explains != (runs && bars.Length > 0 && chips.Any(chip => chip.Mark is not null)))
        {
            Found.Add($"{place}: {(explains ? "explains" : "does not explain")} the white mark");
        }

        bool isOld = connection.Telemetry is not null &&
            (connection.IsTelemetryStale || !connection.ServiceAnswers);
        if (isOld != texts.Any(text =>
            text.Text.StartsWith("Old readings, from ", StringComparison.Ordinal) &&
            text.Text.EndsWith(". Not live.", StringComparison.Ordinal) &&
            IsWhole(text)))
        {
            Found.Add($"{place}: the readings are {(isOld ? "old" : "of now")}, but it says otherwise");
        }

        foreach (FrameworkElement part in texts
            .Where(text => said.Contains(text.Text) || text.Text.StartsWith("If a chip", StringComparison.Ordinal))
            .Concat<FrameworkElement>(bars))
        {
            if (scenario is { PanelHeight: null, MiddleMayScroll: null } && !IsWhole(part))
            {
                Found.Add($"{place}: {(part as TextBlock)?.Text ?? part.GetType().Name} is cut off");
            }
        }

        Console.WriteLine($"limits  {place}: {(bars.Length > 0 ? "lines" : "words")} " +
            $"[{string.Join(", ", said)}]");
        InspectGraph(window, place, scenario, isSmallPanel);

        string Without(string chip) => chip == "GPU" ? withoutNumber : $"{chip}: not known";
    }

    /// <summary>The last two minutes are there when the scenario says so, and whole.</summary>
    /// <param name="window">The panel, or the window it fills.</param>
    /// <param name="place">Names it in a problem.</param>
    /// <param name="scenario">What it has to show.</param>
    /// <param name="isSmallPanel">As in <see cref="InspectLimits"/>.</param>
    public static void InspectGraph(
        FrameworkElement window,
        string place,
        Scenario scenario,
        bool isSmallPanel = true)
    {
        HistoryGraph? graph = window.Descendants().OfType<HistoryGraph>()
            .FirstOrDefault(item => item.IsVisible);
        bool? hasGraph = scenario.Name.StartsWith("mix-", StringComparison.Ordinal)
            ? false
            : scenario.HasGraph;
        if (hasGraph is { } wanted && wanted != (graph is not null) && (wanted || isSmallPanel))
        {
            Found.Add($"{place}: {(wanted ? "does not show" : "shows")} the last two minutes");
        }

        if (graph is not null &&
            scenario is { PanelHeight: null, MiddleMayScroll: null } &&
            !IsWhole(graph))
        {
            Found.Add($"{place}: the last two minutes are cut off");
        }

        Rect[] words = [.. WordsOf(graph is null ? null : VisualTreeHelper.GetDrawing(graph))];
        if (words.Where((word, index) => words.Skip(index + 1).Any(word.IntersectsWith)).Any())
        {
            Found.Add($"{place}: two numbers of the last two minutes touch");
        }

        Console.WriteLine($"graph   {place}: " +
            (graph is null ? "none" : $"{graph.ActualHeight:0.#} high"));
    }

    /// <summary>With the next reading the graph of the small panel is drawn anew.</summary>
    public static void InspectGraphMoves(Window window, Action nextReading)
    {
        string before = Lines();
        nextReading();
        if (before.Length == 0 || before == Lines())
        {
            Found.Add("small panel: the last two minutes stand still");
        }

        string Lines() => string.Concat(window.Descendants().OfType<HistoryGraph>()
            .Where(graph => graph.IsVisible)
            .SelectMany(graph => VisualTreeHelper.GetDrawing(graph)?.Children
                .OfType<GeometryDrawing>()
                .Where(drawing => drawing.Geometry is StreamGeometry) ?? [])
            .Select(drawing => drawing.Geometry.ToString()));
    }

    private static IEnumerable<Rect> WordsOf(Drawing? drawing) => drawing switch
    {
        DrawingGroup group => group.Children.SelectMany(WordsOf),
        GlyphRunDrawing words => [words.Bounds],
        _ => []
    };

    private static IEnumerable<Brush> BrushesOf(Drawing? drawing) => drawing switch
    {
        DrawingGroup group => group.Children.SelectMany(BrushesOf),
        GeometryDrawing { Brush: { } brush } => [brush],
        _ => []
    };

    /// <summary>What stays empty between the part that can scroll and what is below it.</summary>
    private static double Empty(FrameworkElement root) => root.Descendants().OfType<ScrollViewer>()
        .Where(item => item.IsVisible && item.Content is FrameworkElement)
        .Select(item => item.ViewportHeight - ((FrameworkElement)item.Content).DesiredSize.Height)
        .DefaultIfEmpty(0)
        .First();

    /// <summary>What else is drawn on top of one of its corners or its middle, or null.</summary>
    private static string? WhatCovers(Window window, FrameworkElement element)
    {
        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        Rect place = element.TransformToAncestor(content)
            .TransformBounds(new Rect(element.RenderSize));
        foreach (double x in new[] { 0.02, 0.5, 0.98 })
        {
            foreach (double y in new[] { 0.1, 0.5, 0.9 })
            {
                var at = new Point(place.X + (place.Width * x), place.Y + (place.Height * y));
                if (TopmostAt(content, at) is { } top &&
                    top != element &&
                    !top.IsDescendantOf(element) &&
                    !top.IsAncestorOf(element))
                {
                    return $"{top.GetType().Name} \"{(top as FrameworkElement)?.Name}\" at {x}, {y}";
                }
            }
        }

        return null;
    }

    /// <summary>What can be seen there. Without the filter a collapsed element counts too.</summary>
    private static Visual? TopmostAt(FrameworkElement content, Point at)
    {
        Visual? top = null;
        VisualTreeHelper.HitTest(
            content,
            item => item is UIElement { IsVisible: false }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren
                : HitTestFilterBehavior.Continue,
            hit =>
            {
                top = hit.VisualHit as Visual;
                return HitTestResultBehavior.Stop;
            },
            new PointHitTestParameters(at));
        return top;
    }

    /// <summary>
    /// Every control that changes the laptop is there once, and in the panel. A page with one of its
    /// own would be a second place that does the same.
    /// </summary>
    public static void InspectOnce(Window window, string place)
    {
        string[] always = ["Balanced", "Silent", "Custom", "Firmware", "Fixed", "Dynamic", "Refresh"];
        string[] sometimes =
        [
            "CPU level", "GPU level", "Fan target in RPM", "Fan 1 target in RPM",
            "Fan 2 target in RPM", "Link fans", "Apply", "Apply Fixed", "Undo", "Start Dynamic Cooling",
            "Stop Dynamic", "Stop Fixed", "Stop fan control", "Reconnect", "Stop test"
        ];
        Control[] shown = [.. window.Descendants().OfType<Control>().Where(item => item.IsVisible)];
        foreach (string name in always.Concat(sometimes))
        {
            Control[] found = [.. shown.Where(item =>
                UIElementAutomationPeer.CreatePeerForElement(item)?.GetName() == name)];
            if (found.Length > 1 || (found.Length == 0 && always.Contains(name)))
            {
                Found.Add($"{place}: \"{name}\" is there {found.Length} times");
            }

            foreach (Control _ in found.Where(item => !IsIn<PanelView>(item) && !IsIn<FirstLineView>(item)))
            {
                Found.Add($"{place}: \"{name}\" is neither in the panel nor in the first line");
            }
        }

        // It changes no fan, no mode and no level, so its place is on the sheet.
        Button[] starts = [.. shown.OfType<Button>().Where(item => item.Content as string == "Start test")];
        int wanted = window.DataContext is ShellViewModel { StressTest: not null } ? 1 : 0;
        if (starts.Length != wanted || !starts.All(IsIn<StressTestView>))
        {
            Found.Add($"{place}: \"Start test\" is there {starts.Length} times instead of {wanted}, " +
                "or not in its place on the sheet");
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

    /// <summary>No text is wider or higher than the place it has.</summary>
    public static void InspectWholeTexts(Window window, string place)
    {
        foreach (TextBlock text in window.Descendants().OfType<TextBlock>()
            .Where(text => text.IsVisible && text.Text.Length > 0))
        {
            if (LayoutInformation.GetLayoutClip(text)?.Bounds is { } seen &&
                (seen.Width < text.ActualWidth - 0.5 || seen.Height < text.ActualHeight - 0.5))
            {
                Found.Add($"{place}: \"{text.Text}\" is cut off, {seen.Width:0} x {seen.Height:0} " +
                    $"of {text.ActualWidth:0} x {text.ActualHeight:0}");
            }
        }
    }

    /// <summary>
    /// A place that was asked for begins at the top of the sheet, or is whole if it is near its end.
    /// </summary>
    public static void InspectPlace(ScrollViewer sheet, FrameworkElement place, string name)
    {
        double top = place.TranslatePoint(new Point(0, 0), sheet).Y;
        bool isWhole = top >= -1 && top + place.ActualHeight <= sheet.ViewportHeight + 1;
        if (!isWhole && (top < -1 || top > 40))
        {
            Found.Add($"{name}: is from {top:0} to {top + place.ActualHeight:0} of " +
                $"{sheet.ViewportHeight:0}, although it was asked for");
        }
    }

    /// <summary>
    /// A tick is on what is in use and on nothing else, and a dashed edge on what is chosen and not
    /// applied yet and on nothing else.
    /// </summary>
    public static void InspectMarks(Window window, string place, ShellViewModel shell)
    {
        InspectLockedButtons(window, place);
        InspectRecordBox(window, place, shell);
        foreach (Control choice in window.Descendants().OfType<Control>().Where(item => item.IsVisible))
        {
            (string Name, ChoiceMark Mark)? expected = choice switch
            {
                ListBoxItem { DataContext: PolicyOptionViewModel option } => (option.Label, option.Mark),
                ChoiceButton { Content: string name } => name switch
                {
                    "Firmware" or "Firmware Auto" => (name, shell.FansThermal.FirmwareMark),
                    "Fixed" => (name, shell.FansThermal.FixedMark),
                    "Dynamic" or "Dynamic Curve" => (name, shell.FansThermal.DynamicMark),
                    _ => MarkOfMode(name, shell)
                },
                _ => null
            };
            if (expected is not { } item)
            {
                continue;
            }

            Shape[] shapes = [.. choice.Descendants().OfType<Shape>().Where(shape => shape.IsVisible)];
            bool ticked = shapes.Any(shape => shape.Name == "Tick");
            bool dashed = shapes.Any(shape => shape.StrokeDashArray.Count > 0);
            if (ticked != (item.Mark == ChoiceMark.InUse) || dashed != (item.Mark == ChoiceMark.Chosen))
            {
                Found.Add(
                    $"{place}: \"{item.Name}\" is {item.Mark}, but shows " +
                    $"{(ticked ? "a" : "no")} tick and {(dashed ? "a" : "no")} dashed edge");
            }
        }
    }

    /// <summary>
    /// The box of the record has a tick only while the record is really written, and a dash only while
    /// the box has no state.
    /// </summary>
    private static void InspectRecordBox(Window window, string place, ShellViewModel shell)
    {
        RecordKind kind = RecordState.For(
            shell.Connection,
            new AppVersion(RuntimeUiSampleData.Build)).Kind;
        foreach (CheckBox box in window.Descendants().OfType<CheckBox>()
            .Where(item => item.IsVisible && Equals(item.Content, "Write a record to disk")))
        {
            Shape[] shapes = [.. box.Descendants().OfType<Shape>().Where(shape => shape.IsVisible)];
            bool ticked = shapes.Any(shape => shape.Name == "Tick");
            bool dashed = shapes.Any(shape => shape.Name == "Dash");
            if (ticked != (kind == RecordKind.On) || dashed != (shell.Settings.Record.Box is null))
            {
                Found.Add(
                    $"{place}: the record is {kind}, but its box shows " +
                    $"{(ticked ? "a" : "no")} tick and {(dashed ? "a" : "no")} dash");
            }
        }
    }

    /// <summary>
    /// A dashed edge is around nothing but a choice, and a locked button is written thin. A choice
    /// with the wrong edge is found by <see cref="InspectMarks"/>.
    /// </summary>
    private static void InspectLockedButtons(Window window, string place)
    {
        foreach (Button button in window.Descendants().OfType<Button>().Where(item => item.IsVisible))
        {
            if (button.Descendants().OfType<Shape>().Any(shape =>
                shape.IsVisible && shape.StrokeDashArray.Count > 0))
            {
                Found.Add($"{place}: the button \"{button.Content}\" has a dashed edge");
            }

            if (!button.IsEnabled && button.FontWeight != FontWeights.Normal)
            {
                Found.Add($"{place}: the locked button \"{button.Content}\" is as heavy as an open one");
            }
        }
    }

    private static (string Name, ChoiceMark Mark)? MarkOfMode(string name, ShellViewModel shell)
    {
        PolicyOptionViewModel? mode = shell.Performance.Modes
            .FirstOrDefault(option => option.Label == name);
        return mode is null ? null : (name, mode.Mark);
    }

    /// <summary>Whenever a Stop would be taken, its button is whole before anyone scrolls.</summary>
    public static void InspectStop(Window window, string place, RuntimeConnection connection)
    {
        if (connection.CanStopThermalControl &&
            !window.Descendants().OfType<Button>().Any(button =>
                button is { IsVisible: true, IsEnabled: true, Content: string name } &&
                name.StartsWith("Stop", StringComparison.Ordinal) &&
                name != "Stop test" &&
                IsWhole(button)))
        {
            Found.Add($"{place}: Stop is not in view");
        }
    }

    /// <summary>
    /// Every word of the first line and its button are in view: nowhere in the part that scrolls,
    /// and not cut off by the window or by what is around them.
    /// </summary>
    public static void InspectFirstLine(Window window, string place, ShellViewModel shell)
    {
        FirstLineViewModel line = shell.FirstLine;
        foreach (string? words in new[]
        {
            line.Sign, line.Title, line.Detail, line.Action, line.FixedWarning, line.Note
        })
        {
            if (!string.IsNullOrWhiteSpace(words) &&
                !window.Descendants().OfType<TextBlock>().Any(text =>
                    text.Text == words && IsAlwaysInView(window, text)))
            {
                Found.Add($"{place}: the first line does not show \"{words}\"");
            }
        }

        string? button = line.ShowsStop ? "Stop"
            : line.ShowsFilledStop ? line.StopName
            : line.ShowsReconnect ? "Reconnect"
            : null;
        if (button is not null &&
            !window.Descendants().OfType<Button>().Any(item =>
                item.Content as string == button && IsAlwaysInView(window, item)))
        {
            Found.Add($"{place}: the first line does not show the button \"{button}\"");
        }

        InspectSubject(window, place, shell);
        if (line.Title.StartsWith("Not known who controls the fans.", StringComparison.Ordinal) ||
            shell.Connection.IsGivingBack || shell.Connection.IsAfterWaking)
        {
            InspectNobodyIsNamed(window, place);
        }

        InspectHonesty(window, place, shell);
    }

    /// <summary>
    /// No window looks calmer than the state is. Without an answer, in an emergency or a fault, on old
    /// readings or while nobody knows who has the fans, nothing says healthy, live, verified or
    /// applied. The header never says "Stopped", and a first line that does not know is yellow.
    /// </summary>
    private static void InspectHonesty(Window window, string place, ShellViewModel shell)
    {
        RuntimeConnection connection = shell.Connection;
        FirstLineViewModel line = shell.FirstLine;
        TextBlock[] seen = [.. window.Descendants().OfType<TextBlock>()
            .Where(text => text.IsVisible && !Rests(text))];
        foreach (TextBlock header in seen.Where(text =>
            IsBoundTo(text, nameof(ShellViewModel.StateText), nameof(CompactControlViewModel.FooterText)) &&
            text.Text.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase)))
        {
            Found.Add($"{place}: the header says \"{header.Text}\"");
        }

        bool isNotKnown =
            line.Title.StartsWith("Not known who controls the fans.", StringComparison.Ordinal);
        if (isNotKnown && line.Tone != StatusTone.Warning)
        {
            Found.Add($"{place}: \"{line.Title}\" is {line.Tone}, not yellow");
        }

        // Judged by the report itself: a grey "Yes" is what the service said last.
        foreach (DiagnosticItem row in seen.Select(text => text.DataContext).OfType<DiagnosticItem>()
            .Where(row => !connection.ServiceAnswers && row.Tone == StatusTone.Good)
            .Distinct())
        {
            Found.Add($"{place}: the service does not answer, but \"{row}\" looks good");
        }

        if (connection.ServiceAnswers &&
            !connection.IsLocked &&
            !connection.IsTelemetryStale &&
            !isNotKnown)
        {
            return;
        }

        foreach (string words in seen
            .Where(text => !IsHistoryOrRefusal(text))
            .Select(text => text.Text)
            .Where(shown => CalmWord().IsMatch(TrueWords().Replace(shown, string.Empty)) ||
                ((connection.IsLocked || !connection.ServiceAnswers) &&
                    shown.Contains("has qualified", StringComparison.OrdinalIgnoreCase))))
        {
            Found.Add($"{place}: \"{words}\" is calmer than the state is");
        }
    }

    /// <summary>
    /// The texts of a window say the same as its first line: nothing is offline while the service is
    /// only starting, two Fixed speeds are named wherever one would be, no row says that the
    /// watchdog sees the fans in Auto, or shows bad news of it, while Dynamic runs or Fixed is watched,
    /// and how Dynamic ended is the same everywhere.
    /// </summary>
    public static void InspectAgreement(Window window, string place, ShellViewModel shell)
    {
        RuntimeConnection connection = shell.Connection;
        TextBlock[] seen = [.. window.Descendants().OfType<TextBlock>()
            .Where(text => text.IsVisible && !Rests(text))];
        InspectEndOfDynamic(window, place, shell, seen);
        InspectPlainWords(place, seen);
        string[] offline = [.. seen.Select(text => text.Text)
            .Where(words => words.Contains("offline", StringComparison.OrdinalIgnoreCase))];
        if (connection.IsAwaitingRuntimeStartup)
        {
            foreach (string words in offline)
            {
                Found.Add($"{place}: the service is starting, but this is shown: \"{words}\"");
            }
        }
        else if (!connection.IsOnline && offline.Length == 0)
        {
            Found.Add($"{place}: nothing says that the service is offline");
        }

        if (InUse.NamesFixed(connection) &&
            connection.FixedTargetsInForce is { } speeds &&
            speeds.Fan1 != speeds.Fan2)
        {
            InspectWholeTexts(window, place);

            // Beside the real speed the target stands in the small words.
            bool hasRealSpeed = connection.SaysFanSpeed;
            string tile = hasRealSpeed
                ? nameof(CompactControlViewModel.FanCaption)
                : nameof(CompactControlViewModel.FanValue);
            foreach (TextBlock text in seen.Where(text =>
                IsBoundTo(
                    text,
                    tile,
                    nameof(FansThermalViewModel.CurveNote)) ||
                text.DataContext is DiagnosticItem { Label: "Fan target" } &&
                    IsBoundTo(text, nameof(DiagnosticItem.Value)) ||
                IsBoundTo(text, nameof(ChartSeriesViewModel.LatestText)) &&
                    text.DataContext is ChartSeriesViewModel { Line: ChartLine.FanTarget }))
            {
                // Heat holds both fans at one speed then. The tile shows that one, and any other place
                // may, but for the words about the flat lines.
                string? raised = connection.FixedRaisedTo?.ToString("N0", CultureInfo.CurrentCulture);
                if (raised is not null && IsBoundTo(text, tile))
                {
                    if (text.Text != (hasRealSpeed ? $"raised to {raised}" : raised))
                    {
                        Found.Add($"{place}: heat has raised the fans, but \"{text.Text}\" is shown");
                    }

                    continue;
                }

                if (raised is not null &&
                    !IsBoundTo(text, nameof(FansThermalViewModel.CurveNote)) &&
                    text.Text.Contains(raised, StringComparison.Ordinal))
                {
                    continue;
                }

                if (hasRealSpeed && IsBoundTo(text, tile) &&
                    !text.Text.Contains($"{speeds.Fan1:N0} / {speeds.Fan2:N0}", StringComparison.Ordinal))
                {
                    Found.Add($"{place}: \"{text.Text}\" does not name both targets in order");
                }

                if (!text.Text.Contains($"{speeds.Fan1:N0}", StringComparison.Ordinal) ||
                    !text.Text.Contains($"{speeds.Fan2:N0}", StringComparison.Ordinal))
                {
                    Found.Add($"{place}: \"{text.Text}\" does not name both speeds");
                }
            }
        }

        if (!connection.ServiceAnswers || !HasALoop(connection))
        {
            return;
        }

        foreach (DiagnosticItem row in seen.Select(text => text.DataContext).OfType<DiagnosticItem>()
            .Where(row => row.Label.StartsWith("Watchdog", StringComparison.Ordinal))
            .Distinct())
        {
            if (row.Tone == StatusTone.Danger || row.Value.Contains("Auto", StringComparison.Ordinal))
            {
                Found.Add($"{place}: the service has the fans, but \"{row.Label}\" is a {row.Tone} \"{row.Value}\"");
            }
        }
    }

    /// <summary>The service's names for its readings are on Diagnostics only.</summary>
    private static void InspectPlainWords(string place, IEnumerable<TextBlock> seen)
    {
        foreach (string words in seen
            .Where(text => !IsIn<DiagnosticsView>(text))
            .Select(text => text.Text)
            .Where(words => new[] { "Runtime Core sample", "provider-only", "thermal-session sample" }
                .Any(name => words.Contains(name, StringComparison.OrdinalIgnoreCase))))
        {
            Found.Add($"{place}: \"{words}\" is the service's name for a reading");
        }
    }

    /// <summary>
    /// While the service says "Nothing is locked", or a Stop can end its fault, no text says "locked",
    /// also not once the service has fallen silent in it.
    /// A green success never stands beside an end of Dynamic that nobody asked for.
    /// </summary>
    private static void InspectEndOfDynamic(
        Window window,
        string place,
        ShellViewModel shell,
        IEnumerable<TextBlock> seen)
    {
        const string NothingIsLocked = "Nothing is locked";
        RuntimeConnection connection = shell.Connection;
        if (connection.IsGivingBack)
        {
            // Only Diagnostics has the service's own words for it.
            foreach (string words in seen
                .Where(text => !IsIn<DiagnosticsView>(text))
                .Select(text => text.Text)
                .Where(words => new[] { "can't confirm", "restart Windows", "fault" }
                    .Any(alarm => words.Contains(alarm, StringComparison.OrdinalIgnoreCase))))
            {
                Found.Add($"{place}: the fans are on their way back, but this is shown: \"{words}\"");
            }
        }

        RuntimeEventViewModel? last = shell.Diagnostics.Events.FirstOrDefault(item =>
            item.Kind is "SessionStarted" or "SessionStopped" or "EmergencyHandoff");
        bool endedFree = connection.RuntimeStateName is "Stopped" or "Faulted" &&
            last?.Message.Contains(NothingIsLocked, StringComparison.Ordinal) == true;

        // By the service's own rule, not by the app's.
        bool stopCanEndIt = connection is { IsOnline: true, RuntimeStateName: "Faulted" } &&
            connection.Status is { StopWouldHandOver: true, EmergencyStatus: null };
        if (endedFree || stopCanEndIt)
        {
            // The stress test speaks of a Windows that was locked.
            foreach (string words in window.Descendants().OfType<FrameworkElement>()
                .Where(part => part.IsVisible && !Rests(part) &&
                    !IsIn<StressStripView>(part) && !IsIn<StressTestView>(part))
                .SelectMany(part => new[]
                {
                    (part as TextBlock)?.Text,
                    part.ToolTip as string,
                    AutomationProperties.GetHelpText(part)
                })
                .OfType<string>()
                .Where(words => words
                    .Replace(NothingIsLocked, string.Empty, StringComparison.Ordinal)
                    .Contains("locked", StringComparison.OrdinalIgnoreCase)))
            {
                Found.Add($"{place}: nothing is locked, but this is shown: \"{words}\"");
            }
        }

        if (endedFree || connection.IsLocked)
        {
            foreach (TextBlock text in seen.Where(text =>
                IsBoundTo(
                    text,
                    nameof(CompactControlViewModel.OperationBrief),
                    nameof(CompactControlViewModel.OperationMessage)) &&
                text.DataContext is CompactControlViewModel { OperationTone: StatusTone.Good }))
            {
                Found.Add($"{place}: Dynamic ended, but \"{text.Text}\" is green");
            }
        }
    }

    /// <summary>The small panel shows the temperature that its first line speaks of.</summary>
    public static void InspectCpuTile(Window window, string place, Scenario scenario)
    {
        if (scenario.ShowsCpu is not { } degrees)
        {
            return;
        }

        TextBlock tile = window.Descendants().OfType<TextBlock>().First(text =>
            text.IsVisible && IsBoundTo(text, nameof(CompactControlViewModel.CpuTemperature)));
        if (tile.Text != $"{degrees:0.0} °C")
        {
            Found.Add($"{place}: the CPU is at {degrees:0.0} °C, but its tile says \"{tile.Text}\"");
        }
    }

    /// <summary>An opened row of the event list has everything about the event, whole and in view.</summary>
    public static void InspectOpenedEvent(Window window, string place, RuntimeEventViewModel item)
    {
        if (item.Detail is not { Length: > 0 } detail ||
            !window.Descendants().OfType<TextBlock>().Any(text =>
                text.IsVisible && Plain(text.Text) == detail && IsWholeRow(text) && WhatCovers(window, text) is null))
        {
            Found.Add($"{place}: what the service said of \"{item.Message}\" is not whole and in view");
        }

        InspectWholeTexts(window, place);
        InspectEdges(window, place);
    }

    /// <summary>A long list counts what it shows in rows, so its own height is what matters.</summary>
    private static bool IsWholeRow(FrameworkElement part)
    {
        if (ScrollerAround(part) is not { } list)
        {
            return false;
        }

        double top = part.TranslatePoint(new Point(0, 0), list).Y;
        return top >= 0 && top + part.ActualHeight <= list.ActualHeight;
    }

    /// <summary>An event has a time of its own, and a red message says what did not work.</summary>
    private static bool IsHistoryOrRefusal(TextBlock text)
    {
        if (IsBoundTo(
                text,
                nameof(CompactControlViewModel.OperationBrief),
                nameof(CompactControlViewModel.OperationMessage)) &&
            text.DataContext is CompactControlViewModel { OperationIsError: true })
        {
            return true;
        }

        for (DependencyObject? item = text; item is not null; item = VisualTreeHelper.GetParent(item))
        {
            if (item is FrameworkElement { DataContext: RuntimeEventViewModel })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBoundTo(TextBlock text, params string[] names) =>
        BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path?.Path is { } path &&
        names.Contains(path, StringComparer.Ordinal);

    [GeneratedRegex(@"\b(healthy|live|verified|applied)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CalmWord();

    /// <summary>These deny it, or say that it is not so yet.</summary>
    [GeneratedRegex(
        @"\b(not live\b|not a live\b|a live fan reading\b|not applied\b|still being applied\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex TrueWords();

    /// <summary>What speaks about an emergency also knows which one, or it says it twice.</summary>
    private static void InspectSubject(Window window, string place, ShellViewModel shell)
    {
        foreach (TextBlock text in window.Descendants().OfType<TextBlock>().Where(text =>
            Controls.LiveRegion.GetAnnouncement(text) is not null &&
            Controls.LiveRegion.GetSubject(text) != shell.EmergencySubject))
        {
            Found.Add($"{place}: \"{text.Text}\" does not know which emergency it speaks about");
        }
    }

    /// <summary>
    /// Nothing drawn anywhere names who has the fans, or a fan target as the one in force, while the
    /// first line says that it is not known.
    /// </summary>
    private static void InspectNobodyIsNamed(Window window, string place)
    {
        string[] names =
        [
            "owns cooling", "the laptop controls the fans", "the laptop now controls the fans",
            "holds a", "Dynamic is running", "Dynamic is already running", "Dynamic · ", "Fixed · ",
            "dynamic target", "Fixed is on", "the laptop decides", "RPM, asked for",
            $"Fixed {3500:N0}", $"{3400:N0} RPM", $"target {3500:N0}", $"target {3400:N0}",
            "raised the fans", "raised to", "raised by heat"
        ];

        // Where a sample of the past comes from, and when the watchdog looks. They say nothing of now.
        string[] notOfNow =
        [
            "Latest sample: read by Dynamic", "Latest sample: read while Fixed is on",
            "while Dynamic or Fixed is on"
        ];
        foreach (string words in window.Descendants().OfType<TextBlock>()
            .Where(text => text.IsVisible && !Rests(text))
            .Select(text => notOfNow.Aggregate(
                Plain(text.Text),
                (words, other) => words.Replace(other, string.Empty, StringComparison.OrdinalIgnoreCase)))
            .Concat(window.Descendants().OfType<Controls.TelemetryChart>()
                .Where(chart => chart.IsVisible)
                .Select(chart => Words(VisualTreeHelper.GetDrawing(chart))))
            .Where(words => names.Any(name =>
                words.Contains(name, StringComparison.OrdinalIgnoreCase))))
        {
            Found.Add($"{place}: it is not known who has the fans, but this is shown: \"{words}\"");
        }
    }

    /// <summary>The words without the spaces that only keep a number and its unit on one line.</summary>
    private static string Plain(string shown) => shown.Replace('\u00A0', ' ');

    /// <summary>In a place that is scrolled out of view, and read again before anyone sees it.</summary>
    private static bool Rests(DependencyObject? element)
    {
        while (element is not (null or UserControl { DataContext: PageViewModel }))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is UserControl { DataContext: PageViewModel { IsInView: false } };
    }

    /// <summary>Half of what an edge is thick. Less is only what WPF rounds.</summary>
    private const double SmallestCut = 0.5;

    private static bool IsAlwaysInView(Window window, FrameworkElement element)
    {
        if (!element.IsVisible)
        {
            return false;
        }

        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        Rect place = element.TransformToAncestor(content)
            .TransformBounds(new Rect(element.RenderSize));
        if (!new Rect(content.RenderSize).Contains(place))
        {
            return false;
        }

        for (DependencyObject? item = element; item is not null; item = VisualTreeHelper.GetParent(item))
        {
            if (item is ScrollViewer || (item is FrameworkElement part && CutOff(part) >= SmallestCut))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// No edge is cut off by the place it is in. At 150 % half a pixel too many costs a button its
    /// lower edge. The parts of a scroll bar are meant to be larger than what is seen of them.
    /// </summary>
    public static void InspectEdges(Window window, string place)
    {
        foreach (FrameworkElement part in window.Descendants().OfType<FrameworkElement>())
        {
            if (part is Panel or Border or Control &&
                part.IsVisible &&
                !Rests(part) &&
                !IsInScrollBar(part) &&
                CutOff(part) is double cut and >= SmallestCut &&
                !IsRowOutOfView(part))
            {
                string inside = string.Join(", ", part.Descendants().OfType<TextBlock>()
                    .Where(text => text.IsVisible)
                    .Take(3)
                    .Select(text => $"\"{text.Text}\""));
                Found.Add($"{place}: {cut:0.##} of a {part.GetType().Name} with {inside} is cut off");
            }
        }

        InspectRowsKeepToTheirList(window, place);
        InspectLabelsKeepClear(window, place);
    }

    /// <summary>
    /// What scrolls up and down only is no wider than what is seen of it. A list can lay its rows out
    /// wider than itself: each row is whole then, and still loses its right edge. What scrolls inside
    /// of it is looked at by itself.
    /// </summary>
    private static void InspectRowsKeepToTheirList(Window window, string place)
    {
        foreach (ScrollViewer scroller in window.Descendants().OfType<ScrollViewer>().Where(item =>
            item.IsVisible &&
            item.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled &&
            !Rests(item)))
        {
            if (scroller.Descendants().OfType<ScrollContentPresenter>().FirstOrDefault() is not { } seen)
            {
                continue;
            }

            (FrameworkElement Part, double Over)[] over = [.. seen.Descendants().OfType<FrameworkElement>()
                .Where(part => part is Panel or Border or Control && part.IsVisible &&
                    ScrollerAround(part) == scroller)
                .Select(part => (part, part.TransformToAncestor(seen)
                    .TransformBounds(new Rect(part.RenderSize)).Right - seen.ActualWidth))
                .Where(item => item.Item2 >= SmallestCut && !IsRowOutOfView(item.part))];
            if (over.Length > 0)
            {
                (FrameworkElement part, double by) = over.MaxBy(item => item.Over);
                Found.Add($"{place}: {over.Length} parts of a list reach beyond its right edge, a " +
                    $"{part.GetType().Name} of {part.ActualWidth:0.#} by {by:0.#}. The list shows " +
                    $"{seen.ActualWidth:0.#} and says it is {scroller.ExtentWidth:0.#} wide");
            }
        }
    }

    /// <summary>The rows of the event list are whole wherever it is scrolled to.</summary>
    public static void InspectScrolledRows(Window window, string place)
    {
        foreach (ListBox list in window.Descendants().OfType<ListBox>().Where(item =>
            item.IsVisible && item.Descendants().OfType<Expander>().Any()).ToArray())
        {
            ScrollViewer scroller = list.Descendants().OfType<ScrollViewer>().First();
            for (int pages = 0; pages < 100 && scroller.VerticalOffset < scroller.ScrollableHeight - 0.5; pages++)
            {
                scroller.PageDown();
                Pump.UntilIdle();
                InspectEdges(window, $"{place}, events scrolled");
            }

            scroller.ScrollToTop();
            Pump.UntilIdle();
        }
    }

    /// <summary>
    /// A long list keeps some rows above and below what is seen of it, and measures them again only
    /// when they come into view.
    /// </summary>
    private static bool IsRowOutOfView(FrameworkElement part)
    {
        if (ScrollerAround(part) is not { } scroller ||
            !scroller.Descendants().OfType<VirtualizingStackPanel>().Any(panel =>
                ScrollerAround(panel) == scroller && part.IsDescendantOf(panel)))
        {
            return false;
        }

        double top = part.TranslatePoint(new Point(0, 0), scroller).Y;
        return top >= scroller.ActualHeight || top + part.ActualHeight <= 0;
    }

    private static ScrollViewer? ScrollerAround(DependencyObject part)
    {
        DependencyObject? parent = VisualTreeHelper.GetParent(part);
        while (parent is not (null or ScrollViewer))
        {
            parent = VisualTreeHelper.GetParent(parent);
        }

        return parent as ScrollViewer;
    }

    /// <summary>Between a label of Diagnostics and its value there is a gap.</summary>
    private static void InspectLabelsKeepClear(Window window, string place)
    {
        const double smallestGap = 7.5;
        foreach (Grid row in window.Descendants().OfType<Grid>().Where(item =>
            item is { IsVisible: true, DataContext: DiagnosticItem, ColumnDefinitions.Count: 2 } &&
            !Rests(item)))
        {
            TextBlock label = row.Children.OfType<TextBlock>().First();
            double gap = row.ColumnDefinitions[0].ActualWidth -
                (label.DesiredSize.Width - label.Margin.Right);
            if (gap < smallestGap)
            {
                Found.Add($"{place}: only {gap:0.#} between \"{label.Text}\" and its value");
            }
        }
    }

    private static bool IsInScrollBar(DependencyObject? element)
    {
        while (element is not (null or ScrollBar))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
    }

    /// <summary>How much of an element its place takes away.</summary>
    private static double CutOff(FrameworkElement part)
    {
        if (LayoutInformation.GetLayoutClip(part)?.Bounds is not { } seen)
        {
            return 0;
        }

        return Math.Max(
            Math.Max(seen.X, seen.Y),
            Math.Max(part.ActualWidth - seen.Right, part.ActualHeight - seen.Bottom));
    }

    private static bool IsWhole(FrameworkElement element)
    {
        DependencyObject? parent = element;
        while (parent is not (null or ScrollViewer))
        {
            parent = VisualTreeHelper.GetParent(parent);
        }

        if (parent is not ScrollViewer scroller)
        {
            return true;
        }

        double top = element.TranslatePoint(new Point(0, 0), scroller).Y;
        return top >= 0 && top + element.ActualHeight <= scroller.ViewportHeight;
    }

    /// <summary>
    /// After an emergency or a fault, and without the service, no choice can be made. Each looks and
    /// is locked: written thin, unless it is the one in use. A single level can be locked as well. The
    /// modes are also locked while the service would refuse a change of them, and it says why.
    /// </summary>
    public static void InspectLocked(Window window, string place, RuntimeConnection connection)
    {
        bool allLocked = !connection.IsOnline || connection.IsLocked;

        // By the service's own rule, not by the app's.
        bool modesAreOpen = connection is
        {
            ServiceAnswers: true,
            IsCommandInFlight: false,
            RuntimeStateName: "Stopped" or "Running"
        };

        // With readings that are too old nobody can tell, whatever the service said last.
        bool canTell = connection.Telemetry is not null && !connection.IsTelemetryStale;
        PerformanceChangeVerdict? change = canTell ? connection.Status?.PerformanceChange : null;
        bool isRefused = modesAreOpen &&
            (connection.Status?.PerformanceChange is not null || HasALoop(connection)) &&
            change?.Verdict != PerformanceChangeVerdict.AllowedVerdict;
        if (isRefused)
        {
            InspectWhyRefused(
                window,
                place,
                change,
                isFixed: connection.RuntimeStateName != "Running",
                isTestRunning: connection.RunningTest?.IsRunning == true);
        }

        foreach (Control choice in window.Descendants().OfType<Control>().Where(item => item.IsVisible))
        {
            (string Name, ChoiceMark Mark)? shown = choice switch
            {
                ListBoxItem { DataContext: PolicyOptionViewModel option } => (option.Label, option.Mark),
                ChoiceButton { Content: string name } when Choice.GetMark(choice) != ChoiceMark.Plain =>
                    (name, Choice.GetMark(choice)),
                _ => null
            };
            if (shown is not { } item)
            {
                continue;
            }

            if (allLocked && choice.IsEnabled)
            {
                Found.Add($"{place}: \"{item.Name}\" can be used, but nothing can be applied");
            }

            if (modesAreOpen &&
                choice.IsEnabled == isRefused &&
                item.Name is "Balanced" or "Silent" or "Custom")
            {
                Found.Add($"{place}: \"{item.Name}\" is " +
                    (isRefused
                        ? "open, but the service would refuse it"
                        : "locked, but the service would take it"));
            }

            FontWeight weight = choice.Descendants().OfType<TextBlock>().First().FontWeight;
            if ((allLocked || !choice.IsEnabled) && item.Mark != ChoiceMark.InUse &&
                weight != FontWeights.Normal)
            {
                Found.Add($"{place}: locked \"{item.Name}\" is as heavy as one that can be chosen");
            }
        }
    }

    /// <summary>
    /// The whole reason is in view without scrolling, with what the service said of each chip, and
    /// what would apply the levels is locked too.
    /// </summary>
    private static void InspectWhyRefused(
        Window window,
        string place,
        PerformanceChangeVerdict? change,
        bool isFixed,
        bool isTestRunning)
    {
        WarmChip[] warm = [.. (change?.TooWarm ?? []).Where(chip =>
            chip.TemperatureCelsius >= chip.WorksBelowCelsius)];
        string[] words = change?.Verdict == PerformanceChangeVerdict.TooWarmVerdict
            ? warm.Length == 0
                ? ["It was too warm a moment ago. This works again in a few seconds."]
                : ["Too warm to change this now", WayOut(), .. warm.Select(chip => string.Create(
                    CultureInfo.CurrentCulture,

                    // The number and its unit stay on one line.
                    $"{chip.Chip} {chip.TemperatureCelsius:0.#}\u00A0°C, " +
                        $"works below {chip.WorksBelowCelsius:0.#}\u00A0°C"))]
            :
            [
                "BladeControl can't tell right now if a change is safe. " +
                    (isFixed ? "Choose Firmware first." : "Stop Dynamic first.")
            ];
        if (!window.Descendants().OfType<TextBlock>().Any(text =>
            text.IsVisible &&
            words.All(part => text.Text.Contains(part, StringComparison.Ordinal)) &&
            IsWhole(text) &&
            CutOff(text) < SmallestCut))
        {
            Found.Add($"{place}: does not show \"{string.Join(" … ", words)}\"");
        }

        if (window.Descendants().OfType<Button>().Any(button =>
            button is { IsVisible: true, IsEnabled: true, Content: "Apply" }))
        {
            Found.Add($"{place}: \"Apply\" is open, but the service would refuse it");
        }

        // While a stress test runs, nothing else would make the laptop cooler.
        string WayOut() => isTestRunning ? "Stop the test first."
            : isFixed ? "choose Firmware"
            : "stop Dynamic";
    }

    /// <summary>
    /// After an emergency the filled line at the top says to restart and not to shut down.
    /// </summary>
    public static void InspectRestartAdvice(Window window, string place, RuntimeConnection connection)
    {
        if (connection.IsOnline &&
            !string.IsNullOrWhiteSpace(connection.Status?.EmergencyStatus) &&
            !window.Descendants().OfType<TextBlock>().Any(text =>
                IsIn<FirstLineView>(text) &&
                text.Text.Contains("Choose Restart, not Shut down.", StringComparison.Ordinal) &&
                IsAlwaysInView(window, text)))
        {
            Found.Add($"{place}: the first line does not say to choose Restart, not Shut down");
        }
    }

    private static string Words(Drawing? drawing) => drawing switch
    {
        DrawingGroup group => string.Concat(group.Children.Select(Words)),
        GlyphRunDrawing { GlyphRun.Characters: { } letters } => string.Concat(letters),
        _ => string.Empty
    };
}
