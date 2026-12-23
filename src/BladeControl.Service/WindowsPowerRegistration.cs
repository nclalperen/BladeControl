namespace BladeControl.Service;

/// <summary>The functions of Windows itself.</summary>
internal sealed class WindowsPowerRegistration : IPowerRegistration
{
    public uint RegisterSleep(nint recipient, out nint handle)
    {
        handle = 0;
        return uint.MaxValue;
    }

    public uint UnregisterSleep(nint handle) => uint.MaxValue;

    public uint RegisterScreen(nint recipient, out nint handle)
    {
        handle = 0;
        return uint.MaxValue;
    }

    public uint UnregisterScreen(nint handle) => uint.MaxValue;
}
