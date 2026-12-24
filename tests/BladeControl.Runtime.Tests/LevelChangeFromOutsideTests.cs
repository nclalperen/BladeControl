using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Another program changes the graphics level inside Custom while Dynamic, or Fixed, is on.
/// </summary>
/// <remarks>
/// <para>The regular check reads the mode, which stays Custom. What gives the change away is the
/// driver: it names other limits. Dynamic follows them in two steps, so that neither the change
/// itself nor one wrong answer can end it.</para>
/// <para>These drive the production Razer client over a simulated HID device. The simulated driver
/// names the limits that belong to the graphics level, as measured on the reference machine.</para>
/// </remarks>
public abstract class LevelChangeFromOutsideCases
{
    private const string Fails = "fails";
    private const string IsCut = "is cut";
    private const string ShowsAnotherMode = "shows another mode";

    private static readonly RazerGpuPerformanceLevel Low = RazerGpuPerformanceLevel.Low;
    private static readonly RazerGpuPerformanceLevel High = RazerGpuPerformanceLevel.High;

    private static readonly HandoverLimits LowLimits = new(75, 77, 79);
    private static readonly HandoverLimits HighLimits = new(87, 89, 91);

    /// <summary>Full fans where the low limits want them, and the end where it was.</summary>
    private static readonly HandoverLimits FirstStep = new(75, 89, 91);

    private static readonly GpuThermalLimits NamedForLow = FakeRuntimeTelemetry.ReferenceGpuLimits;
    private static readonly GpuThermalLimits NamedForHigh = FakeRuntimeTelemetry.BalancedGpuLimits;

    private protected abstract SessionKind Kind { get; }

    // --- From High to Low ----------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(false, DisplayName = "in a quiet session")]
    [DataRow(true, DisplayName = "between a change made here and its second look")]
    public async Task AfterAChangeToLowBothFansGoToFullAndDynamicGoesOn(bool rightAfterAChangeHere)
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        if (rightAfterAChangeHere)
        {
            rig.ChangeHere(RazerCpuPerformanceLevel.Medium, High);
        }

        // Fixed stays at its own speed until the limit is lower.
        int quiet = Kind.IsFixed ? 2000 : 4800;
        rig.Telemetry.FixedGpuTemperature = 76;
        await rig.Cycles(4);
        rig.AssertFansAreAt(quiet);
        rig.AssertStatusNames(HighLimits);

