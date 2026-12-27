using System.Runtime.InteropServices;

namespace BladeControl.Stress.Gpu;

/// <summary>The three parts of Windows that the load needs, from Windows' own folder.</summary>
/// <remarks>
/// They are loaded by their full path. A name alone, also with
/// <see cref="DllImportSearchPath.System32"/>, lets .NET look into the folders of the program
/// first, where a file with the same name could lie.
/// </remarks>
internal sealed class GraphicsLibraries(string folder)
{
    internal const string Dxgi = "dxgi.dll";
    internal const string Direct3D = "d3d11.dll";
    internal const string Compiler = "d3dcompiler_47.dll";

    internal static readonly GraphicsLibraries OfWindows = new(Environment.SystemDirectory);

    /// <summary>Which part is missing, as a sentence for the user, or null.</summary>
    internal string? WhyMissing()
    {
        foreach (string name in (string[])[Dxgi, Direct3D, Compiler])
        {
            if (!TryLoad(name, out _))
            {
                return Missing(name);
            }
        }

        return null;
    }

    /// <exception cref="GraphicsLoadException">The file or the function is missing.</exception>
    internal nint Function(string library, string name) =>
        TryLoad(library, out nint handle) && NativeLibrary.TryGetExport(handle, name, out nint address)
            ? address
            : throw new GraphicsLoadException(Missing(library));

    private bool TryLoad(string name, out nint handle) =>
        NativeLibrary.TryLoad(Path.Combine(folder, name), out handle);

    private static string Missing(string name) =>
        $"The graphics card cannot be loaded, because the Windows file {name} is missing or damaged.";
}
