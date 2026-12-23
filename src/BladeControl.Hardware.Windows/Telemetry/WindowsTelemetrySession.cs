using System.Diagnostics;
using BladeControl.Hardware.Windows.Telemetry.Nvml;
using BladeControl.Razer;
using BladeControl.Telemetry;

namespace BladeControl.Hardware.Windows.Telemetry;

public sealed class WindowsTelemetrySession : ITelemetryProvider, IControlTelemetryProvider
{
    private const string PinnedLibreHardwareMonitorVersion = "0.9.6";

    private readonly RazerClient? _razerClient;
    private readonly LibreHardwareMonitorCpuProvider? _cpu;
    private readonly NvmlTelemetryProvider? _gpu;
    private readonly string[] _openingDiagnostics;

    /// <summary>
    /// The opening diagnostics plus one line for the latest discovery. Rebuilt with each
    /// discovery rather than appended to, because a session qualifies many times.
    /// </summary>
    private IReadOnlyList<string> _diagnostics = [];
    private readonly bool _gpuAmbiguous;
    private readonly IReadOnlyList<TelemetryGpuIdentity> _enumeratedGpus;

    /// <summary>
    /// What the most recent discovery established, or null when it established nothing.
    /// </summary>
    /// <remarks>
    /// Replaced by every qualification. Only the T.Limit offsets are constants of the device;
    /// the anchor they are measured from is the thermal target the driver is enforcing now, and
    /// it follows the performance mode. This was once read when the session opened and kept, so
    /// a service started in Balanced went on using 87/89/92 after the machine moved to Silent,
    /// where the part shuts itself down at 80. Ordinary samples still never read it.
    /// </remarks>
    private GpuThermalLimits? _gpuThermalLimits;

    /// <summary>
    /// What that discovery concluded, kept whether it succeeded or failed, so the reason
    /// travels with the capabilities instead of only reaching a verbose diagnostic list.
    /// </summary>
    private string _gpuThermalLimitDiagnostic = "GPU thermal limit discovery was not attempted.";
    private CpuTelemetryReading? _latestCpu;
    private NvmlGpuReading? _latestGpu;
    private bool _disposed;

    /// <summary>
    /// Assembles a session from providers that are already open. Production goes through
    /// <see cref="Open"/>; tests come here so this class can be exercised over fake drivers.
    /// </summary>
    internal WindowsTelemetrySession(
        RazerClient? razerClient,
        LibreHardwareMonitorCpuProvider? cpu,
        NvmlTelemetryProvider? gpu,
        bool gpuAmbiguous,
        IReadOnlyList<TelemetryGpuIdentity> enumeratedGpus,
        PawnIoProvenance pawnIoProvenance,
        IReadOnlyList<string> diagnostics)
    {
        _razerClient = razerClient;
        _cpu = cpu;
        _gpu = gpu;
        _gpuAmbiguous = gpuAmbiguous;
        _enumeratedGpus = enumeratedGpus.ToArray();
        PawnIoProvenance = pawnIoProvenance;
        _openingDiagnostics = diagnostics.ToArray();

        // Recorded, not fatal here: closed-loop thermal control refuses to qualify without
        // limits, while every other feature is unaffected. This first discovery only lets the
        // capabilities describe the machine before anything has asked to qualify.
        DiscoverGpuThermalLimits();
        Capabilities = CreateCapabilities();
    }

    public string Name => "Windows telemetry providers";

    public TelemetryCapabilities Capabilities { get; private set; }

    public PawnIoProvenance PawnIoProvenance { get; }

    /// <summary>How long the most recent CPU provider read took.</summary>
    /// <remarks>
    /// Two plain fields rather than a statistics object: this is the 500 ms path, and the
    /// windowing that turns these into percentiles belongs to the caller that already keeps
    /// one.
    /// </remarks>
    public TimeSpan LastCpuAcquisitionDuration { get; private set; }

    /// <summary>How long the most recent GPU provider read took.</summary>
    public TimeSpan LastGpuAcquisitionDuration { get; private set; }

    public static WindowsTelemetrySession Open(
        RazerClient? razerClient = null,
        string? preferredGpuPciBusId = null)
    {
        var diagnostics = new List<string>();
        PawnIoProvenance pawnIoProvenance = PawnIoProvenanceReader.Read();
        diagnostics.AddRange(pawnIoProvenance.Diagnostics);
        LibreHardwareMonitorCpuProvider? cpu = null;
        try
        {
            if (pawnIoProvenance.IsSafeForThermalOwnership)
            {
                cpu = LibreHardwareMonitorCpuProvider.Open();
            }
            else
            {
                diagnostics.Add(
                    "PawnIO provenance is not safe; authoritative CPU telemetry was not opened.");
            }

            if (cpu is not null && !cpu.PawnIoInstalled)
            {
                diagnostics.Add(
                    "PawnIO is not installed. Static Razer controls remain available, " +
                    "but thermal closed-loop control is disabled.");
            }
        }
        catch (Exception exception)
        {
            diagnostics.Add($"LibreHardwareMonitor CPU provider failed to open: {exception.Message}");
        }

        _ = NvmlTelemetryProvider.TryOpen(
            preferredGpuPciBusId,
            out NvmlTelemetryProvider? gpu,
            out bool ambiguous,
            out IReadOnlyList<TelemetryGpuIdentity> gpus,
            out string nvmlDiagnostic);
        diagnostics.Add(nvmlDiagnostic);
        return new WindowsTelemetrySession(
            razerClient,
            cpu,
            gpu,
            ambiguous,
            gpus,
            pawnIoProvenance,
            diagnostics);
    }

