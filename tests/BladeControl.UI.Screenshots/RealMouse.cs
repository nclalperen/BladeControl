using System.Runtime.InteropServices;
using System.Text;

namespace BladeControl.UI.Screenshots;

/// <summary>A try only: the real mouse, and what Windows says of the windows and the screen.</summary>
internal static class RealMouse
{
    private const uint Move = 0x0001;
    private const uint Down = 0x0002;
    private const uint Up = 0x0004;
    private const uint Absolute = 0x8000;
    private const uint RootOwnWindow = 2;

    public static bool Put(int x, int y) => SetCursorPos(x, y);

    public static (int X, int Y) Where() => GetCursorPos(out PointNative at) ? (at.X, at.Y) : (-1, -1);

    /// <summary>Down and up with this many milliseconds between them. Zero sends both in one call.</summary>
    public static bool Click(int gap)
    {
        if (gap == 0)
        {
            return Send(Button(Down), Button(Up));
        }

        bool down = Send(Button(Down));
        Thread.Sleep(gap);
        return Send(Button(Up)) && down;
    }

    /// <summary>The way there, down and up in one call.</summary>
    public static bool MoveAndClick(int x, int y)
    {
        int width = GetSystemMetrics(0);
        int height = GetSystemMetrics(1);
        Input there = Button(Move | Absolute);
        there.X = (int)Math.Round((x + 0.5) * 65536 / width);
        there.Y = (int)Math.Round((y + 0.5) * 65536 / height);
        return Send(there, Button(Down), Button(Up));
    }

    public static nint WindowAt(int x, int y) =>
        GetAncestor(WindowFromPoint(new PointNative { X = x, Y = y }), RootOwnWindow);

    public static nint InFront() => GetForegroundWindow();

    public static void BringToFront(nint window) => _ = SetForegroundWindow(window);

    public static int ProcessOf(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return (int)process;
    }

    public static string Describe(nint window)
    {
        var title = new StringBuilder(200);
        var name = new StringBuilder(200);
        _ = GetWindowText(window, title, title.Capacity);
        _ = GetClassName(window, name, name.Capacity);
        return $"0x{window:X} \"{title}\" [{name}] of process {ProcessOf(window)}";
    }

    public static string DescribeScreen() =>
        $"{GetSystemMetrics(0)} x {GetSystemMetrics(1)}, system dpi {GetDpiForSystem()}, session " +
        $"{Environment.GetEnvironmentVariable("SESSIONNAME")}, interactive {Environment.UserInteractive}";

    /// <summary>A larger screen and another scale, on the build machine only.</summary>
    public static int ChangeScreen(int percent)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Console.WriteLine("Only on the build machine.");
            return 2;
        }

        var mode = new DevMode { Size = 220 };
        DevMode best = mode;
        for (int index = 0; EnumDisplaySettings(null, index, ref mode); index++)
        {
            if (mode.Width <= 1920 && mode.Height <= 1200 &&
                (long)mode.Width * mode.Height > (long)best.Width * best.Height)
            {
                best = mode;
            }

            mode.Size = 220;
        }

        best.Fields = 0x00080000 | 0x00100000;
        Console.WriteLine(
            $"largest mode {best.Width} x {best.Height}: answer {ChangeDisplaySettings(ref best, 0)}");
        Thread.Sleep(2000);

        int answer = GetDisplayConfigBufferSizes(2, out uint paths, out uint modes);
        byte[] path = new byte[72 * Math.Max(paths, 1)];
        byte[] info = new byte[64 * Math.Max(modes, 1)];
        answer |= QueryDisplayConfig(2, ref paths, path, ref modes, info, 0);
        Console.WriteLine($"display paths {paths}, answer {answer}");
        if (answer != 0 || paths == 0)
        {
            return 1;
        }

        byte[] get = Request(-3, 32, path);
        answer = DisplayConfigGetDeviceInfo(get);
        int least = BitConverter.ToInt32(get, 20);
        int now = BitConverter.ToInt32(get, 24);
        int most = BitConverter.ToInt32(get, 28);
        Console.WriteLine($"scale steps from {least} to {most}, now {now}, answer {answer}");
        int step = Math.Min(most, least + ((percent - 100) / 25));
        byte[] set = Request(-4, 24, path);
        BitConverter.GetBytes(step).CopyTo(set, 20);
        answer = DisplayConfigSetDeviceInfo(set);
        Thread.Sleep(3000);
        Console.WriteLine($"set step {step} for {percent} %: answer {answer}");
        return answer == 0 && step > least ? 0 : 1;
    }

    private static byte[] Request(int kind, int size, byte[] path)
    {
        byte[] request = new byte[size];
        BitConverter.GetBytes(kind).CopyTo(request, 0);
        BitConverter.GetBytes(size).CopyTo(request, 4);
        Array.Copy(path, 0, request, 8, 12);
        return request;
    }

    private static Input Button(uint flags) => new() { Kind = 0, Flags = flags };

    private static bool Send(params Input[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)]
        public uint Kind;
        [FieldOffset(8)]
        public int X;
        [FieldOffset(12)]
        public int Y;
        [FieldOffset(20)]
        public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)]
        public ushort Size;
        [FieldOffset(72)]
        public uint Fields;
        [FieldOffset(172)]
        public int Width;
        [FieldOffset(176)]
        public int Height;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointNative point);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PointNative point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint which);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder text, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? device, int index, ref DevMode mode);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsW")]
    private static extern int ChangeDisplaySettings(ref DevMode mode, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint paths,
        [In, Out] byte[] path,
        ref uint modes,
        [In, Out] byte[] mode,
        nint topology);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo([In] byte[] request);
}
