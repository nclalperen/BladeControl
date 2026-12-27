using System.Text;
using BladeControl.Runtime;

namespace BladeControl.Cli.Tests;

/// <summary>
/// What <c>runtime status</c> shows when there is no scheduler history to show.
/// </summary>
/// <remarks>
/// The scheduler block is withheld when no session has run, which is right: a table of zeros
/// under a "Healthy" heading is absence dressed as measurement. But the runtime's own
/// diagnostics — total events, last failure, emergency status — used to be rendered from
/// inside that block, behind its early returns, so withholding the scheduler withheld those
/// too. A process that crashed, was restarted by the SCM, and failed to recover orphaned
/// Manual mode has by definition run no session; that is precisely when "Last failure" decides
/// whether the machine is safe, and precisely when it was hidden.
/// </remarks>
[TestClass]
public sealed class StatusRenderingTests
{
    [TestMethod]
    public void FailureIsShownEvenWhenNoSessionHasRun()
    {
        string report = Render(Status(
            "Faulted",
            lastFailureReason: "ORPHANED MANUAL MODE RECOVERY FAILED: injected Auto failure"));

        StringAssert.Contains(report, "No session has run since the runtime started.");
        StringAssert.Contains(report, "Last failure");
        StringAssert.Contains(report, "ORPHANED MANUAL MODE RECOVERY FAILED");
    }

    [TestMethod]
    public void EmergencyStatusSurvivesAnEmptyScheduler()
    {
        string report = Render(Status(
            "EmergencyHandoff",
            emergencyStatus: "Firmware Auto owns cooling."));

        StringAssert.Contains(report, "Emergency status");
        StringAssert.Contains(report, "Firmware Auto owns cooling.");
    }

    /// <summary>The scheduler block stays withheld; hoisting the diagnostics did not restore it.</summary>
    [TestMethod]
    public void AnEmptySchedulerIsStillNotRenderedAsZeroes()
    {
        string report = Render(Status("Stopped"));

        StringAssert.Contains(report, "No session has run since the runtime started.");
        Assert.IsFalse(
            report.Contains("Completed cycles", StringComparison.Ordinal),
            "An empty scheduler must not be rendered as a table of zeroes.");
        Assert.IsFalse(
            report.Contains("Slow cycles", StringComparison.Ordinal),
            "An empty scheduler must not be rendered as a table of zeroes.");
    }

    /// <summary>
    /// While Fixed is watched its loop reads and checks twice a second, although the runtime is
    /// Stopped. The session number is one of an earlier Dynamic.
    /// </summary>
    [TestMethod]
    public void AWatchedFixedIsShownAsCurrent()
    {
        string report = Render(Status("Stopped") with
        {
            SessionId = Guid.NewGuid(),
            CurrentProfile = "Fan/Fixed",
            FixedProtection = new FixedProtection(true, 2000, 2600)
        });

        AssertHas(report, "Session ID             <none>");
        AssertHas(report, "Heat protection        on");
        AssertHas(report, "Chosen speeds          fan 1 2000 RPM, fan 2 2600 RPM");
        AssertHas(report, "Raised by heat         no");
        AssertHas(report, "Current session telemetry");
        AssertHas(report, "Current watchdog observation");
        AssertHas(report, "Current session diagnostics");
        Assert.IsFalse(report.Contains("historical", StringComparison.Ordinal), report);
    }

    [DataTestMethod]
    [DataRow("CPU", "the CPU")]
    [DataRow("GPU", "the GPU")]
    [DataRow("Both", "the CPU and the GPU")]
    public void RaisedFansAreShownWithTheReason(string because, string shown)
    {
        string report = Render(Status("Stopped") with
        {
            CurrentProfile = "Fan/Fixed",
            FixedProtection = new FixedProtection(true, 2000, 2600, 5000, because)
        });

        AssertHas(report, "Chosen speeds          fan 1 2000 RPM, fan 2 2600 RPM");
        AssertHas(report, $"Raised by heat         both fans to 5000 RPM, because of {shown}");
    }

    [DataTestMethod]
    [DataRow("Heat", "it got too hot three times within 10 minutes")]
    [DataRow("Emergency", "the CPU or the GPU got so hot that the laptop had to take over")]
    [DataRow("Pause", "BladeControl was interrupted")]
    [DataRow("OutsideChange", "the mode or a level was changed outside BladeControl")]
    public void WhyFixedEndedIsShown(string because, string shown)
    {
        string report = Render(Status("Stopped") with
        {
            FixedProtection = new FixedProtection(
                false,
                EndedAt: DateTimeOffset.UtcNow.AddMinutes(-12),
                EndedBecause: because)
        });

        AssertHas(report, "Heat protection        off (Fixed is not on)");
        AssertHas(report, $"(12 min ago), because {shown}");
        AssertHas(report, "Last session telemetry (historical; not a current hardware read)");
    }

