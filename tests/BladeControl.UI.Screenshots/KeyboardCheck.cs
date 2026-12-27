using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using BladeControl.UI.Ipc;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Goes through a window with the Tab and arrow keys alone, and says which control they never reach,
/// where the mark is not to be seen, and whether an arrow key sent the laptop anything.
/// </summary>
internal static class KeyboardCheck
{
    /// <summary>More stops than any window has. Past it the Tab key goes round without an end.</summary>
    private const int MostStops = 300;

    private static readonly Key[] Arrows = [Key.Right, Key.Down, Key.Left, Key.Up];

    private static readonly SortedSet<string> Found = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Problems => Found;

    public static void Walk(Window window, string place, FakeRuntimeUiClient service)
    {
        Control[] wanted = [.. window.Descendants().OfType<Control>().Where(IsForTheKeyboard)];
        int sent = Sent(service);
        window.Activate();
        Keyboard.ClearFocus();
        _ = Keyboard.Focus(window);

        // Round once with Tab: after the last control comes the first one again.
        var stops = new List<FrameworkElement>();
        while (stops.Count < MostStops)
        {
            Press(window, Key.Tab);
            if (Keyboard.FocusedElement is not FrameworkElement stop || stops.Contains(stop))
            {
                break;
            }

            stops.Add(stop);
            InspectMark(window, stop, place);
        }

        if (stops.Count is 0 or MostStops)
        {
            Found.Add($"{place}: the Tab key stops {stops.Count} times");
        }

        // From each of them with the arrows, as far as they lead.
        var reached = new HashSet<FrameworkElement>(stops);
        var open = new Queue<FrameworkElement>(stops);
        while (open.TryDequeue(out FrameworkElement? from) && reached.Count < MostStops)
        {
            // In a closed drop-down they choose, which is a setting of the app or a filter.
            if (from is ComboBox)
            {
                continue;
            }

            foreach (Key arrow in Arrows)
            {
                if (!from.IsVisible || Keyboard.Focus(from) != from)
                {
                    break;
                }

                Press(window, arrow);
                if (Keyboard.FocusedElement is FrameworkElement to && reached.Add(to))
                {
                    open.Enqueue(to);
                    InspectMark(window, to, place);
                }
            }
        }

        if (Sent(service) != sent)
        {
            Found.Add($"{place}: a Tab or arrow key sent the laptop something");
        }

        foreach (Control control in wanted.Where(IsForTheKeyboard).Except(reached))
        {
            // A list or a table is reached with any part of it.
            if (control is not ItemsControl || !reached.Any(item => item.IsDescendantOf(control)))
            {
                Found.Add($"{place}: no key leads to {Describe(control)}");
            }
        }

        Console.WriteLine($"keys    {place}: {stops.Count} stops with Tab, {reached.Count} in all: " +
            string.Join(", ", stops.Select(Describe)));
        Keyboard.ClearFocus();
    }

    private static bool IsForTheKeyboard(Control control) =>
        control is { IsVisible: true, IsEnabled: true, Focusable: true, IsTabStop: true } and not Window;

    /// <summary>Everything the app can ask the service to change.</summary>
    private static int Sent(FakeRuntimeUiClient service) =>
        service.PerformanceRequests.Count + service.FanRequests.Count +
        service.StartThermalRequests.Count + service.StopThermalRequestCount +
        service.RecordRequests.Count;

    /// <summary>The mark is drawn, and the control it is around was brought into view.</summary>
    private static void InspectMark(Window window, FrameworkElement element, string place)
    {
        if (AdornerLayer.GetAdornerLayer(element)?.GetAdorners(element) is not { Length: > 0 })
        {
            Found.Add($"{place}: no mark is drawn around {Describe(element)}");
        }

        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        Rect whole = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
        Rect seen = Rect.Intersect(whole, new Rect(content.RenderSize));
        double room = content.ActualHeight;
        for (DependencyObject? item = element; item is not null; item = VisualTreeHelper.GetParent(item))
        {
            if (item is ScrollContentPresenter port)
            {
                seen.Intersect(port.TransformToAncestor(content)
                    .TransformBounds(new Rect(port.RenderSize)));
                room = Math.Min(room, port.ActualHeight);
            }
        }

        // What is higher than its place can only be seen in part.
        if (seen.IsEmpty || seen.Height < Math.Min(whole.Height, room) - 1)
        {
            Found.Add($"{place}: {Describe(element)} has the keyboard but is not in view");
        }
    }

    private static string Describe(FrameworkElement element) =>
        $"{element.GetType().Name} \"{UIElementAutomationPeer.CreatePeerForElement(element)?.GetName()}\"";

    /// <summary>Through WPF's own way for keys, where Tab and the arrows find the next control.</summary>
    private static void Press(Window window, Key key)
    {
        foreach (RoutedEvent routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            _ = InputManager.Current.ProcessInput(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!,
                Environment.TickCount,
                key)
            {
                RoutedEvent = routed
            });
        }

        Pump.UntilIdle();
    }
}
