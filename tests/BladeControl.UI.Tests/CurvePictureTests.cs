using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The picture on the Curve page: the service's curve, what the service decided last, and the words
/// that belong to each state. Nothing in it may be worked out by the app.
/// </summary>
[TestClass]
public sealed class CurvePictureTests
{
    private const string NotKnown = "Dynamic's curve. Not known if it is in use.";

    [TestMethod]
    public async Task WhileDynamicRunsThePictureHasTheRowsAndWhatIsAskedFor()
    {
        using Bench bench = await Bench.InAsync("Running");
        Assert.AreEqual(
            "The fans follow whichever asks for more, the CPU or the GPU.",
            bench.Page.CurveNote);
        Assert.AreEqual(
            "CPU: full fans from 90, laptop takes over at 95 if it stays there, at 100 at once",
            bench.Page.CpuRow);
        Assert.AreEqual(
            "GPU: full fans from 87, laptop takes over at 89 if it stays there, at 91 at once",
            bench.Page.GpuRow);
        Assert.AreEqual(95d, bench.Page.CpuBar?.Mark);
        Assert.AreEqual(87d, bench.Page.GpuBar?.FullFans);

        CurvePicture picture = bench.Page.Picture!;
        Assert.IsTrue(picture.IsInUse);
        Assert.AreEqual(new HandoverLimits(90, 95, 100), picture.CpuLimits);
        Assert.IsNull(picture.Fixed);
        Assert.AreEqual(3400, picture.Now?.Rpm);
        Assert.AreEqual(61.5, picture.Now?.Temperature);
        Assert.AreEqual("3,400 RPM", picture.Speed);
        Assert.AreEqual("CPU 61.5 °C asks for more, so it wins.", picture.Why);

        // Silent has other limits, and they are there at once.
        bench.Client.Status = bench.Client.Status with { GpuLimits = new HandoverLimits(75, 77, 79) };
        await bench.PollFor(0.5);
        Assert.AreEqual(
            "GPU: full fans from 75, laptop takes over at 77 if it stays there, at 79 at once",
            bench.Page.GpuRow);
        Assert.AreEqual(75d, bench.Page.Picture?.GpuLimits?.FullFans);
    }

    [TestMethod]
    public async Task WithoutLimitsThereIsTheWordAndNoLine()
    {
        using Bench bench = await Bench.InAsync("Running");
        bench.Client.Status = bench.Client.Status with { CpuLimits = null, GpuLimits = null };
        await bench.PollFor(0.5);
        Assert.AreEqual("CPU: not known", bench.Page.CpuRow);
        Assert.AreEqual("GPU: not known", bench.Page.GpuRow);
        Assert.IsNull(bench.Page.CpuBar);
        Assert.IsNull(bench.Page.GpuBar);
        Assert.IsNull(bench.Page.Picture?.CpuLimits);
    }

    [DataTestMethod]
    [DataRow("Stopped", "Dynamic's curve. Not in use now.")]
    [DataRow("Starting", "Dynamic's curve. Dynamic is starting.")]
    [DataRow("Stopping", "Dynamic's curve. Dynamic is stopping.")]
    [DataRow("EmergencyHandoff", "Dynamic's curve. Locked until you restart Windows.")]
    [DataRow("Faulted", NotKnown)]
    public async Task EveryOtherStateHasItsWordsAndNoRows(string state, string words)
    {
        using Bench bench = await Bench.InAsync(state);
        Assert.AreEqual(words, bench.Page.CurveNote);
        AssertNotInUse(bench);
        Assert.IsNull(bench.Page.Picture?.Fixed);
        Assert.IsNull(bench.Page.Picture?.Speed);
        Assert.IsNull(bench.Page.Picture?.Why);
    }

