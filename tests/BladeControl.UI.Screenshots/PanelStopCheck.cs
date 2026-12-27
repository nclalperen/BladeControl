using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;
using BladeControl.UI.Views;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// A try only: clicks with the real mouse on the real windows while Dynamic runs, and counts which
/// clicks arrive. The clicks come from another thread, so the window's own thread runs as in the app.
/// </summary>
internal static class PanelStopCheck
{
    private const int Repeats = 20;
    private const string OtherTitle = "Another program";

    private static readonly Random Chance = new(20261227);
    private static readonly Dispatcher UiThread = Dispatcher.CurrentDispatcher;

    private static readonly Case[] Cases =
    [
        new("front, down+up at once", Gap: 0),
        new("front, 80 ms", Gap: 80),
        new("front, 700 ms (readings change while down)", Gap: 700),
        new("other program in front, at once", Gap: 0, IsOtherInFront: true),
        new("other program in front, 80 ms", Gap: 80, IsOtherInFront: true),
        new("jump there and click at once", Gap: 0, Settle: 0),
        new("move, down, up in one SendInput", Gap: 0, Settle: 0, IsOneCall: true),
        new("other in front, one SendInput", Gap: 0, Settle: 0, IsOneCall: true, IsOtherInFront: true),
        new("front, at once, pointer leaves at once", Gap: 0, Leaves: true),
        new("front, 80 ms, pointer leaves at once", Gap: 80, Leaves: true)
    ];

    private enum Kind
    {
        Stop,
        Button
    }

    /// <summary>One panel in a program that has just begun, clicked once.</summary>
    public static int RunFirst(int number)
    {
        Pump.Wait(Task.Run(() =>
        {
            var tally = new Tally($"first click of a new program, run {number}");
            Session session = Ui(() => new Session(isFull: false));
            int wait = 4000 + (number * 260);
            Thread.Sleep(wait);
            ClickOnce(session, "Stop", Kind.Stop, new Case($"after {wait} ms", number % 2 * 80), tally, 0);
            Console.WriteLine($"FIRST {number} after {wait} ms: {tally.Commands} of {tally.Clicks}");
            Close(session);
        }));
        return 0;
    }

    /// <summary>The other program.</summary>
    public static int RunOther()
    {
        var window = new Window
        {
            Title = OtherTitle,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 40,
            Top = 40,
            Width = 300,
            Height = 200
        };
        window.Show();
        Dispatcher.Run();
        return 0;
    }

    public static int Run(string scale)
    {
        Console.WriteLine($"screen: {RealMouse.DescribeScreen()}; in front: " +
            RealMouse.Describe(RealMouse.InFront()));
        using Process other = Process.Start(
            Environment.ProcessPath ?? throw new InvalidOperationException("No path."),
            "panel-stop-other");
        try
        {
            nint otherWindow = 0;
            for (int tries = 0; otherWindow == 0 && tries < 100; tries++)
            {
                Thread.Sleep(100);
                other.Refresh();
                otherWindow = other.MainWindowHandle;
            }

            Console.WriteLine($"other program: {RealMouse.Describe(otherWindow)}");
            Pump.Wait(Task.Run(() => Work(scale, otherWindow)));
        }
        finally
        {
            other.Kill();
        }

        return 0;
    }

