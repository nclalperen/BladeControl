using System.Diagnostics;
using BladeControl.Hardware.Windows.Telemetry.Nvml;
using BladeControl.Razer;
using BladeControl.Telemetry;

namespace BladeControl.Hardware.Windows.Telemetry;

public sealed class WindowsTelemetrySession : ITelemetryProvider, IControlTelemetryProvider
{
    private const string PinnedLibreHardwareMonitorVersion = "0.9.6";

    /// <summary>How long one sample may take, both sensors together.</summary>
    /// <remarks>An older reading counts for nothing anyway, so waiting longer gains nothing.</remarks>
    internal static readonly TimeSpan SampleLimit =
        TelemetryHealthEvaluator.MaximumRequiredSampleAge;

    /// <summary>
    /// How long the question for the GPU limits may take. Longer than a sample, because an answer
    /// that comes a little late is still used, and without one a change of the mode can lock.
    /// </summary>
    internal static readonly TimeSpan LimitsQuestionLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long the CPU sensor may take to open, with the check of the PawnIO driver before it.
    /// Long, because one that is given up is missing until the service starts anew. While this
    /// waits, fans that a crash left in Manual stay there, and an end of the service has to wait as
    /// well.
    /// </summary>
    internal static readonly TimeSpan OpeningLimit = TimeSpan.FromSeconds(15);

    /// <summary>What the GPU sensor has at least, also after a CPU sensor that hangs.</summary>
    internal static readonly TimeSpan LeastGpuOpeningLimit = TimeSpan.FromSeconds(5);

    private readonly RazerClient? _razerClient;
    private readonly LibreHardwareMonitorCpuProvider? _cpu;
    private readonly NvmlTelemetryProvider? _gpu;

