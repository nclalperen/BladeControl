using System.Text;
using System.Text.Json;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The rare lines of the event list, such as a sleep or a start, while Dynamic or a watched Fixed
/// writes hundreds of ordinary ones a minute, and what a client that reads the list is told.
/// </summary>
[TestClass]
public sealed class RareLinesTests
{
    private const int Places = 2048;
    private const int OlderOfARareKind = 256;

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
        AssertRising(BothLists(status).Select(item => item.Sequence));

        long sleep = NumberOf("the sleep", item => item is PowerNoticeEvent);
        long start = NumberOf("the start", item => item is SessionStartedEvent);
        long limits = NumberOf("the confirmed limits", item =>
            item is RecoveryResultEvent &&
            item.Message.Contains("limits confirmed for", StringComparison.Ordinal));
        AssertRising([sleep, start, limits]);

        long NumberOf(string line, Func<RuntimeEvent, bool> isIt)
        {
            RuntimeEvent? found = BothLists(status).FirstOrDefault(isIt);
            Assert.IsNotNull(found, $"The line of {line} is gone.");
            return found.Sequence;
        }
    }

    /// <summary>
    /// A watched Fixed runs the same loop. A single hot reading every 50 seconds raises the fans and
    /// never ends it, and neither that nor the hour itself writes a rare line again and again.
    /// </summary>
    [TestMethod]
    public async Task AnHourOfFixedLeavesTheRareLinesInTheList()
    {
        const long CyclesOfAnHour = 7200;
        const long ReadingsBetweenTwoJumps = 100;
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        rig.Telemetry.BeforeRead = reading =>
            rig.Telemetry.FixedCpuTemperature = reading % ReadingsBetweenTwoJumps == 0 ? 95 : 55;
        await using BladeRuntime runtime = rig.CreateRuntime();
        runtime.NotePowerNotice("Windows says the laptop is going to sleep.");
        SessionKind.Fixed.Start(runtime);
        var rare = new List<RuntimeEvent>();
        int raised = 0;
        runtime.EventPublished += item =>
        {
            if (!Routine.Contains(item.Kind))
            {
                rare.Add(item);
            }

            raised += item is FanTargetChangedEvent { TargetRpm: 5000 } ? 1 : 0;
        };

        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: CyclesOfAnHour);

        RuntimeStatus status = runtime.GetStatus();
        Assert.IsTrue(status.FixedProtection.IsWatching, "Fixed must be on for the whole hour.");
        Assert.IsTrue(status.TotalEventCount > 4 * Places, "The hour must fill the list.");
        Assert.IsTrue(raised > 60, $"The fans were raised {raised} times.");
        Assert.AreEqual(
            1,
            rare.Count,
            string.Join(Environment.NewLine, rare.Take(10).Select(item => item.Message)));
        StringAssert.Contains(rare[0].Message, "limits confirmed for");
        RuntimeEvent[] kept = BothLists(status);
        Assert.IsTrue(kept.Any(item => item is PowerNoticeEvent), "The line of the sleep is gone.");
        Assert.IsTrue(
            kept.Any(item => item.Sequence == rare[0].Sequence),
            "The line of the confirmed limits is gone.");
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

        (long total, IReadOnlyList<RuntimeEvent> events, IReadOnlyList<RuntimeEvent> olderRare) =
            log.Snapshot();

        CollectionAssert.AreEqual(
            Enumerable.Range(1, Places).Select(index => total - Places + index).ToArray(),
            events.Select(item => item.Sequence).ToArray(),
            "The newest lines must all be there.");
        CollectionAssert.AreEqual(
            others.Concat(many[^OlderOfARareKind..]).ToArray(),
            olderRare.Select(item => item.Sequence).ToArray(),
            "The older lines must be those of the other rare kinds and the newest of this one.");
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
    public void OneRareKindAloneFillsTheWholeList()
    {
        var log = new BoundedRuntimeEventLog();
        long[] notices = AddMany(log, RuntimeEventKind.PowerNotice, 3000);

        CollectionAssert.AreEqual(
            notices[^Places..],
            log.Snapshot().Events.Select(item => item.Sequence).ToArray());
    }

    /// <summary>
    /// First every order of one routine and two rare kinds, then random orders of all kinds. The
    /// random numbers are the same in every run.
    /// </summary>
    [TestMethod]
    public void EveryOrderOfLinesGivesWhatTheRuleSays()
    {
        const int Lines = 8;
        RuntimeEventKind[] three =
        [
            RuntimeEventKind.TelemetrySample,
            RuntimeEventKind.PowerNotice,
            RuntimeEventKind.RecoveryResult
        ];
        int orders = (int)Math.Pow(three.Length, Lines);
        for (int order = 0; order < orders; order++)
        {
            int rest = order;
            var kinds = new RuntimeEventKind[Lines];
            for (int index = 0; index < Lines; index++)
            {
                kinds[index] = three[rest % three.Length];
                rest /= three.Length;
            }

            Check(kinds, places: 3, olderOfARareKind: 2);
        }

        for (int seed = 0; seed < 100; seed++)
        {
            var random = new Random(seed);
            int places = random.Next(1, 65);
            int olderOfARareKind = random.Next(1, 13);
            Check(RandomOrder(random, lines: 600), places, olderOfARareKind);
        }

        static void Check(RuntimeEventKind[] kinds, int places, int olderOfARareKind)
        {
            var log = new BoundedRuntimeEventLog(places, olderOfARareKind);
            for (int count = 1; count <= kinds.Length; count++)
            {
                Add(log, kinds[count - 1]);

                (long total,
                    IReadOnlyList<RuntimeEvent> events,
                    IReadOnlyList<RuntimeEvent> olderRare) = log.Snapshot();

                (long[] older, long[] newest) =
                    WhatTheRuleSays(kinds.AsSpan(0, count), places, olderOfARareKind);
                Assert.AreEqual(count, total);
                if (!events.Select(item => item.Sequence).SequenceEqual(newest) ||
                    !olderRare.Select(item => item.Sequence).SequenceEqual(older))
                {
                    Assert.Fail(
                        $"{places} places, {olderOfARareKind} older of a rare kind, after " +
                        $"{string.Join(", ", kinds.Take(count))}: there are " +
                        $"[{Numbers(olderRare)}] and [{Numbers(events)}], but there should be " +
                        $"[{string.Join(", ", older)}] and [{string.Join(", ", newest)}].");
                }
            }
        }

        static string Numbers(IReadOnlyList<RuntimeEvent> events) =>
            string.Join(", ", events.Select(item => item.Sequence));
    }

    /// <summary>
    /// What a client is told, wherever it stands. What should be there is worked out from the
    /// whole history, not taken from the two lists.
    /// </summary>
    [TestMethod]
    public async Task EveryPlaceGetsTheNextLinesAndOnlyATrueGap()
    {
        const int Lines = 200;
        var rig = new RuntimeLifecycleTests.RuntimeRig();
        await using BladeRuntime runtime = rig.CreateRuntime();
        RuntimeStatus status = runtime.GetStatus();
        for (int seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            int places = random.Next(1, 41);
            int olderOfARareKind = random.Next(1, 7);
            RuntimeEventKind[] kinds = RandomOrder(random, Lines);
            var log = new BoundedRuntimeEventLog(places, olderOfARareKind);
            for (int count = 1; count <= Lines; count++)
            {
                Add(log, kinds[count - 1]);
                if (count % 10 != 0)
                {
                    continue;
                }

                (long total,
                    IReadOnlyList<RuntimeEvent> events,
                    IReadOnlyList<RuntimeEvent> olderRare) = log.Snapshot();
                RuntimeStatus now = status with
                {
                    TotalEventCount = total,
                    RecentEvents = events,
                    OlderRareEvents = olderRare
                };
                (long[] older, long[] newest) =
                    WhatTheRuleSays(kinds.AsSpan(0, count), places, olderOfARareKind);
                long[] there = [.. older, .. newest];
                for (long place = 0; place <= total; place++)
                {
                    CheckAnswer(
                        RuntimeIpcDtoMapper.ToEventBatch(
                            now,
                            place,
                            RuntimeIpcDispatcher.MaximumEventBatchSize),
                        there,
                        place,
                        total,
                        places,
                        $"Seed {seed}, {places} places, {olderOfARareKind} older of a rare kind, " +
                        $"{total} lines, a client at {place}.");
                }
            }
        }

        static void CheckAnswer(
            RuntimeEventBatchDto batch,
            long[] there,
            long place,
            long total,
            int places,
            string where)
        {
            long[] next = there.Where(number => number > place).ToArray();
            long[] received = batch.Events.Select(item => item.Sequence).ToArray();

            Assert.IsTrue(
                received.Length <= RuntimeIpcDispatcher.MaximumEventBatchSize,
                $"Too many lines. {where}");
            Assert.AreEqual(next.Length > 0, received.Length > 0, $"Lines or none. {where}");
            CollectionAssert.AreEqual(
                next.Take(received.Length).ToArray(),
                received,
                $"Not the next lines. {where}");

            bool linesAreGone = next.Length < total - place;
            Assert.AreEqual(
                place > 0 && linesAreGone && !there.Contains(place),
                batch.GapDetected,
                $"A gap or none. {where}");
            if (total - place <= places)
            {
                Assert.IsFalse(batch.GapDetected, $"Nothing is missing. {where}");
                CollectionAssert.AreEqual(
                    Enumerable.Range(1, received.Length).Select(index => place + index).ToArray(),
                    received,
                    $"A line is left out. {where}");
            }

            Assert.AreEqual(
                next.Length > 0 ? next[0] : total,
                batch.OldestAvailableSequence,
                $"The oldest line named. {where}");

            // What the clients check: RuntimeThermalClient and the app.
            Assert.AreEqual(total, batch.LatestAvailableSequence, where);
            Assert.AreEqual(total, batch.Status.TotalEventCount, where);
            Assert.IsTrue(
                batch.OldestAvailableSequence > 0 &&
                batch.OldestAvailableSequence <= batch.LatestAvailableSequence &&
                received.All(number => number >= batch.OldestAvailableSequence),
                $"The oldest line named is {batch.OldestAvailableSequence}. {where}");
        }
    }

    /// <summary>
    /// Otherwise the first rare event that has to make room would fail in the control loop.
    /// </summary>
    [TestMethod]
    public void NoPlaceForARareKindIsRefusedWhenTheListIsMade()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(
            () => new BoundedRuntimeEventLog(capacity: 8, olderOfARareKind: 0));
    }

    /// <summary>
    /// The number of a line decides its kind here. So what a snapshot must hold follows from its
    /// count alone, whichever thread wrote the lines and whenever it was taken.
    /// </summary>
    [TestMethod]
    public async Task EverySnapshotHasBothListsFromOneMoment()
    {
        const int PlacesHere = 16;
        const int OlderHere = 3;
        const int Writers = 4;
        const int Snapshots = 5000;
        const long EnoughLines = 10_000;

        // Holds the newest lines and three older ones of both rare kinds many times over.
        const int LookBack = 200;
        var log = new BoundedRuntimeEventLog(PlacesHere, OlderHere);
        using var enough = new CancellationTokenSource();
        Task[] adding = Enumerable.Range(0, Writers)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    while (!enough.IsCancellationRequested)
                    {
                        log.Add(number => new AnyLine(KindOf(number), number));
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default))
            .ToArray();

        string? fault = null;
        long lines = 0;
        try
        {
            // A writer only ends by itself when it failed. Then waiting for it below says why.
            for (int taken = 0;
                fault is null && (taken < Snapshots || lines < EnoughLines) &&
                    !adding.Any(writer => writer.IsCompleted);
                taken++)
            {
                (lines,
                    IReadOnlyList<RuntimeEvent> events,
                    IReadOnlyList<RuntimeEvent> olderRare) = log.Snapshot();
                fault = FindFault(lines, events, olderRare);
            }
        }
        finally
        {
            enough.Cancel();
            await Task.WhenAll(adding);
        }

        Assert.IsNull(fault, fault);

        static RuntimeEventKind KindOf(long number) =>
            number % 5 == 0 ? RuntimeEventKind.PowerNotice
            : number % 7 == 0 ? RuntimeEventKind.RecoveryResult
            : RuntimeEventKind.TelemetrySample;

        static string? FindFault(
            long total,
            IReadOnlyList<RuntimeEvent> events,
            IReadOnlyList<RuntimeEvent> olderRare)
        {
            int looked = (int)Math.Min(total, LookBack);
            long before = total - looked;
            RuntimeEventKind[] kinds = Enumerable.Range(1, looked)
                .Select(index => KindOf(before + index))
                .ToArray();
            (long[] older, long[] newest) = WhatTheRuleSays(kinds, PlacesHere, OlderHere);
            long[] expected = older.Concat(newest).Select(number => before + number).ToArray();
            long[] found = olderRare.Concat(events).Select(item => item.Sequence).ToArray();
            return olderRare.Count == older.Length && found.SequenceEqual(expected)
                ? null
                : $"After {total} lines there are [{string.Join(", ", found)}], " +
                    $"but there should be [{string.Join(", ", expected)}].";
        }
    }

    /// <summary>Both lists are full, and the next line to make room is a rare one.</summary>
    [TestMethod]
    public void ALineThatCannotBeBuiltChangesNothing()
    {
        const int Lines = 9;
        var log = new BoundedRuntimeEventLog(capacity: 3, olderOfARareKind: 2);
        AddMany(log, RuntimeEventKind.PowerNotice, Lines);

        Assert.ThrowsException<InvalidOperationException>(
            () => log.Add(_ => throw new InvalidOperationException("This line cannot be built.")));

        AssertHolds(Lines, older: [5, 6], newest: [7, 8, 9]);

        Assert.AreEqual(Lines + 1, Add(log, RuntimeEventKind.PowerNotice), "A number is used up.");
        AssertHolds(Lines + 1, older: [6, 7], newest: [8, 9, 10]);

        void AssertHolds(long count, long[] older, long[] newest)
        {
            (long total,
                IReadOnlyList<RuntimeEvent> events,
                IReadOnlyList<RuntimeEvent> olderRare) = log.Snapshot();
            Assert.AreEqual(count, total);
            CollectionAssert.AreEqual(older, olderRare.Select(item => item.Sequence).ToArray());
            CollectionAssert.AreEqual(newest, events.Select(item => item.Sequence).ToArray());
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
            IReadOnlyList<RuntimeEvent> events = BothLists(runtime.GetStatus());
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

            (_, IReadOnlyList<RuntimeEvent> events, IReadOnlyList<RuntimeEvent> olderRare) =
                log.Snapshot();
            bool kept = olderRare.Concat(events).Any(item => item.Sequence == line);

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

                (long total, IReadOnlyList<RuntimeEvent> events, _) = log.Snapshot();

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

    /// <summary>
    /// The rule, worked out from the whole history: the newest lines, and of the older ones the
    /// newest of each rare kind.
    /// </summary>
    private static (long[] Older, long[] Newest) WhatTheRuleSays(
        ReadOnlySpan<RuntimeEventKind> history,
        int places,
        int olderOfARareKind)
    {
        int olderLines = Math.Max(0, history.Length - places);
        var older = new List<long>();
        var found = new Dictionary<RuntimeEventKind, int>();
        for (int index = olderLines - 1; index >= 0; index--)
        {
            RuntimeEventKind kind = history[index];
            int newer = found.GetValueOrDefault(kind);
            if (!Routine.Contains(kind) && newer < olderOfARareKind)
            {
                found[kind] = newer + 1;
                older.Insert(0, index + 1);
            }
        }

        long[] newest = Enumerable.Range(olderLines + 1, history.Length - olderLines)
            .Select(number => (long)number)
            .ToArray();
        return ([.. older], newest);
    }

    /// <summary>All kinds, now one line of a kind and now many in a row.</summary>
    private static RuntimeEventKind[] RandomOrder(Random random, int lines)
    {
        RuntimeEventKind[] kinds = Enum.GetValues<RuntimeEventKind>();
        int[] lengths = [1, 1, 1, 2, 5, 20, 60];
        var order = new List<RuntimeEventKind>();
        while (order.Count < lines)
        {
            order.AddRange(Enumerable.Repeat(
                kinds[random.Next(kinds.Length)],
                lengths[random.Next(lengths.Length)]));
        }

        return order.Take(lines).ToArray();
    }

    private static RuntimeEvent[] BothLists(RuntimeStatus status) =>
        [.. status.OlderRareEvents, .. status.RecentEvents];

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
