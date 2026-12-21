using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Some choices reach the laptop the moment they are chosen, so moving between them with the
/// arrow keys must never choose one.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ChoiceKeyTests
{
    [TestMethod]
    public void ArrowsMoveBetweenButtonsAndOnlySpaceOrEnterApplies() => OnWindow(window =>
    {
        var applied = new List<string>();
        ChoiceButton balanced = Button("Balanced");
        ChoiceButton silent = Button("Silent");
        ChoiceButton custom = Button("Custom");
        var panel = new StackPanel { Children = { balanced, silent, custom } };
        window.Content = panel;
        window.UpdateLayout();
        balanced.IsChecked = true;
        balanced.Focus();

        Press(balanced, Key.Right);
        Assert.AreSame(silent, FocusManager.GetFocusedElement(window));
        Press(silent, Key.Down);
        Assert.AreSame(custom, FocusManager.GetFocusedElement(window));

        // Stops at the end rather than wandering into the next group.
        Press(custom, Key.Right);
        Assert.AreSame(custom, FocusManager.GetFocusedElement(window));
        Press(custom, Key.Left);
        Assert.AreSame(silent, FocusManager.GetFocusedElement(window));
        Assert.AreEqual(0, applied.Count, "Moving must not apply anything.");
        Assert.IsTrue(balanced.IsChecked);

        Press(silent, Key.Enter);
        CollectionAssert.AreEqual(new[] { "Silent" }, applied);
        Assert.IsTrue(silent.IsChecked);

        Press(custom, Key.Space);
        CollectionAssert.AreEqual(new[] { "Silent", "Custom" }, applied);

        silent.IsEnabled = false;
        custom.Focus();
        Press(custom, Key.Left);
        Assert.AreSame(balanced, FocusManager.GetFocusedElement(window), "Skips a locked choice.");

        ChoiceButton Button(string name) => new()
        {
            Content = name,
            Command = new RelayCommand(() => applied.Add(name))
        };
    });

    [TestMethod]
    public void ChoosingThroughAScreenReaderAppliesInsteadOfOnlyMovingTheTick() => OnWindow(window =>
    {
        int applied = 0;
        var choice = new ChoiceButton
        {
            Content = "Silent",
            Command = new RelayCommand(() => applied++)
        };
        window.Content = choice;
        window.UpdateLayout();

        var item = (ISelectionItemProvider)UIElementAutomationPeer
            .CreatePeerForElement(choice)
            .GetPattern(PatternInterface.SelectionItem);
        item.Select();
        choice.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        Assert.AreEqual(1, applied);
        Assert.IsTrue(item.IsSelected);
    });

    [TestMethod]
    public void ArrowsMoveThroughAListAndOnlySpaceOrEnterSelects() => OnWindow(window =>
    {
        var list = new ChoiceList { ItemsSource = new[] { "Balanced", "Silent", "Custom" } };
        window.Content = list;
        window.UpdateLayout();
        list.SelectedIndex = 0;
        ListBoxItem[] items = [.. Enumerable.Range(0, 3)
            .Select(index => (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index))];
        items[0].Focus();

        Press(items[0], Key.Right);
        Assert.IsTrue(items[1].IsFocused);
        Assert.AreEqual(0, list.SelectedIndex, "Moving must not select.");
        Press(items[1], Key.Enter);
        Assert.AreEqual(1, list.SelectedIndex);

        Press(items[1], Key.End);
        Assert.IsTrue(items[2].IsFocused);
        Assert.AreEqual(1, list.SelectedIndex);
        Press(items[2], Key.Space);
        Assert.AreEqual(2, list.SelectedIndex);
    });

    [TestMethod]
    public void AnAnnouncementIsAnAssertiveLiveRegionAndIsTakenBackAfterwards() => OnWindow(window =>
    {
        var text = new TextBlock { Text = "Stopped" };
        window.Content = text;
        window.UpdateLayout();

        LiveRegion.SetAnnouncement(text, "Too hot.");
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(text);
        Assert.AreEqual("Too hot.", peer.GetName());
        Assert.AreEqual(System.Windows.Automation.AutomationLiveSetting.Assertive, peer.GetLiveSetting());

        LiveRegion.SetAnnouncement(text, null);
        Assert.AreEqual("Stopped", peer.GetName());
        Assert.AreEqual(System.Windows.Automation.AutomationLiveSetting.Off, peer.GetLiveSetting());
    });

    private static void Press(UIElement element, Key key)
    {
        foreach (RoutedEvent routed in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
        {
            element.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(element)!,
                Environment.TickCount,
                key)
            {
                RoutedEvent = routed
            });
        }
    }

    private static void OnWindow(Action<Window> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var window = new Window
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                Width = 300,
                Height = 200,
                ShowInTaskbar = false
            };
            try
            {
                window.Show();
                test(window);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "Keyboard test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }
}
