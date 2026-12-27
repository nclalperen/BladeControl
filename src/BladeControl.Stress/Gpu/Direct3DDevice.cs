using System.Runtime.InteropServices;
using System.Text;

namespace BladeControl.Stress.Gpu;

/// <summary>A card opened with Direct3D 11, with the heat program ready on it.</summary>
internal sealed class Direct3DDevice : IGraphicsDevice
{
    private const int BytesPerValue = 16;

    // 4 MB per piece: far under a millisecond on a graphics card.
    private const int FillGroups = 4096;

    // Below everything normal, so that the desktop goes first. At -7 nothing would be promised.
    private const int Priority = -1;

    private readonly HeatWorkSize _size;
    private readonly AutoResetEvent[] _finished;
    private readonly StringBuilder _compilerRemarks = new();

    private int _oldest;
    private int _pending;
    private bool _isWorkLeft;

    private nint _device;
    private nint _context;
    private nint _queue;
    private nint _fillShader;
    private nint _workShader;
    private nint _settings;
    private nint _memory;
    private nint _memoryForReading;
    private nint _memoryForWriting;
    private nint _result;
    private nint _resultForWriting;

    private Direct3DDevice(GraphicsLibraries libraries, nint adapter, int driverType, HeatWorkSize size)
    {
        // The last door before a real card, whichever way led here.
        if (driverType != Direct3DConstants.DriverOfSoftwareCard
            && RealCardGate.WhyShut() is { } reason)
        {
            throw new GraphicsLoadException(reason);
        }

        if (size.SourceValues < HeatProgram.ThreadsPerGroup
            || !int.IsPow2(size.SourceValues)
            || size.MostGroups is < 1 or > 65_535
            || size.Rounds is < 1 or > HeatProgram.MostRounds)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        _size = size;
        _finished = [.. Enumerable.Range(0, GraphicsLoadLoop.MostPending)
            .Select(_ => new AutoResetEvent(false))];
        try
        {
            Prepare(libraries, adapter, driverType);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int FillPieces =>
        ((_size.SourceValues / HeatProgram.ThreadsPerGroup) + FillGroups - 1) / FillGroups;

    public int MostGroups => _size.MostGroups;

    /// <summary>What the compiler said about the program. Empty when it had nothing to say.</summary>
    internal string CompilerRemarks => _compilerRemarks.ToString();

    /// <summary>Opens exactly this card. Only the command line may.</summary>
    /// <param name="adapter">An IDXGIAdapter1, which stays the caller's.</param>
    internal static Direct3DDevice OpenRealCard(GraphicsLibraries libraries, nint adapter)
    {
        // Without a card Direct3D would take the first of its list, which can be Intel's.
        ArgumentOutOfRangeException.ThrowIfZero(adapter);
        return new Direct3DDevice(
            libraries, adapter, Direct3DConstants.DriverOfNamedCard, HeatWorkSize.Full);
    }

    /// <summary>Opens Windows' software card, which works on the processor. For tests only.</summary>
    internal static Direct3DDevice OpenSoftwareCard(HeatWorkSize size) =>
        new(GraphicsLibraries.OfWindows, 0, Direct3DConstants.DriverOfSoftwareCard, size);

    public void Fill(int piece)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(piece);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(piece, FillPieces);
        int before = piece * FillGroups;
        int groups = Math.Min(
            FillGroups, (_size.SourceValues / HeatProgram.ThreadsPerGroup) - before);

        MustHaveRoom();
        Direct3DNative.UpdateSubresource(
            _context, _settings, Settings(before * HeatProgram.ThreadsPerGroup));

        // The same memory cannot be read and written, so one side is taken away first.
        Direct3DNative.SetShaderResource(_context, 0);
        Direct3DNative.SetUnorderedAccessViews(_context, _resultForWriting, _memoryForWriting);
        HandOver(_fillShader, groups);
    }

    public void Work(int groups)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(groups, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups, MostGroups);

        MustHaveRoom();
        Direct3DNative.SetUnorderedAccessViews(_context, _resultForWriting, 0);
        Direct3DNative.SetShaderResource(_context, _memoryForReading);
        HandOver(_workShader, groups);
    }

    public bool WaitForOldest(TimeSpan atMost)
    {
        if (_pending == 0)
        {
            throw new InvalidOperationException("The card has no work to wait for.");
        }

        if (!_finished[_oldest].WaitOne(atMost))
        {
            return false;
        }

        _oldest = (_oldest + 1) % _finished.Length;
        _pending--;
        return true;
    }

    public string? WhyLost() =>
        GraphicsCardLoss.Describe(Direct3DNative.GetDeviceRemovedReason(_device));

