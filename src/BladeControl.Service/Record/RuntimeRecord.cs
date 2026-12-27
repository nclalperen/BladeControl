using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using BladeControl.Razer;
using BladeControl.Runtime;
using Microsoft.Extensions.Logging;
using static System.FormattableString;

namespace BladeControl.Service;

/// <summary>
/// Writes down what the runtime says and answers anyway, so that it is on the disk after trouble,
/// a crash or a restart of Windows.
/// </summary>
/// <remarks>
/// <para>It has no way to change what happens to the fans: it never calls the runtime, gives no
/// order and reads no sensor. What the runtime hands over is only put into a queue. A thread of its
/// own makes the lines and waits for the disk.</para>
/// <para>Nothing thrown here gets out. An error that left the writer's thread would end the service
/// while it holds the fans.</para>
/// </remarks>
public sealed class RuntimeRecord : IRuntimeRecord, IPipeListener, IDisposable
{
    // Decimal, so that it is never more than the promised 50 MB however somebody counts.
    internal const long RecordFileBytes = 5_000_000;
    internal const long AllRecordBytes = 30_000_000;
    internal const int RecordFiles = 40;
    internal const long EventFileBytes = 2_000_000;

    /// <summary>Below this nothing is written.</summary>
    internal const long FreeBytesNeeded = 500_000_000;

    /// <summary>What an event file can begin with. The rest of it is for what comes after.</summary>
    private const long RememberedBytes = 1_500_000;

    /// <summary>Kept free in an event file for its last line.</summary>
    private const long LastLineBytes = 4 * RecordText.LongestLine;

    /// <summary>The last places in the queue: first for orders and trouble, then for trouble only.</summary>
    private const int PlacesForTrouble = 64;
    private const int PlacesForOrdersAndTrouble = 2 * PlacesForTrouble;

    private const int LinesForOrdersPerSecond = 10;
    private const double HotCpuCelsius = 90;

    internal static readonly TimeSpan BetweenRounds = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan BetweenTries = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan DiskIsSilentAfter = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan AfterTrouble = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BeforeTrouble = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan BetweenPresses = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(2);

    private readonly IRecordDisk _disk;
    private readonly RecordText _text;
    private readonly Action<bool> _store;
    private readonly string _about;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly int _places;

    // --- Shared between the threads. Nobody ever waits for one of these. -------------------------

    private readonly ConcurrentQueue<object> _queue = new();

    /// <summary>
    /// A number of its own, because asking the queue for its count can wait for the other side.
    /// </summary>
    private int _inQueue;
    private long _taken;
    private long _lost;
    private long _notReportedLost;
    private long _lostFrom;
    private long _lostTo;
    private volatile bool _wanted;
    private volatile bool _tryNow;
    private volatile bool _writerIsGone;
    private volatile RecordStatus _status;

    /// <summary>When the round that is running began, or 0. A disk that hangs shows here.</summary>
    private long _roundBegan;

    // --- The writer's own ------------------------------------------------------------------------

    private readonly ManualResetEvent _end = new(false);
    private Thread? _thread;
    private RecordTrouble _trouble;
    private bool _recording;

    /// <summary>The newest record file. It is gone on with after a failure and after a pause.</summary>
    private Output? _record;
    private Output? _event;
    private bool _open;
    private long? _failedAt;
    private bool _warned;
    private string? _whyNot;
    private string? _whyNotDetail;

    private bool _pressNow;
    private bool _notPressed;
    private long? _lastPress;
    private DateTimeOffset? _since;
    private DateTimeOffset? _lastWritten;

    private readonly Queue<(long Stamp, string Line)> _remembered = new();
    private long _rememberedBytes;

    private long _notWritten;
    private DateTimeOffset _notWrittenFrom;

    private readonly Queue<DateTimeOffset> _newestReadings = new();
    private object? _lastDecision;
    private string? _lastMode;
    private string? _lastState;

    /// <summary>
    /// What the control loop saw last, in the Dynamic or Fixed that is on now. Null until it has
    /// looked, once it may have ended, and once the mode may have changed.
    /// </summary>
    /// <remarks>
    /// The status has the last look too, but keeps it after the end, and does not say when a Fixed
    /// began.
    /// </remarks>
    private RuntimeRazerModeState? _look;

    /// <summary>
    /// Whether the control loop has looked since the mode was last written. Null when it was not
    /// written since the last order.
    /// </summary>
    private bool? _lookedSinceTheWrite;
    private int? _lastTarget;
    private long? _lastHotPress;
    private string _gpu = "not known";

    /// <summary>
    /// Whether the order that is not answered yet has a line, and its text when it was valid. Neither
    /// when the order itself found no place in the queue.
    /// </summary>
    private (bool HasALine, string? Text) _order;
    private long? _secondOfOrders;
    private int _ordersInThisSecond;
    private int _moreOrders;
    private readonly int[] _asked = new int[Enum.GetValues<PipeSender>().Length];
    private long _askedSince;
    private long _lastLine;
    private long? _switchedOffAt;

    /// <summary>The answer to "off", once it has come.</summary>
    private Off? _off;

