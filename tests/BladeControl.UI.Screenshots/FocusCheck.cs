using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Uses the real windows with the keyboard, on a sample service that takes its time, and says
/// where the focus is not where it belongs once the change is over.
/// </summary>
internal static class FocusCheck
{
    private const string Refusal = "The firmware did not confirm the change.";

    public static IEnumerable<string> Run() => new[]
    {
        Try("Silent", "Silent", refuse: true, CoolingMode.FirmwareAuto),
        Try("Silent", "Silent", refuse: false, CoolingMode.FirmwareAuto),
        Try("Apply Fixed", "Apply Fixed", refuse: false, CoolingMode.Fixed),

        // A refused Fixed closes the section the button is in.
        Try("Apply Fixed", "Fixed", refuse: true, CoolingMode.Fixed),
        Try("Start Dynamic Cooling", "Stop Dynamic", refuse: false, CoolingMode.DynamicCurve),

        // The button is gone once the service is back; the open page in the side bar is not.
        Try("\"Reconnect\" worked", "Performance", () => Reconnect(serviceIsBack: true)),
        Try("\"Reconnect\" failed", "Reconnect", () => Reconnect(serviceIsBack: false)),

        // Stop in the first line goes away with what it stopped.
        Try("\"Stop\" at the top of the small panel", "Dynamic", () => StopInTheLine(small: true)),
        Try("\"Stop\" at the top of the full window", "Performance", () => StopInTheLine(small: false))
    }.OfType<string>();

    private static string? Try(string used, string expected, bool refuse, CoolingMode mode) => Try(
        $"\"{used}\" was {(refuse ? "refused" : "done")}",
        expected,
        () => Use(used, refuse, mode));

    private static string? Try(string happened, string expected, Func<string> use)
    {
        string what = $"after {happened}";
        try
        {
            string found = use();
            Console.WriteLine($"focus   {what}: \"{found}\"");
            return found == expected ? null : $"{what}: \"{found}\" instead of \"{expected}\"";
        }
        catch (Exception exception)
        {
            return $"{what}: {exception}";
        }
    }

    private static string Use(string control, bool refuse, CoolingMode mode)
    {
        var fake = new FakeRuntimeUiClient();
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        using var shell = new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
        using var model = new CompactControlViewModel(shell);
        var window = new CompactControlWindow(model);
        window.Show();
        try
        {
            shell.FansThermal.Mode = mode;
            Pump.UntilIdle();
            Program.Focus(window, control);

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.CommandGate = gate;
            fake.RejectCommandsWith = refuse ? Refusal : null;
            UIElement used = PressEnter();
            if (!connection.IsCommandInFlight || used.IsEnabled)
            {
                throw new InvalidOperationException("The change did not start, so this proves nothing.");
            }

            gate.SetResult();
            return FocusedOnce(() => shell.ResultAnnouncement is not null);
        }
        finally
        {
            window.CloseExplicitly();
        }
    }

    private static string StopInTheLine(bool small)
    {
        var fake = new FakeRuntimeUiClient();
        Pump.Wait(fake.StartThermalControlAsync("default", CancellationToken.None));
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var model = new CompactControlViewModel(shell);
        shell.SelectedPage = shell.Performance;
        var compact = new CompactControlWindow(model);
        var full = new MainWindow(shell, settings) { WindowStartupLocation = WindowStartupLocation.Manual };
        Window window = small ? compact : full;
        window.Show();
        try
        {
            Pump.UntilIdle();
            Program.Focus(window, "Stop Dynamic");
            _ = PressEnter();
            return FocusedOnce(() => fake.StopThermalRequestCount == 1 &&
                !shell.FirstLine.StopCommand.IsRunning);
        }
        finally
        {
            compact.CloseExplicitly();
            full.CloseExplicitly();
        }
    }

    private static string Reconnect(bool serviceIsBack)
    {
        var fake = new FakeRuntimeUiClient();
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        shell.SelectedPage = shell.Performance;
        fake.IsOnline = false;
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        var window = new MainWindow(shell, settings) { WindowStartupLocation = WindowStartupLocation.Manual };
        window.Show();
        try
        {
            Pump.UntilIdle();
            Program.Focus(window, "Reconnect");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.StatusGate = gate;
            fake.IsOnline = serviceIsBack;
            UIElement used = PressEnter();
            if (!shell.ReconnectCommand.IsRunning || used.IsEnabled)
            {
                throw new InvalidOperationException("The attempt did not start, so this proves nothing.");
            }

            gate.SetResult();
            string focused = FocusedOnce(() => !shell.ReconnectCommand.IsRunning);
            return connection.IsOnline == serviceIsBack
                ? focused
                : throw new InvalidOperationException("The attempt ended the other way.");
        }
        finally
        {
            window.CloseExplicitly();
        }
    }

    private static UIElement PressEnter()
    {
        var used = (UIElement)Keyboard.FocusedElement;

        // Through the dispatcher, as a real key arrives, so the change also ends on this thread.
        used.Dispatcher.Invoke(() => used.RaiseEvent(new KeyEventArgs(
            Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(used)!,
            Environment.TickCount,
            Key.Enter)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        }));
        Pump.UntilIdle();
        return used;
    }

    private static string FocusedOnce(Func<bool> over)
    {
        var clock = Stopwatch.StartNew();
        while (!over())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException("It never ended.");
            }

            Pump.UntilIdle();
        }

        Pump.UntilIdle();
        return Keyboard.FocusedElement is UIElement element
            ? UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? ""
            : "nothing";
    }
}
