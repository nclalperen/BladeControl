using BladeControl.Hardware.Windows;
using BladeControl.Hardware.Windows.Telemetry;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using Microsoft.Extensions.Logging;

namespace BladeControl.Service;

public static class RuntimeWindowsHost
{
    public const string ServiceName = RuntimeServiceIdentity.ServiceName;

    /// <summary>
    /// Runs the runtime host: opens hardware, serves the local IPC channel, and unwinds
    /// through the validated safe shutdown when cancelled.
    /// </summary>
    /// <param name="logger">
    /// Where failures are reported when there is no console. Under the SCM,
    /// <c>Console.Error</c> goes nowhere, which is why the cause of a host failure was absent
    /// from the event log and had to be inferred. Diagnostics now go to both.
    /// </param>
    /// <param name="notices">
    /// Where Windows' messages to the service arrive. Null when there is no service.
    /// </param>
    /// <param name="record">
    /// What is written down on the disk. It is closed here, after everything else.
    /// </param>
    public static async Task<int> RunAsync(
        CancellationToken cancellationToken,
        bool verbose = false,
        ILogger? logger = null,
        PowerNotices? notices = null,
        RuntimeRecord? record = null)
    {
        WindowsRazerClientSession? razer = null;
        WindowsTelemetrySession? telemetry = null;
        try
        {
            razer = WindowsRazerClientSession.Open();
            telemetry = WindowsTelemetrySession.Open(razer.Client);
            record?.Gpu(telemetry.Capabilities.SelectedGpu?.Name);
            var runtime = new BladeRuntime(
                telemetry,
                telemetry,
                new RazerRuntimeHardwareController(razer.Client),
                new NamedSemaphoreRuntimeOwnershipGate(),
                emergencyLock: RegistryEmergencyLock.ForThisComputer());
            var dispatcher = new RuntimeIpcDispatcher(
                runtime,
                () => CreateDoctorReport(telemetry, runtime),
                record);
            return await ServeAsync(
                runtime,
                dispatcher,
                cancellationToken,
                verbose,
                logger,
                notices: notices,
                power: new WindowsPowerRegistration(),
                record: record)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, logger, record);
        }
        finally
        {
            telemetry?.Dispose();
            razer?.Dispose();
            record?.Dispose();
        }
    }

    /// <summary>
    /// Serves the channel until cancelled or until it cannot go on, and gives the fans back
    /// before returning either way. Separate from opening the hardware so that a test can end it
    /// with a failure.
    /// </summary>
    /// <param name="power">Null when Windows is not to be asked to call about sleep.</param>
    internal static async Task<int> ServeAsync(
        BladeRuntime runtime,
        RuntimeIpcDispatcher dispatcher,
        CancellationToken cancellationToken,
        bool verbose = false,
        ILogger? logger = null,
        string? pipeName = null,
        PowerNotices? notices = null,
        IPowerRegistration? power = null,
        RuntimeRecord? record = null)
    {
        notices ??= new PowerNotices();
        PowerCallbacks? callbacks = null;
        if (record is not null)
        {
            runtime.EventPublished += record.Take;
            runtime.FanSpeedExchangeCompleted += record.TakeFanSpeed;
        }

        try
        {
            if (!runtime.InitializeHost())
            {
                string reason = runtime.GetStatus().LastFailureReason ??
                    "Runtime host initialisation was refused without a reason.";
                Console.Error.WriteLine(reason);
                logger?.LogError("Runtime host initialisation failed: {Reason}", reason);
                record?.Failed(reason);
                return RuntimeHostExitCode.HostFailure;
            }

            record?.Ready(runtime.GetStatus);
            notices.Attach(runtime.NotePowerNotice);
            callbacks = power is null ? null : new PowerCallbacks(power, notices);
            Console.WriteLine("BladeControl Runtime Core V1 host is ready.");
            Console.WriteLine($"Local pipe: {RuntimeNamedPipeServer.PipeName}");
            Console.WriteLine("Ctrl+C/service stop uses the shared safe shutdown state machine.");
            if (verbose)
            {
                Console.WriteLine(
                    "Verbose console diagnostics enabled; hardware behavior is unchanged.");
            }
            // A client vanishing mid-exchange is absorbed by the accept loop and reported
            // here, so one closed interface can no longer cost the runtime its hardware.
            var pipe = new RuntimeNamedPipeServer(
                dispatcher,
                fault => logger?.LogWarning(
                    fault,
                    "Transient IPC connection fault; continuing to serve the channel."),
                pipeName)
            {
                Listener = record
            };
            await pipe.RunAsync(cancellationToken).ConfigureAwait(false);
            return RuntimeHostExitCode.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RuntimeHostExitCode.Success;
        }
        catch (Exception exception)
        {
            return ReportFailure(exception, logger, record);
        }
        finally
        {
            // First, so that the end of Fixed or Dynamic that follows is not taken for trouble.
            record?.ServiceEnds();
            notices.Detach();
            callbacks?.StopListening();
            try
            {
                await dispatcher.DisposeAsync().ConfigureAwait(false);
                await runtime.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                // Not before: the end of Fixed or Dynamic has to be in the record.
                if (record is not null)
                {
                    runtime.EventPublished -= record.Take;
                    runtime.FanSpeedExchangeCompleted -= record.TakeFanSpeed;
                }

                // Last, because Windows may take its time: the laptop already has its fans.
                callbacks?.Dispose();
            }
        }
    }

    private static int ReportFailure(Exception exception, ILogger? logger, RuntimeRecord? record)
    {
        record?.Failed(exception.Message);
        Console.Error.WriteLine($"Runtime host failed: {exception.Message}");
        logger?.LogError(exception, "Runtime host failed and will stop.");
        return RuntimeHostExitCode.HostFailure;
    }

    private static object CreateDoctorReport(
        WindowsTelemetrySession telemetry,
        BladeRuntime runtime) =>
        DescribeQualification(runtime.QualifyThermalOwnership(), telemetry.PawnIoProvenance);

    /// <summary>The report itself, separate from the hardware so that a test can read it.</summary>
    internal static object DescribeQualification(
        ThermalOwnershipQualification qualification,
        PawnIoProvenance? pawnIoProvenance)
    {
        return new
        {
            qualification.Capabilities,
            PawnIoProvenance = pawnIoProvenance,
            qualification.CpuProviderProvenanceSafe,
            qualification.CpuPackageTemperatureHealthy,
            qualification.GpuTemperatureHealthy,
            qualification.GpuSelectionDeterministic,
            qualification.RazerHidAvailable,
            qualification.GpuThermalLimitsKnown,
            qualification.GpuThermalLimitDiagnostic,
            // Dynamic's numbers on purpose; full fans begin a little earlier in a watched Fixed.
            GpuLimits = HandoverLimits.From(qualification.GpuThermalLimits),
            qualification.ThermalOwnershipReady,
            qualification.Reasons,
            QualificationTimestamp = qualification.Timestamp
        };
    }
}
