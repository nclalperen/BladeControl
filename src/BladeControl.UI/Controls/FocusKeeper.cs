using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BladeControl.UI.Controls;

/// <summary>
/// Gives the keyboard focus back to the control that was used.
/// </summary>
/// <remarks>
/// Every control that changes the laptop is locked while a change is being applied. WPF takes the
/// focus away from a control that gets locked and never returns it, so someone using the keyboard
/// had to start again from the top of the window after each change.
/// </remarks>
public static class FocusKeeper
{
    /// <summary>Set on a window to switch this on for everything in it.</summary>
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn",
        typeof(bool),
        typeof(FocusKeeper),
        new PropertyMetadata(false, OnIsOnChanged));

    /// <summary>
    /// The control that opens up when this one has done its work, as Stop does after Start.
    /// </summary>
    public static readonly DependencyProperty CounterpartProperty =
        DependencyProperty.RegisterAttached(
            "Counterpart",
            typeof(UIElement),
            typeof(FocusKeeper),
            new PropertyMetadata(null));

    /// <summary>
    /// Set on a section that can disappear: where the focus goes when it does. Usually the choice
    /// that opened the section. In a list it goes to the selected item.
    /// </summary>
    public static readonly DependencyProperty HomeProperty = DependencyProperty.RegisterAttached(
        "Home",
        typeof(UIElement),
        typeof(FocusKeeper),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsOn(DependencyObject element) =>
        (bool)Checked(element).GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject element, bool value) =>
        Checked(element).SetValue(IsOnProperty, value);

    public static UIElement? GetCounterpart(DependencyObject element) =>
        (UIElement?)Checked(element).GetValue(CounterpartProperty);

    public static void SetCounterpart(DependencyObject element, UIElement? value) =>
        Checked(element).SetValue(CounterpartProperty, value);

    public static UIElement? GetHome(DependencyObject element) =>
        (UIElement?)Checked(element).GetValue(HomeProperty);

    public static void SetHome(DependencyObject element, UIElement? value) =>
        Checked(element).SetValue(HomeProperty, value);

    private static DependencyObject Checked(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element;
    }

    private static void OnIsOnChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is Window window && args.NewValue is true)
        {
            _ = new Keeper(window);
        }
    }

    /// <summary>Lives as long as its window, whose events hold on to it.</summary>
    private sealed class Keeper
    {
        private readonly Window _window;
        private UIElement? _lost;
        private UIElement? _counterpart;
        private UIElement? _home;

        public Keeper(Window window)
        {
            _window = window;
            window.LostKeyboardFocus += OnLostKeyboardFocus;
            window.GotKeyboardFocus += OnGotKeyboardFocus;
        }

        private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs args)
        {
            // A control that is still usable lost the focus because the person moved on.
            if (args.OldFocus is UIElement old &&
                old != _window &&
                _window.IsVisible &&
                !IsUsable(old))
            {
                Forget();
                _lost = old;
                _counterpart = GetCounterpart(old);
                _home = GetHome(old);
                Watch(_lost);
                Watch(_counterpart);
                Watch(_home);
            }
        }

        private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs args)
        {
            if (_lost is null)
            {
                return;
            }

            if (IsWaiting())
            {
                ReturnSoon();
            }
            else
            {
                Forget();
            }
        }

        private void OnUsableChanged(object sender, DependencyPropertyChangedEventArgs args) =>
            ReturnSoon();

        // Later, because one change of state locks and unlocks several controls one by one.
        private void ReturnSoon() =>
            _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, Return);

        private void Return()
        {
            if (_lost is not { } lost || !IsWaiting())
            {
                return;
            }

            UIElement? target =
                IsUsable(lost) ? lost
                : IsUsable(_counterpart) ? _counterpart
                : !lost.IsVisible && IsUsable(_home) ? SelectedItemOf(_home!)
                : null;
            if (target is not null)
            {
                Forget();
                _ = target.Focus();
            }
        }

        /// <summary>
        /// True while the focus is only parked on something around the control that lost it.
        /// </summary>
        private bool IsWaiting() =>
            Keyboard.FocusedElement is Visual focused &&
            focused != _lost &&
            focused.IsAncestorOf(_lost!);

        private void Forget()
        {
            Unwatch(_lost);
            Unwatch(_counterpart);
            Unwatch(_home);
            _lost = _counterpart = _home = null;
        }

        private static UIElement SelectedItemOf(UIElement home) =>
            home is ListBox { SelectedItem: { } selected } list &&
            list.ItemContainerGenerator.ContainerFromItem(selected) is UIElement item
                ? item
                : home;

        private static bool IsUsable(UIElement? element) =>
            element is { IsEnabled: true, IsVisible: true };

        private void Watch(UIElement? element)
        {
            if (element is not null)
            {
                element.IsEnabledChanged += OnUsableChanged;
                element.IsVisibleChanged += OnUsableChanged;
            }
        }

        private void Unwatch(UIElement? element)
        {
            if (element is not null)
            {
                element.IsEnabledChanged -= OnUsableChanged;
                element.IsVisibleChanged -= OnUsableChanged;
            }
        }
    }
}
