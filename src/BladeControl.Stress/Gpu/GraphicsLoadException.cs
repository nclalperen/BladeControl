namespace BladeControl.Stress.Gpu;

/// <summary>The graphics card load cannot go on. The message is a sentence for the user.</summary>
internal class GraphicsLoadException(string sentence) : Exception(sentence);

/// <summary>
/// The card did not finish a piece of work in time, so the work may still be on it.
/// </summary>
internal sealed class GraphicsCardSilentException()
    : GraphicsLoadException("The graphics card does not answer. The test has ended.");
