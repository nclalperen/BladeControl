namespace BladeControl.Service;

/// <summary>
/// Puts what Windows says about sleep and the screen into words, and hands it to whoever listens.
/// </summary>
/// <remarks>
/// <para>Windows may speak before the runtime exists and after it is gone. Without a listener a
/// notice is dropped.</para>
/// <para>Nothing thrown by a listener gets out. The callers are Windows and .NET, and an error
/// that reaches either of them ends the service.</para>
/// </remarks>
public sealed class PowerNotices
{
    internal const string ServiceMessage = "service message";
    internal const string Callback = "callback";

    private const uint GoingToSleep = 4;
    private const uint SomebodyIsThere = 7;
    private const uint BatteryOrMains = 10;
    private const uint AwakeAgain = 18;

    private volatile Action<string>? _listener;

    internal void Attach(Action<string> listener) => _listener = listener;

    internal void Detach() => _listener = null;

    /// <summary>One of Windows' power messages, by its number.</summary>
    /// <param name="message">The number.</param>
    /// <param name="way">Which way it came.</param>
    internal void Message(uint message, string way)
    {
        switch (message)
        {
            case GoingToSleep:
                Say($"Windows says the laptop is going to sleep ({message}, {way}).");
                break;
            case AwakeAgain:
                Say($"Windows says the laptop is awake again ({message}, {way}).");
                break;
            case SomebodyIsThere:
                Say($"Windows says somebody is at the laptop ({message}, {way}).");
                break;
            case BatteryOrMains:
                // Comes with every change of the battery and would fill the list.
                break;
            default:
                Say($"Windows sent the power message {message} ({way}).");
                break;
        }
    }

    internal void Screen(uint state, string way) => Say(state switch
    {
        0 => $"Windows says the screen is off ({way}).",
        1 => $"Windows says the screen is on ({way}).",
        2 => $"Windows says the screen is dimmed ({way}).",
        _ => $"Windows sent the screen state {state} ({way})."
    });

    internal void Say(string line)
    {
        try
        {
            _listener?.Invoke(line);
        }
        catch
        {
            // A line that is missing is better than a service that is gone.
        }
    }
}
