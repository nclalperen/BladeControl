using System.ComponentModel;
using System.Diagnostics;

namespace BladeControl.Stress;

/// <summary>What came of a child process.</summary>
/// <param name="Refused">Why the test did not start, or null.</param>
/// <param name="Ended">How it ended, or null when it did not start.</param>
/// <param name="IsGone">
/// Whether Windows confirmed that the process is gone. Only then there is surely no load any more.
/// </param>
public sealed record StressOutcome(StressRefused? Refused, StressEnded? Ended, bool IsGone);

/// <summary>One child process from the owner's side, or a stand-in for it.</summary>
public interface IStressRun : IDisposable
{
    /// <summary>What the child said first, or null when it never did or is of another version.</summary>
    Task<StressHello?> Hello { get; }

    /// <summary>The newest the child said about a running test, or null.</summary>
    StressState? Latest { get; }

    /// <summary>What came of it. Never fails.</summary>
    Task<StressOutcome> Result { get; }

    /// <summary>Orders the test. Only once, and only after <see cref="Hello"/>.</summary>
    void Go(StressRequest request, bool dryRun);

    /// <summary>
    /// To be called twice a second until <see cref="Result"/> is there, by the thread whose
    /// hanging has to end the test. Also ends a child that has fallen silent.
    /// </summary>
    void Beat();

    /// <summary>
    /// Tells the child to end. Without an answer it is ended after three seconds, and
    /// <see cref="Result"/> comes two seconds later at the latest.
    /// </summary>
    void Stop(StressStopRequest why);
}

/// <summary>Starts the child process, talks to it and sees to its end.</summary>
/// <remarks>
/// <para>The child is in a job that ends with this process before it can hear an order. Nothing
/// here waits for the child, except <see cref="Dispose"/> for a moment.</para>
/// <para>For the app too: it may not reference this library, and takes this file with
/// StressLines.cs, StressMessages.cs, StressWords.cs and KillOnCloseJob.cs.</para>
/// </remarks>
public sealed class StressOwner : IStressRun
{
    /// <summary>A new process on a busy laptop needs its time.</summary>
    internal static readonly TimeSpan HelloWithin = TimeSpan.FromSeconds(10);

    /// <summary>The child promises 8 seconds.</summary>
    internal static readonly TimeSpan FirstWordWithin = TimeSpan.FromSeconds(10);

    internal static readonly TimeSpan LongestQuiet = TimeSpan.FromSeconds(3);

    /// <summary>For so long a process may need to be gone after its last word or its end.</summary>
    internal static readonly TimeSpan GoneWithin = TimeSpan.FromSeconds(2);

    /// <summary>Longer between two beats, and this process itself stood still.</summary>
    private static readonly TimeSpan LongestBetweenBeats = TimeSpan.FromSeconds(1.5);

    private readonly object _sync = new();
    private readonly object _writing = new();
    private readonly TimeProvider _clock;
    private readonly string _version;
    private readonly TaskCompletionSource<StressHello?> _hello =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<StressOutcome> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Process? _process;
    private KillOnCloseJob? _job;
    private Thread? _listener;
    private Step _step;
    private long _since;
    private long _beatAt;
    private long? _wentAt;
    private volatile StressState? _latest;
    private volatile string? _lastError;
    private int _highestStrength;
    private double? _cpuHighest;
    private double? _gpuHighest;
    private StressRefused? _refused;
    private StressEnded? _ended;
    private string? _lost;

    private StressOwner(string version, TimeProvider clock)
    {
        _version = version;
        _clock = clock;
        _since = clock.GetTimestamp();
        _beatAt = _since;
    }

    private enum Step
    {
        /// <summary>Waits for its first word.</summary>
        Greeting,
        Ready,

        /// <summary>Ordered, and nothing heard since.</summary>
        Ordered,
        Running,
        Stopping,

        /// <summary>It said its last word.</summary>
        Said,

        /// <summary>Ended by this side.</summary>
        Killed
    }

    public Task<StressHello?> Hello => _hello.Task;

