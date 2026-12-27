using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Opens the real windows on sample data, saves a picture of each state, and fails if a
/// window does not draw, a screen reader could not name one of its controls, or something in it is too
/// faint to read. It never opens the runtime pipe.
/// </summary>
internal static class Program
{
    /// <summary>Between the smallest window and the first one, where a second column just fits.</summary>
    private const double BetweenWidth = 1200;
    private const double BetweenHeight = 800;

    /// <summary>What Windows suggests for the laptop's own screen and what it offers beside it.</summary>
    private static readonly double[] Scales = [1.5, 2];

    [STAThread]
    private static int Main(string[] args)
    {
        switch (args)
        {
            case ["panel-stop-screen", string percent]:
                return RealMouse.ChangeScreen(int.Parse(percent));
            case ["panel-stop-other"]:
                return PanelStopCheck.RunOther();
            case ["panel-stop-first", string number]:
                LoadAppResources();
                return PanelStopCheck.RunFirst(int.Parse(number));
            case ["panel-stop", string scale]:
                LoadAppResources();
                return PanelStopCheck.Run(scale);
        }

        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: BladeControl.UI.Screenshots <output folder>");
            return 2;
        }

        string output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);

        LoadAppResources();
        AlwaysShowFocus();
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

        foreach (string problem in FocusCheck.Run())
        {
            failures++;
            Console.Error.WriteLine($"FAILED  focus: {problem}");
        }

        foreach (string problem in KeyboardCheck.Problems)
        {
            failures++;
            Console.Error.WriteLine($"FAILED  keys: {problem}");
        }

        foreach (string problem in PlaceCheck.Run())
        {
            failures++;
            Console.Error.WriteLine($"FAILED  place: {problem}");
        }

        foreach (string problem in ClockCheck.Run().Concat(ClockCheck.Problems))
        {
            failures++;
            Console.Error.WriteLine($"FAILED  clock: {problem}");
        }

        foreach (string problem in ContrastCheck.Problems)
        {
            failures++;
            Console.Error.WriteLine($"FAILED  contrast: {problem}");
        }

        foreach (string problem in LayoutCheck.Problems)
        {
            failures++;
            Console.Error.WriteLine($"FAILED  layout: {problem}");
        }

        Console.WriteLine($"{camera.Count} pictures in {output}");
        Console.WriteLine(FontCheck.WriteReport(output));
        Console.WriteLine(names.WriteReport());
        return failures == 0 && names.ProblemCount == 0 ? 0 : 1;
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

    /// <summary>
    /// WPF draws the focus mark only after a key was pressed on a real keyboard, which this program
    /// has none of, so it uses WPF's own switch for the Windows setting that shows it always.
    /// </summary>
    private static void AlwaysShowFocus()
    {
        PropertyInfo setting = typeof(KeyboardNavigation).GetProperty(
            "AlwaysShowFocusVisual",
            BindingFlags.NonPublic | BindingFlags.Static) ??
            throw new InvalidOperationException("WPF no longer has the switch for the focus mark.");
        setting.SetValue(null, true);
        UseTheKeyboard();
    }

    /// <summary>
    /// WPF brings a control into view when it gets the focus from the keyboard, and asks for that
    /// which device was used last. That is only set by a real one.
    /// </summary>
    private static void UseTheKeyboard() =>
        (typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice)) ??
            throw new InvalidOperationException("WPF no longer has the device that was used last."))
        .SetValue(InputManager.Current, Keyboard.PrimaryDevice);

    private static void Capture(Scenario scenario, Camera camera, NameCheck names)
    {
        ToolClock.Restart();
        var fake = new FakeRuntimeUiClient(() => ToolClock.Now) { IsOldService = scenario.IsOldService };
        scenario.Arrange?.Invoke(fake);
        fake.Doctor = fake.Doctor with { QualificationTimestamp = ToolClock.Now };
        bool isSilent = false;
        (double? Cpu, double? Gpu) temperatures = scenario.Temperatures;

        // It moves only for a sleep. Every other jump of the tool's clock is no pause of the app.
        TimeSpan steady = TimeSpan.Zero;
        var connection = new RuntimeConnection(
            fake,
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher),
            now: () => ToolClock.Now,
            steadyClock: scenario.Sleeps ? () => steady : null);
        connection.EventsReceived += (events, _) =>
            ClockCheck.InspectEvents(scenario.Name, events, fake);
        connection.SetWindowOnScreen(true);
        var settings = new UiSettings { MinimizeToTray = false };
        using var shell = new ShellViewModel(
            connection,
            settings,
            isDesignPreview: false,
            _ => { },

            // Not its own, or every picture would be another one with each commit.
            new AppVersion(RuntimeUiSampleData.Build),
            recordFolder: scenario.Folder,
            stressTest: scenario.Stress?.Invoke());
        using var compactModel = new CompactControlViewModel(shell);
        using var commands = new HeldCommands(fake, shell);
        shell.FansThermal.ShowsPoints = scenario.ShowsPoints;
        if (scenario.JustStarted)
        {
            connection.Start();
        }

        // Before the first poll: the history ignores a sample older than the last one it holds.
        if (fake.IsOnline)
        {
            SeedHistory(shell, scenario, fake, ToolClock.Now);
        }

        Poll();
        if (fake.IsOnline && !scenario.IsInFirstSeconds)
        {
            // The GPU limits are known only once two looks, ten seconds apart, agree.
            PollFor(TimeSpan.FromSeconds(11));
        }

        if (scenario.Change is { } change)
        {
            change(fake, shell);
            Pump.UntilIdle();
            ToolClock.Advance(scenario.Later);
            Poll();
        }

        if (scenario.Sleeps)
        {
            TimeSpan night = TimeSpan.FromHours(8);
            ToolClock.Advance(night);
            steady += night;
            fake.IsOnline = false;
            Poll();
        }

        scenario.Panel?.Invoke(fake, compactModel);
        temperatures = scenario.HeatsUpTo ?? temperatures;
        Pump.UntilIdle();
        PollFor(scenario.PanelLater);
        if (scenario.FallsSilent)
        {
            ToolClock.Advance(TimeSpan.FromSeconds(26));
            isSilent = true;
            fake.RejectReadsWith = "The service did not answer.";
            connection.SetWindowOnScreen(false);
            connection.SetWindowOnScreen(true);

            // The app does this as soon as an answer is too old. Nothing here watches the clock.
            shell.Performance.Refresh();
            shell.FansThermal.Refresh();
            shell.Settings.Refresh();
            compactModel.Refresh();
            Pump.UntilIdle();
        }

        var compact = new CompactControlWindow(compactModel);
        compact.Show();
        try
        {
            Pump.UntilIdle();
            if (scenario.PanelHeight is { } less)
            {
                // After the panel has placed itself, which gives it its whole height.
                compact.Height = less;
                Pump.UntilIdle();
            }

            Settle();
            camera.Save(compact, $"compact-{scenario.Name}");
            names.Inspect(compact, "Compact", scenario.Name);
            Settle();
            LayoutCheck.InspectSmallPanel(compact, scenario, compactModel);
            LayoutCheck.InspectLimits(compact, $"small panel, {scenario.Name}", scenario, connection);
            if (scenario.Name == "firmware")
            {
                // The full window has never been open here.
                LayoutCheck.InspectGraphMoves(compact, Settle);
            }

            LayoutCheck.InspectLocked(compact, $"small panel, {scenario.Name}", connection);
            LayoutCheck.InspectMarks(compact, $"small panel, {scenario.Name}", shell);
            LayoutCheck.InspectStop(compact, $"small panel, {scenario.Name}", connection);
            Settle();
            LayoutCheck.InspectFirstLine(compact, $"small panel, {scenario.Name}", shell);
            LayoutCheck.InspectEdges(compact, $"small panel, {scenario.Name}");
            LayoutCheck.InspectCpuTile(compact, $"small panel, {scenario.Name}", scenario);
            LayoutCheck.InspectAgreement(compact, $"small panel, {scenario.Name}", shell);
            ClockCheck.InspectStandsStill(scenario.Name, connection);
            ContrastCheck.Inspect(compact, "Compact");
            SaveFocused(compact, "Compact");
            foreach (double scale in scenario.AlsoScaled ? Scales : [])
            {
                Scaling.Set(compact, scale);
                Settle();
                camera.Save(compact, $"compact-{scenario.Name}-at-{scale * 100:0}");
                LayoutCheck.InspectSmallPanel(compact, scenario, compactModel);
                LayoutCheck.InspectGraph(compact, $"small panel at {scale * 100:0} %, {scenario.Name}", scenario);
                LayoutCheck.InspectWholeTexts(compact, $"small panel at {scale * 100:0} %, {scenario.Name}");
                LayoutCheck.InspectEdges(compact, $"small panel at {scale * 100:0} %, {scenario.Name}");
                Scaling.Set(compact, 1);
            }
        }
        finally
        {
            compact.CloseExplicitly();
        }

        if (scenario.PanelHeight is not null)
        {
            return;
        }

        var full = new MainWindow(shell, settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0
        };
        full.Show();
        try
        {
            RoomForWindows.Allow(full);
            RoomForWindows.Resize(full, FullWindowPlacement.FirstWidth, FullWindowPlacement.FirstHeight);
            shell.SetAdvancedVisibility(true);
            PageViewModel first = shell.HasWhatToDo ? shell.Monitoring : shell.FansThermal;
            foreach (string key in scenario.Pages.Count > 0 ? scenario.Pages : [first.Key])
            {
                SavePlace(shell.Pages.Single(page => page.Key == key), "full");
                names.Inspect(full, key, scenario.Name);
                InspectFull($"{key}, {scenario.Name}");
                LayoutCheck.InspectLocked(full, $"{key}, {scenario.Name}", connection);
                LayoutCheck.InspectMarks(full, $"{key}, {scenario.Name}", shell);
                LayoutCheck.InspectStop(full, $"{key}, {scenario.Name}", connection);
                Settle();
                LayoutCheck.InspectFirstLine(full, $"{key}, {scenario.Name}", shell);
                LayoutCheck.InspectAgreement(full, $"{key}, {scenario.Name}", shell);
                if (key == "Diagnostics" && scenario.OpensAnEvent)
                {
                    SaveOpenedEvent("full");
                }

                if (key == "Fans")
                {
                    LayoutCheck.InspectRestartAdvice(full, $"{key}, {scenario.Name}", connection);
                }

                ContrastCheck.Inspect(full, key);
                SaveFocused(full, key);
                if (full.Descendants().OfType<DataGrid>().FirstOrDefault(grid => grid.IsVisible) is
                    { Items.Count: > 0 } grid)
                {
                    // The box for typing a value exists only while a cell is being edited.
                    grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[0]);
                    grid.BeginEdit();
                    Pump.UntilIdle();
                    names.Inspect(full, key, $"{scenario.Name}-editing");
                    grid.CancelEdit(DataGridEditingUnit.Row);
                }
            }

            if (scenario.ShowsAbout)
            {
                shell.Diagnostics.CopyDiagnosticsCommand.Execute(shell.Settings);
                SavePlace(shell.Settings, "copied");
                LayoutCheck.InspectWholeTexts(full, $"Settings after a copy, {scenario.Name}");
            }

            SaveScaled("full");
            if (scenario.AlsoBetween)
            {
                // Here the charts and the rows of Diagnostics get their second column.
                foreach (double width in new[] { 1140.0, 1160, 1170, 1180, 1190, BetweenWidth })
                {
                    RoomForWindows.Resize(full, width, BetweenHeight);
                    foreach (PageViewModel page in shell.Pages)
                    {
                        shell.Show(page);
                        Settle();
                        LayoutCheck.InspectWholeTexts(full, $"{page.Key}, {width} wide, {scenario.Name}");
                    }
                }

                foreach (PageViewModel page in shell.Pages)
                {
                    SavePlace(page, "between");
                    string place = $"{page.Key} in a window of {BetweenWidth}, {scenario.Name}";
                    Settle();
                    InspectFull(place);
                    LayoutCheck.InspectFirstLine(full, place, shell);
                    LayoutCheck.InspectStop(full, place, connection);
                }
            }

            RoomForWindows.Resize(
                full,
                FullWindowPlacement.SmallestWidth,
                FullWindowPlacement.SmallestHeight);
            PageViewModel[] small = scenario.AlsoSmallest ? [.. shell.Pages]
                : scenario.ShowsAbout ? [first, shell.Settings]
                : [first];
            foreach (PageViewModel page in small)
            {
                SavePlace(page, "smallest");
                string place = $"{page.Key} in the smallest window, {scenario.Name}";
                Settle();
                InspectFull(place);
                LayoutCheck.InspectLocked(full, place, connection);
                LayoutCheck.InspectFirstLine(full, place, shell);
                LayoutCheck.InspectStop(full, place, connection);
                LayoutCheck.InspectAgreement(full, place, shell);
                if (page == shell.Diagnostics && scenario.OpensAnEvent)
                {
                    SaveOpenedEvent("smallest");
                }

                if (page == shell.Diagnostics)
                {
                    LayoutCheck.InspectScrolledRows(full, place);
                }
            }

            SaveScaled("smallest");
            if (scenario.AlsoKeyboard)
            {
                KeyboardCheck.Walk(full, $"full window, {scenario.Name}", fake);
            }

            void SaveScaled(string size)
            {
                foreach (double scale in scenario.AlsoScaled ? Scales : [])
                {
                    Scaling.Set(full, scale);
                    foreach (PageViewModel page in shell.Pages)
                    {
                        string place = $"{page.Key} at {scale * 100:0} %, {size}, {scenario.Name}";
                        shell.Show(page);
                        Settle();
                        InspectFull(place);
                        LayoutCheck.InspectFirstLine(full, place, shell);
                        LayoutCheck.InspectStop(full, place, connection);
                    }

                    SavePlace(first, $"{size}-at-{scale * 100:0}");
                    if (scenario.ShowsAbout)
                    {
                        SavePlace(shell.Settings, $"{size}-at-{scale * 100:0}");
                    }

                    if (scenario.OpensAnEvent)
                    {
                        SavePlace(shell.Diagnostics, $"{size}-at-{scale * 100:0}");
                        SaveOpenedEvent($"{size}-at-{scale * 100:0}");
                    }

                    Scaling.Set(full, 1);
                }
            }
        }
        finally
        {
            full.CloseExplicitly();
        }

        if (scenario.AlsoKeyboard)
        {
            // Last, because the arrows move the sliders.
            var again = new CompactControlWindow(compactModel);
            again.Show();
            try
            {
                Pump.UntilIdle();
                KeyboardCheck.Walk(again, $"small panel, {scenario.Name}", fake);
            }
            finally
            {
                again.CloseExplicitly();
            }
        }

        void SavePlace(PageViewModel page, string size)
        {
            shell.Show(page);
            Poll();
            Pump.UntilIdle();
            FrameworkElement view = full.Descendants().OfType<UserControl>()
                .Single(item => ReferenceEquals(item.DataContext, page) && item is
                    FansThermalView or MonitoringView or StressTestView or DiagnosticsView or
                    SettingsView);
            ScrollViewer sheet = full.Descendants().OfType<SheetView>().Single()
                .Descendants().OfType<ScrollViewer>().First();
            string name = $"{size}-{scenario.Name}-{page.Key.ToLowerInvariant()}";
            LayoutCheck.InspectPlace(sheet, view, name);
            camera.SavePlace(full, sheet, view, name);
            shell.Show(page);
            Pump.UntilIdle();
        }

        // A row of the event list with everything the service said of it.
        void SaveOpenedEvent(string size)
        {
            string name = $"{size}-{scenario.Name}-diagnostics-event-open";
            shell.Show(shell.Diagnostics);
            Pump.UntilIdle();
            RuntimeEventViewModel item = shell.Diagnostics.FilteredEvents
                .First(row => row.Kind == "ThermalDecision");
            ListBox list = full.Descendants().OfType<ListBox>()
                .Single(box => box.IsVisible && box.Items.Contains(item));
            item.IsExpanded = true;
            list.ScrollIntoView(item);
            Pump.UntilIdle();
            list.BringIntoView();
            Pump.UntilIdle();
            LayoutCheck.InspectOpenedEvent(full, name, item);
            camera.SaveAsIs(full, name);
            item.IsExpanded = false;
            Pump.UntilIdle();
            shell.Show(shell.Diagnostics);
            Pump.UntilIdle();
        }

        void InspectFull(string place)
        {
            PanelView panel = full.Descendants().OfType<PanelView>().Single();
            LayoutCheck.InspectPanel(
                full,
                panel,
                place,
                scenario,
                (CompactControlViewModel)panel.DataContext);
            LayoutCheck.InspectLimits(panel, place, scenario, connection, isSmallPanel: false);
            LayoutCheck.InspectOnce(full, place);
            LayoutCheck.InspectWholeTexts(full, place);
            LayoutCheck.InspectEdges(full, place);
        }

        void SaveFocused(Window window, string place)
        {
            foreach ((_, string control) in scenario.Focused.Where(item => item.Page == place))
            {
                Focus(window, control);
                string words = string.Concat(control.ToLowerInvariant()
                    .Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '-'));
                camera.SaveAsIs(window, $"focus-{place.ToLowerInvariant()}-{words}");
            }

            // Keeps the mark out of the ordinary pictures that follow. Focusing the window is not
            // enough: it gives the focus back to the control that had it last.
            Keyboard.ClearFocus();
        }

        // The next reading, half a second later.
        void Settle()
        {
            ToolClock.Advance(TimeSpan.FromSeconds(0.5));
            Poll();
            Pump.UntilIdle();
        }

        void PollFor(TimeSpan time)
        {
            for (DateTimeOffset end = ToolClock.Now + time; ToolClock.Now < end;)
            {
                ToolClock.Advance(TimeSpan.FromSeconds(0.5));
                Poll();
            }
        }

        void Poll()
        {
            if (isSilent)
            {
                return;
            }

            fake.TelemetrySample = RuntimeUiSampleData.Telemetry(
                cpuTemperature: temperatures.Cpu ?? 0,
                gpuTemperature: temperatures.Gpu ?? 0,
                timestamp: ToolClock.Now + AgeOf(scenario));
            if (temperatures.Cpu is null)
            {
                fake.TelemetrySample = fake.TelemetrySample with
                {
                    CpuPackageTemperatureCelsius = RuntimeUiSampleData.Metric(null)
                };
            }

            if (temperatures.Gpu is null)
            {
                fake.TelemetrySample = fake.TelemetrySample with
                {
                    GpuTemperatureCelsius = RuntimeUiSampleData.Metric(null)
                };
            }

            if (scenario.KeepsGivingBack)
            {
                RuntimeStatusDto status = fake.Status;
                fake.Status = status with
                {
                    DynamicEnding = status.DynamicEnding is { } dynamicEnding
                        ? dynamicEnding with { EndedAt = ToolClock.Now }
                        : null,
                    FixedProtection = status.FixedProtection is { EndedAt: not null } fixedEnding
                        ? fixedEnding with { EndedAt = ToolClock.Now }
                        : status.FixedProtection
                };
            }

            fake.Status = fake.Status with
            {
                LatestAuthoritativeTelemetry = fake.TelemetrySample,
                TelemetryHealth = scenario.HasOldReadings
                    ? RuntimeUiSampleData.StaleTelemetry
                    : fake.Status.TelemetryHealth,
                PerformanceChange = !scenario.IsOldService &&
                    (fake.Status.State == "Running" ||
                        fake.Complete(fake.Status).FixedProtection?.IsWatching == true)
                    ? scenario.Verdict ?? ChangeAt(scenario.HasOldReadings ? (null, null) : temperatures)
                    : null
            };
            if (fake.Status.State == "Running" && fake.IsOnline)
            {
                fake.AppendDecision(
                    scenario.Decision with { Timestamp = ToolClock.Now + AgeOf(scenario) },
                    fake.TelemetrySample);
            }

            Pump.Wait(connection.PollOnceAsync(CancellationToken.None));
            ClockCheck.InspectTimes(scenario.Name, fake);
        }
    }

    /// <summary>
    /// What the service says of a change of the mode at these temperatures (PerformanceChangeJudge).
    /// </summary>
    private static PerformanceChangeVerdict ChangeAt((double? Cpu, double? Gpu) temperatures)
    {
        if (temperatures is not ({ } cpu, { } gpu))
        {
            return RuntimeUiSampleData.ChangeCannotTell;
        }

        WarmChip[] warm =
        [
            .. new[] { new WarmChip("CPU", cpu, 90), new WarmChip("GPU", gpu, 75) }
                .Where(chip => chip.TemperatureCelsius >= chip.WorksBelowCelsius)
        ];
        return warm.Length == 0
            ? RuntimeUiSampleData.ChangeAllowed
            : RuntimeUiSampleData.ChangeTooWarm(warm);
    }

    /// <summary>Puts the keyboard focus on the control a screen reader calls this.</summary>
    internal static void Focus(Window window, string control)
    {
        window.Activate();
        Control target = window.Descendants().OfType<Control>().First(item =>
            item is { IsVisible: true, IsEnabled: true, Focusable: true, IsTabStop: true } &&
            UIElementAutomationPeer.CreatePeerForElement(item)?.GetName() == control);
        if (Keyboard.Focus(target) != target)
        {
            throw new InvalidOperationException($"\"{control}\" did not take the keyboard focus.");
        }

        Pump.UntilIdle();
    }

    /// <summary>Lets a command that a scenario held go, before the shell it reports to is gone.</summary>
    private sealed class HeldCommands(FakeRuntimeUiClient fake, ShellViewModel shell) : IDisposable
    {
        public void Dispose()
        {
            if (fake.CommandGate is { } gate)
            {
                gate.TrySetResult();
                while (shell.FansThermal.ApplyFirmwareAutoCommand.IsRunning ||
                    shell.FansThermal.StopDynamicCommand.IsRunning)
                {
                    Pump.UntilIdle();
                }
            }

            // It waits for the end of a stress test, which comes with the beats.
            while (shell.StressTest is { } test && shell.Performance.ApplyCommand.IsRunning)
            {
                test.Beat();
                Pump.UntilIdle();
            }
        }
    }

    /// <summary>How far the readings lie behind the clock.</summary>
    private static TimeSpan AgeOf(Scenario scenario) =>
        TimeSpan.FromSeconds(scenario.HasOldReadings ? -10 : 0);

    /// <summary>Two minutes that end at the temperatures of this state.</summary>
    private static void SeedHistory(
        ShellViewModel shell,
        Scenario scenario,
        FakeRuntimeUiClient fake,
        DateTimeOffset now)
    {
        const int Samples = 238;
        DateTimeOffset end = now + AgeOf(scenario);
        double cpu = (scenario.Temperatures.Cpu ?? 61.5) - 8.5;
        double gpu = (scenario.Temperatures.Gpu ?? 52) - 5;
        for (int age = Samples; age >= 1; age--)
        {
            double progress = (Samples - age) / (double)Samples;
            shell.Monitoring.Append(fake.AsItCanRead(RuntimeUiSampleData.Telemetry(
                cpuTemperature: cpu + (8.5 * progress) + (2.2 * Math.Sin(age / 9d)),
                gpuTemperature: gpu + (5 * progress) + (1.1 * Math.Sin(age / 14d)),
                cpuPower: 34 + (8 * Math.Sin(age / 17d)),
                cpuLoad: 14 + (6 * Math.Sin(age / 7d)),
                gpuPower: 21 + (4 * Math.Sin(age / 23d)),
                gpuUtilization: 6 + (4 * Math.Sin(age / 11d)),
                timestamp: end.AddMilliseconds(-500 * age))));
        }
    }
}
