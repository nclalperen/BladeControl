namespace BladeControl.Stress.Gpu;

/// <summary>Feeds the card with short pieces of work for as long as that is allowed.</summary>
/// <remarks>
/// It asks for the permission before every piece and never has more than two pieces out, so what is
/// on the card when the permission ends is all that still comes.
/// </remarks>
/// <param name="rest">
/// Sleeps for this long, or shorter when something new was allowed or the load has to end.
/// </param>
/// <param name="pieceFinished">Called after every finished piece.</param>
internal sealed class GraphicsLoadLoop(
    IGraphicsDevice device,
    LoadPermission permission,
    TimeProvider clock,
    Action<TimeSpan> rest,
    Action pieceFinished)
{
    /// <summary>One piece that the card works on, and one that waits.</summary>
    internal const int MostPending = 2;

    /// <summary>A card that needs longer than this for one piece is given up.</summary>
    internal static readonly TimeSpan AnswersWithin = TimeSpan.FromSeconds(2);

    /// <summary>
    /// After this time it looks at the permission again, so a new one is in force in time.
    /// </summary>
    internal static readonly TimeSpan LongestRest = TimeSpan.FromMilliseconds(50);

    private readonly Queue<Piece> _pending = new();
    private readonly PieceSizer _sizer = new(device.MostGroups);
    private readonly WorkPace _pace = new();
    private long _lastFinished;
    private int _filled;

    /// <summary>Returns when the load is over and the card has nothing of it left.</summary>
    /// <exception cref="GraphicsLoadException">The card is lost, silent or far too slow.</exception>
    internal void Run()
    {
        while (!permission.IsOver)
        {
            int strength = permission.Strength;

            // Below full strength a rest follows every piece, so there is nothing to queue.
            int most = strength == LoadPermission.FullStrength ? MostPending : 1;
            if (_pending.Count >= most)
            {
                FinishOldest();
            }
            else if (strength == 0)
            {
                _sizer.StartSmall();
                _pace.Forget();
                rest(LongestRest);
            }
            else if (_pace.RestNeeded(strength) is var needed && needed > TimeSpan.Zero)
            {
                long before = clock.GetTimestamp();
                rest(needed < LongestRest ? needed : LongestRest);
                _pace.Rested(clock.GetElapsedTime(before));
            }
            else
            {
                _pace.Begin(strength);
                HandOver();
            }
        }

        while (_pending.Count > 0)
        {
            FinishOldest();
        }
    }

    private void HandOver()
    {
        var piece = new Piece(clock.GetTimestamp(), _filled < device.FillPieces ? 0 : _sizer.Groups);
        if (piece.Groups == 0)
        {
            device.Fill(_filled++);
        }
        else
        {
            device.Work(piece.Groups);
        }

        _pending.Enqueue(piece);
    }

    private void FinishOldest()
    {
        bool answered = device.WaitForOldest(AnswersWithin);

        // A lost card also ends the wait, so an answer alone does not mean that the work was done.
        if (device.WhyLost() is { } reason)
        {
            throw new GraphicsLoadException(reason);
        }

        if (!answered)
        {
            throw new GraphicsCardSilentException();
        }

        Piece piece = _pending.Dequeue();
        long now = clock.GetTimestamp();

        // The second piece in the queue begins when the first one ends.
        TimeSpan took = clock.GetElapsedTime(Math.Max(piece.HandedOver, _lastFinished), now);
        _lastFinished = now;
        _pace.Worked(took);
        pieceFinished();
        if (piece.Groups > 0)
        {
            _sizer.Finished(piece.Groups, took);
        }
    }

    /// <param name="Groups">How large it is, or 0 when it fills memory.</param>
    private readonly record struct Piece(long HandedOver, int Groups);
}
