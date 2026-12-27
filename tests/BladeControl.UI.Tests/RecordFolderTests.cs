using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>
/// The service's record is read from a folder it goes on writing in, and one file of it is saved for
/// somebody else to read.
/// </summary>
[TestClass]
public sealed class RecordFolderTests
{
    private const string Trouble = "event 2026-12-27 001729 emergency.txt";
    private const string Record = "record 2026-12-27 001632.txt";
    private const string Silent = "the disk does not answer";
    private const string Foreign = "the folder C:\\ProgramData\\BladeControl does not belong to the service";
    private const string FirstLine =
        "BladeControl saved record, format 1. Made by the app from the service's own files. " +
        "Read it before you share it.";
    private const string Closed =
        "2026-12-27 00:22:29.750  host    end of this file: the 5 minutes after the trouble are over";
    private const string CutOff = $"1: {Trouble}, cut off: its last line is missing, so the service, " +
        "Windows or the disk stopped there";
    private const string LeftOut = "..... lines left out here .....";

    private static readonly string[] Header =
    [
        "BladeControl record, format 1. One line per thing, oldest first.",
        "service 0.2.1-test+05cc922a1b2c"
    ];

    private string _root = string.Empty;

    private string Source => Path.Combine(_root, "source");

    private string Copies => Path.Combine(_root, "copies");

