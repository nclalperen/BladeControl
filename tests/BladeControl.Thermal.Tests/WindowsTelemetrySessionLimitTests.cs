using BladeControl.Hardware.Windows.Telemetry;
using BladeControl.Hardware.Windows.Telemetry.Nvml;
using BladeControl.Telemetry;
using FakeNvmlApi = BladeControl.Thermal.Tests.NvmlTelemetryProviderTests.FakeNvmlApi;

namespace BladeControl.Thermal.Tests;

/// <summary>
/// GPU thermal limits belong to the performance mode the machine is in when it is asked, not to
/// the one it was in when the telemetry session opened.
/// </summary>
/// <remarks>
/// These run the production <see cref="WindowsTelemetrySession"/> over a fake driver on purpose.
/// The runtime's telemetry double exposed its limits as a live property, which described a
/// session that re-reads them; the real one read them once and cached them, so a machine moved
/// from Balanced to Silent went on being protected by thresholds twelve degrees too high.
/// </remarks>
[TestClass]
public sealed class WindowsTelemetrySessionLimitTests
{
    // The fake reports 55 C, so these margins anchor at 87 C and 75 C.
    private const int BalancedMargin = 32;
    private const int SilentMargin = 20;

    [TestMethod]
    public void QualificationFollowsAPerformanceModeChangeMadeAfterOpening()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        AssertLimits(session.QualifyThermalOwnership().GpuThermalLimits, 87, 89, 92);

        api.MarginCelsius = SilentMargin;