    /// <summary>The curve is not in use then, but the service hands over at the same points.</summary>
    [TestMethod]
    public async Task AWatchedFixedHasTheRowsAndAFlatLine()
    {
        using Bench bench = await Bench.InAsync("Fixed");
        Assert.AreEqual(
            "Dynamic's curve is not in use. The fans stay on the flat line until it gets too hot.",
            bench.Page.CurveNote);
        StringAssert.StartsWith(bench.Page.CpuRow, "CPU: full fans from ");
        StringAssert.StartsWith(bench.Page.GpuRow, "GPU: full fans from ");
        Assert.IsFalse(bench.Page.Picture!.IsInUse);
        Assert.IsNull(bench.Page.Picture.Now);
        Assert.AreEqual((3500, 3500), bench.Page.Picture.Fixed);
        Assert.AreEqual("Fixed 3,500 RPM", bench.Page.Picture.Speed);
        Assert.AreEqual("The same until it gets too hot.", bench.Page.Picture.Why);
    }

    [DataTestMethod]
    [DataRow("Running", true)]
    [DataRow("Running", false)]
    [DataRow("Fixed", true)]
    [DataRow("Fixed", false)]
    [DataRow("EmergencyHandoff", true)]
    [DataRow("EmergencyHandoff", false)]
    public async Task WithoutTheServiceTheCurveStaysAndSaysThatItsUseIsNotKnown(string state, bool hangs)
    {
        using Bench bench = await Bench.InAsync(state);
        if (hangs)
        {
            bench.Advance(26);
            bench.Page.Refresh();
        }
        else
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(0.5);
        }