    private static void Work(string scale, nint other)
    {
        var tallies = new List<Tally>();

        // Right after opening, a new panel each time.
        var early = new Tally($"{scale} | small panel | Stop | 4 to 9 s after opening, new panel each time");
        tallies.Add(early);
        for (int i = 0; i < Repeats; i++)
        {
            Session fresh = Ui(() => new Session(isFull: false));
            Thread.Sleep(4000 + (i * 260));
            ClickOnce(fresh, "Stop", Kind.Stop, new Case("early", i % 2 * 80), early, other);
            Close(fresh);
        }

        foreach (bool isFull in new[] { false, true })
        {
            string window = isFull ? "full window" : "small panel";
            Session session = Ui(() => new Session(isFull));
            Thread.Sleep(4000);
            foreach (Case way in isFull ? Cases.Where((_, index) => index is 0 or 1 or 2 or 3 or 6) : Cases)
            {
                Many(session, window, "Stop", Kind.Stop, way);
            }

            if (!isFull)
            {
                foreach (string target in new[] { "Full window", "Settings" })
                {
                    foreach (Case way in Cases.Where((_, index) => index is 1 or 4))
                    {
                        Many(session, window, target, Kind.Button, way);
                    }
                }

                foreach (string target in
                    new[] { "Balanced", "Silent", "Custom", "Firmware", "Fixed", "Dynamic" })
                {
                    Many(session, window, target, Kind.Button, Cases[1]);
                }

                // The panel has been open for some minutes now.
                Many(session, window, "Stop", Kind.Stop, Cases[1] with { Name = "last of all, 80 ms" });
            }

            Close(session);
        }

        Console.WriteLine();
        Console.WriteLine("RESULT | scale | window | target | case | commands or click events of clicks | " +
            "WM_LBUTTONDOWN | WM_LBUTTONUP | HitTest in the button | WindowFromPoint is the window | IsMouseOver | " +
            "window active before");
        foreach (Tally tally in tallies)
        {
            Console.WriteLine($"RESULT | {tally}");
        }

        void Many(Session session, string window, string target, Kind kind, Case way)
        {
            var tally = new Tally($"{scale} | {window} | {target} | {way.Name}");
            tallies.Add(tally);
            for (int i = 0; i < Repeats; i++)
            {
                ClickOnce(session, target, kind, way, tally, other);
            }

            Console.WriteLine($"so far | {tally}");
        }
    }

    private static void ClickOnce(
        Session session,
        string target,
        Kind kind,
        Case way,
        Tally tally,
        nint other)
    {
        string ready = session.WaitUntilRunning();
        _ = RealMouse.Put(400, 300);
        if (way.IsOtherInFront)
        {
            for (int tries = 0; tries < 10 && RealMouse.InFront() != other; tries++)
            {
                RealMouse.BringToFront(other);
                Thread.Sleep(50);
            }
        }
        else
        {
            for (int tries = 0; tries < 10 && RealMouse.InFront() != session.Handle; tries++)
            {
                RealMouse.BringToFront(session.Handle);
                Thread.Sleep(50);
            }
        }

        // Anywhere between two readings.
        Thread.Sleep(Chance.Next(0, 500));
        Aim? found = Ui(() => session.AimAt(target));
        if (found is not { } aim)
        {
            Console.WriteLine($"  {tally.Name}: no button \"{target}\" to be seen ({ready})");
            tally.Clicks++;
            return;
        }

        if (way.Settle > 0)
        {
            _ = RealMouse.Put(aim.X, aim.Y);
            Thread.Sleep(way.Settle);
        }

        nint at = RealMouse.WindowAt(aim.X, aim.Y);
        bool isActive = RealMouse.InFront() == session.Handle;
        bool isOver = Ui(() => aim.Button.IsMouseOver);
        tally.Hits += aim.IsHit ? 1 : 0;
        tally.OwnWindow += at == session.Handle ? 1 : 0;
        tally.Over += isOver ? 1 : 0;
        tally.Active += isActive ? 1 : 0;
        int commands = session.StopsAsked;
        session.Begin(aim.Button);

        // Without a stop at the button first, everything above was measured while the pointer was elsewhere.
        bool sent;
        if (way.IsOneCall)
        {
            sent = RealMouse.MoveAndClick(aim.X, aim.Y);
        }
        else
        {
            if (way.Settle == 0)
            {
                _ = RealMouse.Put(aim.X, aim.Y);
            }

            sent = RealMouse.Click(way.Gap);
        }

        if (way.Leaves)
        {
            _ = RealMouse.Put(400, 300);
        }

        bool Arrived() => kind == Kind.Stop ? session.StopsAsked > commands : session.Clicks > 0;
        for (int waited = 0; waited < 1000 && !Arrived(); waited += 20)
        {
            Thread.Sleep(20);
        }

        Thread.Sleep(60);
        (int downs, int ups, string trace) = session.End();
        tally.Clicks++;
        tally.Commands += Arrived() ? 1 : 0;
        tally.Downs += downs;
        tally.Ups += ups;
        if (tally.Clicks == 1 || !Arrived())
        {
            Console.WriteLine(
                $"  {(Arrived() ? "arrived" : "LOST   ")} {tally.Name}, click {tally.Clicks}: middle {aim.X},{aim.Y}; " +
                $"hit {aim.Hit}; window there {RealMouse.Describe(at)}; panel {session.Handle:X}; over {isOver}; " +
                $"active {isActive}; sent {sent}; pointer now {RealMouse.Where()}; {ready}");
            Console.WriteLine($"          {trace}");
        }
    }

