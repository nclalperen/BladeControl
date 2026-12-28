using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Stress;

/// <summary>How the last test ended.</summary>
/// <param name="Load">One of <see cref="StressLoad"/>.</param>
/// <param name="Minutes">For how long it was started.</param>
/// <param name="Message">What the child said last, or what the app says in its place.</param>
/// <param name="IsForOwnChange">The app itself stopped it, for a change that someone made in it.</param>
/// <param name="FanControl">"Dynamic" or "Fixed" when that was on at the start, else null.</param>
public sealed record StressTestEnd(
    string Load,
    int Minutes,
    StressEnded Message,
    bool IsForOwnChange,
    string? FanControl);

/// <summary>
/// The one stress test of the app. Both windows show it, and it owns the process that makes the load.
/// </summary>
/// <remarks>
/// <para>Everything here waits by counting the calls of <see cref="Beat"/>, two a second, and never by a
/// clock: a laptop that slept or a window that hung counts as one beat and not as an hour of
/// silence.</para>
/// <para>A child lives until it is gone for certain. Before that nothing here says that there is no load
/// any more, and no second test starts.</para>
/// </remarks>
public sealed class StressTest : ObservableObject, IEndsBeforeAChange, IDisposable
{
    /// <summary>The form of the messages that this app understands.</summary>
    public const int Protocol = 1;

    /// <summary>
    /// The reason of a refusal that no child gave: after its order it said nothing, or was gone before the
    /// load began.
    /// </summary>
    public const string NoAnswer = "NoAnswer";

    /// <summary>For how many beats an end that needs no attention stays beside the controls.</summary>
    public const int BeatsOfAnEnd = 16;

    private const int FullStrength = 100;

    /// <summary>
    /// Before its first word the program is searched for viruses. In a version with load on the graphics card
    /// it also looks for the card then.
    /// </summary>
    private const int BeatsForHello = 30;
    private const int BeatsForFirstAnswer = 20;
    private const int BeatsWithoutLine = 6;
    private const int BeatsForEnd = 6;
    private const int BeatsForEndAtChange = 4;
    private const int BeatsForKill = 4;
    private const int BeatsAfterEnd = 6;
    private const int BeatsOutOfSight = 10;
    private const int BeatsOfAChange = 6;

    private readonly Func<IStressTestChild> _create;
    private readonly string _version;

    private IStressTestChild? _child;

    private bool _isGoSent;
    private string? _stoppedFor;

    /// <summary>The app ended it without waiting, so nobody is there to say why it ended.</summary>
    private bool _isEndedNow;
    private bool _isKilled;

    /// <summary>What there is to say was said, and does not depend on the process being gone.</summary>
    private bool _isKillQuiet;

    /// <summary>What the app ended it for, if it had to. For Diagnostics.</summary>
    private string? _killedFor;

    /// <summary>An end whose sentence is true only once the process is gone.</summary>
    private StressEnded? _unproven;
    private string? _fanControl;
    private int _highestStrength;
    private bool _isWindowOnScreen = true;
    private TaskCompletionSource? _change;
    private bool _isDisposed;

    private int _beatsSilent;
    private int _beatsSinceStop;
    private int _beatsSinceKill;
    private int _beatsSinceEnd;
    private int _beatsHidden;
    private int _beatsOfChange;
    private int _beatsEndIsShown;

