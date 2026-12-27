using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>
/// The app names the mode that is on also while it still fetches the lines from before, also when
/// two readings overlap, and also when Dynamic was started elsewhere. And it reads the laptop no
/// more often than that needs, because each reading holds up Dynamic. What is new has to be answered
/// twice, so that is two questions.
/// </summary>
[TestClass]
public sealed class ChangeAtOnceTests
{
    /// <summary>More than the service keeps of the newest ones, as after a long Dynamic.</summary>
    private const int LongDynamic = 3000;

    /// <param name="polls">Before the change. Lines are asked for on every second poll.</param>
    /// <param name="linesBefore">Written after the last poll, before the line about the change.</param>
    /// <param name="linesAfter">Written after it, before the next poll.</param>
    [DataTestMethod]
    [DataRow(3, 0, 0)]
    [DataRow(4, 0, 0)]
    [DataRow(4, 0, 40)]
    [DataRow(4, 40, 0)]
    [DataRow(3, 40, 40)]
    public async Task AChangeIsNamedWithinTwoPollsWhileOldLinesAreFetched(
        int polls,
        int linesBefore,
        int linesAfter)
    {
        using var bench = new Bench(LongDynamic);
        await bench.PollAsync(polls);
        Assert.AreEqual("Balanced", bench.ModeInUse);
        Assert.AreEqual(2, bench.Service.Readings);

        bench.Service.Write(linesBefore);
        bench.Service.ChangeOutside("Silent");
        bench.Service.Write(linesAfter);
        await bench.PollAsync(2);

        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(4, bench.Service.Readings);
        Assert.IsFalse(bench.HasEveryLine, "The old ones are still being fetched.");

        await bench.CatchUpAsync();
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(4, bench.Service.Readings, "The line's turn in the list says nothing new.");
    }

    /// <summary>Dynamic goes on writing, so the change is not always among the newest lines.</summary>
    [TestMethod]
    public async Task EveryOneOfSeveralChangesIsReadOnce()
    {
        using var bench = new Bench(LongDynamic);
        await bench.PollAsync(4);
        int readings = 2;
        foreach (string mode in new[] { "Silent", "Custom", "Balanced" })
        {
            bench.Service.ChangeOutside(mode);
            for (int poll = 0; poll < 6; poll++)
            {
                bench.Service.Write(9);
                await bench.PollAsync(1);
            }

            Assert.AreEqual(mode, bench.ModeInUse);
            readings += 2;
            Assert.AreEqual(readings, bench.Service.Readings, mode);
        }

        Assert.IsFalse(bench.HasEveryLine);
    }

    /// <summary>Some seconds after a change the service confirms its limits. That is no other change.</summary>
    [TestMethod]
    public async Task ConfirmedLimitsAreNotReadAsAChange()
    {
        using var bench = new Bench(LongDynamic);
        await bench.PollAsync(4);
        bench.Service.ConfirmLimits();
        await bench.PollAsync(4);
        Assert.AreEqual(2, bench.Service.Readings);
        Assert.IsFalse(bench.HasEveryLine, "The old ones are still being fetched.");

        bench.Service.ChangeOutside("Silent");
        bench.Service.ConfirmLimits();
        await bench.PollAsync(2);
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(4, bench.Service.Readings);

        await bench.CatchUpAsync();
        Assert.AreEqual(4, bench.Service.Readings);
    }

    [TestMethod]
    public async Task TheListGetsEveryLineOnceAndInOrder()
    {
        using var bench = new Bench(LongDynamic);
        var received = new List<RuntimeEventDto>();
        bench.Connection.EventsReceived += (events, _) => received.AddRange(events);
        await bench.PollAsync(4);
        bench.Service.Write(20);
        bench.Service.ChangeOutside("Silent");
        bench.Service.Write(20);
        await bench.CatchUpAsync();

        long[] numbers = received.Select(line => line.Sequence).ToArray();
        CollectionAssert.AreEqual(numbers.Distinct().Order().ToArray(), numbers);

        // What the service has dropped meanwhile may be missing.
        CollectionAssert.IsSubsetOf(
            bench.Service.KeptLines.Select(line => line.Sequence).ToArray(),
            numbers);
    }

