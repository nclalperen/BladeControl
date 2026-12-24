using System.Text;
using System.Text.Json;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The rare lines of the event list, such as a sleep or a start, while Dynamic writes hundreds of
/// ordinary ones a minute, and what a client that reads the list is told.
/// </summary>
[TestClass]
public sealed class RareLinesTests
{
    private const int Places = 2048;
    private const int PlacesForRareLines = Places / 8;
    private const int KeptOfEachRareKind = 32;

    /// <summary>
    /// The kinds that make room for the others. Written out here, so that a new kind is kept until
    /// somebody decides otherwise.
    /// </summary>
    private static readonly RuntimeEventKind[] Routine =
    [
        RuntimeEventKind.TelemetrySample,
        RuntimeEventKind.ThermalDecision,
        RuntimeEventKind.FanTargetChanged,
        RuntimeEventKind.RazerWatchdogCheck,
        RuntimeEventKind.ProtocolExchange,
        RuntimeEventKind.SchedulerOverrun
    ];

    [TestMethod]
    public async Task AnHourOfDynamicLeavesTheRareLinesInTheList()
    {
        const long CyclesOfAnHour = 7200;
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        runtime.NotePowerNotice("Windows says the laptop is going to sleep.");
        runtime.StartThermalControl();

        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: CyclesOfAnHour);

