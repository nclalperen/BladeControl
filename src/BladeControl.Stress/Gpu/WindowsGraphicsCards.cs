namespace BladeControl.Stress.Gpu;

/// <summary>The cards of this machine, listed by Windows (DXGI).</summary>
internal sealed class WindowsGraphicsCards : IGraphicsCards
{
    private readonly GraphicsLibraries _libraries = GraphicsLibraries.OfWindows;

    public string? WhyNotPossible() =>
        RealCardGate.IsOpen ? _libraries.WhyMissing() : RealCardGate.Refusal;

    public IReadOnlyList<GraphicsAdapter> List()
    {
        var found = new List<GraphicsAdapter>();
        VisitAdapters((adapter, _) =>
        {
            found.Add(adapter);
            return false;
        });
        return found;
    }

    public IGraphicsDevice Open(GraphicsAdapter adapter)
    {
        Direct3DDevice? device = null;
        VisitAdapters((candidate, pointer) =>
        {
            // Asked again: between the list and now the cards can have changed.
            if (candidate.Key != adapter.Key
                || candidate.IsSoftware
                || candidate.VendorId != GraphicsAdapterPicker.NvidiaVendorId)
            {
                return false;
            }

            device = Direct3DDevice.OpenRealCard(_libraries, pointer);
            return true;
        });
        return device
            ?? throw new GraphicsLoadException("The graphics card is not there any more.");
    }

    /// <param name="visit">Gets every card and its IDXGIAdapter1. True ends the visit.</param>
    private void VisitAdapters(Func<GraphicsAdapter, nint, bool> visit)
    {
        nint factory = 0;
        try
        {
            Check(Direct3DNative.CreateFactory(_libraries, out factory));
            bool done = false;
            for (uint index = 0; !done; index++)
            {
                nint adapter = 0;
                try
                {
                    int result = Direct3DNative.EnumAdapters1(factory, index, out adapter);
                    if (result == Direct3DConstants.NotFound)
                    {
                        return;
                    }

                    Check(result);
                    done = visit(Describe(adapter), adapter);
                }
                finally
                {
                    Direct3DNative.Release(ref adapter);
                }
            }
        }
        finally
        {
            Direct3DNative.Release(ref factory);
        }
    }

    private static unsafe GraphicsAdapter Describe(nint adapter)
    {
        DxgiAdapterDescription description = default;
        Check(Direct3DNative.GetDesc1(adapter, &description));
        var name = new ReadOnlySpan<char>(description.Name, DxgiAdapterDescription.NameLength);
        int end = name.IndexOf('\0');
        return new GraphicsAdapter(
            (end < 0 ? name : name[..end]).ToString(),
            description.VendorId,
            description.DeviceId,
            description.SubSystemId,
            (description.Flags & Direct3DConstants.AdapterIsSoftware) != 0,
            ((long)description.LuidHigh << 32) | description.LuidLow,
            FreeMemory(adapter));
    }

    private static ulong? FreeMemory(nint adapter)
    {
        nint adapter3 = 0;
        try
        {
            if (Direct3DNative.QueryInterface(adapter, Direct3DNative.Adapter3, out adapter3) < 0
                || Direct3DNative.QueryVideoMemoryInfo(adapter3, out DxgiVideoMemory memory) < 0)
            {
                return null;
            }

            return memory.Budget > memory.CurrentUsage ? memory.Budget - memory.CurrentUsage : 0;
        }
        finally
        {
            Direct3DNative.Release(ref adapter3);
        }
    }

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw new GraphicsLoadException(
                $"Windows could not list the graphics cards (0x{result:X8}).");
        }
    }
}