    [TestInitialize]
    public void MakeFolder()
    {
        _root = Path.Combine(Path.GetTempPath(), $"BladeControl.RecordFolderTests.{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(Source);
    }

    [TestCleanup]
    public void RemoveFolder() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task TheNewestOfOurNamesIsTheLastTrouble()
    {
        Assert.AreEqual(new RecordLook(false, null, null, null), await LookAsync(), "It is empty.");

        // Foreign files, and names that only look like the service's.
        Put("event backup.txt", "x");
        Put("event 2026-13-27 001729 emergency.txt", "x");
        Put("event 2026-12-28 001729 emergency.txt.bak", "x");
        Put("my record 2026-12-28 001632.txt", "x");
        Assert.AreEqual(new RecordLook(false, null, null, null), await LookAsync());

        Put(Record, "x");
        Assert.AreEqual(new RecordLook(true, null, null, null), await LookAsync());

        var at = new DateTime(2026, 12, 27, 0, 17, 29);
        Put("event 2026-12-26 221001 ended.txt", "x");
        Put(Trouble, "x");
        File.SetLastWriteTime(Path.Combine(Source, Trouble), new DateTime(2020, 1, 1));
        Assert.AreEqual(new RecordLook(true, "emergency", at, null), await LookAsync());

        // The same second, and as numbers: 10 is more than 2.
        Put("event 2026-12-27 001729 fault 2.txt", "x");
        Assert.AreEqual(new RecordLook(true, "fault", at, null), await LookAsync());
        Put("event 2026-12-27 001729 somethingnew 10.txt", "x");
        Assert.AreEqual(new RecordLook(true, "somethingnew", at, null), await LookAsync());

        var missing = new TestFolder(Path.Combine(_root, "not there"), Copies);
        Assert.AreEqual(
            new RecordLook(false, null, null, null),
            await missing.LookAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task AFolderOfSomebodyElseOrALinkIsNotRead()
    {
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        var foreign = new TestFolder(Source, Copies) { IsTheServices = _ => false };
        await AssertRefusedAsync(foreign);

        // The real rule asks for the owner alone.
        var folder = new DirectoryInfo(Source);
        SecurityIdentifier me = WindowsIdentity.GetCurrent().User!;
        SetOwner(me);
        await AssertRefusedAsync(new RecordFolder(Source, Copies));

        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Assert.Inconclusive("Only an administrator can give the folder away. GitHub's machine is one.");
        }

        SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        var real = new RecordFolder(Source, Copies);
        Assert.AreEqual(
            new RecordLook(true, null, null, null),
            await real.LookAsync(CancellationToken.None));

        // A link to the very same folder.
        string link = Path.Combine(_root, "link");
        _ = Directory.CreateSymbolicLink(link, Source);
        await AssertRefusedAsync(new TestFolder(link, Copies));

        // And a file that is one.
        _ = File.CreateSymbolicLink(Path.Combine(Source, Trouble), Path.Combine(Source, Record));
        Assert.AreEqual(
            new RecordLook(true, null, null, null),
            await real.LookAsync(CancellationToken.None));

        void SetOwner(SecurityIdentifier owner)
        {
            DirectorySecurity rights = folder.GetAccessControl(AccessControlSections.Owner);
            rights.SetOwner(owner);
            folder.SetAccessControl(rights);
        }

        async Task AssertRefusedAsync(RecordFolder refused)
        {
            Assert.AreEqual(
                new RecordLook(false, null, null, Foreign),
                await refused.LookAsync(CancellationToken.None));
            Assert.AreEqual(
                new SavedRecord(null, null, Foreign),
                await refused.SaveAsync(CancellationToken.None));
            Assert.IsFalse(Directory.Exists(Copies));
        }
    }

    /// <summary>What it holds and in which order, letter for letter.</summary>
    [TestMethod]
    public async Task TheCopyIsExactlyThis()
    {
        string[] trouble =
        [
            .. Header,
            "2026-12-27 00:17:00.000  temp    CPU 84.0 C, \u00e9",
            "2026-12-27 00:17:29.710  TROUBLE emergency: CPU 96.0 C",
            "  and a line without a time",
            Closed
        ];
        Put(Trouble, trouble);
        Put("event 2026-12-26 221001 ended.txt", Header);
        Put("event 2026-12-26 210000 fault.txt", Header);
        Put("record 2026-12-26 220000.txt", [.. Header, "2026-12-26 22:00:01.000  host    ready"]);
        Put(
            Record,
            [
                .. Header,
                "2026-12-27 00:16:33.000  host    ready",
                .. trouble[2..5],
                "2026-12-27 00:22:29.760  temp    b",
                "2026-12-27 00:24:08.000  temp    c"
            ]);
        SavedRecord saved = await SaveAsync();
        Assert.AreEqual(
            new SavedRecord(Path.Combine(Copies, "BladeControl record 2026-12-27 002410.txt"), null, null),
            saved);
        string expected = Text(
        [
            FirstLine,
            "saved 2026-12-27 00:24:10 +03:00  |  app 0.2.1-test+05cc922a1b2c",
            $"1: {Trouble}, whole",
            "2: the last 10 minutes recorded, 2026-12-27 00:14:08 to 00:24:08, without the lines that stand in 1",
            "more trouble in the record: event 2026-12-26 221001 ended.txt, event 2026-12-26 210000 fault.txt",
            "",
            $"########## 1: {Trouble} ##########",
            .. trouble,
            "",
            $"########## 2: {Record} ##########",
            .. Header,
            "2026-12-27 00:16:33.000  host    ready",
            "2026-12-27 00:22:29.760  temp    b",
            "2026-12-27 00:24:08.000  temp    c",
            "",
            "########## end ##########"
        ]);
        Assert.AreEqual(expected, await File.ReadAllTextAsync(saved.Path!));
        CollectionAssert.AreEqual(
            new UTF8Encoding(false).GetBytes(expected),
            await File.ReadAllBytesAsync(saved.Path!),
            "It has a mark at its start.");

        // The name is taken now.
        saved = await SaveAsync();
        Assert.AreEqual("BladeControl record 2026-12-27 002410 2.txt", Path.GetFileName(saved.Path));
    }

    [TestMethod]
    public async Task TheCopyWithoutTroubleIsExactlyThis()
    {
        Put(
            Record,
            [
                .. Header,
                "2026-12-27 00:14:07.999  temp    too old",
                "  with a line of its own",
                "2026-12-27 00:14:08.000  temp    a",
                "  that belongs to it",
                "2026-12-27 00:24:08.000  temp    b"
            ]);

        // Long after that: the minutes count from what was recorded last.
        SavedRecord saved = await SaveAsync(At(9, 0, 0));
        Assert.IsNull(saved.GrowsUntil);
        Assert.AreEqual(
            Text(
            [
                FirstLine,
                "saved 2026-12-27 09:00:00 +03:00  |  app 0.2.1-test+05cc922a1b2c",
                "1: no trouble in the record",
                "2: the last 10 minutes recorded, 2026-12-27 00:14:08 to 00:24:08",
                "",
                $"########## 2: {Record} ##########",
                .. Header,
                "2026-12-27 00:14:08.000  temp    a",
                "  that belongs to it",
                "2026-12-27 00:24:08.000  temp    b",
                "",
                "########## end ##########"
            ]),
            await File.ReadAllTextAsync(saved.Path!));
    }

    /// <summary>The service crashed after the trouble and was started again.</summary>
    [TestMethod]
    public async Task ACutEventIsFilledFromTheRecordFiles()
    {
        string[] common =
        [
            "2026-12-27 00:17:29.710  TROUBLE emergency",
            "2026-12-27 00:18:00.000  temp    a"
        ];
        Put(Trouble, Text([.. Header, .. common]) + "2026-12-27 00:18:00.4");
        Put(Record, [.. Header, .. common, "2026-12-27 00:18:00.400  temp    b"]);
        string[] secondHeader = [Header[0], "service 0.2.2"];
        Put(
            "record 2026-12-27 001900.txt",
            [
                .. secondHeader,
                "2026-12-27 00:19:00.100  host    ready",
                "2026-12-27 00:22:29.000  temp    c",
                "2026-12-27 00:22:29.001  temp    too late",
                "2026-12-27 00:34:59.999  temp    too early",
                "2026-12-27 00:45:00.000  temp    d"
            ]);
        SavedRecord saved = await SaveAsync(At(1, 0, 0));
        Assert.IsNull(saved.GrowsUntil);
        Assert.AreEqual(
            Text(
            [
                FirstLine,
                "saved 2026-12-27 01:00:00 +03:00  |  app 0.2.1-test+05cc922a1b2c",
                CutOff,
                "2: what the record files have after 1, and the last 10 minutes recorded, " +
                    "2026-12-27 00:35:00 to 00:45:00, without the lines that stand in 1",
                "",
                $"########## 1: {Trouble} ##########",
                .. Header,
                .. common,
                "",
                $"########## 2: {Record} ##########",
                .. Header,
                "2026-12-27 00:18:00.400  temp    b",
                "",
                "########## 2: record 2026-12-27 001900.txt ##########",
                .. secondHeader,
                "2026-12-27 00:19:00.100  host    ready",
                "2026-12-27 00:22:29.000  temp    c",
                LeftOut,
                "2026-12-27 00:45:00.000  temp    d",
                "",
                "########## end ##########"
            ]),
            await File.ReadAllTextAsync(saved.Path!));
    }

    [TestMethod]
    public async Task AGrowingEventSaysUntilWhen()
    {
        string[] lines = [.. Header, "2026-12-27 00:17:29.710  TROUBLE emergency"];
        Put(Trouble, lines);
        Put(Record, lines);
        const string growing = $"1: {Trouble}, still growing, its 5 minutes end at 00:22:29";
        var end = new DateTime(2026, 12, 27, 0, 22, 29);
        foreach ((DateTimeOffset now, string line, DateTime? until) in new[]
        {
            (At(0, 19, 0), growing, end),
            (At(0, 22, 28), growing, end),

            // The service closes it a moment after the five minutes, but they are over.
            (At(0, 22, 29), growing, (DateTime?)null),
            (At(0, 22, 58), growing, null),
            (At(0, 23, 0), CutOff, null)
        })
        {
            SavedRecord saved = await SaveAsync(now);
            Assert.AreEqual(until, saved.GrowsUntil, $"{now}");
            Assert.AreEqual(line, (await File.ReadAllLinesAsync(saved.Path!))[2]);
        }

        // Closed early, the file is whole, but the record goes on for the rest of the five minutes.
        Put(Trouble, [.. lines, "2026-12-27 00:18:00.000  host    end of this file: another trouble"]);
        Assert.AreEqual(end, (await SaveAsync(At(0, 19, 0))).GrowsUntil);
        Assert.IsNull((await SaveAsync(At(0, 22, 30))).GrowsUntil);
    }

    [TestMethod]
    public async Task AnEventClosedEarlyIsFilledToo()
    {
        const string trouble = "2026-12-27 00:17:29.710  TROUBLE emergency";
        Put(Trouble, [.. Header, trouble, "2026-12-27 00:19:30.000  host    end of this file: the service ended"]);
        Put(Record, [.. Header, trouble, "2026-12-27 00:19:30.100  host    service ended"]);
        Put(
            "record 2026-12-27 002000.txt",
            [
                .. Header,
                "2026-12-27 00:20:01.000  host    ready",
                "2026-12-27 00:22:00.000  temp    a",
                "2026-12-27 00:25:00.000  temp    between",
                "2026-12-27 01:19:00.000  temp    b"
            ]);
        string[] copy = await File.ReadAllLinesAsync((await SaveAsync(At(1, 20, 0))).Path!);
        Assert.AreEqual($"1: {Trouble}, whole", copy[2]);
        StringAssert.StartsWith(copy[3], "2: what the record files have after 1, and the last 10 minutes ");
        CollectionAssert.IsSubsetOf(
            new[]
            {
                "2026-12-27 00:19:30.100  host    service ended",
                "########## 2: record 2026-12-27 002000.txt ##########",
                "2026-12-27 00:20:01.000  host    ready",
                "2026-12-27 00:22:00.000  temp    a",
                LeftOut,
                "2026-12-27 01:19:00.000  temp    b"
            },
            copy);
        CollectionAssert.DoesNotContain(copy, "2026-12-27 00:25:00.000  temp    between");
    }

    [TestMethod]
    public async Task ALineStandsInTheCopyOnce()
    {
        string[] both =
        [
            "2026-12-27 00:17:00.000  temp    a",
            "2026-12-27 00:17:29.710  TROUBLE emergency",
            "2026-12-27 00:18:00.000  temp    b"
        ];
        Put(Trouble, [.. Header, .. both, Closed]);
        Put(Record, [.. Header, .. both, "2026-12-27 00:18:00.000  temp    b, another one"]);
        string[] copy = await File.ReadAllLinesAsync((await SaveAsync()).Path!);
        foreach (string line in both)
        {
            Assert.AreEqual(1, copy.Count(item => item == line), line);
        }

        Assert.AreEqual(1, copy.Count(item => item == "2026-12-27 00:18:00.000  temp    b, another one"));

        // The header says which version wrote it, so it stands above each part.
        Assert.AreEqual(2, copy.Count(item => item == Header[1]));
    }

    [TestMethod]
    public async Task AHalfWrittenLineIsLeftOut()
    {
        // As the service has it open.
        using var service = new FileStream(
            Path.Combine(Source, Record),
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.Read | FileShare.Delete,
            bufferSize: 0);
        service.Write(Encoding.UTF8.GetBytes(
            Text([.. Header, "2026-12-27 00:24:08.000  temp    whole"]) + "2026-12-27 00:24:09.000  temp    ha"));
        string copy = await File.ReadAllTextAsync((await SaveAsync()).Path!);
        StringAssert.Contains(copy, "temp    whole\r\n");
        Assert.IsFalse(copy.Contains("temp    ha", StringComparison.Ordinal), copy);

        service.Write(Encoding.UTF8.GetBytes("lf\n"));
        copy = await File.ReadAllTextAsync((await SaveAsync()).Path!);
        StringAssert.Contains(copy, "2026-12-27 00:24:09.000  temp    half\r\n");
    }

    [TestMethod]
    public async Task TheServiceCanDeleteAFileThatIsBeingRead()
    {
        Put(Trouble, [.. Header, "2026-12-27 00:17:29.710  TROUBLE emergency", Closed]);
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        string[] paths = [Path.Combine(Source, Trouble), Path.Combine(Source, Record)];

        // Windows opens a file that is to be deleted only for somebody who allows that.
        FileStream[] deleting =
        [
            .. paths.Select(path => new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                FileOptions.DeleteOnClose))
        ];
        SavedRecord saved;
        try
        {
            saved = await SaveAsync();
        }
        finally
        {
            foreach (FileStream file in deleting)
            {
                file.Dispose();
            }
        }

        Assert.IsNull(saved.WhyNot);
        StringAssert.Contains(await File.ReadAllTextAsync(saved.Path!), "00:24:08.000  temp    a");
        Assert.IsFalse(paths.Any(File.Exists));
    }

    [TestMethod]
    public async Task AFileThatIsGoneIsNoError()
    {
        const string second = "record 2026-12-27 002000.txt";
        const string older = "event 2026-12-26 221001 ended.txt";
        Put(older, [.. Header, "2026-12-26 22:10:01.500  TROUBLE ended"]);
        Put(Trouble, [.. Header, "2026-12-27 00:17:29.710  TROUBLE emergency", Closed]);
        Put(Record, [.. Header, "2026-12-27 00:19:00.000  temp    a"]);
        Put(second, [.. Header, "2026-12-27 00:24:08.000  temp    b"]);

        // Both newest ones go between the listing and the opening.
        var folder = new TestFolder(Source, Copies)
        {
            BeforeRead = path =>
            {
                if (Path.GetFileName(path) is Trouble or second)
                {
                    File.Delete(path);
                }
            }
        };
        SavedRecord saved = await folder.SaveAsync(CancellationToken.None);
        Assert.IsNull(saved.WhyNot);
        string[] copy = await File.ReadAllLinesAsync(saved.Path!);
        StringAssert.StartsWith(copy[2], $"1: {older}, cut off");
        CollectionAssert.Contains(copy, "2026-12-27 00:19:00.000  temp    a");

        CollectionAssert.Contains(copy, $"{second}: gone while this was saved");

        // The trouble goes each time.
        var gone = new TestFolder(Source, Copies)
        {
            BeforeRead = path => throw new FileNotFoundException("It is gone.", path)
        };
        saved = await gone.SaveAsync(CancellationToken.None);
        Assert.AreEqual(new SavedRecord(null, null, "a file of it can't be read"), saved);
        Assert.AreEqual(3, gone.Reads.Count, "It lists the folder anew, but not for ever.");

        // Anything else is a reason, and no crash.
        var broken = new TestFolder(Source, Copies)
        {
            BeforeRead = _ => throw new IOException("The disk is broken.")
        };
        saved = await broken.SaveAsync(CancellationToken.None);
        Assert.AreEqual("a file of it can't be read (IOException)", saved.WhyNot);
        var refused = new TestFolder(Source, Copies)
        {
            BeforeRead = _ => throw new UnauthorizedAccessException()
        };
        saved = await refused.SaveAsync(CancellationToken.None);
        Assert.AreEqual("Windows refuses it", saved.WhyNot);
    }

    [TestMethod]
    public async Task OfFiftyMegabytesOnlyTheNeededFilesAreRead()
    {
        string filler = new('x', 2_600);
        for (int hour = 0; hour < 10; hour++)
        {
            var start = new DateTime(2026, 12, 27, hour, 0, 0);
            Put(
                NameOf(hour),
                [
                    .. Header,
                    .. Enumerable.Range(1, 1_999).Select(number => string.Create(
                        CultureInfo.InvariantCulture,
                        $"{start.AddSeconds(1.8 * number):yyyy-MM-dd HH:mm:ss.fff}  temp    {filler}"))
                ]);
        }

        const string trouble = "event 2026-12-27 033000 emergency.txt";
        const string line = "2026-12-27 03:30:00.500  TROUBLE emergency";
        const string closed = "2026-12-27 03:35:00.600  host    end of this file: the 5 minutes are over";
        Put(trouble, [.. Header, line, closed]);
        await AssertReadsAsync(NameOf(9), trouble);

        // Its five minutes have to come from the file of that hour.
        Put(trouble, [.. Header, line]);
        await AssertReadsAsync(NameOf(9), NameOf(3), trouble);

        static string NameOf(int hour) => $"record 2026-12-27 0{hour}0000.txt";

        async Task AssertReadsAsync(params string[] names)
        {
            var folder = new TestFolder(Source, Copies, At(10, 0, 0));
            Assert.IsTrue((await folder.LookAsync(CancellationToken.None)).HasRecord);
            Assert.AreEqual(0, folder.Reads.Count, "A look reads names only.");
            Assert.IsNull((await folder.SaveAsync(CancellationToken.None)).WhyNot);
            CollectionAssert.AreEquivalent(names, folder.Reads);
        }
    }

    [TestMethod]
    public async Task TheOldestLinesGoWhenTheCopyGetsTooLarge()
    {
        string filler = new('x', 9_966);
        string[] lines =
        [
            .. Enumerable.Range(0, 500).Select(number => string.Create(
                CultureInfo.InvariantCulture,
                $"{new DateTime(2026, 12, 27, 0, 16, 33).AddSeconds(number):yyyy-MM-dd HH:mm:ss.fff}  temp    {filler}"))
        ];
        Assert.AreEqual(9_999, lines[0].Length);
        Put(Record, [.. Header, .. lines]);
        string path = (await SaveAsync()).Path!;
        Assert.IsTrue(new FileInfo(path).Length < 2.1 * 1024 * 1024);

        // 10,001 bytes each with their ends, so 209 of them have room beside the header.
        string[] copy = await File.ReadAllLinesAsync(path);
        int at = Array.IndexOf(copy, "..... 291 lines left out here, the file would get too large .....");
        Assert.AreEqual(Header[1], copy[at - 1]);
        CollectionAssert.AreEqual(lines[291..], copy[(at + 1)..^2]);
        Assert.AreEqual("########## end ##########", copy[^1]);
    }

    /// <summary>The window's thread never waits for a disk.</summary>
    [TestMethod]
    public void TheFolderIsReadOnAnotherThread()
    {
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        var isPool = new List<bool>();
        var folder = new TestFolder(Source, Copies)
        {
            IsTheServices = _ =>
            {
                isPool.Add(Thread.CurrentThread.IsThreadPoolThread);
                return true;
            },
            BeforeRead = _ => isPool.Add(Thread.CurrentThread.IsThreadPoolThread)
        };
        Exception? failure = null;
        var window = new Thread(() =>
        {
            try
            {
                Assert.IsTrue(folder.LookAsync(CancellationToken.None).GetAwaiter().GetResult().HasRecord);
                Assert.IsNull(folder.SaveAsync(CancellationToken.None).GetAwaiter().GetResult().WhyNot);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        window.Start();
        window.Join();
        Assert.IsNull(failure, $"{failure}");
        CollectionAssert.AreEqual(new[] { true, true, true }, isPool);
    }

    [TestMethod]
    public async Task ADiskThatDoesNotAnswerIsGivenUp()
    {
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        using var disk = new ManualResetEventSlim();
        int asked = 0;
        var folder = new TestFolder(Source, Copies, giveUpAfter: TimeSpan.FromMilliseconds(200))
        {
            IsTheServices = _ =>
            {
                Interlocked.Increment(ref asked);
                disk.Wait();
                return true;
            }
        };
        try
        {
            Assert.AreEqual(
                new SavedRecord(null, null, Silent),
                await folder.SaveAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));

            // The first one still hangs, so nothing is laid on top of it.
            Assert.AreEqual(Silent, (await folder.LookAsync(CancellationToken.None)).WhyNot);
            Assert.AreEqual(Silent, (await folder.SaveAsync(CancellationToken.None)).WhyNot);
            Assert.AreEqual(1, Volatile.Read(ref asked));
        }
        finally
        {
            disk.Set();
        }

        // The disk goes on. A look that works says that the save has ended.
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await folder.LookAsync(CancellationToken.None)).WhyNot is not null)
        {
            Assert.IsTrue(DateTime.UtcNow < deadline, "It never answers again.");
            await Task.Delay(20);
        }

        Assert.AreEqual(0, folder.Reads.Count, "It went on after it was given up.");
        Assert.IsFalse(Directory.Exists(Copies), "Something was saved after \"Not saved\".");
    }

    [TestMethod]
    public async Task AHalfCopyNeverHasTheFinalName()
    {
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        const string name = "BladeControl record 2026-12-27 002410.txt";

        // Nothing can be written under the name for the half one, so there is no final one either.
        string inTheWay = Path.Combine(Copies, $"{name}.part");
        _ = Directory.CreateDirectory(inTheWay);
        Assert.AreEqual(
            new SavedRecord(null, null, "the copy can't be written (UnauthorizedAccessException)"),
            await SaveAsync());
        Assert.AreEqual(0, Directory.GetFiles(Copies).Length);

        // The app closes while the record is read.
        Directory.Delete(inTheWay);
        using var closing = new CancellationTokenSource();
        var folder = new TestFolder(Source, Copies) { BeforeRead = _ => closing.Cancel() };
        try
        {
            _ = await folder.SaveAsync(closing.Token);
            Assert.Fail("It should have been cancelled.");
        }
        catch (OperationCanceledException cancelled)
        {
            Assert.IsTrue(cancelled.CancellationToken.IsCancellationRequested);
        }

        // Another one can only come after the first has ended.
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await folder.LookAsync(CancellationToken.None)).WhyNot is not null)
        {
            Assert.IsTrue(DateTime.UtcNow < deadline, "It never ended.");
            await Task.Delay(20);
        }

