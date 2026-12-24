using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// How close the heat is to the point where the laptop takes over: only limits that the service
/// reports as in force now, the words that belong to each state, and how old the readings are.
/// </summary>
[TestClass]
public sealed class TakeoverTests
{
    private const string NotKnown = "GPU: not known";

    private static readonly HandoverLimits Silent = new(75, 77, 79);

    [TestMethod]
    public async Task WhileDynamicRunsTheMarksAreWhereTheLaptopTakesOver()
    {
        using Bench bench = await Bench.InAsync("dynamic");
        AssertLine(bench.Panel.CpuLine, "takes over at 95", 95, 90);
        AssertLine(bench.Panel.GpuLine, "takes over at 89", 89, 87);
        Assert.AreEqual("CPU takes over at 95 · GPU takes over at 89", bench.Panel.LimitsText);
        Assert.IsTrue(bench.Panel.ShowsLimits);
        Assert.IsTrue(bench.Panel.ShowsTakeoverSentence);
        Assert.AreEqual(
            "If a chip stays at its white mark for about a second, the laptop takes over and fan " +
                "control normally locks.",
            bench.Panel.TakeoverSentence);

        // Other limits in the service, as in Silent, and the marks follow at once.
        bench.Client.Status = bench.Client.Status with { GpuLimits = Silent };
        await bench.PollFor(0.5);
        AssertLine(bench.Panel.CpuLine, "takes over at 95", 95, 90);
        AssertLine(bench.Panel.GpuLine, "takes over at 77", 77, 75);
    }

    /// <summary>The service hands over there too, by the same limits.</summary>
    [TestMethod]
    public async Task WhileFixedIsWatchedTheMarksAreWhereTheLaptopTakesOver()
    {
        using Bench bench = await Bench.InAsync("fixed");
        AssertLine(bench.Panel.CpuLine, "takes over at 95", 95, 90);
        AssertLine(bench.Panel.GpuLine, "takes over at 89", 89, 87);
        Assert.IsTrue(bench.Panel.ShowsTakeoverSentence);
    }

    [TestMethod]
    public async Task InFirmwareTheMarksAreWhereTheChipsSlowDown()
    {
        using Bench bench = await Bench.InAsync("firmware");
        AssertLine(bench.Panel.CpuLine, "slows down at 100", 100, null);
        AssertLine(bench.Panel.GpuLine, NotKnown, null, null);
        Assert.AreEqual($"CPU slows down at 100 · {NotKnown}", bench.Panel.LimitsText);

        await bench.PollFor(12);
        AssertLine(bench.Panel.CpuLine, "slows down at 100", 100, null);
        AssertLine(bench.Panel.GpuLine, "slows down at 89", 89, null);
        Assert.IsFalse(bench.Panel.ShowsTakeoverSentence);
    }