    /// <param name="about">The build, Windows, and since when both run.</param>
    /// <param name="store">Keeps the choice of the switch.</param>
    internal RuntimeRecord(
        IRecordDisk disk,
        RecordText text,
        bool wanted,
        Action<bool> store,
        string about,
        TimeProvider? time = null,
        ILogger? logger = null,
        int places = 4096)
    {
        _disk = disk;
        _text = text;
        _wanted = wanted;
        _store = store;
        _about = about;
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _places = places;
        _status = new RecordStatus(wanted, Writing: false);
        _trouble = new RecordTrouble(firstStatusIsKnown: !wanted);
    }

    /// <summary>The record of the real service, or null when it cannot be made.</summary>
    internal static RuntimeRecord? ForThisService(ILogger? logger) => StartOrWarn(
        () =>
        {
            string build = typeof(RuntimeRecord).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "unknown";
            RecordText text = RecordText.ForThisComputer();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset windowsStarted = now - TimeSpan.FromMilliseconds(Environment.TickCount64);
            string about =
                $"service {build}  |  Windows {Environment.OSVersion.Version.ToString(3)}, " +
                $"started {text.Minute(windowsStarted)}  |  service started {text.Minute(now)}";
            RecordSwitch choice = RecordSwitch.ForThisComputer();
            return new RuntimeRecord(
                RecordFolder.ForThisComputer(),
                text,
                choice.Read(build),
                choice.Save,
                about,
                logger: logger);
        },
        logger);

    /// <summary>
    /// Null when it cannot be made or started. The service has fans to give back, so it goes on.
    /// </summary>
    internal static RuntimeRecord? StartOrWarn(Func<RuntimeRecord> make, ILogger? logger)
    {
        try
        {
            RuntimeRecord record = make();
            record.Start();
            return record;
        }
        catch (Exception exception)
        {
            Warn(() => logger?.LogWarning(exception, "The service runs without a record."));
            return null;
        }
    }

    /// <summary>The event log of Windows can be full or stopped, and then it throws.</summary>
    private static void Warn(Action warning)
    {
        try
        {
            warning();
        }
        catch (Exception)
        {
            // Nobody hears it, and everything else goes on.
        }
    }

    internal void Start()
    {
        // Not at a low priority: under load it could lose its turn while it holds the queue's lock.
        _thread = new Thread(Run) { IsBackground = true, Name = "BladeControl record" };
        _thread.Start();
    }

    /// <summary>Opens the process that asked. Another one is for tests.</summary>
    internal Func<uint?, IAskingProgram?> OpenProgram { get; init; } =
        NativePipeMethods.Open;

    /// <summary>How many things were put into the queue.</summary>
    internal long Taken => Interlocked.Read(ref _taken);

    /// <summary>How many things found no place in the queue.</summary>
    internal long Lost => Interlocked.Read(ref _lost);

    /// <summary>What nobody has taken out yet. For tests.</summary>
    internal IEnumerable<object> InTheQueue => _queue;

    // --- What the others call. None of it waits, and none of it throws. --------------------------

    public RecordStatus Status
    {
        get
        {
            RecordStatus status = _status;
            if (!_wanted)
            {
                return new RecordStatus(Wanted: false, Writing: false, LastWritten: status.LastWritten);
            }

            long began = Interlocked.Read(ref _roundBegan);
            return began != 0 && _time.GetElapsedTime(began) > DiskIsSilentAfter
                ? status with
                {
                    Writing = false,
                    Since = null,
                    WhyNot = RecordStatus.DiskSilent,
                    WhyNotDetail = null
                }
                : status;
        }
    }

    public RecordStatus Set(bool on)
    {
        try
        {
            _store(on);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "Windows did not store the choice, so nothing was changed.",
                exception);
        }

        if (on)
        {
            _status = _status with { Wanted = true, WhyNot = null, WhyNotDetail = null };
            _tryNow = true;
        }

        _wanted = on;

