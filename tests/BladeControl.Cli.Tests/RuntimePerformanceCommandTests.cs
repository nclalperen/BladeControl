using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Cli.Tests;

/// <summary>
/// <c>runtime perf</c> goes through the service, and reports what the firmware then said rather
/// than what was asked for.
/// </summary>
[TestClass]
public sealed class RuntimePerformanceCommandTests
{
    [TestMethod]
    public async Task EveryAllowedPairIsSentAndReadBack()
    {
        foreach (RazerCpuPerformanceLevel cpu in PerformanceLevelPolicy.CpuLevels)
        {
            foreach (RazerGpuPerformanceLevel gpu in PerformanceLevelPolicy.GpuLevels)
            {
                var service = new FakeService();

                Outcome outcome = await Run(
                    service,
                    "custom",
                    "--cpu",
                    cpu.ToString().ToLowerInvariant(),
                    "--gpu",
                    gpu.ToString().ToLowerInvariant());

                Assert.AreEqual(0, outcome.ExitCode, outcome.Error);
                Assert.AreEqual(
                    new ApplyPerformanceProfileRequest("Custom", cpu.ToString(), gpu.ToString()),
                    service.Applied.Single());
                StringAssert.Contains(outcome.Output, $"Read back: Custom, CPU {cpu}, GPU {gpu}");
            }
        }
    }

    [DataTestMethod]
    [DataRow("balanced", "Balanced")]
    [DataRow("SILENT", "Silent")]
    public async Task AModeWithoutLevelsIsReadBackToo(string typed, string mode)
    {
        var service = new FakeService();

        Outcome outcome = await Run(service, typed);

        Assert.AreEqual(0, outcome.ExitCode, outcome.Error);
        Assert.AreEqual(
            new ApplyPerformanceProfileRequest(mode, null, null),
            service.Applied.Single());

        // The levels the laptop still reports are left over from Custom.
        Assert.AreEqual($"Read back: {mode}", outcome.Output.Trim());
    }

    [DataTestMethod]
    [DataRow("custom")]
    [DataRow("custom", "--cpu", "high")]
    [DataRow("custom", "--cpu", "overclock", "--gpu", "low")]
    [DataRow("custom", "--cpu", "low", "--gpu", "boost")]
    [DataRow("turbo")]
    public async Task ARefusedChoiceNeverReachesTheService(params string[] args)
    {
        var service = new FakeService();

        Outcome outcome = await Run(service, args);

        Assert.AreEqual(2, outcome.ExitCode);
        Assert.AreEqual(0, service.Applied.Count);
    }

