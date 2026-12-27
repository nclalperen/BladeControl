using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Service;

internal static class NativePipeMethods
{
    internal const int ErrorPipeLocal = 229;

    private const uint QueryLimitedInformation = 0x1000;
    private const int LongestPath = 1024;

    [DllImport(
        "kernel32.dll",
        EntryPoint = "GetNamedPipeClientComputerNameW",
        ExactSpelling = true,
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetNamedPipeClientComputerNameW(
        SafePipeHandle pipe,
        StringBuilder clientComputerName,
        uint clientComputerNameLength);

    /// <summary>The process at the other end, or null when Windows does not say.</summary>
    internal static uint? ClientOf(SafePipeHandle pipe) =>
        GetNamedPipeClientProcessId(pipe, out uint process) ? process : null;

    /// <summary>
    /// Which program a process is, by its full path: the app and the command line only count when
    /// they lie where this service was installed.
    /// </summary>
    internal static PipeSender SenderOf(uint? process)
    {
        if (process is not { } known)
        {
            return PipeSender.AnotherProgram;
        }

        using SafeProcessHandle handle = OpenProcess(
            QueryLimitedInformation,
            inheritHandle: false,
            known);
        var path = new StringBuilder(LongestPath);
        uint length = LongestPath;
        return handle.IsInvalid || !QueryFullProcessImageNameW(handle, 0, path, ref length)
            ? PipeSender.AnotherProgram
            : SenderAt(path.ToString(), AppContext.BaseDirectory);
    }

    /// <param name="ownFolder">The folder of this service, which is one below the others.</param>
    internal static PipeSender SenderAt(string path, string ownFolder)
    {
        string installed = Path.GetFullPath(Path.Combine(ownFolder, ".."));
        return Is("BladeControl.UI.exe") ? PipeSender.App
            : Is(@"Diagnostics\BladeControl.Cli.exe") ? PipeSender.CommandLine
            : PipeSender.AnotherProgram;

        bool Is(string program) =>
            path.Equals(Path.Combine(installed, program), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint process);

    [DllImport(
        "kernel32.dll",
        ExactSpelling = true,
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle process,
        uint flags,
        StringBuilder path,
        ref uint length);
}
