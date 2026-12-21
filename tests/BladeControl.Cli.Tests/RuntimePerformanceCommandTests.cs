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
        StringAssert.Contains(outcome.Output, $"Read back: {mode}");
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

        internal string? ReportedCpu { get; init; }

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
                    Outcome = Verified ? "Applied" : "Failed",
                    Message = Verified ? "Target state verified." : "verification mismatch"
                });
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
