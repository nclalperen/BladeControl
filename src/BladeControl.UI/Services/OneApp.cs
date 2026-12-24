namespace BladeControl.UI.Services;

/// <summary>Not built yet: every start opens one more app.</summary>
public sealed class OneApp : IDisposable
{
    private OneApp()
    {
    }

    public static string? NameFor(IEnumerable<string> arguments) => null;

    public static string Name(string build, int session, string user, bool isAdministrator) => string.Empty;

    public static OneApp? Start(
        string? name,
        Func<CancellationToken, Task<bool>> comeToFront,
        TimeSpan? limit = null,
        TimeSpan? retry = null) => new();

    public void Dispose()
    {
    }
}
