using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>
/// The service keeps rare lines for days and gives them to a newly opened app first. Each reading
/// of the laptop holds up Dynamic, so only a line that is newer than the last good reading may ask
/// for another one.
/// </summary>
[TestClass]
public sealed class OldLinesTests
{
    /// <summary>More than one answer holds, and enough for several of them.</summary>
    private const int ManyLines = 120;

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OpenedWhileDynamicRunsItReadsTheLaptopOnceHoweverManyOldLinesThereAre(
        bool linesComeFirst)
    {
        using var bench = new Bench(ManyLines);
        if (linesComeFirst)
        {
            // Lines are asked for on every second poll, before the laptop is read.
            bench.Client.Service.IsOnline = false;
            await bench.PollAsync(1);
            bench.Client.Service.IsOnline = true;
            await bench.PollAsync(1);
        }
        else
        {
            await bench.PollAsync(1);
        }

        Assert.AreEqual(2, bench.Client.Readings, "One reading: the first answer has to come twice.");
        Assert.AreEqual("Balanced", bench.ModeInUse);
        bench.WatchTheMode();

        await bench.CatchUpAsync();

        Assert.IsTrue(bench.Client.Service.EventRequestCount > 7, "Several answers.");
        Assert.AreEqual(2, bench.Client.Readings, "One reading: the first answer has to come twice.");
        Assert.AreEqual(1, bench.Client.Service.FanStateRequestCount);
        Assert.AreEqual(0, bench.TimesNotKnown);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ANewLineMakesItReadExactlyOnce(bool whileOldOnesAreFetched)
    {
        using var bench = new Bench(ManyLines);
        await bench.PollAsync(4);
        if (!whileOldOnesAreFetched)
        {
            await bench.CatchUpAsync();
        }

        Assert.AreEqual(2, bench.Client.Readings, "One reading: the first answer has to come twice.");
        Assert.AreEqual(!whileOldOnesAreFetched, bench.HasEveryLine);
        bench.ChangeOutside("Silent");
        await bench.CatchUpAsync();

        Assert.AreEqual(4, bench.Client.Readings);
        Assert.AreEqual("Silent", bench.ModeInUse);
    }

    /// <summary>The answer is from before the change, so it does not count for its line.</summary>
    [DataTestMethod]
    [DataRow(0)]
    [DataRow(ManyLines)]
    public async Task ALineThatComesWhileAReadingIsOnItsWayMakesItReadOnceMore(int oldLines)
    {
        using var bench = new Bench(oldLines);
        TaskCompletionSource gate = bench.Client.HoldNextReading();
        Task poll = bench.PollAsync(1);
        await UiTestWait.UntilAsync(() => bench.Client.Readings == 1);
        TaskCompletionSource second = bench.Client.HoldNextReading();
        gate.SetResult();
        await UiTestWait.UntilAsync(() => bench.Client.Readings == 2);
        bench.ChangeOutside("Silent");
        second.SetResult();
        await poll;
        Assert.AreEqual("Balanced", bench.ModeInUse);

        await bench.CatchUpAsync();

        Assert.AreEqual(4, bench.Client.Readings);
        Assert.AreEqual("Silent", bench.ModeInUse);
    }

    [TestMethod]
    public async Task AFailedReadingIsTriedAgainAndThenOldLinesAskForNoMore()
    {
        using var bench = new Bench(ManyLines);
        bench.Client.Service.RejectReadsWith = "The laptop could not be read.";
        await bench.PollAsync(4);
        Assert.IsNull(bench.ModeInUse);
        int failed = bench.Client.Readings;
        Assert.AreEqual(4, failed, "Every poll tries again.");

        bench.Client.Service.RejectReadsWith = null;
        await bench.CatchUpAsync();
        Assert.AreEqual(failed + 2, bench.Client.Readings);
        Assert.AreEqual("Balanced", bench.ModeInUse);

        // The line is fetched with the first of these polls or the second, and only once.
        bench.ChangeOutside("Silent");
        bench.Client.Service.RejectReadsWith = "The laptop could not be read.";
        await bench.PollAsync(4);
        Assert.IsTrue(bench.HasEveryLine);
        Assert.IsNull(bench.ModeInUse);

        bench.Client.Service.RejectReadsWith = null;
        await bench.PollAsync(1);
        Assert.AreEqual("Silent", bench.ModeInUse);
        int readings = bench.Client.Readings;
        await bench.PollAsync(4);
        Assert.AreEqual(readings, bench.Client.Readings);
    }

    /// <summary>The numbers begin anew, whether or not the app saw that the service was gone.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AfterARestartOfTheServiceANewLineWithASmallNumberIsNoticed(bool wasSeenGone)
    {
        using var bench = new Bench(ManyLines);
        await bench.CatchUpAsync();
        if (wasSeenGone)
        {
            bench.Client.Service.IsOnline = false;
            await bench.PollAsync(1);
        }

        bench.Client.Service = Bench.Service(oldLines: 0);
        await bench.PollAsync(4);
        Assert.IsTrue(bench.HasEveryLine);
        int readings = bench.Client.Readings;

        bench.ChangeOutside("Silent");
        await bench.CatchUpAsync();

        Assert.AreEqual(readings + 2, bench.Client.Readings);
        Assert.AreEqual("Silent", bench.ModeInUse);
    }

    /// <summary>What the service from before said must not count for the lines of the new one.</summary>
    [TestMethod]
    public async Task AReadingFromBeforeARestartDoesNotHideANewLine()
    {
        using var bench = new Bench(ManyLines);
        await bench.CatchUpAsync();
        TaskCompletionSource gate = bench.Client.HoldNextReading();
        Task<bool> reading = bench.Connection.RefreshProfilesNowAsync(CancellationToken.None);
        bench.Client.Service = Bench.Service(oldLines: 0);
        await bench.PollAsync(4);
        gate.SetResult();
        Assert.IsTrue(await reading);

        bench.ChangeOutside("Silent");
        await bench.CatchUpAsync();

        Assert.AreEqual("Silent", bench.ModeInUse);
    }

    [TestMethod]
    public async Task TheEventListStillGetsEveryLineInOrder()
    {
        using var bench = new Bench(ManyLines);
        var received = new List<RuntimeEventDto>();
        bench.Connection.EventsReceived += (events, _) => received.AddRange(events);
        await bench.PollAsync(4);
        bench.ChangeOutside("Silent");
        await bench.CatchUpAsync();

        RuntimeEventBatchDto all = await bench.Client.Service.GetEventsAsync(
            0,
            int.MaxValue,
            CancellationToken.None);
        CollectionAssert.AreEqual(all.Events.ToArray(), received);
    }

    /// <summary>The app on a service that runs Dynamic in Balanced.</summary>
    private sealed class Bench : IDisposable
    {
        internal Bench(int oldLines)
        {
            Client = new ReplaceableClient { Service = Service(oldLines) };
            Connection = new RuntimeConnection(Client, new ImmediateUiDispatcher());
        }

        internal ReplaceableClient Client { get; }

        internal RuntimeConnection Connection { get; }

        internal string? ModeInUse => Connection.PerformanceInSession?.Mode.Zone1PerformanceMode;

        internal bool HasEveryLine =>
            Connection.EventCursor == Client.Service.Status.TotalEventCount;

        internal int TimesNotKnown { get; private set; }

        /// <param name="oldLines">How many it has already. Every third one is about a change.</param>
        internal static FakeRuntimeUiClient Service(int oldLines)
        {
            var service = new FakeRuntimeUiClient
            {
                PerformanceState = State("Balanced"),
                Status = RuntimeUiSampleData.Status(
                    state: "Running",
                    sessionId: Guid.NewGuid(),
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400)
            };
            service.Append("SessionStarted", "Thermal session started.");
            for (int number = 1; number <= oldLines; number++)
            {
                service.Append(
                    number % 3 == 0 ? "RecoveryResult" : "PowerNotice",
                    $"Old line {number}.");
            }

            return service;
        }

        /// <summary>As the service does it: the line is written after the change.</summary>
        internal void ChangeOutside(string mode)
        {
            Client.Service.PerformanceState = State(mode);
            Client.Service.Append(
                "RecoveryResult",
                $"Performance state changed. The session continues in {mode}.");
        }

        /// <summary>Counts from now on how often the mode in use is not known.</summary>
        internal void WatchTheMode()
        {
            Connection.EventsReceived += (_, _) => Count();
            Connection.Updated += Count;

            void Count() => TimesNotKnown += ModeInUse is null ? 1 : 0;
        }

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
            for (int poll = 0; poll < 60 && !HasEveryLine; poll++)
            {
                await PollAsync(1);
            }

            Assert.IsTrue(HasEveryLine);
            await PollAsync(4);
        }

        public void Dispose() => Connection.Dispose();

        private static PerformanceStateDto State(string mode) => new(
            new RuntimeModeDto(mode, "Manual", mode, "Manual"),
            "Medium",
            "Low",
            3400,
            3400);
    }

