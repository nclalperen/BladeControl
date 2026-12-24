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
    [DataRow(true, "Stopped", "Auto/Auto", 0, true, DisplayName = "stopped, read as Auto")]
    [DataRow(true, "Stopped", "Manual/Manual", 1, false, DisplayName = "stopped, read as Manual")]
    [DataRow(true, "Stopped", "refused", 1, false, DisplayName = "stopped, not readable")]
    [DataRow(true, "Stopped", "no connection", 1, false, DisplayName = "stopped, no connection")]
    [DataRow(true, "EmergencyHandoff", "Auto/Auto", 0, true,
        DisplayName = "after an emergency, read as Auto")]
    [DataRow(true, "EmergencyHandoff", "Manual/Auto", 1, false,
        DisplayName = "after an emergency, one fan in Manual")]
    [DataRow(true, "EmergencyHandoff", "Manual/Manual", 1, false,
        DisplayName = "after an emergency, both in Manual")]
    [DataRow(true, "EmergencyHandoff", "refused", 1, false,
        DisplayName = "after an emergency, not readable")]
    [DataRow(false, "Faulted", "Manual/Manual", 1, false, DisplayName = "failed, still Manual")]
    [DataRow(false, "Faulted", "Auto/Auto", 1, true, DisplayName = "failed, but in Auto")]
    public async Task TheLaptopIsNamedOnlyWhenConfirmed(
        bool succeeded,
        string state,
        string fans,
        int exitCode,
        bool named)
    {
        var service = new FakeService(
            new StopThermalControlResultDto(
                true,
                succeeded,
                "the service's own message",
                ThermalIpcCommandTests.Status(state)),
            fans);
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

        // The laptop has the fans, but the lock of the emergency is still there.
        Assert.AreEqual(
            named && state is "EmergencyHandoff",
            output.ToString().Contains(
                LaptopHasFans + Environment.NewLine +
                "Fan control stays locked until you restart Windows. Choose Restart, not Shut down.",
                StringComparison.Ordinal));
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
            fans: "refused");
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

    private const string Again = "Try again: runtime stop-thermal";
    private const string Windows = "Restart Windows. Choose Restart, not Shut down.";
    private const string OrWindows =
        "If that does not help, restart Windows. Choose Restart, not Shut down.";

    /// <summary>One row for each line of the table: what the status says, and what helps then.</summary>
    [DataTestMethod]
    [DataRow("Faulted", null, true, Again, OrWindows, DisplayName = "another Stop hands over")]
    [DataRow(
        "Faulted",
        "too hot",
        true,
        Again,
        "If that does not help, restart Windows. Fan control stays locked until then. " +
        "Choose Restart, not Shut down.",
        DisplayName = "another Stop hands over, after an emergency")]
    [DataRow("EmergencyHandoff", "too hot", false, Windows, null,
        DisplayName = "after an emergency that was handed over")]
    [DataRow("Faulted", "too hot", false, Windows, null,
        DisplayName = "after an emergency that ended in a fault")]
    [DataRow(
        "Faulted",
        null,
        false,
        Windows,
        "Restarting only the Windows service \"BladeControl Runtime\" can be enough.",
        DisplayName = "a fault without an emergency")]
    [DataRow(
        "Stopped",
        null,
        false,
        "Choose Firmware in the BladeControl app. It asks the laptop to take both fans.",
        OrWindows,
        DisplayName = "stopped, and other software has a fan")]
    [DataRow(null, null, false, Windows, null, DisplayName = "no status")]
    [DataRow("Running", null, false, Windows, null, DisplayName = "anything else")]
    public async Task AStopNamesWhatHelpsInThisState(
        string? state,
        string? emergency,
        bool stopWouldHandOver,
        string first,
        string? second)
    {
        StopThermalControlResultDto? stop = state is null
            ? null
            : new StopThermalControlResultDto(
                true,
                true,
                "the service's own message",
                ThermalIpcCommandTests.Status(state) with
                {
                    EmergencyStatus = emergency,
                    StopWouldHandOver = stopWouldHandOver
                });
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalStopAsync(
            new FakeService(stop, "Manual/Auto"),
            output,
            error);

        Assert.AreEqual(1, exitCode);
        string[] lines = ThermalIpcCommandTests.Lines(error);
        int notConfirmed = Array.IndexOf(
            lines,
            "The service did not confirm that the laptop controls the fans.");
        Assert.IsTrue(notConfirmed >= 0, error.ToString());
        string[] expected = second is null ? new[] { first } : new[] { first, second };
        CollectionAssert.AreEqual(expected, lines[(notConfirmed + 1)..]);
    }

    [TestMethod]
    public async Task ARefusedStopConfirmsNothing()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalStopAsync(
            new FakeService(stop: null, fans: "refused"),
            output,
            error);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(string.Empty, output.ToString());
        StringAssert.Contains(error.ToString(), "refused");
        StringAssert.Contains(error.ToString(), "did not confirm");
    }

    private sealed class FakeService(StopThermalControlResultDto? stop, string fans)
        : IRuntimeIpcClient
    {
        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            if (operation == RuntimeIpcOperation.GetFanState)
            {
                return Task.FromResult(ThermalIpcCommandTests.FanAnswer(fans));
            }

            Assert.AreEqual(RuntimeIpcOperation.StopThermalControl, operation);
            return Task.FromResult(new RuntimeIpcResponse(
                1,
                Guid.NewGuid(),
                stop is not null,
                stop is null ? null : JsonSerializer.SerializeToElement(stop),
                stop is null ? "refused" : null));
        }
    }
}