        Assert.AreEqual(NotKnown, bench.Page.CurveNote);
        AssertNotInUse(bench);
        Assert.IsNull(bench.Page.Picture?.Fixed);
        Assert.IsNull(bench.Page.Picture?.Speed);
    }

    /// <summary>These sentences come from what the engine decided, so the engine decides here.</summary>
    [DataTestMethod]
    [DataRow(70.0, 50.0, 3800, 70.0, "CPU 70.0 °C asks for more, so it wins.")]
    [DataRow(50.0, 65.0, 3800, 65.0, "GPU 65.0 °C asks for more, so it wins.")]
    [DataRow(60.0, 55.0, 3300, 60.0, "CPU and GPU ask for the same.")]
    [DataRow(92.0, 50.0, 5000, 92.0, "Full fans until the CPU has cooled down.")]
    [DataRow(60.0, 87.5, 5000, 87.5, "Full fans until the GPU has cooled down.")]
    [DataRow(92.0, 88.0, 5000, 92.0, "Full fans until CPU and GPU have cooled down.")]
    public void TheEnginesDecisionIsSaidAsItWasMade(
        double cpu,
        double gpu,
        int rpm,
        double temperature,
        string words)
    {
        ThermalDecisionEngine engine = NewEngine();
        AskedFor? now = AskedFor.From(Decide(engine, cpu, gpu, 2));
        Assert.AreEqual(new AskedFor(rpm, temperature, words), now);
    }

    [TestMethod]
    public void WhileTheFansWaitToSlowDownItSaysSo()
    {
        ThermalDecisionEngine engine = NewEngine();
        _ = Decide(engine, 80, 50, 2);
        AskedFor? now = AskedFor.From(Decide(engine, 70, 50, 2.5));
        Assert.AreEqual(4400, now?.Rpm, "Still the speed from before.");
        Assert.AreEqual(70d, now?.Temperature);
        Assert.AreEqual(
            "CPU 70.0 °C asks for 3,800 RPM. The fans slow down only once it is cooler, and then " +
                "step by step.",
            now?.Words);
    }

    /// <summary>
    /// The service keeps the speed for as long as it is hardly cooler, and after every step again.
    /// </summary>
    [TestMethod]
    public void HoldingASpeedAndSlowingDownAreTwoDifferentSentences()
    {
        const string Holds = " The fans hold this speed until it is cooler.";
        ThermalDecisionEngine engine = NewEngine();
        _ = Decide(engine, 80, 50, 2);
        Assert.AreEqual(
            new AskedFor(4400, 78, "CPU 78.0 °C asks for 4,300 RPM." + Holds),
            AskedFor.From(Decide(engine, 78, 50, 2.5)));

        _ = Decide(engine, 70, 50, 3);
        _ = Decide(engine, 70, 50, 3.5);
        Assert.AreEqual(
            new AskedFor(
                4300,
                70,
                "CPU 70.0 °C asks for 3,800 RPM. The fans slow down step by step."),
            AskedFor.From(Decide(engine, 70, 50, 4)));
        Assert.AreEqual(
            new AskedFor(4300, 70, "CPU 70.0 °C asks for 3,800 RPM." + Holds),
            AskedFor.From(Decide(engine, 70, 50, 4.5)));
    }

    [TestMethod]
    public void WithoutATemperatureThereIsASpeedAndNoDot()
    {
        ThermalDecisionEngine engine = NewEngine();
        _ = Decide(engine, 80, 50, 2);
        AskedFor? now = AskedFor.From(Decide(engine, 80, null, 2.5));
        Assert.AreEqual(
            new AskedFor(
                4400,
                null,
                "A temperature is missing. The speed stays for now."),
            now);
    }

    /// <summary>The service does not keep a speed on it, so there is nothing to say about one.</summary>
    [TestMethod]
    public void ATemperatureThatIsTooOldEndsDynamicAtOnce()
    {
        ReportedDecision reported = Decide(NewEngine(), 80, 50, 12, readingsAge: 10);
        Assert.IsTrue(reported.Decision.EmergencyAuto);
        Assert.IsNull(AskedFor.From(reported));
    }

    [TestMethod]
    public async Task WithoutADecisionOfNowThereIsNoDot()
    {
        using Bench bench = await Bench.InAsync("Running");
        Assert.IsNotNull(bench.Page.Picture?.Now);

        bench.Decides = false;
        await bench.PollFor(5);
        AssertNothingAsked("too old");

        bench.Decides = true;
        await bench.PollFor(0.5);
        Assert.IsNotNull(bench.Page.Picture?.Now);

        // Another session: what the last one decided says nothing about it.
        bench.Decides = false;
        bench.Client.Status = bench.Client.Status with { SessionId = Guid.NewGuid() };
        bench.Client.Append("SessionStarted", "Another session.");
        await bench.PollFor(0.5);
        AssertNothingAsked("another session");

        void AssertNothingAsked(string why)
        {
            Assert.IsTrue(bench.Page.Picture!.IsInUse, why);
            Assert.IsNull(bench.Page.Picture.Now, why);
            Assert.IsNull(bench.Page.Picture.Speed, why);
            Assert.AreEqual("Not known what is asked for now.", bench.Page.Picture.Why, why);
        }
    }

    /// <summary>In their order the events of an hour would take minutes to come to now.</summary>
    [TestMethod]
    public async Task AfterALongSessionTheDotIsThereWithTheNextReading()
    {
        using var bench = new Bench();
        bench.SetState("Running");
        for (int old = 0; old < 200; old++)
        {
            bench.Client.Append("RazerWatchdogCheck", "An hour ago.");
        }

        await bench.PollFor(0.5);
        Assert.AreEqual(3400, bench.Page.Picture?.Now?.Rpm);
    }

    [TestMethod]
    public async Task DecisionsAreOnlyReadWhileThePageIsOpen()
    {
        using Bench bench = await Bench.InAsync("Running");
        bench.Shell.SelectedPage = bench.Shell.Settings;
        int before = bench.Client.EventRequestCount;
        await bench.PollFor(5);
        Assert.AreEqual(5, bench.Client.EventRequestCount - before, "Only the ordinary readings.");

        bench.Shell.SelectedPage = bench.Page;
        before = bench.Client.EventRequestCount;
        await bench.PollFor(5);
        Assert.AreEqual(15, bench.Client.EventRequestCount - before);
    }

    /// <summary>The picture is of the service's curve, not of what is typed into the table.</summary>
    [TestMethod]
    public async Task EditsDoNotChangeThePicture()
    {
        using Bench bench = await Bench.InAsync("Stopped");
        bench.Page.CurveEditor.CpuPoints[0].Rpm = 4000;
        bench.Page.CurveEditor.AddPoint();
        await bench.PollFor(0.5);
        Assert.AreSame(bench.Client.Curve.Cpu, bench.Page.Picture?.Cpu);
        Assert.AreSame(bench.Client.Curve.Gpu, bench.Page.Picture?.Gpu);
        StringAssert.Contains(bench.Page.Picture?.Summary, "CPU: 3,000 RPM at 50 °C, 3,300 RPM at 60 °C");
    }

    [TestMethod]
    public async Task BeforeTheFirstAnswerNothingIsCalledAMistake()
    {
        using var bench = new Bench();
        bench.Client.IsOnline = false;
        await bench.PollFor(1);
        ThermalCurveEditorViewModel editor = bench.Page.CurveEditor;
        Assert.AreEqual("The curve is not known yet.", bench.Page.CurveNote);
        Assert.AreEqual("The curve is not known yet.", editor.SourceLabel);
        Assert.AreEqual(0, editor.Errors.Count, string.Join(" ", editor.Errors));
        Assert.IsFalse(editor.IsValid);
        Assert.IsNull(bench.Page.Picture);
        Assert.IsNull(bench.Page.CpuRow);

        // A person who begins a curve gets the rules, and the picture still comes.
        editor.AddPoint();
        Assert.AreNotEqual(0, editor.Errors.Count);
        bench.Client.IsOnline = true;
        await bench.PollFor(1);
        Assert.AreEqual(1, editor.CpuPoints.Count, "What was typed stays.");
        Assert.IsNotNull(bench.Page.Picture);
    }

    [TestMethod]
    public async Task ALoadThatWorksEndsTheErrorAndKeepsWhatWasTyped()
    {
        using var bench = new Bench();
        bench.Client.RejectCurveWith = "The service is busy.";
        await bench.PollFor(1);
        ThermalCurveEditorViewModel editor = bench.Page.CurveEditor;
        StringAssert.Contains(editor.LoadError!, "The service is busy.");
        editor.AddPoint();

        // Opening the page tries again.
        bench.Client.RejectCurveWith = null;
        bench.Shell.SelectedPage = bench.Shell.Settings;
        bench.Shell.SelectedPage = bench.Page;
        await bench.PollFor(0.5);
        Assert.IsNotNull(bench.Page.Picture);
        Assert.IsNull(editor.LoadError, "The error of the time before.");
        Assert.AreEqual(1, editor.CpuPoints.Count, "What was typed stays.");
        Assert.IsTrue(editor.IsDirty);
    }

    [DataTestMethod]
    [DataRow("Stopped")]
    [DataRow("Running")]
    [DataRow("EmergencyHandoff")]
    [DataRow("Faulted")]
    [DataRow("Offline")]
    public async Task TheTableDoesEverythingInEveryState(string state)
    {
        using Bench bench = await Bench.InAsync(state == "Offline" ? "Stopped" : state);
        if (state == "Offline")
        {
            bench.Client.IsOnline = false;
            await bench.PollFor(0.5);
        }

        Assert.IsFalse(bench.Page.ShowsPoints, "It opens only when asked for.");
        bench.Page.ShowsPoints = true;
        Assert.IsTrue(bench.Page.ShowsPoints);
        ThermalCurveEditorViewModel editor = bench.Page.CurveEditor;
        editor.CopyJsonCommand.Execute(null);
        StringAssert.Contains(bench.Copied!, "\"default\"");
        int points = editor.CpuPoints.Count;
        Assert.AreEqual(5, points);
        editor.AddPointCommand.Execute(null);
        Assert.AreEqual(points + 1, editor.CpuPoints.Count);
        editor.RemovePointCommand.Execute(null);
        Assert.AreEqual(points, editor.CpuPoints.Count);
        Assert.AreEqual(state != "Offline", bench.Page.ReloadCurveCommand.CanExecute(null));
        Assert.IsFalse(editor.CanApply);
    }

    private static void AssertNotInUse(Bench bench)
    {
        Assert.IsNull(bench.Page.CpuRow);
        Assert.IsNull(bench.Page.GpuRow);
        Assert.IsNull(bench.Page.CpuBar);
        Assert.IsNull(bench.Page.GpuBar);
        CurvePicture? picture = bench.Page.Picture;
        Assert.IsNotNull(picture);
        Assert.IsFalse(picture.IsInUse);
        Assert.IsNull(picture.CpuLimits);
        Assert.IsNull(picture.GpuLimits);
        Assert.IsNull(picture.Now);
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static ThermalDecisionEngine NewEngine()
    {
        Assert.IsTrue(GpuThermalLimits.TryCreate(
            87,
            89,
            92,
            GpuThermalLimitSource.NvmlTemperatureLimitSpecifications,
            out GpuThermalLimits? limits,
            out _));
        var engine = new ThermalDecisionEngine(
            BuiltInThermalProfiles.Default,
            new ThermalPolicy { GpuLimits = limits });
        engine.InitializeBaseline(Start);
        return engine;
    }

    private static ReportedDecision Decide(
        ThermalDecisionEngine engine,
        double cpu,
        double? gpu,
        double seconds,
        double readingsAge = 0)
    {
        DateTimeOffset now = Start.AddSeconds(seconds);
        DateTimeOffset read = now.AddSeconds(-readingsAge);
        ThermalDecision made = engine.Evaluate(
            new TelemetrySnapshot(now, Metric(cpu), Metric(gpu)),
            now);
        if (made.ShouldWrite)
        {
            engine.RecordSuccessfulWrite(made);
        }

        return new ReportedDecision(
            new ThermalDecisionDto(
                made.Sequence,
                made.Timestamp,
                new TelemetryHealthDto(
                    made.Health.Kind.ToString(),
                    made.Health.Reason,
                    made.Health.IsHealthy),
                made.CpuCurveTarget?.Value,
                made.GpuCurveTarget?.Value,
                made.RequestedTarget?.Value,
                made.EffectiveTarget.Value,
                made.DemandSource?.ToString(),
                made.ShouldWrite,
                made.EmergencyAuto,
                made.Reason),
            cpu,
            gpu,
            null);

        TelemetryMetric<double> Metric(double? value) => value is { } known
            ? TelemetryMetric<double>.Available(known, read, TelemetrySources.CpuPackageTemperature)
            : TelemetryMetric<double>.Missing(now, TelemetrySources.CpuPackageTemperature, "no sample");
    }

    /// <summary>The full window on the Curve page, with a service and a clock of its own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;

        internal Bench()
        {
            var connection = new RuntimeConnection(Client, new ImmediateUiDispatcher(), now: Now);
            connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                text => Copied = text);
            Shell.SetAdvancedVisibility(true);
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal FansThermalViewModel Page => Shell.FansThermal;

        internal string? Copied { get; private set; }

        /// <summary>Whether the service decides something with every reading while Dynamic runs.</summary>
        internal bool Decides { get; set; } = true;

        internal static async Task<Bench> InAsync(string state)
        {
            var bench = new Bench();
            bench.SetState(state);
            await bench.PollFor(1);
            return bench;
        }

        internal void SetState(string state)
        {
            Client.Status = state switch
            {
                "Running" => RuntimeUiSampleData.Status(
                    state: "Running",
                    sessionId: Guid.NewGuid(),
                    currentProfile: "Thermal/default",
                    effectiveFanTargetRpm: 3400),
                "Fixed" => RuntimeUiSampleData.Status(
                    currentProfile: "Fan/Fixed",
                    effectiveFanTargetRpm: 3500),
                _ => RuntimeUiSampleData.Status(state: state)
            };
            if (state == "Fixed")
            {
                var manual = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
                Client.PerformanceState = Client.PerformanceState with
                {
                    Mode = manual,
                    Fan1Rpm = 3500,
                    Fan2Rpm = 3500
                };
                Client.FanState = new FanStateDto(manual, 3500, 3500);
            }
        }

        internal DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(0.5);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                if (Decides && Client.Status.State == "Running")
                {
                    Client.AppendDecision(
                        RuntimeUiSampleData.Decision(timestamp: Now()),
                        Client.TelemetrySample);
                }

                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        public void Dispose() => Shell.Dispose();
    }
}