    public StressState? Latest => _latest;

    public Task<StressOutcome> Result => _result.Task;

    internal int? ProcessId { get; private set; }

    /// <summary>
    /// Starts the child, hidden. When that is not possible, <see cref="Result"/> says so.
    /// </summary>
    /// <param name="program">The full path of the program.</param>
    /// <param name="arguments">What makes it the child.</param>
    /// <param name="ownVersion">The owner's build, commit included. The child has to be the same.</param>
    public static StressOwner Start(
        string program,
        IEnumerable<string> arguments,
        string ownVersion)
    {
        var owner = new StressOwner(ownVersion, TimeProvider.System);
        try
        {
            owner.StartProcess(program, arguments);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
            InvalidOperationException or UnauthorizedAccessException)
        {
            owner._refused = new StressRefused(StressRefusal.ProgramMissing, exception.Message);
            owner.EndProcess();
            owner.Complete(owner.WaitUntilGone());
        }

        return owner;
    }

    public void Go(StressRequest request, bool dryRun)
    {
        lock (_sync)
        {
            if (_step != Step.Ready)
            {
                throw new InvalidOperationException("The child does not wait for an order.");
            }

            _step = Step.Ordered;
            _since = _clock.GetTimestamp();
            _wentAt = _since;
        }

        Send(StressLines.Go(request, dryRun));
    }

    public void Beat()
    {
        bool isTooLate;
        bool isExpected;
        lock (_sync)
        {
            if (_result.Task.IsCompleted)
            {
                return;
            }

            long now = _clock.GetTimestamp();
            if (_clock.GetElapsedTime(_beatAt, now) > LongestBetweenBeats)
            {
                // After a sleep the child had no chance to say anything either.
                _since = now;
            }

            _beatAt = now;
            isExpected = _step is Step.Ordered or Step.Running or Step.Stopping;
            isTooLate = LongestIn(_step) is { } longest &&
                _clock.GetElapsedTime(_since, now) >= longest;
            if (isTooLate && _step == Step.Killed)
            {
                Complete(isGone: false);
                return;
            }

            if (isTooLate)
            {
                _lost ??= $"The process of the test was silent for too long ({_step}).";
                _step = Step.Killed;
                _since = now;
            }
        }

        if (isTooLate)
        {
            EndProcess();
        }
        else if (isExpected)
        {
            Send(StressLines.Beat());
        }
    }

    public void Stop(StressStopRequest why)
    {
        lock (_sync)
        {
            if (_step is not (Step.Ordered or Step.Running))
            {
                return;
            }

            _step = Step.Stopping;
            _since = _clock.GetTimestamp();
        }

        Send(StressLines.Stop(why));
    }

    /// <summary>Ends the child if it is still there.</summary>
    public void Dispose()
    {
        EndProcess();
        _ = _listener?.Join(GoneWithin);
        _job?.Dispose();
        _process?.Dispose();
    }

    private static TimeSpan? LongestIn(Step step) => step switch
    {
        Step.Greeting => HelloWithin,
        Step.Ordered => FirstWordWithin,
        Step.Running or Step.Stopping => LongestQuiet,
        Step.Said or Step.Killed => GoneWithin,
        _ => null
    };

    private static double? Higher(double? first, double? second) =>
        first is null || second > first ? second : first;

    private void StartProcess(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = StressLines.Encoding,
            StandardOutputEncoding = StressLines.Encoding
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Until the child is in the job it has no order, and it ends by itself when its input
        // closes. So it never makes load outside the job.
        _job = new KillOnCloseJob();
        _process = Process.Start(start) ??
            throw new InvalidOperationException("Windows started no process.");
        _job.Add(_process);
        ProcessId = _process.Id;
        _process.ErrorDataReceived += (_, line) => _lastError = line.Data ?? _lastError;
        _process.BeginErrorReadLine();
        _listener = new Thread(Listen) { IsBackground = true, Name = "BladeControl stress test" };
        _listener.Start();
    }

