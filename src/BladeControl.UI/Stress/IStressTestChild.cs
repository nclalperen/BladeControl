namespace BladeControl.UI.Stress;

/// <summary>
/// The process that makes the load, as far as the app has to know it. One object is one process.
/// </summary>
/// <remarks>It makes no load before <see cref="StressGo"/>. Dispose ends it, whatever it does.</remarks>
public interface IStressTestChild : IDisposable
{
    /// <summary>
    /// What it says, in order and on the window's thread. It may come from within
    /// <see cref="TryBegin"/> or <see cref="Send"/>.
    /// </summary>
    event Action<StressMessage>? Received;

    /// <summary>Raised once: the process is gone for certain, and no message follows.</summary>
    event Action? Gone;

    /// <summary>
    /// Why the program was missing, broken or gone, as far as that is known. For Diagnostics. Never the
    /// sentence that is shown.
    /// </summary>
    string? WhyGone => null;

    /// <returns>False when the program is missing.</returns>
    bool TryBegin();

    /// <summary>Returns at once and never throws, also when the process is gone.</summary>
    void Send(StressOrder order);

    /// <summary>
    /// Ends the process, and the load with it, without asking. <see cref="Gone"/> follows, perhaps from
    /// within this call.
    /// </summary>
    void Kill();
}
