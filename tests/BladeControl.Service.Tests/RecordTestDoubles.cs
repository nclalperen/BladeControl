using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using BladeControl.Telemetry;
using BladeControl.Thermal;
using Microsoft.Extensions.Logging;

namespace BladeControl.Service.Tests;

/// <summary>A disk in memory that can hang, refuse and be full.</summary>
internal sealed class MadeUpDisk : IRecordDisk
{
    private readonly object _sync = new();
    private readonly SortedDictionary<string, Stored> _files = new(StringComparer.Ordinal);
    private readonly List<string> _log = [];
    private readonly ManualResetEventSlim _answers = new(true);

    internal long Free { get; set; } = 1_000_000_000_000;

    /// <summary>Thrown by every check of the folder.</summary>
    internal Exception? Refusal { get; set; }

    /// <summary>Thrown by every write.</summary>
    internal Exception? WriteError { get; set; }

    /// <summary>Names that somebody else holds open.</summary>
    internal HashSet<string> Held { get; } = [];

    /// <summary>Set while somebody waits for the disk.</summary>
    internal ManualResetEventSlim IsWaitedFor { get; } = new(false);

    /// <summary>What was done, in order: "create", "write", "press" or "delete" and a name.</summary>
    internal string[] Log
    {
        get
        {
            lock (_sync)
            {
                return [.. _log];
            }
        }
    }

    internal void Hang() => _answers.Reset();

    internal void Answer() => _answers.Set();

    internal bool WaitForAnAnswer(TimeSpan patience) => _answers.Wait(patience);

    internal void Put(string name, long length)
    {
        lock (_sync)
        {
            _files[name] = new Stored { ExtraLength = length };
        }
    }

    internal string[] Names(string begin = "")
    {
        lock (_sync)
        {
            return [.. _files.Keys.Where(name => name.StartsWith(begin, StringComparison.Ordinal))];
        }
    }

    internal string Text(string name, bool onlyPressed = false)
    {
        lock (_sync)
        {
            Stored file = _files[name];
            return Encoding.UTF8.GetString(
                file.Bytes.GetBuffer(),
                0,
                (int)(onlyPressed ? file.Pressed : file.Bytes.Length));
        }
    }

    /// <summary>Everything in the files of one kind.</summary>
    internal string All(string begin = "record ", bool onlyPressed = false) =>
        string.Concat(Names(begin).Select(name => Text(name, onlyPressed)));

    public void Prepare()
    {
        Wait();
        if (Refusal is { } refusal)
        {
            throw refusal;
        }
    }

    public long FreeBytes() => Free;

    public IReadOnlyList<(string Name, long Length)> Files()
    {
        lock (_sync)
        {
            return [.. _files.Select(file => (file.Key, file.Value.Length))];
        }
    }

    public IRecordFile Create(string name)
    {
        Wait();
        lock (_sync)
        {
            _log.Add($"create {name}");
            var file = new Stored();
            _files.Add(name, file);
            return new Open(this, name, file);
        }
    }

    public IRecordFile GoOn(string name, long length)
    {
        Wait();
        lock (_sync)
        {
            Stored file = _files[name];
            file.Bytes.SetLength(length);
            return new Open(this, name, file);
        }
    }

    public void Delete(string name)
    {
        lock (_sync)
        {
            if (Held.Contains(name))
            {
                throw new IOException("held open");
            }

            _log.Add($"delete {name}");
            _files.Remove(name);
        }
    }

    private void Wait()
    {
        if (!_answers.IsSet)
        {
            IsWaitedFor.Set();
            _answers.Wait();
        }
    }

    private sealed class Stored
    {
        internal MemoryStream Bytes { get; } = new();

        internal long ExtraLength { get; init; }

        internal long Length => Bytes.Length + ExtraLength;

        internal long Pressed { get; set; }
    }

