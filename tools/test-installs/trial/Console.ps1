# Looks at the window of another program and can type into it. Runs as a program of its own,
# because a program has only one console.
param([int]$Id, [string]$Text, [string]$Out)
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class Con {
  [DllImport("kernel32.dll")] public static extern bool FreeConsole();
  [DllImport("kernel32.dll")] public static extern bool AttachConsole(int id);
  [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr w);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr w, uint m, IntPtr a, IntPtr b);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr w, System.Text.StringBuilder t, int n);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CreateFileW(string n, uint a, uint s, IntPtr x, uint h, uint f, IntPtr t);
  [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h, out uint m);
  [StructLayout(LayoutKind.Explicit, Size=20)] struct Rec {
    [FieldOffset(0)] public short Type; [FieldOffset(4)] public int Down; [FieldOffset(8)] public short Repeat;
    [FieldOffset(10)] public short Key; [FieldOffset(12)] public short Scan; [FieldOffset(14)] public short Char; [FieldOffset(16)] public int State; }
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool WriteConsoleInputW(IntPtr h, Rec[] r, uint n, out uint done);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool ReadConsoleOutputCharacterW(IntPtr h, System.Text.StringBuilder t, uint n, int at, out uint done);
  public static string Line(int row) { System.Text.StringBuilder t = new System.Text.StringBuilder(200); uint d; IntPtr h = CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); return ReadConsoleOutputCharacterW(h, t, 119, row << 16, out d) ? t.ToString().TrimEnd('\0', ' ') : ""; }
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern uint GetConsoleTitleW(System.Text.StringBuilder t, uint n);
  public static string Title() { System.Text.StringBuilder t = new System.Text.StringBuilder(500); GetConsoleTitleW(t, 500); return t.ToString(); }
  static IntPtr In() { return CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }
  public static uint Mode() { uint m; return GetConsoleMode(In(), out m) ? m : 0xFFFFFFFF; }
  public static void Type(string s) { foreach (char c in s) { Rec[] r = new Rec[2]; for (int i = 0; i < 2; i++) { r[i].Type = 1; r[i].Down = 1 - i; r[i].Repeat = 1; r[i].Char = (short)c; r[i].Key = (short)(c == '\r' ? 13 : (int)c); } uint d; WriteConsoleInputW(In(), r, 2, out d); } }
}
'@
[Con]::FreeConsole() | Out-Null
$attached = [Con]::AttachConsole($Id)
$window = [Con]::GetConsoleWindow()
$class = New-Object Text.StringBuilder 200
[Con]::GetClassNameW($window, $class, 200) | Out-Null
$mode = [Con]::Mode()
$screen = @(0..40 | ForEach-Object { [Con]::Line($_) } | Where-Object { $_ })
[IO.File]::WriteAllText($Out, "$attached|$class|$mode|$([Con]::IsWindowVisible($window))|$($screen -join ' / ')|title: $([Con]::Title())")
switch ($Text) {
    '' { }
    'CLICK' { [Con]::PostMessageW($window, 0x201, [IntPtr]1, [IntPtr]0x140014) | Out-Null }   # left button down
    'UNCLICK' { [Con]::PostMessageW($window, 0x202, [IntPtr]0, [IntPtr]0x140014) | Out-Null; [Con]::PostMessageW($window, 0x100, [IntPtr]27, [IntPtr]0) | Out-Null }
    'CLOSE' { [Con]::PostMessageW($window, 0x10, [IntPtr]0, [IntPtr]0) | Out-Null }
    default { [Con]::Type("$Text`r") }
}
