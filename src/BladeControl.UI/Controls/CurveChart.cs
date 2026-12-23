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
        if (!InView.GetIsSeen(this))
        {
            return;
        }

        var plot = new Rect(
            LabelWidth,
            Edge,
            Math.Max(0, ActualWidth - LabelWidth),
            Math.Max(0, ActualHeight - Edge - LabelHeight));
        if (Picture is not { } picture || plot.Width < 20 || plot.Height < 20)
        {
            return;
        }

        // What must not go through the name of a curve.
        List<Rect> lines = [];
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

        DrawName(picture.Gpu, ChartLine.Gpu);
        DrawName(picture.Cpu, ChartLine.Cpu);

        double PlaceOf(double value) => plot.Left + LimitBar.PlaceOf(value, plot.Width);

        double LevelOf(double rpm) =>
            plot.Bottom - ((rpm - lowest) / (highest - lowest) * plot.Height);

        void DrawGrid()
        {
            Pen grid = Line("BorderBrush", 1);
            for (double rpm = lowest; rpm <= highest; rpm += 1000)
            {
                double y = Math.Round(LevelOf(rpm)) + 0.5;
                lines.Add(new Rect(plot.Left, y, plot.Width, 0));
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
            lines.Add(new Rect(new Point(x, plot.Top), new Point(x, plot.Bottom)));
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
            Point[] places = PlacesOf(points);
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
        }

        Point[] PlacesOf(IReadOnlyList<StoredThermalCurvePoint> points) => [.. points.Select(point =>
            new Point(PlaceOf(point.TemperatureCelsius), LevelOf(point.Rpm)))];

        void DrawName(IReadOnlyList<StoredThermalCurvePoint> points, ChartLine chip)
        {
            Point[] places = PlacesOf(points);
            if (places.Length == 0)
            {
                return;
            }

            FormattedText name = SmallText.Create(this, chip == ChartLine.Cpu ? "CPU" : "GPU");
            name.SetForegroundBrush(Find($"{chip}Brush"));

            // As near to the middle of the curve as there is room between the other lines, on the side
            // away from the other curve.
            const int Steps = 12;
            const double Room = 2;
            double middle = (places[0].Y + places[^1].Y) / 2;
            Rect[] spots = [.. places.Zip(places.Skip(1))
                .SelectMany(part => Enumerable.Range(0, Steps + 1).Select(step =>
                    part.First + ((part.Second - part.First) * step / Steps)))
                .DefaultIfEmpty(places[0])
                .OrderBy(at => Math.Abs(at.Y - middle))
                .Select(at => new Rect(
                    chip == ChartLine.Gpu ? at.X - 8 - name.Width : at.X + 8,
                    chip == ChartLine.Gpu ? at.Y - name.Height : at.Y,
                    name.Width,
                    name.Height))];
            Rect spot = spots.FirstOrDefault(
                spot => plot.Contains(spot) &&
                    !lines.Any(line => Rect.Inflate(line, Room, Room).IntersectsWith(spot)),
                spots[0]);
            drawingContext.DrawText(name, spot.TopLeft);
        }

        void DrawFlat(int rpm)
        {
            double y = LevelOf(rpm);
            lines.Add(new Rect(plot.Left, y, plot.Width, 0));
            drawingContext.DrawLine(
                Line("TextPrimaryBrush", 2.5),
                new Point(plot.Left, y),
                new Point(plot.Right, y));
        }

        void DrawNow(Point at)
        {
            lines.Add(new Rect(new Point(plot.Left, at.Y), at));
            lines.Add(new Rect(at, new Point(at.X, plot.Bottom)));

            // More than the dot itself: a name right beside it would read as its name.
            lines.Add(new Rect(at.X - 20, at.Y - 20, 40, 40));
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