    private static void Close(Session session) => Ui(() =>
    {
        session.Close();
        return true;
    });

    private static T Ui<T>(Func<T> work) => UiThread.Invoke(work);

    private sealed record Case(
        string Name,
        int Gap,
        int Settle = 150,
        bool IsOtherInFront = false,
        bool IsOneCall = false,
        bool Leaves = false);

    private sealed record Aim(ButtonBase Button, int X, int Y, bool IsHit, string Hit);

    private sealed class Tally(string name)
    {
        public string Name { get; } = name;

        public int Clicks { get; set; }

        public int Commands { get; set; }

        public int Downs { get; set; }

        public int Ups { get; set; }

        public int Hits { get; set; }

        public int OwnWindow { get; set; }

        public int Over { get; set; }

        public int Active { get; set; }

        public override string ToString() =>
            $"{Name} | {Commands} of {Clicks} | {Downs} | {Ups} | {Hits} | {OwnWindow} | {Over} | {Active}";
    }

    /// <summary>One run of the app, put together as App.Open does it, on the sample service.</summary>
    private sealed class Session
    {
        private readonly FakeRuntimeUiClient _fake = new();
        private readonly PerformanceStateDtoKeeper _performance;
        private readonly RuntimeConnection _connection;
        private readonly ShellViewModel _shell;
        private readonly CompactControlViewModel _model;
        private readonly CompactControlWindow _panel;
        private readonly MainWindow? _full;
        private readonly Window _window;
        private readonly StressTimer _stressTimer;
        private readonly Timer _readings;
        private readonly List<string> _trace = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _sync = new();
        private ButtonBase? _target;
        private bool _isTracing;
        private int _clicks;
        private int _downs;
        private int _ups;
        private int _reading;

        public Session(bool isFull)
        {
            _performance = new PerformanceStateDtoKeeper(_fake);
            SetRunning();
            _connection = new RuntimeConnection(
                _fake,
                new WpfUiDispatcher(UiThread),
                sinceWindowsStarted: () => TimeSpan.FromMilliseconds(Environment.TickCount64));
            StressTest stress = StressTestFactory.Create(isDesignPreview: true, UiThread);
            _stressTimer = new StressTimer(stress, UiThread);
            var settings = new UiSettings { MinimizeToTray = false };
            _shell = new ShellViewModel(
                _connection,
                settings,
                isDesignPreview: false,
                _ => { },
                stressTest: stress);
            _model = new CompactControlViewModel(_shell);
            _panel = new CompactControlWindow(_model);
            _panel.FullWindowRequested += page => Note($"asked for the full window, page {page?.Key ?? "none"}");
            var onScreen = new WindowsOnScreen(_connection.SetWindowOnScreen);
            onScreen.Watch(_panel);
            _window = _panel;
            if (isFull)
            {
                _full = new MainWindow(_shell, settings);
                onScreen.Watch(_full);
                _shell.SetAdvancedVisibility(true);
                _window = _full;
                _full.ShowAndActivate();
            }
            else
            {
                _panel.ShowAndActivate();
            }

            _shell.Start();
            Handle = new WindowInteropHelper(_window).Handle;
            Watch();
            _connection.Updated += () => Note("reading shown");
            _readings = new Timer(_ => Read(), null, 500, 500);
        }