    [TestMethod]
    public async Task ThereIsASecondRequestOnlyForNewLinesAndOnlyUntilTheListHasCaughtUp()
    {
        using var bench = new Bench(LongDynamic);
        await bench.PollAsync(4);
        int before = bench.Service.LineRequests;
        await bench.PollAsync(10);
        Assert.AreEqual(5, bench.Service.LineRequests - before, "Nothing new was written.");

        await bench.CatchUpAsync();
        before = bench.Service.LineRequests;
        for (int poll = 0; poll < 10; poll++)
        {
            bench.Service.Write(3);
            await bench.PollAsync(1);
        }

        Assert.AreEqual(5, bench.Service.LineRequests - before, "The list has caught up.");

        bench.Service.ChangeOutside("Silent");
        await bench.PollAsync(4);
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(4, bench.Service.Readings);
        Assert.AreEqual(7, bench.Service.LineRequests - before);
    }

    /// <summary>
    /// Refresh asks before the change, and the poll after it. Whichever answer comes first, the
    /// one that was asked for later stands.
    /// </summary>
    /// <param name="laterEndsFirst">In which order the two answers come.</param>
    /// <param name="fails">Which of them is a failure.</param>
    /// <param name="readings">
    /// Questions in all. A failed one is made up for only when nothing later stands. What was asked
    /// before the change is answered differently after it, so that reading asks twice more, also when
    /// the later one has counted by then.
    /// </param>
    [DataTestMethod]
    [DataRow(true, "none", 7)]
    [DataRow(true, "earlier", 5)]
    [DataRow(true, "later", 8)]
    [DataRow(false, "none", 7)]
    [DataRow(false, "earlier", 5)]
    [DataRow(false, "later", 8)]
    public async Task OfTwoReadingsTheOneAskedForLaterStands(
        bool laterEndsFirst,
        string fails,
        int readings)
    {
        using var bench = new Bench(lines: 10);
        await bench.PollAsync(4);
        Assert.AreEqual(2, bench.Service.Readings);

        TaskCompletionSource earlier = bench.Service.HoldNextReading(fails == "earlier");
        Task<bool> refresh = bench.Connection.RefreshProfilesNowAsync(CancellationToken.None);
        bench.Service.ChangeOutside("Silent");
        TaskCompletionSource later = bench.Service.HoldNextReading(fails == "later");
        Task polls = bench.PollAsync(2);
        await UiTestWait.UntilAsync(() => bench.Service.Readings == 4);

        if (laterEndsFirst)
        {
            later.SetResult();
            await polls;
            earlier.SetResult();
            await refresh;
        }
        else
        {
            earlier.SetResult();
            await refresh;
            later.SetResult();
            await polls;
        }

        if (fails != "later")
        {
            Assert.AreEqual("Silent", bench.ModeInUse);
            Assert.IsNull(bench.Connection.LastReadError);
        }

        await bench.PollAsync(4);
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(readings, bench.Service.Readings);
    }

    /// <summary>
    /// The regular look is a reading like any other: an older one does not replace it, and what it
    /// saw still holds when Dynamic starts.
    /// </summary>
    [TestMethod]
    public async Task AnOlderReadingDoesNotReplaceTheRegularLook()
    {
        using var bench = new Bench(lines: 10, state: "Stopped");
        bench.Connection.SetWindowOnScreen(true);
        await bench.PollAsync(2);
        TaskCompletionSource gate = bench.Service.HoldNextReading(fails: false);
        Task<bool> refresh = bench.Connection.RefreshProfilesNowAsync(CancellationToken.None);
        bench.Service.SetMode("Silent");
        bench.Advance(RuntimeConnection.LookInterval);
        await bench.PollAsync(1);
        Assert.AreEqual("Silent", bench.ModeShown);

        gate.SetResult();
        Assert.IsTrue(await refresh, "What is known is newer than what was asked for.");
        Assert.AreEqual("Silent", bench.ModeShown);

        int readings = bench.Service.Readings;
        bench.Service.SetState("Running");
        await bench.PollAsync(4);
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(readings, bench.Service.Readings);
    }

