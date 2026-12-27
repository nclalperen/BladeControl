using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Views;

/// <summary>
/// The places of the full window under each other, in one part that scrolls. It brings a place
/// into view, says which one has been scrolled to, and lets drawings out of view rest.
/// </summary>
public partial class SheetView : UserControl
{
    /// <summary>
    /// How far down the window a place may begin and still be the one that is looked at.
    /// </summary>
    private const double Upper = 0.25;

    private ShellViewModel? _shell;
    private IReadOnlyList<(PageViewModel Page, Border Place)> _places = [];

    /// <summary>Every drawing that can rest. They all exist once the sheet is loaded.</summary>
    private UIElement[] _drawings = [];

    /// <summary>The place to go to once the window is on the screen.</summary>
    private PageViewModel? _wanted;

    /// <summary>
    /// Where the last jump ended. The last places cannot reach the top of a high window, and while
    /// nobody has scrolled since, the word stays on the one that was asked for.
    /// </summary>
    private (PageViewModel Page, double Offset, double Top)? _jump;
    private bool _isMoving;

    public SheetView()
    {
        InitializeComponent();
        DataContextChanged += (_, args) => Follow(args.NewValue as ShellViewModel);
        Loaded += (_, _) =>
        {
            _drawings = [.. DrawingsIn(Sheet)];
            _wanted ??= _shell is { HasWhatToDo: true } shell &&
                ReferenceEquals(shell.SelectedPage, shell.FansThermal)
                    ? shell.Monitoring
                    : _shell?.SelectedPage;
            GoWhereWanted();
        };
        IsVisibleChanged += (_, _) => _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(GoWhereWanted));
    }

    /// <summary>For someone who comes with the keyboard: the next key goes on from there.</summary>
    public void FocusPlace(PageViewModel page) => _ = Keyboard.Focus(PlaceOf(page).Child);

    private void Follow(ShellViewModel? shell)
    {
        if (_shell is not null)
        {
            _shell.PlaceRequested -= GoTo;
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = shell;
        bool hasTest = shell?.Stress is not null;
        StressPlace.Visibility = hasTest ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(
            this,
            hasTest
                ? "Curve, charts, stress test, diagnostics and settings"
                : "Curve, charts, diagnostics and settings");
        if (shell is null)
        {
            _places = [];
            return;
        }

        List<(PageViewModel Page, Border Place)> places =
        [
            (shell.FansThermal, CurvePlace),
            (shell.Monitoring, ChartsPlace),
            (shell.Diagnostics, DiagnosticsPlace),
            (shell.Settings, SettingsPlace)
        ];
        if (shell.Stress is { } stress)
        {
            places.Add((stress, StressPlace));
        }

        _places = places;
        shell.PlaceRequested += GoTo;
        shell.PropertyChanged += OnShellChanged;
    }

    /// <summary>
    /// With trouble the charts and the curve change places. Whoever looked at one of them sees the
    /// first of them now, unless they are at work in the curve.
    /// </summary>
    private void OnShellChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ShellViewModel.HasWhatToDo))
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_shell is { } shell &&
                !CurvePlace.IsKeyboardFocusWithin &&
                (ReferenceEquals(shell.SelectedPage, shell.FansThermal) ||
                    ReferenceEquals(shell.SelectedPage, shell.Monitoring)))
            {
                shell.Show(shell.HasWhatToDo ? shell.Monitoring : shell.FansThermal);
            }
        });
    }

    /// <summary>The focus on a whole place does not scroll. That is done with its top in mind.</summary>
    private void OnWholePlaceWanted(object sender, RequestBringIntoViewEventArgs args) =>
        args.Handled = ReferenceEquals(args.TargetObject, sender);

    private Border PlaceOf(PageViewModel page) =>
        _places.Single(item => ReferenceEquals(item.Page, page)).Place;

    private void GoTo(PageViewModel page)
    {
        _wanted = page;
        GoWhereWanted();
    }

    private void GoWhereWanted()
    {
        if (!IsLoaded || !IsVisible || _wanted is not { } page)
        {
            return;
        }

        _wanted = null;
        Border place = PlaceOf(page);
        _isMoving = true;
        try
        {
            // Twice: what comes into view is read again, and can get another height by that.
            for (int time = 0; time < 2; time++)
            {
                UpdateLayout();
                Scroller.ScrollToVerticalOffset(TopOf(place));
                UpdateLayout();
                SayWhatIsInView();
            }
        }
        finally
        {
            _isMoving = false;
        }

        _jump = (page, Scroller.VerticalOffset, TopOf(place));
    }

    private double TopOf(UIElement element) => element.TranslatePoint(default, Sheet).Y;

    private void OnScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        // The lists on the sheet scroll as well, and say so here.
        if (!ReferenceEquals(args.OriginalSource, Scroller) || !IsLoaded || !IsVisible)
        {
            return;
        }

        SayWhatIsInView();
        if (_isMoving || _wanted is not null)
        {
            return;
        }

        if (_jump is { } jump && Math.Abs(jump.Offset - Scroller.VerticalOffset) < 0.5)
        {
            if (Math.Abs(jump.Top - TopOf(PlaceOf(jump.Page))) >= 0.5)
            {
                // Something above it became higher or lower, and nobody has scrolled.
                _wanted = jump.Page;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(GoWhereWanted));
            }

            return;
        }

        _jump = null;
        _shell?.FollowScrolling(PlaceLookedAt());
    }

    private void SayWhatIsInView()
    {
        foreach (UIElement drawing in _drawings)
        {
            InView.SetIsSeen(drawing, IsSeen(drawing));
        }

        _shell?.SetPlacesInView(
            [.. _places.Where(item => IsSeen(item.Place.Child)).Select(item => item.Page)]);
    }

    private bool IsSeen(UIElement element)
    {
        double top = TopOf(element) - Scroller.VerticalOffset;
        return top < Scroller.ViewportHeight && top + element.RenderSize.Height > 0;
    }

    private PageViewModel PlaceLookedAt()
    {
        (PageViewModel Page, Border Place)[] inOrder =
            [.. _places.OrderBy(item => Grid.GetRow(item.Place))];
        if (Scroller.ScrollableHeight > 0 && Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1)
        {
            return inOrder[^1].Page;
        }

        double line = Scroller.VerticalOffset + (Scroller.ViewportHeight * Upper);
        return inOrder.LastOrDefault(item => TopOf(item.Place) <= line, inOrder[0]).Page;
    }

    private static IEnumerable<UIElement> DrawingsIn(DependencyObject element)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(element, index);
            if (child is TelemetryChart or CurveChart)
            {
                yield return (UIElement)child;
            }

            foreach (UIElement nested in DrawingsIn(child))
            {
                yield return nested;
            }
        }
    }
}