    /// <summary>
    /// A service that can be replaced by a new one, as after a restart, and that can be slow to
    /// answer a reading.
    /// </summary>
    private sealed class ReplaceableClient : IRuntimeUiClient
    {
        private TaskCompletionSource? _gate;

        public required FakeRuntimeUiClient Service { get; set; }

        /// <summary>How often the laptop's mode was asked for, also where that failed.</summary>
        public int Readings { get; private set; }

        public bool IsLiveRuntimeChannel => false;

        /// <summary>The laptop is read at once, but the answer waits.</summary>
        public TaskCompletionSource HoldNextReading() => _gate =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PerformanceStateDto> GetPerformanceStateAsync(
            CancellationToken cancellationToken)
        {
            TaskCompletionSource? gate = _gate;
            _gate = null;
            Task<PerformanceStateDto> answer;
            try
            {
                answer = Service.GetPerformanceStateAsync(cancellationToken);
            }
            finally
            {
                Readings++;
            }

            if (gate is not null)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return await answer;
        }

        public Task<PerformanceStateDto> LookAtPerformanceStateAsync(
            CancellationToken cancellationToken) =>
            Service.LookAtPerformanceStateAsync(cancellationToken);

        public Task<FanStateDto> GetFanStateAsync(CancellationToken cancellationToken) =>
            Service.GetFanStateAsync(cancellationToken);

