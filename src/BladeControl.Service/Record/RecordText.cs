using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using static System.FormattableString;

namespace BladeControl.Service;

/// <summary>Makes the lines of the record.</summary>
/// <remarks>
/// <para>A line is made from chosen values and never from a whole object. Nothing that a program
/// sent gets in as text: any signed-in program may write to the pipe, and could forge lines or put
/// orders in for whoever reads the record.</para>
/// <para>Used by the writer's thread, apart from <see cref="Order"/> and <see cref="Minute"/>.</para>
/// </remarks>
internal class RecordText
{
    /// <summary>In characters, with the time and the number.</summary>
    internal const int LongestLine = 1000;

    /// <summary>
    /// In the last line of every event file that was closed, before the reason. The app looks for it:
    /// a file without it is still growing, or a crash cut it off.
    /// </summary>
    internal const string EndOfFile = "end of this file:";

    private const string Fixed = "Fixed";
    private const string Dynamic = "Dynamic";

    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly TimeZoneInfo _zone;
    private readonly Func<IEnumerable<string>> _computerNames;
    private Regex? _private;

    /// <param name="computerNames">
    /// Asked for the first line and not before. The laptop is opened without waiting for the answer.
    /// </param>
    internal RecordText(TimeZoneInfo zone, Func<IEnumerable<string>> computerNames)
    {
        _zone = zone;
        _computerNames = computerNames;
    }

    private Regex WhatIsPrivate()
    {
        string computers = string.Join('|', _computerNames()
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => name.Length)
            .Select(Regex.Escape));

