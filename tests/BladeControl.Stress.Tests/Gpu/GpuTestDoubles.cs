using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>Invented cards, among them the two of the laptop.</summary>
internal static class Cards
{
    internal static readonly GraphicsCardId Watched = new(0x275710DE, 0x30061A58);

    internal static readonly GraphicsAdapter Nvidia = new(
        "NVIDIA GeForce RTX 4090 Laptop GPU",
        VendorId: 0x10DE,
        DeviceId: 0x2757,
        SubSystemId: 0x30061A58,
        IsSoftware: false,
        Key: 1,
        FreeMemory: 15UL << 30);

    internal static readonly GraphicsAdapter Intel = new(
        "Intel UHD Graphics",
        VendorId: 0x8086,
        DeviceId: 0xA788,
        SubSystemId: 0x30061A58,
        IsSoftware: false,
        Key: 2,
        FreeMemory: 8UL << 30);

    internal static readonly GraphicsAdapter Software = new(
        "Microsoft Basic Render Driver",
        VendorId: 0x1414,
        DeviceId: 0x8C,
        SubSystemId: 0,
        IsSoftware: true,
        Key: 3,
        FreeMemory: 8UL << 30);
}

/// <summary>A list of invented cards. What is opened is up to the test.</summary>
internal sealed class PretendGraphicsCards(Func<IGraphicsDevice> open) : IGraphicsCards
{
    internal IReadOnlyList<GraphicsAdapter> Adapters { get; init; } = [Cards.Intel, Cards.Nvidia];

    internal string? Refusal { get; init; }

    internal int TimesOpened { get; private set; }

    public string? WhyNotPossible() => Refusal;

    public IReadOnlyList<GraphicsAdapter> List() => Adapters;

    public IGraphicsDevice Open(GraphicsAdapter adapter)
    {
        TimesOpened++;
        Assert.AreEqual(Cards.Nvidia, adapter);
        return open();
    }
}

/// <summary>A card that only pretends to work. Waiting for it moves the test's clock.</summary>
internal sealed class PretendGraphicsDevice(ManualClock clock) : IGraphicsDevice
{
    private readonly Queue<TimeSpan> _ends = new();
    private readonly long _began = clock.GetTimestamp();
    private TimeSpan _lastEnd;

    /// <summary>10 ms for 25,000 groups.</summary>
    internal TimeSpan PerGroup { get; set; } = TimeSpan.FromTicks(4);

    internal TimeSpan PerPiece { get; set; }

    internal bool IsSilent { get; set; }

    internal string? Loss { get; set; }

    /// <summary>What handing over a piece of work throws, after so many pieces.</summary>
    internal (int After, Exception Fault)? WorkFault { get; set; }

    /// <summary>Called when the load really waits, not when it only looks.</summary>
    internal Action? Waiting { get; set; }

    internal List<(TimeSpan At, int Groups)> Works { get; } = [];

    /// <summary>The pieces that came after more than 100 ms without work.</summary>
    internal List<int> AfterRest { get; } = [];

    internal List<int> Fills { get; } = [];

    internal TimeSpan Busy { get; private set; }

    internal int MostPendingSeen { get; private set; }

    internal int Pending => _ends.Count;

    internal bool IsDisposed { get; private set; }

    internal TimeSpan Now => clock.GetElapsedTime(_began);

    public int FillPieces { get; init; }

    public int MostGroups { get; init; } = 65_535;

    public void Fill(int piece)
    {
        Assert.AreEqual(0, Works.Count, "Memory was filled after the work began.");
        Fills.Add(piece);
        Add(TimeSpan.FromTicks(500));
    }

    public void Work(int groups)
    {
        if (WorkFault is { } fault && Works.Count == fault.After)
        {
            throw fault.Fault;
        }

        if (Now - _lastEnd > TimeSpan.FromMilliseconds(100))
        {
            AfterRest.Add(groups);
        }

        Works.Add((Now, groups));
        Add(PerPiece + (PerGroup * groups));
    }

    public bool WaitForOldest(TimeSpan atMost)
    {
        if (atMost > TimeSpan.Zero)
        {
            Waiting?.Invoke();
        }

        TimeSpan left = _ends.Peek() - Now;
        if (Loss is not null)
        {
            return true;
        }

        if (IsSilent || left > atMost)
        {
            clock.Advance(atMost);
            return false;
        }

        if (left > TimeSpan.Zero)
        {
            clock.Advance(left);
        }

        _ = _ends.Dequeue();
        return true;
    }

    public string? WhyLost() => Loss;

    public void Dispose() => IsDisposed = true;

    private void Add(TimeSpan time)
    {
        _lastEnd = (_lastEnd > Now ? _lastEnd : Now) + time;
        Busy += time;
        _ends.Enqueue(_lastEnd);
        MostPendingSeen = Math.Max(MostPendingSeen, _ends.Count);
    }
}
