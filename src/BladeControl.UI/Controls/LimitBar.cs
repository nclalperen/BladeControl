using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>
/// One line for one chip, from 40 to 100 degrees: where it is now, and the white mark where the
/// laptop takes over or the chip slows down. Yellow is where Dynamic runs the fans at full speed.
/// </summary>
public sealed class LimitBar : FrameworkElement
{
    internal const double Coolest = 40;
    internal const double Hottest = 100;

    /// <summary>Room for half a sign at both ends.</summary>
    private const double Edge = 6;
    private const double Thickness = 4;
    private const double MarkWidth = 3;
    private const double MarkHeight = 13;

    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        nameof(Line),
        typeof(TakeoverLine),
        typeof(LimitBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public LimitBar()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public TakeoverLine? Line
    {
        get => (TakeoverLine?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    /// <summary>Where a temperature is on a line this wide. Beyond an end it stays at that end.</summary>
    internal static double PlaceOf(double temperature, double width) =>
        Edge + ((Math.Clamp(temperature, Coolest, Hottest) - Coolest) / (Hottest - Coolest) *
            Math.Max(0, width - (2 * Edge)));

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(LimitBar owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(LimitBar);

        protected override string GetNameCore() => owner.Line?.Picture ?? "No limits shown";
    }
}

/// <summary>The numbers under the lines of <see cref="LimitBar"/>.</summary>
public sealed class LimitScale : FrameworkElement
{
    public LimitScale()
    {
        IsHitTestVisible = false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new QuietPeer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        for (double value = LimitBar.Coolest; value <= LimitBar.Hottest; value += 20)
        {
            string number = value.ToString("0", CultureInfo.CurrentCulture);
            FormattedText text = SmallText.Create(
                this,
                value == LimitBar.Hottest ? $"{number} °C" : number);
            double middle = LimitBar.PlaceOf(value, ActualWidth);
            drawingContext.DrawText(text, new Point(middle - (text.Width / 2), 0));
        }
    }
}

/// <summary>The letters of a caption, for what is drawn.</summary>
internal static class SmallText
{
    public static FormattedText Create(FrameworkElement owner, string text) => new(
        text,
        CultureInfo.CurrentUICulture,
        owner.FlowDirection,
        new Typeface(
            owner.TryFindResource("TextFontFamily") as FontFamily ?? SystemFonts.MessageFontFamily,
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal),
        11.5,
        owner.TryFindResource("TextMutedBrush") as Brush ?? Brushes.Transparent,
        VisualTreeHelper.GetDpi(owner).PixelsPerDip);
}
