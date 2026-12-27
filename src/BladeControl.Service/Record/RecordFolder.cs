using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using BladeControl.Ipc;
using BladeControl.Runtime;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Service;

/// <summary>Where the record is written. Another one is for tests.</summary>
internal interface IRecordDisk
{
    /// <summary>Makes the folder if it is missing, and then checks what is there.</summary>
    /// <exception cref="RecordRefusedException">Nothing may be written there.</exception>
    void Prepare();

    long FreeBytes();

    /// <summary>The record's own files. Nothing else in the folder is ever touched.</summary>
    IReadOnlyList<(string Name, long Length)> Files();

    /// <summary>Makes a new file. A name that is taken is an error.</summary>
    IRecordFile Create(string name);

    /// <summary>Opens a file again and cuts off what is behind this length.</summary>
    IRecordFile GoOn(string name, long length);

    void Delete(string name);
}

internal interface IRecordFile : IDisposable
{
    /// <summary>Hands the bytes to Windows.</summary>
    void Write(ReadOnlySpan<byte> bytes);

    /// <summary>Returns once everything that was written is on the disk.</summary>
    void Press();
}

/// <summary>Nothing is written, for a reason that has a word in <see cref="RecordStatus"/>.</summary>
internal sealed class RecordRefusedException(string word) : Exception(word)
{
    internal string Word { get; } = word;
}

/// <summary>
/// The folder of the record. The service and administrators may do everything in it, everybody else
/// may only read.
/// </summary>
/// <remarks>
/// Every user may make folders in ProgramData, also one with this name. A folder that somebody else
/// made is neither used nor repaired nor deleted: its owner could change the rights back at any time.
/// </remarks>
internal sealed class RecordFolder : IRecordDisk
{
    private const uint ListDirectory = 0x1;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    private static readonly Regex OwnName = new(
        @"^(record|event) \d{4}-\d\d-\d\d \d{6}( (emergency|ended|fault))?( \d+)?\.txt$",
        RegexOptions.CultureInvariant);

    private readonly string _path;

    internal RecordFolder(string path) => _path = path;

    /// <summary>Runs between "is it missing" and "make it", so that a test can come in between.</summary>
    internal Action? BeforeMaking { get; init; }

    internal static RecordFolder ForThisComputer() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "BladeControl"));

    public void Prepare()
    {
        if (!Directory.Exists(_path))
        {
            BeforeMaking?.Invoke();

            // It reports no error when a folder is there already, so what is there is always checked.
            _ = Rights().CreateDirectory(_path);
        }

        // While it is held nobody can put another folder or a link in its place, so the checks are
        // all about the same one. Afterwards only administrators could.
        using SafeFileHandle held = Hold();
        var folder = new DirectoryInfo(_path);
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new RecordRefusedException(RecordStatus.Link);
        }

        DirectorySecurity rights = folder.GetAccessControl(
            AccessControlSections.Owner | AccessControlSections.Access);
        if (rights.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
            !RuntimePipeSecurity.IsPrivilegedOwner(owner))
        {
            throw new RecordRefusedException(RecordStatus.ForeignFolder);
        }

        const FileSystemRights reading =
            FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        foreach (FileSystemAccessRule rule in rights.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow &&
                (rule.FileSystemRights & ~reading) != 0 &&
                !RuntimePipeSecurity.IsPrivilegedOwner((SecurityIdentifier)rule.IdentityReference))
            {
                throw new RecordRefusedException(RecordStatus.OthersMayWrite);
            }
        }
    }

    public long FreeBytes() => new DriveInfo(Path.GetPathRoot(_path)!).AvailableFreeSpace;

    public IReadOnlyList<(string Name, long Length)> Files() =>
    [
        .. new DirectoryInfo(_path).EnumerateFiles()
            .Where(file => OwnName.IsMatch(file.Name))
            .Select(file => (file.Name, file.Length))
    ];

    public IRecordFile Create(string name) => new OpenFile(new FileStream(
        Path.Combine(_path, name),
        FileMode.CreateNew,
        FileAccess.Write,
        FileShare.Read,
        bufferSize: 0));

    public IRecordFile GoOn(string name, long length)
    {
        var stream = new FileStream(
            Path.Combine(_path, name),
            FileMode.Open,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 0);
        stream.SetLength(Math.Min(length, stream.Length));
        _ = stream.Seek(0, SeekOrigin.End);
        return new OpenFile(stream);
    }

    public void Delete(string name) => File.Delete(Path.Combine(_path, name));

    private static DirectorySecurity Rights()
    {
        var rights = new DirectorySecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        Allow(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
        Allow(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
        Allow(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
        return rights;

        void Allow(WellKnownSidType who, FileSystemRights what) =>
            rights.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(who, null),
                what,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
    }

    private SafeFileHandle Hold()
    {
        SafeFileHandle held = CreateFileW(
            _path,
            ListDirectory,
            FileShare.Read,
            IntPtr.Zero,
            OpenExisting,
            BackupSemantics | OpenReparsePoint,
            IntPtr.Zero);
        return held.IsInvalid
            ? throw new IOException(
                "The folder of the record could not be opened.",
                Marshal.GetHRForLastWin32Error())
            : held;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string name,
        uint access,
        FileShare share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template);

    private sealed class OpenFile(FileStream stream) : IRecordFile
    {
        public void Write(ReadOnlySpan<byte> bytes) => stream.Write(bytes);

        public void Press() => stream.Flush(flushToDisk: true);

        public void Dispose() => stream.Dispose();
    }
}