    /// <summary>The number of the time before must not stay, not even if the service still sends it.</summary>
    [DataTestMethod]
    [DataRow("Starting")]
    [DataRow("Stopping")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task InEveryOtherStateTheGpuHasNoMark(string state)
    {
        foreach (string before in new[] { "dynamic", "firmware", "fixed" })
        {
            using Bench bench = await Bench.InAsync(before);
            await bench.PollFor(12);
            Assert.AreEqual(89d, bench.Panel.GpuLine?.Mark, before);

            bench.Client.Status = bench.Client.Status with
            {
                State = state,
                GpuLimits = RuntimeUiSampleData.GpuLimits
            };
            await bench.PollFor(0.5);
            AssertLine(bench.Panel.CpuLine, "slows down at 100", 100, null);
            AssertLine(bench.Panel.GpuLine, NotKnown, null, null);
            Assert.IsFalse(bench.Panel.ShowsTakeoverSentence, before);
        }
    }

    [DataTestMethod]
    [DataRow("Running")]
    [DataRow("Stopped")]
    [DataRow("Starting")]
    [DataRow("Stopping")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task AnOldServiceWithoutNumbersGivesNoMarks(string state)
    {
        using Bench bench = await Bench.InAsync(state == "Running" ? "dynamic" : "firmware");
        bench.Client.Doctor = bench.Client.Doctor with { GpuLimits = null };
        bench.Client.Status = bench.Client.Status with
        {
            State = state,
            CpuLimits = null,
            GpuLimits = null
        };
        await bench.PollFor(12);

        AssertLine(bench.Panel.CpuLine, "CPU: not known", null, null);
        AssertLine(bench.Panel.GpuLine, NotKnown, null, null);
        Assert.AreEqual($"CPU: not known · {NotKnown}", bench.Panel.LimitsText);
        Assert.IsFalse(bench.Panel.ShowsTakeoverSentence, "There is no white mark to speak of.");
    }

    [DataTestMethod]
    [DataRow("dynamic")]
    [DataRow("firmware")]
    [DataRow("fixed")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    public async Task WithoutTheServiceOnlyTheAgeOfTheReadingsIsSaid(string state)
    {
        foreach (bool hangs in new[] { false, true })
        {
            using Bench bench = await Bench.InAsync(state);
            Assert.IsTrue(bench.Panel.ShowsLimits);
            DateTimeOffset last = bench.Now();
            if (hangs)
            {
                // It accepts the request and never answers, so the app only has the clock.
                bench.Advance(26);
                bench.Panel.Refresh();
            }
            else
            {
                bench.Client.IsOnline = false;
                await bench.PollFor(0.5);
            }

            Assert.IsNull(bench.Panel.CpuLine);
            Assert.IsNull(bench.Panel.GpuLine);
            Assert.IsFalse(bench.Panel.ShowsLimits);
            Assert.AreEqual(string.Empty, bench.Panel.LimitsText);
            Assert.IsFalse(bench.Panel.ShowsTakeoverSentence);
            Assert.IsFalse(bench.Panel.ShowsHistory);
            Assert.IsTrue(bench.Panel.HasOldReadings);
            Assert.AreEqual($"Old readings, from {Clock(last)}. Not live.", bench.Panel.ReadingsNote);
            Assert.AreEqual(string.Empty, bench.Panel.CpuCaption);
            Assert.AreEqual(string.Empty, bench.Panel.GpuCaption);
        }
    }

    /// <summary>A key on the laptop changes the mode, and the driver is slow to follow.</summary>
    [TestMethod]
    public async Task AModeChangedOutsideTheAppNeverHasTheMarkOfTheOldOne()
    {
        using Bench bench = await Bench.InAsync("firmware");
        await bench.PollFor(12);
        AssertLine(bench.Panel.GpuLine, "slows down at 89", 89, null);
        bench.Shell.Connection.Updated += () =>
        {
            if (bench.Shell.Connection.KnownState?.Mode.Zone1PerformanceMode is "Silent")
            {
                Assert.AreNotEqual(89d, bench.Panel.GpuLine?.Mark);
            }
        };

        bench.Client.PerformanceState = bench.Client.PerformanceState with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
        };
        bench.Client.Doctor = bench.Client.Doctor with { GpuLimits = Silent };
        await bench.PollFor(10);
        AssertLine(bench.Panel.GpuLine, NotKnown, null, null);
        Assert.IsTrue(bench.Panel.ShowsLimits);

        await bench.PollFor(12);
        AssertLine(bench.Panel.GpuLine, "slows down at 77", 77, null);
        AssertLine(bench.Panel.CpuLine, "slows down at 100", 100, null);
    }

    [TestMethod]
    public async Task ReadingsThatAreTooOldAreGreyAndHaveTheirTime()
    {
        using Bench bench = await Bench.InAsync("dynamic");
        Assert.IsNull(bench.Panel.ReadingsNote);
        Assert.IsFalse(bench.Panel.HasOldReadings);
        Assert.AreEqual(false, bench.Panel.CpuLine?.IsOld);
        Assert.AreEqual("Last 2 minutes", bench.Panel.HistoryTitle);
        Assert.AreEqual("120 s ago", bench.Panel.HistoryStart);
        Assert.AreEqual("now", bench.Panel.HistoryEnd);

        DateTimeOffset last = bench.Now();
        bench.HoldsReadings = true;
        await bench.PollFor(5);

        Assert.IsTrue(bench.Panel.HasOldReadings);
        Assert.AreEqual($"Old readings, from {Clock(last)}. Not live.", bench.Panel.ReadingsNote);
        Assert.AreEqual(true, bench.Panel.CpuLine?.IsOld);
        Assert.AreEqual(true, bench.Panel.GpuLine?.IsOld);
        AssertLine(bench.Panel.CpuLine, "takes over at 95", 95, 90);
        Assert.AreEqual($"2 minutes up to {Clock(last)}", bench.Panel.HistoryTitle);
        Assert.AreEqual(Clock(last.AddSeconds(-120)), bench.Panel.HistoryStart);
        Assert.AreEqual(Clock(last), bench.Panel.HistoryEnd);

        bench.HoldsReadings = false;
        await bench.PollFor(0.5);
        Assert.IsNull(bench.Panel.ReadingsNote);
        Assert.AreEqual(false, bench.Panel.CpuLine?.IsOld);
    }

    [TestMethod]
    public async Task ReadingsOfAnotherDaySaySo()
    {
        using Bench bench = await Bench.InAsync("firmware");
        DateTimeOffset last = bench.Now();
        bench.Client.IsOnline = false;
        bench.Advance(86_400);
        await bench.PollFor(0.5);
        Assert.AreEqual(
            $"Old readings, from {last.LocalDateTime.ToString("d MMM, HH:mm", CultureInfo.CurrentCulture)}. Not live.",
            bench.Panel.ReadingsNote);
    }

    [TestMethod]
    public async Task AMissingReadingSaysWhenTheLastOneWas()
    {
        using Bench bench = await Bench.InAsync("firmware");
        Assert.AreEqual("21.7 W, 4 % busy", bench.Panel.GpuCaption);
        DateTimeOffset last = bench.Now();
        bench.Gpu = null;

        // Longer than anything that is kept to be drawn.
        await bench.PollFor(200);
        Assert.AreEqual(Display.Unavailable, bench.Panel.GpuTemperature);
        Assert.AreEqual($"none since {Clock(last)}", bench.Panel.GpuCaption);
        Assert.IsNull(bench.Panel.GpuLine?.Reading);
        AssertLine(bench.Panel.GpuLine, "slows down at 89", 89, null);
        Assert.AreEqual("GPU, no reading, mark at 89 °C", bench.Panel.GpuLine?.Picture);
        Assert.AreEqual("CPU at 61.5 °C, mark at 100 °C", bench.Panel.CpuLine?.Picture);
        Assert.IsNull(bench.Panel.ReadingsNote, "The CPU's is of now.");
    }

    [TestMethod]
    public async Task WithoutAnyReadingItSaysThatToo()
    {
        using Bench never = await Bench.InAsync("firmware", bench => bench.Gpu = null);
        Assert.AreEqual("no reading yet", never.Panel.GpuCaption);

        using var offline = new Bench();
        offline.Client.IsOnline = false;
        await offline.PollFor(1);
        Assert.AreEqual("No readings yet.", offline.Panel.ReadingsNote);
        Assert.IsFalse(offline.Panel.HasOldReadings);
        Assert.IsFalse(offline.Panel.ShowsHistory);
    }

    /// <summary>The full window is closed and was left on 60 seconds.</summary>
    [TestMethod]
    public async Task ThePanelKeepsTwoMinutesAndMovesWithoutTheFullWindow()
    {
        using var bench = new Bench(graphWindowSeconds: 60);
        bench.Shell.SetAdvancedVisibility(false);
        await bench.PollFor(150);

        MetricSeries cpu = bench.Panel.History.Series[0].Series;
        Assert.AreEqual(120, (cpu.TimestampAt(cpu.Count - 1) - cpu.TimestampAt(0)).TotalSeconds);
        MetricSeries page = bench.Shell.Monitoring.Temperatures.Series[0].Series;
        Assert.AreEqual(60, (page.TimestampAt(page.Count - 1) - page.TimestampAt(0)).TotalSeconds);

        int revision = bench.Panel.History.Revision;
        await bench.PollFor(0.5);
        Assert.AreNotEqual(revision, bench.Panel.History.Revision, "Drawn again with every sample.");
        Assert.AreEqual(bench.Now(), cpu.TimestampAt(cpu.Count - 1));
        Assert.IsTrue(bench.Panel.ShowsHistory);

        bench.Shell.Monitoring.WindowSeconds = 120;
        bench.Shell.Monitoring.WindowSeconds = 60;
        Assert.AreEqual(120, (cpu.TimestampAt(cpu.Count - 1) - cpu.TimestampAt(0)).TotalSeconds);
    }

    /// <summary>Otherwise an old graph would stand there as the last two minutes for an hour.</summary>
    [TestMethod]
    public async Task AClockThatIsSetBackStartsTheGraphAnew()
    {
        using Bench bench = await Bench.InAsync("firmware");
        await bench.PollFor(10);
        bench.Advance(-3600);
        await bench.PollFor(1);

        MetricSeries cpu = bench.Panel.History.Series[0].Series;
        Assert.AreEqual(2, cpu.Count);
        Assert.AreEqual(bench.Now(), cpu.TimestampAt(1));
    }

    /// <summary>Not even for the eight seconds of the message, when there is room for both.</summary>
    [TestMethod]
    public async Task TheGraphStaysAfterASuccessfulStart()
    {
        using Bench bench = await Bench.InAsync("firmware");
        await bench.PollFor(11);
        bench.Panel.StartDynamicCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !bench.Panel.StartDynamicCommand.IsRunning);
        await bench.PollFor(1);

        Assert.AreEqual("Running", bench.Shell.Connection.RuntimeStateName);
        Assert.IsTrue(bench.Panel.HasOperationMessage);
        Assert.IsTrue(bench.Panel.ShowsHistory);
    }

    /// <summary>Only the room decides, and the panel sees to that.</summary>
    [TestMethod]
    public async Task ARefusalAloneDoesNotTakeTheGraph()
    {
        using Bench bench = await Bench.InAsync("firmware");
        Assert.IsTrue(bench.Panel.ShowsHistory);
        bench.Client.RejectCommandsWith = "The laptop did not answer.";
        bench.Panel.SelectSilentCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !bench.Panel.ApplyCustomCommand.IsRunning);

        Assert.IsTrue(bench.Panel.HasOperationMessage);
        Assert.IsTrue(bench.Panel.ShowsHistory);
    }

