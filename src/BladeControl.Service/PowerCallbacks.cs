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

/// <summary>Hears about sleep and the screen through functions that Windows calls.</summary>
internal sealed class PowerCallbacks : IDisposable
{
    internal PowerCallbacks(IPowerRegistration windows, PowerNotices notices)
    {
    }

    public void Dispose()
    {
    }
}
