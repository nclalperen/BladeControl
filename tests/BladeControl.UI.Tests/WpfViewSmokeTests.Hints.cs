using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>The hints under the mouse pointer, opened as WPF itself opens them.</summary>
public sealed partial class WpfViewSmokeTests
{
    [TestMethod]
    public void TheHintOfAMessageGoesWithTheMessage() => AssertPassed("Message hint");

    [TestMethod]
    public void AnOpenHintGoesWithItsText() => AssertPassed("Hint text");

    [TestMethod]
    public void AHintWithoutATextDoesNotOpen() => AssertPassed("Hint never");

    [TestMethod]
    public void AnOpenHintGoesWhenItsElementIsHidden() => AssertPassed("Hint hidden");

    [TestMethod]
    public void AnOpenHintGoesWhenItsElementIsTakenAway() => AssertPassed("Hint taken");

    [TestMethod]
    public void EveryHintWithATextShowsIt() => AssertPassed("Hints");

    /// <summary>In both windows, and also when the service is older. The next message shows its own.</summary>
    private static void AssertTheHintOfAMessageGoesWithIt()
    {
        foreach (bool isOldService in new[] { false, true })
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var fake = new FakeRuntimeUiClient(() => now) { IsOldService = isOldService };
            var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher(), now: () => now);
            connection.SetWindowOnScreen(true);
            var settings = new UiSettings { MinimizeToTray = false };
            using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
            using var panel = new CompactControlViewModel(shell);
            PollFor(1);
            InBothWindows(shell, panel, settings, window =>
            {
                Apply(window);
                string whole = panel.OperationMessage!;
                Border box = AllDescendants(window).OfType<Border>().Single(item =>
                    BindingOperations.GetBinding(item, FrameworkElement.ToolTipProperty)?.Path.Path ==
                        nameof(CompactControlViewModel.OperationMessage));
                using var hint = new OpenHint(box);
                Assert.IsTrue(hint.IsSeen, "It never opened.");
                Assert.AreEqual(whole, hint.Words);

                PollFor(7.5);
                Assert.IsTrue(hint.IsSeen, "It went before the message.");
                PollFor(0.5);
                Assert.IsFalse(panel.HasOperationMessage);
                Assert.IsFalse(hint.IsSeen, "The message is gone and its hint is not.");

                Apply(window);
                Assert.AreEqual(panel.OperationMessage, hint.Words, "The next message.");
                PollFor(8);
                Assert.IsFalse(hint.IsSeen, "The next message is gone and its hint is not.");
            });

            void Apply(Window window)
            {
                ApplyFirmware(shell, window);
                Assert.IsTrue(panel.HasOperationMessage);
            }

