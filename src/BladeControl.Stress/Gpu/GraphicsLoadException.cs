namespace BladeControl.Stress.Gpu;

/// <summary>The graphics card load cannot go on. The message is a sentence for the user.</summary>
internal class GraphicsLoadException(string sentence) : Exception(sentence)
{
    /// <summary>Whatever went wrong, as a sentence for the user.</summary>
    internal static string Describe(Exception exception) =>
        exception is GraphicsLoadException
            ? exception.Message
            : $"The graphics card load failed: {exception.Message}";
}

/// <summary>
/// The load cannot go on, and work of it may still be on the card. Only the end of the program can
/// take that away.
/// </summary>
internal sealed class GraphicsWorkLeftException(string sentence) : GraphicsLoadException(sentence)
{
    internal const string NoAnswer = "The graphics card does not answer. The test has ended.";
}
