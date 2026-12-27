using System.Runtime.InteropServices;

namespace BladeControl.Stress.Gpu;

/// <summary>DXGI_ADAPTER_DESC1, 312 bytes on x64.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DxgiAdapterDescription
{
    internal const int NameLength = 128;

    internal fixed char Name[NameLength];
    internal uint VendorId;
    internal uint DeviceId;
    internal uint SubSystemId;
    internal uint Revision;
    internal nuint DedicatedVideoMemory;
    internal nuint DedicatedSystemMemory;
    internal nuint SharedSystemMemory;
    internal uint LuidLow;
    internal int LuidHigh;
    internal uint Flags;
}

/// <summary>DXGI_QUERY_VIDEO_MEMORY_INFO, 32 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DxgiVideoMemory
{
    internal ulong Budget;
    internal ulong CurrentUsage;
    internal ulong AvailableForReservation;
    internal ulong CurrentReservation;
}

/// <summary>D3D11_BUFFER_DESC, 24 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Direct3DBufferDescription
{
    internal uint ByteWidth;
    internal uint Usage;
    internal uint BindFlags;
    internal uint CpuAccessFlags;
    internal uint MiscFlags;
    internal uint StructureByteStride;
}

/// <summary>D3D11_MAPPED_SUBRESOURCE, 16 bytes on x64.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Direct3DMapped
{
    internal nint Data;
    internal uint RowPitch;
    internal uint DepthPitch;
}

/// <summary>The settings of <see cref="HeatProgram.Source"/>, in the same order.</summary>
/// <remarks>Direct3D takes them only in steps of 16 bytes.</remarks>
[StructLayout(LayoutKind.Sequential, Size = 32)]
internal struct HeatSettings
{
    internal uint Rounds;
    internal uint Mask;
    internal float Turn;
    internal float Mix;
    internal uint First;
}

/// <summary>Numbers from Microsoft's headers dxgi.h, dxgi1_4.h, d3dcommon.h and d3d11.h.</summary>
internal static class Direct3DConstants
{
    /// <summary>DXGI_ERROR_NOT_FOUND: the list of cards ends here.</summary>
    internal const int NotFound = unchecked((int)0x887A0002);

    /// <summary>DXGI_ADAPTER_FLAG_SOFTWARE.</summary>
    internal const uint AdapterIsSoftware = 2;

    /// <summary>DXGI_MEMORY_SEGMENT_GROUP_LOCAL: the card's own memory.</summary>
    internal const uint OwnMemory = 0;

    /// <summary>D3D_DRIVER_TYPE_UNKNOWN: the card that is named, and no other.</summary>
    internal const int DriverOfNamedCard = 0;

    /// <summary>D3D_DRIVER_TYPE_WARP: Windows' software card.</summary>
    internal const int DriverOfSoftwareCard = 5;

    /// <summary>D3D_FEATURE_LEVEL_11_0.</summary>
    internal const uint FeatureLevel11 = 0xB000;

    /// <summary>D3D11_SDK_VERSION.</summary>
    internal const uint SdkVersion = 7;

    /// <summary>
    /// D3D11_CREATE_DEVICE_SINGLETHREADED and PREVENT_INTERNAL_THREADING_OPTIMIZATIONS, so that the
    /// driver keeps the processor out of it. Never DISABLE_GPU_TIMEOUT (0x100), which would take
    /// away Windows' rescue for a hung card.
    /// </summary>
    internal const uint DeviceFlags = 0x1 | 0x8;

    internal const uint UsageDefault = 0;
    internal const uint UsageStaging = 3;
    internal const uint BindConstants = 0x4;
    internal const uint BindForReading = 0x8;
    internal const uint BindForWriting = 0x80;
    internal const uint CpuReads = 0x20000;
    internal const uint MiscStructured = 0x40;
    internal const uint MapRead = 1;

    /// <summary>D3DCOMPILE_OPTIMIZATION_LEVEL3.</summary>
    internal const uint CompileOptimized = 1 << 15;
}

/// <summary>The calls into Direct3D 11, DXGI and Windows' shader compiler.</summary>
/// <remarks>
/// <para>An object of Direct3D is a pointer to a list of functions, and a function is called by its
/// position in that list, counted from 0 with the inherited ones first. A wrong position calls
/// something else and crashes. Every position here was counted in the lists that Microsoft's
/// headers of the Windows SDK 10.0.22621 write out for C (<c>ID3D11DeviceVtbl</c> and so on).
/// </para>
/// <para>Published interfaces never change, so the positions hold for every Windows.</para>
/// </remarks>
internal static unsafe class Direct3DNative
{
    internal static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    internal static readonly Guid Adapter3 = new("645967a4-1392-4310-a798-8053ce3e93fd");
    internal static readonly Guid Device2 = new("05008617-fbfd-4051-a790-144884b4f6a9");

