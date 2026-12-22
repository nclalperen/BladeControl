using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using BladeControl.Runtime;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>
/// Dynamic's two curves, from 40 to 100 degrees, and what is asked for now. Thick lines while
/// Dynamic runs, thin ones while it does not.
/// </summary>
/// <remarks>
/// Temperatures are where <see cref="LimitBar"/> has them, so that its lines above this picture and
/// the picture say the same place for the same temperature.
/// </remarks>
public sealed class CurveChart : FrameworkElement
{
    /// <summary>Left of the picture, for the speeds. A line above it begins there too.</summary>
    internal const double LabelWidth = 40;
    private const double LabelHeight = 18;
    private const double Edge = 8;

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture),
        typeof(CurvePicture),
        typeof(CurveChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public CurveChart()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public CurvePicture? Picture
    {
        get => (CurvePicture?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var plot = new Rect(
            LabelWidth,
            Edge,
            Math.Max(0, ActualWidth - LabelWidth),
            Math.Max(0, ActualHeight - Edge - LabelHeight));
        if (Picture is not { } picture || plot.Width < 20 || plot.Height < 20)
        {
            return;
        }

        (double lowest, double highest) = SpeedsOf(picture);
        DrawGrid();

        // First, so that a curve is never hidden.
        if (picture.IsInUse)
        {
            DrawFullFans(picture.CpuLimits, ChartLine.Cpu);
            DrawFullFans(picture.GpuLimits, ChartLine.Gpu);
        }

        DrawCurve(picture.Gpu, ChartLine.Gpu);
        DrawCurve(picture.Cpu, ChartLine.Cpu);
        if (picture.Fixed is { } speeds)
        {
            DrawFlat(speeds.Fan1);
            if (speeds.Fan2 != speeds.Fan1)
            {
                DrawFlat(speeds.Fan2);
            }
        }

        if (picture.Now is { Temperature: { } temperature } now)
        {
            DrawNow(new Point(PlaceOf(temperature), LevelOf(now.Rpm)));
        }

        double PlaceOf(double value) => plot.Left + LimitBar.PlaceOf(value, plot.Width);

        double LevelOf(double rpm) =>
            plot.Bottom - ((rpm - lowest) / (highest - lowest) * plot.Height);

        void DrawGrid()
        {
            Pen grid = Line("BorderBrush", 1);
            for (double rpm = lowest; rpm <= highest; rpm += 1000)
            {
                double y = Math.Round(LevelOf(rpm)) + 0.5;
                drawingContext.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                FormattedText label = SmallText.Create(
                    this,
                    rpm.ToString("N0", CultureInfo.CurrentCulture));
                drawingContext.DrawText(
                    label,
                    new Point(plot.Left - 6 - label.Width, y - (label.Height / 2)));
            }

            for (double value = LimitBar.Coolest; value <= LimitBar.Hottest; value += 20)
            {
                string number = value.ToString("0", CultureInfo.CurrentCulture);
                FormattedText label = SmallText.Create(
                    this,
                    value == LimitBar.Hottest ? $"{number} °C" : number);
                double left = Math.Min(
                    PlaceOf(value) - (label.Width / 2),
                    plot.Right - label.Width);
                drawingContext.DrawText(label, new Point(left, plot.Bottom + 2));
            }
        }

        void DrawFullFans(HandoverLimits? limits, ChartLine chip)
        {
            if (limits?.FullFans is not (>= LimitBar.Coolest and <= LimitBar.Hottest and { } from))
            {
                return;
            }

            double x = Math.Round(PlaceOf(from)) + 0.5;
            drawingContext.DrawLine(
                Line("WarningBrush", 1.5, chip == ChartLine.Gpu),
                new Point(x, plot.Top),
                new Point(x, plot.Bottom));
            TelemetryChart.DrawMark(
                drawingContext,
                chip,
                Find("WarningBrush"),
                new Point(x, plot.Bottom - 6),
                3.5);
        }

        void DrawCurve(IReadOnlyList<StoredThermalCurvePoint> points, ChartLine chip)
        {
            if (points.Count == 0)
            {
                return;
            }

            // The service keeps the first speed below the first point, and the last above the last.
            Point[] places = [.. points.Select(point =>
                new Point(PlaceOf(point.TemperatureCelsius), LevelOf(point.Rpm)))];
            var path = new StreamGeometry();
            using (StreamGeometryContext context = path.Open())
            {
                context.BeginFigure(
                    new Point(PlaceOf(LimitBar.Coolest), places[0].Y),
                    false,
                    false);
                context.PolyLineTo(places, true, false);
                context.LineTo(new Point(PlaceOf(LimitBar.Hottest), places[^1].Y), true, false);
            }

            path.Freeze();
            drawingContext.DrawGeometry(
                null,
                Line($"{chip}Brush", picture.IsInUse ? 2.5 : 1.25, chip == ChartLine.Gpu),
                path);

            // In the middle of the curve, on the side away from the other one.
            Point upper = places[Math.Min((places.Length / 2) + 1, places.Length - 1)];
            Point lower = places[places.Length / 2];
            FormattedText name = SmallText.Create(this, chip == ChartLine.Cpu ? "CPU" : "GPU");
            name.SetForegroundBrush(Find($"{chip}Brush"));
            bool isLeft = chip == ChartLine.Gpu;
            drawingContext.DrawText(
                name,
                new Point(
                    ((upper.X + lower.X) / 2) + (isLeft ? -8 - name.Width : 8),
                    ((upper.Y + lower.Y) / 2) - (isLeft ? name.Height : 0)));
        }

        void DrawFlat(int rpm)
        {
            double y = LevelOf(rpm);
            drawingContext.DrawLine(
                Line("TextPrimaryBrush", 2.5),
                new Point(plot.Left, y),
                new Point(plot.Right, y));
        }

        void DrawNow(Point at)
        {
            Pen guide = Line("TextMutedBrush", 1);
            drawingContext.DrawLine(guide, new Point(plot.Left, at.Y), at);
            drawingContext.DrawLine(guide, at, new Point(at.X, plot.Bottom));
            drawingContext.DrawEllipse(Find("SurfaceBrush"), null, at, 8, 8);
            drawingContext.DrawEllipse(Find("TextPrimaryBrush"), null, at, 6, 6);
        }
    }

    /// <summary>2,000 to 5,000 RPM, and further where a speed needs it.</summary>
    private static (double Lowest, double Highest) SpeedsOf(CurvePicture picture)
    {
        List<int> speeds = [2000, 5000];
        speeds.AddRange(picture.Cpu.Concat(picture.Gpu).Select(point => point.Rpm));
        if (picture.Now is { } now)
        {
            speeds.Add(now.Rpm);
        }

        if (picture.Fixed is { } flat)
        {
            speeds.AddRange([flat.Fan1, flat.Fan2]);
        }

        return (Math.Floor(speeds.Min() / 1000d) * 1000, Math.Ceiling(speeds.Max() / 1000d) * 1000);
    }

    private Brush Find(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    private Pen Line(string key, double thickness, bool isDashed = false)
    {
        var pen = new Pen(Find(key), thickness)
        {
            DashStyle = isDashed ? new DashStyle([2.5, 2], 0) : DashStyles.Solid,
            DashCap = PenLineCap.Flat,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private sealed class Peer(CurveChart owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(CurveChart);

        protected override string GetNameCore() => owner.Picture?.Summary ?? CurvePicture.NotKnownYet;
    }
}
