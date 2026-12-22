using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Opens and closes the real full window as the app does, with a settings file in between, and says
/// where its size or place is not what it was.
/// </summary>
internal static class PlaceCheck
{
    private static readonly string Folder =
        Path.Combine(Path.GetTempPath(), "BladeControl.PlaceCheck", Guid.NewGuid().ToString("N"));

    private static readonly UiSettingsStore Store = new(Folder);

    public static IReadOnlyList<string> Run()
    {
        var found = new List<string>();
        Directory.CreateDirectory(Folder);
        try
        {
            Try("first start", FirstStart);
            Try("comes back", ComesBack);
            Try("maximised", Maximised);
            Try("minimised while maximised", Minimised);
            Try("saved on a screen that is gone", SavedOnAScreenThatIsGone);
            Try("screen gone while hidden", ScreenGoneWhileHidden);
        }
        finally
        {
            Directory.Delete(Folder, recursive: true);
        }

        return found;

        void Try(string what, Action check)
        {
            try
            {
                check();
                Console.WriteLine($"place   {what}: ok");
            }
            catch (Exception exception)
            {
                found.Add($"{what}: {exception.Message}");
            }
        }
    }

    private static ScreenArea Screen => Screens.All().First(screen => screen.IsMain);

    /// <summary>Small enough to be moved about on the screen of the machine that runs this.</summary>
    private static PixelRect Somewhere
    {
        get
        {
            (double width, double height) = FullWindowPlacement.SmallestOn(Screen);
            return new PixelRect(
                Screen.Free.Left + 12,
                Screen.Free.Top + 9,
                (int)(width * Screen.Scale),
                (int)(height * Screen.Scale));
        }
    }

    private static void FirstStart()
    {
        File.WriteAllText(
            Store.Path,
            """{ "Version": 3, "WindowWidth": 1100, "WindowHeight": 720, "WindowMaximized": false }""");
        PixelRect free = Screen.Free;
        int width = Math.Min((int)(1400 * Screen.Scale), free.Width);
        int height = Math.Min((int)(940 * Screen.Scale), free.Height);
        OpenAndClose(window => Same(
            new PixelRect(
                free.Left + ((free.Width - width) / 2),
                free.Top + ((free.Height - height) / 2),
                width,
                height),
            PlaceOf(window)));
    }

    private static void ComesBack()
    {
        MoveTo(Somewhere);
        OpenAndClose(window => Same(Somewhere, PlaceOf(window)));

        // Neither opening nor closing may move it a little each time.
        OpenAndClose(window => Same(Somewhere, PlaceOf(window)));
    }

    private static void Maximised()
    {
        MoveTo(Somewhere, window => window.WindowState = WindowState.Maximized);
        OpenAndClose(window =>
        {
            Same(WindowState.Maximized, window.WindowState);
            window.WindowState = WindowState.Normal;
            Pump.UntilIdle();
            Same(Somewhere, PlaceOf(window));
        });
    }

    private static void Minimised()
    {
        MoveTo(Somewhere, window =>
        {
            window.WindowState = WindowState.Maximized;
            Pump.UntilIdle();
            window.WindowState = WindowState.Minimized;
        });
        OpenAndClose(window =>
        {
            Same(WindowState.Maximized, window.WindowState);
            window.WindowState = WindowState.Minimized;
            Pump.UntilIdle();
            window.ShowAndActivate();
            Pump.UntilIdle();
            Same(WindowState.Maximized, window.WindowState);
        });
    }

    private static void SavedOnAScreenThatIsGone()
    {
        Store.Save(new UiSettings
        {
            WindowWidth = Somewhere.Width / Screen.Scale,
            WindowHeight = Somewhere.Height / Screen.Scale,
            WindowLeft = 50_000,
            WindowTop = 200
        });
        OpenAndClose(window => Same(InTheMiddle(), PlaceOf(window)));
    }

    private static void ScreenGoneWhileHidden()
    {
        MoveTo(Somewhere);
        OpenAndClose(window =>
        {
            window.Hide();
            Screens.Move(Handle(window), Somewhere with { Left = 20_000 });
            Same(20_000, PlaceOf(window).Left);
            window.ShowAndActivate();
            Pump.UntilIdle();
            Same(InTheMiddle(), PlaceOf(window));
        });
    }

    private static PixelRect InTheMiddle() => Somewhere with
    {
        Left = Screen.Free.Left + ((Screen.Free.Width - Somewhere.Width) / 2),
        Top = Screen.Free.Top + ((Screen.Free.Height - Somewhere.Height) / 2)
    };

    private static void MoveTo(PixelRect place, Action<MainWindow>? then = null) =>
        OpenAndClose(window =>
        {
            Screens.Move(Handle(window), place);
            Pump.UntilIdle();
            Same(place, PlaceOf(window));
            then?.Invoke(window);
            Pump.UntilIdle();
        });

    /// <summary>One run of the app: settings from the file, and back into it at the end.</summary>
    private static void OpenAndClose(Action<MainWindow> use)
    {
        UiSettings settings = Store.Load();
        var connection = new RuntimeConnection(
            new FakeRuntimeUiClient(),
            new WpfUiDispatcher(Dispatcher.CurrentDispatcher));
        using var shell = new ShellViewModel(connection, settings, isDesignPreview: false, _ => { });
        var window = new MainWindow(shell, settings);
        try
        {
            window.ShowAndActivate();
            Pump.UntilIdle();
            use(window);
            Store.Save(window.CaptureSettings());
        }
        finally
        {
            window.CloseExplicitly();
        }
    }

    private static nint Handle(Window window) => new WindowInteropHelper(window).Handle;

    private static PixelRect PlaceOf(Window window) => Screens.PlaceOf(Handle(window)) ??
        throw new InvalidOperationException("Windows does not know this window.");

    private static void Same<T>(T expected, T found)
    {
        if (!Equals(expected, found))
        {
            throw new InvalidOperationException($"{found} instead of {expected}, on {Screen}.");
        }
    }
}