    /// <summary>Every call into the two drivers goes through these, one for each.</summary>
    private readonly LimitedCall _cpuCalls;
    private readonly LimitedCall _gpuCalls;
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
        IReadOnlyList<string> diagnostics,
        LimitedCall? cpuCalls = null,
        LimitedCall? gpuCalls = null)
    {
        _cpuCalls = cpuCalls ?? new LimitedCall();
        _gpuCalls = gpuCalls ?? new LimitedCall();
        _razerClient = razerClient;
        _cpu = cpu;
        _gpu = gpu;
        _gpuAmbiguous = gpuAmbiguous;
        _enumeratedGpus = enumeratedGpus.ToArray();
        PawnIoProvenance = pawnIoProvenance;
        _openingDiagnostics = diagnostics.ToArray();

        // Recorded, not fatal here: closed-loop thermal control refuses to qualify without
        // limits, while every other feature is unaffected. This first discovery only lets the
        // capabilities describe the machine before anything has asked to qualify. So it gets no
        // more time than a sample: an end of the service has to wait for the whole opening.
        DiscoverGpuThermalLimits(SampleLimit);
        Capabilities = CreateCapabilities();
    }

    public string Name => "Windows telemetry providers";

    public TelemetryCapabilities Capabilities { get; private set; }

    public PawnIoProvenance PawnIoProvenance { get; }

    /// <summary>
    /// False when nobody could check the PawnIO driver in time. It is not trusted then, but nothing
    /// is known against it either.
    /// </summary>
    public bool PawnIoWasChecked { get; private init; } = true;

    /// <summary>A sentence for each sensor that did not open in time. Normally there is none.</summary>
    public IReadOnlyList<string> SensorsNotOpened =>
        new[] { CpuNotOpened, GpuNotOpened }.OfType<string>().ToArray();

    private string? CpuNotOpened { get; init; }

    private string? GpuNotOpened { get; init; }

    /// <summary>The time of day that readings are stamped with. Another one is for tests.</summary>
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;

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
        string? preferredGpuPciBusId = null) => Open(
            razerClient,
            PawnIoProvenanceReader.Read,
            LibreHardwareMonitorCpuProvider.Open,
            () => OpenGpu(preferredGpuPciBusId),
            new LimitedCall(),
            new LimitedCall());

    /// <summary>
    /// Opens what opens in time. A sensor that does not is left out, and closed again if it still
    /// opens later.
    /// </summary>
    internal static WindowsTelemetrySession Open(
        RazerClient? razerClient,
        Func<PawnIoProvenance> readProvenance,
        Func<LibreHardwareMonitorCpuProvider> openCpu,
        Func<GpuOpening> openGpu,
        LimitedCall cpuCalls,
        LimitedCall gpuCalls,
        Func<DateTimeOffset>? utcNow = null)
    {
        var diagnostics = new List<string>();
        var cpuLimit = new CallLimit(OpeningLimit);
        PawnIoProvenance pawnIoProvenance;
        bool pawnIoWasChecked = true;
        string? cpuNotOpened = null;
        string? gpuNotOpened = null;
        try
        {
            pawnIoProvenance = cpuCalls.Run("check of the PawnIO driver", readProvenance, cpuLimit);
        }
        catch (CallNotBackException exception)
        {
            pawnIoProvenance = UnknownProvenance(exception.Message);
            pawnIoWasChecked = false;
            cpuNotOpened = NotInTime("check of the PawnIO driver did not finish", cpuLimit);
        }

        diagnostics.AddRange(pawnIoProvenance.Diagnostics);
        LibreHardwareMonitorCpuProvider? cpu = null;
        try
        {
            if (pawnIoProvenance.IsSafeForThermalOwnership)
            {
                cpu = cpuCalls.Run(
                    "opening of the CPU sensor",
                    openCpu,
                    cpuLimit,
                    late: opened => opened.Dispose());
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
            if (exception is CallNotBackException)
            {
                cpuNotOpened = NotInTime("CPU sensor did not open", cpuLimit);
            }
        }

        TimeSpan leftForGpu = LeastGpuOpeningLimit + cpuLimit.Left;
        var gpuLimit = new CallLimit(leftForGpu < OpeningLimit ? leftForGpu : OpeningLimit);
        GpuOpening gpu;
        try
        {
            gpu = gpuCalls.Run(
                "opening of the GPU sensor",
                openGpu,
                gpuLimit,
                late: opened => opened.Provider?.Dispose());
        }
        catch (CallNotBackException exception)
        {
            gpu = new GpuOpening(null, false, [], $"NVML is unavailable: {exception.Message}");
            gpuNotOpened = NotInTime("GPU sensor did not open", gpuLimit);
        }

        diagnostics.Add(gpu.Diagnostic);
        return new WindowsTelemetrySession(
            razerClient,
            cpu,
            gpu.Provider,
            gpu.IsAmbiguous,
            gpu.Gpus,
            pawnIoProvenance,
            diagnostics,
            cpuCalls,
            gpuCalls)
        {
            UtcNow = utcNow ?? (() => DateTimeOffset.UtcNow),
            PawnIoWasChecked = pawnIoWasChecked,
            CpuNotOpened = cpuNotOpened,
            GpuNotOpened = gpuNotOpened
        };
    }

    /// <summary>For the person whose Dynamic is refused because of it.</summary>
    private static string NotInTime(string what, CallLimit limit) =>
        $"The {what} within {limit} when the service started. Restart Windows.";

    private static GpuOpening OpenGpu(string? preferredPciBusId)
    {
        _ = NvmlTelemetryProvider.TryOpen(
            preferredPciBusId,
            out NvmlTelemetryProvider? provider,
            out bool ambiguous,
            out IReadOnlyList<TelemetryGpuIdentity> gpus,
            out string diagnostic);
        return new GpuOpening(provider, ambiguous, gpus, diagnostic);
    }

    /// <summary>What nobody could check in time is not trusted.</summary>
    private static PawnIoProvenance UnknownProvenance(string diagnostic) => new(
        Installed: false,
        Version: "unavailable",
        DriverPath: "unavailable",
        ServiceState: "unavailable",
        FileVersion: "unavailable",
        AuthenticodeStatus: "Unavailable",
        WindowsTrustedSignerSubject: "unavailable",
        EmbeddedSignerSubject: "unavailable",
        TimestampSignerSubject: "unavailable",
        SignatureSource: "Unavailable",
        Sha256: "unavailable",
        IsSafeForThermalOwnership: false,
        Diagnostics: [diagnostic]);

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
        DateTimeOffset timestamp = UtcNow();
        var limit = new CallLimit(SampleLimit);
        // Measured separately because they are separate problems. An aggregate figure of
        // ~390 ms says the cycle is tight; it does not say which provider to look at, and the
        // two are not remotely comparable in cost.
        long cpuStarted = Stopwatch.GetTimestamp();
        CpuTelemetryReading cpu = ReadCpu(timestamp, limit);
        LastCpuAcquisitionDuration = Stopwatch.GetElapsedTime(cpuStarted);

        long gpuStarted = Stopwatch.GetTimestamp();
        NvmlGpuReading gpu = ReadGpu(timestamp, limit);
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

    /// <summary>A reading that does not come back is a failed one, like any other.</summary>
    private CpuTelemetryReading ReadCpu(DateTimeOffset timestamp, CallLimit limit)
    {
        if (_cpu is not { } cpu)
        {
            return CpuTelemetryReading.ProviderFailure(
                timestamp,
                CpuNotOpened is { } reason
                    ? WithoutPeriod(reason)
                    : "The CPU telemetry provider did not initialize.");
        }

        try
        {
            return _cpuCalls.Run("CPU reading", () => cpu.Read(timestamp), limit);
        }
        catch (CallNotBackException exception)
        {
            return CpuTelemetryReading.ProviderFailure(timestamp, WithoutPeriod(exception.Message));
        }
    }

    /// <inheritdoc cref="ReadCpu"/>
    private NvmlGpuReading ReadGpu(DateTimeOffset timestamp, CallLimit limit)
    {
        if (_gpu is not { } gpu)
        {
            return UnavailableGpuReading(
                timestamp,
                GpuNotOpened is { } reason
                    ? WithoutPeriod(reason)
                    : "NVML did not initialize or GPU selection was ambiguous.");
        }

        try
        {
            return _gpuCalls.Run("GPU reading", () => gpu.Read(timestamp), limit);
        }
        catch (CallNotBackException exception)
        {
            return FailedGpuReading(timestamp, WithoutPeriod(exception.Message));
        }
    }

    /// <summary>What says why a temperature is missing ends its sentence itself.</summary>
    private static string WithoutPeriod(string reason) => reason.TrimEnd('.');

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
        DiscoverGpuThermalLimits(LimitsQuestionLimit);
        Capabilities = CreateCapabilities();
        return ThermalOwnershipQualifier.Evaluate(
            UtcNow(),
            PawnIoProvenance.IsSafeForThermalOwnership,
            Capabilities,
            sample,
            PawnIoWasChecked);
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
            return _gpu is null ? null : AskForGpuThermalLimits(_gpu, LimitsQuestionLimit).Limits;
        }
        catch (Exception exception) when (exception is
            CallNotBackException or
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

        var limit = new CallLimit(SampleLimit);
        Close(_gpuCalls, "closing of the GPU sensor", _gpu, limit);
        Close(_cpuCalls, "closing of the CPU sensor", _cpu, limit);
        _disposed = true;
    }

    /// <summary>
    /// Closes a sensor, except one whose call is still out. That call holds the driver, and its
    /// sensor is gone with the process. It is not waited for, because the service has only 25
    /// seconds for its end and the readings before may have used some.
    /// </summary>
    private static void Close(
        LimitedCall calls,
        string what,
        IDisposable? sensor,
        CallLimit limit)
    {
        if (sensor is null)
        {
            return;
        }

        try
        {
            _ = calls.Run(
                what,
                () =>
                {
                    sensor.Dispose();
                    return true;
                },
                limit,
                waitsForAnOlderCall: false);
        }
        catch (CallNotBackException)
        {
            // The end of the service must not wait for it.
        }
    }

    /// <summary>
    /// The answer comes back as a value and is not written to this session, because it may come
    /// after nobody waits for it any more.
    /// </summary>
    private (GpuThermalLimits? Limits, string Diagnostic) AskForGpuThermalLimits(
        NvmlTelemetryProvider gpu,
        TimeSpan limit) => _gpuCalls.Run(
            "question for the GPU limits",
            () =>
            {
                _ = gpu.TryDiscoverThermalLimits(
                    out GpuThermalLimits? limits,
                    out string diagnostic);
                return (limits, diagnostic);
            },
            new CallLimit(limit));

    /// <summary>
    /// Replaces the known GPU limits with what the driver reports now, or with nothing.
    /// </summary>
    /// <remarks>
    /// A failed discovery must not leave the previous numbers behind. They describe the mode the
    /// machine was in at the time, and the failure is exactly the case where nobody can say
    /// whether it still is. A driver without one of the entry points throws instead of
    /// returning a status, and that is a failed discovery too.
    /// </remarks>
    private void DiscoverGpuThermalLimits(TimeSpan limit)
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
                (_gpuThermalLimits, _gpuThermalLimitDiagnostic) = AskForGpuThermalLimits(
                    _gpu,
                    limit);
            }
            catch (Exception exception) when (exception is
                CallNotBackException or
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

    private static NvmlGpuReading UnavailableGpuReading(DateTimeOffset timestamp, string reason)
    {
        TelemetryMetric<double> temperature = TelemetryMetric<double>.Invalid(
            null,
            timestamp,
            TelemetrySources.GpuTemperature,
            reason);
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

    /// <summary>The sensor is there, and this reading of it failed.</summary>
    private static NvmlGpuReading FailedGpuReading(DateTimeOffset timestamp, string diagnostic)
    {
        TelemetryMetric<double> optional = TelemetryMetric<double>.Invalid(
            null,
            timestamp,
            TelemetrySources.GpuOptional,
            diagnostic);
        TelemetryMetric<ulong> memory = TelemetryMetric<ulong>.Invalid(
            null,
            timestamp,
            TelemetrySources.GpuOptional,
            diagnostic);
        return new NvmlGpuReading(
            TelemetryMetric<double>.Invalid(
                null,
                timestamp,
                TelemetrySources.GpuTemperature,
                diagnostic),
            optional,
            optional,
            optional,
            optional,
            optional,
            memory,
            memory);
    }
}

/// <summary>What opening NVML has found. Without a provider the diagnostic says why.</summary>
internal sealed record GpuOpening(
    NvmlTelemetryProvider? Provider,
    bool IsAmbiguous,
    IReadOnlyList<TelemetryGpuIdentity> Gpus,
    string Diagnostic);