    /// <param name="create">Makes a new child. It does not start it.</param>
    /// <param name="version">This app's own version, commit included. A child of another one is refused.</param>
    /// <param name="switchedOff">
    /// What never starts, whatever a child says. Left out, it is <see cref="OffInThisVersion"/>.
    /// </param>
    public StressTest(
        Func<IStressTestChild> create,
        string version,
        IReadOnlyList<StressNeverHere>? switchedOff = null)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
        _version = version ?? throw new ArgumentNullException(nameof(version));
        NeverHere = [.. switchedOff ?? OffInThisVersion];
    }

    /// <summary>What this version has switched off on every laptop. No child is asked about it.</summary>
    public static IReadOnlyList<StressNeverHere> OffInThisVersion { get; } =
        [new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsLoadOff)];

    /// <summary>Raised on the window's thread after everything that may have changed something.</summary>
    public event Action? Changed;

    /// <summary>
    /// Says who controls the fans when a test starts, "Dynamic" or "Fixed". The child names only that it
    /// ended.
    /// </summary>
    public Func<string?>? FanControlNow { get; set; }

    /// <summary>Called once for each test that really starts, before anyone hears of it.</summary>
    public Action? Starting { get; set; }

    /// <summary>
    /// From the start until the process is gone for certain, so also for a moment after the end.
    /// </summary>
    public bool IsRunning => _child is not null;

    /// <summary>What the last test was started for. One of <see cref="StressLoad"/>.</summary>
    public string Load { get; private set; } = StressLoad.Cpu;

    /// <summary>For how long the last test was started.</summary>
    public int Minutes { get; private set; }

    /// <summary>What the child said last of the test, or null before that.</summary>
    public StressState? State { get; private set; }

    /// <summary>How the last test ended, until the next one starts.</summary>
    public StressTestEnd? End { get; private set; }

    /// <summary>Why the last test did not start, until the next one does.</summary>
    public StressRefused? Refusal { get; private set; }

    /// <summary>
    /// What cannot run here: first what is switched off, known before any child, and behind it what a child
    /// has said of this laptop. It only grows until the app closes: after a change of the setting for the
    /// graphics card Windows has to be restarted, and no child can see whether that was done.
    /// </summary>
    public IReadOnlyList<StressNeverHere> NeverHere { get; private set; }

    /// <summary>Started, and nothing was heard of the load yet.</summary>
    public bool IsStarting => IsRunning && State is null && !IsOver && !IsStopping;

    /// <summary>The load is told to end or was ended by force, and how it went is not known yet.</summary>
    public bool IsStopping => IsRunning && End is null && Refusal is null &&
        (_stoppedFor is not null || _isKilled || _unproven is not null ||
            State?.Phase == StressPhase.Stopping);

    /// <summary>
    /// The process was ended by force, and nobody confirmed that it is gone. A load may still run.
    /// </summary>
    public bool CannotConfirm { get; private set; }

    /// <summary>The end is not older than <see cref="BeatsOfAnEnd"/>.</summary>
    public bool IsEndNew => End is not null && _beatsEndIsShown < BeatsOfAnEnd;

    /// <summary>Whether <see cref="Beat"/> has to be called.</summary>
    public bool NeedsBeat => !_isDisposed && (_child is not null || IsEndNew);

    private bool IsOver => End is not null || Refusal is not null || _unproven is not null;

    /// <summary>
    /// Does nothing while one runs, while the last one may still make a load, and for what
    /// <see cref="NeverHere"/> names.
    /// </summary>
    /// <param name="load">One of <see cref="StressLoad"/>.</param>
    /// <param name="minutes">For how long.</param>
    public void Start(string load, int minutes)
    {
        ArgumentNullException.ThrowIfNull(load);
        if (_isDisposed || IsRunning ||
            NeverHere.Any(never => never.Load == load || load == StressLoad.Both))
        {
            return;
        }

        Load = load;
        Minutes = minutes;
        State = null;
        End = null;
        Refusal = null;
        _isGoSent = false;
        _stoppedFor = null;
        _isEndedNow = false;
        _isKilled = false;
        _isKillQuiet = false;
        _killedFor = null;
        _unproven = null;
        _highestStrength = 0;
        _beatsHidden = 0;
        _fanControl = FanControlNow?.Invoke();

        IStressTestChild child = Take();
        Starting?.Invoke();
        Tell();

        // It may answer before this returns. So nothing is set after it but what a missing program means.
        if (!child.TryBegin() && ReferenceEquals(_child, child))
        {
            string? whyGone = child.WhyGone;
            LetGo();
            Refusal = new StressRefused(StressRefusal.ProgramMissing, null, null, whyGone);
            Tell();
        }
    }

    /// <summary>Tells the child to end. Only the first reason counts.</summary>
    /// <param name="why">One of <see cref="StressStopWhy"/>.</param>
    public void Stop(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        if (!IsRunning || IsOver || _isKilled || _stoppedFor is not null)
        {
            return;
        }

        _stoppedFor = why;
        _beatsSinceStop = 0;
        if (_isGoSent)
        {
            _child?.Send(new StressStop(why));
        }
        else
        {
            // There was no load yet, so nobody has to be asked how it ended.
            ShowEnd(EndByApp(ReasonOf(why)));
            Kill(isQuiet: false);
        }

        Tell();
    }

    /// <summary>Stops, and does not wait for an answer: the app closes.</summary>
    /// <param name="why">One of <see cref="StressStopWhy"/>.</param>
    public void EndNow(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        if (!IsRunning)
        {
            return;
        }

        _isEndedNow = true;
        Stop(why);
        if (!_isKilled)
        {
            Kill(isQuiet: _unproven is null && IsOver);
        }

        Tell();
    }

    /// <inheritdoc/>
    public Task EndForChangeAsync()
    {
        if (!IsRunning || CannotConfirm || End is not null || Refusal is not null)
        {
            // There is no load any more, or the wait for it is over already.
            return Task.CompletedTask;
        }

        if (_change is null)
        {
            // The command goes on by itself, and not from within a beat.
            _change = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _beatsOfChange = 0;
        }

        Task ended = _change.Task;
        Stop(StressStopWhy.ModeChange);
        return ended;
    }

    /// <summary>Tells whether one of the app's windows can be seen. Until then one counts as seen.</summary>
    public void SetWindowOnScreen(bool onScreen)
    {
        _isWindowOnScreen = onScreen;
        if (onScreen)
        {
            _beatsHidden = 0;
        }
    }

    /// <summary>To be called twice a second from the window's own thread, and once after a hang.</summary>
    public void Beat()
    {
        if (!NeedsBeat)
        {
            return;
        }

        if (IsEndNew)
        {
            _beatsEndIsShown++;
        }

        if (_change is not null)
        {
            _beatsOfChange++;
        }

        if (_isKilled)
        {
            if (++_beatsSinceKill >= BeatsForKill && _child is not null && !_isKillQuiet)
            {
                CannotConfirm = true;
            }
        }
        else if (IsOver)
        {
            if (++_beatsSinceEnd >= BeatsAfterEnd)
            {
                Kill(isQuiet: _unproven is null);
            }
        }
        else
        {
            BeatWhileItRuns();
        }

        if (_beatsOfChange >= BeatsOfAChange)
        {
            LetChangeGo();
        }

        Tell();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        LetGo();
        LetChangeGo();
    }

    private void BeatWhileItRuns()
    {
        _beatsSilent++;
        _beatsSinceStop++;
        if (_isGoSent)
        {
            _child?.Send(new StressBeat());
        }

        // It can have answered at once, and with anything.
        if (_child is null || IsOver || _isKilled)
        {
            return;
        }

        if (!_isWindowOnScreen && ++_beatsHidden >= BeatsOutOfSight)
        {
            Stop(StressStopWhy.Hidden);
            if (_child is null || IsOver || _isKilled)
            {
                return;
            }
        }

        bool isStopUnanswered = _stoppedFor is not null && _beatsSinceStop >=
            (_stoppedFor == StressStopWhy.ModeChange ? BeatsForEndAtChange : BeatsForEnd);
        bool isSilent = _beatsSilent >=
            (!_isGoSent ? BeatsForHello : State is null ? BeatsForFirstAnswer : BeatsWithoutLine);
        if (!isStopUnanswered && !isSilent)
        {
            return;
        }

        _killedFor = isStopUnanswered ? "No answer to the stop."
            : !_isGoSent ? "No hello within 15 seconds."
            : State is null ? "No answer to go within 10 seconds."
            : "No line for 3 seconds.";
        if (!_isGoSent)
        {
            // It had no order, so there is no load whose end would have to be waited for.
            Refusal = new StressRefused(StressRefusal.ProgramMissing, null, null, _killedFor);
            LetChangeGo();
        }

        Kill(isQuiet: false);
    }

    private void OnReceived(StressMessage message)
    {
        if (_child is null || IsOver)
        {
            return;
        }

        _beatsSilent = 0;
        switch (message)
        {
            case StressHello hello when !_isGoSent && !_isKilled:
                TakeHello(hello);
                break;
            case StressRefused refused:
                Refusal = refused;
                _beatsSinceEnd = 0;
                LetChangeGo();
                break;
            case StressState state when _isGoSent:
                State = state;
                _highestStrength = Math.Max(_highestStrength, state.Strength);
                break;
            case StressEnded ended:
                TakeEnd(ended);
                break;
        }

        Tell();
    }

    private void TakeHello(StressHello hello)
    {
        if (!IsOfThisApp(hello))
        {
            Refusal = new StressRefused(
                StressRefusal.OtherVersion,
                null,
                null,
                $"The program for the test is {hello.Version}.");
            Kill(isQuiet: false);
            return;
        }

        Keep(hello.NeverHere);
        _isGoSent = true;
        _child?.Send(new StressGo(Load, Minutes * 60, FullStrength, DryRun: false));
    }

    /// <summary>
    /// Takes in only what cannot get better while the app is open. That no graphics card suits can also
    /// come from one that was slow or gave an error once, and the next press asks it again.
    /// </summary>
    private void Keep(IReadOnlyList<StressNeverHere> neverHere)
    {
        StressNeverHere[] news =
        [
            .. neverHere
                .Where(never => never.Reason is
                    StressRefusal.GraphicsLoadOff or
                    StressRefusal.GraphicsRescueOff or
                    StressRefusal.NoSuitableProcessor)
                .Except(NeverHere)
        ];
        if (news.Length > 0)
        {
            NeverHere = [.. NeverHere, .. news];
        }
    }

    private void TakeEnd(StressEnded ended)
    {
        _beatsSinceEnd = 0;
        if (ended.LoadGone && !StressTestWords.SaysThereIsNoLoad(ended.Reason))
        {
            ShowEnd(ended);
            return;
        }

        _unproven = ended;
        if (!ended.LoadGone && !_isKilled)
        {
            Kill(isQuiet: false);
        }
    }

    private void OnGone()
    {
        if (_child is not { } child)
        {
            return;
        }

        bool wasDoubtful = CannotConfirm;
        string? detail = _killedFor ?? child.WhyGone;
        LetGo();
        if (End is not null)
        {
            // What stood there meanwhile was that nobody can confirm it.
            _beatsEndIsShown = wasDoubtful ? 0 : _beatsEndIsShown;
        }
        else if (_unproven is { } ended)
        {
            ShowEnd(ended);
        }
        else if (_isEndedNow)
        {
            ShowEnd(EndByApp(ReasonOf(_stoppedFor)));
        }
        else if (Refusal is null && State is null)
        {
            Refusal = new StressRefused(
                _isGoSent ? NoAnswer : StressRefusal.ProgramMissing,
                null,
                null,
                detail);
        }
        else if (Refusal is null)
        {
            ShowEnd(EndByApp(StressEndReason.ProcessLost, detail));
        }

        LetChangeGo();
        Tell();
    }

    private bool IsOfThisApp(StressHello hello) =>
        hello.Protocol == Protocol &&
        string.Equals(hello.Version, _version, StringComparison.Ordinal);

    private void ShowEnd(StressEnded ended)
    {
        End = new StressTestEnd(
            Load,
            Minutes,
            ended,
            _stoppedFor == StressStopWhy.ModeChange,
            _fanControl);
        _unproven = null;
        _beatsEndIsShown = 0;
        LetChangeGo();
    }

    private static string ReasonOf(string? why) => why switch
    {
        StressStopWhy.User => StressEndReason.StoppedByUser,
        StressStopWhy.Hidden => StressEndReason.Hidden,
        StressStopWhy.ModeChange => StressEndReason.ModeChanged,
        StressStopWhy.SignOut => StressEndReason.SignOut,
        _ => StressEndReason.ProcessLost
    };

    /// <summary>An end that no child told. What it had read is not known.</summary>
    private StressEnded EndByApp(string reason, string? detail = null) => new(
        reason,
        State is { } last ? Math.Max(0, (Minutes * 60) - last.SecondsLeft) : 0,
        _highestStrength,
        null,
        null,
        null,
        LoadGone: true,
        detail);

    /// <param name="isQuiet">Whatever becomes of the process, nobody has to restart Windows for it.</param>
    private void Kill(bool isQuiet)
    {
        _isKilled = true;

        // Before its order the program can have made no load.
        _isKillQuiet = isQuiet || !_isGoSent;
        _beatsSinceKill = 0;
        _child?.Kill();
    }

    private IStressTestChild Take()
    {
        IStressTestChild child = _create();
        child.Received += OnReceived;
        child.Gone += OnGone;
        _child = child;
        _beatsSilent = 0;
        return child;
    }

    private void LetGo()
    {
        if (_child is not { } child)
        {
            return;
        }

        child.Received -= OnReceived;
        child.Gone -= OnGone;
        _child = null;
        CannotConfirm = false;
        child.Dispose();
    }

    private void LetChangeGo()
    {
        TaskCompletionSource? change = _change;
        _change = null;
        _beatsOfChange = 0;
        _ = change?.TrySetResult();
    }

    private void Tell()
    {
        // Everything can have changed.
        Raise(string.Empty);
        Changed?.Invoke();
    }
}