    [DataTestMethod]
    [DataRow("Stopped", "Pause", "BladeControl was interrupted")]
    [DataRow("Faulted", "Pause", "BladeControl was interrupted")]
    [DataRow("Stopped", "OutsideChange", "the mode or a level was changed outside BladeControl")]
    [DataRow("Faulted", "OutsideChange", "the mode or a level was changed outside BladeControl")]
    [DataRow("Stopped", "Emergency", "the CPU or the GPU got so hot that the laptop had to take over")]
    [DataRow("Faulted", "Emergency", "the CPU or the GPU got so hot that the laptop had to take over")]
    public void WhyDynamicEndedIsShown(string state, string because, string shown)
    {
        string report = Render(Status(state) with
        {
            FixedProtection = new FixedProtection(false),
            DynamicEnding = new DynamicEnding(
                DateTimeOffset.UtcNow.AddMinutes(-12),
                because)
        });

        AssertHas(report, $"Dynamic{Environment.NewLine}  Last ended             ");
        AssertHas(report, $"(12 min ago), because {shown}");
    }

    /// <summary>The user ended it, or the service is too old to say.</summary>
    [TestMethod]
    public void WithoutAnEndingNothingIsSaidAboutDynamic()
    {
        string report = Render(Status("Stopped") with
        {
            FixedProtection = new FixedProtection(false)
        });

        Assert.IsFalse(report.Contains("Last ended", StringComparison.Ordinal), report);
    }

    /// <summary>
    /// A speed that could not be taken back. Nobody looks then, and that is what has to be read
    /// here.
    /// </summary>
    [TestMethod]
    public void AFixedThatMayBeOnIsShownAsNotWatched()
    {
        string report = Render(Status("Stopped") with
        {
            CurrentProfile = "Fan/Fixed",
            StopWouldHandOver = true,
            FixedProtection = new FixedProtection(false)
        });

        AssertHas(
            report,
            "Heat protection        off. Fixed may still be on, and nobody watches the " +
            "temperatures. Give the fans back: runtime stop-thermal");
    }

    /// <summary>
    /// A fault in which a Stop would still hand something over. It is said for Fixed and for
    /// Dynamic alike, because the status does not always show whose fans they were.
    /// </summary>
    [DataTestMethod]
    [DataRow("Fan/Fixed", null, null, DisplayName = "a Stop of Fixed that failed")]
    [DataRow(null, null, null, DisplayName = "a Stop that a pause cut")]
    [DataRow(null, null, "Emergency handoff to firmware Auto failed: CPU 100 C",
        DisplayName = "an emergency whose handover failed")]
    [DataRow(null, "Heat", null, DisplayName = "an end by heat, or a failed Dynamic after one")]
    [DataRow(null, "Pause", null, DisplayName = "an end by a pause")]
    public void AHandoverThatWasNotConfirmedIsShownAsNotWatched(
        string? profile,
        string? endedBecause,
        string? emergencyStatus)
    {
        string report = Render(Status("Faulted", emergencyStatus: emergencyStatus) with
        {
            CurrentProfile = profile,
            StopWouldHandOver = true,
            FixedProtection = new FixedProtection(
                false,
                EndedAt: endedBecause is null ? null : DateTimeOffset.UtcNow,
                EndedBecause: endedBecause)
        });

        AssertHas(
            report,
            "Heat protection        off. The laptop did not confirm that it has the fans, and " +
            $"nobody watches the temperatures. Try again: runtime stop-thermal{Environment.NewLine}");
        Assert.IsFalse(report.Contains("Fixed may still be on", StringComparison.Ordinal), report);
    }

    /// <summary>A Stop would hand the fans over then too, but Dynamic watches them.</summary>
    [TestMethod]
    public void ARunningDynamicIsNoReasonToWarn()
    {
        string report = Render(Status("Running") with
        {
            CurrentProfile = "Thermal/default",
            StopWouldHandOver = true,
            FixedProtection = new FixedProtection(false)
        });

        AssertHas(report, $"Heat protection        off (Fixed is not on){Environment.NewLine}");
    }

    /// <summary>
    /// The laptop got its fans, and only the mode from before could not be put back. The fault still
    /// names the profile.
    /// </summary>
    [TestMethod]
    public void AFaultThatLeftTheFansWithTheLaptopDoesNotSayThatFixedMayBeOn()
    {
        string report = Render(Status("Faulted") with
        {
            CurrentProfile = "Fan/Fixed",
            FixedProtection = new FixedProtection(false)
        });

        AssertHas(report, $"Heat protection        off{Environment.NewLine}");
    }

