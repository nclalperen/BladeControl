using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Opens the real windows on sample data, saves a picture of each state, and lists the controls
/// a screen reader could not name. It never opens the runtime pipe.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: BladeControl.UI.Screenshots <output folder>");
            return 2;
        }

        string output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);

        // A binding that fails leaves an empty space rather than an error, so pictures alone
        // would not explain it.
        using var bindingLog = new TextWriterTraceListener(Path.Combine(output, "bindings.txt"));
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingLog);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        LoadAppResources();
        var camera = new Camera(output);
        var names = new NameCheck(output);
        int failures = 0;
        foreach (Scenario scenario in Scenario.All)
        {
            try
            {
                Capture(scenario, camera, names);
                Console.WriteLine($"ok      {scenario.Name}");
            }
            catch (Exception exception)
            {
                // Carry on: the other states' pictures are still worth having.
                failures++;
                Console.Error.WriteLine($"FAILED  {scenario.Name}: {exception}");
            }
        }

        Console.WriteLine($"{camera.Count} pictures in {output}");
        Console.WriteLine(names.WriteReport());
        bindingLog.Flush();
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// Loads App.xaml without starting the app. Constructing <see cref="App"/> queues its startup,
    /// which would connect to the runtime and add a tray icon, so that one operation is cancelled.
    /// </summary>
    private static void LoadAppResources()
    {
        DispatcherHooks hooks = Dispatcher.CurrentDispatcher.Hooks;
        int cancelled = 0;
        void Cancel(object sender, DispatcherHookEventArgs posted)
        {
            if (posted.Operation.Abort())
            {
                cancelled++;
            }
        }

        hooks.OperationPosted += Cancel;
        App app;
        try
        {
            app = new App();
        }
        finally
        {
            hooks.OperationPosted -= Cancel;
        }

        if (cancelled != 1)
        {
            throw new InvalidOperationException(
                $"Expected to cancel one queued app startup but cancelled {cancelled}.");
        }

        app.InitializeComponent();
    }

    private static void Capture(Scenario scenario, Camera camera, NameCheck names)
    {
        var fake = new FakeRuntimeUiClient();
        scenario.Arrange?.Invoke(fake);
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        using var compactModel = new CompactControlViewModel(shell);

        Poll();
        if (connection.IsOnline)
        {
            SeedHistory(shell);
        }

        if (scenario.Change is { } change)
        {
            change(fake, shell);
            Pump.UntilIdle();
            Poll();
        }

        var compact = new CompactControlWindow(compactModel);
        compact.Show();
        try
        {
            Pump.UntilIdle();
            camera.Save(compact, $"compact-{scenario.Name}");
            names.Inspect(compact, "Compact", scenario.Name);
        }
        finally
        {
            compact.CloseExplicitly();
        }

        if (scenario.Pages.Count == 0)
        {
            return;
        }

        var full = new MainWindow(shell, settings) { Left = 0, Top = 0 };
        full.Show();
        try
        {
            shell.SetAdvancedVisibility(true);
            foreach (string key in scenario.Pages)
            {
                shell.SelectedPage = shell.Pages.Single(page => page.Key == key);
                Poll();
                Pump.UntilIdle();
                camera.Save(full, $"full-{scenario.Name}-{key.ToLowerInvariant()}");
                names.Inspect(full, key, scenario.Name);
            }
        }
        finally
        {
            full.CloseExplicitly();
        }

        // Readings go stale after three seconds, which would put a warning in every picture.
        void Poll()
        {
            fake.TelemetrySample = RuntimeUiSampleData.Telemetry();
            fake.Status = fake.Status with { LatestAuthoritativeTelemetry = fake.TelemetrySample };
            Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
        }
    }

    private static void SeedHistory(ShellViewModel shell)
    {
        const int Samples = 238;
        DateTimeOffset end = DateTimeOffset.UtcNow;
        for (int age = Samples; age >= 1; age--)
        {
            double progress = (Samples - age) / (double)Samples;
            shell.Monitoring.Append(RuntimeUiSampleData.Telemetry(
                cpuTemperature: 53 + (8.5 * progress) + (2.2 * Math.Sin(age / 9d)),
                gpuTemperature: 47 + (5 * progress) + (1.1 * Math.Sin(age / 14d)),
                cpuPower: 34 + (8 * Math.Sin(age / 17d)),
                cpuLoad: 14 + (6 * Math.Sin(age / 7d)),
                gpuPower: 21 + (4 * Math.Sin(age / 23d)),
                gpuUtilization: 6 + (4 * Math.Sin(age / 11d)),
                timestamp: end.AddMilliseconds(-500 * age)));
        }
    }
}