    internal static int CreateFactory(GraphicsLibraries libraries, out nint factory)
    {
        var call = (delegate* unmanaged<Guid*, nint*, int>)
            libraries.Function(GraphicsLibraries.Dxgi, "CreateDXGIFactory1");
        Guid wanted = Factory1;
        nint made = 0;
        int result = call(&wanted, &made);
        factory = made;
        return result;
    }

    internal static int CreateDevice(
        GraphicsLibraries libraries,
        nint adapter,
        int driverType,
        out nint device,
        out nint context)
    {
        var call = (delegate* unmanaged<
            nint, int, nint, uint, uint*, uint, uint, nint*, uint*, nint*, int>)
            libraries.Function(GraphicsLibraries.Direct3D, "D3D11CreateDevice");
        uint level = Direct3DConstants.FeatureLevel11;
        nint madeDevice = 0;
        nint madeContext = 0;
        int result = call(
            adapter,
            driverType,
            0,
            Direct3DConstants.DeviceFlags,
            &level,
            1,
            Direct3DConstants.SdkVersion,
            &madeDevice,
            null,
            &madeContext);
        device = madeDevice;
        context = madeContext;
        return result;
    }

    /// <summary>D3DCompile, for a compute shader of version 5.0.</summary>
    /// <param name="code">An ID3DBlob, or 0.</param>
    /// <param name="remarks">An ID3DBlob with errors and warnings, or 0 when there are none.</param>
    internal static int Compile(
        GraphicsLibraries libraries,
        ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> entryPoint,
        out nint code,
        out nint remarks)
    {
        var call = (delegate* unmanaged<
            byte*, nuint, byte*, nint, nint, byte*, byte*, uint, uint, nint*, nint*, int>)
            libraries.Function(GraphicsLibraries.Compiler, "D3DCompile");
        nint madeCode = 0;
        nint madeRemarks = 0;
        int result;
        fixed (byte* text = source, entry = entryPoint, target = "cs_5_0\0"u8)
        {
            result = call(
                text,
                (nuint)source.Length,
                null,
                0,
                0,
                entry,
                target,
                Direct3DConstants.CompileOptimized,
                0,
                &madeCode,
                &madeRemarks);
        }

        code = madeCode;
        remarks = madeRemarks;
        return result;
    }

    // IUnknown

    internal static int QueryInterface(nint self, Guid wanted, out nint found)
    {
        nint made = 0;
        int result = ((delegate* unmanaged<nint, Guid*, nint*, int>)At(self, 0))(self, &wanted, &made);
        found = made;
        return result;
    }

    /// <summary>Gives an object back and forgets it. Does nothing with 0.</summary>
    internal static void Release(ref nint self)
    {
        nint given = self;
        self = 0;
        if (given != 0)
        {
            _ = ((delegate* unmanaged<nint, uint>)At(given, 2))(given);
        }
    }

    // ID3DBlob

    internal static ReadOnlySpan<byte> BlobContent(nint self)
    {
        nint start = ((delegate* unmanaged<nint, nint>)At(self, 3))(self);
        nuint size = ((delegate* unmanaged<nint, nuint>)At(self, 4))(self);
        return new ReadOnlySpan<byte>((void*)start, checked((int)size));
    }

    // IDXGIFactory1, IDXGIAdapter1, IDXGIAdapter3

    internal static int EnumAdapters1(nint factory, uint index, out nint adapter)
    {
        nint made = 0;
        int result = ((delegate* unmanaged<nint, uint, nint*, int>)At(factory, 12))(
            factory, index, &made);
        adapter = made;
        return result;
    }

    internal static int GetDesc1(nint adapter, DxgiAdapterDescription* description) =>
        ((delegate* unmanaged<nint, DxgiAdapterDescription*, int>)At(adapter, 10))(
            adapter, description);

    internal static int QueryVideoMemoryInfo(nint adapter3, out DxgiVideoMemory memory)
    {
        DxgiVideoMemory answer = default;
        int result = ((delegate* unmanaged<nint, uint, uint, DxgiVideoMemory*, int>)At(adapter3, 14))(
            adapter3, 0, Direct3DConstants.OwnMemory, &answer);
        memory = answer;
        return result;
    }

