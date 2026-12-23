namespace BladeControl.UI.Screenshots;

/// <summary>
/// The only time there is in the pictures. It stands still between two steps, however long the build
/// machine takes for one, and begins at the same moment in every state and every run.
/// </summary>
internal static class ToolClock
{
    public static DateTimeOffset Start { get; } = new(2026, 3, 2, 14, 30, 0, TimeSpan.Zero);

    public static DateTimeOffset Now { get; private set; } = Start;

    public static void Restart() => Now = Start;

    public static void Advance(TimeSpan time) => Now += time;
}