        Assert.AreEqual(0, Directory.GetFiles(Copies).Length);
        Assert.AreEqual(name, Path.GetFileName((await SaveAsync()).Path));
    }

    [TestMethod]
    public async Task OnlyTheNewestFiveCopiesGoAndNothingElse()
    {
        Put(Record, [.. Header, "2026-12-27 00:24:08.000  temp    a"]);
        _ = Directory.CreateDirectory(Copies);
        string[] foreign =
        [
            "BladeControl record mine.txt",
            "BladeControl record 2026-12-20 000000.txt.bak",
            "notes.txt",
            "something.part"
        ];
        string[] stay =
        [
            "BladeControl record 2026-12-24 000000.txt",
            "BladeControl record 2026-12-25 000000 2.txt",
            "BladeControl record 2026-12-25 000000 10.txt",
            "BladeControl record 2026-12-26 000000.txt"
        ];
        string[] go =
        [
            "BladeControl record 2026-12-22 000000.txt",
            "BladeControl record 2026-12-23 000000.txt",
            "BladeControl record 2026-12-26 000001.txt.part"
        ];
        foreach (string name in (string[])[.. foreign, .. stay, .. go])
        {
            await File.WriteAllTextAsync(Path.Combine(Copies, name), "x");
        }

        _ = await SaveAsync();
        AssertThere([.. foreign, .. stay, "BladeControl record 2026-12-27 002410.txt"]);

        // The clock was set back. What was just saved stays all the same.
        _ = await SaveAsync(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        AssertThere(
        [
            .. foreign,
            .. stay[1..],
            "BladeControl record 2026-12-27 002410.txt",
            "BladeControl record 2020-01-01 000000.txt"
        ]);

        // In the service's folder nothing was touched.
        CollectionAssert.AreEqual(
            new[] { Record },
            Directory.GetFiles(Source).Select(Path.GetFileName).ToArray());

        void AssertThere(string[] names) => CollectionAssert.AreEquivalent(
            names,
            Directory.GetFiles(Copies).Select(Path.GetFileName).ToArray());
    }

    /// <summary>
    /// The files that the service's own tests hold against what the recorder writes. Each is read alone,
    /// so one that the app does not understand cannot hide behind another.
    /// </summary>
    [TestMethod]
    public async Task TheSamplesOfTheServiceAreUnderstood()
    {
        const string closing = "end of this file:";
        int whole = 0;
        int cut = 0;
        int records = 0;
        foreach (string file in Directory.GetFiles(ServiceSamples()))
        {
            string name = Path.GetFileName(file);
            string folder = Path.Combine(_root, "alone", name);
            _ = Directory.CreateDirectory(folder);
            File.Copy(file, Path.Combine(folder, name));
            RecordLook look = await new TestFolder(folder, Copies).LookAsync(CancellationToken.None);
            Assert.IsTrue(look.HasRecord, $"The app does not know the name {name}.");
            string copy = await CopyOfAsync(folder);
            string[] top = copy.Split("\r\n")[..4];

            // What is behind the last line end is only half a line.
            string text = await SampleAsync(name);
            string lines = text[..(text.LastIndexOf('\n') + 1)];
            string last = lines.TrimEnd().Split("\r\n")[^1];
            if (name.StartsWith("event ", StringComparison.Ordinal))
            {
                CollectionAssert.Contains(new[] { "emergency", "ended", "fault" }, look.TroubleWord, name);
                Assert.AreEqual(
                    DateTime.ParseExact(name.Substring(6, 17), "yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture),
                    look.TroubleAt);

                bool isWhole = lines == text;
                Assert.AreEqual(isWhole, last.Contains(closing, StringComparison.Ordinal), name);
                Assert.AreEqual(
                    $"1: {name}, " + (isWhole
                        ? "whole"
                        : "cut off: its last line is missing, so the service, Windows or the disk stopped there"),
                    top[2]);
                StringAssert.Contains(copy, $"########## 1: {name} ##########\r\n{lines}\r\n");
                whole += isWhole ? 1 : 0;
                cut += isWhole ? 0 : 1;
            }
            else
            {
                Assert.IsNull(look.TroubleAt, name);
                Assert.AreEqual("1: no trouble in the record", top[2]);
                StringAssert.Contains(copy, $"########## 2: {name} ##########\r\n{lines}\r\n");
                records++;
            }

            // The minutes end with the time of its last line, so the app has read the times.
            StringAssert.Contains(top[3], $" to {last[11..19]}", name);
        }

        Assert.IsTrue(whole > 0 && cut > 0 && records > 0, $"{whole} whole, {cut} cut off, {records} records.");

        // The service's words are its own, so the app has them a second time.
        foreach (string constant in new[]
        {
            Path.Combine("BladeControl.Service", "Record", "RecordText.cs"),
            Path.Combine("BladeControl.UI", "Services", "RecordCopy.cs")
        })
        {
            StringAssert.Contains(
                await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "src", constant)),
                $" = \"{closing}\";",
                constant);
        }
    }

    /// <summary>
    /// All samples in one folder. The newest file of a trouble was closed early, because the service
    /// ended, and the next start has the rest of its five minutes.
    /// </summary>
    [TestMethod]
    public async Task TheCopyOfTheServicesSamplesIsExactlyThis()
    {
        const string early = "event 2026-08-18 030042 emergency.txt";
        const string next = "record 2026-08-18 030220.txt";
        foreach (string file in Directory.GetFiles(ServiceSamples()))
        {
            File.Copy(file, Path.Combine(Source, Path.GetFileName(file)));
        }

        Assert.AreEqual(
            Text(
            [
                FirstLine,
                "saved 2026-08-19 03:00:00 +03:00  |  app 0.2.1-test+05cc922a1b2c",
                $"1: {early}, whole",
                "2: what the record files have after 1, and the last 10 minutes recorded, " +
                    "2026-08-18 02:57:04 to 03:07:04, without the lines that stand in 1",
                "more trouble in the record: event 2026-08-17 030042 emergency.txt, " +
                    "event 2026-08-16 030042 emergency.txt",
                "",
                $"########## 1: {early} ##########"
            ]) +
            await SampleAsync(early) +
            Text(["", $"########## 2: {next} ##########"]) +
            await SampleAsync(next) +
            Text(["", "########## end ##########"]),
            await CopyOfAsync(Source));
    }

    private static string ServiceSamples() =>
        Path.Combine(RepositoryRoot(), "tests", "BladeControl.Service.Tests", "RecordSamples");

    /// <summary>With line ends as in the copy. Git may have changed them.</summary>
    private static async Task<string> SampleAsync(string name) =>
        (await File.ReadAllTextAsync(Path.Combine(ServiceSamples(), name))).ReplaceLineEndings("\r\n");

    /// <summary>Saved long after everything in the samples.</summary>
    private async Task<string> CopyOfAsync(string folder)
    {
        var now = new DateTimeOffset(2026, 8, 19, 3, 0, 0, TimeSpan.FromHours(3));
        SavedRecord saved = await new TestFolder(folder, Copies, now).SaveAsync(CancellationToken.None);
        Assert.IsNull(saved.WhyNot);
        Assert.IsNull(saved.GrowsUntil);
        return await File.ReadAllTextAsync(saved.Path!);
    }

    private static DateTimeOffset At(int hour, int minute, int second) =>
        new(2026, 12, 27, hour, minute, second, TimeSpan.FromHours(3));

    /// <summary>With line ends as in the copy.</summary>
    private static string Text(string[] lines) => string.Concat(lines.Select(line => line + "\r\n"));

    private void Put(string name, string[] lines) => Put(name, Text(lines));

    private void Put(string name, string text) => File.WriteAllText(Path.Combine(Source, name), text);

    private Task<RecordLook> LookAsync() =>
        new TestFolder(Source, Copies).LookAsync(CancellationToken.None);

    private Task<SavedRecord> SaveAsync(DateTimeOffset? now = null) =>
        new TestFolder(Source, Copies, now).SaveAsync(CancellationToken.None);

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate BladeControl.sln.");
    }

    /// <summary>The real one, on the folder of a test.</summary>
    private sealed class TestFolder : RecordFolder
    {
        private readonly Answers _answers;

        internal TestFolder(
            string folder,
            string copies,
            DateTimeOffset? now = null,
            TimeSpan? giveUpAfter = null)
            : this(folder, copies, now, giveUpAfter, new Answers())
        {
        }

        private TestFolder(
            string folder,
            string copies,
            DateTimeOffset? now,
            TimeSpan? giveUpAfter,
            Answers answers)
            : base(
                folder,
                copies,
                new AppVersion("0.2.1-test+05cc922a1b2c"),
                () => now ?? At(0, 24, 10),
                source => answers.IsTheServices(source),
                giveUpAfter) => _answers = answers;

        /// <summary>Whose folder it is. The test's own belongs to the service unless this says no.</summary>
        internal Func<DirectoryInfo, bool> IsTheServices
        {
            init => _answers.IsTheServices = value;
        }

        /// <summary>Runs before a content is read.</summary>
        internal Action<string>? BeforeRead { get; init; }

        /// <summary>The names of the files whose content was asked for.</summary>
        internal List<string> Reads { get; } = [];

        protected override byte[] Read(string path)
        {
            Reads.Add(Path.GetFileName(path));
            BeforeRead?.Invoke(path);
            return base.Read(path);
        }

        private sealed class Answers
        {
            internal Func<DirectoryInfo, bool> IsTheServices { get; set; } = _ => true;
        }
    }
}
