using System.Runtime.InteropServices;

namespace BladeControl.Service;

/// <summary>The functions of Windows itself.</summary>
/// <remarks>
/// They only ask to be told. None of them keeps the laptop awake or changes a power setting.
/// </remarks>
internal sealed class WindowsPowerRegistration : IPowerRegistration
{
    /// <summary>The recipient is a function to call, not a window or a service.</summary>
    private const uint DeviceNotifyCallback = 2;

    /// <summary>GUID_CONSOLE_DISPLAY_STATE: 0 off, 1 on, 2 dimmed.</summary>
    private static readonly Guid ConsoleDisplayState =
        new("6fe69556-704a-47a0-8f24-c28d936fda47");

    public uint RegisterSleep(nint recipient, out nint handle) =>
        PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, recipient, out handle);

    public uint UnregisterSleep(nint handle) =>
        PowerUnregisterSuspendResumeNotification(handle);

    public uint RegisterScreen(nint recipient, out nint handle) =>
        PowerSettingRegisterNotification(
            in ConsoleDisplayState,
            DeviceNotifyCallback,
            recipient,
            out handle);

    public uint UnregisterScreen(nint handle) =>
        PowerSettingUnregisterNotification(handle);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerRegisterSuspendResumeNotification(
        uint flags,
        nint recipient,
        out nint registrationHandle);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registrationHandle);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSettingRegisterNotification(
        in Guid settingGuid,
        uint flags,
        nint recipient,
        out nint registrationHandle);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSettingUnregisterNotification(nint registrationHandle);
}
