using System.Windows;
using System.Windows.Automation.Peers;

namespace BladeControl.UI.Controls;

/// <summary>For what only arranges or decorates: a screen reader passes it by, but not what is in it.</summary>
internal sealed class QuietPeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
{
    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override bool IsControlElementCore() => false;

    protected override bool IsContentElementCore() => false;
}