    private static void AssertLine(TakeoverLine? line, string words, double? mark, double? fullFans)
    {
        Assert.IsNotNull(line, words);
        Assert.AreEqual(words, line.Words);
        Assert.AreEqual(mark, line.Mark, words);
        Assert.AreEqual(fullFans, line.FullFans, $"{words}: where yellow begins");
    }

    private static string Clock(DateTimeOffset moment) =>
        moment.LocalDateTime.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>The small panel on a service and a clock of its own, polled twice a second.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench(int graphWindowSeconds = 120)
        {
            var connection = new RuntimeConnection(Client, new ImmediateUiDispatcher(), now: Now);
            connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false, GraphWindowSeconds = graphWindowSeconds },
                isDesignPreview: false,
                _ => { });
            Panel = new CompactControlViewModel(Shell);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Panel { get; }

        /// <summary>The service answers, but always with the same readings.</summary>
        internal bool HoldsReadings { get; set; }

        internal double? Gpu { get; set; } = 52;

        internal static async Task<Bench> InAsync(string state, Action<Bench>? arrange = null)
        {
            var bench = new Bench();
            arrange?.Invoke(bench);
            var auto = new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto");
            var manual = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
            bench.Client.Status = state switch
            {
                "dynamic" => RuntimeUiSampleData.Status(
                    state: "Running",
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400),
                "fixed" => RuntimeUiSampleData.Status(
                    currentProfile: "Fan/Fixed",
                    effectiveFanTargetRpm: 3500),
                "firmware" => RuntimeUiSampleData.Status(),
                _ => RuntimeUiSampleData.Status(state: state)
            };
            if (state == "fixed")
            {
                bench.Client.PerformanceState = bench.Client.PerformanceState with
                {
                    Mode = manual,
                    Fan1Rpm = 3500,
                    Fan2Rpm = 3500
                };
                bench.Client.FanState = new FanStateDto(manual, 3500, 3500);
            }
            else
            {
                bench.Client.FanState = new FanStateDto(auto, 0, 0);
            }

            await bench.PollFor(1);
            return bench;
        }

        internal DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                if (!HoldsReadings)
                {
                    Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now()) with
                    {
                        GpuTemperatureCelsius = RuntimeUiSampleData.Metric(Gpu, Now())
                    };
                }

                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        public void Dispose()
        {
            Panel.Dispose();
            Shell.Dispose();
        }
    }
}
