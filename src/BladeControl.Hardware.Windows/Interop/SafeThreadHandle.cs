using Microsoft.Win32.SafeHandles;

namespace BladeControl.Hardware.Windows.Interop;

internal sealed class SafeThreadHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private SafeThreadHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}