        // A path without quotes has no visible end, so it goes up to the end of the text. The
        // others are the numbers by which one GPU, one device or one request can be told.
        return new Regex(
            @"(?<path>(?:\b[A-Za-z]:[\\/]|\\\\)[^'""|<>]*[^'""|<>\s])" +
            @"|(?<id>\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b)" +
            @"|(?<id>\b[0-9a-f]{4,8}:[0-9a-f]{2}:[0-9a-f]{2}\.[0-9a-f]\b)" +
            (computers.Length == 0
                ? string.Empty
                : $@"|(?<computer>(?<![\p{{L}}\p{{N}}])(?:{computers})(?![\p{{L}}\p{{N}}]))"),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static RecordText ForThisComputer() => new(TimeZoneInfo.Local, NamesOfThisComputer);

    private static List<string> NamesOfThisComputer()
    {
        var names = new List<string> { Environment.MachineName };
        try
        {
            // Asks Windows only, not the network. Longer than the first when that was shortened.
            names.Add(Dns.GetHostName());
        }
        catch (SocketException)
        {
            // The first one is known all the same.
        }

        return names;
    }

    /// <summary>The first lines of every file.</summary>
    /// <param name="about">The build, Windows, and since when both run.</param>
    internal string[] Header(string about, DateTimeOffset now) =>
    [
        "BladeControl record, format 1. One line per thing, oldest first.",
        Clean(Invariant($"{about}  |  times: clock of this PC, {Local(now):zzz}")),
        "C Celsius, W watts, % load, MHz clock, rpm = asked for, unless the line says measured. " +
            "\"-\" = the sensor gave nothing. #n = number of the event.",
        "order = asked by a person or program, razer = command to the laptop and its answer, " +
            "decide = what the service chose"
    ];

    /// <param name="kind">What the line is about, in one word.</param>
    /// <param name="number">The number of the event, when it is one.</param>
    internal string Line(DateTimeOffset at, string kind, string text, long? number = null)
    {
        string begin = Invariant($"{Local(at):yyyy-MM-dd HH:mm:ss.fff}  {kind,-8}");
        string end = number is null ? string.Empty : Invariant($" | #{number}");
        string middle = Clean(text);
        int room = LongestLine - begin.Length - end.Length;
        return begin + (middle.Length > room ? middle[..room] : middle) + end;
    }

    /// <summary>For the name of a file.</summary>
    internal string Stamp(DateTimeOffset at) => Invariant($"{Local(at):yyyy-MM-dd HHmmss}");

    internal string Minute(DateTimeOffset at) => Invariant($"{Local(at):yyyy-MM-dd HH:mm}");

    internal string TimeOfDay(DateTimeOffset at) => Invariant($"{Local(at):HH:mm:ss}");

    internal virtual (string Kind, string Text) Describe(RuntimeEvent item) => item switch
    {
        TelemetrySampleEvent sample => ("temp", Invariant(
            $"{Reading.From(sample.Sample)} | read {sample.AcquisitionDuration.TotalMilliseconds:F0} ms")),
        ProtocolExchangeEvent exchange => ("razer", Describe(exchange.Exchange)),
        ThermalDecisionEvent decision => ("decide", Invariant(
            $"{decision.Decision.Reason} | {decision.Decision.EffectiveTarget.Value} rpm")),
        SchedulerOverrunEvent overrun => ("slow", Invariant(
            $"a cycle was {overrun.Overrun.TotalMilliseconds:F0} ms late")),
        RazerWatchdogCheckEvent check => ("event", $"mode seen: {check.State}"),
        SessionStartedEvent started => (
            "event",
            $"{started.Message} Session {started.SessionId.ToString("N")[..8]}."),
        EmergencyHandoffEvent handoff => ("event", handoff.Message + (handoff.Succeeded
            ? " The laptop has the fans. Locked."
            : " It is not confirmed that the laptop has the fans. Locked.")),
        OwnershipLostEvent lost => ("event", $"{lost.Message} Locked."),
        _ => ("event", item.Message)
    };

    /// <summary>
    /// What an order asks for, or null when something in it is not one of the known values. It is
    /// put together from this program's own words, never from the ones that were sent.
    /// </summary>
    internal static string? Order(RuntimeIpcRequest request)
    {
        try
        {
            return request.Operation switch
            {
                RuntimeIpcOperation.StopThermalControl => "Stop",
                RuntimeIpcOperation.StartThermalControl =>
                    Read<StartThermalControlRequest>(request) is { Curve: "default" }
                        ? $"{Dynamic}, curve default"
                        : null,
                RuntimeIpcOperation.SetRecord => Read<SetRecordRequest>(request)?.On switch
                {
                    true => "record on",
                    false => "record off",
                    null => null
                },
                RuntimeIpcOperation.ApplyFanProfile => Read<ApplyFanProfileRequest>(request) switch
                {
                    { Mode: "Auto", Fan1Rpm: null, Fan2Rpm: null } => "Firmware",
                    { Mode: "Fixed", Fan1Rpm: { } fan1, Fan2Rpm: { } fan2 } =>
                        Invariant($"{Fixed} {fan1}/{fan2} rpm"),
                    _ => null
                },
                RuntimeIpcOperation.ApplyPerformanceProfile =>
                    Read<ApplyPerformanceProfileRequest>(request) switch
                    {
                        { Mode: "Balanced" } => "mode Balanced",
                        { Mode: "Silent" } => "mode Silent",
                        { Mode: "Custom" } custom when
                            PerformanceLevelPolicy.TryParseCpu(
                                custom.CpuLevel,
                                StringComparison.Ordinal,
                                out RazerCpuPerformanceLevel cpu,
                                out _) &&
                            PerformanceLevelPolicy.TryParseGpu(
                                custom.GpuLevel,
                                StringComparison.Ordinal,
                                out RazerGpuPerformanceLevel gpu,
                                out _) => $"mode Custom, CPU {cpu}, GPU {gpu}",
                        _ => null
                    },
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="order">What <see cref="Order"/> made.</param>
    internal static bool BeginsControl(string order) =>
        order.StartsWith(Fixed, StringComparison.Ordinal) ||
        order.StartsWith(Dynamic, StringComparison.Ordinal);

    internal static string Describe(PerformanceStateDto look) =>
        $"{Mode(look.Mode)}, CPU {look.CpuLevel}, GPU {look.GpuLevel}";

    internal static string Mode(RuntimeModeDto mode) => Mode(
        $"{mode.Zone1PerformanceMode} + {mode.Zone1FanMode}",
        $"{mode.Zone2PerformanceMode} + {mode.Zone2FanMode}");

    internal static string Mode(RuntimeRazerModeState mode) => Mode(
        $"{mode.Zone1PerformanceMode} + {mode.Zone1FanMode}",
        $"{mode.Zone2PerformanceMode} + {mode.Zone2FanMode}");

    /// <param name="mode">Null when there is nothing to say about it.</param>
    internal static string State(string state, string? mode, string? failure, string? emergency) =>
        $"{state}." +
        (mode is null ? string.Empty : $" {mode}.") +
        (failure is null ? string.Empty : $" Failure: {failure}") +
        (emergency is null ? string.Empty : $" Emergency: {emergency}");

    private static string Mode(string zone1, string zone2) => zone1 == zone2
        ? $"Both zones {zone1}"
        : $"Zone 1 {zone1}, zone 2 {zone2}";

    private static T? Read<T>(RuntimeIpcRequest request)
        where T : class =>
        request.Payload is { ValueKind: JsonValueKind.Object } payload
            ? payload.Deserialize<T>(Strict)
            : null;

    private DateTimeOffset Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone);

    /// <summary>One line, and nothing in it that tells whose computer it is.</summary>
    private string Clean(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (char sign in text)
        {
            plain.Append(
                char.GetUnicodeCategory(sign) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                    ? ' '
                    : sign);
        }

        _private ??= WhatIsPrivate();
        return _private.Replace(plain.ToString(), found =>
            found.Groups["path"].Success ? "<path>"
            : found.Groups["id"].Success ? "<id>"
            : "<computer>");
    }

    // --- Commands to the laptop ----------------------------------------------------------------

    internal static string Describe(RazerExchangeTrace exchange)
    {
        ReadOnlySpan<byte> response = exchange.ResponseReport.Span;
        ReadOnlySpan<byte> sent = Arguments(exchange.RequestReport.Span);
        ReadOnlySpan<byte> got = Arguments(response);
        const byte success = 2;
        byte status = response.Length > 1 ? response[1] : success;
        string answer = exchange.HasResponse ? $"got {Hex(got)}" : "no answer";
        if (exchange.HasResponse)
        {
            string? wrong = WhatIsWrongWithTheAnswer(exchange);
            if (wrong is not null)
            {
                // An answer of another class can hold the serial number, so its bytes stay out.
                answer = response.Length <= 8
                    ? wrong
                    : wrong + Invariant($" ({response[7]:X2}{response[8]:X2})") +
                        (response[7] == exchange.CommandClass ? $", {answer}" : string.Empty);
            }

            if (wrong is not null || status != success)
            {
                // Its bytes are no values for what was asked here.
                got = [];
            }
            else if (AskedAbout(exchange.CommandId) is { } what &&
                sent.Length > 1 && got.Length > 1 && got[1] != sent[1])
            {
                answer = $"answer for another {what}, {answer}";
                got = [];
            }
        }

        return Invariant($"{exchange.CombinedCommand:X4} {Words(exchange.CommandId, sent, got)}") +
            $" | sent {Hex(sent)} | {answer}" +
            (status == success ? string.Empty : Invariant($", status {status:X2}"));
    }

    /// <summary>Why the client does not take it for an answer to its request, or null.</summary>
    private static string? WhatIsWrongWithTheAnswer(RazerExchangeTrace exchange)
    {
        if (exchange.AnswersAnotherRequest)
        {
            return "answer to another request";
        }

        if (exchange.IsDamaged)
        {
            return "damaged answer";
        }

        ReadOnlySpan<byte> response = exchange.ResponseReport.Span;
        if (response[2] != exchange.TransactionId)
        {
            // Only 0x00 is left here.
            return "answer without a number";
        }

        if (response[7] != exchange.CommandClass || response[8] != exchange.CommandId)
        {
            return "answer to another command";
        }

        // How many packets are still to come. The client never asks for more than one.
        return response[3] != 0 || response[4] != 0 ? "part of a longer answer" : null;
    }

    /// <summary>The bytes that carry the values. The rest of a report is the same every time.</summary>
    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> report)
    {
        const int sizeAt = 6;
        const int argumentsAt = 9;
        return report.Length > argumentsAt
            ? report.Slice(argumentsAt, Math.Min(report[sizeAt], report.Length - argumentsAt))
            : [];
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => bytes.IsEmpty
        ? "nothing"
        : BitConverter.ToString(bytes.ToArray()).Replace('-', ' ');

    /// <summary>What the second byte of a question names, or null when it is no question.</summary>
    private static string? AskedAbout(byte command) => command switch
    {
        0x81 or 0x88 => "fan",
        0x82 => "zone",
        0x87 => "chip",
        _ => null
    };

    private static string Words(byte command, ReadOnlySpan<byte> sent, ReadOnlySpan<byte> got)
    {
        if (sent.Length < 3)
        {
            return "command";
        }

        int zone = sent[1];
        return command switch
        {
            0x01 => Invariant($"set fan {zone} to {sent[2] * 100} rpm"),
            0x02 when sent.Length > 3 => Invariant($"set zone {zone} to {Mode(sent)}"),
            0x07 => $"set {Chip(sent[1])} level {Level(sent[2])}",
            0x81 => Invariant($"ask fan {zone}") +
                (got.Length > 2 ? Invariant($": {got[2] * 100} rpm") : string.Empty),
            0x82 => Invariant($"ask zone {zone}") +
                (got.Length > 3 ? $": {Mode(got)}" : string.Empty),
            0x87 => $"ask {Chip(sent[1])} level" +
                (got.Length > 2 ? $": {Level(got[2])}" : string.Empty),
            0x88 => Invariant($"ask measured speed of fan {zone}") +
                (got.Length > 2 ? $": {Measured(got[2] * 100)}" : string.Empty),
            _ => "command"
        };
    }

    /// <remarks>An answer without a value reads as 0 too, so 0 does not say that the fan stands.</remarks>
    private static string Measured(int rpm) => rpm == 0
        ? "0 rpm or no value"
        : Invariant($"{rpm} rpm");

    private static string Mode(ReadOnlySpan<byte> arguments)
    {
        string performance = arguments[2] switch
        {
            0x00 => "Balanced",
            0x04 => "Custom",
            0x05 => "Silent",
            byte other => Unknown(other)
        };
        string fan = arguments[3] switch
        {
            0x00 => "Auto",
            0x01 => "Manual",
            byte other => Unknown(other)
        };
        return $"{performance} + {fan}";
    }

    private static string Chip(byte cluster) => cluster switch
    {
        1 => "CPU",
        2 => "GPU",
        _ => Unknown(cluster)
    };

    private static string Level(byte level) => level switch
    {
        0 => "Low",
        1 => "Medium",
        2 => "High",
        3 => "Boost",
        4 => "Overclock",
        _ => Unknown(level)
    };

    private static string Unknown(byte value) => Invariant($"unknown {value:X2}");

    // --- Temperatures --------------------------------------------------------------------------

    /// <summary>The numbers of one reading, whichever way it came.</summary>
    internal sealed record Reading(
        double? Cpu,
        double? Core,
        double? CpuPower,
        double? CpuLoad,
        double? CpuClock,
        double? Gpu,
        double? GpuPower,
        double? GpuLoad)
    {
        internal static Reading From(ThermalTelemetrySample sample) => new(
            Value(sample.CpuPackageTemperatureCelsius),
            Value(sample.CpuCoreMaxTemperatureCelsius),
            Value(sample.CpuPackagePowerWatts),
            Value(sample.CpuTotalLoadPercent),
            Value(sample.CpuClockMegahertz),
            Value(sample.GpuTemperatureCelsius),
            Value(sample.GpuPowerWatts),
            Value(sample.GpuUtilizationPercent));

        internal static Reading From(ThermalTelemetrySampleDto sample) => new(
            Value(sample.CpuPackageTemperatureCelsius),
            Value(sample.CpuCoreMaxTemperatureCelsius),
            Value(sample.CpuPackagePowerWatts),
            Value(sample.CpuTotalLoadPercent),
            Value(sample.CpuClockMegahertz),
            Value(sample.GpuTemperatureCelsius),
            Value(sample.GpuPowerWatts),
            Value(sample.GpuUtilizationPercent));

        public override string ToString() =>
            $"CPU {Number(Cpu, "F1")} C core {Number(Core, "F1")} C {Number(CpuPower)} W " +
            $"{Number(CpuLoad)} % {Number(CpuClock)} MHz | " +
            $"GPU {Number(Gpu, "F1")} C {Number(GpuPower)} W {Number(GpuLoad)} %";

        private static double? Value(TelemetryMetric<double> metric) =>
            metric.IsValid ? metric.Value : null;

        private static double? Value(TelemetryMetricDto<double> metric) =>
            metric.IsValid ? metric.Value : null;

        private static string Number(double? value, string format = "F0") =>
            value?.ToString(format, CultureInfo.InvariantCulture) ?? "-";
    }
}
