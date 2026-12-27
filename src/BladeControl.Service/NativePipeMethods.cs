using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Service;

internal static class NativePipeMethods
{
    internal const int ErrorPipeLocal = 229;

    private const uint QueryLimitedInformation = 0x1000;
    private const uint NativeName = 1;
    private const int LongestPath = 1024;

    /// <summary>The folder of this service, or null when Windows does not say.</summary>
    private static readonly Lazy<string?> OwnFolder = new(() =>
    {
        using SafeProcessHandle? self = HandleOf((uint)Environment.ProcessId);
        return self is null ? null : Path.GetDirectoryName(PathOf(self));
    });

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

    /// <summary>Opens a process and asks nothing about it. Null when that is not possible.</summary>
    internal static IAskingProgram? Open(uint? process) =>
        process is { } known && HandleOf(known) is { } handle ? new AskingProgram(handle) : null;

    /// <summary>With the right to ask for its path and no other. Null when that is not possible.</summary>
    internal static SafeProcessHandle? HandleOf(uint process)
    {
        SafeProcessHandle handle = OpenProcess(
            QueryLimitedInformation,
            inheritHandle: false,
            process);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    /// <summary>
    /// The full path of a process in Windows' own form, "\Device\...". Unlike the one with a drive
    /// letter it is still known after the process has ended, as the command line soon has.
    /// </summary>
    internal static string? PathOf(SafeProcessHandle process)
    {
        var path = new StringBuilder(LongestPath);
        uint length = LongestPath;
        return QueryFullProcessImageNameW(process, NativeName, path, ref length)
            ? path.ToString()
            : null;
    }

    /// <summary>
    /// Which program lies there: the app and the command line only count when they lie where this
    /// service was installed.
    /// </summary>
    /// <param name="ownFolder">The folder of this service, which is one below the others.</param>
    internal static PipeSender SenderAt(string? path, string? ownFolder)
    {
        if (path is null || Path.GetDirectoryName(ownFolder) is not { } installed)
        {
            return PipeSender.AnotherProgram;
        }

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

    private sealed class AskingProgram(SafeProcessHandle process) : IAskingProgram
    {
        public PipeSender Which() => SenderAt(PathOf(process), OwnFolder.Value);

        public void Dispose() => process.Dispose();
    }
}
