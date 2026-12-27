using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BladeControl.UI.Stress;

/// <summary>The lines between the app and the program that makes the load, one JSON object each.</summary>
/// <remarks>
/// The other side is <c>src/BladeControl.Stress/StressLines.cs</c>. Its words stay text here, also those
/// that this app does not know, and fields that are not known are ignored.
/// </remarks>
public static class StressLines
{
    /// <summary>In characters, without the end of the line.</summary>
    public const int LongestLine = 4096;

    /// <summary>For one program. A test of ten minutes has a few thousand at most.</summary>
    public const int MostLines = 10_000;

    private const double MostSeconds = 100_000;

    public static UTF8Encoding Encoding { get; } = new(false, true);

    /// <returns>One line, without its end.</returns>
    public static string Write(StressOrder order)
    {
        JsonObject line = order switch
        {
            StressGo go => new JsonObject
            {
                ["type"] = "go",
                ["load"] = go.Load,
                ["seconds"] = go.Seconds,
                ["strength"] = go.Strength,
                ["dryRun"] = go.DryRun
            },
            StressBeat => new JsonObject { ["type"] = "beat" },
            StressStop stop => new JsonObject { ["type"] = "stop", ["why"] = stop.Why },
            _ => throw new ArgumentOutOfRangeException(nameof(order))
        };
        return line.ToJsonString();
    }

    /// <returns>Null for a line that is not understood.</returns>
    public static StressMessage? Read(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (Parse(line) is not { } said)
        {
            return null;
        }

        return TextOf(said, "type") switch
        {
            "hello" => ReadHello(said),
            "refused" => ReadRefused(said),
            "state" => ReadState(said),
            "ended" => ReadEnded(said),
            _ => null
        };
    }

    /// <summary>Reads one line, or returns null when no more comes.</summary>
    /// <remarks>A last line without an end was cut off, and counts as nothing.</remarks>
    /// <exception cref="FormatException">The line is longer than any may be.</exception>
    public static string? ReadLine(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var line = new StringBuilder();
        while (true)
        {
            int read = reader.Read();
            if (read < 0)
            {
                return null;
            }

            if (read == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length >= LongestLine)
            {
                throw new FormatException("The line is too long.");
            }

            _ = line.Append((char)read);
        }
    }

    /// <summary>Hands on every message up to the last word of a test.</summary>
    /// <returns>
    /// Null after that last word. Otherwise why it stopped before: the program is gone or broken, and has
    /// to be ended.
    /// </returns>
    public static string? Listen(TextReader output, Action<StressMessage> say)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(say);
        for (int count = 0; count < MostLines; count++)
        {
            string? line;
            try
            {
                line = ReadLine(output);
            }
            catch (FormatException)
            {
                return "A line was too long.";
            }

            if (line is null)
            {
                return "The output ended.";
            }

            // Both programs are of one version, so this can only be a fault.
            if (Read(line) is not { } message)
            {
                return "A line was not understood.";
            }

            say(message);
            if (message is StressRefused or StressEnded)
            {
                return null;
            }
        }

        return "There were too many lines.";
    }

    private static StressHello? ReadHello(JsonElement line)
    {
        if (WholeOf(line, "protocol") is not { } protocol ||
            TextOf(line, "version") is not { } version ||
            !line.TryGetProperty("neverHere", out JsonElement list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var neverHere = new List<StressNeverHere>();
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                TextOf(item, "load") is not { } load ||
                TextOf(item, "reason") is not { } reason)
            {
                return null;
            }

            neverHere.Add(new StressNeverHere(load, reason));
        }

        return new StressHello(protocol, version, neverHere);
    }

    private static StressRefused? ReadRefused(JsonElement line) =>
        TextOf(line, "reason") is { } reason
            ? new StressRefused(
                reason,
                NumberOf(line, "celsius"),
                NumberOf(line, "belowCelsius"),
                TextOf(line, "detail"))
            : null;

    private static StressState? ReadState(JsonElement line)
    {
        if (TextOf(line, "phase") is not { } phase ||
            WholeOf(line, "strength") is not { } strength ||
            WholeOf(line, "wantedStrength") is not { } wanted ||
            WholeOf(line, "secondsLeft") is not { } left)
        {
            return null;
        }

        return new StressState(
            phase,
            strength,
            WholeOf(line, "cpuStrength"),
            WholeOf(line, "gpuStrength"),
            wanted,
            left,
            TextOf(line, "heldBackBy"),
            NumberOf(line, "cpuCelsius"),
            NumberOf(line, "gpuCelsius"));
    }

    private static StressEnded? ReadEnded(JsonElement line)
    {
        // The seconds come with a part behind the point.
        if (TextOf(line, "reason") is not { } reason ||
            NumberOf(line, "secondsRun") is not { } seconds ||
            seconds is < 0 or > MostSeconds ||
            WholeOf(line, "highestStrength") is not { } highest ||
            YesOrNoOf(line, "loadGone") is not { } loadGone)
        {
            return null;
        }

        return new StressEnded(
            reason,
            (int)Math.Round(seconds),
            highest,
            NumberOf(line, "cpuHighest"),
            NumberOf(line, "gpuHighest"),
            NumberOf(line, "limitCelsius"),
            loadGone,
            TextOf(line, "detail"));
    }

    private static JsonElement? Parse(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TextOf(JsonElement line, string name) =>
        line.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? WholeOf(JsonElement line, string name) =>
        line.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int number)
            ? number
            : null;

    private static double? NumberOf(JsonElement line, string name) =>
        line.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out double number)
            ? number
            : null;

    private static bool? YesOrNoOf(JsonElement line, string name)
    {
        if (!line.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}
