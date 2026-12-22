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
/// Uses the real small panel with the keyboard, on a sample service that takes its time, and says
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
        Try("Start Dynamic Cooling", "Stop Dynamic Cooling", refuse: false, CoolingMode.DynamicCurve)
    }.OfType<string>();

    private static string? Try(string used, string expected, bool refuse, CoolingMode mode)
    {
        string what = $"after \"{used}\" was {(refuse ? "refused" : "done")}";
        try
        {
            string found = Use(used, refuse, mode);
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
            if (!connection.IsCommandInFlight || used.IsEnabled)
            {
                throw new InvalidOperationException("The change did not start, so this proves nothing.");
            }

            gate.SetResult();
            var clock = Stopwatch.StartNew();
            while (shell.ResultAnnouncement is null)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(10))
                {
                    throw new TimeoutException("The change never ended.");
                }

                Pump.UntilIdle();
            }

            Pump.UntilIdle();
            return Keyboard.FocusedElement is UIElement element
                ? UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? ""
                : "nothing";
        }
        finally
        {
            window.CloseExplicitly();
        }
    }
}