    [DataTestMethod]
    [DataRow("Stopped", "off (Fixed is not on)")]
    [DataRow("Running", "off (Fixed is not on)")]
    [DataRow("Faulted", "off")]
    [DataRow("EmergencyHandoff", "off")]
    public void WithoutFixedItIsOff(string state, string shown)
    {
        string report = Render(Status(state) with { FixedProtection = new FixedProtection(false) });

        AssertHas(report, $"Heat protection        {shown}{Environment.NewLine}");
        Assert.IsFalse(report.Contains("Chosen speeds", StringComparison.Ordinal), report);
    }

    [TestMethod]
    public void AServiceThatDoesNotSaySoIsNotGuessedAbout()
    {
        string report = Render(Status("Stopped") with { CurrentProfile = "Fan/Fixed" });

        AssertHas(report, "Heat protection        not reported by this runtime");
    }

    [DataTestMethod]
    [DataRow(null, "")]
    [DataRow("ReadFailed", "; the last try failed")]
    [DataRow("OddValue", "; the last value was refused")]
    [DataRow("TooSlow", "; the last answer took too long")]
    [DataRow("AWordFromANewerService", "")]
    public void TheMeasuredFanSpeedIsShownWithItsAge(string? whyNot, string added)
    {
        string report = Render(Status("Running") with
        {
            FanSpeed = new FanSpeed(3800, 3700, 2.1, whyNot)
        });

        AssertHas(
            report,
            $"Measured fan speed     fan 1 3800 RPM, fan 2 3700 RPM (2 s ago){added}" +
            Environment.NewLine);
    }

    [DataTestMethod]
    [DataRow("NotReadYet", " (not read yet)")]
    [DataRow("ReadFailed", " (the last try failed)")]
    [DataRow("OddValue", " (the last value was refused)")]
    [DataRow("TooSlow", " (the last answer took too long)")]
    [DataRow("AWordFromANewerService", "")]
    [DataRow(null, "")]
    public void WithoutAMeasuredFanSpeedTheReasonIsShown(string? whyNot, string added)
    {
        string report = Render(Status("Stopped") with { FanSpeed = new FanSpeed(WhyNot: whyNot) });

        AssertHas(report, $"Measured fan speed     not available{added}{Environment.NewLine}");
    }

    [TestMethod]
    public void AnOlderServiceDoesNotReportTheMeasuredFanSpeed() =>
        AssertHas(
            Render(Status("Stopped")),
            $"Measured fan speed     not reported by this service{Environment.NewLine}");

    [TestMethod]
    public void TheMeasuredFanSpeedIsShownOnlyWhenAskedForEverything()
    {
        var writer = new StringWriter(new StringBuilder());
        BladeControl.Cli.Program.PrintRuntimeStatus(
            Status("Running") with { FanSpeed = new FanSpeed(3800, 3700, 2.1) },
            verbose: false,
            writer);

        Assert.IsFalse(writer.ToString().Contains("Measured", StringComparison.Ordinal));
    }

    private static void AssertHas(string report, string text) =>
        StringAssert.Contains(report, text, report);

    private static string Render(RuntimeStatusDto status)
    {
        var writer = new StringWriter(new StringBuilder());
        BladeControl.Cli.Program.PrintRuntimeStatus(status, verbose: true, writer);
        return writer.ToString();
    }

    private static RuntimeStatusDto Status(
        string state,
        string? lastFailureReason = null,
        string? emergencyStatus = null) => new(
        State: state,
        SessionId: null,
        StartTimestamp: null,
        CurrentProfile: null,
        CapturedOriginalPerformanceState: null,
        CurrentEffectiveFanTargetRpm: null,
        LatestAuthoritativeTelemetry: null,
        TelemetryHealth: null,
        Scheduler: SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)),
        SchedulerHealth: "Healthy",
        RuntimeBuild: "0.1.0+test",
        LastRazerWatchdogState: null,
        LastRazerWatchdogObservedAt: null,
        LastFailureReason: lastFailureReason,
        LastStartRejectionReason: null,
        EmergencyStatus: emergencyStatus,
        LastTelemetryAcquisitionDuration: TimeSpan.Zero,
        TelemetryAcquisition: null,
        ActuatorDuration: null,
        CpuAcquisition: null,
        GpuAcquisition: null,
        WatchdogCoalescedCount: 0,
        TotalEventCount: 3,
        RetainedThermalDecisionCount: 0,
        RetainedThermalTraceCount: 0,
        RecentEvents: []);
}
