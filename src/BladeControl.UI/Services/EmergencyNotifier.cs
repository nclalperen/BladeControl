using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Services;

/// <summary>What the message in the corner of the screen says, in the words of the first line.</summary>
public sealed record TroubleNotice(string Title, string Text, StatusTone Tone)
{
    /// <summary>Windows cuts off a longer title.</summary>
    private const int LongestTitle = 63;

    /// <summary>The notice for the service's current state, or null when there is none.</summary>
    public static TroubleNotice? For(RuntimeConnection connection)
    {
        // A fault without an emergency waits while a change is being applied: that change can be a
        // Stop that ends it. While the service still gives the fans back by itself it is none yet, and
        // after a sleep not before the service has answered.
        if (!connection.IsLocked || connection.IsNoFaultYet ||
            (EmergencyMessage.For(connection) is null && connection.IsCommandInFlight))
        {
            return null;
        }

        // Windows has no room for the whole warning about Fixed, so it gets the first part.
        // A title that is too long gives its second sentence to the text.
        FirstLineMessage line = FirstLineMessage.For(connection);
        int first = line.Title.Length > LongestTitle
            ? line.Title.IndexOf(". ", StringComparison.Ordinal) + 1
            : 0;
        return new TroubleNotice(
            first > 0 ? line.Title[..first] : line.Title,
            FirstLineMessage.Join(
                first > 0 ? line.Title[(first + 1)..] : null,
                line.Detail,
                line.Action,
                line.MayFixedBeOn ? FixedMessage.Title(connection) : null),
            line.Tone);
    }
}

/// <summary>Where the person at this PC is looking.</summary>
public interface IUserAttention
{
    /// <summary>One of BladeControl's own windows is the one in front.</summary>
    bool IsWindowInFront { get; }

    /// <summary>A message shown now would be on the screen, with someone there to read it.</summary>
    bool CanSeeMessage { get; }
}

/// <summary>
/// Shows one message for one emergency or fault when no BladeControl window is in front.
/// </summary>
/// <remarks>
/// Windows 11 takes the message away after a few seconds and keeps no copy, so it waits until
/// someone can see it, and then says what is true at that moment.
/// </remarks>
public sealed class EmergencyNotifier : IDisposable
{
    private readonly RuntimeConnection _connection;
    private readonly IUserAttention _attention;
    private readonly Action<TroubleNotice> _show;
    private bool _told;

    public EmergencyNotifier(
        RuntimeConnection connection,
        IUserAttention attention,
        Action<TroubleNotice> show)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _attention = attention ?? throw new ArgumentNullException(nameof(attention));
        _show = show ?? throw new ArgumentNullException(nameof(show));
        _connection.Updated += Look;
    }

    public void Dispose() => _connection.Updated -= Look;

    private void Look()
    {
        if (!_connection.IsOnline)
        {
            return;
        }

        // Only these two say the trouble is over. After a lost connection or a restart of the
        // service the same emergency can still be there, and it was already told.
        if (_connection.RuntimeStateName is "Stopped" or "Running")
        {
            _told = false;
            return;
        }

        if (_told || TroubleNotice.For(_connection) is not { } notice)
        {
            return;
        }

        if (_attention.IsWindowInFront)
        {
            _told = true;
        }
        else if (_attention.CanSeeMessage)
        {
            _told = true;
            _show(notice);
        }
    }
}

/// <summary>Asks Windows where the person is looking.</summary>
public sealed class WindowsAttention : IUserAttention
{
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(1);

    // QUNS_ACCEPTS_NOTIFICATIONS. Every other answer means a full screen, a locked screen, a
    // screen saver or a presentation.
    private const int AcceptsNotifications = 5;

    private readonly Func<IEnumerable<Window?>> _windows;

    public WindowsAttention(Func<IEnumerable<Window?>> windows)
    {
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
    }

    public bool IsWindowInFront
    {
        get
        {
            nint front = GetForegroundWindow();
            return front != 0 && _windows().Any(window =>
                window is { IsVisible: true, WindowState: not WindowState.Minimized } &&
                new WindowInteropHelper(window).Handle == front);
        }
    }

    // A question Windows does not answer must not hold the message back.
    public bool CanSeeMessage
    {
        get
        {
            var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return (SHQueryUserNotificationState(out int state) < 0 || TakesMessages(state)) &&
                (!GetLastInputInfo(ref input) ||
                    IsSomeoneThere(unchecked((uint)Environment.TickCount), input.Time));
        }
    }

    public static bool TakesMessages(int userNotificationState) =>
        userNotificationState == AcceptsNotifications;

    /// <summary>Both are milliseconds since Windows started, which begin again after 49 days.</summary>
    public static bool IsSomeoneThere(uint now, uint lastInput) =>
        unchecked(now - lastInput) < AwayAfter.TotalMilliseconds;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
