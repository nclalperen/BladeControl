using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace BladeControl.UI.Stress;

/// <summary>The real program that makes the load. This is the only file of the app that starts one.</summary>
/// <remarks>
/// <para>Three threads touch it. The window's thread calls it, and is never kept waiting. The runner starts
/// the program, reads what it says and waits until Windows confirms that it is gone. The writer hands it
/// the orders, and can hang on a program that does not read.</para>
/// <para>The program lives in a job that Windows ends together with this app, whatever ends the app. No
/// thread here gives a sign of life by itself: when the window hangs, the program ends the load.</para>
/// </remarks>
public sealed class StressChildProcess : IStressTestChild
{
    /// <summary>For how long the runner waits before it looks again.</summary>
    private const int BetweenLooks = 1000;

    private readonly object _sync = new();
    private readonly string _program;
    private readonly string[] _arguments;
    private readonly Action<Action> _post;

    // All of these only under the lock. Nothing waits while it holds the lock.
    private readonly Queue<StressOrder> _orders = new();

    /// <summary>What the window's thread has not taken yet. Null in it is that the program is gone.</summary>
    private readonly List<StressMessage?> _unsaid = [];
    private KillOnCloseJob? _job;
    private Process? _process;
    private bool _isEndAskedFor;
    private bool _isOver;
    private bool _isPosted;
    private bool _isDisposed;
    private int? _processId;
    private string? _whyGone;

    /// <summary>The program of this app itself.</summary>
    /// <param name="post">Runs something later on the window's thread, and returns at once.</param>
    internal StressChildProcess(Action<Action> post)
        : this(Program, ["stress-child"], post)
    {
    }

    /// <summary>For tests, which have a program of their own that makes no load.</summary>
    /// <param name="program">The whole path.</param>
    /// <param name="arguments">What it is started with.</param>
    /// <param name="post">Runs something later on the thread of the test, and returns at once.</param>
    public StressChildProcess(string program, IEnumerable<string> arguments, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        _program = program ?? throw new ArgumentNullException(nameof(program));
        _arguments = [.. arguments];
        _post = post ?? throw new ArgumentNullException(nameof(post));
    }

    /// <summary>The one program that the app starts: that of its own folder.</summary>
    public static string Program =>
        Path.Combine(AppContext.BaseDirectory, "Diagnostics", "BladeControl.Cli.exe");

    public event Action<StressMessage>? Received;

    public event Action? Gone;

    /// <summary>For tests. Null until Windows has started it.</summary>
    public int? ProcessId
    {
        get
        {
            lock (_sync)
            {
                return _processId;
            }
        }
    }

    public string? WhyGone
    {
        get
        {
            lock (_sync)
            {
                return _whyGone;
            }
        }
    }

    public bool TryBegin()
    {
        if (!File.Exists(_program))
        {
            lock (_sync)
            {
                _whyGone = "BladeControl.Cli.exe is not in the folder Diagnostics.";
            }

            return false;
        }

        // Windows can take seconds to start it, for example while it is searched for viruses.
        new Thread(Run) { IsBackground = true, Name = "BladeControl stress test" }.Start();
        return true;
    }

    public void Send(StressOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        lock (_sync)
        {
            // One sign of life is as good as many.
            if (_isOver || (order is StressBeat && _orders.Any(waiting => waiting is StressBeat)))
            {
                return;
            }

            _orders.Enqueue(order);
            Monitor.PulseAll(_sync);
        }
    }

    public void Kill() => AskForTheEnd();

    public void Dispose()
    {
        lock (_sync)
        {
            _isDisposed = true;
            _unsaid.Clear();
        }

        AskForTheEnd();
    }

    private bool IsEndAskedFor
    {
        get
        {
            lock (_sync)
            {
                return _isEndAskedFor;
            }
        }
    }

    private void AskForTheEnd()
    {
        lock (_sync)
        {
            _isEndAskedFor = true;
        }

        EndProgram();
    }