    public TelemetrySnapshot GetSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThermalTelemetrySample control = GetControlSample();
        RazerStatusSnapshot? firmware = null;
        var warnings = new List<string>(control.Warnings);
        if (_razerClient is not null)
        {
            try
            {
                firmware = _razerClient.GetStatus();
            }
            catch (Exception exception)
            {
                warnings.Add($"Razer firmware state read failed: {exception.Message}");
            }
        }

        TelemetrySnapshot snapshot = control.ToDiagnosticSnapshot();
        return new TelemetrySnapshot(
            snapshot.Timestamp,
            snapshot.CpuPackageTemperatureCelsius,
            snapshot.GpuTemperatureCelsius)
        {
            CpuCoreMaxTemperatureCelsius = snapshot.CpuCoreMaxTemperatureCelsius,
            CpuPackagePowerWatts = snapshot.CpuPackagePowerWatts,
            CpuTotalLoadPercent = snapshot.CpuTotalLoadPercent,
            CpuClockMegahertz = snapshot.CpuClockMegahertz,
            GpuPowerWatts = snapshot.GpuPowerWatts,
            GpuUtilizationPercent = snapshot.GpuUtilizationPercent,
            GpuMemoryUtilizationPercent = snapshot.GpuMemoryUtilizationPercent,
            GpuGraphicsClockMegahertz = snapshot.GpuGraphicsClockMegahertz,
            GpuMemoryClockMegahertz = snapshot.GpuMemoryClockMegahertz,
            GpuVramUsedBytes = snapshot.GpuVramUsedBytes,
            GpuVramTotalBytes = snapshot.GpuVramTotalBytes,
            AcpiThermalZonesCelsius = snapshot.AcpiThermalZonesCelsius,
            RazerFirmwareState = firmware,
            Warnings = warnings
        };
    }

    public ThermalTelemetrySample GetControlSample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;
        // Measured separately because they are separate problems. An aggregate figure of
        // ~390 ms says the cycle is tight; it does not say which provider to look at, and the
        // two are not remotely comparable in cost.
        long cpuStarted = Stopwatch.GetTimestamp();
        CpuTelemetryReading cpu = _cpu?.Read(timestamp) ??
            CpuTelemetryReading.ProviderFailure(
                timestamp,
                "The CPU telemetry provider did not initialize.");
        LastCpuAcquisitionDuration = Stopwatch.GetElapsedTime(cpuStarted);

        long gpuStarted = Stopwatch.GetTimestamp();
        NvmlGpuReading gpu = _gpu?.Read(timestamp) ?? UnavailableGpuReading(timestamp);
        LastGpuAcquisitionDuration = Stopwatch.GetElapsedTime(gpuStarted);
        _latestCpu = cpu;
        _latestGpu = gpu;
        Capabilities = CreateCapabilities();
        return new ThermalTelemetrySample(
            timestamp,
            cpu.PackageTemperatureCelsius,
            gpu.TemperatureCelsius)
        {
            CpuCoreMaxTemperatureCelsius = cpu.CoreMaxTemperatureCelsius,
            CpuPackagePowerWatts = cpu.PackagePowerWatts,
            CpuTotalLoadPercent = cpu.TotalLoadPercent,
            CpuClockMegahertz = cpu.ClockMegahertz,
            GpuPowerWatts = gpu.PowerWatts,
            GpuUtilizationPercent = gpu.GpuUtilizationPercent,
            GpuMemoryUtilizationPercent = gpu.MemoryUtilizationPercent,
            GpuGraphicsClockMegahertz = gpu.GraphicsClockMegahertz,
            GpuMemoryClockMegahertz = gpu.MemoryClockMegahertz,
            GpuVramUsedBytes = gpu.VramUsedBytes,
            GpuVramTotalBytes = gpu.VramTotalBytes,
            Warnings = []
        };
    }

    /// <summary>
    /// Judges whether thermal ownership may be taken, from readings and GPU limits taken now.
    /// </summary>
    /// <remarks>
    /// The limits are discovered last, after the slow CPU read, so they are the freshest thing
    /// in the answer. That costs a few NVML calls, a fraction of a millisecond against several
    /// hundred for the sample. Only a try that fails costs more, a short pause before the next.
    /// </remarks>
    public ThermalOwnershipQualification QualifyThermalOwnership()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThermalTelemetrySample sample = GetControlSample();
        DiscoverGpuThermalLimits();
        Capabilities = CreateCapabilities();
        return ThermalOwnershipQualifier.Evaluate(
            DateTimeOffset.UtcNow,
            PawnIoProvenance.IsSafeForThermalOwnership,
            Capabilities,
            sample);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Asks the driver directly. A qualification would read the CPU as well, which takes most of a
    /// control period, and would forget the known limits if the driver did not answer.
    /// </remarks>
    public GpuThermalLimits? ReadGpuThermalLimits()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            return _gpu is not null &&
                _gpu.TryDiscoverThermalLimits(out GpuThermalLimits? limits, out _)
                ? limits
                : null;
        }
        catch (Exception exception) when (exception is
            DllNotFoundException or
            BadImageFormatException or
            EntryPointNotFoundException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _gpu?.Dispose();
        _cpu?.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Replaces the known GPU limits with what the driver reports now, or with nothing.
    /// </summary>
    /// <remarks>
    /// A failed discovery must not leave the previous numbers behind. They describe the mode the
    /// machine was in at the time, and the failure is exactly the case where nobody can say
    /// whether it still is. A driver without one of the entry points throws instead of
    /// returning a status, and that is a failed discovery too.
    /// </remarks>
    private void DiscoverGpuThermalLimits()
    {
        _gpuThermalLimits = null;
        string summary;
        if (_gpu is null)
        {
            _gpuThermalLimitDiagnostic =
                "NVML did not initialize, so GPU thermal limits could not be read.";
            summary = _gpuThermalLimitDiagnostic;
        }
        else
        {
            try
            {
                _ = _gpu.TryDiscoverThermalLimits(
                    out _gpuThermalLimits,
                    out _gpuThermalLimitDiagnostic);
            }
            catch (Exception exception) when (exception is
                DllNotFoundException or
                BadImageFormatException or
                EntryPointNotFoundException)
            {
                _gpuThermalLimits = null;
                _gpuThermalLimitDiagnostic =
                    $"GPU thermal limit discovery failed: {exception.Message}";
            }

            summary = _gpuThermalLimits is null
                ? $"GPU thermal limits unavailable: {_gpuThermalLimitDiagnostic}"
                : $"GPU thermal limits: {_gpuThermalLimitDiagnostic}";
        }

        _diagnostics = [.. _openingDiagnostics, summary];
    }

    private TelemetryCapabilities CreateCapabilities() => new()
    {
        RazerHidAvailable = _razerClient is not null,
        NvmlAvailable = _gpu is not null,
        SelectedGpu = _gpu?.SelectedGpu,
        GpuTemperatureSupported = _latestGpu?.TemperatureCelsius.IsSupported == true,
        GpuThermalLimits = _gpuThermalLimits,
        GpuThermalLimitDiagnostic = _gpuThermalLimitDiagnostic,
        // Matches the CPU power test below rather than asking only whether the driver
        // declined with NotSupported. NVML can answer a power query with a generic failure
        // — observed as Unknown (999) from the LocalSystem service on this hardware while
        // temperature and clocks answer normally — and IsSupported stays true through that,
        // so Diagnostics reported "Power: Yes" for a value that never arrives. A capability
        // flag has to mean "a reading is available", not "the driver did not rule it out".
        GpuPowerSupported = _latestGpu?.PowerWatts is { IsValid: true, HasValue: true },
        LibreHardwareMonitorVersion = _cpu?.LibraryVersion ??
        $"{PinnedLibreHardwareMonitorVersion} (provider unavailable)",
        PawnIoAvailable = _cpu?.PawnIoInstalled == true,
        CpuPackageTemperatureAvailable =
        _latestCpu?.PackageTemperatureCelsius is { IsValid: true, HasValue: true },
        CpuPackagePowerAvailable =
        _latestCpu?.PackagePowerWatts is { IsValid: true, HasValue: true },
        AcpiZonesAvailable = false,
        GpuSelectionAmbiguous = _gpuAmbiguous,
        EnumeratedGpus = _enumeratedGpus,
        Diagnostics = _diagnostics
    };

    private static NvmlGpuReading UnavailableGpuReading(DateTimeOffset timestamp)
    {
        TelemetryMetric<double> temperature = TelemetryMetric<double>.Invalid(
            null,
            timestamp,
            TelemetrySources.GpuTemperature,
            "NVML did not initialize or GPU selection was ambiguous.");
        TelemetryMetric<double> optional = TelemetryMetric<double>.Unsupported(
            TelemetrySources.GpuOptional,
            "NVML unavailable.");
        TelemetryMetric<ulong> memory = TelemetryMetric<ulong>.Unsupported(
            TelemetrySources.GpuOptional,
            "NVML unavailable.");
        return new NvmlGpuReading(
            temperature,
            optional,
            optional,
            optional,
            optional,
            optional,
            memory,
            memory);
    }
}
