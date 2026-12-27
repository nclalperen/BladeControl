using System.IO;
using System.Text.RegularExpressions;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The app says what it keeps itself, and never that nothing is written down: its words are the same
/// with and without a record of the service.
/// </summary>
[TestClass]
public sealed partial class RecordWordsTests
{
    [TestMethod]
    public async Task TheChartsCountTheirSamples()
    {
        DateTimeOffset first = new(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);
        var client = new FakeRuntimeUiClient { Status = RuntimeUiSampleData.Status(state: "Stopped") };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        var monitoring = new MonitoringViewModel(connection, CancellationToken.None);
        Assert.AreEqual("0 samples in these charts", monitoring.SampleCountLabel);

        client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: first);
        await connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual("1 sample in these charts", monitoring.SampleCountLabel);

        client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: first.AddSeconds(1));
        await connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual("2 samples in these charts", monitoring.SampleCountLabel);
    }

    [DataTestMethod]
    [DataRow(0, "0 events kept in the app (500 at most)")]
    [DataRow(1, "1 event kept in the app (500 at most)")]
    [DataRow(240, "240 events kept in the app (500 at most)")]
    [DataRow(501, "500 events kept in the app (500 at most)")]
    public void TheListAndTheCopySayHowManyEventsTheAppKeeps(int count, string words)
    {
        using var connection =
            new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        var page = new DiagnosticsViewModel(connection, CancellationToken.None);
        DateTimeOffset first = new(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);
        page.AppendEvents(
            [
                .. Enumerable.Range(1, count).Select(number => new RuntimeEventDto(
                    "PowerNotice",
                    number,
                    first.AddMinutes(number),
                    "A line."))
            ],
            gapDetected: false);

        Assert.AreEqual($"{words} · cursor {connection.EventCursor}", page.EventSummary);
        StringAssert.Contains(
            page.BuildDiagnosticsText(),
            $"[Runtime events] newest first, {words}{Environment.NewLine}");
    }

    /// <summary>
    /// "Retained" stays where Diagnostics calls an old status so: that is about the status, not about
    /// what is kept.
    /// </summary>
    [TestMethod]
    public void NoSentenceOfTheAppSaysThatNothingIsWrittenDown()
    {
        string root = Path.Combine(RepositoryRoot(), "src", "BladeControl.UI");
        (string File, string Words)[] texts =
        [
            .. Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                .Select(file => (Path: file, Name: Path.GetRelativePath(root, file)))
                .Where(file => file.Name.Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj"))
                .SelectMany(file => TextsIn(file.Path).Select(words => (file.Name, words)))
        ];

        // Proof that the sentences are found at all, those of the code and those of the views.
        Assert.IsTrue(texts.Any(text => text.Words.Contains("samples in these charts", StringComparison.Ordinal)));
        Assert.IsTrue(texts.Any(text => text.Words.Contains("Clear charts", StringComparison.Ordinal)));
        Assert.IsTrue(texts.Any(text => OldStatus().IsMatch(text.Words)));

        string[] found =
        [
            .. texts
                .Where(text => NothingIsKept().IsMatch(OldStatus().Replace(text.Words, string.Empty)))
                .Select(text => $"{text.File}: {text.Words}")
        ];
        Assert.AreEqual(0, found.Length, string.Join(Environment.NewLine, found));
    }

    /// <summary>
    /// What a person can see of a file: the strings of the code and everything in a view, without the
    /// remarks of either. A sentence that goes on in the next line is one sentence.
    /// </summary>
    private static IEnumerable<string> TextsIn(string file) => Path.GetExtension(file) switch
    {
        ".cs" => StringOrRemark()
            .Matches(BrokenLiteral().Replace(File.ReadAllText(file), string.Empty))
            .Select(match => match.Value)
            .Where(text => text.StartsWith('"')),
        ".xaml" =>
        [
            string.Join(
                ' ',
                RemarkInAView().Replace(File.ReadAllText(file), string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        ],
        _ => []
    };

    [GeneratedRegex(@"written to disk|only shows the readings|\bretained\b", RegexOptions.IgnoreCase)]
    private static partial Regex NothingIsKept();

    [GeneratedRegex(@"\bretained (status|watchdog observation)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OldStatus();

    [GeneratedRegex("//[^\\r\\n]*|'(?:[^'\\\\\\r\\n]|\\\\.)'|\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"")]
    private static partial Regex StringOrRemark();

    [GeneratedRegex("\"\\s*\\+\\s*\\$?\"")]
    private static partial Regex BrokenLiteral();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex RemarkInAView();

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
}
