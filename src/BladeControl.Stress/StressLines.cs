using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BladeControl.Stress;

/// <summary>What the child says first.</summary>
/// <param name="Version">Its build, commit included.</param>
/// <param name="NeverHere">What this laptop can never have load on. Both needs both.</param>
public sealed record StressHello(string Version, IReadOnlyList<StressNever> NeverHere);

/// <param name="Load">The processor or the graphics card.</param>
/// <param name="Reason">Why not.</param>
public sealed record StressNever(StressLoadKind Load, StressRefusal Reason);

/// <summary>What the owner orders with "go".</summary>
internal sealed record StressOrder(StressRequest Request, bool DryRun);

/// <summary>One line of the owner that was understood.</summary>
internal abstract record OwnerWord
{
    internal sealed record Go(StressOrder Order) : OwnerWord;

    internal sealed record Beat : OwnerWord;

    internal sealed record Stop(StressStopRequest Why) : OwnerWord;
}

/// <summary>One line of the child that was understood.</summary>
internal abstract record ChildWord
{
    internal sealed record Hello(int Protocol, StressHello Said) : ChildWord;

    internal sealed record State(StressState Said) : ChildWord;

    internal sealed record Refused(StressRefused Said) : ChildWord;

    internal sealed record Ended(StressEnded Said) : ChildWord;
}

/// <summary>The lines between the child process and its owner, one JSON object each.</summary>
/// <remarks>
/// The words are those of the enums, letter for letter. Fields that are not known are ignored. A
/// line that is not understood is read as null.
/// </remarks>
internal static class StressLines
{
    internal const int Protocol = 1;

    /// <summary>In characters, without the end of the line.</summary>
    internal const int LongestLine = 4096;

    /// <summary>One character can become six in JSON, and the line has to stay short enough.</summary>
    private const int LongestDetail = 500;

    internal static UTF8Encoding Encoding { get; } = new(false, true);

    internal static string Go(StressRequest request, bool dryRun) => Line(new JsonObject
    {
        ["type"] = "go",
        ["load"] = request.Load.ToString(),
        ["seconds"] = (int)request.Duration.TotalSeconds,
        ["strength"] = request.Strength,
        ["dryRun"] = dryRun
    });

    internal static string Beat() => Line(new JsonObject { ["type"] = "beat" });

    internal static string Stop(StressStopRequest why) => Line(new JsonObject
    {
        ["type"] = "stop",
        ["why"] = why.ToString()
    });

    internal static string Hello(StressHello hello)
    {
        var neverHere = new JsonArray();
        foreach (StressNever never in hello.NeverHere)
        {
            JsonNode item = new JsonObject
            {
                ["load"] = never.Load.ToString(),
                ["reason"] = never.Reason.ToString()
            };
            neverHere.Add(item);
        }

        return Line(new JsonObject
        {
            ["type"] = "hello",
            ["protocol"] = Protocol,
            ["version"] = hello.Version,
            ["neverHere"] = neverHere
        });
    }

    internal static string State(StressState state) => Line(new JsonObject
    {
        ["type"] = "state",
        ["phase"] = state.Phase.ToString(),
        ["strength"] = state.Strength,
        ["cpuStrength"] = state.CpuStrength,
        ["gpuStrength"] = state.GpuStrength,
        ["wantedStrength"] = state.WantedStrength,
        ["secondsLeft"] = state.SecondsLeft,
        ["heldBackBy"] = state.HeldBackBy?.ToString(),
        ["cpuCelsius"] = state.CpuCelsius,
        ["gpuCelsius"] = state.GpuCelsius
    });

    internal static string Refused(StressRefused refused) => Line(new JsonObject
    {
        ["type"] = "refused",
        ["reason"] = refused.Reason.ToString(),
        ["celsius"] = refused.Celsius,
        ["belowCelsius"] = refused.BelowCelsius,
        ["detail"] = Shorten(refused.Detail)
    });

    internal static string Ended(StressEnded ended) => Line(new JsonObject
    {
        ["type"] = "ended",
        ["reason"] = ended.Reason.ToString(),
        ["secondsRun"] = Math.Round(ended.Ran.TotalSeconds, 1),
        ["highestStrength"] = ended.HighestStrength,
        ["cpuHighest"] = ended.CpuHighest,
        ["gpuHighest"] = ended.GpuHighest,
        ["limitCelsius"] = ended.LimitCelsius,
        ["loadGone"] = ended.LoadGone,
        ["detail"] = Shorten(ended.Detail)
    });

