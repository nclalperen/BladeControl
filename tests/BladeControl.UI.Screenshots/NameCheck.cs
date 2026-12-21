using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Reads each window the way a screen reader does and collects the controls it could not name, and
/// the ones that take the keyboard focus without showing it.
/// </summary>
internal sealed partial class NameCheck(string output)
{
    /// <summary>
    /// The only kinds that may go without a name. Text is its own name, and the others are parts:
    /// a scrolling area, a table's row of headings, and what scrolls or resizes. Every other kind
    /// needs one, including any this list has never heard of.
    /// </summary>
    private static readonly HashSet<AutomationControlType> Nameless =
    [
        AutomationControlType.Header,
        AutomationControlType.Pane,
        AutomationControlType.ScrollBar,
        AutomationControlType.Text,
        AutomationControlType.Thumb
    ];

    private readonly Style[] _focusMarks =
    [
        (Style)Application.Current.FindResource("FocusMarkStyle"),
        (Style)Application.Current.FindResource("InnerFocusMarkStyle")
    ];

    private readonly Dictionary<Problem, SortedSet<string>> _problems = [];

    public int ProblemCount => _problems.Count;

    public void Inspect(Window window, string place, string state)
    {
        var tree = new StringBuilder();
        Walk(UIElementAutomationPeer.CreatePeerForElement(window), place, state, 0, tree);

        // An element with no peer is invisible to the tree above, which is the problem.
        foreach (FrameworkElement element in window.Descendants().OfType<FrameworkElement>())
        {
            if (element.IsVisible &&
                element.GetType().Namespace == "BladeControl.UI.Controls" &&
                UIElementAutomationPeer.CreatePeerForElement(element) is null)
            {
                Add(new Problem(place, element.GetType().Name, "", "not exposed at all"), state);
            }

            if (element is Control { IsVisible: true, IsEnabled: true, Focusable: true, IsTabStop: true } &&
                !_focusMarks.Contains(element.FocusVisualStyle))
            {
                string name = UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";
                Add(
                    new Problem(place, element.GetType().Name, Shorten(name), "focus is not shown"),
                    state);
            }
        }

        string folder = Path.Combine(output, "screen-reader");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, $"{place.ToLowerInvariant()}-{state}.txt"),
            tree.ToString());
    }

    /// <summary>Writes the full list and returns it, so it also shows in the job log.</summary>
    public string WriteReport()
    {
        var text = new StringBuilder();
        text.AppendLine(
            $"{_problems.Count} controls without a proper name for screen readers or a visible focus");
        if (_problems.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("| Where | Control | Read out as | Problem | Seen in |");
            text.AppendLine("| --- | --- | --- | --- | --- |");
            foreach ((Problem problem, SortedSet<string> states) in _problems
                .OrderBy(entry => entry.Key.Place, StringComparer.Ordinal)
                .ThenBy(entry => entry.Key.Control, StringComparer.Ordinal)
                .ThenBy(entry => entry.Key.Name, StringComparer.Ordinal))
            {
                text.AppendLine(
                    $"| {problem.Place} | {problem.Control} | {problem.Name.Replace("|", "\\|")} " +
                    $"| {problem.Reason} | {string.Join(", ", states)} |");
            }
        }

        string report = text.ToString();
        File.WriteAllText(Path.Combine(output, "names.md"), report);
        return report;
    }

    private void Walk(
        AutomationPeer peer,
        string place,
        string state,
        int depth,
        StringBuilder tree)
    {
        // WPF keeps the children it found last time, so without this every page after the first
        // would be described as the first.
        peer.ResetChildrenCache();
        AutomationControlType type = peer.GetAutomationControlType();
        string? name = ReadName(peer);
        bool shown = peer.IsControlElement();
        if (shown)
        {
            tree.Append(' ', depth * 2).AppendLine($"{type} \"{name ?? "(not generated)"}\"");
        }

        // Whatever its kind, nothing may be read out as a type name or as a position in a table.
        if (shown && name is not null &&
            (!Nameless.Contains(type) || IsMadeUp(name)) &&
            Judge(name) is { } reason)
        {
            Add(new Problem(place, type.ToString(), Shorten(name), reason), state);
        }

        // Their own arrows and thumbs are parts of the control, not controls to be named.
        if (type is AutomationControlType.ScrollBar or AutomationControlType.Slider)
        {
            return;
        }

        foreach (AutomationPeer child in peer.GetChildren() ?? [])
        {
            Walk(child, place, state, depth + 1, tree);
        }
    }

    private static string? Judge(string name) =>
        string.IsNullOrWhiteSpace(name) ? "no name"
        : IsMadeUp(name) ? "made up by the framework"
        : !name.Any(char.IsLetterOrDigit) ? "only a symbol"
        : null;

    // WPF calls a table cell without text "Item: …, Column Display Index: 2".
    private static bool IsMadeUp(string name) =>
        TypeName().IsMatch(name) || name.Contains("Column Display Index", StringComparison.Ordinal);

    // A list item that has not been scrolled into view has no container, and WPF's own peer
    // throws rather than answering. It is checked in a state where it is on screen.
    private static string? ReadName(AutomationPeer peer)
    {
        try
        {
            return peer.GetName();
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }

    private static string Shorten(string name)
    {
        string line = name.ReplaceLineEndings(" ");
        return line.Length <= 60 ? line : line[..60] + "…";
    }

    private void Add(Problem problem, string state)
    {
        if (!_problems.TryGetValue(problem, out SortedSet<string>? states))
        {
            _problems[problem] = states = new SortedSet<string>(StringComparer.Ordinal);
        }

        states.Add(state);
    }

    // "BladeControl.UI.ViewModels.X", "System.Windows.X", or a record's "X { A = …". The pipe's
    // address, "BladeControl.Runtime.v1", is real text and must not match.
    [GeneratedRegex(@"\b(BladeControl|System)(\.[A-Z]\w*)+(?![\w.])|^\w+ \{ ")]
    private static partial Regex TypeName();

    private sealed record Problem(string Place, string Control, string Name, string Reason);
}
