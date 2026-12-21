using System.Windows;
using System.Windows.Input;

namespace BladeControl.UI.Controls;

internal static class ChoiceKeys
{
    /// <summary>
    /// Where a movement key goes from <paramref name="current"/>, skipping locked choices and
    /// staying put at either end. Null when the key does not move.
    /// </summary>
    public static T? Target<T>(Key key, IReadOnlyList<T> choices, T current)
        where T : UIElement
    {
        T[] open = [.. choices.Where(choice => choice == current || choice.IsEnabled)];
        int here = Array.IndexOf(open, current);
        return key switch
        {
            Key.Left or Key.Up => open[Math.Max(0, here - 1)],
            Key.Right or Key.Down => open[Math.Min(open.Length - 1, here + 1)],
            Key.Home => open[0],
            Key.End => open[^1],
            _ => null
        };
    }
}
