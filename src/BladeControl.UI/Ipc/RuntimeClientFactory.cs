namespace BladeControl.UI.Ipc;

public sealed record RuntimeClientSelection(IRuntimeUiClient Client, bool IsDesignPreview);

/// <summary>
/// Composition-root policy for the runtime channel. A production launch always receives
/// the named-pipe implementation; synthetic data is available only through the explicit
/// <c>--design</c> development switch. With <c>--emergency</c> beside it, that data turns into
/// an emergency after ten seconds; without <c>--design</c> the word does nothing.
/// </summary>
public static class RuntimeClientFactory
{
    public static bool IsDesignPreview(IEnumerable<string> arguments) =>
        arguments.Contains("--design", StringComparer.OrdinalIgnoreCase);

    public static RuntimeClientSelection Create(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string[] words = arguments.ToArray();
        bool designPreview = IsDesignPreview(words);
        bool emergency = words.Contains("--emergency", StringComparer.OrdinalIgnoreCase);

        IRuntimeUiClient client = designPreview
            ? new FakeRuntimeUiClient
            {
                SimulateDrift = true,
                EmergencyAfter = emergency ? TimeSpan.FromSeconds(10) : null
            }
            : new NamedPipeRuntimeUiClient();

        if (!designPreview && !client.IsLiveRuntimeChannel)
        {
            (client as IDisposable)?.Dispose();
            throw new InvalidOperationException(
                "A production BladeControl UI launch requires the live Runtime Core IPC channel.");
        }

        return new RuntimeClientSelection(client, designPreview);
    }
}