        RuntimeStatus status = runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Running, status.State);
        Assert.IsTrue(status.TotalEventCount > 4 * Places, "The hour must fill the list.");
        Assert.IsTrue(status.RecentEvents.Count <= Places);
        Assert.AreEqual(status.TotalEventCount, status.RecentEvents[^1].Sequence);
        AssertRising(status.RecentEvents.Select(item => item.Sequence));

        long sleep = NumberOf("the sleep", item => item is PowerNoticeEvent);
        long start = NumberOf("the start", item => item is SessionStartedEvent);
        long limits = NumberOf("the confirmed limits", item =>
            item is RecoveryResultEvent &&
            item.Message.Contains("limits confirmed for", StringComparison.Ordinal));
        AssertRising([sleep, start, limits]);

        long NumberOf(string line, Func<RuntimeEvent, bool> isIt)
        {
            RuntimeEvent? found = status.RecentEvents.FirstOrDefault(isIt);
            Assert.IsNotNull(found, $"The line of {line} is gone.");
            return found.Sequence;
        }
    }

    [TestMethod]
    public void ManyLinesOfOneRareKindLeaveTheOthers()
    {
        const RuntimeEventKind Many = RuntimeEventKind.RecoveryResult;
        const int Lines = 5000;
        var log = new BoundedRuntimeEventLog();
        long[] others = Enum.GetValues<RuntimeEventKind>()
            .Where(kind => kind != Many && !Routine.Contains(kind))
            .Select(kind => Add(log, kind))
            .ToArray();
        long[] many = Enumerable.Range(0, Lines).Select(_ => Add(log, Many)).ToArray();
        for (int index = 0; index < Lines; index++)
        {
            Add(log, RuntimeEventKind.TelemetrySample);
        }

        IReadOnlyList<RuntimeEvent> events = log.Snapshot().Events;

        Assert.AreEqual(Places, events.Count);
        CollectionAssert.IsSubsetOf(
            others,
            events.Select(item => item.Sequence).ToArray(),
            "A line of another rare kind is gone.");
        CollectionAssert.IsSubsetOf(
            many[^KeptOfEachRareKind..],
            events.Select(item => item.Sequence).ToArray(),
            "One of the newest lines of the kind that came so often is gone.");
        Assert.IsTrue(
            events.Count(item => Routine.Contains(item.Kind)) >= Places - PlacesForRareLines,
            "The rare lines took more than their share.");
    }

    /// <summary>A night with Dynamic off: only rare lines come, and there is room for them.</summary>
    [TestMethod]
    public void RareLinesMayUseEveryFreePlace()
    {
        var log = new BoundedRuntimeEventLog();
        Add(log, RuntimeEventKind.SessionStarted);
        AddMany(log, RuntimeEventKind.PowerNotice, 1000);

        IReadOnlyList<RuntimeEvent> events = log.Snapshot().Events;

        Assert.AreEqual(1001, events.Count, "A line is gone although there was room.");
    }

    [TestMethod]
    public void RoutineLinesTakeTheirPlacesBackOneByOne()
    {
        var log = new BoundedRuntimeEventLog();
        long start = Add(log, RuntimeEventKind.SessionStarted);
        long[] notices = AddMany(log, RuntimeEventKind.PowerNotice, 1000);
        for (int index = 0; index < 3000; index++)
        {
            Add(log, RuntimeEventKind.TelemetrySample);
            (long total, IReadOnlyList<RuntimeEvent> now) = log.Snapshot();
            Assert.AreEqual(
                Math.Min(total, Places),
                now.Count,
                $"More lines went than had to, after {total} lines.");
            Assert.AreEqual(total, now[^1].Sequence);
        }

        IReadOnlyList<RuntimeEvent> events = log.Snapshot().Events;

        Assert.AreEqual(Places, events.Count);
        Assert.AreEqual(
            Places - PlacesForRareLines,
            events.Count(item => Routine.Contains(item.Kind)));
        long[] numbers = events.Select(item => item.Sequence).ToArray();
        CollectionAssert.Contains(numbers, start, "The start is gone.");
        CollectionAssert.IsSubsetOf(
            notices[^KeptOfEachRareKind..],
            numbers,
            "One of the newest notices is gone.");
    }

    [TestMethod]
    public void OneRareKindAloneFillsTheWholeList()
    {
        var log = new BoundedRuntimeEventLog();
        long[] notices = AddMany(log, RuntimeEventKind.PowerNotice, 3000);

        CollectionAssert.AreEqual(
            notices[^Places..],
            log.Snapshot().Events.Select(item => item.Sequence).ToArray());
    }

    [TestMethod]
    public void OldRoutineLinesGoBeforeNewerRareLines()
    {
        const RuntimeEventKind Control = RuntimeEventKind.TelemetrySample;
        var log = new BoundedRuntimeEventLog();
        AddMany(log, Control, 3000);

        AddMany(log, RuntimeEventKind.PowerNotice, 1000);
        AssertHolds(rare: 1000, routine: 1048);

        AddMany(log, Control, 1047);
        AssertHolds(rare: 1000, routine: 1048);

        AddMany(log, Control, 1792 - 1047);
        AssertHolds(rare: PlacesForRareLines, routine: Places - PlacesForRareLines);

        void AssertHolds(int rare, int routine)
        {
            (long total, IReadOnlyList<RuntimeEvent> events) = log.Snapshot();
            int found = events.Count(item => Routine.Contains(item.Kind));
            Assert.AreEqual(rare, events.Count - found, $"Rare lines, after {total} lines.");
            Assert.AreEqual(routine, found, $"Routine lines, after {total} lines.");
        }
    }

    /// <summary>
    /// Any history, compared with a list that simply keeps the newest lines. The numbers are
    /// random, but the same in every run.
    /// </summary>
    [TestMethod]
    public void NoFewerRareLinesThanAmongTheNewest()
    {
        RuntimeEventKind[] kinds = Enum.GetValues<RuntimeEventKind>();
        int[] lengths = [1, 2, 5, 20, 60];
        foreach (int places in Enumerable.Range(8, 57).Append(256))
        {
            var random = new Random(places);
            var log = new BoundedRuntimeEventLog(places);
            var newest = new Queue<RuntimeEventKind>();
            while (log.Snapshot().TotalCount < 20 * places)
            {
                RuntimeEventKind kind = kinds[random.Next(kinds.Length)];
                int length = lengths[random.Next(lengths.Length)];
                for (int index = 0; index < length; index++)
                {
                    Add(log, kind);
                    newest.Enqueue(kind);
                    if (newest.Count > places)
                    {
                        newest.Dequeue();
                    }

                    Check(log, newest, places);
                }
            }
        }

        static void Check(
            BoundedRuntimeEventLog log,
            Queue<RuntimeEventKind> newest,
            int places)
        {
            (long total, IReadOnlyList<RuntimeEvent> events) = log.Snapshot();
            string where = $"A list with {places} places, after {total} lines.";
            Assert.AreEqual(newest.Count, events.Count, where);
            Assert.AreEqual(total, events[^1].Sequence, where);
            Assert.IsTrue(
                events.Count(item => !Routine.Contains(item.Kind)) >=
                    newest.Count(kind => !Routine.Contains(kind)),
                $"Fewer rare lines than among the newest. {where}");
            RuntimeEvent[] fromRoutineOn = events
                .SkipWhile(item => !Routine.Contains(item.Kind))
                .ToArray();
            if (fromRoutineOn.Length > 0)
            {
                Assert.AreEqual(
                    total - fromRoutineOn[0].Sequence + 1,
                    fromRoutineOn.Length,
                    $"A number is missing after the oldest routine line. {where}");
            }
        }
    }

    /// <summary>The list is full from the evening when the first line of the night comes.</summary>
    [TestMethod]
    public async Task ANightAfterAnEveningWithDynamicKeepsEveryRareLine()
    {
        const int Notices = 300;
        const long CyclesOfAQuarterHour = 1800;
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        runtime.StartThermalControl();
        await runtime.RunScheduledAsync(
            CancellationToken.None,
            maximumCycles: CyclesOfAQuarterHour);
        _ = await runtime.StopThermalControlAsync();
        Assert.IsTrue(
            runtime.GetStatus().TotalEventCount > Places,
            "The evening must fill the list.");

        for (int index = 0; index < Notices; index++)
        {
            Notice(runtime, $"notice {index}");
        }

        AssertAllThere("after the night");

        // What a press on a button writes.
        rig.Hardware.EmitExchanges(12);
        AssertAllThere("after a press in the morning");

        void AssertAllThere(string when)
        {
            IReadOnlyList<RuntimeEvent> events = runtime.GetStatus().RecentEvents;
            Assert.AreEqual(Notices, events.Count(item => item is PowerNoticeEvent), when);
            Assert.AreEqual(1, events.Count(item => item is SessionStartedEvent), when);
        }
    }

    [TestMethod]
    public void EveryKindThatIsNotRoutineIsKept()
    {
        foreach (RuntimeEventKind kind in Enum.GetValues<RuntimeEventKind>())
        {
            var log = new BoundedRuntimeEventLog();
            long line = Add(log, kind);
            for (int index = 0; index < 2 * Places; index++)
            {
                Add(log, RuntimeEventKind.ProtocolExchange);
            }

            bool kept = log.Snapshot().Events.Any(item => item.Sequence == line);

            Assert.AreEqual(!Routine.Contains(kind), kept, $"Kept or not: {kind}.");
        }
    }

    /// <summary>The app, opened while Dynamic runs: it reads while more lines come.</summary>
    [TestMethod]
    public async Task AReaderFromTheBeginningGetsTheRareLinesFirst()
    {
        const int Notices = 40;
        const int LinesBetweenTwoAnswers = 14;
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        Assert.IsTrue(runtime.InitializeHost());
        await using var dispatcher = new RuntimeIpcDispatcher(runtime);
        var notices = new List<long>();
        for (int index = 0; index < Notices; index++)
        {
            notices.Add(Notice(runtime, $"notice {index}"));
            rig.Hardware.EmitExchanges(10);
        }

        rig.Hardware.EmitExchanges(3000);

        var received = new List<RuntimeEventDto>();
        long place = 0;
        bool arrived = false;
        for (int answers = 0; answers < 2000 && !arrived; answers++)
        {
            RuntimeEventBatchDto batch = await AskAsync(dispatcher, place);
            Assert.IsFalse(batch.GapDetected, $"A gap is reported after line {place}.");
            received.AddRange(batch.Events);
            place = batch.Events[^1].Sequence;
            arrived = place == batch.LatestAvailableSequence;
            rig.Hardware.EmitExchanges(LinesBetweenTwoAnswers);
        }

        Assert.IsTrue(arrived, "The reader never got to the newest line.");
        AssertRising(received.Select(item => item.Sequence));
        CollectionAssert.AreEqual(
            notices,
            received.TakeWhile(item => !IsRoutine(item))
                .Where(item => item.Kind == nameof(RuntimeEventKind.PowerNotice))
                .Select(item => item.Sequence)
                .ToArray(),
            "The rare lines must come first, and all of them.");
        long[] rest = received.SkipWhile(item => !IsRoutine(item))
            .Select(item => item.Sequence)
            .ToArray();
        Assert.AreEqual(rest.Length, rest[^1] - rest[0] + 1, "A line of the rest is missing.");
    }

    [TestMethod]
    public async Task AReaderThatFellBehindIsToldAndGetsTheRareLines()
    {
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        Assert.IsTrue(runtime.InitializeHost());
        await using var dispatcher = new RuntimeIpcDispatcher(runtime);
        rig.Hardware.EmitExchanges(100);
        long place = runtime.GetStatus().TotalEventCount;
        rig.Hardware.EmitExchanges(10);
        var notices = new List<long>();
        for (int index = 0; index < 3; index++)
        {
            notices.Add(Notice(runtime, $"notice {index}"));
            rig.Hardware.EmitExchanges(1000);
        }

        rig.Hardware.EmitExchanges(Places);

        RuntimeEventBatchDto first = await AskAsync(dispatcher, place);

        Assert.IsTrue(first.GapDetected, "Lines are missing, and the reader is not told.");
        Assert.AreEqual(
            notices[0],
            first.OldestAvailableSequence,
            "The oldest line named must be the first one after the reader's place.");
        CollectionAssert.AreEqual(
            notices,
            first.Events.Select(item => item.Sequence).ToArray());

        place = first.Events[^1].Sequence;
        for (int answers = 0; answers < 200 && place < first.LatestAvailableSequence; answers++)
        {
            RuntimeEventBatchDto next = await AskAsync(dispatcher, place);
            Assert.IsFalse(next.GapDetected, "One gap is reported once.");
            AssertRising(next.Events.Select(item => item.Sequence).Prepend(place));
            place = next.Events[^1].Sequence;
        }

        Assert.AreEqual(first.LatestAvailableSequence, place);
    }

    [TestMethod]
    public async Task AReaderThatKeepsUpMissesNothing()
    {
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime(eventCapacity: 64);
        Assert.IsTrue(runtime.InitializeHost());
        await using var dispatcher = new RuntimeIpcDispatcher(runtime);
        rig.Hardware.EmitExchanges(1);
        long place = runtime.GetStatus().TotalEventCount;

        for (int round = 0; round < 200; round++)
        {
            rig.Hardware.EmitExchanges(round % 8);
            Notice(runtime, $"notice {round}");
            rig.Hardware.EmitExchanges(round % 5);
            int added = (round % 8) + 1 + (round % 5);

            RuntimeEventBatchDto batch = await AskAsync(dispatcher, place);

            Assert.IsFalse(batch.GapDetected, $"A gap is reported in round {round}.");
            CollectionAssert.AreEqual(
                Enumerable.Range(1, added).Select(number => place + number).ToArray(),
                batch.Events.Select(item => item.Sequence).ToArray());
            place += added;
            Assert.AreEqual(place, batch.LatestAvailableSequence);
        }
    }

    /// <summary>Clients take a newest number that went down for a service that has restarted.</summary>
    [TestMethod]
    public void TheNewestLineIsAlwaysThereAndItsNumberIsTheCount()
    {
        RuntimeEventKind[] kinds = Enum.GetValues<RuntimeEventKind>();
        for (int places = 1; places <= 40; places++)
        {
            var random = new Random(places);
            var log = new BoundedRuntimeEventLog(places);
            for (int count = 1; count <= 500; count++)
            {
                Add(log, kinds[random.Next(kinds.Length)]);

                (long total, IReadOnlyList<RuntimeEvent> events) = log.Snapshot();

                Assert.AreEqual(count, total);
                Assert.AreEqual(total, events[^1].Sequence, $"A list with {places} places.");
                Assert.IsTrue(events.Count <= places);
                AssertRising(events.Select(item => item.Sequence));
            }
        }
    }

    [TestMethod]
    public async Task TheClientFollowsDynamicOverMissingNumbers()
    {
        var session = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        RuntimeStatusDto running = RuntimeIpcDtoMapper.ToSummaryDto(runtime.GetStatus()) with
        {
            State = nameof(RuntimeState.Running),
            SessionId = session,
            TotalEventCount = 900
        };
        var ipc = new AnsweringIpcClient(
            running,
            [
                new RuntimeEventBatchDto(
                    running with { TotalEventCount = 5002 },
                    [
                        Line(RuntimeEventKind.PowerNotice, 900),
                        Line(RuntimeEventKind.RecoveryResult, 901)
                    ],
                    900,
                    5002,
                    false),
                new RuntimeEventBatchDto(
                    running with { TotalEventCount = 5002 },
                    [
                        Line(RuntimeEventKind.TelemetrySample, 5000),
                        Line(RuntimeEventKind.ThermalDecision, 5001),
                        Line(RuntimeEventKind.TelemetrySample, 5002)
                    ],
                    5000,
                    5002,
                    false),
                new RuntimeEventBatchDto(
                    running with
                    {
                        State = nameof(RuntimeState.Stopped),
                        TotalEventCount = 5003
                    },
                    [Line(RuntimeEventKind.SessionStopped, 5003)],
                    5003,
                    5003,
                    false)
            ]);
        var received = new List<long>();

        RuntimeThermalClientResult result = await new RuntimeThermalClient(ipc, TimeSpan.Zero)
            .RunAsync("default", eventReceived: item => received.Add(item.Sequence))
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(RuntimeThermalClientOutcome.Stopped, result.Outcome, result.Message);
        CollectionAssert.AreEqual(new long[] { 900, 901, 5000, 5001, 5002, 5003 }, received);
        CollectionAssert.AreEqual(new long[] { 899, 901, 5002 }, ipc.Places);

        RuntimeEventDto Line(RuntimeEventKind kind, long number) => new(
            kind.ToString(),
            number,
            DateTimeOffset.UnixEpoch.AddMilliseconds(number),
            $"line {number}",
            SessionId: kind == RuntimeEventKind.SessionStopped ? session : null);
    }

    /// <summary>Until now an answer was mostly short lines. Now it can be sixteen long ones.</summary>
    [TestMethod]
    public async Task SixteenLongRareLinesFitIntoOneAnswer()
    {
        const int Length = 1000;
        const string Sentence = "The performance state was not put back, and the service says why. ";
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        await using var dispatcher = new RuntimeIpcDispatcher(runtime);
        string message = string.Concat(Enumerable.Repeat(Sentence, Length))[..Length];
        long place = runtime.GetStatus().TotalEventCount;
        for (int index = 0; index < RuntimeIpcDispatcher.MaximumEventBatchSize; index++)
        {
            Notice(runtime, message);
        }

        RuntimeIpcResponse response = await SendAsync(dispatcher, place);

        var batch = (RuntimeEventBatchDto)response.Data!;
        Assert.AreEqual(RuntimeIpcDispatcher.MaximumEventBatchSize, batch.Events.Count);
        Assert.IsTrue(batch.Events.All(item => item.Message.Length == Length));
        int bytes = Encoding.UTF8.GetByteCount(RuntimeIpcDispatcher.SerializeResponse(response));
        Assert.IsTrue(
            bytes < RuntimeIpcDispatcher.MaximumMessageBytes,
            $"The answer has {bytes} bytes.");
    }

    private static long Add(BoundedRuntimeEventLog log, RuntimeEventKind kind) =>
        log.Add(number => new AnyLine(kind, number)).Sequence;

    private static long[] AddMany(BoundedRuntimeEventLog log, RuntimeEventKind kind, int count) =>
        Enumerable.Range(0, count).Select(_ => Add(log, kind)).ToArray();

    /// <summary>Writes one line about sleep or the screen and says which number it got.</summary>
    private static long Notice(BladeRuntime runtime, string message)
    {
        runtime.NotePowerNotice(message);
        return runtime.GetStatus().TotalEventCount;
    }

    private static bool IsRoutine(RuntimeEventDto item) =>
        Routine.Any(kind => kind.ToString() == item.Kind);

    private static void AssertRising(IEnumerable<long> numbers)
    {
        long previous = 0;
        foreach (long number in numbers)
        {
            Assert.IsTrue(number > previous, $"Line {number} stands after line {previous}.");
            previous = number;
        }
    }

    private static async Task<RuntimeEventBatchDto> AskAsync(
        RuntimeIpcDispatcher dispatcher,
        long place)
    {
        RuntimeIpcResponse response = await SendAsync(dispatcher, place);
        var batch = (RuntimeEventBatchDto)response.Data!;
        Assert.IsTrue(batch.Events.Count <= RuntimeIpcDispatcher.MaximumEventBatchSize);
        Assert.AreEqual(batch.Status.TotalEventCount, batch.LatestAvailableSequence);
        return batch;
    }

    private static async Task<RuntimeIpcResponse> SendAsync(
        RuntimeIpcDispatcher dispatcher,
        long place)
    {
        RuntimeIpcResponse response = await dispatcher.DispatchAsync(new RuntimeIpcRequest(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            RuntimeIpcOperation.GetRuntimeEvents,
            JsonSerializer.SerializeToElement(new GetRuntimeEventsRequest(place))));
        Assert.IsTrue(response.Succeeded, response.Error);
        return response;
    }

    /// <summary>A line of any kind, also of one that is added later.</summary>
    private sealed record AnyLine(RuntimeEventKind LineKind, long Number)
        : RuntimeEvent(LineKind, Number, DateTimeOffset.UnixEpoch, LineKind.ToString());

    /// <summary>A service that says Dynamic has started and then gives the answers in turn.</summary>
    private sealed class AnsweringIpcClient(
        RuntimeStatusDto started,
        RuntimeEventBatchDto[] answers) : IRuntimeIpcClient
    {
        internal List<long> Places { get; } = [];

        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            object data = started;
            if (operation != RuntimeIpcOperation.StartThermalControl)
            {
                Assert.AreEqual(RuntimeIpcOperation.GetRuntimeEvents, operation);
                data = answers[Places.Count];
                Places.Add(((GetRuntimeEventsRequest)payload!).AfterSequence);
            }

            return Task.FromResult(new RuntimeIpcResponse(1, Guid.NewGuid(), true, data, null));
        }
    }
}