    /// <summary>
    /// The request can succeed while the change does not: the service answers, and says that
    /// the firmware did not take it. That used to be printed as applied.
    /// </summary>
    [TestMethod]
    public async Task AChangeTheFirmwareDidNotTakeIsAFailure()
    {
        var service = new FakeService { Verified = false };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, "verification mismatch");
        Assert.IsFalse(outcome.Output.Contains("applied", StringComparison.Ordinal));
    }

    [DataTestMethod]
    [DataRow("Restored", "The state from before was put back.")]
    [DataRow("RestorationFailed", "The state from before could not be put back.")]
    public async Task AFailureSaysWhatBecameOfTheOldStateAndWhatIsInForce(
        string result,
        string expected)
    {
        var service = new FakeService
        {
            Verified = false,
            FailedOutcome = result,
            ReportedCpu = "High"
        };

        Outcome outcome = await Run(service, "custom", "--cpu", "low", "--gpu", "low");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, expected);
        StringAssert.Contains(outcome.Output, "Read back: Custom, CPU High, GPU Low");
    }

    /// <summary>
    /// The service said no before it wrote anything. That is not a laptop that did not take it.
    /// </summary>
    [TestMethod]
    public async Task ARefusalOfTheServiceIsCalledOneAndGivesTheReason()
    {
        const string Reason =
            "Too warm to change this now: GPU 78 \u00B0C, works below 75 \u00B0C. " +
            "Nothing was changed.";
        var service = new FakeService
        {
            Verified = false,
            FailedOutcome = "Refused",
            FailedMessage = Reason,
            Status = ThermalIpcCommandTests.Status("Running")
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, $"Performance change refused: {Reason}");
        Assert.IsFalse(outcome.Error.Contains("apply failed", StringComparison.Ordinal));
    }

    /// <summary>
    /// A level with unknown limits ends Dynamic and stays in force. Reads are refused by then,
    /// so the command used to say only that it could not read back.
    /// </summary>
    [TestMethod]
    public async Task AChangeThatEndsDynamicSaysSoAndNamesTheLevelInForce()
    {
        var service = new FakeService
        {
            Status = ThermalIpcCommandTests.Status("EmergencyHandoff") with
            {
                EmergencyStatus = "the new state does not qualify",
                PerformanceAfterEmergency = new PerformanceStateDto(
                    new RuntimeModeDto("Custom", "Auto", "Custom", "Auto"),
                    "Medium",
                    "Low",
                    0,
                    0)
            }
        };

        Outcome outcome = await Run(service, "custom", "--cpu", "medium", "--gpu", "low");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, "applied the change, and then stopped for safety");
        StringAssert.Contains(outcome.Error, "The laptop now controls the fans.");
        StringAssert.Contains(outcome.Error, "the new state does not qualify");
        StringAssert.Contains(outcome.Output, "Read back: Custom, CPU Medium, GPU Low");
    }

    /// <summary>
    /// Other software can take a fan back after the handover. Whatever becomes of the question,
    /// the reason, the advice and the level in force are still there.
    /// </summary>
    [DataTestMethod]
    [DataRow("Auto/Auto", true)]
    [DataRow("Manual/Auto", false)]
    [DataRow("refused", false)]
    [DataRow("no connection", false)]
    public async Task AfterAnEmergencyPerfNamesTheLaptopOnlyAfterALook(string fans, bool named)
    {
        var service = new FakeService
        {
            Fans = fans,
            Status = ThermalIpcCommandTests.Status("EmergencyHandoff") with
            {
                EmergencyStatus = "the new state does not qualify",
                PerformanceAfterEmergency = new PerformanceStateDto(
                    new RuntimeModeDto("Silent", "Auto", "Silent", "Auto"),
                    "Low",
                    "Low",
                    0,
                    0)
            }
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        CollectionAssert.AreEqual(
            new[]
            {
                "The service applied the change, and then stopped for safety.",
                named
                    ? "The laptop now controls the fans."
                    : "The service cannot confirm who controls the fans.",
                "Reason: the new state does not qualify",
                "Restart Windows. Choose Restart, not Shut down."
            },
            outcome.Error.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        StringAssert.Contains(outcome.Output, "Read back: Silent");
    }

    /// <summary>The level matches here, which must not hide that the fans are unaccounted for.</summary>
    [TestMethod]
    public async Task AFaultAfterTheChangeIsAFailureThatNamesNoOwner()
    {
        var service = new FakeService { Status = ThermalIpcCommandTests.Status("Faulted") };

        Outcome outcome = await Run(service, "custom", "--cpu", "medium", "--gpu", "low");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, "cannot confirm who controls the fans");
        Assert.IsFalse(outcome.Error.Contains("The laptop now controls", StringComparison.Ordinal));
        StringAssert.Contains(outcome.Output, "Read back: Custom, CPU Medium, GPU Low");
    }

    /// <summary>
    /// After a pause of the laptop a change can end Dynamic without a lock. The change was
    /// taken, so without a word nobody would notice that Dynamic is off.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, "Auto/Auto", "The service applied the change, but Dynamic ended. ")]
    [DataRow(false, "Auto/Auto", "Dynamic ended. ")]
    [DataRow(true, "Manual/Auto", "The service applied the change, but Dynamic ended. ")]
    public async Task AChangeThatEndsDynamicWithoutALockSaysSo(
        bool applied,
        string fans,
        string beginning)
    {
        var service = new FakeService
        {
            Fans = fans,
            Verified = applied,
            StatusBefore = ThermalIpcCommandTests.Status("Running"),
            Status = ThermalIpcCommandTests.Status("Stopped")
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        AssertEndedWithoutALock(outcome, beginning, laptopHasTheFans: fans is "Auto/Auto");
        Assert.IsFalse(outcome.Error.Contains("Restart Windows", StringComparison.Ordinal));
        StringAssert.Contains(outcome.Output, "Read back: Silent");
    }

    /// <summary>The same for a Fixed that is watched, whose state is Stopped all along.</summary>
    [DataTestMethod]
    [DataRow(true, "Auto/Auto", "The service applied the change, but Fixed ended. ")]
    [DataRow(false, "Auto/Auto", "Fixed ended. ")]
    [DataRow(true, "Manual/Auto", "The service applied the change, but Fixed ended. ")]
    public async Task AChangeThatEndsFixedWithoutALockSaysSo(
        bool applied,
        string fans,
        string beginning)
    {
        var service = new FakeService
        {
            Fans = fans,
            Verified = applied,
            StatusBefore = WithFixed(new FixedProtection(true, 2000, 2600)),
            Status = ThermalIpcCommandTests.Status("Stopped") with
            {
                FixedProtection = new FixedProtection(
                    false,
                    EndedAt: DateTimeOffset.UtcNow,
                    EndedBecause: FixedProtection.Pause)
            }
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        AssertEndedWithoutALock(outcome, beginning, laptopHasTheFans: fans is "Auto/Auto");
        Assert.IsFalse(outcome.Error.Contains("Dynamic", StringComparison.Ordinal));
        StringAssert.Contains(outcome.Output, "Read back: Silent");
    }

    /// <summary>The laptop is named only after a look. Nothing is locked in either case.</summary>
    private static void AssertEndedWithoutALock(
        Outcome outcome,
        string beginning,
        bool laptopHasTheFans)
    {
        string advice = string.Join(
            Environment.NewLine,
            "Choose Firmware in the BladeControl app. It asks the laptop to take both fans.",
            "If that does not help, restart Windows. Choose Restart, not Shut down.",
            string.Empty);
        string expected = laptopHasTheFans
            ? "The laptop has the fans. Nothing is locked." + Environment.NewLine
            : "The service cannot confirm who controls the fans. Nothing is locked." +
                Environment.NewLine + advice;
        StringAssert.EndsWith(outcome.Error, beginning + expected);
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "watched")]
    [DataRow(false, DisplayName = "not watched")]
    public async Task AChangeThatLeavesFixedAsItWasSaysNothingAboutIt(bool watched)
    {
        var service = new FakeService
        {
            Status = WithFixed(new FixedProtection(watched))
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(0, outcome.ExitCode);
        Assert.AreEqual(string.Empty, outcome.Error);
    }

    private static RuntimeStatusDto WithFixed(FixedProtection protection) =>
        ThermalIpcCommandTests.Status("Stopped") with
        {
            CurrentProfile = "Fan/Fixed",
            StopWouldHandOver = true,
            FixedProtection = protection
        };

    [DataTestMethod]
    [DataRow("Running")]
    [DataRow("Stopped")]
    public async Task AChangeThatLeavesDynamicAsItWasSaysNothingAboutIt(string state)
    {
        var service = new FakeService { Status = ThermalIpcCommandTests.Status(state) };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(0, outcome.ExitCode);
        Assert.AreEqual(string.Empty, outcome.Error);
    }

    private const string Stop = "Stop tries again to give the laptop the fans: runtime stop-thermal";
    private const string Windows = "Restart Windows. Choose Restart, not Shut down.";
    private const string Lock = "Emergency handoff to firmware Auto failed: too hot";

    /// <summary>Stop where another one can clear it, and Windows for a lock.</summary>
    [DataTestMethod]
    [DataRow(null, true, Stop, null, DisplayName = "no lock, and Stop tries again")]
    [DataRow(
        null,
        false,
        Windows,
        "Restarting only the Windows service \"BladeControl Runtime\" can be enough.",
        DisplayName = "Stop would do nothing")]
    [DataRow(
        Lock,
        true,
        Stop,
        "Fan control stays locked until you restart Windows. Choose Restart, not Shut down.",
        DisplayName = "a real lock")]
    [DataRow(Lock, false, Windows, null, DisplayName = "a real lock, and Stop would do nothing")]
    public async Task AFaultNamesWhatHelps(
        string? emergency,
        bool stopWouldHandOver,
        string first,
        string? second)
    {
        const string Reason = "why it ended";
        var service = new FakeService
        {
            StatusBefore = ThermalIpcCommandTests.Status("Running"),
            Status = ThermalIpcCommandTests.Status("Faulted") with
            {
                LastFailureReason = Reason,
                EmergencyStatus = emergency,
                StopWouldHandOver = stopWouldHandOver
            }
        };

        Outcome outcome = await Run(service, "silent");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Error, "cannot confirm who controls the fans");
        string reason = $"Reason: {emergency ?? Reason}";
        StringAssert.Contains(outcome.Error, reason);
        string advice = second is null ? first : first + Environment.NewLine + second;
        StringAssert.EndsWith(
            outcome.Error,
            reason + Environment.NewLine + advice + Environment.NewLine);
    }

    [TestMethod]
    public async Task AReadBackThatDiffersIsAFailure()
    {
        var service = new FakeService { ReportedCpu = "Low" };

        Outcome outcome = await Run(service, "custom", "--cpu", "medium", "--gpu", "low");

        Assert.AreEqual(1, outcome.ExitCode);
        StringAssert.Contains(outcome.Output, "Read back: Custom, CPU Low, GPU Low");
        StringAssert.Contains(outcome.Error, "not what was asked for");
    }

    private static async Task<Outcome> Run(IRuntimeIpcClient ipc, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = await Program.RunRuntimePerformanceAsync(args, ipc, output, error);
        return new Outcome(exitCode, output.ToString(), error.ToString());
    }

    private sealed record Outcome(int ExitCode, string Output, string Error);

    /// <summary>Answers in JSON, as the pipe does, and remembers what it was asked.</summary>
    private sealed class FakeService : IRuntimeIpcClient
    {
        internal List<ApplyPerformanceProfileRequest> Applied { get; } = [];

        internal bool Verified { get; init; } = true;

        internal string FailedOutcome { get; init; } = "Failed";

        internal string FailedMessage { get; init; } = "verification mismatch";

        internal string? ReportedCpu { get; init; }

        /// <summary>See <see cref="ThermalIpcCommandTests.FanAnswer"/>.</summary>
        internal string Fans { get; init; } = "Auto/Auto";

        internal RuntimeStatusDto Status { get; init; } = ThermalIpcCommandTests.Status("Stopped");

        /// <summary>The status until a change is asked for, if it is another one.</summary>
        internal RuntimeStatusDto? StatusBefore { get; init; }

        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            if (operation == RuntimeIpcOperation.ApplyPerformanceProfile)
            {
                Applied.Add((ApplyPerformanceProfileRequest)payload!);
                return Answer(new
                {
                    Succeeded = Verified,
                    Outcome = Verified ? "Applied" : FailedOutcome,
                    Message = Verified ? "Target state verified." : FailedMessage
                });
            }

            if (operation == RuntimeIpcOperation.GetRuntimeStatus)
            {
                return Answer(Applied.Count == 0 ? StatusBefore ?? Status : Status);
            }

            if (operation == RuntimeIpcOperation.GetFanState)
            {
                return Task.FromResult(ThermalIpcCommandTests.FanAnswer(Fans));
            }

            Assert.AreEqual(RuntimeIpcOperation.GetPerformanceState, operation);
            ApplyPerformanceProfileRequest last = Applied[^1];
            return Answer(new PerformanceStateDto(
                new RuntimeModeDto(last.Mode, "Auto", last.Mode, "Auto"),
                ReportedCpu ?? last.CpuLevel ?? "Low",
                last.GpuLevel ?? "Low",
                0,
                0));
        }

        private static Task<RuntimeIpcResponse> Answer(object data) =>
            Task.FromResult(new RuntimeIpcResponse(
                1,
                Guid.NewGuid(),
                true,
                JsonSerializer.SerializeToElement(data),
                null));
    }
}