        AssertLimits(session.QualifyThermalOwnership().GpuThermalLimits, 75, 77, 80);
        AssertLimits(session.Capabilities.GpuThermalLimits, 75, 77, 80);
    }

    /// <summary>
    /// The limits a session opened with are not a fallback. A discovery that fails now says
    /// nothing is known now, and the previous numbers describe a mode the machine may have left.
    /// </summary>
    [TestMethod]
    public void FailedRediscoveryLeavesNoLimitsRatherThanTheOldOnes()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        Assert.IsNotNull(session.QualifyThermalOwnership().GpuThermalLimits);

        api.MarginResult = NvmlResult.Unknown;
        ThermalOwnershipQualification refused = session.QualifyThermalOwnership();

        Assert.IsNull(refused.GpuThermalLimits);
        Assert.IsNull(session.Capabilities.GpuThermalLimits);
        Assert.IsFalse(refused.GpuThermalLimitsKnown);
        Assert.IsFalse(refused.ThermalOwnershipReady);
        StringAssert.Contains(refused.GpuThermalLimitDiagnostic, "GPU thermal margin");
    }

    /// <summary>
    /// The margin and the temperature are separate calls. A core that warms by a degree between
    /// them gives an anchor of 86 or 88, which describes no mode. Reading again finds the limits
    /// at once. A start would be refused without them, and a running session goes on without them
    /// only twice in a row.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void ATemperatureTickBetweenTheTwoReadsIsReadAgain(int ticks)
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        for (int tick = 0; tick < ticks; tick++)
        {
            api.NextMargins.Enqueue(BalancedMargin + 1);
        }

        AssertLimits(session.QualifyThermalOwnership().GpuThermalLimits, 87, 89, 92);
    }

    /// <summary>Retrying is for a value that settles. One that does not is still refused.</summary>
    [TestMethod]
    public void AnAnchorThatStaysUnrecognisedIsRefusedAfterThreeAttempts()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        api.MarginCelsius = BalancedMargin + 1;
        int reads = api.MarginReads;

        ThermalOwnershipQualification refused = session.QualifyThermalOwnership();

        Assert.IsNull(refused.GpuThermalLimits);
        Assert.IsFalse(refused.ThermalOwnershipReady);
        Assert.AreEqual(3, api.MarginReads - reads);
        StringAssert.Contains(refused.GpuThermalLimitDiagnostic, "88 C");
    }

    /// <summary>An older driver can lack the entry point altogether, which throws.</summary>
    [TestMethod]
    public void RediscoveryThatThrowsIsAFailedDiscovery()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);

        api.MarginException = new EntryPointNotFoundException("nvmlDeviceGetMarginTemperature");
        ThermalOwnershipQualification refused = session.QualifyThermalOwnership();

        Assert.IsNull(refused.GpuThermalLimits);
        Assert.IsNull(session.Capabilities.GpuThermalLimits);
        Assert.IsFalse(refused.ThermalOwnershipReady);
        StringAssert.Contains(
            refused.GpuThermalLimitDiagnostic,
            "nvmlDeviceGetMarginTemperature");
    }

    /// <summary>A refusal is not permanent: the next discovery is judged on its own.</summary>
    [TestMethod]
    public void QualificationRecoversOnceDiscoverySucceedsAgain()
    {
        FakeNvmlApi api = Balanced();
        api.MarginResult = NvmlResult.Unknown;
        using WindowsTelemetrySession session = Open(api);
        Assert.IsNull(session.QualifyThermalOwnership().GpuThermalLimits);

        api.MarginResult = NvmlResult.Success;

        AssertLimits(session.QualifyThermalOwnership().GpuThermalLimits, 87, 89, 92);
    }

    /// <summary>
    /// Limits are read at a qualification or when they are asked for. The 500 ms path must not pay
    /// for them, and must not change them either.
    /// </summary>
    [TestMethod]
    public void ControlSamplesNeverReadLimits()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        _ = session.QualifyThermalOwnership();
        int limitReads = api.ThermalLimitReads;
        int marginReads = api.MarginReads;
        api.MarginCelsius = SilentMargin;

        for (int index = 0; index < 20; index++)
        {
            _ = session.GetControlSample();
        }

        Assert.AreEqual(limitReads, api.ThermalLimitReads);
        Assert.AreEqual(marginReads, api.MarginReads);
        AssertLimits(session.Capabilities.GpuThermalLimits, 87, 89, 92);
    }

    /// <summary>
    /// The verbose diagnostic list reports the current discovery, not one line for every
    /// qualification since the service started.
    /// </summary>
    [TestMethod]
    public void DiagnosticsDescribeOnlyTheLatestDiscovery()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        _ = session.QualifyThermalOwnership();
        api.MarginCelsius = SilentMargin;
        _ = session.QualifyThermalOwnership();

        string line = session.Capabilities.Diagnostics
            .Single(entry => entry.Contains("GPU thermal limits", StringComparison.Ordinal));
        StringAssert.Contains(line, "max operating 75 C");
    }

    // --- Only the question for the limits ------------------------------------------------------

    /// <summary>
    /// A running session asks for them every five seconds. That must cost no sensor reading, and
    /// must not change what the last qualification has established.
    /// </summary>
    [TestMethod]
    public void AskingForTheLimitsReadsOnlyThemAndChangesNothing()
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        _ = session.QualifyThermalOwnership();
        TelemetryCapabilities known = session.Capabilities;
        int power = api.PowerManagementLimitReads;
        int limitReads = api.ThermalLimitReads;
        TimeSpan cpu = session.LastCpuAcquisitionDuration;
        TimeSpan gpu = session.LastGpuAcquisitionDuration;
        api.MarginCelsius = SilentMargin;

        AssertLimits(session.ReadGpuThermalLimits(), 75, 77, 80);

        Assert.AreEqual(limitReads + 1, api.ThermalLimitReads);
        Assert.AreEqual(power, api.PowerManagementLimitReads);
        Assert.AreEqual(cpu, session.LastCpuAcquisitionDuration, "No CPU reading.");
        Assert.AreEqual(gpu, session.LastGpuAcquisitionDuration, "No GPU reading.");
        Assert.AreSame(known, session.Capabilities);
    }

    [DataTestMethod]
    [DataRow("an error", DisplayName = "the driver answers with an error")]
    [DataRow("no entry point", DisplayName = "the driver lacks the entry point")]
    [DataRow("unknown limits", DisplayName = "the driver names limits nobody knows")]
    public void AQuestionForTheLimitsThatFailsForgetsNothing(string failure)
    {
        FakeNvmlApi api = Balanced();
        using WindowsTelemetrySession session = Open(api);
        _ = session.QualifyThermalOwnership();
        TelemetryCapabilities known = session.Capabilities;
        switch (failure)
        {
            case "an error":
                api.MarginResult = NvmlResult.Unknown;
                break;
            case "no entry point":
                api.MarginException =
                    new EntryPointNotFoundException("nvmlDeviceGetMarginTemperature");
                break;
            default:
                api.MarginCelsius = BalancedMargin + 1;
                break;
        }

        Assert.IsNull(session.ReadGpuThermalLimits());

        Assert.AreSame(known, session.Capabilities);
        _ = session.GetControlSample();
        AssertLimits(session.Capabilities.GpuThermalLimits, 87, 89, 92);
    }

    private static FakeNvmlApi Balanced() => new()
    {
        MarginCelsius = BalancedMargin,

        // What the reference part answers in every mode: a ceiling, not an operating limit.
        LegacyShutdown = 100
    };

    private static WindowsTelemetrySession Open(FakeNvmlApi api)
    {
        Assert.IsTrue(
            NvmlTelemetryProvider.TryOpen(
                api,
                null,
                out NvmlTelemetryProvider? gpu,
                out bool ambiguous,
                out IReadOnlyList<TelemetryGpuIdentity> gpus,
                out string diagnostic),
            diagnostic);
        return new WindowsTelemetrySession(
            razerClient: null,
            cpu: null,
            gpu,
            ambiguous,
            gpus,
            SafeProvenance(),
            []);
    }

    private static PawnIoProvenance SafeProvenance() => new(
        true,
        "test",
        "test",
        "Running",
        "test",
        "Valid",
        "test",
        "test",
        "test",
        "test",
        "test",
        true,
        []);

    private static void AssertLimits(
        GpuThermalLimits? limits,
        double maxOperating,
        double slowdown,
        double shutdown)
    {
        Assert.IsNotNull(limits);
        Assert.AreEqual(maxOperating, limits.MaxOperatingCelsius);
        Assert.AreEqual(slowdown, limits.HardwareSlowdownCelsius);
        Assert.AreEqual(shutdown, limits.HardwareShutdownCelsius);
    }
}
