using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BladeControl.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>Starts the real program several times, beside a service that never answers.</summary>
[TestClass]
[DoNotParallelize]
public sealed class OneAppProcessTests
{
    private const uint WmClose = 0x0010;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const nint Topmost = -1;
    private const nint NotTopmost = -2;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly List<Process> _started = [];

    [TestCleanup]
    public void EndWhatThisTestStarted()
    {
        foreach (Process process in _started)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }

            process.Dispose();
        }
    }

    [TestMethod]
    public void OpeningBladeControlAgainBringsTheOpenOneToTheFront()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Starts the real program, and does so only on GitHub.");
        }

        using var settings = new KnownSettings();
        using var service = new SilentService();
        using var cover = new Cover();

        Process first = StartTheApp();
        nint panel = WaitForWindow(first);
        WaitUntil(() => service.WasAskedBy(first), "The first app did not ask the service.");

        Assert.IsTrue(PostMessage(panel, WmClose, 0, 0));
        WaitUntil(() => !IsWindowVisible(panel), "The panel did not close.");
        Assert.IsFalse(first.HasExited, "Closing the panel only hides it.");
        cover.LayOver(PlaceOf(panel));
        AssertEndsAndShows(StartTheApp(), panel, cover, "with the panel hidden");

        // Not where a new start would put it.
        RectNative place = PlaceOf(panel);
        Assert.IsTrue(SetWindowPos(
            panel, 0, place.Left - 60, place.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate));
        WaitUntil(() => PlaceOf(panel).Left == place.Left - 60, "The panel did not move.");
        RectNative moved = PlaceOf(panel);
        cover.LayOver(moved);
        WaitUntil(() => IsAbove(cover.Handle, panel), "The test's window does not cover the panel.");
        AssertEndsAndShows(StartTheApp(), panel, cover, "with the panel open");
        Assert.AreEqual(moved, PlaceOf(panel), "The panel was moved.");

        Process preview = StartTheApp("--design");
        _ = WaitForWindow(preview);
        Assert.IsFalse(preview.WaitForExit(4000), "The preview has to stay open.");
        Assert.IsFalse(first.HasExited, "The first app has to stay open.");

        foreach (Process other in _started.Where(process => process != first))
        {
            Assert.IsFalse(service.WasAskedBy(other), "Only the first app may ask the service.");
        }

        settings.AssertUnchanged();
    }

    private static void AssertEndsAndShows(Process again, nint panel, Cover cover, string when)
    {
        Assert.IsTrue(again.WaitForExit(Patience), $"One more app is open, {when}.");
        Assert.AreEqual(0, again.ExitCode, when);
        nint keyboard = GetForegroundWindow();
        WaitUntil(
            () => IsWindowVisible(panel) && IsAbove(panel, cover.Handle),
            $"The panel is not in front, {when}. The keyboard is with " +
            (keyboard == panel ? "the panel." : keyboard == cover.Handle ? "the test's window." : "another window."));
    }

    private Process StartTheApp(params string[] arguments)
    {
        // This file runs from tests/<project>/bin/<configuration>/<framework>.
        string output = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string framework = Path.GetFileName(output);
        string configuration = Path.GetFileName(Path.GetDirectoryName(output)!);
        string program = Path.GetFullPath(Path.Combine(
            output, "..", "..", "..", "..", "..",
            "src", "BladeControl.UI", "bin", configuration, framework, "BladeControl.UI.exe"));
        Assert.IsTrue(File.Exists(program), program);
        Process process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false })!;
        _started.Add(process);
        return process;
    }

    private static nint WaitForWindow(Process process)
    {
        nint found = 0;
        WaitUntil(
            () =>
            {
                Assert.IsFalse(process.HasExited, "The app ended.");
                found = VisibleWindows().FirstOrDefault(window =>
                    ProcessOf(window) == process.Id && TitleOf(window) == "BladeControl");
                return found != 0;
            },
            "The app shows no window.");
        return found;
    }

    private static void WaitUntil(Func<bool> done, string otherwise)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.IsTrue(clock.Elapsed < Patience, otherwise);
            Thread.Sleep(50);
        }
    }

    /// <summary>From the front to the back.</summary>
    private static List<nint> VisibleWindows()
    {
        var windows = new List<nint>();
        _ = EnumWindows(
            (window, _) =>
            {
                if (IsWindowVisible(window))
                {
                    windows.Add(window);
                }

                return true;
            },
            0);
        return windows;
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        List<nint> windows = VisibleWindows();
        int first = windows.IndexOf(upper);
        return first >= 0 && first < windows.IndexOf(lower);
    }

    private static int ProcessOf(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return (int)process;
    }

    private static string TitleOf(nint window)
    {
        var title = new StringBuilder(64);
        _ = GetWindowText(window, title, title.Capacity);
        return title.ToString();
    }

    private static RectNative PlaceOf(nint window)
    {
        Assert.IsTrue(GetWindowRect(window, out RectNative place));
        return place;
    }

    /// <summary>Settings that every saving would change. The ones from before come back at the end.</summary>
    private sealed class KnownSettings : IDisposable
    {
        private const string Text = "{ \"Version\": 4 }";

        private readonly string _path = new UiSettingsStore().Path;
        private readonly string? _before;

        public KnownSettings()
        {
            _before = File.Exists(_path) ? File.ReadAllText(_path) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, Text);
        }

        public void AssertUnchanged() => Assert.AreEqual(Text, File.ReadAllText(_path));

        public void Dispose()
        {
            if (_before is null)
            {
                File.Delete(_path);
            }
            else
            {
                File.WriteAllText(_path, _before);
            }
        }
    }

    /// <summary>Holds the service's pipe, notes who connects, and never answers.</summary>
    private sealed class SilentService : IDisposable
    {
        private readonly ConcurrentDictionary<uint, bool> _asked = new();
        private readonly CancellationTokenSource _end = new();
        private readonly Task _serving;

        public SilentService()
        {
            _serving = Task.Run(ServeAsync);
        }

        public bool WasAskedBy(Process process) => _asked.ContainsKey((uint)process.Id);

        public void Dispose()
        {
            _end.Cancel();
            _serving.Wait(Patience);
            _end.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_end.IsCancellationRequested)
            {
                try
                {
                    using NamedPipeServerStream pipe = RuntimePipeSecurity.CreateServerStream();
                    await pipe.WaitForConnectionAsync(_end.Token);
                    if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint process))
                    {
                        _asked[process] = true;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The client is gone already, or the last pipe is not closed yet.
                    await Task.Delay(20);
                }
            }
        }
    }

    /// <summary>A window of the test itself, on its own thread.</summary>
    private sealed class Cover : IDisposable
    {
        private readonly Thread _thread;
        private Window? _window;

        public Cover()
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _window = new Window
                {
                    Title = "Cover",
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false
                };
                Handle = new WindowInteropHelper(_window).EnsureHandle();
                ready.Set();
                Dispatcher.Run();
            });
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.IsBackground = true;
            _thread.Start();
            Assert.IsTrue(ready.Wait(Patience), "The test has no window.");
        }

        public nint Handle { get; private set; }

        public void LayOver(RectNative place) => _window!.Dispatcher.Invoke(() =>
        {
            _window.Show();
            _ = SetWindowPos(
                Handle,
                Topmost,
                place.Left,
                place.Top,
                place.Right - place.Left,
                place.Bottom - place.Top,
                SwpNoActivate);
            _ = SetWindowPos(Handle, NotTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            _window.Activate();
        });

        public void Dispose()
        {
            _window!.Dispatcher.InvokeShutdown();
            _thread.Join(Patience);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool WindowVisitor(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowVisitor visitor, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RectNative place);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nint first, nint second);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint window,
        nint insertAfter,
        int left,
        int top,
        int width,
        int height,
        uint flags);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe,
        out uint process);
}
