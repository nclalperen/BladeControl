using System.Windows;

namespace BladeControl.UI.Services;

/// <summary>Tells whether at least one of the app's windows can be seen.</summary>
/// <remarks>Hidden and minimised windows cannot. What lies behind another window still counts.</remarks>
public sealed class WindowsOnScreen
{
    private readonly Action<bool> _tell;
    private readonly List<Window> _windows = [];

    public WindowsOnScreen(Action<bool> tell)
    {
        _tell = tell ?? throw new ArgumentNullException(nameof(tell));
    }

    public void Watch(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _windows.Add(window);
        window.IsVisibleChanged += (_, _) => Tell();
        window.StateChanged += (_, _) => Tell();
        Tell();
    }

    private void Tell() => _tell(_windows.Any(window =>
        window.IsVisible && window.WindowState != WindowState.Minimized));
}
