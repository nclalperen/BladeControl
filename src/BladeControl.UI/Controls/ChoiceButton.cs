using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Controls;

/// <summary>
/// One of a row of choices that reach the laptop as soon as they are chosen.
/// </summary>
/// <remarks>
/// Arrow keys only move between the choices; Space or Enter chooses. A screen reader's own
/// "select" does the same as a click: the stock radio button would only move its tick, without
/// running the command, and so show a setting the laptop never received.
/// </remarks>
public sealed class ChoiceButton : RadioButton
{
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Enter)
        {
            e.Handled = true;

            // Holding the key down must not send the same change to the laptop again and again.
            if (!e.IsRepeat)
            {
                OnClick();
            }

            return;
        }

        if (Parent is Panel panel &&
            ChoiceKeys.Target(e.Key, [.. panel.Children.OfType<ChoiceButton>()], this) is { } target)
        {
            e.Handled = true;
            target.Focus();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ChoiceButton owner)
        : RadioButtonAutomationPeer(owner), ISelectionItemProvider
    {
        // "Selected" means the same as the tick. A choice not applied yet says so in its help text.
        bool ISelectionItemProvider.IsSelected => Choice.GetMark(owner) is ChoiceMark.Plain
            ? owner.IsChecked == true
            : Choice.GetMark(owner) is ChoiceMark.InUse;

        // The style says there whether it is in use. A lock comes after that, and does not replace it.
        protected override string GetHelpTextCore()
        {
            string help = base.GetHelpTextCore();
            return Choice.GetLockedHelp(owner) is not { Length: > 0 } locked ? help
                : help.Length == 0 ? locked
                : $"{help}. {locked}";
        }

        IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;

        void ISelectionItemProvider.Select()
        {
            if (!IsEnabled())
            {
                throw new ElementNotEnabledException();
            }

            // Queued, as a button's own peer does, so the caller is not held up by the command.
            _ = owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, owner.OnClick);
        }

        void ISelectionItemProvider.AddToSelection() => ((ISelectionItemProvider)this).Select();

        void ISelectionItemProvider.RemoveFromSelection() => throw new InvalidOperationException();
    }
}