    // IDXGIDevice2

    internal static int SetGpuThreadPriority(nint device2, int priority) =>
        ((delegate* unmanaged<nint, int, int>)At(device2, 10))(device2, priority);

    internal static int EnqueueSetEvent(nint device2, nint waitHandle) =>
        ((delegate* unmanaged<nint, nint, int>)At(device2, 16))(device2, waitHandle);

    // ID3D11Device

    internal static int CreateBuffer(
        nint device,
        Direct3DBufferDescription description,
        out nint buffer)
    {
        nint made = 0;
        int result =
            ((delegate* unmanaged<nint, Direct3DBufferDescription*, nint, nint*, int>)At(device, 3))(
                device, &description, 0, &made);
        buffer = made;
        return result;
    }

    /// <summary>A view of the whole buffer.</summary>
    internal static int CreateShaderResourceView(nint device, nint resource, out nint view)
    {
        nint made = 0;
        int result = ((delegate* unmanaged<nint, nint, nint, nint*, int>)At(device, 7))(
            device, resource, 0, &made);
        view = made;
        return result;
    }

    /// <summary>A view of the whole buffer.</summary>
    internal static int CreateUnorderedAccessView(nint device, nint resource, out nint view)
    {
        nint made = 0;
        int result = ((delegate* unmanaged<nint, nint, nint, nint*, int>)At(device, 8))(
            device, resource, 0, &made);
        view = made;
        return result;
    }

    internal static int CreateComputeShader(nint device, ReadOnlySpan<byte> code, out nint shader)
    {
        nint made = 0;
        int result;
        fixed (byte* start = code)
        {
            result = ((delegate* unmanaged<nint, byte*, nuint, nint, nint*, int>)At(device, 18))(
                device, start, (nuint)code.Length, 0, &made);
        }

        shader = made;
        return result;
    }

    internal static int GetDeviceRemovedReason(nint device) =>
        ((delegate* unmanaged<nint, int>)At(device, 39))(device);

    // ID3D11DeviceContext

    internal static int Map(nint context, nint resource, out Direct3DMapped mapped)
    {
        Direct3DMapped answer = default;
        int result =
            ((delegate* unmanaged<nint, nint, uint, uint, uint, Direct3DMapped*, int>)At(context, 14))(
                context, resource, 0, Direct3DConstants.MapRead, 0, &answer);
        mapped = answer;
        return result;
    }

    internal static void Unmap(nint context, nint resource) =>
        ((delegate* unmanaged<nint, nint, uint, void>)At(context, 15))(context, resource, 0);

    internal static void Dispatch(nint context, uint groups) =>
        ((delegate* unmanaged<nint, uint, uint, uint, void>)At(context, 41))(context, groups, 1, 1);

    internal static void CopyResource(nint context, nint destination, nint source) =>
        ((delegate* unmanaged<nint, nint, nint, void>)At(context, 47))(context, destination, source);

    internal static void UpdateSubresource(nint context, nint destination, HeatSettings settings) =>
        ((delegate* unmanaged<nint, nint, uint, nint, HeatSettings*, uint, uint, void>)At(context, 48))(
            context, destination, 0, 0, &settings, 0, 0);

    /// <summary>What the shader reads, in t0. 0 takes it away.</summary>
    internal static void SetShaderResource(nint context, nint view) =>
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)At(context, 67))(context, 0, 1, &view);

    /// <summary>What the shader writes, in u0 and u1. 0 takes it away.</summary>
    internal static void SetUnorderedAccessViews(nint context, nint first, nint second)
    {
        nint* views = stackalloc nint[] { first, second };
        ((delegate* unmanaged<nint, uint, uint, nint*, uint*, void>)At(context, 68))(
            context, 0, 2, views, null);
    }

    internal static void SetShader(nint context, nint shader) =>
        ((delegate* unmanaged<nint, nint, nint, uint, void>)At(context, 69))(context, shader, 0, 0);

    /// <summary>The settings of the shader, in b0.</summary>
    internal static void SetConstantBuffer(nint context, nint buffer) =>
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)At(context, 71))(context, 0, 1, &buffer);

    internal static void ClearState(nint context) =>
        ((delegate* unmanaged<nint, void>)At(context, 110))(context);

    internal static void Flush(nint context) =>
        ((delegate* unmanaged<nint, void>)At(context, 111))(context);

    private static void* At(nint self, int position) => (*(void***)self)[position];
}