    /// <summary>
    /// The service reports only what changes during Dynamic, not a change made before it, and an old
    /// reading does not tell of that one.
    /// </summary>
    /// <param name="seenStarting">The service refuses to read the laptop as long as it starts.</param>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AfterAStartFromElsewhereItReadsOnceByItself(bool seenStarting)
    {
        using var bench = new Bench(lines: 10, state: "Stopped");
        await bench.PollAsync(2);
        Assert.AreEqual(2, bench.Service.Readings);
        bench.Advance(TimeSpan.FromMinutes(1));
        await bench.PollAsync(2);
        bench.Service.SetMode("Silent");
        if (seenStarting)
        {
            bench.Service.SetState("Starting");
            await bench.PollAsync(2);
        }

        bench.Service.SetState("Running");
        await bench.PollAsync(1);
        Assert.AreEqual("Silent", bench.ModeInUse);

        await bench.PollAsync(6);
        Assert.AreEqual("Silent", bench.ModeInUse);
        Assert.AreEqual(4, bench.Service.Readings);
    }

    private sealed class Bench : IDisposable
    {
        private DateTimeOffset _now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        internal Bench(int lines, string state = "Running")
        {
            Service = new LongRunningService();
            Service.SetState(state);
            Service.Write(lines);
            Connection = new RuntimeConnection(
                Service,
                new ImmediateUiDispatcher(),
                now: () => _now);
        }

        internal LongRunningService Service { get; }

        internal RuntimeConnection Connection { get; }

        internal string? ModeInUse => Connection.PerformanceInSession?.Mode.Zone1PerformanceMode;

        internal string? ModeShown => Connection.Performance?.Mode.Zone1PerformanceMode;

        internal bool HasEveryLine => Connection.EventCursor == Service.LineCount;

        internal void Advance(TimeSpan time) => _now += time;

        internal async Task PollAsync(int times)
        {
            for (int time = 0; time < times; time++)
            {
                await Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>Until the app has every line, and a few polls more.</summary>
        internal async Task CatchUpAsync()
        {
            for (int poll = 0; poll < 1000 && !HasEveryLine; poll++)
            {
                await PollAsync(1);
            }

            Assert.IsTrue(HasEveryLine);
            await PollAsync(4);
        }

        public void Dispose() => Connection.Dispose();
    }

    /// <summary>
    /// Keeps the newest 2,048 lines and all older rare ones, and gives the rare ones first, as the
    /// service does. Every hundredth line is an old change.
    /// </summary>
    private sealed class LongRunningService : IRuntimeUiClient
    {
        private const int Newest = 2048;
        private const string Routine = "RazerWatchdogCheck";

        private readonly FakeRuntimeUiClient _inner = new();
        private readonly List<RuntimeEventDto> _lines = [];
        private readonly Queue<(TaskCompletionSource Gate, bool Fails)> _held = new();
        private string _state = "Stopped";

        /// <summary>How often the laptop was read, or would have been. Not the regular looks.</summary>
        public int Readings { get; private set; }

        public int LineRequests { get; private set; }

        public long LineCount => _lines.Count;

        public IEnumerable<RuntimeEventDto> KeptLines => _lines.Where(line =>
            line.Kind != Routine || line.Sequence > _lines.Count - Newest);

        public bool IsLiveRuntimeChannel => false;

        public void SetState(string state)
        {
            _state = state;
            _inner.Status = state is "Stopped"
                ? RuntimeUiSampleData.Status()
                : RuntimeUiSampleData.Status(
                    state: state,
                    sessionId: Guid.NewGuid(),
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400);
        }

        public void SetMode(string mode) => _inner.PerformanceState = new PerformanceStateDto(
            new RuntimeModeDto(mode, "Manual", mode, "Manual"),
            "Medium",
            "Low",
            3400,
            3400);

        /// <summary>As the service does it: the line is written after the change.</summary>
        public void ChangeOutside(string mode)
        {
            SetMode(mode);
            Write("RecoveryResult");
        }

        public void ConfirmLimits() => _lines.Add(RuntimeUiSampleData.Event(
            "RecoveryResult",
            _lines.Count + 1,
            "GPU thermal limits confirmed for Balanced: max operating 87 C."));

        public void Write(int lines)
        {
            for (int line = 0; line < lines; line++)
            {
                Write(_lines.Count < LongDynamic && _lines.Count % 100 == 99
                    ? "RecoveryResult"
                    : Routine);
            }
        }

        /// <summary>The laptop is read at once, but the answer waits.</summary>
        public TaskCompletionSource HoldNextReading(bool fails)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Enqueue((gate, fails));
            return gate;
        }

        public async Task<PerformanceStateDto> GetPerformanceStateAsync(
            CancellationToken cancellationToken)
        {
            if (_state is "Starting")
            {
                throw new RuntimeUiException(
                    RuntimeUiFailureKind.Rejected,
                    "The service is starting.");
            }

            PerformanceStateDto answer = _inner.PerformanceState;
            bool isHeld = _held.TryDequeue(out (TaskCompletionSource Gate, bool Fails) held);
            Readings++;
            if (isHeld)
            {
                await held.Gate.Task.WaitAsync(cancellationToken);
                if (held.Fails)
                {
                    throw new RuntimeUiException(
                        RuntimeUiFailureKind.Rejected,
                        "The laptop could not be read.");
                }
            }

            return answer;
        }

        public Task<RuntimeEventBatchDto> GetEventsAsync(
            long afterSequence,
            int maximumEvents,
            CancellationToken cancellationToken)
        {
            LineRequests++;
            RuntimeEventDto[] after = KeptLines
                .Where(line => line.Sequence > afterSequence)
                .ToArray();
            RuntimeEventDto[] older = after
                .Where(line => line.Sequence <= _lines.Count - Newest)
                .ToArray();
            RuntimeEventDto[] next = older.Length > 0 ? older : after;
            return Task.FromResult(new RuntimeEventBatchDto(
                Status,
                next.Take(maximumEvents).ToArray(),
                next.Length == 0 ? LineCount : next[0].Sequence,
                LineCount,
                false));
        }

        public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Status);

