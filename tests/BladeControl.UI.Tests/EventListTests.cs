using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// What the event list on Diagnostics keeps when it is full, and how it shows what the service
/// writes about sleep and the screen.
/// </summary>
[TestClass]
public sealed class EventListTests
{
    private const string Asleep = "Windows says the laptop is going to sleep (4, callback).";

    private const string Started = "Thermal session started with fast telemetry.";

    private const string Recovered = "GPU thermal limits confirmed for Balanced: 75 C.";

    /// <summary>What the service writes again and again while Dynamic runs.</summary>
    private static readonly string[] Routine =
    [
        nameof(RuntimeEventKind.TelemetrySample),
        nameof(RuntimeEventKind.ThermalDecision),
        nameof(RuntimeEventKind.FanTargetChanged),
        nameof(RuntimeEventKind.RazerWatchdogCheck),
        nameof(RuntimeEventKind.ProtocolExchange)
    ];

    [TestMethod]
    public void AnHourOfDynamicLeavesTheRareLinesInTheListAndInTheCopy()
    {
        using var log = new Log();
        log.Write(nameof(RuntimeEventKind.PowerNotice), Asleep);
        log.Write(nameof(RuntimeEventKind.SessionStarted), Started);
        log.Write(nameof(RuntimeEventKind.RecoveryResult), Recovered);
        log.Write("SomethingNew", "A kind this app does not know.");

        log.RunDynamic(TimeSpan.FromHours(1), secondsBetweenFanChanges: 10);

        string copy = log.Page.BuildDiagnosticsText();
        foreach (string words in new[] { Asleep, Started, Recovered, "A kind this app does not know." })
        {
            Assert.AreEqual(1, log.Page.Events.Count(item => item.Message == words), words);
            StringAssert.Contains(copy, words);
        }

        log.CheckTheList();
    }

    /// <summary>With a new speed for the fans every second, the most the service allows itself.</summary>
    [TestMethod]
    public void AnHourWithTheMostFanChangesLeavesTheRareLinesToo()
    {
        using var log = new Log();
        log.Write(nameof(RuntimeEventKind.PowerNotice), Asleep);
        log.Write(nameof(RuntimeEventKind.SessionStarted), Started);

        log.RunDynamic(TimeSpan.FromHours(1), secondsBetweenFanChanges: 1);

        Assert.IsTrue(log.Page.Events.Any(item => item.Message == Asleep));
        Assert.IsTrue(log.Page.Events.Any(item => item.Message == Started));
        log.CheckTheList();
    }

    [DataTestMethod]
    [DataRow("PowerNotice", 10)]
    [DataRow("SchedulerOverrun", 10)]
    [DataRow("SchedulerOverrun", 1)]
    [DataRow("all but the routine", 10)]
    [DataRow("all but the routine", 1)]
    public void ThousandsOfOtherLinesLeaveTheNewestThirtySecondsOfTheRoutineComplete(
        string kind,
        int secondsBetweenFanChanges)
    {
        string[] flood = kind == "all but the routine"
            ? [.. Enum.GetNames<RuntimeEventKind>().Except(Routine)]
            : [kind];
        using var log = new Log();
        log.RunDynamic(TimeSpan.FromMinutes(5), secondsBetweenFanChanges);

        // Between the routine ones.
        log.RunDynamic(TimeSpan.FromMinutes(1), secondsBetweenFanChanges, flood);
        log.CheckTheList();

        // After them, over hours.
        for (int index = 0; index < 5000; index++)
        {
            log.Write(flood[index % flood.Length], "Again.");
            log.Pass(TimeSpan.FromSeconds(5));
        }

        log.CheckTheList();
    }

    [TestMethod]
    public void ManyLinesAtOnceKeepTheSameRules()
    {
        using var log = new Log(batch: 4000);
        log.Write(nameof(RuntimeEventKind.PowerNotice), Asleep);
        log.RunDynamic(TimeSpan.FromMinutes(10), secondsBetweenFanChanges: 10);
        log.Send();

        Assert.IsTrue(log.Page.Events.Any(item => item.Message == Asleep));
        log.CheckTheList();
    }