        public Task<RuntimeStatusDto> GetStatusAsync(CancellationToken cancellationToken) =>
            Service.GetStatusAsync(cancellationToken);

        public Task<ThermalTelemetrySampleDto> GetTelemetrySampleAsync(
            CancellationToken cancellationToken) =>
            Service.GetTelemetrySampleAsync(cancellationToken);

        public Task<TelemetrySnapshotDto> GetTelemetrySnapshotAsync(
            CancellationToken cancellationToken) =>
            Service.GetTelemetrySnapshotAsync(cancellationToken);

        public Task<RuntimeDoctorReportDto> GetDoctorAsync(CancellationToken cancellationToken) =>
            Service.GetDoctorAsync(cancellationToken);

        public Task<RuntimeEventBatchDto> GetEventsAsync(
            long afterSequence,
            int maximumEvents,
            CancellationToken cancellationToken) =>
            Service.GetEventsAsync(afterSequence, maximumEvents, cancellationToken);

        public Task<IReadOnlyList<string>> ListBuiltInCurvesAsync(
            CancellationToken cancellationToken) =>
            Service.ListBuiltInCurvesAsync(cancellationToken);

        public Task<StoredThermalCurveDocument> GetThermalCurveAsync(
            string name,
            CancellationToken cancellationToken) =>
            Service.GetThermalCurveAsync(name, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyPerformanceProfileAsync(
            ApplyPerformanceProfileRequest request,
            CancellationToken cancellationToken) =>
            Service.ApplyPerformanceProfileAsync(request, cancellationToken);

        public Task<RuntimeCommandResultDto> ApplyFanProfileAsync(
            ApplyFanProfileRequest request,
            CancellationToken cancellationToken) =>
            Service.ApplyFanProfileAsync(request, cancellationToken);

        public Task<RuntimeStatusDto> StartThermalControlAsync(
            string curve,
            CancellationToken cancellationToken) =>
            Service.StartThermalControlAsync(curve, cancellationToken);

        public Task<StopThermalControlResultDto> StopThermalControlAsync(
            CancellationToken cancellationToken) =>
            Service.StopThermalControlAsync(cancellationToken);

        public Task<RecordStatus> SetRecordAsync(bool on, CancellationToken cancellationToken) =>
            Service.SetRecordAsync(on, cancellationToken);
    }
}
