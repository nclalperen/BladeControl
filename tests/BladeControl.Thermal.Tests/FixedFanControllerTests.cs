using BladeControl.Razer;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Thermal.Tests;

/// <summary>
/// A controller that already holds the fans at the two speeds of a Fixed profile: when it raises
/// them, when it goes back, and which times count. What it shares with Dynamic is asked of both.
/// </summary>
[TestClass]
public sealed class FixedFanControllerTests
{
    private const string Raise = "Fans 5000/5000";
    private const string Back = "Fans 2000/2600";
    private const double Cool = 50;
    private const double Hot = 91;

    private static readonly DateTimeOffset Start = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly FanSpeeds Chosen = Speeds(2000, 2600);

    // --- Raising ---------------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(90.0, 50.0, ThermalDemandSource.Cpu)]
    [DataRow(91.0, 50.0, ThermalDemandSource.Cpu)]
    [DataRow(50.0, 72.0, ThermalDemandSource.Gpu)]
    [DataRow(92.0, 76.0, ThermalDemandSource.Equal)]
    public void TheHotReadingItselfRaisesBothFans(
        double cpu,
        double gpu,
        ThermalDemandSource because)
    {
        var session = Session.OfFixed(Chosen);
        session.Run(3, Cool);
        session.AssertWrites();

        session.Cycle(cpu, gpu);

        session.AssertWrites(Raise);
        Assert.AreEqual(5000, session.Controller.Fixed!.RaisedToRpm);
        Assert.AreEqual(because, session.Controller.Fixed.RaisedBecause);
        Assert.AreEqual(Chosen, session.Controller.Fixed.Chosen);
        Assert.AreEqual(ThermalControllerStateKind.Manual, session.Controller.State);
    }

    [TestMethod]
    public void JustBelowTheLimitsNothingIsWritten()
    {
        var session = Session.OfFixed(Chosen);

        session.Run(120, 89.9, 71.9);

        session.AssertWrites();
        Assert.IsNull(session.Controller.Fixed!.RaisedToRpm);
    }

    [TestMethod]
    public void OneFanAtTheMaximumDoesNotKeepTheOtherFromBeingRaised()
    {
        var session = Session.OfFixed(Speeds(5000, 3000));

        session.Cycle(Hot);
        session.Run(40, Cool);

        session.AssertWrites(Raise, "Fans 5000/3000");
    }

    /// <summary>Choosing Fixed accepts fans that are up to 100 RPM away.</summary>
    [TestMethod]
    public void FansThatAreOnlyNearlyAtTheMaximumAreRaised()
    {
        var session = Session.OfFixed(FanSpeeds.Maximum, held: Speeds(4900, 5000));

        session.Run(5, Cool);
        session.AssertWrites();
        session.Cycle(Hot);

        session.AssertWrites(Raise);
    }

    [TestMethod]
    public void BothChipsAreNamedWhenTheSecondOneGetsHotLater()
    {
        var session = Session.OfFixed(Chosen);

        session.Cycle(Hot);
        session.Cycle(Cool, 76);
        session.Cycle(Cool);

        Assert.AreEqual(ThermalDemandSource.Equal, session.Controller.Fixed!.RaisedBecause);
    }

    [TestMethod]
    public void NewGpuLimitsCountForFixedToo()
    {
        var session = Session.OfFixed(Chosen);
        session.Controller.AdoptGpuThermalLimits(Limits(87, 89, 92));

        session.Run(10, Cool, 83.9);
        session.AssertWrites();
        session.Cycle(Cool, 84);

        session.AssertWrites(Raise);
    }

    // --- Going back ------------------------------------------------------------------------------

    [TestMethod]
    public void TheFansGoBackWithOneWriteAfterThirtySeconds()
    {
        var session = Session.OfFixed(Chosen);
        session.Cycle(Hot);

        session.Run(29.5, Cool);
        session.AssertWrites(Raise);
        session.Cycle(Cool);

        session.AssertWrites(Raise, Back);
        Assert.IsNull(session.Controller.Fixed!.RaisedToRpm);
        Assert.IsNull(session.Controller.Fixed.RaisedBecause);
        session.Run(60, Cool);
        session.AssertWrites(Raise, Back);
    }

