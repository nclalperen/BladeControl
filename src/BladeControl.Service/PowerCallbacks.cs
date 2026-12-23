using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace BladeControl.Service;

/// <summary>Where Windows takes a request to be told, or a stand-in for it.</summary>
/// <remarks>Every call returns Windows' error number, and 0 when it worked.</remarks>
internal interface IPowerRegistration
{
    uint RegisterSleep(nint recipient, out nint handle);

    uint UnregisterSleep(nint handle);

    uint RegisterScreen(nint recipient, out nint handle);

    uint UnregisterScreen(nint handle);
}

/// <summary>
/// Hears about sleep and the screen through a function that Windows calls, from its creation
/// until <see cref="StopListening"/>.
/// </summary>
/// <remarks>
/// <para>Windows tells the state of the screen at once when it is asked. That first line shows
/// that its calls reach the service at all.</para>
/// <para>A refusal is written down and changes nothing else. Neither the constructor nor
/// <see cref="Dispose"/> throws because of Windows. How long Windows takes to answer is not in
/// our hands, so nothing that matters may come after <see cref="Dispose"/>.</para>
/// </remarks>
internal sealed class PowerCallbacks : IDisposable
{
    private const uint PowerSettingChange = 0x8013;

    // POWERBROADCAST_SETTING: which setting, how many bytes, and the bytes.
    private const int LengthOffset = 16;
    private const int DataOffset = 20;

    /// <summary>
    /// Keeps the function and its few bytes of memory until the process ends. A call to a function
    /// that is gone ends the process, and this way it does not matter whether a last call is still
    /// under way when Windows has taken a registration back. A service registers only once.
    /// </summary>
    private static readonly ConcurrentQueue<PowerCallbacks> Kept = new();

    private readonly IPowerRegistration _windows;
    private readonly PowerNotices _notices;
    private readonly NotifyCallback _callback;
    private readonly nint _recipient;
    private readonly nint? _sleep;
    private readonly nint? _screen;
    private volatile bool _ended;
    private bool _disposed;

    internal PowerCallbacks(IPowerRegistration windows, PowerNotices notices)
    {
        _windows = windows;
        _notices = notices;
        _callback = OnCall;

        // DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS: the function, and a context that is not needed.
        _recipient = Marshal.AllocHGlobal(2 * nint.Size);
        Marshal.WriteIntPtr(_recipient, Marshal.GetFunctionPointerForDelegate(_callback));
        Marshal.WriteIntPtr(_recipient, nint.Size, 0);
        Kept.Enqueue(this);

        _sleep = Register(windows.RegisterSleep, "sleep");
        _screen = Register(windows.RegisterScreen, "the screen");
    }

    private delegate uint Registration(nint recipient, out nint handle);

    /// <summary>What Windows calls: DEVICE_NOTIFY_CALLBACK_ROUTINE.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate uint NotifyCallback(nint context, uint type, nint setting);

    /// <summary>
    /// Drops every call from now on. Waits for nothing and asks nothing of Windows, which may go
    /// on calling until <see cref="Dispose"/>.
    /// </summary>
    internal void StopListening() => _ended = true;

    /// <summary>Tells Windows to stop calling, and waits for its answer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopListening();
        Unregister(_windows.UnregisterSleep, _sleep);
        Unregister(_windows.UnregisterScreen, _screen);
    }

    private nint? Register(Registration register, string about)
    {
        string error;
        try
        {
            uint answer = register(_recipient, out nint handle);
            if (answer == 0)
            {
                return handle;
            }

            error = $"{answer}";
        }
        catch (Exception exception)
        {
            error = exception.GetType().Name;
        }

        _notices.Say(
            $"Windows does not tell BladeControl about {about} by callback: error {error}.");
        return null;
    }

    private static void Unregister(Func<nint, uint> unregister, nint? handle)
    {
        if (handle is not { } registered)
        {
            return;
        }

        try
        {
            _ = unregister(registered);
        }
        catch
        {
            // The service ends anyway, and a call that still comes is dropped.
        }
    }

    /// <summary>Runs on a thread of Windows, which waits for the answer.</summary>
    private uint OnCall(nint context, uint type, nint setting)
    {
        try
        {
            if (_ended)
            {
                return 0;
            }

            if (type != PowerSettingChange)
            {
                _notices.Message(type, PowerNotices.Callback);
            }
            else if (setting != 0 && Marshal.ReadInt32(setting, LengthOffset) >= sizeof(uint))
            {
                _notices.Screen(
                    (uint)Marshal.ReadInt32(setting, DataOffset),
                    PowerNotices.Callback);
            }
        }
        catch
        {
            // An error that reaches Windows from here ends the service.
        }

        return 0;
    }
}
