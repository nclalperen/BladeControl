using System.Text.Json;
using BladeControl.Runtime;

namespace BladeControl.Cli.Tests;

/// <summary>
/// <c>runtime stop-thermal</c> says the laptop controls the fans only when the service confirms
/// it. It used to say so whenever the service answered.
/// </summary>
[TestClass]
public sealed class RuntimeStopCommandTests
{
    private const string LaptopHasFans = "The laptop controls the fans.";

    [DataTestMethod]
    [DataRow(true, "Stopped", "Auto", 0, true, DisplayName = "stopped, read as Auto")]
    [DataRow(true, "Stopped", "Manual", 1, false, DisplayName = "stopped, read as Manual")]
    [DataRow(true, "Stopped", null, 1, false, DisplayName = "stopped, not readable")]
    [DataRow(true, "EmergencyHandoff", null, 0, true, DisplayName = "after an emergency")]
    [DataRow(false, "Faulted", "Manual", 1, false, DisplayName = "failed, still Manual")]
    [DataRow(false, "Faulted", "Auto", 1, true, DisplayName = "failed, but in Auto")]
    public async Task TheLaptopIsNamedOnlyWhenConfirmed(
        bool succeeded,
        string state,
        string? fanMode,
        int exitCode,
        bool named)
    {
        var service = new FakeService(
            new StopThermalControlResultDto(
                true,
                succeeded,
                "the service's own message",
                ThermalIpcCommandTests.Status(state)),
            fanMode);
        using var output = new StringWriter();
        using var error = new StringWriter();

        int actual = await Program.RunThermalStopAsync(service, output, error);

        Assert.AreEqual(exitCode, actual);
        StringAssert.Contains(
            (succeeded ? output : error).ToString(),
            "the service's own message");
        Assert.AreEqual(named, output.ToString().Contains(LaptopHasFans, StringComparison.Ordinal));
        Assert.AreEqual(
            !named,
            error.ToString().Contains("did not confirm", StringComparison.Ordinal));
    }

    /// <summary>
    /// A handover that was not confirmed can often be repeated. Restarting Windows is the advice only
    /// when that does not help, or when the service says that a Stop has nothing to hand over.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "another Stop would hand the fans over")]
    [DataRow(false, DisplayName = "another Stop has nothing to hand over")]
    public async Task AnotherStopIsNamedFirstWhenItMayHelp(bool stopWouldHandOver)
    {
        var service = new FakeService(
            new StopThermalControlResultDto(
                true,
                false,
                "the service's own message",
                ThermalIpcCommandTests.Status("Faulted") with
                {
                    StopWouldHandOver = stopWouldHandOver
                }),
            fanMode: null);
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalStopAsync(service, output, error);

        Assert.AreEqual(1, exitCode);
        string advice = error.ToString();
        int again = advice.IndexOf("Try again: runtime stop-thermal", StringComparison.Ordinal);
        int restart = advice.IndexOf("restart Windows", StringComparison.OrdinalIgnoreCase);
        Assert.IsTrue(restart >= 0, advice);
        StringAssert.Contains(advice, "Choose Restart, not Shut down.");
        Assert.AreEqual(stopWouldHandOver, again >= 0, advice);
        Assert.IsTrue(again < restart, advice);
    }

    [TestMethod]
    public async Task ARefusedStopConfirmsNothing()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalStopAsync(
            new FakeService(stop: null, fanMode: null),
            output,
            error);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(string.Empty, output.ToString());
        StringAssert.Contains(error.ToString(), "refused");
        StringAssert.Contains(error.ToString(), "did not confirm");
    }

    private sealed class FakeService(StopThermalControlResultDto? stop, string? fanMode)
        : IRuntimeIpcClient
    {
        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            object? data = operation switch
            {
                RuntimeIpcOperation.StopThermalControl => stop,
                RuntimeIpcOperation.GetFanState when fanMode is not null => new FanStateDto(
                    new RuntimeModeDto("Custom", fanMode, "Custom", fanMode),
                    0,
                    0),
                RuntimeIpcOperation.GetFanState => null,
                _ => throw new AssertFailedException($"Unexpected operation {operation}.")
            };
            return Task.FromResult(new RuntimeIpcResponse(
                1,
                Guid.NewGuid(),
                data is not null,
                data is null ? null : JsonSerializer.SerializeToElement(data, data.GetType()),
                data is null ? "refused" : null));
        }
    }
}