        rig.SetOutside(Low);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        rig.AssertFansAreAt(quiet);
        await rig.Cycles(1);
        rig.AssertFansAreAt(5000);

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(LowLimits);
        await rig.Cycles(60);
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(LowLimits);
        rig.AssertFansAreAt(5000);
    }

    [DataTestMethod]
    [DataRow(false, 80, true, DisplayName = "still at 80")]
    [DataRow(false, 79, true, DisplayName = "at 79 by then")]
    [DataRow(false, 76.9, false, DisplayName = "below 77 by then")]
    [DataRow(true, 80, true, DisplayName = "after a change made here, still at 80")]
    [DataRow(true, 76.9, false, DisplayName = "after a change made here, below 77 by then")]
    public async Task AtEightyDynamicGoesOnUntilTheDriverHasNamedTheLowLimitsTwice(
        bool rightAfterAChangeHere,
        double afterwards,
        bool ends)
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        if (rightAfterAChangeHere)
        {
            rig.ChangeHere(RazerCpuPerformanceLevel.Medium, High);
        }

        rig.Telemetry.FixedGpuTemperature = 80;
        rig.SetOutside(Low);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(LowLimits);
        rig.AssertFansAreAt(5000);

        rig.Telemetry.FixedGpuTemperature = afterwards;
        await rig.Cycles(1);
        if (ends)
        {
            Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
            rig.AssertLaptopHasTheFansAt(
                Low,
                rightAfterAChangeHere ? RazerCpuPerformanceLevel.Medium : null);
            Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
            return;
        }

        await rig.Cycles(60);
        rig.AssertDynamicRuns();
    }

    // --- From Low to High ----------------------------------------------------------------------

    [TestMethod]
    public async Task HigherLimitsCountOnlyOnceTheDriverHasNamedThemTwice()
    {
        await using Rig rig = await Rig.Settled(Kind, Low);
        rig.AssertStatusNames(LowLimits);
        rig.SetOutside(High);

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(LowLimits);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(HighLimits);

        rig.Telemetry.FixedGpuTemperature = 82;
        await rig.Cycles(60);
        rig.AssertDynamicRuns();
    }

    /// <summary>Two equal answers are not enough when they come too close to each other.</summary>
    [TestMethod]
    public async Task HigherLimitsWaitForFiveSecondsAfterALateFirstAnswer()
    {
        await using Rig rig = await Rig.Settled(Kind, Low);
        rig.SetOutside(High);
        rig.Telemetry.AnswerLimitQuestion = () =>
        {
            rig.Telemetry.AnswerLimitQuestion = null;
            rig.Clock.Advance(TimeSpan.FromSeconds(3));
            return NamedForHigh;
        };

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(LowLimits);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(LowLimits);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(HighLimits);
    }

    // --- Answers that do not settle ------------------------------------------------------------

    [TestMethod]
    public async Task HighLowHighLoosensNothing()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.DriverNames(NamedForLow, NamedForHigh);

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(HighLimits);
    }

    [TestMethod]
    public async Task LowHighLowHighLoosensNothing()
    {
        await using Rig rig = await Rig.Settled(Kind, Low);
        rig.DriverNames(NamedForHigh, NamedForLow, NamedForHigh, NamedForHigh);

        for (int check = 0; check < 3; check++)
        {
            await rig.ToTheNextCheck();
            rig.AssertStatusNames(LowLimits);
        }

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(HighLimits);
    }

    [TestMethod]
    public async Task OneWrongAnswerAtEightyFiveDoesNotEndDynamic()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.Telemetry.FixedGpuTemperature = 85;
        rig.DriverNames(NamedForLow);

        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        await rig.ToTheNextCheck();
        await rig.ToTheNextCheck();

        rig.AssertDynamicRuns();
        rig.AssertStatusNames(HighLimits);
        await rig.StopAndAssertItKeeps(High);
    }

    // --- No answer -----------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("nothing", 1)]
    [DataRow("nothing", 12)]
    [DataRow("an error", 1)]
    [DataRow("an error", 12)]
    [DataRow("late", 1)]
    [DataRow("late", 12)]
    public async Task ADriverThatDoesNotAnswerWellEndsAndMovesNothing(string answer, int checks)
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.Telemetry.FixedCpuTemperature = 91;
        rig.Telemetry.FixedGpuTemperature = 85;
        int asked = rig.Telemetry.LimitQuestions;
        rig.Telemetry.AnswerLimitQuestion = () =>
        {
            switch (answer)
            {
                case "nothing":
                    return null;
                case "an error":
                    throw new InvalidOperationException("The driver is gone.");
                default:
                    rig.Clock.Advance(TimeSpan.FromSeconds(3));
                    return NamedForHigh;
            }
        };

        for (int check = 0; check < checks; check++)
        {
            await rig.ToTheNextCheck();
            rig.AssertDynamicRuns();
            rig.AssertStatusNames(HighLimits);
        }

        Assert.AreEqual(asked + checks, rig.Telemetry.LimitQuestions);
        Assert.AreEqual(answer == "late" ? 0 : 1, rig.Lines.Count, "Once, not at every check.");

        // The next good answer is taken in as ever.
        rig.Telemetry.AnswerLimitQuestion = null;
        rig.SetOutside(Low);
        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(FirstStep);
    }

    [TestMethod]
    public async Task ACheckWithoutAnAnswerIsLeftOut()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.DriverNames(NamedForLow, null, NamedForLow);

        await rig.ToTheNextCheck();
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(LowLimits);
    }

    // --- The levels ----------------------------------------------------------------------------

    /// <summary>
    /// The limits move without the levels. The levels are asked for again until they are known,
    /// and only then does the event list have another line, which makes the app read them too.
    /// </summary>
    [DataTestMethod]
    [DataRow(Fails, 1)]
    [DataRow(Fails, 12)]
    [DataRow(IsCut, 1)]
    [DataRow(IsCut, 12)]
    [DataRow(ShowsAnotherMode, 1)]
    [DataRow(ShowsAnotherMode, 12)]
    public async Task LevelsThatCannotBeReadEndNothingAndAreReadAgain(string trouble, int checks)
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.Telemetry.FixedCpuTemperature = 91;
        rig.Telemetry.FixedGpuTemperature = 76;

        // To full fans first. A fan write reads the speeds as well, and is not to be disturbed.
        await rig.Cycles(4);
        rig.AssertFansAreAt(5000);
        rig.SetOutside(Low, RazerCpuPerformanceLevel.Medium);
        rig.TroubleWithLevels = trouble;

        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(FirstStep);
        Assert.AreEqual(1, rig.Lines.Count);
        for (int check = 1; check < checks; check++)
        {
            await rig.ToTheNextCheck();
            rig.AssertDynamicRuns();
            rig.AssertStatusNames(LowLimits);
            Assert.AreEqual(2, rig.Lines.Count, "One for each step.");
        }

        rig.TroubleWithLevels = null;
        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(LowLimits);
        Assert.AreEqual(checks == 1 ? 2 : 3, rig.Lines.Count);

        await rig.StopAndAssertItKeeps(Low, RazerCpuPerformanceLevel.Medium);
    }

    /// <summary>
    /// A level this build never writes cannot be put back. The event list says so, and nobody
    /// asks for it again.
    /// </summary>
    [TestMethod]
    public async Task LevelsThatCannotBeWrittenAreNamedAndTheEarlierOnesStay()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.SetOutside(Low, RazerCpuPerformanceLevel.Overclock);

        await rig.ToTheNextCheck();
        StringAssert.Contains(
            rig.Lines.Single().Message,
            "Stopping will restore the levels from before the change");
        int calls = rig.Transport.Requests.Count;
        await rig.ToTheNextCheck();

        Assert.AreEqual(calls + Rig.CallsPerCheck, rig.Transport.Requests.Count);
        rig.AssertDynamicRuns();
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(High, rig.Transport.GpuLevel);
    }

    // --- A change made here afterwards ---------------------------------------------------------

    /// <summary>
    /// The levels set outside could not be taken in, so the ones from before are still what a stop
    /// puts back. The limits have moved all the same, and choosing those levels moves them again.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "GPU High")]
    [DataRow(false, DisplayName = "GPU Low")]
    public async Task ChoosingTheEarlierLevelsHereBringsTheirLimitsAtOnce(bool high)
    {
        await using Rig rig = await Rig.Settled(Kind, high ? High : Low);
        rig.SetOutside(high ? Low : High, RazerCpuPerformanceLevel.Overclock);
        await rig.ToTheNextCheck();
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(high ? LowLimits : HighLimits);

        rig.ChangeHere(RazerCpuPerformanceLevel.Low, high ? High : Low);
        rig.AssertStatusNames(high ? HighLimits : LowLimits);

        rig.Telemetry.FixedGpuTemperature = 80;
        await rig.Cycles(60);
        Assert.AreEqual(
            high ? RuntimeState.Running : RuntimeState.EmergencyHandoff,
            rig.State);
    }

    /// <summary>
    /// The same, when a change that failed here finds those levels before a regular check does.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "GPU High")]
    [DataRow(false, DisplayName = "GPU Low")]
    public async Task ChoosingTheEarlierLevelsAfterAFailedChangeBringsTheirLimitsAtOnce(bool high)
    {
        await using Rig rig = await Rig.Settled(Kind, high ? High : Low);
        await rig.Cycles(2);
        rig.SetOutside(high ? Low : High, RazerCpuPerformanceLevel.Overclock);
        rig.FailAChangeHere();
        await rig.Cycles(1);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads, "The look after the failed change.");
        rig.AssertStatusNames(LowLimits);

        rig.ChangeHere(RazerCpuPerformanceLevel.Low, high ? High : Low);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads, "The session did not know them.");
        rig.AssertStatusNames(high ? HighLimits : LowLimits);
    }

    /// <summary>What was open belongs to the levels that were left.</summary>
    [TestMethod]
    public async Task AChangeMadeHereEndsAnOpenFirstStep()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.SetOutside(Low, RazerCpuPerformanceLevel.Medium);
        rig.TroubleWithLevels = Fails;
        await rig.ToTheNextCheck();
        rig.AssertStatusNames(FirstStep);
        Assert.AreEqual(1, rig.Lines.Count);
        rig.TroubleWithLevels = null;

        rig.ChangeHere(RazerCpuPerformanceLevel.High, High);
        rig.AssertStatusNames(HighLimits);
        Assert.AreEqual(2, rig.Lines.Count, "The change.");
        await rig.ToTheNextCheck();
        Assert.AreEqual(3, rig.Lines.Count, "Its limits are confirmed.");
        await rig.ToTheNextCheck();
        await rig.ToTheNextCheck();
        Assert.AreEqual(3, rig.Lines.Count, "Nothing is left of the first step.");
        rig.AssertStatusNames(HighLimits);

        await rig.StopAndAssertItKeeps(High, RazerCpuPerformanceLevel.High);
    }

    // --- What the end leaves on ----------------------------------------------------------------

    [DataTestMethod]
    [DataRow("in a quiet session", false)]
    [DataRow("in a quiet session", true)]
    [DataRow("3 seconds after the start", false)]
    [DataRow("3 seconds after the start", true)]
    [DataRow("and the first read of the levels fails", false)]
    [DataRow("and the first read of the levels fails", true)]
    public async Task TheEndKeepsWhatIsReallyOn(string when, bool emergency)
    {
        await using Rig rig = when == "3 seconds after the start"
            ? Rig.JustStarted(Kind, High)
            : await Rig.Settled(Kind, High);
        await rig.Cycles(when == "3 seconds after the start" ? 6 : 0);
        rig.SetOutside(Low, RazerCpuPerformanceLevel.Medium);
        if (when == "and the first read of the levels fails")
        {
            rig.TroubleWithLevels = Fails;
        }

        await rig.ToTheNextCheck();
        rig.TroubleWithLevels = null;
        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(LowLimits);

        if (emergency)
        {
            rig.Telemetry.FixedCpuTemperature = 100;
            await rig.Cycles(1);
            Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
            rig.AssertLaptopHasTheFansAt(Low, RazerCpuPerformanceLevel.Medium);
            return;
        }

        await rig.StopAndAssertItKeeps(Low, RazerCpuPerformanceLevel.Medium);
    }

    /// <summary>The first answer has already moved what the end puts back. It has to move back.</summary>
    [TestMethod]
    public async Task ThereAndBackWithinTwoChecksKeepsTheLevelThatIsOn()
    {
        await using Rig rig = await Rig.Settled(Kind, Low);
        rig.SetOutside(High);
        await rig.ToTheNextCheck();
        rig.SetOutside(Low);
        await rig.ToTheNextCheck();
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(LowLimits);

        await rig.StopAndAssertItKeeps(Low);
    }

    // --- The event list ------------------------------------------------------------------------

    /// <summary>The app reads the levels again only for a line of this kind.</summary>
    [TestMethod]
    public async Task EachStepIsOneLineInTheEventList()
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        rig.SetOutside(Low);

        await rig.ToTheNextCheck();
        Assert.AreEqual(1, rig.Lines.Count);
        await rig.ToTheNextCheck();
        Assert.AreEqual(2, rig.Lines.Count);
        await rig.Cycles(60);
        Assert.AreEqual(2, rig.Lines.Count);
        Assert.IsTrue(rig.Lines.All(line => line.Succeeded));
    }

    // --- What stays as it was ------------------------------------------------------------------

    /// <summary>Asking the driver costs no exchange with the laptop, and most changes none either.</summary>
    [DataTestMethod]
    [DataRow("nothing")]
    [DataRow("the CPU level")]
    [DataRow("the GPU to Medium")]
    public async Task WithTheSameLimitsNothingHappens(string changed)
    {
        await using Rig rig = await Rig.Settled(Kind, High);
        switch (changed)
        {
            case "the CPU level":
                rig.SetOutside(High, RazerCpuPerformanceLevel.High);
                break;
            case "the GPU to Medium":
                rig.SetOutside(RazerGpuPerformanceLevel.Medium);
                break;
        }

        int calls = rig.Transport.Requests.Count;
        int asked = rig.Telemetry.LimitQuestions;
        for (int check = 0; check < 12; check++)
        {
            await rig.ToTheNextCheck();
        }

        Assert.AreEqual(calls + (12 * Rig.CallsPerCheck), rig.Transport.Requests.Count);
        Assert.AreEqual(asked + 12, rig.Telemetry.LimitQuestions);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads, "One to start and one to confirm.");
        Assert.AreEqual(0, rig.Lines.Count);
        rig.AssertDynamicRuns();
        rig.AssertStatusNames(HighLimits);
    }

    [TestMethod]
    public async Task InBalancedAndSilentTheDriverIsNotAsked()
    {
        foreach (RazerPerformanceMode mode in
                 new[] { RazerPerformanceMode.Balanced, RazerPerformanceMode.Silent })
        {
            await using Rig rig = await Rig.Settled(Kind, High, mode);
            for (int check = 0; check < 12; check++)
            {
                await rig.ToTheNextCheck();
            }

            rig.AssertDynamicRuns();
            Assert.AreEqual(0, rig.Telemetry.LimitQuestions, $"{mode}");
        }
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        /// <summary>The mode of both zones.</summary>
        internal const int CallsPerCheck = 2;

        private int _checks;

        private Rig(SessionKind kind, RazerGpuPerformanceLevel gpu, RazerPerformanceMode mode)
        {
            Kind = kind;
            Transport = new StatefulPerformanceTransport(mode, RazerCpuPerformanceLevel.Low, gpu)
            {
                AfterRequest = DisturbTheLevels
            };
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                GpuThermalLimits = LimitsOf(mode, gpu),
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock);
            Runtime.EventPublished += Note;
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SessionKind Kind { get; }

        /// <summary>See <see cref="SessionKind.StateOf"/>.</summary>
        internal RuntimeState State => Kind.StateOf(Runtime);

        internal void Start() => Kind.Start(Runtime);

        /// <summary>The lines that make the app read the levels, since the session settled.</summary>
        internal List<RecoveryResultEvent> Lines { get; } = [];

        /// <summary>What goes wrong whenever the whole state of the laptop is read.</summary>
        internal string? TroubleWithLevels { get; set; }

        internal static Rig JustStarted(
            SessionKind kind,
            RazerGpuPerformanceLevel gpu,
            RazerPerformanceMode? mode = null)
        {
            Rig rig = new(kind, gpu, mode ?? RazerPerformanceMode.Custom);
            rig.Start();
            return rig;
        }

        /// <summary>
        /// Cool, and with the limits of its level confirmed. Until then the low ones count in
        /// Custom, whatever the level is.
        /// </summary>
        internal static async Task<Rig> Settled(
            SessionKind kind,
            RazerGpuPerformanceLevel gpu,
            RazerPerformanceMode? mode = null)
        {
            Rig rig = JustStarted(kind, gpu, mode);
            await rig.ToTheNextCheck();
            Assert.AreEqual(2, rig.Telemetry.QualificationReads);
            rig.Lines.Clear();
            return rig;
        }

        /// <summary>Changes the levels the way another program does.</summary>
        internal void SetOutside(
            RazerGpuPerformanceLevel gpu,
            RazerCpuPerformanceLevel? cpu = null)
        {
            Transport.GpuLevel = gpu;
            Transport.CpuLevel = cpu ?? Transport.CpuLevel;
            Telemetry.GpuThermalLimits = LimitsOf(Transport.Zone1Mode, gpu);
        }

        /// <summary>Changes the levels through the service.</summary>
        internal void ChangeHere(RazerCpuPerformanceLevel cpu, RazerGpuPerformanceLevel gpu)
        {
            Telemetry.GpuThermalLimits = LimitsOf(RazerPerformanceMode.Custom, gpu);
            Assert.AreEqual(
                PerformanceApplyOutcome.Applied,
                Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(cpu, gpu)).Outcome);
        }

        /// <summary>A change through the service that cannot even read the laptop.</summary>
        internal void FailAChangeHere()
        {
            int writes = Transport.WriteCount;
            _ = Transport.FailCallNumbers.Add(Transport.Requests.Count + 1);
            bool failed;
            try
            {
                failed = !Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded;
            }
            catch (Exception)
            {
                failed = true;
            }

            Assert.IsTrue(failed);
            Assert.AreEqual(writes, Transport.WriteCount);
        }

        /// <summary>
        /// The next answers to the question for the limits. Afterwards the driver names those of
        /// the level that is on.
        /// </summary>
        internal void DriverNames(params GpuThermalLimits?[] answers)
        {
            var next = new Queue<GpuThermalLimits?>(answers);
            Telemetry.AnswerLimitQuestion = () =>
                next.TryDequeue(out GpuThermalLimits? answer) ? answer : Telemetry.GpuThermalLimits;
        }

        internal async Task Cycles(int count)
        {
            for (int cycle = 0; cycle < count && State == RuntimeState.Running; cycle++)
            {
                Clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }

        /// <summary>
        /// Runs up to the end of the cycle with the next regular check. The next reading comes
        /// after it.
        /// </summary>
        internal async Task ToTheNextCheck()
        {
            int before = _checks;
            while (_checks == before)
            {
                AssertDynamicRuns();
                await Cycles(1);
            }
        }

        internal void AssertDynamicRuns() => Assert.AreEqual(
            RuntimeState.Running,
            State,
            Runtime.GetStatus().RecentEvents.LastOrDefault()?.Message);

        /// <summary>What a client is told about the limits that count.</summary>
        internal void AssertStatusNames(HandoverLimits expected) => Assert.AreEqual(
            expected,
            RuntimeIpcDtoMapper.ToSummaryDto(Runtime.GetStatus()).GpuLimits);

        internal void AssertFansAreAt(int rpm)
        {
            Assert.AreEqual(rpm, Transport.Fan1Rpm);
            Assert.AreEqual(rpm, Transport.Fan2Rpm);
        }

        internal void AssertLaptopHasTheFansAt(
            RazerGpuPerformanceLevel gpu,
            RazerCpuPerformanceLevel? cpu = null)
        {
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            Assert.AreEqual(RazerPerformanceMode.Custom, Transport.Zone1Mode);
            Assert.AreEqual(RazerPerformanceMode.Custom, Transport.Zone2Mode);
            Assert.AreEqual(gpu, Transport.GpuLevel);
            Assert.AreEqual(cpu ?? RazerCpuPerformanceLevel.Low, Transport.CpuLevel);
        }

        internal async Task StopAndAssertItKeeps(
            RazerGpuPerformanceLevel gpu,
            RazerCpuPerformanceLevel? cpu = null)
        {
            ThermalSessionResult? result = await Runtime.StopThermalControlAsync();
            Assert.IsTrue(result!.Succeeded, result.Message);
            Assert.AreEqual(RuntimeState.Stopped, State);
            AssertLaptopHasTheFansAt(gpu, cpu);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        private static GpuThermalLimits LimitsOf(
            RazerPerformanceMode mode,
            RazerGpuPerformanceLevel gpu) =>
            mode == RazerPerformanceMode.Balanced ||
            (mode == RazerPerformanceMode.Custom && gpu != Low)
                ? NamedForHigh
                : NamedForLow;

        private void Note(RuntimeEvent item)
        {
            switch (item)
            {
                case RazerWatchdogCheckEvent:
                    _checks++;
                    break;
                case RecoveryResultEvent line:
                    Lines.Add(line);
                    break;
            }
        }

        /// <summary>
        /// A read of the whole state begins with the fan speeds and ends with the levels. The
        /// regular check reads neither.
        /// </summary>
        private void DisturbTheLevels(RazerPacket packet)
        {
            bool begins = packet.CommandId == RazerCommands.GetFanRpmCommandId &&
                packet.Arguments[1] == (byte)RazerZone.Zone1;
            bool readsLevels = packet.CommandId == RazerCommands.GetPerformanceBoostLevelCommandId;
            switch (TroubleWithLevels)
            {
                case Fails when begins:
                    _ = Transport.FailCallNumbers.Add(Transport.Requests.Count);
                    break;
                case IsCut when begins:
                    Clock.Pause(TimeSpan.FromMinutes(2));
                    break;
                case ShowsAnotherMode when begins:
                    Transport.Zone2Mode = RazerPerformanceMode.Silent;
                    break;
                case ShowsAnotherMode when readsLevels:
                    Transport.Zone2Mode = RazerPerformanceMode.Custom;
                    break;
            }
        }
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class LevelChangeFromOutsideTests : LevelChangeFromOutsideCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedLevelChangeFromOutsideTests : LevelChangeFromOutsideCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
