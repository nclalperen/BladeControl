using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace BladeControl.UI.Services;

/// <summary>A file of the record, by its name alone. The file's own date says nothing.</summary>
/// <param name="Name">The name with its end.</param>
/// <param name="Path">Where it is.</param>
/// <param name="At">The time in the name, which is local.</param>
/// <param name="Number">The number a name that was taken gets, or 1.</param>
/// <param name="Word">What kind of trouble it is about, or null for a record file.</param>
internal sealed record RecordFile(string Name, string Path, DateTime At, int Number, string? Word)
{
    internal const string TimeInNames = "yyyy-MM-dd HHmmss";

    /// <param name="file">The file.</param>
    /// <param name="ownName">The time is its first group and the number its last.</param>
    /// <param name="hasWord">Whether the second group is the word.</param>
    internal static RecordFile? From(FileInfo file, Regex ownName, bool hasWord)
    {
        Match match = ownName.Match(file.Name);
        int number = 1;
        Group last = match.Groups[hasWord ? 3 : 2];
        return match.Success &&
            DateTime.TryParseExact(
                match.Groups[1].Value,
                TimeInNames,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime at) &&
            (!last.Success ||
                int.TryParse(last.Value, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            ? new RecordFile(file.Name, file.FullName, at, number, hasWord ? match.Groups[2].Value : null)
            : null;
    }
}

/// <summary>A line that begins with a time, and the lines without one that belong to it.</summary>
internal sealed record RecordEntry(DateTime At, List<string> Lines)
{
    /// <summary>What its first line says behind the time.</summary>
    internal string What => Lines[0][RecordContent.TimeInLines.Length..].TrimStart();
}

/// <summary>What a file of the record holds, line by line and unchanged.</summary>
internal sealed class RecordContent
{
    internal const string TimeInLines = "yyyy-MM-dd HH:mm:ss.fff";

    private RecordContent(IReadOnlyList<string> lines)
    {
        Lines = lines;
        var header = new List<string>();
        var entries = new List<RecordEntry>();
        foreach (string line in lines)
        {
            if (TimeOf(line) is { } at)
            {
                entries.Add(new RecordEntry(at, [line]));
            }
            else
            {
                (entries.Count > 0 ? entries[^1].Lines : header).Add(line);
            }
        }

        Header = header;
        Entries = entries;
    }

    internal IReadOnlyList<string> Lines { get; }

    /// <summary>The lines before the first one with a time.</summary>
    internal IReadOnlyList<string> Header { get; }

    internal IReadOnlyList<RecordEntry> Entries { get; }

    internal DateTime? LastAt => Entries.Count > 0 ? Entries[^1].At : null;

    internal static RecordContent Of(byte[] content)
    {
        string[] lines = Encoding.UTF8.GetString(content).TrimStart('\uFEFF').Split('\n');

        // What is behind the last line end is only half written, or was cut by a crash.
        return new RecordContent(
            [.. lines[..^1].Select(line => line.EndsWith('\r') ? line[..^1] : line)]);
    }

    private static DateTime? TimeOf(string line) =>
        line.Length >= TimeInLines.Length &&
        (line.Length == TimeInLines.Length || line[TimeInLines.Length] == ' ') &&
        DateTime.TryParseExact(
            line.AsSpan(0, TimeInLines.Length),
            TimeInLines,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime at)
            ? at
            : null;
}

/// <summary>
/// The text of the file a person gives away: the last trouble, and the ten minutes up to the last line
/// of the record. The service has cleaned every line, so none is changed here.
/// </summary>
internal static class RecordCopy
{
    /// <summary>
    /// In the last line of every file of a trouble that the service has closed. The words around it are
    /// the service's own affair.
    /// </summary>
    private const string Closing = "end of this file:";

    // These lines are the service's words too. It writes the first one each time the record begins.
    private const string Recording = "host    recording";
    private const string ServiceEnded = "host    service ended";
    private const string AnyOrder = "order   ";
    private const string RecordOff = "order   record off";
    private const string AnyAnswer = "answer  ";
    private const string NotTaken = "answer  not taken";
    private const string LeftOut = "..... lines left out here .....";
    private const string TimeToTheSecond = "yyyy-MM-dd HH:mm:ss";
    private const int MostOfTheRecord = 2 * 1024 * 1024;
    private const int MostGaps = 5;

    private static readonly TimeSpan AfterTrouble = TimeSpan.FromMinutes(5);

    /// <summary>The service writes the last line a moment after the five minutes.</summary>
    private static readonly TimeSpan ClosedAtTheLatest = AfterTrouble + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LastPart = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShortestGap = TimeSpan.FromSeconds(1);

    /// <summary>By so much at most, the time of a line can be before that of the line above it.</summary>
    private static readonly TimeSpan StepBack = TimeSpan.FromSeconds(5);

    /// <param name="now">The local time.</param>
    /// <param name="app">The version of this app.</param>
    /// <param name="troubles">The files of troubles, oldest first.</param>
    /// <param name="trouble">What the last of them holds, or null without any.</param>
    /// <param name="records">The record files, oldest first.</param>
    /// <param name="read">Reads one of them. Null when it is gone.</param>
    internal static (string Copy, DateTime? GrowsUntil) Make(
        DateTimeOffset now,
        AppVersion app,
        IReadOnlyList<RecordFile> troubles,
        RecordContent? trouble,
        IReadOnlyList<RecordFile> records,
        Func<RecordFile, RecordContent?> read)
    {
        RecordFile? last = trouble is null ? null : troubles[^1];
        var contents = new Dictionary<RecordFile, RecordContent?>();

        // Read only to look for gaps. These do not come into the copy.
        var lookedInto = new Dictionary<RecordFile, RecordContent?>();

        // From the end of what was recorded and not from now, so that the minutes before a crash or
        // before it was switched off are there too.
        DateTime? end = null;
        for (int index = records.Count - 1; index >= 0 && end is null; index--)
        {
            end = ContentOf(records[index])?.LastAt;
        }

        if (trouble?.LastAt is { } endOfTrouble && (end is null || endOfTrouble > end))
        {
            end = endOfTrouble;
        }

        (DateTime From, DateTime To)? tenMinutes = end is { } to ? (to - LastPart, to) : null;

        // By the time and not by the closing line: a file is also closed early.
        (DateTime From, DateTime To)? afterwards = null;
        if (trouble is not null && last is not null)
        {
            DateTime over = last.At + AfterTrouble;
            DateTime reached = trouble.LastAt ?? last.At;
            afterwards = reached < over ? (reached, over) : null;
        }

        List<Block> partTwo = Blocks();
        var copy = new StringBuilder();
        Add("BladeControl saved record, format 1. Made by the app from the service's own files. " +
            "Read it before you share it.");
        Add($"saved {now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}  |  app {app.Whole}");
        DateTime? growsUntil = null;
        if (trouble is null || last is null)
        {
            Add("1: no trouble in the record");
        }
        else
        {
            DateTime over = last.At + AfterTrouble;
            bool isClosed = trouble.Lines.Count > 0 &&
                trouble.Lines[^1].Contains(Closing, StringComparison.Ordinal);
            TimeSpan since = now.DateTime - last.At;
            bool isGrowing = !isClosed && since >= TimeSpan.Zero && since < ClosedAtTheLatest;

            // By the time alone: one that was closed early does not grow, but the record files do. And one
            // that only waits for its last line has its five minutes behind it.
            growsUntil = since >= TimeSpan.Zero && since < AfterTrouble ? over : null;
            Add($"1: {last.Name}, " + (isClosed
                ? "whole"
                : isGrowing
                    ? $"still growing, its 5 minutes end at {over.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}"
                    : "cut off: its last line is missing, so the service, Windows or the disk stopped there"));
        }

        Add("2: " + (tenMinutes is { } part
            ? (afterwards is null ? string.Empty : "what the record files have after 1, and ") +
                $"the 10 minutes up to the last line of the record, {Span(part)}" +
                (trouble is null ? string.Empty : ", without the lines that stand in 1")
            : "no line with a time in the record files"));
        DateTime[] times = [.. partTwo.SelectMany(block => block.Entries).Select(item => item.Entry.At)];
        Add("lines under 2: " + (times.Length > 0 ? $"from {Span((times.Min(), times.Max()))}" : "none"));
        List<(DateTime From, DateTime To, string Why)> gaps = Gaps();
        if (gaps.Count > MostGaps)
        {
            Add($"older gaps not named: {(gaps.Count - MostGaps).ToString(CultureInfo.InvariantCulture)}");
        }

        foreach ((DateTime from, DateTime until, string why) in gaps.TakeLast(MostGaps))
        {
            Add($"nothing recorded from {Span((from, until))}: {why}");
        }

        if (troubles.Count > 1)
        {
            Add("more trouble in the record: " +
                string.Join(", ", troubles.SkipLast(1).Reverse().Select(file => file.Name)));
        }

        Add(string.Empty);
        if (trouble is not null && last is not null)
        {
            Add(Heading($"1: {last.Name}"));
            AddAll(trouble.Lines);
            Add(string.Empty);
        }

        foreach (Block block in partTwo)
        {
            if (block.Content is not { } content)
            {
                Add($"{block.Name}: gone while this was saved");
                Add(string.Empty);
                continue;
            }

            Add(Heading($"2: {block.Name}"));
            AddAll(content.Header);
            if (block.TooMany > 0)
            {
                Add($"..... {block.TooMany.ToString(CultureInfo.InvariantCulture)} lines left out here, " +
                    "the file would get too large .....");
            }

            foreach ((RecordEntry entry, bool isAfterGap) in block.Entries)
            {
                if (isAfterGap)
                {
                    Add(LeftOut);
                }

                AddAll(entry.Lines);
            }

            Add(string.Empty);
        }

        // Proof that nothing behind it is missing.
        Add(Heading("end"));
        return (copy.ToString(), growsUntil);

        void Add(string line) => copy.Append(line).Append("\r\n");

        void AddAll(IEnumerable<string> lines)
        {
            foreach (string line in lines)
            {
                Add(line);
            }
        }

        RecordContent? ContentOf(RecordFile file)
        {
            if (!contents.TryGetValue(file, out RecordContent? content))
            {
                content = read(file);
                contents.Add(file, content);
            }

            return content;
        }

        List<Block> Blocks()
        {
            HashSet<string> known =
                [.. (trouble?.Entries ?? []).Select(entry => entry.Lines[0])];
            var blocks = new List<Block>();

            // What was read above to find the end belongs to it as well: a start that has not written
            // anything yet, or a file that was gone.
            RecordFile[] needed =
            [
                .. records.Where((file, index) =>
                    contents.ContainsKey(file) || Touches(index, tenMinutes) || Touches(index, afterwards))
            ];
            foreach (RecordFile file in needed)
            {
                RecordContent? content = ContentOf(file);
                var block = new Block(file.Name, content);
                bool isInside = content is null || content.Entries.Count == 0;
                bool isAfterGap = false;
                foreach (RecordEntry entry in content?.Entries ?? [])
                {
                    if (!IsIn(entry, tenMinutes) && !IsIn(entry, afterwards))
                    {
                        isAfterGap = block.Entries.Count > 0;
                        continue;
                    }

                    isInside = true;
                    if (!known.Contains(entry.Lines[0]))
                    {
                        block.Entries.Add((entry, isAfterGap));
                        isAfterGap = false;
                    }
                }

                if (isInside)
                {
                    blocks.Add(block);
                }
            }

            Shorten(blocks);
            return blocks;
        }

        // Every time in which the record was not on and that touches the time of 2, oldest first.
        List<(DateTime From, DateTime To, string Why)> Gaps()
        {
            var found = new List<(DateTime From, DateTime To, string Why)>();
            bool goesOn = false;
            for (int file = 0; file < records.Count; file++)
            {
                if (!goesOn && !contents.ContainsKey(records[file]))
                {
                    continue;
                }

                RecordContent? content = LookInto(records[file]);
                for (int index = 0; index < (content?.Entries.Count ?? 0); index++)
                {
                    RecordEntry entry = content!.Entries[index];
                    if (entry.What == Recording &&
                        (entry.At >= tenMinutes?.From || entry.At >= afterwards?.From) &&
                        GapBefore(file, index) is { } gap &&
                        (Meets(gap.From, gap.To, tenMinutes) || Meets(gap.From, gap.To, afterwards)))
                    {
                        found.Add(gap);
                    }
                }

                // A gap that lasts longer than the five minutes ends in a file that has no line in 2.
                goesOn = afterwards is { } time && content is not null && !(content.LastAt >= time.To);
            }

            return found;
        }

        // Null when there is none, or when the last line before it is not known.
        (DateTime From, DateTime To, string Why)? GapBefore(int file, int index)
        {
            IReadOnlyList<RecordEntry> entries = LookInto(records[file])!.Entries;
            DateTime began = entries[index].At;
            DateTime until = entries
                .Skip(index + 1)
                .TakeWhile(entry => entry.What != Recording)
                .Select(entry => entry.At)
                .Where(at => (began - at).Duration() <= StepBack)
                .Append(began)
                .Min();
            RecordEntry? lastLine = null;
            DateTime from = default;
            bool isOff = false;
            bool isRefused = false;
            foreach (RecordEntry? entry in LinesBefore(file, index))
            {
                if (entry is null)
                {
                    return null;
                }

                lastLine ??= entry;
                if (entry.At > from && (lastLine.At - entry.At).Duration() <= StepBack)
                {
                    from = entry.At;
                }

                // The one right after an order is the last to be seen here, and belongs to it.
                if (entry.What.StartsWith(AnyAnswer, StringComparison.Ordinal))
                {
                    isRefused = entry.What.StartsWith(NotTaken, StringComparison.Ordinal);
                }

                if (entry.What.StartsWith(AnyOrder, StringComparison.Ordinal))
                {
                    // A refused "off" changed nothing, so the order before it counts.
                    if (isRefused && entry.What.StartsWith(RecordOff, StringComparison.Ordinal))
                    {
                        isRefused = false;
                        continue;
                    }

                    isOff = entry.What.StartsWith(RecordOff, StringComparison.Ordinal);
                    break;
                }

                // An order before that says nothing of this gap.
                if (entry.What == Recording)
                {
                    break;
                }
            }

            // With lines of the trouble in between, the record file that had them too is gone.
            if (lastLine is null ||
                until - from < ShortestGap ||
                (trouble?.Entries ?? []).Any(entry =>
                    entry.At > from + StepBack &&
                    entry.At < until &&
                    !entry.What.Contains(Closing, StringComparison.Ordinal)))
            {
                return null;
            }

            return (from, until, isOff
                ? "the record was off"
                : lastLine.What == ServiceEnded
                    ? "the service had ended"
                    : "the record breaks off there");
        }

        // From the newest to the oldest, also those in the files before. Null stands for a file that is gone.
        IEnumerable<RecordEntry?> LinesBefore(int file, int index)
        {
            RecordContent? content = LookInto(records[file]);
            while (content is not null)
            {
                for (index--; index >= 0; index--)
                {
                    yield return content.Entries[index];
                }

                if (file == 0)
                {
                    yield break;
                }

                file--;
                content = LookInto(records[file]);
                index = content?.Entries.Count ?? 0;
            }

            yield return null;
        }

        RecordContent? LookInto(RecordFile file)
        {
            if (!contents.TryGetValue(file, out RecordContent? content) &&
                !lookedInto.TryGetValue(file, out content))
            {
                try
                {
                    content = read(file);
                }
                catch (Exception exception) when (exception is IOException or
                    UnauthorizedAccessException or
                    SecurityException)
                {
                    // It would only explain a gap, so the copy does without it as if it were gone.
                    content = null;
                }

                lookedInto.Add(file, content);
            }

            return content;
        }

        // Its lines go up to the time in the name of the next one.
        bool Touches(int index, (DateTime From, DateTime To)? time) =>
            time is { } wanted &&
            records[index].At <= wanted.To &&
            (index == records.Count - 1 || records[index + 1].At >= wanted.From);
    }

    /// <summary>The oldest lines go until the rest is small enough. The header of each file stays.</summary>
    private static void Shorten(List<Block> blocks)
    {
        long size = blocks.Sum(block =>
            SizeOf(block.Content?.Header ?? []) + block.Entries.Sum(item => SizeOf(item.Entry.Lines)));
        foreach (Block block in blocks)
        {
            int count = 0;
            while (size > MostOfTheRecord && count < block.Entries.Count)
            {
                IReadOnlyList<string> lines = block.Entries[count].Entry.Lines;
                size -= SizeOf(lines);
                block.TooMany += lines.Count;
                count++;
            }

            if (count > 0)
            {
                block.Entries.RemoveRange(0, count);
                if (block.Entries.Count > 0)
                {
                    // The words above it say already that something is missing here.
                    block.Entries[0] = (block.Entries[0].Entry, false);
                }
            }
        }

        static long SizeOf(IReadOnlyList<string> lines) =>
            lines.Sum(line => (long)Encoding.UTF8.GetByteCount(line) + 2);
    }

    private static bool IsIn(RecordEntry entry, (DateTime From, DateTime To)? time) =>
        time is { } wanted && entry.At >= wanted.From && entry.At <= wanted.To;

    private static bool Meets(DateTime from, DateTime to, (DateTime From, DateTime To)? time) =>
        time is { } wanted && from <= wanted.To && to >= wanted.From;

    private static string Heading(string words) => $"########## {words} ##########";

    /// <summary>The day stands at the end too when it is another one.</summary>
    private static string Span((DateTime From, DateTime To) time) =>
        $"{time.From.ToString(TimeToTheSecond, CultureInfo.InvariantCulture)} to " +
        time.To.ToString(
            time.From.Date == time.To.Date ? "HH:mm:ss" : TimeToTheSecond,
            CultureInfo.InvariantCulture);

    /// <summary>What one record file gives to the copy. Without a content it is gone.</summary>
    private sealed class Block(string name, RecordContent? content)
    {
        internal string Name { get; } = name;

        internal RecordContent? Content { get; } = content;

        internal List<(RecordEntry Entry, bool IsAfterGap)> Entries { get; } = [];

        /// <summary>How many of its lines were too many.</summary>
        internal int TooMany { get; set; }
    }
}