    private sealed class Open(MadeUpDisk disk, string name, Stored file) : IRecordFile
    {
        public void Write(ReadOnlySpan<byte> bytes)
        {
            disk.Wait();
            if (disk.WriteError is { } error)
            {
                throw error;
            }

            lock (disk._sync)
            {
                disk._log.Add($"write {name}");
                _ = file.Bytes.Seek(0, SeekOrigin.End);
                file.Bytes.Write(bytes);
            }
        }

        public void Press()
        {
            disk.Wait();
            lock (disk._sync)
            {
                disk._log.Add($"press {name}");
                file.Pressed = file.Bytes.Length;
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>The made-up clock of the runtime, for the record.</summary>
internal sealed class MadeUpTime(VirtualRuntimeClock clock) : TimeProvider
{
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => clock.UtcNow;

    /// <summary>Not 0 at the beginning, as on a real computer.</summary>
    public override long GetTimestamp() => (TimeSpan.FromHours(5) + clock.MonotonicNow).Ticks;
}

/// <summary>Remembers on which threads lines were made, and can fail.</summary>
internal sealed class WatchedText(Func<IEnumerable<string>>? computerNames = null)
    : RecordText(Zone, computerNames ?? (() => ["LAPTOP-OF-SOMEBODY"]))
{
    internal static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone(
        "three hours",
        TimeSpan.FromHours(3),
        "three hours",
        "three hours");

    private readonly HashSet<int> _threads = [];

    /// <summary>The number of an event whose text cannot be made.</summary>
    internal long? Unspeakable { get; init; }

    internal bool WasMadeOn(int thread)
    {
        lock (_threads)
        {
            return _threads.Contains(thread);
        }
    }

    internal override (string Kind, string Text) Describe(RuntimeEvent item)
    {
        lock (_threads)
        {
            _ = _threads.Add(Environment.CurrentManagedThreadId);
        }

        return item.Sequence == Unspeakable
            ? throw new InvalidOperationException("injected")
            : base.Describe(item);
    }
}

/// <summary>Counts the warnings, and can fail at each.</summary>
internal sealed class MadeUpLogger : ILogger
{
    internal int Warnings { get; private set; }

    internal bool Fails { get; init; }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Warnings++;
        if (Fails)
        {
            throw new InvalidOperationException("injected");
        }
    }
}

/// <summary>A program that asked, and whether it was closed.</summary>
internal sealed class MadeUpProgram(PipeSender which, Action? asked) : IAskingProgram
{
    private int _timesClosed;

    internal int TimesClosed => Volatile.Read(ref _timesClosed);

    public PipeSender Which()
    {
        ObjectDisposedException.ThrowIf(TimesClosed != 0, this);
        asked?.Invoke();
        return which;
    }

    public void Dispose() => _ = Interlocked.Increment(ref _timesClosed);
}

/// <summary>What an earlier start of the service has left behind.</summary>
internal sealed class SavedLock(string reason) : IEmergencyLock
{
    public string? Read() => reason;

    public void Save(string reason)
    {
    }
}

/// <summary>A runtime with made-up hardware, its dispatcher, and a record on a made-up disk.</summary>
internal sealed class RecordRig : IAsyncDisposable
{
    private long _number;

    /// <param name="laptop">
    /// A simulated laptop behind the real client. Without it <see cref="Hardware"/> stands for both,
    /// and its exchanges hold no bytes.
    /// </param>
    internal RecordRig(
        bool withRecord = true,
        bool wanted = true,
        int places = 4096,
        WatchedText? text = null,
        ILogger? logger = null,
        Action<bool>? store = null,
        IEmergencyLock? emergencyLock = null,
        TimeSpan clockChange = default,
        StatefulPerformanceTransport? laptop = null)
    {
        Clock.ClockChange = clockChange;
        Time = new MadeUpTime(Clock);
        Telemetry = new FakeRuntimeTelemetry(Clock);
        Text = text ?? new WatchedText();
        Runtime = new BladeRuntime(
            Telemetry,
            Telemetry,
            laptop is null
                ? Hardware
                : new RazerRuntimeHardwareController(new RazerClient(
                    laptop,
                    new SequentialTransactionIdSource(),
                    new RecordingFanObservationDelay())),
            new InProcessRuntimeOwnershipGate(),
            Clock,
            emergencyLock: emergencyLock);
        Record = new RuntimeRecord(
            Disk,
            Text,
            wanted,
            store ?? (_ => { }),
            "service 0.2.1-test+0123456789ab  |  Windows 10.0.22631, started 2026-08-14 08:02  |  " +
                $"service started {Text.Minute(Clock.UtcNow)}",
            Time,
            logger,
            places)
        {
            OpenProgram = client =>
            {
                var program = new MadeUpProgram(
                    client == 1 ? PipeSender.App : PipeSender.CommandLine,
                    Asked);
                Programs.Enqueue(program);
                return program;
            }
        };
        if (withRecord)
        {
            Runtime.EventPublished += Record.Take;
            Runtime.FanSpeedExchangeCompleted += Record.TakeFanSpeed;
            Runtime.FanSpeedExchangeCompleted += (_, _) => FanSpeedQuestions++;
        }

        Dispatcher = new RuntimeIpcDispatcher(Runtime, record: Record);
    }

    internal VirtualRuntimeClock Clock { get; } = new();

    internal MadeUpTime Time { get; }

    internal MadeUpDisk Disk { get; } = new();

    internal WatchedText Text { get; }

    internal FakeRuntimeTelemetry Telemetry { get; }

    internal FakeRuntimeHardware Hardware { get; } = new();

    internal BladeRuntime Runtime { get; }

    internal RuntimeIpcDispatcher Dispatcher { get; }

    internal RuntimeRecord Record { get; }

    /// <summary>Every program that was opened for the record.</summary>
    internal ConcurrentQueue<MadeUpProgram> Programs { get; } = new();

    /// <summary>Runs when the record asks which program it was.</summary>
    internal Action? Asked { get; set; }

    /// <summary>Set when the host has the runtime, because it closes it itself.</summary>
    internal bool HostEndsTheRuntime { get; init; }

    /// <summary>How many questions for the real fan speed the record was told of.</summary>
    internal int FanSpeedQuestions { get; private set; }

    internal long NextNumber => ++_number;

    /// <summary>Asks as the pipe server does, in front of the record.</summary>
    internal async Task<RuntimeIpcResponse> AskAsync(
        RuntimeIpcOperation operation,
        object? payload = null,
        uint client = 1)
    {
        RuntimeIpcRequest request = Request(operation, payload);
        ((IPipeListener)Record).Asked(request);
        RuntimeIpcResponse response = await Dispatcher.DispatchAsync(request);
        ((IPipeListener)Record).Answered(request, response, TimeSpan.FromMilliseconds(3), client);
        return response;
    }

    /// <summary>Tells the record of an order and of an answer that was made up.</summary>
    internal void Tell(
        RuntimeIpcOperation operation,
        object? payload,
        object? data,
        int milliseconds = 3,
        uint client = 1)
    {
        RuntimeIpcRequest request = Request(operation, payload);
        ((IPipeListener)Record).Asked(request);
        ((IPipeListener)Record).Answered(
            request,
            new RuntimeIpcResponse(1, request.RequestId, true, data, null),
            TimeSpan.FromMilliseconds(milliseconds),
            client);
    }

    internal async Task<RuntimeStatusDto> StatusAsync() =>
        (RuntimeStatusDto)(await Dispatcher.DispatchAsync(
            Request(RuntimeIpcOperation.GetRuntimeStatus, null))).Data!;

    internal static RuntimeIpcRequest Request(RuntimeIpcOperation operation, object? payload) => new(
        RuntimeIpcDispatcher.ProtocolVersion,
        Guid.NewGuid(),
        operation,
        payload is null ? null : JsonSerializer.SerializeToElement(payload));

    // --- Made-up events ------------------------------------------------------------------------

    internal ProtocolExchangeEvent Exchange(string message = "exchange") =>
        new(NextNumber, Clock.UtcNow, message, Trace(0x82, [0, 1, 0, 0], [0, 1, 0, 0]));

    internal PowerNoticeEvent Notice(string message) => new(NextNumber, Clock.UtcNow, message);

    internal EmergencyHandoffEvent Emergency() =>
        new(NextNumber, Clock.UtcNow, "made-up heat", true);

    internal SessionStoppedEvent Stopped() =>
        new(NextNumber, Clock.UtcNow, "made-up end", Guid.NewGuid());

    internal TelemetrySampleEvent Sample(double cpu, double gpu = 50) => new(
        NextNumber,
        Clock.UtcNow,
        "sample",
        Reading(Clock.UtcNow, cpu, gpu),
        TimeSpan.FromMilliseconds(212));

    internal FanTargetChangedEvent Target(int rpm) =>
        new(NextNumber, Clock.UtcNow, "made-up speed", rpm);

    internal ThermalDecisionEvent Decision(double cpu, string reason, bool shouldWrite = true) => new(
        NextNumber,
        Clock.UtcNow,
        reason,
        new ThermalDecision(
            1,
            Clock.UtcNow,
            new TelemetryHealth(TelemetryHealthKind.Healthy, $"{cpu}"),
            FanRpm.Maximum,
            FanRpm.Minimum,
            FanRpm.Maximum,
            FanRpm.Maximum,
            ThermalDemandSource.Cpu,
            shouldWrite,
            EmergencyAuto: false,
            reason));

    internal static ThermalTelemetrySample Reading(DateTimeOffset at, double cpu, double gpu)
    {
        return new ThermalTelemetrySample(
            at,
            Cpu(cpu, TelemetrySources.CpuPackageTemperature),
            Cpu(gpu, TelemetrySources.GpuTemperature))
        {
            CpuCoreMaxTemperatureCelsius = Cpu(cpu + 3, TelemetrySources.CpuOptional),
            CpuPackagePowerWatts = Cpu(cpu / 2, TelemetrySources.CpuOptional),
            CpuTotalLoadPercent = Cpu(cpu - 40, TelemetrySources.CpuOptional),
            CpuClockMegahertz = Cpu(cpu * 40, TelemetrySources.CpuOptional),
            GpuPowerWatts = Cpu(gpu / 2, TelemetrySources.GpuOptional)
        };

        TelemetryMetric<double> Cpu(double value, TelemetrySource source) =>
            TelemetryMetric<double>.Available(value, at, source);
    }

    /// <param name="answerTo">The number of the request that the answer names. This one has 1.</param>
    /// <param name="answerCommand">The command that the answer names, when it is another one.</param>
    /// <param name="spoil">What happens to the finished answer, its checksum included.</param>
    internal static RazerExchangeTrace Trace(
        byte command,
        byte[] sent,
        byte[]? got,
        byte answerTo = 1,
        byte answerClass = 0x0D,
        byte status = 2,
        byte? answerCommand = null,
        Func<byte[], byte[]>? spoil = null)
    {
        return new RazerExchangeTrace(
            1,
            0x0D,
            command,
            Report(0, 1, 0x0D, command, sent),
            got is null ? [] : Answer(got));

        byte[] Answer(byte[] values)
        {
            byte[] report = Report(status, answerTo, answerClass, answerCommand ?? command, values);
            return spoil is null ? report : spoil(report);
        }

        byte[] Report(byte state, byte number, byte group, byte id, byte[] arguments)
        {
            var report = new byte[91];
            report[1] = state;
            report[2] = number;
            report[6] = (byte)arguments.Length;
            report[7] = group;
            report[8] = id;
            arguments.CopyTo(report, 9);
            report[89] = RazerPacketCodec.CalculateChecksum(report.AsSpan(1));
            return report;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Disk.Answer();
        if (!HostEndsTheRuntime)
        {
            await Dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
        }

        Record.Dispose();
    }
}
