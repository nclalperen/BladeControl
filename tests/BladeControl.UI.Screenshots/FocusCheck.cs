using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.Runtime;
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

        // The button is gone once the service is back; the choice below it is not.
        Try("\"Reconnect\" worked", "Dynamic", () => Reconnect(serviceIsBack: true)),
        Try("\"Reconnect\" failed", "Reconnect", () => Reconnect(serviceIsBack: false)),

        // Stop in the first line goes away with what it stopped.
        Try("\"Stop\" at the top of the small panel", "Dynamic", () => StopInTheLine(small: true)),
        Try("\"Stop\" at the top of the full window", "Dynamic", () => StopInTheLine(small: false)),

        // Locked for as long as the laptop is too warm, and then open again.
        Try("the laptop was too warm, small panel", "Silent", () => TooWarmForAWhile(small: true)),
        Try("the laptop was too warm, full window", "Silent", () => TooWarmForAWhile(small: false)),

        // The same for Fixed: the graphics card's limits can be missing for one look.
        Try("Fixed could not start for a while", "Apply Fixed", FixedMissesSomethingForAWhile),

        // The button is gone once the record is on; the box above it is not.
        Try("\"Try again\" worked", "Write a record to disk", TryTheRecordAgain)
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
        shell.SelectedPage = shell.Diagnostics;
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

    private static string TooWarmForAWhile(bool small)
    {
        // The clock stands still: a slow machine must not make the readings old.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var fake = new FakeRuntimeUiClient();
        Pump.Wait(fake.StartThermalControlAsync("default", CancellationToken.None));
        fake.Status = fake.Status with
        {
            LatestAuthoritativeTelemetry = RuntimeUiSampleData.Telemetry(timestamp: now)
        };
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher),
            now: () => now);
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var model = new CompactControlViewModel(shell);
        var compact = new CompactControlWindow(model);
        var full = new MainWindow(shell, settings) { WindowStartupLocation = WindowStartupLocation.Manual };
        Window window = small ? compact : full;
        window.Show();
        try
        {
            Pump.UntilIdle();
            Program.Focus(window, "Silent");
            var used = (UIElement)Keyboard.FocusedElement;
            Answer(RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 78, 75)));
            if (used.IsEnabled)
            {
                throw new InvalidOperationException("It was not locked, so this proves nothing.");
            }

            Answer(RuntimeUiSampleData.ChangeAllowed);
            return FocusedOnce(() => used.IsEnabled);
        }
        finally
        {
            compact.CloseExplicitly();
            full.CloseExplicitly();
        }

        void Answer(PerformanceChangeVerdict change)
        {
            fake.Status = fake.Status with { PerformanceChange = change };
            Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
            Pump.UntilIdle();
        }
    }

    private static string FixedMissesSomethingForAWhile()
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
            shell.FansThermal.Mode = CoolingMode.Fixed;
            Pump.UntilIdle();
            Program.Focus(window, "Apply Fixed");
            var used = (UIElement)Keyboard.FocusedElement;
            Report(RuntimeUiSampleData.DoctorWithoutLimits);
            if (used.IsEnabled)
            {
                throw new InvalidOperationException("It was not locked, so this proves nothing.");
            }

            Report(RuntimeUiSampleData.Doctor());
            return FocusedOnce(() => used.IsEnabled);
        }
        finally
        {
            window.CloseExplicitly();
        }

        void Report(RuntimeDoctorReportDto report)
        {
            fake.Doctor = report;
            Pump.Wait(connection.RefreshDiagnosticsNowAsync(CancellationToken.None));
            Pump.UntilIdle();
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
        shell.SelectedPage = shell.Diagnostics;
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

    private static string TryTheRecordAgain()
    {
        var fake = new FakeRuntimeUiClient();
        fake.Status = fake.Status with
        {
            Record = new RecordStatus(true, false, WhyNot: RecordStatus.DiskFull)
        };
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        shell.SelectedPage = shell.Settings;
        var window = new MainWindow(shell, settings) { WindowStartupLocation = WindowStartupLocation.Manual };
        window.Show();
        try
        {
            Pump.UntilIdle();
            Program.Focus(window, "Try again");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.RecordGate = gate;
            fake.RecordWhenOn = new RecordStatus(true, false);
            UIElement used = PressEnter();
            RecordViewModel record = shell.Settings.Record;
            if (!record.TryAgainCommand.IsRunning || used.IsEnabled || !used.IsVisible)
            {
                throw new InvalidOperationException("The order did not start, so this proves nothing.");
            }

            // It answers, and only later something is on the disk. Until then the button stays.
            gate.SetResult();
            while (record.TryAgainCommand.IsRunning)
            {
                Pump.UntilIdle();
            }

            if (used.IsEnabled || !used.IsVisible)
            {
                throw new InvalidOperationException("The button moved before the record was on.");
            }

            fake.Status = fake.Status with { Record = new RecordStatus(true, true, fake.Now, fake.Now) };
            Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
            return FocusedOnce(() => !used.IsVisible);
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
