using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using BladeControl.Runtime;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>The real windows on a laptop that is too warm for a change of the mode.</summary>
public sealed partial class WpfViewSmokeTests
{
    private const string TooWarmNow =
        "Too warm to change this now: GPU 78\u00A0°C, works below 75\u00A0°C. Or stop Dynamic, and start it " +
        "again once the laptop is cooler.";

    private static void AssertNothingIsSentWhileItIsTooWarm()
    {
        AssertNothingIsSentWhileItIsTooWarm(inFullWindow: false);
        AssertNothingIsSentWhileItIsTooWarm(inFullWindow: true);
    }

    private static void AssertNothingIsSentWhileItIsTooWarm(bool inFullWindow)
    {
        // Stands still: a slow machine must not make the readings old.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var fake = new FakeRuntimeUiClient();
        fake.Status = RuntimeUiSampleData.Status(
            state: "Running",
            sessionId: Guid.NewGuid(),
            currentProfile: "Thermal/default",
            effectiveFanTargetRpm: 3400,
            telemetry: RuntimeUiSampleData.Telemetry(timestamp: now));
        var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher(), now: () => now);
        connection.SetWindowOnScreen(true);
        Answer(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 78, 75)));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var panel = new CompactControlViewModel(shell);
        var full = new BladeControl.UI.MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false
        };
        var compact = new BladeControl.UI.CompactControlWindow(panel);
        Window window = inFullWindow ? full : compact;
        window.Show();
        try
        {
            Settle(window);
            Assert.IsTrue(ShowsAnywhere(window, TooWarmNow), "The reason is not on screen.");
            foreach (string mode in new[] { "Balanced", "Silent", "Custom" })
            {
                ChoiceButton choice = Mode(mode);
                Assert.IsFalse(choice.IsEnabled, mode);
                StringAssert.Contains(PeerOf(choice).GetHelpText(), TooWarmNow, mode);
                PressAndLetGo(choice, Key.Enter);
                PressAndLetGo(choice, Key.Space);
                Assert.ThrowsException<ElementNotEnabledException>(() => Select(choice), mode);
                Settle(window);
            }

            StringAssert.StartsWith(PeerOf(Mode("Balanced")).GetHelpText(), "In use");
            Assert.AreEqual(0, fake.PerformanceRequests.Count);

            Poll(RuntimeUiSampleData.ChangeAllowed);
            Assert.IsFalse(ShowsAnywhere(window, TooWarmNow));
            Assert.AreEqual("In use", PeerOf(Mode("Balanced")).GetHelpText());
            Assert.AreEqual(string.Empty, PeerOf(Mode("Silent")).GetHelpText());
            PressAndLetGo(Mode("Silent"), Key.Enter);
            Settle(window);
            PressAndLetGo(Mode("Balanced"), Key.Space);
            Settle(window);
            Select(Mode("Silent"));
            Settle(window);
            CollectionAssert.AreEqual(
                new[] { "Silent", "Balanced", "Silent" },
                fake.PerformanceRequests.Select(request => request.Mode).ToArray());

            // Levels that are open stay as chosen. Only what would send them is locked.
            PressAndLetGo(Mode("Custom"), Key.Enter);
            Assert.IsTrue(shell.Performance.TrySelectCpuLevel("High"));
            Settle(window);
            Assert.IsTrue(ButtonCalled("Apply").IsEnabled);
            Poll(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 78, 75)));
            Button apply = ButtonCalled("Apply");
            Assert.IsFalse(apply.IsEnabled);
            Assert.IsTrue(ShowsAnywhere(window, TooWarmNow), "Not beside Apply.");
            Assert.AreEqual(TooWarmNow, PeerOf(apply).GetHelpText());
            Assert.ThrowsException<ElementNotEnabledException>(() => Invoke(apply));
            Assert.AreEqual("High", shell.Performance.SelectedCpuLevel);
            Assert.IsTrue(ButtonCalled("Undo").IsEnabled);
            Assert.AreEqual(3, fake.PerformanceRequests.Count);

            Poll(RuntimeUiSampleData.ChangeAllowed);
            Invoke(ButtonCalled("Apply"));
            Settle(window);
            Assert.AreEqual(
                new ApplyPerformanceProfileRequest("Custom", "High", "Low"),
                fake.PerformanceRequests[^1]);
            Assert.AreEqual(4, fake.PerformanceRequests.Count);
        }
        finally
        {
            full.CloseExplicitly();
            compact.CloseExplicitly();
        }

        void Answer(PerformanceChangeVerdict change)
        {
            fake.Status = fake.Status with { PerformanceChange = change };
            connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        void Poll(PerformanceChangeVerdict change)
        {
            Answer(change);
            Settle(window);
        }

        ChoiceButton Mode(string name) => AllDescendants(window).OfType<ChoiceButton>()
            .Single(item => item.IsVisible && Equals(item.Content, name));

        Button ButtonCalled(string name) => AllDescendants(window).OfType<Button>()
            .Single(item => item.IsVisible && Equals(item.Content, name));
    }

    private static AutomationPeer PeerOf(UIElement element) =>
        UIElementAutomationPeer.CreatePeerForElement(element);

    private static void Select(ChoiceButton choice) =>
        ((ISelectionItemProvider)PeerOf(choice).GetPattern(PatternInterface.SelectionItem)).Select();

    private static void Invoke(Button button) =>
        ((IInvokeProvider)PeerOf(button).GetPattern(PatternInterface.Invoke)).Invoke();

    private static void PressAndLetGo(UIElement element, Key key)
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
}
