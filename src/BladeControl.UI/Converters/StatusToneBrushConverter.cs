using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Converters;

public sealed class StatusToneBrushConverter : IValueConverter
{
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture)
    {
        StatusTone tone = value switch
        {
            StatusTone actual => actual,
            bool isError => isError ? StatusTone.Danger : StatusTone.Good,
            _ => StatusTone.Neutral
        };

        // "Background", "Text", or nothing for borders and dots. Only a warning and a fault have a
        // colour of their own for words. Without a theme the element keeps the colour it has.
        return Find($"{tone}{parameter as string}Brush") ?? Find($"{tone}Brush") ??
            DependencyProperty.UnsetValue;

        static object? Find(string key) => Application.Current?.TryFindResource(key) as Brush;
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture) => Binding.DoNothing;
}
