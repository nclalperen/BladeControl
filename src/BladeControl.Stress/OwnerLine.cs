using System.Text;

namespace BladeControl.Stress;

/// <summary>The child's side of the lines to its owner.</summary>
/// <remarks>
/// <para>One thread reads and one writes, so that neither a silent owner nor one that does not read
/// can hold up the guard.</para>
/// <para>From the first word that ends the test, or when the line closes, the process has
/// <see cref="EndsWithin"/> left, whatever hangs in it.</para>
/// </remarks>
internal sealed class OwnerLine : IStressOwner, IDisposable
{
    /// <summary>
    /// More than the second a load may need and the moment to say so. Nothing is left of the
    /// process then.
    /// </summary>
    internal static readonly TimeSpan EndsWithin = TimeSpan.FromSeconds(2);

    /// <summary>More lines than that wait only for an owner that does not read.</summary>
    private const int MostWaiting = 64;

    private readonly object _sync = new();
    private readonly Stream _output;
    private readonly TextReader _input;
    private readonly Action _endProcess;
    private readonly TimeSpan _endsWithin;
    private readonly Queue<string> _toSay = new();
    private readonly Thread _writer;

    // Never disposed: a thread may still wait for it.
    private readonly ManualResetEvent _done = new(false);

    private OwnerSignals _signals;
    private StressOrder? _order;
    private bool _isFinished;
    private bool _isEnding;

    /// <param name="input">What the owner says.</param>
    /// <param name="output">What the owner reads.</param>
    /// <param name="endProcess">Ends this process at once, without any clearing up.</param>
    /// <param name="endsWithin"><see cref="EndsWithin"/>, or longer in a test.</param>
    internal OwnerLine(Stream input, Stream output, Action endProcess, TimeSpan endsWithin)
    {
        _output = output;
        _input = new StreamReader(input, StressLines.Encoding, false);
        _endProcess = endProcess;
        _endsWithin = endsWithin;
        _writer = StartThread("BladeControl owner, writes", Write);
        _ = StartThread("BladeControl owner, reads", Listen);
    }

    private bool IsOver => _signals.Stop is not null || _signals.SentSomethingUnknown || _signals.IsGone;

    public OwnerSignals Read()
    {
        lock (_sync)
        {
            return _signals;
        }
    }

    public void Say(StressState state) => Say(StressLines.State(state));

    internal void Say(string line)
    {
        lock (_sync)
        {
            if (!_isFinished && _toSay.Count < MostWaiting)
            {
                _toSay.Enqueue(line);
                Monitor.PulseAll(_sync);
            }
        }
    }

    /// <summary>Says the last line. Waits a little until it is written.</summary>
    internal void Finish(string line, TimeSpan atMost)
    {
        lock (_sync)
        {
            if (_isFinished)
            {
                return;
            }

            _toSay.Enqueue(line);
            _isFinished = true;
            Monitor.PulseAll(_sync);
        }

        _ = _writer.Join(atMost);
    }

    /// <summary>
    /// Waits for the order. Returns null when the owner ended it before, or is gone.
    /// </summary>
    internal StressOrder? WaitForOrder()
    {
        lock (_sync)
        {
            while (_order is null && !IsOver)
            {
                _ = Monitor.Wait(_sync);
            }

            return IsOver ? null : _order;
        }
    }

    /// <summary>The test is over in good order. The process may live on.</summary>
    public void Dispose()
    {
        _ = _done.Set();
        lock (_sync)
        {
            _isFinished = true;
            Monitor.PulseAll(_sync);
        }
    }

    private static Thread StartThread(string name, Action work)
    {
        var thread = new Thread(() => work()) { IsBackground = true, Name = name };
        thread.Start();
        return thread;
    }

    private void Listen()
    {
        try
        {
            while (StressLines.ReadLine(_input) is { } line)
            {
                Take(StressLines.ReadOwner(line));
            }

            Change(signals => signals with { IsGone = true });
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            Take(null);
        }
        catch (Exception)
        {
            // The pipe is broken.
            Change(signals => signals with { IsGone = true });
        }
    }

    private void Take(OwnerWord? word)
    {
        lock (_sync)
        {
            switch (word)
            {
                case OwnerWord.Go go when _order is null:
                    _order = go.Order;
                    Monitor.PulseAll(_sync);
                    break;

                // Before the order nothing needs a sign of life yet.
                case OwnerWord.Beat when _order is null:
                    break;
                case OwnerWord.Beat:
                    _signals = _signals with { Beats = _signals.Beats + 1 };
                    break;
                case OwnerWord.Stop stop:
                    Change(signals => signals with { Stop = signals.Stop ?? stop.Why });
                    break;
                default:
                    Change(signals => signals with { SentSomethingUnknown = true });
                    break;
            }
        }
    }

    /// <summary>Takes in something that ends the test, and gives the process its time.</summary>
    private void Change(Func<OwnerSignals, OwnerSignals> change)
    {
        lock (_sync)
        {
            _signals = change(_signals);
            Monitor.PulseAll(_sync);
            if (_isEnding)
            {
                return;
            }

            _isEnding = true;
        }

        _ = StartThread("BladeControl owner, end", () =>
        {
            if (!_done.WaitOne(_endsWithin))
            {
                _endProcess();
            }
        });
    }

    private void Write()
    {
        try
        {
            while (Next() is { } line)
            {
                _output.Write(StressLines.Encoding.GetBytes(line + "\n"));
                _output.Flush();
            }
        }
        catch (Exception)
        {
            // Nobody reads any more. The reading side notices that the owner is gone.
        }
    }

    private string? Next()
    {
        lock (_sync)
        {
            while (_toSay.Count == 0 && !_isFinished)
            {
                _ = Monitor.Wait(_sync);
            }

            return _toSay.TryDequeue(out string? line) ? line : null;
        }
    }
}
