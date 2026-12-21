using System.Windows.Controls;
using System.Windows.Input;

namespace BladeControl.UI.Controls;

/// <summary>
/// A list whose arrow keys only move, like <see cref="ChoiceButton"/>; Space or Enter selects.
/// </summary>
public sealed class ChoiceList : ListBox
{
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.OriginalSource is ListBoxItem current &&
            ItemContainerGenerator.IndexFromContainer(current) is >= 0 and var index)
        {
            if (e.Key is Key.Space or Key.Enter)
            {
                e.Handled = true;
                SelectedIndex = index;
                return;
            }

            ListBoxItem[] items = [.. Enumerable.Range(0, Items.Count)
                .Select(ItemContainerGenerator.ContainerFromIndex)
                .OfType<ListBoxItem>()];
            if (ChoiceKeys.Target(e.Key, items, current) is { } target)
            {
                e.Handled = true;
                target.Focus();
                return;
            }
        }

        base.OnKeyDown(e);
    }
}
