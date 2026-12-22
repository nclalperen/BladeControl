using System.IO.Pipes;
using BladeControl.Ipc;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BladeControl.Service.Tests;

/// <summary>
/// How the service ends after a failure of its own: the fans go back first, and Windows is told
/// that it was a failure. What Windows then does is counted by build/check-service-restart.ps1.
/// </summary>
[TestClass]
public sealed class FailureEndTests
{
    /// <summary>
    /// The real serving code and the real pipe server, ended by a channel that cannot be
    /// created. Only the hardware is a fake.
    /// </summary>
    [TestMethod]
    public async Task AfterAFailureTheFansAreBackInAutoBeforeTheServiceEnds()
    {
        string endpoint = $"BladeControl.Tests.{Guid.NewGuid():N}";
        await using NamedPipeServerStream occupied = RuntimePipeSecurity.CreateServerStream(
            endpoint,
            maximumServerInstances: 1);
        var clock = new VirtualRuntimeClock();
        var telemetry = new FakeRuntimeTelemetry(clock);
        var hardware = new FakeRuntimeHardware();
        var runtime = new BladeRuntime(
            telemetry,
            telemetry,
            hardware,
            new InProcessRuntimeOwnershipGate(),
            clock);
        Assert.IsTrue(runtime.InitializeHost());
        Assert.IsTrue(runtime.ApplyFanProfile(
            FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000))).Succeeded);
        Assert.IsTrue(hardware.ModeState.IsOwnedManual, "Fixed holds the fans.");

        using IHost host = RuntimeHostBuilder.BuildServiceHost(
            run: token => RuntimeWindowsHost.ServeAsync(
                runtime,
                new RuntimeIpcDispatcher(runtime),
                token,
                pipeName: endpoint),
            singletonFactory: OwnedSingleton);
        RuntimeBackgroundService service =
            host.Services.GetRequiredService<RuntimeBackgroundService>();
        bool? autoWhenEnding = null;
        using CancellationTokenRegistration registration = host.Services
            .GetRequiredService<IHostApplicationLifetime>()
            .ApplicationStopping.Register(() => autoWhenEnding = hardware.ModeState.IsKnownAuto);

        await host.StartAsync();
        await host.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.AreEqual(RuntimeHostExitCode.HostFailure, service.ExitCode);
        Assert.AreEqual(true, autoWhenEnding, hardware.ModeState.ToString());
    }

    [DataTestMethod]
    [DataRow(RuntimeHostExitCode.HostFailure)]
    [DataRow(RuntimeHostExitCode.HardwareAlreadyOwned)]
    public async Task AFailureIsReportedToWindowsBeforeTheServiceStops(int code)
    {
        using var lifetime = new RecordingLifetime();
        var reports = new List<(int Code, bool AlreadyStopping)>();
        using var service = new RuntimeBackgroundService(
            lifetime,
            NullLogger<RuntimeBackgroundService>.Instance,
            _ => Task.FromResult(code),
            OwnedSingleton,
            reported => reports.Add(
                (reported, lifetime.ApplicationStopping.IsCancellationRequested)));

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;

        CollectionAssert.AreEqual(new[] { (code, false) }, reports);
        Assert.IsTrue(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [TestMethod]
    public async Task AnExceptionIsReportedToWindowsAsAFailure()
    {
        using var lifetime = new RecordingLifetime();
        var reports = new List<int>();
        using var service = new RuntimeBackgroundService(
            lifetime,
            NullLogger<RuntimeBackgroundService>.Instance,
            async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("injected");
            },
            OwnedSingleton,
            reports.Add);

        await service.StartAsync(CancellationToken.None);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => service.ExecuteTask!);

        CollectionAssert.AreEqual(new[] { RuntimeHostExitCode.HostFailure }, reports);
    }

    /// <summary>
    /// Windows would start the service again after a stop somebody asked for.
    /// </summary>
    [TestMethod]
    public async Task AFailureDuringARequestedStopIsNotReportedToWindows()
    {
        using var lifetime = new RecordingLifetime();
        var reports = new List<int>();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new RuntimeBackgroundService(
            lifetime,
            NullLogger<RuntimeBackgroundService>.Instance,
            async _ =>
            {
                await asked.Task;
                return RuntimeHostExitCode.HostFailure;
            },
            OwnedSingleton,
            reports.Add);

        await service.StartAsync(CancellationToken.None);
        lifetime.StopApplication();
        asked.SetResult();
        await service.ExecuteTask!;

        Assert.AreEqual(RuntimeHostExitCode.HostFailure, service.ExitCode);
        Assert.AreEqual(0, reports.Count);
    }

    private static RuntimeHostSingleton OwnedSingleton() =>
        RuntimeHostSingleton.Acquire($@"Local\BladeControl.Test.{Guid.NewGuid():N}");

    private sealed class RecordingLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }
}