        public nint Handle { get; }

        public int StopsAsked => _fake.StopThermalRequestCount;

        public int Clicks => Volatile.Read(ref _clicks);

        public string WaitUntilRunning()
        {
            bool Is() => Ui(() => _connection.RuntimeStateName == "Running" &&
                !_shell.FansThermal.StopDynamicCommand.IsRunning &&
                Find("Stop") is { IsEnabled: true });
            if (!Is())
            {
                _performance.PutBack();
                SetRunning();
            }

            for (int tries = 0; tries < 200 && !Is(); tries++)
            {
                Thread.Sleep(50);
            }

            // One more reading, so that nothing of the last click is on its way.
            Thread.Sleep(300);
            return Ui(() => $"\"{_shell.FirstLine.Title}\", state {_connection.RuntimeStateName}, " +
                $"Stop {(Find("Stop") is { } stop ? $"enabled {stop.IsEnabled}" : "missing")}, " +
                $"can stop {_connection.CanStopThermalControl}");
        }

        public Aim? AimAt(string name)
        {
            if (Find(name) is not { } button)
            {
                return null;
            }

            if (name != "Stop")
            {
                button.BringIntoView();
                _window.UpdateLayout();
            }

            Point middle = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            int x = (int)Math.Round(middle.X);
            int y = (int)Math.Round(middle.Y);
            Point inside = _window.PointFromScreen(new Point(x, y));
            DependencyObject? hit = VisualTreeHelper.HitTest(_window, inside)?.VisualHit;
            IInputElement? input = _window.InputHitTest(inside);
            double scale = VisualTreeHelper.GetDpi(_window).DpiScaleX;
            return new Aim(
                button,
                x,
                y,
                IsIn(hit, button) && IsIn(input as DependencyObject, button),
                $"HitTest {Say(hit)}, InputHitTest {Say(input as DependencyObject)}, scale {scale:0.##}, " +
                $"window {Screens.PlaceOf(Handle)}, button {button.ActualWidth:0.#} x {button.ActualHeight:0.#}");
        }

        public void Begin(ButtonBase target)
        {
            lock (_sync)
            {
                _trace.Clear();
                _clicks = _downs = _ups = 0;
                _target = target;
                _isTracing = true;
                _clock.Restart();
            }
        }

        public (int Downs, int Ups, string Trace) End()
        {
            lock (_sync)
            {
                _isTracing = false;
                return (_downs, _ups, string.Join("; ", _trace));
            }
        }

        public void Close()
        {
            _readings.Dispose();
            _stressTimer.Dispose();
            Pump.Wait(_shell.DisposeAsync().AsTask());
            _model.Dispose();
            _panel.CloseExplicitly();
            _full?.CloseExplicitly();
        }

        private static bool IsIn(DependencyObject? hit, ButtonBase button) =>
            hit is Visual visual && (visual == button || button.IsAncestorOf(visual));

        private static string Say(DependencyObject? hit) => hit switch
        {
            null => "nothing",
            TextBlock text => $"TextBlock \"{text.Text}\"",
            FrameworkElement element => $"{element.GetType().Name} {element.Name}",
            _ => hit.GetType().Name
        };

        private ButtonBase? Find(string name)
        {
            DependencyObject root = name == "Stop"
                ? _window.Descendants().OfType<FirstLineView>().First(line => line.IsVisible)
                : _window;
            return root.Descendants().OfType<ButtonBase>().FirstOrDefault(button =>
                button.IsVisible && button.Content as string == name);
        }

