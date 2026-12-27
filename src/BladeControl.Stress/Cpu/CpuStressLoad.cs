namespace BladeControl.Stress.Cpu;

/// <summary>Load on the processor: one thread on every physical core.</summary>
/// <remarks>
/// <para>Every thread asks for the permission itself before every block of about half a
/// millisecond, and ends by itself at the deadline. No thread has to be told by another.</para>
/// <para>The threads have the lowest priority, so that the service gets its turn at once when it
/// reads the temperatures on a busy core. No block is calculated before every thread has read its
/// priority back.</para>
/// <para>The first wrong result or error in a thread ends them all.</para>
/// </remarks>
public sealed class CpuStressLoad : IStressLoad
{
    private const string UnknownCores = "Windows does not say which cores this processor has.";

    private readonly ICpuPlatform _platform;
    private readonly ICpuWork _work;
    private readonly TimeProvider _clock;
    private readonly LoadPermission _permission;

    // Never disposed: a stop may come from another thread at any time, also after Dispose. The
    // garbage collector closes them.
    private readonly ManualResetEvent _stop = new(false);
    private readonly ManualResetEvent _gone = new(true);

    private volatile Worker[] _workers = [];
    private volatile string? _fault;
    private long _origin;
    private int _alive;
    private int _notReady;

    public CpuStressLoad()
        : this(new WindowsCpuPlatform(), CpuWork.ForThisProcessor(), TimeProvider.System)
    {
    }

    internal CpuStressLoad(ICpuPlatform platform, ICpuWork work, TimeProvider clock)
    {
        _platform = platform;
        _work = work;
        _clock = clock;
        _permission = new LoadPermission(clock);
    }

    public StressLoadReport Report
    {
        get
        {
            long done = 0;
            TimeSpan? sinceLast = null;
            foreach (Worker worker in _workers)
            {
                long ofThisOne = Volatile.Read(ref worker.BlocksDone);
                if (ofThisOne == 0)
                {
                    continue;
                }

                done += ofThisOne;
                TimeSpan since = _clock.GetElapsedTime(Volatile.Read(ref worker.LastBlockAt));
                if (sinceLast is null || since < sinceLast)
                {
                    sinceLast = since;
                }
            }

            return new StressLoadReport(sinceLast, done, _fault);
        }
    }

    public string? WhyNotPossible() => FindPlaces() is null ? UnknownCores : null;

    public void Start(TimeSpan deadline)
    {
        _permission.Start(deadline);
        _origin = _clock.GetTimestamp();
        if (_permission.IsOver)
        {
            return;
        }

        if (FindPlaces() is not { } places)
        {
            Fail(UnknownCores);
            return;
        }

        if (!_platform.KeepFullSpeed())
        {
            Fail("Windows did not switch off its power saving for the processor load.");
            return;
        }

        Worker[] workers = [.. places.Select(place => new Worker(place))];
        _alive = workers.Length;
        _notReady = workers.Length;
        _ = _gone.Reset();
        _workers = workers;
        foreach (Worker worker in workers)
        {
            var thread = new Thread(() => Run(worker))
            {
                IsBackground = true,
                Name = "BladeControl processor load",
                Priority = ThreadPriority.Lowest
            };
            try
            {
                thread.Start();
            }
            catch (Exception exception)
            {
                Fail(exception);
                Leave();
            }
        }
    }

    public void Allow(int strength) => _permission.Allow(strength);

    public void RequestStop()
    {
        _permission.RequestStop();
        _ = _stop.Set();
    }

    public bool WaitUntilGone(TimeSpan atMost) => _gone.WaitOne(atMost);

    /// <summary>Tells the load to end, and does not wait for it.</summary>
    public void Dispose() => RequestStop();

    private IReadOnlyList<CpuPlace>? FindPlaces() =>
        _platform.ReadCores() is { } cores ? CpuPlaces.Choose(cores) : null;

    private void Run(Worker worker)
    {
        try
        {
            _platform.LowerPriority();
            if (!_platform.HasLowestPriority())
            {
                Fail("Windows did not give the processor load the lowest priority.");
                return;
            }

            if (!_platform.Pin(worker.Place))
            {
                Fail("Windows did not give the processor load its place on a core.");
                return;
            }

            using ICpuPause pause = _platform.CreatePause(_stop);
            _ = Interlocked.Decrement(ref _notReady);
            Work(worker, pause);
        }
        catch (Exception exception)
        {
            // Out of a thread it would end the whole process without a word.
            Fail(exception);
        }
        finally
        {
            Leave();
        }
    }

    // Creates nothing, so that the garbage collector has no reason to stop the threads.
    private void Work(Worker worker, ICpuPause pause)
    {
        while (!_permission.IsOver)
        {
            // As long as one thread is not ready, none may work.
            int strength = Volatile.Read(ref _notReady) == 0 ? _permission.Strength : 0;
            TimeSpan wait = CpuRounds.PauseAt(
                _clock.GetElapsedTime(_origin), worker.Place.Shift, strength);
            if (wait > TimeSpan.Zero)
            {
                pause.Wait(wait);
                continue;
            }

            if (_work.Run() != _work.Expected)
            {
                Fail("The processor calculated a wrong result under load.");
                return;
            }

            // In this order, so that whoever sees the first block also sees its time.
            Volatile.Write(ref worker.LastBlockAt, _clock.GetTimestamp());
            Volatile.Write(ref worker.BlocksDone, worker.BlocksDone + 1);
        }
    }

    // Stops first: finding the words must not hold that up.
    private void Fail(Exception exception)
    {
        RequestStop();
        Fail($"The processor load ended because of an error: {exception.Message}");
    }

    private void Fail(string fault)
    {
        RequestStop();
        _ = Interlocked.CompareExchange(ref _fault, fault, null);
    }

    private void Leave()
    {
        if (Interlocked.Decrement(ref _alive) == 0)
        {
            _ = _gone.Set();
        }
    }

    /// <summary>What one thread is given and what it has done. Only that thread writes.</summary>
    private sealed class Worker(CpuPlace place)
    {
        internal long BlocksDone;
        internal long LastBlockAt;

        internal CpuPlace Place { get; } = place;
    }
}
