using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Threading;

namespace BladeControl.UI.Controls;

/// <summary>
/// Makes a screen reader speak up about something the person did not ask for.
/// </summary>
/// <remarks>
/// Set on an element that is always on screen, so the news does not depend on which page is open.
/// While there is an announcement it is also what the element reads as.
/// </remarks>
public static class LiveRegion
{
    public static readonly DependencyProperty AnnouncementProperty =
        DependencyProperty.RegisterAttached(
            "Announcement",
            typeof(string),
            typeof(LiveRegion),
            new PropertyMetadata(null, OnAnnouncementChanged));

    /// <summary>
    /// Which emergency or fault the announcement is about, or null. Each is spoken once, also when
    /// its words change or other words stood here in between.
    /// </summary>
    public static readonly DependencyProperty SubjectProperty =
        DependencyProperty.RegisterAttached("Subject", typeof(string), typeof(LiveRegion));

    private static readonly DependencyProperty SpokenSubjectProperty =
        DependencyProperty.RegisterAttached("SpokenSubject", typeof(string), typeof(LiveRegion));

    private static readonly DependencyProperty IsQueuedProperty =
        DependencyProperty.RegisterAttached(
            "IsQueued",
            typeof(bool),
            typeof(LiveRegion),
            new PropertyMetadata(false));

    public static string? GetSubject(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(SubjectProperty);
    }

    public static void SetSubject(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(SubjectProperty, value);
    }

    public static string? GetAnnouncement(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(AnnouncementProperty);
    }

    public static void SetAnnouncement(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(AnnouncementProperty, value);
    }

    private static void OnAnnouncementChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not UIElement element)
        {
            return;
        }

        element.IsVisibleChanged -= OnVisibleChanged;
        if (string.IsNullOrWhiteSpace((string?)args.NewValue))
        {
            element.ClearValue(AutomationProperties.NameProperty);
            element.ClearValue(AutomationProperties.LiveSettingProperty);
            return;
        }

        AutomationProperties.SetName(element, (string)args.NewValue);
        AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Assertive);
        element.IsVisibleChanged += OnVisibleChanged;
        Announce(element);
    }

    // A window that was hidden when it happened still has to say so once it is opened.
    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        var element = (UIElement)sender;
        element.ClearValue(SpokenSubjectProperty);
        Announce(element);
    }

    private static void Announce(UIElement element)
    {
        // Two changes before anything is read out are one: only the last words are still there.
        if ((bool)element.GetValue(IsQueuedProperty))
        {
            return;
        }

        element.SetValue(IsQueuedProperty, true);
        AnnounceWhenIdle(element, () =>
        {
            element.SetValue(IsQueuedProperty, false);
            string? subject = GetSubject(element);
            if (!element.IsVisible ||
                (subject is not null && subject == (string?)element.GetValue(SpokenSubjectProperty)))
            {
                return null;
            }

            if (subject is not null)
            {
                element.SetValue(SpokenSubjectProperty, subject);
            }

            return GetAnnouncement(element);
        });
    }

    /// <summary>
    /// Asks screen readers to read <paramref name="element"/>, if it is still on screen and still
    /// has something to say once everything else is done. That includes focus moving back to a
    /// control, which would otherwise talk over the announcement.
    /// </summary>
    internal static void AnnounceWhenIdle(UIElement element, Func<string?> text) =>
        _ = element.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (!string.IsNullOrWhiteSpace(text()) && element.IsVisible)
            {
                UIElementAutomationPeer.CreatePeerForElement(element)?
                    .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        });
}