        private void Watch()
        {
            HwndSource.FromHwnd(Handle).AddHook(OnMessage);
            _window.PreviewMouseLeftButtonDown += (_, args) =>
                Note($"down on {Say(args.OriginalSource as DependencyObject)}");
            _window.PreviewMouseLeftButtonUp += (_, args) =>
                Note($"up on {Say(args.OriginalSource as DependencyObject)}, capture {Say(Mouse.Captured as DependencyObject)}");
            _window.AddHandler(
                Mouse.GotMouseCaptureEvent,
                new MouseEventHandler((_, args) => Note($"capture by {Say(args.OriginalSource as DependencyObject)}")),
                handledEventsToo: true);
            _window.AddHandler(
                Mouse.LostMouseCaptureEvent,
                new MouseEventHandler((_, args) => Note(
                    $"capture lost by {Say(args.OriginalSource as DependencyObject)}, pressed {_target?.IsPressed}")),
                handledEventsToo: true);
            _window.AddHandler(
                ButtonBase.ClickEvent,
                new RoutedEventHandler((_, args) =>
                {
                    Note($"Click of {Say(args.OriginalSource as DependencyObject)}");
                    if (_isTracing && args.OriginalSource == _target)
                    {
                        Interlocked.Increment(ref _clicks);
                    }
                }),
                handledEventsToo: true);
            _window.Activated += (_, _) => Note("activated");
            _window.Deactivated += (_, _) => Note("deactivated");
            if (Find("Stop") is { } stop)
            {
                stop.IsEnabledChanged += (_, _) => Note($"Stop enabled {stop.IsEnabled}");
                stop.IsVisibleChanged += (_, _) => Note($"Stop visible {stop.IsVisible}");
            }
        }

        private nint OnMessage(nint window, int message, nint wide, nint info, ref bool handled)
        {
            string? name = message switch
            {
                0x0021 => "WM_MOUSEACTIVATE",
                0x0201 => "WM_LBUTTONDOWN",
                0x0202 => "WM_LBUTTONUP",
                0x0203 => "WM_LBUTTONDBLCLK",
                0x0215 => "WM_CAPTURECHANGED",
                _ => null
            };
            if (name is not null)
            {
                Note(name);
                lock (_sync)
                {
                    _downs += _isTracing && message is 0x0201 or 0x0203 ? 1 : 0;
                    _ups += _isTracing && message == 0x0202 ? 1 : 0;
                }
            }

            return 0;
        }

        private void Note(string what)
        {
            lock (_sync)
            {
                if (_isTracing)
                {
                    _trace.Add($"{_clock.ElapsedMilliseconds} ms {what}");
                }
            }
        }

        /// <summary>As Scenario.SetDynamic: the state the laptop was in.</summary>
        private void SetRunning() => _fake.Status = _fake.Status with
        {
            State = "Running",
            SessionId = Guid.NewGuid(),
            StartTimestamp = _fake.Now.AddMinutes(-3),
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(isAuto: false),
            LastRazerWatchdogObservedAt = _fake.Now,
            CurrentProfile = "Thermal/default",
            CurrentEffectiveFanTargetRpm = 3400,
            GpuLimits = RuntimeUiSampleData.GpuLimits,
            PerformanceChange = RuntimeUiSampleData.ChangeAllowed,
            FixedProtection = null,
            DynamicEnding = null,
            StopWouldHandOver = true
        };

        /// <summary>A new reading, with another temperature and another speed each time.</summary>
        private void Read()
        {
            int number = Interlocked.Increment(ref _reading);
            _fake.TelemetrySample = RuntimeUiSampleData.Telemetry(
                cpuTemperature: 61 + (4 * Math.Sin(number / 3d)),
                gpuTemperature: 52 + (2 * Math.Sin(number / 5d)),
                cpuPower: 34 + (8 * Math.Sin(number / 4d)));
            if (_fake.Status.State == "Running")
            {
                _fake.Status = _fake.Status with
                {
                    LatestAuthoritativeTelemetry = _fake.TelemetrySample,
                    CurrentEffectiveFanTargetRpm = 3300 + (100 * (number % 4)),
                    LastRazerWatchdogObservedAt = _fake.Now
                };
            }
        }
    }

    /// <summary>Balanced again after a click on another mode.</summary>
    private sealed class PerformanceStateDtoKeeper(FakeRuntimeUiClient fake)
    {
        private readonly BladeControl.Runtime.PerformanceStateDto _before = fake.PerformanceState;

        public void PutBack() => fake.PerformanceState = _before;
    }
}