    [TestMethod]
    public void WhatTheServiceSaysAboutSleepIsShownAsItIsWithoutAWarning()
    {
        using var log = new Log();
        string[] lines =
        [
            Asleep,
            "Windows says the laptop is awake again (18, service message).",
            "Windows says the screen is off (callback).",
            "BladeControl did not run for 2 min, from 24 Dec 07:00:00 to 24 Dec 07:02:00."
        ];
        log.Write(nameof(RuntimeEventKind.SessionStarted), Started);
        foreach (string line in lines)
        {
            log.Write("PowerNotice", line);
        }

        log.Send();
        CollectionAssert.Contains(log.Page.EventKinds, "PowerNotice");
        log.Page.SelectedKind = "PowerNotice";
        CollectionAssert.AreEqual(
            lines.Reverse().ToArray(),
            log.Page.FilteredEvents.Select(item => item.Message).ToArray());

        string copy = log.Page.BuildDiagnosticsText();
        foreach (RuntimeEventViewModel item in log.Page.FilteredEvents)
        {
            Assert.AreEqual(StatusTone.Muted, item.Tone, item.Message);
            Assert.IsFalse(item.HasDetail, item.Message);
            StringAssert.Contains(copy, $"PowerNotice: {item.Message}");
        }
    }

    /// <summary>Writes events as the service does, and hands them to the page in batches.</summary>
    private sealed class Log(int batch = RuntimeIpcDispatcher.MaximumEventBatchSize) : IDisposable
    {
        private readonly RuntimeConnection _connection =
            new(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        private readonly List<RuntimeEventDto> _all = [];
        private DiagnosticsViewModel? _page;
        private DateTimeOffset _now = new(2026, 12, 24, 7, 0, 0, TimeSpan.Zero);
        private int _sent;

        internal DiagnosticsViewModel Page =>
            _page ??= new DiagnosticsViewModel(_connection, CancellationToken.None);

        public void Dispose() => _connection.Dispose();

        internal void Pass(TimeSpan time) => _now += time;

        internal void Write(string kind, string message)
        {
            _all.Add(new RuntimeEventDto(kind, _all.Count + 1, _now, message));
            if (_all.Count - _sent >= batch)
            {
                Send();
            }
        }

        internal void Send()
        {
            Page.AppendEvents(_all.GetRange(_sent, _all.Count - _sent), gapDetected: false);
            _sent = _all.Count;
            Assert.IsTrue(Page.Events.Count <= DiagnosticsViewModel.MaximumRetainedEvents);
        }

        /// <summary>
        /// Two samples and two decisions a second, a look at the fans every five, and eight
        /// exchanges for every new speed.
        /// </summary>
        /// <param name="between">Kinds that come fifty times a second meanwhile.</param>
        internal void RunDynamic(
            TimeSpan time,
            int secondsBetweenFanChanges,
            IReadOnlyList<string>? between = null)
        {
            for (int half = 0; half < time.TotalSeconds * 2; half++)
            {
                Pass(TimeSpan.FromMilliseconds(500));
                Write(nameof(RuntimeEventKind.TelemetrySample), "Readings.");
                bool changes = half % (secondsBetweenFanChanges * 2) == 0;
                Exchange(changes ? 8 : 0);
                Write(nameof(RuntimeEventKind.ThermalDecision), "Decision.");
                if (changes)
                {
                    Write(nameof(RuntimeEventKind.FanTargetChanged), "New speed.");
                }

                if (half % 10 == 0)
                {
                    Exchange(changes ? 0 : 2);
                    Write(nameof(RuntimeEventKind.RazerWatchdogCheck), "Look.");
                }

                for (int index = 0; between is not null && index < 25; index++)
                {
                    Write(between[(half + index) % between.Count], "Meanwhile.");
                }
            }
        }

        /// <summary>Not too many, newest first, and the newest routine ones all there.</summary>
        internal void CheckTheList()
        {
            Send();
            long[] shown = [.. Page.Events.Select(item => item.Sequence)];
            Assert.AreEqual(DiagnosticsViewModel.MaximumRetainedEvents, shown.Length);
            CollectionAssert.AreEqual(
                shown.Distinct().OrderByDescending(number => number).ToArray(),
                shown);

            RuntimeEventDto[] routine = [.. _all.Where(item => Routine.Contains(item.Kind))];
            DateTimeOffset from = routine[^1].Timestamp - TimeSpan.FromSeconds(30);
            long[] missing =
            [
                .. routine
                    .Where(item => item.Timestamp >= from)
                    .Select(item => item.Sequence)
                    .Except(shown)
            ];
            Assert.AreEqual(0, missing.Length, "Routine events of the newest 30 seconds are missing.");
        }

        private void Exchange(int count)
        {
            for (int index = 0; index < count; index++)
            {
                Write(nameof(RuntimeEventKind.ProtocolExchange), "Exchange.");
            }
        }
    }
}
