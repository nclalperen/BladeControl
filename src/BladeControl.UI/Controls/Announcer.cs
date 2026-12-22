using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace BladeControl.UI.Controls;

/// <summary>
/// Draws nothing; says its text through a screen reader each time the text changes.
/// </summary>
/// <remarks>
/// For the result of something the person just did. Unlike <see cref="LiveRegion"/> it does not
/// repeat itself when a hidden window is opened again: an old result is no longer news.
/// </remarks>
public sealed class Announcer : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(Announcer),
        new PropertyMetadata(null, OnTextChanged));

    public Announcer()
    {
        IsHitTestVisible = false;

        // Polite, so it waits for the control that was used to be read out first.
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private static void OnTextChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        var announcer = (Announcer)dependencyObject;
        if (announcer.IsVisible && !string.IsNullOrWhiteSpace((string?)args.NewValue))
        {
            LiveRegion.AnnounceWhenIdle(announcer, () => announcer.Text);
        }
    }

    private sealed class Peer(Announcer owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(Announcer);

        protected override string GetNameCore() => owner.Text ?? string.Empty;

        protected override bool IsControlElementCore() => !string.IsNullOrWhiteSpace(owner.Text);

        protected override bool IsContentElementCore() => IsControlElementCore();
    }
}
