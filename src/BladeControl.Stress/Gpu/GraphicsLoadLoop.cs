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

    /// <summary>
    /// After this time without work the card may have slowed down, so the pieces begin small again.
    /// </summary>
    internal static readonly TimeSpan StaysFast = TimeSpan.FromMilliseconds(100);

    private readonly Queue<Piece> _pending = new();
    private readonly PieceSizer _sizer = new(device.MostGroups);
    private readonly WorkPace _pace = new();
    private long _lastFinished;
    private int _filled;

    /// <summary>Returns when the load is over and the card has nothing of it left.</summary>
    /// <exception cref="GraphicsWorkLeftException">
    /// It cannot go on, and the card may still have work of it.
    /// </exception>
    /// <exception cref="GraphicsLoadException">
    /// It cannot go on, and the card has nothing of it left.
    /// </exception>
    internal void Run()
    {
        try
        {
            Feed();
        }
        catch (Exception exception) when (exception is not GraphicsWorkLeftException)
        {
            if (!IsRestFinished())
            {
                throw new GraphicsWorkLeftException(GraphicsLoadException.Describe(exception));
            }

            throw;
        }
    }

    private void Feed()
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

    /// <summary>
    /// After a fault: waits for what the card still has, all in all as long as for one piece.
    /// </summary>
    private bool IsRestFinished()
    {
        try
        {
            long began = clock.GetTimestamp();
            while (_pending.Count > 0)
            {
                TimeSpan left = AnswersWithin - clock.GetElapsedTime(began);
                if (!device.WaitForOldest(left > TimeSpan.Zero ? left : TimeSpan.Zero))
                {
                    return false;
                }

                _ = _pending.Dequeue();
            }

            return true;
        }
        catch (Exception)
        {
            // Whoever cannot even ask does not know that nothing is left.
            return false;
        }
    }

    private void HandOver()
    {
        if (_pending.Count == 0 && clock.GetElapsedTime(_lastFinished) > StaysFast)
        {
            _sizer.StartSmall();
        }

        var piece = new Piece(
            clock.GetTimestamp(),
            _filled < device.FillPieces ? 0 : _sizer.Groups,
            _sizer.Shrinks);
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
        bool wasDone = device.WaitForOldest(TimeSpan.Zero);
        bool answered = wasDone || device.WaitForOldest(AnswersWithin);
        Piece piece = answered ? _pending.Dequeue() : default;

        // A lost card also ends the wait, so an answer alone does not mean that the work was done.
        if (device.WhyLost() is { } reason)
        {
            throw new GraphicsLoadException(reason);
        }

        if (!answered)
        {
            throw new GraphicsWorkLeftException(GraphicsWorkLeftException.NoAnswer);
        }

        long now = clock.GetTimestamp();

        // The second piece in the queue begins when the first one ends.
        TimeSpan took = clock.GetElapsedTime(Math.Max(piece.HandedOver, _lastFinished), now);
        _lastFinished = now;
        _pace.Worked(took);
        pieceFinished();
        if (piece.Groups > 0)
        {
            // When it was done before anybody looked, this thread came late, and the time since the
            // piece before says nothing. It cannot have taken longer than since it was handed over.
            _sizer.Finished(
                piece.Groups,
                wasDone ? clock.GetElapsedTime(piece.HandedOver, now) : took,
                isOld: piece.Shrinks != _sizer.Shrinks);
        }
    }

    /// <param name="Groups">How large it is, or 0 when it fills memory.</param>
    /// <param name="Shrinks">How often the pieces had become smaller when it was handed over.</param>
    private readonly record struct Piece(long HandedOver, int Groups, int Shrinks);
}