    [DataTestMethod]
    [DataRow(85.0, 69.0, 85.1, 69.0)]
    [DataRow(85.0, 69.0, 85.0, 69.1)]
    public void GoingBackTakesThreeCoolReadingsInARow(
        double coolCpu,
        double coolGpu,
        double warmCpu,
        double warmGpu)
    {
        var session = Session.OfFixed(Chosen);
        session.Cycle(Hot);

        // Cool at first, but not at the end of the thirty seconds.
        session.Run(20, Cool);
        session.Run(20, warmCpu, warmGpu);
        session.Cycle(coolCpu, coolGpu);
        session.Cycle(coolCpu, coolGpu);
        session.Cycle(warmCpu, warmGpu);
        session.Cycle(coolCpu, coolGpu);
        session.Cycle(coolCpu, coolGpu);
        session.AssertWrites(Raise);

        session.Cycle(coolCpu, coolGpu);

        session.AssertWrites(Raise, Back);
    }

    /// <summary>
    /// The graphics card raises Fixed 3 C before its first limit and lets it go back 3 C before its
    /// return number. Dynamic does with the same readings what it always did.
    /// </summary>
    [DataTestMethod]
    [DataRow(75.0, 77.0, 80.0)]
    [DataRow(87.0, 89.0, 92.0)]
    public void TheGraphicsCardMovesFixedThreeDegreesEarlierThanDynamic(
        double maxOperating,
        double slowdown,
        double shutdown)
    {
        GpuThermalLimits limits = Limits(maxOperating, slowdown, shutdown);
        var session = Session.OfFixed(Chosen);
        session.Controller.AdoptGpuThermalLimits(limits);
        var dynamic = new ThermalDecisionEngine(
            BuiltInThermalProfiles.Default,
            new ThermalPolicy { GpuLimits = limits });
        dynamic.InitializeBaseline(Start);

        Both(40, maxOperating - 3.1);
        AssertBoth(fixedIsRaised: false, dynamicIsRaised: false);
        Both(1, maxOperating - 3);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: false);
        Both(40, maxOperating - 0.1);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: false);
        Both(1, maxOperating);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: true);
        Both(80, maxOperating - 2.9);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: true);
        Both(3, maxOperating - 3);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: false);
        Both(80, maxOperating - 5.9);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: false);
        Both(2, maxOperating - 6);
        AssertBoth(fixedIsRaised: true, dynamicIsRaised: false);
        Both(1, maxOperating - 6);
        AssertBoth(fixedIsRaised: false, dynamicIsRaised: false);
        session.AssertWrites(Raise, Back);

        void Both(int readings, double gpu)
        {
            for (int reading = 0; reading < readings; reading++)
            {
                session.Cycle(Cool, gpu);
                _ = dynamic.Evaluate(session.Telemetry.GetSnapshot(), session.Clock.UtcNow);
            }
        }

        void AssertBoth(bool fixedIsRaised, bool dynamicIsRaised)
        {
            Assert.AreEqual(fixedIsRaised, session.Controller.Fixed!.RaisedToRpm is not null);
            Assert.AreEqual(dynamicIsRaised, dynamic.IsCriticalCoolingActive);
        }
    }

    [TestMethod]
    public void AClockThatIsSetBackDoesNotKeepTheFansUp()
    {
        var session = Session.OfFixed(Chosen);
        session.Cycle(Hot);
        session.Run(10, Cool);

        session.Clock.Advance(TimeSpan.FromHours(-1));
        session.Run(21, Cool);

        session.AssertWrites(Raise, Back);
    }

    // --- Which times count -----------------------------------------------------------------------

    [TestMethod]
    public void ALoadThatJumpsEveryTenSecondsIsReported()
    {
        var session = Session.OfFixed(Chosen);
        int seconds = 0;

        while (!session.Controller.Fixed!.RaisedTooOften)
        {
            Assert.IsTrue(seconds < 600, "It was never reported.");
            session.Cycle(Hot);
            session.Run(9.5, Cool);
            seconds += 10;
        }

        session.AssertWrites(Raise, Back, Raise, Back, Raise);
        Assert.AreEqual(ThermalControllerStateKind.Manual, session.Controller.State);
        Assert.AreEqual(5000, session.Controller.Fixed.RaisedToRpm);
        Assert.AreEqual(0, session.Found.Count);

        ThermalSessionResult end = session.Controller.Stop();

        Assert.IsTrue(end.Succeeded, end.Message);
        Assert.AreEqual(ThermalControllerStateKind.Stopped, end.State);
        Assert.IsTrue(session.Controller.LaptopHasTheFans);
    }

    [TestMethod]
    public void ItIsReportedWithTheHotReadingFiveSecondsAfterTheThirdRaise()
    {
        var session = Session.OfFixed(Chosen);
        session.HotFor(5);
        session.HotFor(5);

        session.Run(5, Hot);
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
        session.Cycle(Hot);

        Assert.IsTrue(session.Controller.Fixed.RaisedTooOften);
    }

    /// <summary>One long time counts once.</summary>
    [TestMethod]
    public void HeatThatStaysCountsOnce()
    {
        var session = Session.OfFixed(Chosen);

        session.Run(3600, Hot);

        session.AssertWrites(Raise);
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
    }

    [TestMethod]
    public void SingleJumpsNeverCount()
    {
        var session = Session.OfFixed(Chosen);

        for (int jump = 0; jump < 60; jump++)
        {
            session.Cycle(Hot);
            session.Run(4, Cool);
            session.Cycle(Hot);
            session.Run(35, Cool);
            Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
        }

        Assert.AreEqual(120, session.Laptop.Writes.Count);
    }

    [DataTestMethod]
    [DataRow(270, true)]
    [DataRow(360, false)]
    public void OnlyTheLastTenMinutesCount(int secondsApart, bool reported)
    {
        var session = Session.OfFixed(Chosen);

        for (int time = 0; time < 3; time++)
        {
            session.Run(6, Hot);
            session.Run(secondsApart - 6, Cool);
        }

        Assert.AreEqual(reported, session.Controller.Fixed!.RaisedTooOften);
    }

    /// <summary>
    /// One second awake and 29 asleep, for eight hours, with a processor that is hot whenever it
    /// wakes.
    /// </summary>
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PausesNeverCount(bool firstReadingIsMissing)
    {
        var session = Session.OfFixed(Chosen);

        for (int sleep = 0; sleep < 960; sleep++)
        {
            session.Clock.Advance(TimeSpan.FromSeconds(29));
            session.Telemetry.Missing = firstReadingIsMissing;
            session.Cycle(Hot);
            session.Telemetry.Missing = false;
            session.Cycle(Hot);
            Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
        }

        session.AssertWrites(Raise);
    }

    /// <summary>
    /// The laptop sleeps while the processor is hot for the third time. The five seconds start
    /// anew with the first hot reading after it.
    /// </summary>
    [TestMethod]
    public void AfterAPauseHeatCountsFiveSecondsLater()
    {
        var session = Session.OfFixed(Chosen);
        session.HotFor(5);
        session.HotFor(5);

        session.Run(3, Hot);
        session.Clock.Advance(TimeSpan.FromMinutes(1));
        session.Cycle(Hot);
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften, "The pause itself counted.");
        session.Run(4.5, Hot);
        Assert.IsFalse(session.Controller.Fixed.RaisedTooOften, "It counted too early.");
        session.Cycle(Hot);

        Assert.IsTrue(session.Controller.Fixed.RaisedTooOften);
    }

    [TestMethod]
    public void TimesFromBeforeALongPauseAreTooOldToCount()
    {
        var session = Session.OfFixed(Chosen);
        session.HotFor(5);
        session.HotFor(5);

        session.Run(3, Hot);
        session.Clock.Advance(TimeSpan.FromHours(8));
        session.HotFor(5);
        Assert.IsFalse(
            session.Controller.Fixed!.RaisedTooOften,
            "The two times before the pause are older than ten minutes.");
        session.HotFor(5);
        session.HotFor(5);

        Assert.IsTrue(session.Controller.Fixed.RaisedTooOften);
    }

    [TestMethod]
    public void AFixedOfTheMaximumIsNeverWrittenAndNeverCounts()
    {
        var session = Session.OfFixed(FanSpeeds.Maximum);

        for (int time = 0; time < 5; time++)
        {
            session.Run(10, Hot);
            Assert.AreEqual(5000, session.Controller.Fixed!.RaisedToRpm);
            session.Run(40, Cool);
            Assert.IsNull(session.Controller.Fixed.RaisedToRpm);
        }

        session.AssertWrites();
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
    }

    /// <summary>
    /// Choosing Fixed accepts fans that are up to 100 RPM away. Fans that still run at the maximum
    /// are not raised the first time, so that one does not count.
    /// </summary>
    [TestMethod]
    public void ATimeWithoutAnyRaisingDoesNotCount()
    {
        var session = Session.OfFixed(Speeds(4900, 4900), held: FanSpeeds.Maximum);

        session.HotFor(5);
        session.AssertWrites("Fans 4900/4900");
        session.HotFor(5);
        session.HotFor(5);
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
        session.HotFor(5);

        Assert.IsTrue(session.Controller.Fixed.RaisedTooOften);
    }

    // --- A new speed -----------------------------------------------------------------------------

    [TestMethod]
    public void ANewSpeedStartsTheCountAnew()
    {
        var session = Session.OfFixed(Chosen);
        session.HotFor(5);
        session.HotFor(5);

        session.Choose(Speeds(2500, 2500));
        session.HotFor(5);
        session.HotFor(5);
        Assert.IsFalse(session.Controller.Fixed!.RaisedTooOften);
        session.HotFor(5);

        Assert.IsTrue(session.Controller.Fixed.RaisedTooOften);
        Assert.AreEqual("Fans 2500/2500", session.Laptop.Writes[^1]);
    }

    [TestMethod]
    public void TheSameSpeedAgainDoesNotStartTheCountAnew()
    {
        var session = Session.OfFixed(Chosen);
        session.HotFor(5);
        session.HotFor(5);

        session.Choose(Chosen);
        session.HotFor(5);

        Assert.IsTrue(session.Controller.Fixed!.RaisedTooOften);
    }

    [TestMethod]
    public void ANewSpeedWhileTheFansAreRaisedCountsAfterCooling()
    {
        var session = Session.OfFixed(Chosen);
        session.Cycle(Hot);

        session.Controller.ChangeFixedSpeeds(Speeds(3000, 3100), held: null);
        session.Run(10, Hot);

        session.AssertWrites(Raise);
        Assert.AreEqual(Speeds(3000, 3100), session.Controller.Fixed!.Chosen);
        Assert.AreEqual(5000, session.Controller.Fixed.RaisedToRpm);

        session.Run(40, Cool);

        session.AssertWrites(Raise, "Fans 3000/3100");
    }

    [TestMethod]
    public void ANewSpeedIsOnlyTakenInTheWayThatFitsTheFans()
    {
        var session = Session.OfFixed(Chosen);
        Assert.ThrowsException<InvalidOperationException>(
            () => session.Controller.ChangeFixedSpeeds(Speeds(3000, 3000), held: null));

        session.Cycle(Hot);
        Assert.ThrowsException<InvalidOperationException>(
            () => session.Controller.ChangeFixedSpeeds(
                Speeds(3000, 3000),
                session.Laptop.CaptureState()));
    }

    // --- Fans found in Auto ----------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FansFoundInAutoAreLeftAloneWhenItGetsHot(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Laptop.TakeTheFans();

        session.Cycle(Hot);

        AssertLeftAlone(session);
    }

    [TestMethod]
    public void FansFoundInAutoAreLeftAloneOnTheWayBack()
    {
        var session = Session.OfFixed(Chosen);
        session.Cycle(Hot);
        session.Laptop.Writes.Clear();
        session.Laptop.TakeTheFans();

        for (int cycle = 0;
            cycle < 80 && session.Controller.State == ThermalControllerStateKind.Manual;
            cycle++)
        {
            session.Cycle(Cool);
        }

        AssertLeftAlone(session);
    }

    private static void AssertLeftAlone(Session session)
    {
        session.AssertWrites();
        Assert.AreEqual(ThermalControllerStateKind.EmergencyStopped, session.Controller.State);
        Assert.AreEqual(ThermalTroubleKind.FansInAuto, session.Found.Single().Kind);
        Assert.IsTrue(session.Controller.LastOwnershipObservation!.IsKnownAuto);
        Assert.IsFalse(session.Controller.HandoverUnconfirmed);
        Assert.IsFalse(session.Controller.WouldHandOver(handOverAgain: true));
    }

    // --- Emergencies and the handover, the same for both -----------------------------------------

    [DataTestMethod]
    [DataRow(false, 100.0, 50.0, 10)]
    [DataRow(true, 100.0, 50.0, 10)]
    [DataRow(false, 95.0, 50.0, 10)]
    [DataRow(true, 95.0, 50.0, 10)]
    [DataRow(false, 50.0, 79.0, 1)]
    [DataRow(true, 50.0, 79.0, 1)]
    [DataRow(false, 50.0, 77.0, 3)]
    [DataRow(true, 50.0, 77.0, 3)]
    public void TheEmergencyLimitsHandTheFansOver(
        bool dynamic,
        double cpu,
        double gpu,
        int readings)
    {
        var session = Session.Of(dynamic);

        AssertHandedOverAfter(readings, session, cpu, gpu, ThermalTroubleKind.Heat);
    }

    [DataTestMethod]
    [DataRow(false, 91.0, 1)]
    [DataRow(true, 91.0, 1)]
    [DataRow(false, 89.0, 3)]
    [DataRow(true, 89.0, 3)]
    public void TheHigherEmergencyLimitsHandTheFansOver(bool dynamic, double gpu, int readings)
    {
        var session = Session.Of(dynamic);
        session.Controller.AdoptGpuThermalLimits(Limits(87, 89, 92));

        AssertHandedOverAfter(readings, session, Cool, gpu, ThermalTroubleKind.Heat);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TwoMissingReadingsHandTheFansOver(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Telemetry.Missing = true;

        AssertHandedOverAfter(2, session, Cool, Cool, ThermalTroubleKind.Reading);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TwoReadingsThatFailHandTheFansOver(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Telemetry.Throws = true;

        AssertHandedOverAfter(2, session, Cool, Cool, ThermalTroubleKind.Reading);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AnOldReadingHandsTheFansOver(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Telemetry.Age = TimeSpan.FromSeconds(3);

        AssertHandedOverAfter(1, session, Cool, Cool, ThermalTroubleKind.OldReading);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AFanWriteThatFailsHandsTheFansOver(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Laptop.WriteFails = true;

        AssertHandedOverAfter(1, session, Hot, Cool, ThermalTroubleKind.LaptopAnswer);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OnlyANewStopTriesAHandoverAgainThatWasNotConfirmed(bool dynamic)
    {
        var session = Session.Of(dynamic);
        session.Laptop.HandoverFails = true;

        session.Cycle(Cool, gpu: 79);

        session.AssertWrites("Auto");
        Assert.IsTrue(session.Controller.HandoverUnconfirmed);
        Assert.IsFalse(session.Controller.LaptopHasTheFans);

        session.Laptop.HandoverFails = false;
        ThermalSessionResult end = session.Controller.Stop(handOverAgain: true);

        session.AssertWrites("Auto", "Auto", "Restore");
        Assert.IsTrue(end.Succeeded, end.Message);
        Assert.IsTrue(session.Controller.LaptopHasTheFans);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AStopHandsTheFansOverAndPutsThePerformanceStateBack(bool dynamic)
    {
        var session = Session.Of(dynamic);

        ThermalSessionResult end = session.Controller.Stop();

        session.AssertWrites("Auto", "Restore");
        Assert.IsTrue(end.Succeeded, end.Message);
        Assert.AreEqual(ThermalControllerStateKind.Stopped, end.State);
    }

    private static void AssertHandedOverAfter(
        int readings,
        Session session,
        double cpu,
        double gpu,
        ThermalTroubleKind kind)
    {
        for (int reading = 1; reading < readings; reading++)
        {
            session.Cycle(cpu, gpu);
            Assert.AreEqual(ThermalControllerStateKind.Manual, session.Controller.State);
        }

        session.Cycle(cpu, gpu);

        Assert.AreEqual(ThermalControllerStateKind.EmergencyStopped, session.Controller.State);
        Assert.AreEqual(kind, session.Found.Single().Kind);
        CollectionAssert.AreEqual(
            new[] { "Auto", "Restore" },
            session.Laptop.Writes.TakeLast(2).ToArray());
        Assert.AreEqual(1, session.Laptop.Writes.Count(write => write == "Auto"));
        Assert.IsTrue(session.Controller.LaptopHasTheFans);
        Assert.ThrowsException<InvalidOperationException>(() => session.Cycle(Cool));
    }

    // --- CPU Overclock ---------------------------------------------------------------------------

    [TestMethod]
    public void CpuOverclockIsNoReasonToRefuse()
    {
        var session = Session.OfFixed(Chosen, cpuLevel: RazerCpuPerformanceLevel.Overclock);

        session.Cycle(Hot);
        session.Run(30, Cool);
        session.AssertWrites(Raise, Back);
        ThermalSessionResult end = session.Controller.Stop();

        Assert.IsTrue(end.Succeeded, end.Message);
        Assert.IsTrue(session.Controller.LaptopHasTheFans);
        Assert.AreEqual(RazerCpuPerformanceLevel.Overclock, session.Laptop.CaptureState().CpuLevel);
    }

    // --- What it needs to begin ------------------------------------------------------------------

    [TestMethod]
    public void ItDoesNotBeginWithoutGpuLimitsOrWithoutTheFans()
    {
        var clock = new FakeClock();
        var laptop = new Laptop(RazerCpuPerformanceLevel.Medium);
        ThermalMachineState original = laptop.CaptureState();
        laptop.Hold(Chosen);
        ThermalMachineState held = laptop.CaptureState();
        var telemetry = new FakeTelemetry(clock);

        Assert.ThrowsException<ArgumentException>(() => ThermalRuntimeController.HoldFixed(
            telemetry, laptop, Chosen, held, original, new ThermalPolicy(), clock));
        Assert.ThrowsException<ArgumentException>(() => ThermalRuntimeController.HoldFixed(
            telemetry, laptop, Chosen, original, original, Policy(), clock));
        Assert.AreEqual(0, laptop.Writes.Count);
    }

    // --- The simulated laptop --------------------------------------------------------------------

    private static FanSpeeds Speeds(int fan1, int fan2) => new(new FanRpm(fan1), new FanRpm(fan2));

    private static ThermalPolicy Policy() => new() { GpuLimits = Limits(75, 77, 80) };

    private static GpuThermalLimits Limits(double maxOperating, double slowdown, double shutdown)
    {
        Assert.IsTrue(GpuThermalLimits.TryCreate(
            maxOperating,
            slowdown,
            shutdown,
            GpuThermalLimitSource.NvmlTemperatureLimitSpecifications,
            out GpuThermalLimits? limits,
            out string? rejection), rejection);
        return limits!;
    }

    private sealed class Session
    {
        private Session(Laptop laptop)
        {
            Laptop = laptop;
            Telemetry = new FakeTelemetry(Clock);
        }

        internal FakeClock Clock { get; } = new();

        internal FakeTelemetry Telemetry { get; }

        internal Laptop Laptop { get; }

        internal List<ThermalTrouble> Found { get; } = [];

        internal ThermalRuntimeController Controller { get; private set; } = null!;

        internal static Session Of(bool dynamic)
        {
            if (!dynamic)
            {
                return OfFixed(Chosen);
            }

            var session = new Session(new Laptop(RazerCpuPerformanceLevel.Medium));
            session.Controller = new ThermalRuntimeController(
                session.Telemetry,
                session.Laptop,
                BuiltInThermalProfiles.Default,
                Policy(),
                session.Clock,
                troubleFound: session.Found.Add);
            session.Controller.Start();
            session.Laptop.Writes.Clear();
            return session;
        }

        internal static Session OfFixed(
            FanSpeeds chosen,
            FanSpeeds? held = null,
            RazerCpuPerformanceLevel? cpuLevel = null)
        {
            var session = new Session(new Laptop(cpuLevel ?? RazerCpuPerformanceLevel.Medium));
            ThermalMachineState original = session.Laptop.CaptureState();
            session.Laptop.Hold(held ?? chosen);
            session.Controller = ThermalRuntimeController.HoldFixed(
                session.Telemetry,
                session.Laptop,
                chosen,
                session.Laptop.CaptureState(),
                original,
                Policy(),
                session.Clock,
                session.Found.Add);
            return session;
        }

        /// <summary>What the service does with a new speed while the fans are not raised.</summary>
        internal void Choose(FanSpeeds speeds)
        {
            Laptop.Hold(speeds);
            Controller.ChangeFixedSpeeds(speeds, Laptop.CaptureState());
        }

        internal void Cycle(double cpu, double gpu = Cool)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(500));
            Telemetry.Cpu = cpu;
            Telemetry.Gpu = gpu;
            _ = Controller.RunCycle();
        }

        internal void Run(double seconds, double cpu, double gpu = Cool)
        {
            for (int cycle = 0; cycle < (int)(seconds * 2); cycle++)
            {
                Cycle(cpu, gpu);
            }
        }

        /// <summary>Hot until this many seconds after the first hot reading, then cool again.</summary>
        internal void HotFor(double seconds)
        {
            Cycle(Hot);
            Run(seconds, Hot);
            Run(40, Cool);
        }

        internal void AssertWrites(params string[] expected) =>
            CollectionAssert.AreEqual(
                expected,
                Laptop.Writes,
                $"Written: {string.Join(", ", Laptop.Writes)}.");
    }

    private sealed class FakeClock : IThermalClock
    {
        public DateTimeOffset UtcNow { get; private set; } = Start;

        internal void Advance(TimeSpan value) => UtcNow += value;
    }

    private sealed class FakeTelemetry(FakeClock clock) : ITelemetryProvider
    {
        internal double Cpu { get; set; } = Cool;

        internal double Gpu { get; set; } = Cool;

        internal bool Missing { get; set; }

        internal bool Throws { get; set; }

        internal TimeSpan Age { get; set; }

        public string Name => "fake";

        public TelemetryCapabilities Capabilities { get; } = new();

        public TelemetrySnapshot GetSnapshot()
        {
            if (Throws)
            {
                throw new InvalidOperationException("injected provider failure");
            }

            DateTimeOffset read = clock.UtcNow - Age;
            return new TelemetrySnapshot(
                read,
                Missing
                    ? TelemetryMetric<double>.Missing(
                        read,
                        TelemetrySources.CpuPackageTemperature,
                        "missing")
                    : TelemetryMetric<double>.Available(
                        Cpu,
                        read,
                        TelemetrySources.CpuPackageTemperature),
                TelemetryMetric<double>.Available(Gpu, read, TelemetrySources.GpuTemperature));
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Keeps the performance mode when the fans are taken or handed over, as the real one does,
    /// and refuses to restore a state that BladeControl cannot write.
    /// </summary>
    private sealed class Laptop(RazerCpuPerformanceLevel cpuLevel) : IFixedFanControlDevice
    {
        private ThermalMachineState _state = new(
            new RazerDeviceInfo("fake", 0x1532, 0x029F, 0, 0, 91),
            RazerPerformanceMode.Custom,
            RazerPerformanceMode.Custom,
            RazerFanMode.Auto,
            RazerFanMode.Auto,
            cpuLevel,
            RazerGpuPerformanceLevel.Low,
            2000,
            2000,
            []);

        /// <summary>Everything that was written, except what the user's own choice of Fixed wrote.</summary>
        internal List<string> Writes { get; } = [];

        internal bool WriteFails { get; set; }

        internal bool HandoverFails { get; set; }

        internal void Hold(FanSpeeds speeds) => SetTo(RazerFanMode.Manual, speeds);

        internal void TakeTheFans() => SetTo(RazerFanMode.Auto, FanSpeeds.Maximum);

        public ThermalMachineState CaptureState() => _state;

        public ThermalFanModeObservation ReadFanModeObservation() => new(
            _state.Zone1PerformanceMode,
            _state.Zone1FanMode,
            _state.Zone2PerformanceMode,
            _state.Zone2FanMode,
            []);

        public ThermalControlOperationResult EnterManualBaseline(FanRpm baseline)
        {
            Writes.Add($"Enter {baseline.Value}");
            Hold(new FanSpeeds(baseline, baseline));
            return Result(true, "ok");
        }

        public ThermalControlOperationResult SetBothFans(FanRpm target) =>
            SetFans(new FanSpeeds(target, target));

        public ThermalControlOperationResult SetFans(FanSpeeds speeds)
        {
            if (_state.IsAuto)
            {
                return Result(false, "Both fans were already in Auto.", anyWrite: false) with
                {
                    FansWereInAuto = true,
                    Ownership = Observe()
                };
            }

            Writes.Add($"Fans {speeds.Fan1.Value}/{speeds.Fan2.Value}");
            if (WriteFails)
            {
                return Result(false, "set failed");
            }

            Hold(speeds);
            return Result(true, "ok") with { FinalState = null, Ownership = Observe() };
        }

        public ThermalControlOperationResult ReturnToFirmwareAuto()
        {
            Writes.Add("Auto");
            if (HandoverFails)
            {
                return Result(false, "auto failed");
            }

            TakeTheFans();
            return Result(true, "ok");
        }

        public ThermalControlOperationResult RestorePerformance(ThermalMachineState originalState)
        {
            _ = RazerThermalControlDevice.CreateRestorationProfile(originalState);
            Writes.Add("Restore");
            _state = _state with
            {
                Zone1PerformanceMode = originalState.Zone1PerformanceMode,
                Zone2PerformanceMode = originalState.Zone2PerformanceMode,
                CpuLevel = originalState.CpuLevel,
                GpuLevel = originalState.GpuLevel
            };
            return Result(true, "ok");
        }

        private void SetTo(RazerFanMode mode, FanSpeeds speeds) => _state = _state with
        {
            Zone1FanMode = mode,
            Zone2FanMode = mode,
            FirmwareReportedFan1Rpm = speeds.Fan1.Value,
            FirmwareReportedFan2Rpm = speeds.Fan2.Value
        };

        private RazerOwnershipObservation Observe() => new(
            _state.Zone1PerformanceMode,
            _state.Zone1FanMode,
            _state.Zone2PerformanceMode,
            _state.Zone2FanMode,
            0,
            []);

        private ThermalControlOperationResult Result(
            bool succeeded,
            string message,
            bool anyWrite = true) => new(
                succeeded,
                anyWrite,
                false,
                _state.IsAuto,
                message,
                _state,
                []);
    }
}