        // A reason comes back once the new try has failed too.
        return on ? Status with { WhyNot = null, WhyNotDetail = null } : Status;
    }

    /// <summary>
    /// Takes one event of the runtime. It runs on the control thread and on the thread of the beat,
    /// so it makes no text, looks nothing up and waits for nobody.
    /// </summary>
    internal void Take(RuntimeEvent item)
    {
        if (_wanted)
        {
            Put(
                item,
                item.Kind is RuntimeEventKind.EmergencyHandoff or RuntimeEventKind.OwnershipLost or
                    RuntimeEventKind.SessionStopped
                    ? 0
                    : PlacesForOrdersAndTrouble,
                item.Timestamp);
        }
    }

    /// <summary>
    /// Takes one question for the real fan speed, which is no event of the runtime. It runs inside
    /// the exchange, on the control thread too, so it promises the same as <see cref="Take"/>.
    /// </summary>
    internal void TakeFanSpeed(DateTimeOffset at, RazerExchangeTrace exchange)
    {
        if (_wanted)
        {
            Put(new FanSpeedQuestion(at, exchange), PlacesForOrdersAndTrouble, at);
        }
    }

    void IPipeListener.Asked(RuntimeIpcRequest request)
    {
        if (IsOrder(request.Operation) && (_wanted || IsTheSwitch(request.Operation)))
        {
            DateTimeOffset now = _time.GetUtcNow();
            Put(
                new Order(now, request.Operation, RecordText.Order(request)),
                PlacesForTrouble,
                now);
        }
    }

    void IPipeListener.Answered(
        RuntimeIpcRequest request,
        RuntimeIpcResponse response,
        TimeSpan duration,
        uint? client)
    {
        // The answer to "off" is the last line, so it still gets in.
        if (!_wanted && !IsTheSwitch(request.Operation))
        {
            return;
        }

        // A refusal can repeat a whole message. While the disk hangs, thousands of them can wait here.
        bool isOrder = IsOrder(request.Operation);
        string? error = isOrder ? response.Error : null;
        DateTimeOffset now = _time.GetUtcNow();
        Put(
            new Answer(
                now,
                request.Operation,
                duration,
                response.Succeeded,
                WhatIsWritten(response.Data),
                error?.Length > RecordText.LongestLine ? error[..RecordText.LongestLine] : error,

                // Only opened here. Which program it is, the writer asks: Windows may take its time.
                OpenProgram(client)),
            isOrder ? PlacesForTrouble : PlacesForOrdersAndTrouble,
            now);
    }

    /// <summary>
    /// What <see cref="Write(Answer)"/> uses of an answer. All else, such as the doctor's report or a
    /// batch of events, would only fill the memory while the disk hangs.
    /// </summary>
    private static object? WhatIsWritten(object? data) => data switch
    {
        RuntimeEventBatchDto batch => batch.Status,
        TelemetrySnapshotDto snapshot => snapshot.Telemetry,
        ApplyProfileResultDto or StopThermalControlResultDto or RecordStatus or RuntimeStatusDto or
            PerformanceStateDto or ThermalTelemetrySampleDto => data,
        _ => null
    };

    internal void Gpu(string? name) =>
        Tell(new HostNote(_time.GetUtcNow(), Gpu: name ?? "not known"));

    /// <param name="status">Asked once, before anybody else can wait for the runtime.</param>
    internal void Ready(Func<RuntimeStatus> status)
    {
        try
        {
            Tell(new HostNote(_time.GetUtcNow(), Ready: status()));
        }
        catch (Exception)
        {
            // The service starts all the same.
        }
    }

    internal void Failed(string reason) => Tell(new HostNote(_time.GetUtcNow(), Failure: reason));

    internal void ServiceEnds() => Tell(new HostNote(_time.GetUtcNow()));

    /// <summary>
    /// Writes the last line, once the laptop has its fans. A disk that hangs holds up the end of the
    /// service for two seconds and not longer.
    /// </summary>
    public void Dispose()
    {
        _end.Set();
        if (_thread is null)
        {
            LastRound();
            TheWriterIsGone();
        }
        else
        {
            _ = _thread.Join(LongestEnd);
        }
    }

    private void Tell(HostNote note)
    {
        if (_wanted)
        {
            Put(note, 0, note.At);
        }
    }

    private void Put(object item, int leaveFree, DateTimeOffset at)
    {
        if (Interlocked.Increment(ref _inQueue) > _places - leaveFree)
        {
            _ = Interlocked.Decrement(ref _inQueue);
            _ = Interlocked.CompareExchange(ref _lostFrom, at.UtcTicks, 0);
            _ = Interlocked.Exchange(ref _lostTo, at.UtcTicks);
            _ = Interlocked.Increment(ref _notReportedLost);
            _ = Interlocked.Increment(ref _lost);
            Close(item);
            return;
        }

        _queue.Enqueue(item);
        _ = Interlocked.Increment(ref _taken);
        if (_writerIsGone)
        {
            DropTheQueue();
        }
    }

    /// <summary>The program that asked is held open as long as its answer waits here.</summary>
    private static void Close(object item) => (item as Answer)?.Program?.Dispose();

    private void DropTheQueue()
    {
        while (_queue.TryDequeue(out object? item))
        {
            _ = Interlocked.Decrement(ref _inQueue);
            Close(item);
        }
    }

    /// <summary>What comes from now on is dropped by whoever brings it.</summary>
    private void TheWriterIsGone()
    {
        _writerIsGone = true;
        Interlocked.MemoryBarrier();
        DropTheQueue();
    }

    private static bool IsTheSwitch(RuntimeIpcOperation operation) =>
        operation == RuntimeIpcOperation.SetRecord;

    private static bool IsOrder(RuntimeIpcOperation operation) => operation is
        RuntimeIpcOperation.ApplyPerformanceProfile or
        RuntimeIpcOperation.ApplyFanProfile or
        RuntimeIpcOperation.StartThermalControl or
        RuntimeIpcOperation.StopThermalControl or
        RuntimeIpcOperation.SetRecord;

    // --- The writer ------------------------------------------------------------------------------

    private void Run()
    {
        try
        {
            while (!_end.WaitOne(BetweenRounds))
            {
                Round();
            }

            LastRound();
        }
        catch (Exception)
        {
            // Rather no record than no service.
        }

        TheWriterIsGone();
    }

    /// <summary>Writes down what has come since the last one.</summary>
    internal void Round() => Guarded(() =>
    {
        if (!_recording && !_wanted)
        {
            Forget();
            return;
        }

        WorkThroughTheQueue();
        if (_wanted)
        {
            _ = WriteTheAnswerToOff();
            _switchedOffAt = null;
            _off = null;
        }
        else if (_off is not null || HasPassed(_switchedOffAt ??= Now(), BetweenPresses))
        {
            SayWhoSwitchedItOff();
            StopRecording("The record was switched off.");
        }
    });

    /// <summary>
    /// The last line. Too many orders in one second, or a full queue, can have left "off" without
    /// one, and then the record would end as after a crash.
    /// </summary>
    private void SayWhoSwitchedItOff()
    {
        SayHowManyMoreOrders();
        if (!WriteTheAnswerToOff())
        {
            Add(
                _time.GetUtcNow(),
                "order",
                "record off" + (_off is { } off ? $", from {Name(off.Sender)}" : string.Empty));
        }
    }

    /// <summary>
    /// The answer to "off" waits until everything else has its line, because it has to be the last
    /// one. When another order comes after it, it gets its place before that order.
    /// </summary>
    /// <returns>False when nothing was waiting.</returns>
    private bool WriteTheAnswerToOff()
    {
        if (_off is not { Answer: { } answer } off)
        {
            return false;
        }

        _off = off with { Answer = null };
        Add(off.At, "answer", answer);
        return true;
    }

    private void LastRound() => Guarded(() =>
    {
        if (_recording || _wanted)
        {
            WorkThroughTheQueue();
            _ = WriteTheAnswerToOff();
            Add(_time.GetUtcNow(), "host", "service ended");
            StopRecording("The service ended.");
        }
    });

    private void Guarded(Action round)
    {
        _ = Interlocked.Exchange(ref _roundBegan, Math.Max(1, Now()));
        try
        {
            round();
        }
        catch (Exception)
        {
            // The next round tries again.
        }
        finally
        {
            if (_since is not null && HasPassed(_roundBegan, DiskIsSilentAfter))
            {
                // It was reported as a disk that does not answer, so there was a break until now.
                _since = _time.GetUtcNow();
                Publish();
            }

            _ = Interlocked.Exchange(ref _roundBegan, 0);
        }
    }

    private void WorkThroughTheQueue()
    {
        if (!_recording)
        {
            _recording = true;
            _askedSince = Now();
            Add(_time.GetUtcNow(), "host", "recording");
        }

        // Only what is there now: whoever sends without a break must not keep this round going.
        for (int left = Volatile.Read(ref _inQueue); left > 0 && _queue.TryDequeue(out object? item); left--)
        {
            _ = Interlocked.Decrement(ref _inQueue);
            try
            {
                Write(item);
            }
            catch (Exception exception)
            {
                Add(
                    _time.GetUtcNow(),
                    "event",
                    (item is RuntimeEvent it ? Invariant($"event #{it.Sequence}") : "something") +
                        $" could not be written: {exception.GetType().Name}");
            }
            finally
            {
                Close(item);
            }
        }

        SayWhatFoundNoPlace();
        SayWhatIsDue();
        Save();
    }

    private void Write(object item)
    {
        switch (item)
        {
            case RuntimeEvent happened:
                Write(happened);
                break;
            case FanSpeedQuestion question:
                // Only a line. It says nothing about trouble or the state.
                Add(question.At, "razer", RecordText.Describe(question.Exchange));
                break;
            case Order order:
                Write(order);
                break;
            case Answer answer:
                Write(answer);
                break;
            case HostNote note:
                Write(note);
                break;
        }
    }

    private void Write(RuntimeEvent item)
    {
        const ushort writeTheMode = 0x0D02;
        string? trouble = _trouble.In(item);
        switch (item)
        {
            case TelemetrySampleEvent sample:
                _ = IsNewReading(sample.Sample.Timestamp);
                PressIfHot(RecordText.Reading.From(sample.Sample).Cpu);
                break;
            case ThermalDecisionEvent { Decision: var decision }:
                object now = (
                    decision.EffectiveTarget,
                    decision.DemandSource,
                    decision.EmergencyAuto,
                    decision.Health.Kind);
                if (!decision.ShouldWrite && now.Equals(_lastDecision))
                {
                    return;
                }

                _lastDecision = now;
                break;
            case FanTargetChangedEvent target:
                // The decision just before it has the same words and the same speed.
                _pressNow |= target.TargetRpm > (_lastTarget ?? 0);
                _lastTarget = target.TargetRpm;
                return;
            case ProtocolExchangeEvent { Exchange.CombinedCommand: writeTheMode }:
                _lookedSinceTheWrite = false;
                break;
            case RazerWatchdogCheckEvent check:
                _look = check.State;
                _lookedSinceTheWrite = _lookedSinceTheWrite is null ? null : true;
                string mode = check.State.ToString();
                if (mode == _lastMode)
                {
                    return;
                }

                _lastMode = mode;
                break;
            case PowerNoticeEvent:
                // The laptop may change its mode around a sleep.
                _look = null;
                _pressNow = true;
                break;
            case SessionStoppedEvent:
                _look = null;
                _lastTarget = null;
                _pressNow = true;
                break;
            case SessionStartedEvent or EmergencyHandoffEvent or OwnershipLostEvent:
                _look = null;
                break;
        }

        (string kind, string text) = _text.Describe(item);
        if (trouble is null)
        {
            Add(item.Timestamp, kind, text, item.Sequence);
        }
        else
        {
            AddTrouble(item.Timestamp, trouble, text, item.Sequence);
        }
    }

    private void Write(Order order)
    {
        _ = WriteTheAnswerToOff();
        _trouble.Ordered(order.Operation);
        _lookedSinceTheWrite = null;

        // Whether the next speed is a raise is judged from here, not from a raise before it.
        _lastTarget = null;
        if (_secondOfOrders is not { } second || HasPassed(second, TimeSpan.FromSeconds(1)))
        {
            SayHowManyMoreOrders();
            _secondOfOrders = Now();
            _ordersInThisSecond = 0;
        }

        _order = (++_ordersInThisSecond <= LinesForOrdersPerSecond, order.Text);
        if (_order.HasALine)
        {
            Add(order.At, "order", order.Text ?? "not valid");
            _pressNow = true;
        }
        else
        {
            _moreOrders++;
        }
    }

    private void Write(Answer answer)
    {
        // Any answer: the pipe takes one request at a time, and the right one may have been lost.
        _trouble.Answered();
        PipeSender sender = answer.Program?.Which() ?? PipeSender.AnotherProgram;
        if (!IsOrder(answer.Operation))
        {
            _asked[(int)sender]++;
            WriteWhatWasRead(answer, _asked[(int)sender]);
        }
        else
        {
            (bool taken, string? reason) = answer.Data switch
            {
                ApplyProfileResultDto applied => (applied.Succeeded, applied.Message),
                StopThermalControlResultDto stopped => (stopped.Succeeded, stopped.Message),
                _ => (answer.Succeeded, answer.Error)
            };
            if (taken && _order.Text is { } text && RecordText.BeginsControl(text))
            {
                _trouble.Began();
            }
            else if (answer.Operation == RuntimeIpcOperation.ApplyFanProfile)
            {
                // Firmware, or a Fixed that failed, ends a Fixed without an event.
                _look = null;
            }
            else if (answer.Operation == RuntimeIpcOperation.ApplyPerformanceProfile &&
                     _lookedSinceTheWrite is not true)
            {
                // Also after one that failed: it may have written something. The loop can look
                // between the change and this answer, and then that look shows the new mode.
                _look = null;
            }

            // Only when the order to this answer was lost: otherwise it has its line already.
            _ = WriteTheAnswerToOff();
            string? line = null;
            if (_order.HasALine)
            {
                // A refusal repeats what was sent, so its words only get in for a valid order.
                line =
                    Invariant($"{(taken ? "taken" : "not taken")}, after {answer.Duration.TotalMilliseconds:F0} ms, ") +
                    $"from {Name(sender)}" +
                    (taken || _order.Text is null ? string.Empty : $": {reason}");
            }

            if (answer.Data is RecordStatus choice)
            {
                _off = choice.Wanted ? null : new Off(answer.At, sender, line);
                if (!choice.Wanted)
                {
                    // What ends while it is off is not seen here.
                    _look = null;
                }
            }

            if (line is not null && answer.Data is not RecordStatus { Wanted: false })
            {
                Add(answer.At, "answer", line);
                _pressNow = true;
            }

            // The next answer may be to an order that found no place in the queue.
            _order = default;
        }

        RuntimeStatusDto? status = answer.Data switch
        {
            RuntimeStatusDto itself => itself,
            StopThermalControlResultDto stop => stop.FinalStatus,
            _ => null
        };
        if (status is not null)
        {
            Write(answer.At, status);
        }
    }

    /// <param name="count">How often this program has asked since the last line about it.</param>
    private void WriteWhatWasRead(Answer answer, int count)
    {
        if (answer.Operation == RuntimeIpcOperation.LookAtPerformanceState)
        {
            // Not more lines than orders may have. How many there were is said once a minute.
            if (count <= LinesForOrdersPerSecond * 60)
            {
                Add(answer.At, "look", answer.Data is PerformanceStateDto look
                    ? Invariant($"{RecordText.Describe(look)}, after {answer.Duration.TotalMilliseconds:F0} ms")
                    : "failed");
            }

            return;
        }

        if (answer.Data is ThermalTelemetrySampleDto sample && IsNewReading(sample.Timestamp))
        {
            RecordText.Reading reading = RecordText.Reading.From(sample);
            Add(sample.Timestamp, "temp", reading.ToString());
            PressIfHot(reading.Cpu);
        }
    }

    private void Write(DateTimeOffset at, RuntimeStatusDto status)
    {
        if (status.State != nameof(RuntimeState.Running) &&
            status.FixedProtection is not { IsWatching: true })
        {
            _look = null;
        }

        string state = RecordText.State(
            status.State,
            _look is null ? null : RecordText.Mode(_look),
            status.LastFailureReason,
            status.EmergencyStatus);
        if (state != _lastState)
        {
            _lastState = state;
            Add(at, "state", state);
        }

        if (_trouble.In(status) is { } trouble)
        {
            AddTrouble(at, trouble.Word, trouble.Text);
        }
    }

    private void Write(HostNote note)
    {
        if (note.Gpu is not null)
        {
            _gpu = note.Gpu;
        }
        else if (note.Failure is not null)
        {
            AddTrouble(note.At, RecordTrouble.Fault, $"the service cannot go on: {note.Failure}");
        }
        else if (note.Ready is { } status)
        {
            // The service has looked just now, so here the mode is the one that is on.
            string ready = State(status.LastRazerWatchdogState is { } mode
                ? RecordText.Mode(mode)
                : "Mode not read");
            _lastState = State(mode: null);
            _trouble.Known(status.State);
            Add(note.At, "host", $"ready. State {ready} GPU {_gpu}");

            string State(string? mode) => RecordText.State(
                status.State.ToString(),
                mode,
                status.LastFailureReason,
                status.EmergencyStatus);
        }
        else
        {
            _trouble.ServiceEnds();
            Add(note.At, "host", "the service ends");
        }

        _pressNow = true;
    }

    /// <summary>An answer can hold a reading that has a line already.</summary>
    private bool IsNewReading(DateTimeOffset at)
    {
        if (_newestReadings.Contains(at))
        {
            return false;
        }

        _newestReadings.Enqueue(at);
        if (_newestReadings.Count > 8)
        {
            _ = _newestReadings.Dequeue();
        }

        return true;
    }

    /// <summary>In great heat the laptop itself may go off at any moment.</summary>
    private void PressIfHot(double? cpu)
    {
        if (cpu >= HotCpuCelsius &&
            (_lastHotPress is not { } last || HasPassed(last, TimeSpan.FromSeconds(1))))
        {
            _lastHotPress = Now();
            _pressNow = true;
        }
    }

    private void SayWhatFoundNoPlace()
    {
        // While nothing can be written the number goes on growing.
        if (!_open || Interlocked.Read(ref _notReportedLost) == 0)
        {
            return;
        }

        // An end may have been among them.
        _look = null;
        long count = Interlocked.Exchange(ref _notReportedLost, 0);
        var to = new DateTimeOffset(Interlocked.Read(ref _lostTo), TimeSpan.Zero);
        long from = Interlocked.Exchange(ref _lostFrom, 0);
        AddLost(count, from == 0 ? to : new DateTimeOffset(from, TimeSpan.Zero), to);
    }

    private void AddLost(long count, DateTimeOffset from, DateTimeOffset to) => Add(
        to,
        "lost",
        Invariant($"lost {count} things between {_text.TimeOfDay(from)} and {_text.TimeOfDay(to)}"));

    private void SayHowManyMoreOrders()
    {
        if (_moreOrders > 0)
        {
            Add(_time.GetUtcNow(), "order", Invariant($"{_moreOrders} more orders"));
            _moreOrders = 0;
        }
    }

    private void SayWhatIsDue()
    {
        if (_secondOfOrders is { } second && HasPassed(second, TimeSpan.FromSeconds(1)))
        {
            SayHowManyMoreOrders();
        }

        if (HasPassed(_askedSince, TimeSpan.FromMinutes(1)))
        {
            _askedSince = Now();
            string[] who =
            [
                .. Enum.GetValues<PipeSender>()
                    .Where(sender => _asked[(int)sender] > 0)
                    .Select(sender => Invariant($"{Name(sender)} {_asked[(int)sender]}"))
            ];
            Array.Clear(_asked);
            if (who.Length > 0)
            {
                Add(_time.GetUtcNow(), "looks", string.Join(", ", who));
            }
        }

        if (HasPassed(_lastLine, TimeSpan.FromHours(1)))
        {
            Add(_time.GetUtcNow(), "host", "still recording");
        }
    }

    private static string Name(PipeSender sender) => sender switch
    {
        PipeSender.App => "app",
        PipeSender.CommandLine => "command line",
        _ => "another program"
    };

    // --- Lines and files -------------------------------------------------------------------------

    private void Add(DateTimeOffset at, string kind, string text, long? number = null)
    {
        string line = _text.Line(at, kind, text, number);
        _lastLine = Now();
        _record ??= new Output();
        _record.Waiting.Add(line);
        if (_event is { Name: not null } open)
        {
            open.Waiting.Add(line);
        }

        _remembered.Enqueue((_lastLine, line));
        _rememberedBytes += Output.SizeOf(line);
        while (_rememberedBytes > RememberedBytes ||
            HasPassed(_remembered.Peek().Stamp, BeforeTrouble))
        {
            _rememberedBytes -= Output.SizeOf(_remembered.Dequeue().Line);
        }
    }

    private void AddTrouble(DateTimeOffset at, string word, string text, long? number = null)
    {
        Add(at, "TROUBLE", $"{word}: {text}", number);
        if (_event is { } open)
        {
            if (word != RecordTrouble.Emergency || open.Word == RecordTrouble.Emergency)
            {
                _pressNow = true;
                Save();
                return;
            }

            EndTheEventFile("An emergency came, and has a file of its own.");
        }

        // It gets its file in Save, once the record file is safe. If that fails, a later one does it.
        _event = new Output { Word = word, At = at, Began = Now() };
        _pressNow = true;
        Save();
    }

    private void EndTheEventFile(string why)
    {
        if (_event is { } open)
        {
            open.EndsBecause = why;
            Save();
        }

        _event?.Close();
        _event = null;
    }

    private void StopRecording(string why)
    {
        _pressNow = true;
        Save();
        EndTheEventFile(why);
        CloseFiles();
        _recording = false;
        _trouble = new RecordTrouble(firstStatusIsKnown: true);
        _since = null;
        _whyNot = null;
        _whyNotDetail = null;
        _failedAt = null;
        Publish();
        Forget();
    }

    /// <summary>Switched off, nothing is kept.</summary>
    private void Forget()
    {
        DropTheQueue();
        _ = Interlocked.Exchange(ref _notReportedLost, 0);
        _ = Interlocked.Exchange(ref _lostFrom, 0);
        _remembered.Clear();
        _rememberedBytes = 0;
        _lastState = null;
        _look = null;
        _lastMode = null;
        _lastDecision = null;
        _switchedOffAt = null;
        _off = null;
        _order = default;
        _moreOrders = 0;
    }

    /// <summary>Hands the lines to Windows and, when it is time, presses them onto the disk.</summary>
    private void Save()
    {
        try
        {
            bool tryNow = _tryNow;
            _tryNow = false;
            if (!_open)
            {
                if (!tryNow && _failedAt is { } failed && !HasPassed(failed, BetweenTries))
                {
                    LoseWhatIsWaiting();
                    return;
                }

                Open();
            }

            WriteTheRecord();
            if (_event is { Length: 0 })
            {
                // First what came before the trouble, then the file about it.
                Press();
                _pressNow = true;
            }

            WriteTheEvent();
            if (_pressNow || (_notPressed &&
                (_lastPress is not { } last || HasPassed(last, BetweenPresses))))
            {
                Press();
            }
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void Open()
    {
        _disk.Prepare();
        ThereMustBeRoom();
        HashSet<string> there = _disk.Files()
            .Select(file => file.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Output output in new[] { _record, _event }.OfType<Output>())
        {
            if (output.Name is { } name && there.Contains(name))
            {
                output.File = _disk.GoOn(name, output.Length);
            }
            else
            {
                output.Name = null;
                output.Length = 0;
            }
        }

        _open = true;
        if (_failedAt is not null && _record is not null)
        {
            // Before what is waiting, because it is older. There is always one line, so that
            // "writing" can be proven also when nothing else happens.
            string[] waiting = [.. _record.Waiting];
            _record.Waiting.Clear();
            AddLost(_notWritten, _notWrittenFrom, _time.GetUtcNow());
            _record.Waiting.AddRange(waiting);
            _notWritten = 0;
        }
    }

    private void WriteTheRecord()
    {
        _record ??= new Output();
        if (_record.Name is null)
        {
            BeginARecordFile();
        }

        MemoryStream bytes = BeginningOf(_record);
        foreach (string line in _record.Waiting)
        {
            if (_record.Length + bytes.Length + Output.SizeOf(line) > RecordFileBytes)
            {
                HandOver(_record, bytes);
                _record.File!.Press();
                _record.Close();
                BeginARecordFile();
                bytes = BeginningOf(_record);
            }

            Output.Append(bytes, line);
        }

        HandOver(_record, bytes);
        _record.Waiting.Clear();
    }

    private void BeginARecordFile()
    {
        _record!.Name = null;
        MakeRoom("record ", string.Empty, RecordFiles - 1, AllRecordBytes - RecordFileBytes);
        Begin(_record, $"record {_text.Stamp(_time.GetUtcNow())}");
    }

    private void WriteTheEvent()
    {
        if (_event is not { } file)
        {
            return;
        }

        if (file.Name is null)
        {
            int others = file.Word switch
            {
                RecordTrouble.Emergency => 4,
                RecordTrouble.Ended => 2,
                _ => 1
            };
            MakeRoom("event ", $" {file.Word}", others, long.MaxValue);
            Begin(file, $"event {_text.Stamp(file.At)} {file.Word}");
        }

        MemoryStream bytes = BeginningOf(file);
        if (file.Length == 0)
        {
            file.Waiting.Clear();
            file.Waiting.AddRange(_remembered.Select(item => item.Line));
        }

        string? endsBecause = file.EndsBecause ?? (HasPassed(file.Began, AfterTrouble)
            ? "The 5 minutes after the trouble are over."
            : null);
        foreach (string line in file.Waiting)
        {
            if (file.Length + bytes.Length + Output.SizeOf(line) > EventFileBytes - LastLineBytes)
            {
                endsBecause = "The file is full, the rest is in the record files.";
                break;
            }

            Output.Append(bytes, line);
        }

        // Without this line the file is still growing, or a crash cut it off.
        if (endsBecause is not null)
        {
            Output.Append(
                bytes,
                _text.Line(_time.GetUtcNow(), "end", $"{RecordText.EndOfFile} {endsBecause}"));
        }

        HandOver(file, bytes);
        file.Waiting.Clear();
        if (endsBecause is not null)
        {
            file.File!.Press();
            file.Close();
            _event = null;
        }
    }

    private void Begin(Output output, string name)
    {
        HashSet<string> taken = _disk.Files()
            .Select(file => file.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string free = $"{name}.txt";
        for (int number = 2; taken.Contains(free); number++)
        {
            free = Invariant($"{name} {number}.txt");
        }

        output.File = _disk.Create(free);
        output.Name = free;
        output.Length = 0;
    }

    /// <summary>
    /// The first lines when the file is still empty. They go to Windows in one piece with what
    /// follows, so a file either has its beginning or nothing.
    /// </summary>
    private MemoryStream BeginningOf(Output output)
    {
        var bytes = new MemoryStream();
        if (output.Length == 0)
        {
            foreach (string line in _text.Header(_about, _time.GetUtcNow()))
            {
                Output.Append(bytes, line);
            }
        }

        return bytes;
    }

    private void HandOver(Output output, MemoryStream bytes)
    {
        if (bytes.Length > 0)
        {
            output.File!.Write(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
            output.Length += bytes.Length;
            bytes.SetLength(0);
            _notPressed = true;
        }
    }

    /// <summary>
    /// Deletes the oldest files of one kind until these limits hold. The time in the name decides,
    /// so after the clock was set back the new ones count as the oldest.
    /// </summary>
    private void MakeRoom(string begin, string end, int mostFiles, long mostBytes)
    {
        List<(string Name, long Length)> files =
        [
            .. _disk.Files()
                .Where(file => file.Name.StartsWith(begin, StringComparison.Ordinal) &&
                    file.Name.Contains(end, StringComparison.Ordinal) &&
                    file.Name != _record?.Name)
                .OrderBy(file => Path.GetFileNameWithoutExtension(file.Name), StringComparer.Ordinal)
        ];
        for (int index = 0; IsTooMuch() && index < files.Count;)
        {
            try
            {
                _disk.Delete(files[index].Name);
                files.RemoveAt(index);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Somebody holds it open. A newer one can go in its place.
                index++;
            }
        }

        if (IsTooMuch())
        {
            throw new RecordRefusedException(RecordStatus.CannotDelete);
        }

        bool IsTooMuch() => files.Count > mostFiles || files.Sum(file => file.Length) > mostBytes;
    }

    private void ThereMustBeRoom()
    {
        if (_disk.FreeBytes() < FreeBytesNeeded)
        {
            throw new RecordRefusedException(RecordStatus.DiskFull);
        }
    }

    private void Press()
    {
        _pressNow = false;
        ThereMustBeRoom();
        _record?.File?.Press();
        _event?.File?.Press();
        _notPressed = false;
        _lastPress = Now();
        _lastWritten = _time.GetUtcNow();
        _since ??= _lastWritten;
        _whyNot = null;
        _whyNotDetail = null;
        _failedAt = null;
        Publish();
    }

    private void Fail(Exception exception)
    {
        const int handleDiskFull = unchecked((int)0x80070027);
        const int diskFull = unchecked((int)0x80070070);
        CloseFiles();
        LoseWhatIsWaiting();
        _since = null;
        _failedAt = Now();
        (_whyNot, _whyNotDetail) = exception switch
        {
            RecordRefusedException refused => (refused.Word, (string?)null),
            IOException { HResult: handleDiskFull or diskFull } =>
                (RecordStatus.DiskFull, exception.GetType().Name),
            _ => (RecordStatus.Refused, exception.GetType().Name)
        };
        Publish();
        if (_warned)
        {
            return;
        }

        _warned = true;
        Warn(() => _logger?.LogWarning(
            "The record is not being written: {WhyNot} {Detail}. Fan control goes on as before.",
            _whyNot,
            _whyNotDetail));
    }

    private void Publish() => _status = new RecordStatus(
        Wanted: true,
        Writing: _since is not null,
        _since,
        _lastWritten,
        _whyNot,
        _whyNotDetail);

    private void LoseWhatIsWaiting()
    {
        if (_notWritten == 0)
        {
            _notWrittenFrom = _time.GetUtcNow();
        }

        _notWritten += _record?.Waiting.Count ?? 0;
        _record?.Waiting.Clear();
        _event?.Waiting.Clear();
        _pressNow = false;
        _notPressed = false;
    }

    private void CloseFiles()
    {
        _open = false;
        _record?.Close();
        _event?.Close();
    }

    private long Now() => _time.GetTimestamp();

    private bool HasPassed(long since, TimeSpan duration) => _time.GetElapsedTime(since) >= duration;

    /// <summary>A file that is being written, and the lines that wait for it.</summary>
    private sealed class Output
    {
        /// <summary>Null as long as there is no file yet.</summary>
        internal string? Name { get; set; }

        /// <summary>What Windows has taken. After a failure the rest is cut off.</summary>
        internal long Length { get; set; }

        internal IRecordFile? File { get; set; }

        internal List<string> Waiting { get; } = [];

        internal string Word { get; init; } = string.Empty;

        internal DateTimeOffset At { get; init; }

        internal long Began { get; init; }

        /// <summary>Set when an event file ends before its five minutes are over.</summary>
        internal string? EndsBecause { get; set; }

        internal static long SizeOf(string line) => Encoding.UTF8.GetByteCount(line) + 2;

        internal static void Append(MemoryStream bytes, string line) =>
            bytes.Write(Encoding.UTF8.GetBytes(line + "\r\n"));

        internal void Close()
        {
            try
            {
                File?.Dispose();
            }
            catch (Exception)
            {
                // It was given up already.
            }

            File = null;
        }
    }

    // --- What goes through the queue, besides the runtime's events -------------------------------

    private sealed record FanSpeedQuestion(DateTimeOffset At, RazerExchangeTrace Exchange);

    private sealed record Order(DateTimeOffset At, RuntimeIpcOperation Operation, string? Text);

    /// <param name="Answer">The line that waits, or null when it has none or is written.</param>
    private sealed record Off(DateTimeOffset At, PipeSender Sender, string? Answer);

    private sealed record Answer(
        DateTimeOffset At,
        RuntimeIpcOperation Operation,
        TimeSpan Duration,
        bool Succeeded,
        object? Data,
        string? Error,
        IAskingProgram? Program);

    /// <summary>Exactly one of the three is set. None means that the service ends.</summary>
    private sealed record HostNote(
        DateTimeOffset At,
        string? Gpu = null,
        RuntimeStatus? Ready = null,
        string? Failure = null);
}
