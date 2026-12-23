namespace BladeControl.Service;

/// <summary>Puts what Windows says about sleep and the screen into words for the event list.</summary>
public sealed class PowerNotices
{
    internal const string ServiceMessage = "service message";
    internal const string Callback = "callback";

    internal void Attach(Action<string> listener)
    {
    }

    internal void Detach()
    {
    }

    internal void Message(uint message, string way)
    {
    }

    internal void Screen(uint state, string way)
    {
    }
}
