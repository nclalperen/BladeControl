namespace BladeControl.Stress.Gpu;

/// <summary>Load on the NVIDIA graphics card, with a small program of our own.</summary>
/// <remarks>
/// <para>It knows nothing about heat: whoever allows it watches the temperature. A card that is
/// lost or does not answer ends it with a <see cref="StressLoadReport.Fault"/>, and it never tries
/// again.</para>
/// <para>A call into the driver that hangs has no time limit, and the load cannot report it. So the
/// guard has to act on the signs itself: <see cref="StressLoadReport.SinceLastWork"/> grows although
/// load is allowed, or stays null and does not grow when opening the card hangs, and
/// <see cref="WaitUntilGone"/> stays false after a stop. Then only the end of the program
/// helps.</para>
/// </remarks>
public sealed class GraphicsStressLoad : IStressLoad
{
    // Work that the card may still have cannot be taken back, and giving its memory free could
    // wait for ever. So it stays until the program ends.
    private static IGraphicsDevice? _leftOnCard;

    private readonly IGraphicsCards _cards;
    private readonly GraphicsCardId _watched;
    private readonly TimeProvider _clock;
    private readonly LoadPermission _permission;
    private readonly object _news = new();

    // Never disposed: it holds nothing of Windows as long as nobody asks for its handle.
    private readonly ManualResetEventSlim _ended = new();

    private volatile bool _isStarted;
    private volatile string? _fault;
    private volatile bool _isWorkLeft;
    private long _workDone;
    private long _lastWorkAt;

    /// <param name="watched">
    /// The card whose temperature is read while the load runs. No other card gets the load.
    /// </param>
    public GraphicsStressLoad(GraphicsCardId watched)
        : this(new WindowsGraphicsCards(), watched, TimeProvider.System)
    {
    }

    internal GraphicsStressLoad(IGraphicsCards cards, GraphicsCardId watched, TimeProvider clock)
    {
        _cards = cards;
        _watched = watched;
        _clock = clock;
        _permission = new LoadPermission(clock);
    }

    /// <inheritdoc/>
    public StressLoadReport Report
    {
        get
        {
            // The time is written before the number, so a number above 0 has a time.
            long done = Interlocked.Read(ref _workDone);
            TimeSpan? since = done > 0
                ? _clock.GetElapsedTime(Interlocked.Read(ref _lastWorkAt))
                : null;
            return new StressLoadReport(since, done, _fault);
        }
    }

    /// <inheritdoc/>
    public string? WhyNotPossible()
    {
        try
        {
            _ = Choose(out string? reason);
            return reason;
        }
        catch (GraphicsLoadException exception)
        {
            return exception.Message;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Returns at once. Waking the card can take seconds and happens on the load's own thread; if it
    /// fails, the report carries the fault.
    /// </remarks>
    public void Start(TimeSpan deadline)
    {
        _permission.Start(deadline);

        // Normal priority: it only hands over work and sleeps.
        var thread = new Thread(Run) { IsBackground = true, Name = "Graphics card load" };

        // Before the thread runs, so that nobody hears in between that the load is gone.
        _isStarted = true;
        try
        {
            thread.Start();
        }
        catch
        {
            _ended.Set();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Allow(int strength)
    {
        _permission.Allow(strength);
        Wake();
    }

    /// <inheritdoc/>
    public void RequestStop()
    {
        _permission.RequestStop();
        Wake();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Stays false when work may still be on the card, for example because it does not answer. Only
    /// the end of the program can take that away.
    /// </remarks>
    public bool WaitUntilGone(TimeSpan atMost) =>
        !_isStarted || (_ended.Wait(atMost) && !_isWorkLeft);

    /// <summary>Asks the load to end, without waiting for it.</summary>
    public void Dispose() => RequestStop();

    private GraphicsAdapter? Choose(out string? reason)
    {
        reason = _cards.WhyNotPossible();
        return reason is null
            ? GraphicsAdapterPicker.Pick(_cards.List(), _watched, out reason)
            : null;
    }

    private void Run()
    {
        try
        {
            Work();
        }
        finally
        {
            _ended.Set();
        }
    }

    private void Work()
    {
        IGraphicsDevice? device = null;
        try
        {
            if (_permission.IsOver)
            {
                return;
            }

            GraphicsAdapter adapter = Choose(out string? reason)
                ?? throw new GraphicsLoadException(reason!);
            device = _cards.Open(adapter);
            new GraphicsLoadLoop(device, _permission, _clock, Rest, PieceFinished).Run();
        }
        catch (GraphicsWorkLeftException exception)
        {
            _leftOnCard = device;
            _isWorkLeft = true;
            Fail(exception);
        }
        catch (Exception exception)
        {
            // Nothing may leave this thread, because that would end the whole program.
            Fail(exception);
        }

        if (!_isWorkLeft)
        {
            GiveBack(device);
        }
    }

    private void GiveBack(IGraphicsDevice? device)
    {
        try
        {
            device?.Dispose();
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private void Fail(Exception exception)
    {
        _fault ??= GraphicsLoadException.Describe(exception);
        _permission.RequestStop();
    }

    private void PieceFinished()
    {
        Interlocked.Exchange(ref _lastWorkAt, _clock.GetTimestamp());
        Interlocked.Increment(ref _workDone);
    }

    private void Rest(TimeSpan time)
    {
        // Less than a millisecond would not sleep at all.
        int milliseconds = Math.Max(1, (int)Math.Ceiling(time.TotalMilliseconds));
        lock (_news)
        {
            if (!_permission.IsOver)
            {
                Monitor.Wait(_news, milliseconds);
            }
        }
    }

    private void Wake()
    {
        lock (_news)
        {
            Monitor.PulseAll(_news);
        }
    }
}
