using System.Globalization;
using System.IO;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using BladeControl.Ipc;

namespace BladeControl.UI.Services;

/// <summary>
/// Reads the service's record from its folder and writes the copy a person can give away.
/// </summary>
/// <remarks>
/// The folder is only read. Everything runs on a thread of its own, because a disk can take its time or
/// not answer at all.
/// </remarks>
public partial class RecordFolder : IRecordFolder
{
    /// <summary>The service's largest file has 5 MB. A larger one is not its own.</summary>
    private const int LargestFile = 8 * 1024 * 1024;
    private const int CopiesKept = 5;
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);
    private const string Silent = "the disk does not answer";
    private const string Foreign = "the folder C:\\ProgramData\\BladeControl does not belong to the service";

    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestSave = TimeSpan.FromSeconds(30);

    private readonly string _folder;
    private readonly string _copies;
    private readonly AppVersion _app;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<DirectoryInfo, bool> _isTheServices;
    private readonly TimeSpan? _giveUpAfter;
    private readonly object _door = new();

    /// <summary>What was started last. While it runs nothing else is started.</summary>
    private Task? _running;

    /// <param name="folder">Null for the service's own.</param>
    /// <param name="copies">Where the saved files go. Null for the user's own place.</param>
    /// <param name="app">Null for the version of this app itself.</param>
    /// <param name="now">The local time. Null for the real one.</param>
    /// <param name="isTheServices">
    /// Whether the folder belongs to the service, asked first in every look and every save. Null for the
    /// real rule.
    /// </param>
    /// <param name="giveUpAfter">Null for 10 seconds to look and 30 to save.</param>
    public RecordFolder(
        string? folder = null,
        string? copies = null,
        AppVersion? app = null,
        Func<DateTimeOffset>? now = null,
        Func<DirectoryInfo, bool>? isTheServices = null,
        TimeSpan? giveUpAfter = null)
    {
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "BladeControl");
        _copies = copies ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BladeControl",
            "records");
        _app = app ?? AppVersion.Own;
        _now = now ?? (() => DateTimeOffset.Now);
        _isTheServices = isTheServices ?? BelongsToTheService;
        _giveUpAfter = giveUpAfter;
    }

    public Task<RecordLook> LookAsync(CancellationToken cancellationToken) => RunAsync(
        Look,
        whyNot => new RecordLook(false, null, null, whyNot),
        LongestLook,
        cancellationToken);

    public Task<SavedRecord> SaveAsync(CancellationToken cancellationToken) => RunAsync(
        Save,
        whyNot => new SavedRecord(null, null, whyNot),
        LongestSave,
        cancellationToken);

    /// <summary>
    /// Every content comes through here. The service goes on writing and deleting meanwhile, and only
    /// what is there at the beginning is read.
    /// </summary>
    protected virtual byte[] Read(string path)
    {
        using var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        long length = file.Length;
        if (length > LargestFile)
        {
            throw new InvalidDataException("The file is too large to be the service's.");
        }

        byte[] content = new byte[length];
        int read = file.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
        return read == content.Length ? content : content[..read];
    }

    private async Task<T> RunAsync<T>(
        Func<CancellationToken, T> work,
        Func<string, T> refuse,
        TimeSpan limit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<T> job;
        CancellationTokenSource over;
        lock (_door)
        {
            // Giving up only ends the waiting. The disk may still hold what was started then.
            if (_running is { IsCompleted: false })
            {
                return refuse(Silent);
            }

            over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancellationToken token = over.Token;
            job = Task.Run(() => work(token), CancellationToken.None);
            _running = job;
        }

        try
        {
            return await job.WaitAsync(_giveUpAfter ?? limit, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return refuse(Silent);
        }
        finally
        {
            // Before anybody hears that it was given up: nothing is saved after that.
            over.Cancel();
            _ = job.ContinueWith(
                _ => over.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private RecordLook Look(CancellationToken cancellationToken)
    {
        try
        {
            (IReadOnlyList<RecordFile> troubles, IReadOnlyList<RecordFile> records) = List();
            cancellationToken.ThrowIfCancellationRequested();
            RecordFile? last = troubles.Count > 0 ? troubles[^1] : null;
            return new RecordLook(last is not null || records.Count > 0, last?.Word, last?.At, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new RecordLook(false, null, null, WhyNotRead(exception));
        }
    }

    private SavedRecord Save(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        string copy;
        DateTime? growsUntil;
        try
        {
            (copy, growsUntil) = MakeCopy(now, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new SavedRecord(null, null, WhyNotRead(exception));
        }

        string path;
        try
        {
            path = Write(copy, now, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new SavedRecord(null, null, WhyNotWritten(exception));
        }

        RemoveOldCopies(path, cancellationToken);
        return new SavedRecord(path, growsUntil, null);
    }

    private (string Copy, DateTime? GrowsUntil) MakeCopy(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        const int Tries = 3;
        for (int attempt = 1; ; attempt++)
        {
            (IReadOnlyList<RecordFile> troubles, IReadOnlyList<RecordFile> records) = List();
            if (troubles.Count == 0 && records.Count == 0)
            {
                throw new NotReadableException("the record is gone");
            }

            RecordContent? trouble = null;
            if (troubles.Count > 0)
            {
                trouble = ReadContent(troubles[^1]);
                if (trouble is null)
                {
                    // The service has just deleted it, so there may be another newest one.
                    if (attempt < Tries)
                    {
                        continue;
                    }

                    throw new NotReadableException("a file of it can't be read");
                }
            }

            return RecordCopy.Make(now, _app, troubles, trouble, records, ReadContent);
        }

        // Null when the file is gone.
        RecordContent? ReadContent(RecordFile file)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return RecordContent.Of(Read(file.Path));
            }
            catch (Exception exception) when (exception is FileNotFoundException or
                DirectoryNotFoundException)
            {
                return null;
            }
        }
    }

    /// <summary>The service's own files, oldest first. No other file in the folder counts.</summary>
    private (IReadOnlyList<RecordFile> Troubles, IReadOnlyList<RecordFile> Records) List()
    {
        var folder = new DirectoryInfo(_folder);
        if (!folder.Exists)
        {
            return ([], []);
        }

        // Another user of the laptop could lay false lines there for somebody to read.
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || !_isTheServices(folder))
        {
            throw new NotReadableException(Foreign);
        }

        RecordFile[] files =
        [
            .. folder.EnumerateFiles()
                .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    file.Length <= LargestFile)
                .Select(file =>
                    RecordFile.From(file, TroubleName(), hasWord: true) ??
                    RecordFile.From(file, RecordName(), hasWord: false))
                .OfType<RecordFile>()
                .OrderBy(file => file.At)
                .ThenBy(file => file.Number)
        ];
        return (
            [.. files.Where(file => file.Word is not null)],
            [.. files.Where(file => file.Word is null)]);
    }

    /// <summary>By the rule that also says whose pipe the app talks to.</summary>
    private static bool BelongsToTheService(DirectoryInfo folder) =>
        folder.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is
            SecurityIdentifier owner && RuntimePipeSecurity.IsPrivilegedOwner(owner);

    /// <summary>Half a file never has the final name.</summary>
    private string Write(string copy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = Directory.CreateDirectory(_copies);
        string name = $"BladeControl record {now.ToString(RecordFile.TimeInNames, CultureInfo.InvariantCulture)}";
        string path = Path.Combine(_copies, $"{name}.txt");
        for (int number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(_copies, $"{name} {number}.txt");
        }

        string part = $"{path}.part";
        try
        {
            File.WriteAllText(part, copy, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(part, path);
            return path;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // On a full disk it would only be in the way.
            TryDelete(part);
            throw;
        }
    }

    /// <summary>The newest five of the app's own copies stay. No other file is touched.</summary>
    private void RemoveOldCopies(string newest, CancellationToken cancellationToken)
    {
        try
        {
            FileInfo[] files = new DirectoryInfo(_copies).GetFiles();
            IEnumerable<FileInfo> old = files
                .Select(file => (File: file, Copy: RecordFile.From(file, CopyName(), hasWord: false)))
                .Where(item => item.Copy is not null && !IsNewest(item.File))
                .OrderByDescending(item => item.Copy!.At)
                .ThenByDescending(item => item.Copy!.Number)
                .Skip(CopiesKept - 1)
                .Select(item => item.File);
            foreach (FileInfo file in old.Concat(files.Where(file => HalfCopyName().IsMatch(file.Name))))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                TryDelete(file.FullName);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The new file is there, and that is what counts.
        }

        // Also when the clock was set back, and an older one has a later time in its name.
        bool IsNewest(FileInfo file) =>
            string.Equals(file.Name, Path.GetFileName(newest), StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Somebody has it open. It goes the next time.
        }
    }

    private static string WhyNotRead(Exception exception) => exception switch
    {
        NotReadableException => exception.Message,
        UnauthorizedAccessException or SecurityException => "Windows refuses it",
        _ => $"a file of it can't be read ({exception.GetType().Name})"
    };

    private static string WhyNotWritten(Exception exception) => exception.HResult is DiskFull or HandleDiskFull
        ? "there is no room on the disk"
        : $"the copy can't be written ({exception.GetType().Name})";

    [GeneratedRegex(@"^event (\d{4}-\d{2}-\d{2} \d{6}) ([a-z]+)(?: (\d+))?\.txt$", RegexOptions.CultureInvariant)]
    private static partial Regex TroubleName();

    [GeneratedRegex(@"^record (\d{4}-\d{2}-\d{2} \d{6})(?: (\d+))?\.txt$", RegexOptions.CultureInvariant)]
    private static partial Regex RecordName();

    [GeneratedRegex(@"^BladeControl record (\d{4}-\d{2}-\d{2} \d{6})(?: (\d+))?\.txt$", RegexOptions.CultureInvariant)]
    private static partial Regex CopyName();

    [GeneratedRegex(@"^BladeControl record \d{4}-\d{2}-\d{2} \d{6}(?: \d+)?\.txt\.part$", RegexOptions.CultureInvariant)]
    private static partial Regex HalfCopyName();

    /// <summary>Its message is the reason as the screen says it.</summary>
    private sealed class NotReadableException(string reason) : Exception(reason);
}