    internal static OwnerWord? ReadOwner(string text)
    {
        if (Parse(text) is not { } line)
        {
            return null;
        }

        switch (TextOf(line, "type"))
        {
            case "go":
                return ReadOrder(line) is { } order ? new OwnerWord.Go(order) : null;
            case "beat":
                return new OwnerWord.Beat();
            case "stop":
                return WordOf<StressStopRequest>(line, "why") is { } why
                    ? new OwnerWord.Stop(why)
                    : null;
            default:
                return null;
        }
    }

    internal static ChildWord? ReadChild(string text)
    {
        if (Parse(text) is not { } line)
        {
            return null;
        }

        switch (TextOf(line, "type"))
        {
            case "hello":
                return ReadHello(line);
            case "state":
                return ReadState(line);
            case "refused":
                return WordOf<StressRefusal>(line, "reason") is { } reason
                    ? new ChildWord.Refused(new StressRefused(
                        reason,
                        TextOf(line, "detail"),
                        NumberOf(line, "celsius"),
                        NumberOf(line, "belowCelsius")))
                    : null;
            case "ended":
                return ReadEnded(line);
            default:
                return null;
        }
    }

    /// <summary>Reads one line, or returns null when no more comes.</summary>
    /// <remarks>A last line without an end was cut off, and counts as nothing.</remarks>
    /// <exception cref="FormatException">The line is longer than any may be.</exception>
    internal static string? ReadLine(TextReader reader)
    {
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

    private static string Line(JsonObject line) => line.ToJsonString();

    private static string? Shorten(string? detail) =>
        detail is { Length: > LongestDetail } ? detail[..LongestDetail] : detail;

    private static StressOrder? ReadOrder(JsonElement line)
    {
        if (WordOf<StressLoadKind>(line, "load") is not { } load ||
            WholeOf(line, "seconds") is not { } seconds ||
            WholeOf(line, "strength") is not { } strength ||
            YesOrNoOf(line, "dryRun") is not { } dryRun)
        {
            return null;
        }

        try
        {
            return new StressOrder(
                new StressRequest(load, TimeSpan.FromSeconds(seconds), strength),
                dryRun);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static ChildWord.Hello? ReadHello(JsonElement line)
    {
        if (WholeOf(line, "protocol") is not { } protocol ||
            TextOf(line, "version") is not { } version ||
            !line.TryGetProperty("neverHere", out JsonElement list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var neverHere = new List<StressNever>();
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                WordOf<StressLoadKind>(item, "load") is not { } load ||
                WordOf<StressRefusal>(item, "reason") is not { } reason)
            {
                return null;
            }

            neverHere.Add(new StressNever(load, reason));
        }

        return new ChildWord.Hello(protocol, new StressHello(version, neverHere));
    }

    private static ChildWord.State? ReadState(JsonElement line)
    {
        if (WordOf<StressPhase>(line, "phase") is not { } phase ||
            WholeOf(line, "strength") is not { } strength ||
            WholeOf(line, "wantedStrength") is not { } wanted ||
            WholeOf(line, "secondsLeft") is not { } left)
        {
            return null;
        }

        return new ChildWord.State(new StressState(
            phase,
            strength,
            WholeOf(line, "cpuStrength"),
            WholeOf(line, "gpuStrength"),
            wanted,
            left,
            WordOf<StressHeldBackBy>(line, "heldBackBy"),
            NumberOf(line, "cpuCelsius"),
            NumberOf(line, "gpuCelsius")));
    }

    private static ChildWord.Ended? ReadEnded(JsonElement line)
    {
        if (WordOf<StressEndReason>(line, "reason") is not { } reason ||
            NumberOf(line, "secondsRun") is not { } seconds ||
            seconds is < 0 or > 100_000 ||
            WholeOf(line, "highestStrength") is not { } highest ||
            YesOrNoOf(line, "loadGone") is not { } loadGone)
        {
            return null;
        }

        return new ChildWord.Ended(new StressEnded(
            reason,
            TimeSpan.FromSeconds(seconds),
            highest,
            NumberOf(line, "cpuHighest"),
            NumberOf(line, "gpuHighest"),
            NumberOf(line, "limitCelsius"),
            loadGone,
            TextOf(line, "detail")));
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

    // Enum.Parse alone would also take numbers and lists.
    private static T? WordOf<T>(JsonElement line, string name)
        where T : struct, Enum =>
        TextOf(line, name) is { } text && Enum.GetNames<T>().Contains(text, StringComparer.Ordinal)
            ? Enum.Parse<T>(text)
            : null;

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