        public Task<PerformanceStateDto> LookAtPerformanceStateAsync(
            CancellationToken cancellationToken) =>
            _inner.LookAtPerformanceStateAsync(cancellationToken);

        public Task<FanStateDto> GetFanStateAsync(CancellationToken cancellationToken) =>
            _inner.GetFanStateAsync(cancellationToken);

        public Task<ThermalTelemetrySampleDto> GetTelemetrySampleAsync(
            CancellationToken cancellationToken) =>
            _inner.GetTelemetrySampleAsync(cancellationToken);

        public Task<TelemetrySnapshotDto> GetTelemetrySnapshotAsync(
            CancellationToken cancellationToken) =>
            _inner.GetTelemetrySnapshotAsync(cancellationToken);

        public Task<RuntimeDoctorReportDto> GetDoctorAsync(CancellationToken cancellationToken) =>
            _inner.GetDoctorAsync(cancellationToken);

        public Task<IReadOnlyList<string>> ListBuiltInCurvesAsync(
            CancellationToken cancellationToken) =>
            _inner.ListBuiltInCurvesAsync(cancellationToken);

        public Task<StoredThermalCurveDocument> GetThermalCurveAsync(
            string name,
            CancellationToken cancellationToken) =>
            _inner.GetThermalCurveAsync(name, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyPerformanceProfileAsync(
            ApplyPerformanceProfileRequest request,
            CancellationToken cancellationToken) =>
            _inner.ApplyPerformanceProfileAsync(request, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyFanProfileAsync(
            ApplyFanProfileRequest request,
            CancellationToken cancellationToken) =>
            _inner.ApplyFanProfileAsync(request, cancellationToken);

        public Task<RuntimeStatusDto> StartThermalControlAsync(
            string curve,
            CancellationToken cancellationToken) =>
            _inner.StartThermalControlAsync(curve, cancellationToken);

        public Task<StopThermalControlResultDto> StopThermalControlAsync(
            CancellationToken cancellationToken) =>
            _inner.StopThermalControlAsync(cancellationToken);

        public Task<RecordStatus> SetRecordAsync(bool on, CancellationToken cancellationToken) =>
            _inner.SetRecordAsync(on, cancellationToken);

        private RuntimeStatusDto Status => _inner.Status with { TotalEventCount = LineCount };

        private void Write(string kind) => _lines.Add(
            RuntimeUiSampleData.Event(kind, _lines.Count + 1, $"Line {_lines.Count + 1}."));
    }
}
