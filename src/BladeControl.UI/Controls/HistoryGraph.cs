using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>
/// The temperatures of the last two minutes in the small panel. Always two minutes wide, so a line
/// that only begins in the middle says that the app has not been reading for longer.
/// </summary>
public sealed class HistoryGraph : FrameworkElement
{
    private const double LabelWidth = 30;
    private const double LabelHeight = 16;
    private const double Edge = 6;
    private const double GridStep = 20;

    /// <summary>Lines closer than this get only every second number, so that none touches the next.</summary>
    private const double LeastBetweenNumbers = 12;

    /// <summary>As in the charts of the full window: no line across a pause as long as this.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(3);

    public static readonly DependencyProperty ChartProperty =
        Register<ChartViewModel?>(nameof(Chart), null);

    /// <summary>Goes up with every reading, and then the graph is drawn again.</summary>
    public static readonly DependencyProperty RevisionProperty = Register(nameof(Revision), 0);

    public static readonly DependencyProperty IsOldProperty = Register(nameof(IsOld), false);

    public static readonly DependencyProperty StartProperty = Register<string?>(nameof(Start), null);

    public static readonly DependencyProperty EndProperty = Register<string?>(nameof(End), null);

    public HistoryGraph()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public ChartViewModel? Chart
    {
        get => (ChartViewModel?)GetValue(ChartProperty);
        set => SetValue(ChartProperty, value);
    }

    public int Revision
    {
        get => (int)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    /// <summary>The lines end before now. They are grey, and their end gets no sign.</summary>
    public bool IsOld
    {
        get => (bool)GetValue(IsOldProperty);
        set => SetValue(IsOldProperty, value);
    }

    /// <summary>What stands under the left edge.</summary>
    public string? Start
    {
        get => (string?)GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    /// <summary>What stands under the right edge.</summary>
    public string? End
    {
        get => (string?)GetValue(EndProperty);
        set => SetValue(EndProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var plot = new Rect(
            LabelWidth,
            Edge,
            Math.Max(0, ActualWidth - LabelWidth - Edge),
            Math.Max(0, ActualHeight - Edge - LabelHeight));
        if (Chart is not { } chart || plot.Width < 1 || plot.Height < 1)
        {
            return;
        }

        (double lowest, double highest) = RangeOf(chart);
        var grid = new Pen(TryFindResource("BorderBrush") as Brush ?? Brushes.Transparent, 1);
        grid.Freeze();
        bool isTight = plot.Height * GridStep / (highest - lowest) < LeastBetweenNumbers;
        bool hasNumber = false;
        for (double value = lowest; value <= highest; value += GridStep)
        {
            double y = Math.Round(LevelOf(value)) + 0.5;
            drawingContext.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            hasNumber = !isTight || !hasNumber;
            if (!hasNumber)
            {
                continue;
            }

            FormattedText label = SmallText.Create(
                this,
                value.ToString("0", CultureInfo.CurrentCulture));
            drawingContext.DrawText(
                label,
                new Point(plot.Left - 8 - label.Width, y - (label.Height / 2)));
        }

        FormattedText start = SmallText.Create(this, Start ?? string.Empty);
        drawingContext.DrawText(start, new Point(plot.Left, plot.Bottom + 1));
        FormattedText end = SmallText.Create(this, End ?? string.Empty);
        drawingContext.DrawText(end, new Point(plot.Right - end.Width, plot.Bottom + 1));

        DateTimeOffset? latest = chart.Series
            .Where(series => series.Series.Count > 0)
            .Select(series => (DateTimeOffset?)series.Series.TimestampAt(series.Series.Count - 1))
            .Max();
        if (latest is not { } to)
        {
            return;
        }

        foreach (ChartSeriesViewModel series in chart.Series)
        {
            Draw(series.Series, series.Line, to);
        }

        double LevelOf(double value) =>
            plot.Bottom - ((value - lowest) / (highest - lowest) * plot.Height);

        void Draw(MetricSeries values, ChartLine line, DateTimeOffset now)
        {
            Brush brush = TryFindResource(IsOld ? "TextMutedBrush" : $"{line}Brush") as Brush ?? Brushes.Transparent;
            var pen = new Pen(brush, 2)
            {
                DashStyle = line == ChartLine.Gpu ? new DashStyle([2.5, 2], 0) : DashStyles.Solid,
                DashCap = PenLineCap.Flat,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();

            Point? before = null;
            DateTimeOffset beforeAt = default;
            var path = new StreamGeometry();
            using (StreamGeometryContext context = path.Open())
            {
                for (int index = 0; index < values.Count; index++)
                {
                    DateTimeOffset at = values.TimestampAt(index);
                    double ago = (now - at) / MonitoringViewModel.PanelWindow;
                    if (!double.IsFinite(values[index]) || ago is < 0 or > 1)
                    {
                        before = null;
                        continue;
                    }

                    var point = new Point(plot.Right - (ago * plot.Width), LevelOf(values[index]));
                    if (before is null || at - beforeAt > Pause)
                    {
                        context.BeginFigure(point, false, false);
                    }
                    else
                    {
                        context.LineTo(point, true, false);
                    }

                    before = point;
                    beforeAt = at;
                }
            }

            path.Freeze();
            drawingContext.DrawGeometry(null, pen, path);
            if (!IsOld && before is { } last)
            {
                TelemetryChart.DrawMark(drawingContext, line, brush, last, 3.5);
            }
        }
    }

    /// <summary>40 to 80, and further where a temperature needs it.</summary>
    private static (double Lowest, double Highest) RangeOf(ChartViewModel chart)
    {
        double lowest = 40;
        double highest = 80;
        foreach (ChartSeriesViewModel series in chart.Series)
        {
            lowest = Math.Min(lowest, series.Series.Minimum() ?? lowest);
            highest = Math.Max(highest, series.Series.Maximum() ?? highest);
        }

        return (Math.Floor(lowest / GridStep) * GridStep, Math.Ceiling(highest / GridStep) * GridStep);
    }

    private static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(
        name,
        typeof(T),
        typeof(HistoryGraph),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    private sealed class Peer(HistoryGraph owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(HistoryGraph);

        protected override string GetNameCore() =>
            (owner.IsOld ? "Old readings. " : string.Empty) +
            (owner.Chart?.Summary ?? "Graph unavailable");
    }
}