            void PollFor(double seconds)
            {
                for (double passed = 0; passed < seconds; passed += 0.5)
                {
                    now += TimeSpan.FromSeconds(0.5);
                    fake.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: now);
                    connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
            }
        }
    }

    /// <summary>The element stays, so this is about the text alone. A new text may show again.</summary>
    private static void AssertAnOpenHintGoesWithItsText() => OnAnElement((_, element) =>
    {
        foreach (string? nothing in new[] { null, string.Empty, "  \r\n" })
        {
            element.ToolTip = "Before";
            using var hint = new OpenHint(element);
            Assert.AreEqual("Before", hint.Words);
            element.ToolTip = nothing;
            Assert.IsFalse(hint.IsSeen, $"Still there with \"{nothing}\".");
            element.ToolTip = "After";
            Assert.AreEqual("After", hint.Words);
            element.ToolTip = nothing;
            Assert.IsFalse(hint.IsSeen, $"There again with \"{nothing}\".");
        }
    });

    private static void AssertAHintWithoutATextDoesNotOpen() => OnAnElement((_, element) =>
    {
        foreach (string? nothing in new[] { null, string.Empty, "  \r\n" })
        {
            element.ToolTip = nothing;
            using var hint = new OpenHint(element);
            Assert.IsFalse(hint.IsSeen, $"It opened with \"{nothing}\".");
        }
    });

    private static void AssertAnOpenHintGoesWhenItsElementIsHidden() => OnAnElement((_, element) =>
    {
        foreach (Visibility away in new[] { Visibility.Collapsed, Visibility.Hidden })
        {
            element.ToolTip = "Words";
            using var hint = new OpenHint(element);
            Assert.AreEqual("Words", hint.Words);
            element.Visibility = away;
            Assert.IsFalse(hint.IsSeen, $"Still there: {away}.");
            element.Visibility = Visibility.Visible;

            // What it stands in, as when a page or a part of the panel goes.
            Assert.AreEqual("Words", hint.Words);
            var around = (UIElement)VisualTreeHelper.GetParent(element);
            around.Visibility = away;
            Assert.IsFalse(hint.IsSeen, $"Still there, around it: {away}.");
            around.Visibility = Visibility.Visible;
        }
    });

    private static void AssertAnOpenHintGoesWhenItsElementIsTakenAway() => OnAnElement((around, element) =>
    {
        element.ToolTip = "Words";
        using var hint = new OpenHint(element);
        Assert.AreEqual("Words", hint.Words);
        around.Children.Remove(element);
        Assert.IsFalse(hint.IsSeen);
    });

    /// <summary>All of them in the real windows, whatever the service does.</summary>
    private static void AssertEveryHintShowsItsText()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string state in new[]
        {
            "Firmware", "Older service", "Custom", "Fixed chosen", "Dynamic", "nobody known", "Fault",
            "Failed", "Offline", "Lost"
        })
        {
            var fake = new FakeRuntimeUiClient { IsOldService = state == "Older service" };
            Arrange(fake, state);
            var connection = new RuntimeConnection(fake, new ImmediateUiDispatcher());
            connection.SetWindowOnScreen(true);
            connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            var settings = new UiSettings { MinimizeToTray = false };
            using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
            using var panel = new CompactControlViewModel(shell);
            if (state == "Fixed chosen")
            {
                shell.FansThermal.Mode = CoolingMode.Fixed;
            }

            if (state == "Lost")
            {
                fake.IsOnline = false;
                connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            InBothWindows(shell, panel, settings, window =>
            {
                if (state == "Failed")
                {
                    fake.RejectCommandsWith = "The laptop did not confirm the change. Its fans run as before.";
                    ApplyFirmware(shell, window);
                    Assert.IsTrue(panel.OperationIsError);
                }

                foreach (FrameworkElement element in AllDescendants(window).OfType<FrameworkElement>()
                    .Where(item => item.IsVisible && item.ToolTip is not null).ToArray())
                {
                    string where = $"{state}, {window.GetType().Name}, {element.GetType().Name}";
                    var words = element.ToolTip as string;
                    Assert.IsFalse(string.IsNullOrWhiteSpace(words), $"{where}: a hint without words.");
                    using var hint = new OpenHint(element);
                    Assert.IsTrue(hint.IsSeen, $"{where}: \"{words}\" does not show.");
                    Assert.AreEqual(words, hint.Words, where);
                    seen.Add(words!);
                }
            });
        }

        foreach (string words in new[]
        {
            "Hide BladeControl", "One speed for both fans", "Runtime online", "Runtime offline",
            "Opens the full window with the whole reason", "Lowest CPU power ceiling.",
            "Reads the mode and the fans from the laptop again",
            "Runs explicit provider qualification and the full firmware diagnostic snapshot."
        })
        {
            Assert.IsTrue(seen.Contains(words), $"\"{words}\" was never there, so it was not checked.");
        }
    }

    private static void ApplyFirmware(ShellViewModel shell, Window window)
    {
        AsyncRelayCommand command = shell.FansThermal.ApplyFirmwareAutoCommand;
        command.Execute(null);
        while (command.IsRunning)
        {
            Settle(window);
        }

        Settle(window);
    }

    private static void InBothWindows(
        ShellViewModel shell,
        CompactControlViewModel panel,
        UiSettings settings,
        Action<Window> look)
    {
        var full = new BladeControl.UI.MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        var compact = new BladeControl.UI.CompactControlWindow(panel) { ShowActivated = false };
        full.Show();
        compact.Show();
        try
        {
            foreach (Window window in new Window[] { compact, full })
            {
                Settle(window);
                look(window);
            }
        }
        finally
        {
            full.CloseExplicitly();
            compact.CloseExplicitly();
        }
    }

    /// <summary>One element of no page, with the theme of the app.</summary>
    private static void OnAnElement(Action<StackPanel, FrameworkElement> look)
    {
        var element = new TextBlock { Text = "Element" };
        var around = new StackPanel { Children = { element } };
        var window = new Window
        {
            Width = 260,
            Height = 120,
            Content = around,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        window.Show();
        try
        {
            Settle(window);
            look(around, element);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The hint of an element, as after the mouse has rested on it. WPF makes the box, binds it to the
    /// element and leaves it open. A test cannot move the mouse there, so this asks the part of WPF
    /// that does it after the wait.
    /// </summary>
    private sealed class OpenHint : IDisposable
    {
        private const BindingFlags Hidden =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Type Service = typeof(ToolTip).Assembly.GetType(
            "System.Windows.Controls.PopupControlService",
            throwOnError: true)!;

        private readonly object _service = Service.GetProperty("Current", Hidden)!.GetValue(null)!;
        private readonly ToolTip _box;

        public OpenHint(FrameworkElement element)
        {
            Call("DismissToolTips");
            Call("ShowToolTip", element, false);
            _box = (ToolTip)Service.GetProperty("CurrentToolTip", Hidden)!.GetValue(_service)!;
            Assert.IsNotNull(_box, "WPF made no hint.");
        }

        /// <summary>Whether anything of it is on the screen, also an empty frame.</summary>
        public bool IsSeen
        {
            get
            {
                _box.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return _box is { IsOpen: true, IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 };
            }
        }

        public string? Words => IsSeen
            ? AllDescendants(_box).OfType<TextBlock>().Single(text => text.IsVisible).Text
            : null;

        public void Dispose() => Call("DismissToolTips");

        private void Call(string name, params object[] values) =>
            Service.GetMethod(name, Hidden)!.Invoke(_service, values);
    }
}