    /// <summary>The runner's whole life. An exception out of it would end the app.</summary>
    private void Run()
    {
        string? reason;
        try
        {
            reason = StartAndListen();
        }
        catch (Exception exception)
        {
            reason = exception.Message;
        }

        if (reason is not null)
        {
            lock (_sync)
            {
                _isEndAskedFor = true;
            }
        }

        // After its last word the program ends by itself. If it does not, the test asks for the end.
        int? exitCode = WaitUntilGone();
        Process? process;
        lock (_sync)
        {
            string? code = exitCode is { } number ? $"Exit code 0x{number:X8}." : null;
            string whole = string.Join(' ', new[] { reason, code }.OfType<string>());
            _whyGone = whole.Length == 0 ? null : whole;
            _isOver = true;
            _job?.Dispose();
            _job = null;
            process = _process;
            _process = null;
            Monitor.PulseAll(_sync);
        }

        try
        {
            process?.StandardOutput.Dispose();
            process?.Dispose();
        }
        catch (Exception)
        {
            // Nothing is left to clear up then, and that it is gone still has to be said.
        }

        try
        {
            HandOver(null);
        }
        catch (Exception)
        {
            // The window's thread is gone, and with it everyone who would want to know.
        }
    }

    /// <returns>Null when the program has said its last word, or when it was never started.</returns>
    private string? StartAndListen()
    {
        if (IsEndAskedFor)
        {
            return null;
        }

        // Without a job nothing is started.
        var job = new KillOnCloseJob();
        lock (_sync)
        {
            _job = job;
        }

        var start = new ProcessStartInfo(_program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = StressLines.Encoding,
            StandardOutputEncoding = StressLines.Encoding,
            WorkingDirectory = Path.GetDirectoryName(_program)
        };
        foreach (string argument in _arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Until it is in the job it has no order, and it ends by itself when its input closes. So it
        // never makes load outside the job.
        Process process = Process.Start(start) ??
            throw new InvalidOperationException("Windows started no process.");
        lock (_sync)
        {
            _process = process;
            _processId = process.Id;
        }

        job.Add(process);
        if (IsEndAskedFor)
        {
            return null;
        }

        StreamWriter input = process.StandardInput;
        new Thread(() => Write(input)) { IsBackground = true, Name = "BladeControl stress orders" }.Start();
        return StressLines.Listen(process.StandardOutput, HandOver);
    }

    /// <summary>Returns only once Windows says that it is gone, however long that takes.</summary>
    /// <returns>Its exit code. Null when nothing was started, or when Windows does not say it.</returns>
    private int? WaitUntilGone()
    {
        Process? process;
        lock (_sync)
        {
            process = _process;
        }

        while (process is not null)
        {
            try
            {
                if (IsEndAskedFor)
                {
                    EndProgram();
                }

                if (process.WaitForExit(BetweenLooks))
                {
                    break;
                }
            }
            catch (Exception)
            {
                // Nobody has said that it is gone, so it counts as still there.
                Thread.Sleep(BetweenLooks);
            }
        }

        try
        {
            return process?.ExitCode;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The one way in which it is ended. It does not wait, and never throws.</summary>
    private void EndProgram()
    {
        lock (_sync)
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
    }

    /// <summary>The writer's whole life. A program that does not read holds up only this thread.</summary>
    private void Write(StreamWriter input)
    {
        try
        {
            using (input)
            {
                while (NextOrder() is { } order)
                {
                    input.Write(StressLines.Write(order) + "\n");
                    input.Flush();
                }
            }
        }
        catch (Exception)
        {
            // It does not listen any more. That it is gone is said elsewhere.
        }
    }

    /// <returns>Null when the program is gone.</returns>
    private StressOrder? NextOrder()
    {
        lock (_sync)
        {
            while (_orders.Count == 0 && !_isOver)
            {
                _ = Monitor.Wait(_sync);
            }

            return _isOver ? null : _orders.Dequeue();
        }
    }

    /// <param name="message">Null for that it is gone.</param>
    private void HandOver(StressMessage? message)
    {
        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            // Only the newest state counts, so a window that hangs finds a few things and not hundreds.
            if (message is StressState && _unsaid is [.., StressState])
            {
                _unsaid[^1] = message;
            }
            else
            {
                _unsaid.Add(message);
            }

            if (_isPosted)
            {
                return;
            }

            _isPosted = true;
        }

        _post(SayAll);
    }

    /// <summary>On the window's thread.</summary>
    private void SayAll()
    {
        while (true)
        {
            StressMessage? message;
            lock (_sync)
            {
                if (_unsaid.Count == 0)
                {
                    _isPosted = false;
                    return;
                }

                message = _unsaid[0];
                _unsaid.RemoveAt(0);
            }

            if (message is null)
            {
                Gone?.Invoke();
            }
            else
            {
                Received?.Invoke(message);
            }
        }
    }
}
