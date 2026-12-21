using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BladeControl.UI.Controls;

/// <summary>
/// A list whose keys only move, like <see cref="ChoiceButton"/>; Space or Enter selects. Letters
/// do nothing, and Page Up and Page Down scroll the page the list is on.
/// </summary>
public sealed class ChoiceList : ListBox
{
    // Typing a letter in a stock list selects the item that starts with it.
    public ChoiceList() => IsTextSearchEnabled = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key is Key.PageUp or Key.PageDown)
        {
            return;
        }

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
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            // The list itself has the focus, not an item. The stock list would select one.
            e.Handled = true;
            (ItemContainerGenerator.ContainerFromIndex(Math.Max(0, SelectedIndex)) as UIElement)?
                .Focus();
            return;
        }

        base.OnKeyDown(e);
    }
}
