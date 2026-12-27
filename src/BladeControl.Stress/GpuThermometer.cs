namespace BladeControl.Stress;

/// <summary>Reads the graphics card's temperature on a thread of its own.</summary>
/// <remarks>
/// A driver that hangs stops only this thread. Its last value then soon counts no more, and the
/// guard goes by the service's.
/// </remarks>
internal sealed class GpuThermometer : IGpuThermometer
{
    internal static readonly TimeSpan CountsFor = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly Func<double?> _read;
    private readonly TimeProvider _clock;
    private volatile Reading? _newest;

    internal GpuThermometer(Func<double?> read, TimeProvider clock)
    {
        _read = read;
        _clock = clock;
    }

    public double? Celsius =>
        _newest is { } newest && _clock.GetElapsedTime(newest.At) < CountsFor
            ? newest.Celsius
            : null;

    /// <summary>Reads twice a second until the process ends.</summary>
    internal static GpuThermometer Start(Func<double?> read)
    {
        var thermometer = new GpuThermometer(read, TimeProvider.System);
        new Thread(() =>
        {
            while (true)
            {
                thermometer.ReadNow();
                Thread.Sleep(Interval);
            }
        })
        {
            IsBackground = true,
            Name = "BladeControl graphics card temperature"
        }.Start();
        return thermometer;
    }

    internal void ReadNow()
    {
        // The time before the question: a value is as old as its question.
        long at = _clock.GetTimestamp();
        double? celsius;
        try
        {
            celsius = _read();
        }
        catch (Exception)
        {
            // Out of the thread it would end the process.
            celsius = null;
        }

        _newest = new Reading(at, celsius);
    }

    private sealed record Reading(long At, double? Celsius);
}
