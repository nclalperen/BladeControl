using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Who has the fans.</summary>
public enum StressFans
{
    Laptop,
    Dynamic,
    Fixed
}

/// <summary>At which temperatures a test started now would hold back and stop.</summary>
/// <remarks>To tell the user beforehand. The guard asks for itself.</remarks>
public sealed record StressMarks(
    StressFans Fans,
    double CpuHoldsBackFrom,
    double GpuHoldsBackFrom,
    double CpuStopsAt,
    double GpuStopsAt)
{
    /// <summary>Asks the service. Null when a test could not start now anyway.</summary>
    public static async Task<StressMarks?> AskAsync(
        IStressService service,
        CancellationToken cancellationToken)
    {
        RuntimeStatusDto status =
            (await service.AskAsync(cancellationToken).ConfigureAwait(false)).Status;
        StressFans? fans = ServiceWatch.CoolingOf(status) switch
        {
            CoolingKind.Firmware => StressFans.Laptop,
            CoolingKind.Dynamic => StressFans.Dynamic,
            CoolingKind.Fixed => StressFans.Fixed,
            _ => null
        };
        if (fans is null || status.CpuLimits is null)
        {
            return null;
        }

        HandoverLimits? gpu = status.GpuLimits;
        if (gpu is null && fans == StressFans.Laptop)
        {
            gpu = await service.AskGpuLimitsAsync(cancellationToken).ConfigureAwait(false);
        }

        var limits = StressLimits.From(status.CpuLimits, gpu, fans == StressFans.Fixed);
        return new StressMarks(
            fans.Value,
            limits.Cpu.EaseFrom,
            limits.Gpu.EaseFrom,
            limits.Cpu.StopFrom,
            limits.Gpu.StopFrom);
    }
}