    /// <summary>
    /// The first results of the last work, four numbers for each thread. Waits for the card, so it
    /// is for tests and never for the load.
    /// </summary>
    internal float[] ReadResults(int threads)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            threads, MostGroups * HeatProgram.ThreadsPerGroup);
        nint copy = 0;
        try
        {
            Check(
                Direct3DNative.CreateBuffer(
                    _device,
                    new Direct3DBufferDescription
                    {
                        ByteWidth = ResultBytes,
                        Usage = Direct3DConstants.UsageStaging,
                        CpuAccessFlags = Direct3DConstants.CpuReads
                    },
                    out copy),
                "make memory for the results");
            Direct3DNative.CopyResource(_context, copy, _result);
            Check(Direct3DNative.Map(_context, copy, out Direct3DMapped mapped), "read the results");

            var results = new float[threads * 4];
            Marshal.Copy(mapped.Data, results, 0, results.Length);
            Direct3DNative.Unmap(_context, copy);
            return results;
        }
        finally
        {
            Direct3DNative.Release(ref copy);
        }
    }

    public void Dispose()
    {
        // Giving anything back would send off the piece that could not be handed over properly.
        if (_isWorkLeft)
        {
            return;
        }

        if (_context != 0)
        {
            Direct3DNative.ClearState(_context);
            Direct3DNative.Flush(_context);
        }

        Direct3DNative.Release(ref _resultForWriting);
        Direct3DNative.Release(ref _result);
        Direct3DNative.Release(ref _memoryForWriting);
        Direct3DNative.Release(ref _memoryForReading);
        Direct3DNative.Release(ref _memory);
        Direct3DNative.Release(ref _settings);
        Direct3DNative.Release(ref _workShader);
        Direct3DNative.Release(ref _fillShader);
        Direct3DNative.Release(ref _queue);
        Direct3DNative.Release(ref _context);
        Direct3DNative.Release(ref _device);

        // Work of a lost card may still set its event, so then they are left to the runtime.
        if (_pending == 0)
        {
            foreach (AutoResetEvent finished in _finished)
            {
                finished.Dispose();
            }
        }
    }

    private uint ResultBytes =>
        checked((uint)(_size.MostGroups * HeatProgram.ThreadsPerGroup * BytesPerValue));

    private void Prepare(GraphicsLibraries libraries, nint adapter, int driverType)
    {
        Check(
            Direct3DNative.CreateDevice(libraries, adapter, driverType, out _device, out _context),
            "open the graphics card");
        Check(
            Direct3DNative.QueryInterface(_device, Direct3DNative.Device2, out _queue),
            "reach the graphics card's queue");

        // Without it the load is only less polite, so a refusal changes nothing.
        _ = Direct3DNative.SetGpuThreadPriority(_queue, Priority);

        _fillShader = CompileShader(libraries, "Fill\0"u8);
        _workShader = CompileShader(libraries, "Work\0"u8);

        Check(
            Direct3DNative.CreateBuffer(
                _device,
                new Direct3DBufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<HeatSettings>(),
                    Usage = Direct3DConstants.UsageDefault,
                    BindFlags = Direct3DConstants.BindConstants
                },
                out _settings),
            "make memory for the settings");
        _memory = CreateValues(checked((uint)_size.SourceValues * BytesPerValue));
        _result = CreateValues(ResultBytes);
        Check(
            Direct3DNative.CreateShaderResourceView(_device, _memory, out _memoryForReading),
            "make the memory readable");
        Check(
            Direct3DNative.CreateUnorderedAccessView(_device, _memory, out _memoryForWriting),
            "make the memory writable");
        Check(
            Direct3DNative.CreateUnorderedAccessView(_device, _result, out _resultForWriting),
            "make the results writable");

        Direct3DNative.UpdateSubresource(_context, _settings, Settings(first: 0));
        Direct3DNative.SetConstantBuffer(_context, _settings);
    }

    private nint CreateValues(uint bytes)
    {
        Check(
            Direct3DNative.CreateBuffer(
                _device,
                new Direct3DBufferDescription
                {
                    ByteWidth = bytes,
                    Usage = Direct3DConstants.UsageDefault,
                    BindFlags = Direct3DConstants.BindForReading | Direct3DConstants.BindForWriting,
                    MiscFlags = Direct3DConstants.MiscStructured,
                    StructureByteStride = BytesPerValue
                },
                out nint buffer),
            "get memory on the graphics card");
        return buffer;
    }

    private nint CompileShader(GraphicsLibraries libraries, ReadOnlySpan<byte> entryPoint)
    {
        nint code = 0;
        nint remarks = 0;
        try
        {
            int result = Direct3DNative.Compile(
                libraries,
                Encoding.ASCII.GetBytes(HeatProgram.Source),
                entryPoint,
                out code,
                out remarks);
            if (remarks != 0)
            {
                _compilerRemarks.Append(
                    Encoding.ASCII.GetString(Direct3DNative.BlobContent(remarks)).TrimEnd('\0'));
            }

            Check(result, "prepare the program for the graphics card");
            Check(
                Direct3DNative.CreateComputeShader(
                    _device, Direct3DNative.BlobContent(code), out nint shader),
                "bring the program to the graphics card");
            return shader;
        }
        finally
        {
            Direct3DNative.Release(ref code);
            Direct3DNative.Release(ref remarks);
        }
    }

    private HeatSettings Settings(int first) => new()
    {
        Rounds = (uint)_size.Rounds,
        Mask = (uint)_size.SourceValues - 1,
        Turn = HeatProgram.Turn,
        Mix = HeatProgram.Mix,
        First = (uint)first
    };

    private void MustHaveRoom()
    {
        if (_pending == _finished.Length)
        {
            throw new InvalidOperationException("The card already has all the work it may have.");
        }
    }

    private void HandOver(nint shader, int groups)
    {
        Direct3DNative.SetShader(_context, shader);
        Direct3DNative.Dispatch(_context, (uint)groups);

        // Sends the work off as well.
        AutoResetEvent finished = _finished[(_oldest + _pending) % _finished.Length];
        int result = Direct3DNative.EnqueueSetEvent(
            _queue, finished.SafeWaitHandle.DangerousGetHandle());
        if (result < 0)
        {
            // The piece may be on its way, and nothing will say when it is finished.
            _isWorkLeft = true;
            throw new GraphicsWorkLeftException(
                WhyLost()
                ?? $"Windows could not hand work to the graphics card (0x{result:X8}).");
        }

        _pending++;
    }

    private void Check(int result, string whatFor)
    {
        if (result < 0)
        {
            throw new GraphicsLoadException(
                (_device != 0 ? WhyLost() : null)
                ?? $"Windows could not {whatFor} (0x{result:X8}).");
        }
    }
}
