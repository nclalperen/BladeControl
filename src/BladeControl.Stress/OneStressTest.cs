namespace BladeControl.Stress;

/// <summary>One test at a time on the laptop, over all signed-in users.</summary>
/// <remarks>
/// <para>That the named object exists is the whole sign. Windows removes it with its last handle,
/// so a test whose process dies leaves nothing behind.</para>
/// <para>Whatever keeps this process from making the object counts as a running test: another
/// user's object may not be opened, and that is just such a test.</para>
/// </remarks>
public sealed class OneStressTest : IOneStressTest
{
    private const string EveryUsersName = @"Global\BladeControl.StressTest";

    private readonly string _name;

    public OneStressTest()
        : this(EveryUsersName)
    {
    }

    internal OneStressTest(string name)
    {
        _name = name;
    }

    /// <inheritdoc/>
    public IDisposable? TryTake()
    {
        try
        {
            var sign = new Semaphore(1, 1, _name, out bool isNew);
            if (isNew)
            {
                return sign;
            }

            sign.Dispose();
            return null;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or
            IOException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
    }
}
