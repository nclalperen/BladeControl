namespace BladeControl.Stress.Gpu;

/// <summary>The graphics cards of this machine.</summary>
internal interface IGraphicsCards
{
    /// <summary>
    /// Why no card can be used here, whichever cards there are, as a sentence for the user, or null.
    /// </summary>
    string? WhyNotPossible();

    /// <summary>Lists the cards without opening one.</summary>
    IReadOnlyList<GraphicsAdapter> List();

    /// <summary>Makes a card ready to work. It gets no work yet.</summary>
    IGraphicsDevice Open(GraphicsAdapter adapter);
}

/// <summary>A card that is ready to work. Belongs to the thread that opened it.</summary>
/// <remarks>
/// Work that was handed over cannot be taken back. So a piece is short, and
/// <see cref="GraphicsLoadLoop.MostPending"/> is the most that the card ever has.
/// </remarks>
internal interface IGraphicsDevice : IDisposable
{
    /// <summary>How many pieces it takes to fill the memory that the work reads.</summary>
    int FillPieces { get; }

    /// <summary>The largest piece of work, in groups of 64 threads.</summary>
    int MostGroups { get; }

    /// <summary>Hands over one part of filling the memory, counted from 0.</summary>
    void Fill(int piece);

    /// <summary>Hands over one piece of work.</summary>
    /// <exception cref="GraphicsWorkLeftException">
    /// It may be on the card, but nobody can find out when it is finished.
    /// </exception>
    void Work(int groups);

    /// <summary>
    /// Sleeps until the oldest piece that was handed over is finished or the card is lost. False
    /// when neither happened in time.
    /// </summary>
    bool WaitForOldest(TimeSpan atMost);

    /// <summary>Why the card is lost, as a sentence for the user, or null when it is not.</summary>
    string? WhyLost();
}