    private void Listen()
    {
        bool isGone = false;
        try
        {
            StreamReader output = _process!.StandardOutput;
            while (StressLines.ReadLine(output) is { } line && Take(StressLines.ReadChild(line)))
            {
            }
        }
        catch (Exception exception)
        {
            // Out of the thread it would end this process.
            _lastError = exception.Message;
        }

        try
        {
            bool endsByItself;
            lock (_sync)
            {
                endsByItself = _step == Step.Said;
            }

            isGone = endsByItself && WaitUntilGone();
            if (!isGone)
            {
                EndProcess();
                isGone = WaitUntilGone();
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // Nobody can say then that it is gone.
        }

        Complete(isGone);
    }

    private bool WaitUntilGone() => _process is null || _process.WaitForExit(GoneWithin);

    /// <summary>Takes in one line, and says whether to go on.</summary>
    private bool Take(ChildWord? word)
    {
        lock (_sync)
        {
            if (_step == Step.Greeting)
            {
                return TakeHello(word);
            }

            if (_step == Step.Said)
            {
                return false;
            }

            switch (word)
            {
                case ChildWord.State state when _step != Step.Ready:
                    TakeState(state.Said);
                    return true;
                case ChildWord.Refused refused:
                    _refused = refused.Said;
                    break;
                case ChildWord.Ended ended:
                    _ended = ended.Said;
                    break;
                default:
                    _lost ??= "A line of the test's process was not understood.";
                    return false;
            }

            if (_step != Step.Killed)
            {
                _step = Step.Said;
                _since = _clock.GetTimestamp();
            }

            return true;
        }
    }

    private bool TakeHello(ChildWord? word)
    {
        if (word is ChildWord.Hello { Protocol: StressLines.Protocol } hello &&
            hello.Said.Version == _version)
        {
            _step = Step.Ready;
            _ = _hello.TrySetResult(hello.Said);
            return true;
        }

        string other = (word as ChildWord.Hello)?.Said.Version ?? "unknown";
        _refused = new StressRefused(
            StressRefusal.OtherVersion,
            $"This is {_version}. The program for the test is {other}.");
        return false;
    }

    private void TakeState(StressState state)
    {
        _latest = state;
        _highestStrength = Math.Max(_highestStrength, state.Strength);
        _cpuHighest = Higher(_cpuHighest, state.CpuCelsius);
        _gpuHighest = Higher(_gpuHighest, state.GpuCelsius);
        if (_step is Step.Ordered or Step.Running)
        {
            _step = Step.Running;
            _since = _clock.GetTimestamp();
        }
    }

    private void EndProcess()
    {
        try
        {
            _job?.EndAll();

            // For the one case in which it never came into the job.
            if (_process is { HasExited: false } process)
            {
                process.Kill();
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // It is ending already. Whether it is gone is asked elsewhere.
        }
    }

    private void Complete(bool isGone)
    {
        lock (_sync)
        {
            _ = _result.TrySetResult(Describe(isGone));
            _ = _hello.TrySetResult(null);
        }
    }

    private StressOutcome Describe(bool isGone)
    {
        if (_ended is not null)
        {
            return new StressOutcome(null, _ended, isGone);
        }

        if (_refused is not null)
        {
            return new StressOutcome(_refused, null, isGone);
        }

        string? detail = _lost ?? _lastError;
        if (_wentAt is not { } wentAt)
        {
            return new StressOutcome(
                new StressRefused(StressRefusal.ProgramMissing, detail), null, isGone);
        }

        var lost = new StressEnded(
            StressEndReason.ProcessLost,
            _clock.GetElapsedTime(wentAt),
            _highestStrength,
            _cpuHighest,
            _gpuHighest,
            LimitCelsius: null,
            LoadGone: isGone,
            detail);
        return new StressOutcome(null, lost, isGone);
    }

    private void Send(string line)
    {
        try
        {
            lock (_writing)
            {
                StreamWriter input = _process!.StandardInput;
                input.Write(line + "\n");
                input.Flush();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // It is gone. The listener notices.
        }
    }
}
