using BladeControl.Stress.Gpu;

namespace BladeControl.Stress;

/// <summary>What a test needs of the graphics card, or a stand-in for it.</summary>
internal interface IGraphicsPart
{
    /// <summary>
    /// Whether Windows resets a card that hangs. Everything but <see cref="GraphicsRescueState.On"/>
    /// refuses load on it.
    /// </summary>
    GraphicsRescueState Rescue { get; }

    /// <summary>
    /// Why there can be no load on this graphics card, or null when there can be. Makes none.
    /// </summary>
    string? WhyNoCard();

    /// <summary>
    /// Makes the load for the card that <see cref="WhyNoCard"/> found, ready to be started by the
    /// guard.
    /// </summary>
    IStressLoad CreateLoad();

    /// <summary>The guard's own look at the temperature of the same card.</summary>
    IGpuThermometer CreateThermometer();
}

/// <summary>The one place where the load on the graphics card and the test meet.</summary>
internal sealed class GraphicsJoin : IGraphicsPart
{
    /// <summary>A driver that hangs must not keep the child from saying who it is.</summary>
    private static readonly TimeSpan CardFoundWithin = TimeSpan.FromSeconds(4);

    private NvidiaCard? _card;

    public GraphicsRescueState Rescue { get; } = WindowsGraphicsRescue.Read();

    /// <summary>In the words of the guard: null is not known, and refuses.</summary>
    internal static bool? IsOff(GraphicsRescueState rescue) => rescue switch
    {
        GraphicsRescueState.On => false,
        GraphicsRescueState.Off => true,
        _ => null
    };

    public string? WhyNoCard()
    {
        Task<(NvidiaCard? Card, string? WhyNot)> look = Task.Run(Look);
        if (!look.Wait(CardFoundWithin))
        {
            return "The driver of the graphics card does not answer.";
        }

        _card = look.Result.Card;
        return look.Result.WhyNot;
    }

    /// <remarks>The load asks for the rescue once more by itself, before it opens the card.</remarks>
    public IStressLoad CreateLoad() => new GraphicsStressLoad(Card.Id);

    public IGpuThermometer CreateThermometer() => GpuThermometer.Start(Card.ReadCelsius);

    private NvidiaCard Card =>
        _card ?? throw new InvalidOperationException("There is no card for the load.");

    private static (NvidiaCard? Card, string? WhyNot) Look()
    {
        try
        {
            NvidiaCard card = NvidiaCard.Find();
            using var load = new GraphicsStressLoad(card.Id);
            return load.WhyNotPossible() is { } whyNot ? (null, whyNot) : (card, null);
        }
        catch (GraphicsLoadException exception)
        {
            return (null, exception.Message);
        }
    }
}
