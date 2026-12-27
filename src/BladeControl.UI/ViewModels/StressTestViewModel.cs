using BladeControl.UI.Services;
using BladeControl.UI.Stress;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// The place of the stress test on the sheet: what is to be tested and for how long, Start test, why it
/// cannot start, and how the last test ended.
/// </summary>
/// <remarks>
/// How it stands is in the strip of the panel, with Stop test. Nothing chosen here is saved.
/// </remarks>
public sealed class StressTestViewModel : PageViewModel, IDisposable
{
    private readonly StressTest _test;

    private string _load = StressLoad.Cpu;
    private int _minutes = 5;
    private bool _hasAsked;

    private bool _isRunning;
    private string? _cpuNeverHere;
    private string? _gpuNeverHere;
    private string? _bothNeverHere;

    private StressRefused? _seenRefusal;
    private string? _refusalWords;

    /// <param name="test">The one test of the app.</param>
    /// <param name="connection">What is known of the service and the laptop.</param>
    /// <param name="lifetime">Ends with the app.</param>
    public StressTestViewModel(
        StressTest test,
        RuntimeConnection connection,
        CancellationToken lifetime)
        : base(connection, lifetime, "Stress", "Stress test")
    {
        _test = test ?? throw new ArgumentNullException(nameof(test));
        StartCommand = new RelayCommand(
            () => _test.Start(_load, _minutes),
            () => LockReason is null);
        _test.Changed += Refresh;
        Refresh();
    }

    public RelayCommand StartCommand { get; }

    public bool IsCpu
    {
        get => _load == StressLoad.Cpu;
        set => ChooseLoad(value, StressLoad.Cpu);
    }

    public bool IsGpu
    {
        get => _load == StressLoad.Gpu;
        set => ChooseLoad(value, StressLoad.Gpu);
    }

    public bool IsBoth
    {
        get => _load == StressLoad.Both;
        set => ChooseLoad(value, StressLoad.Both);
    }

    public bool Is2Minutes
    {
        get => _minutes == 2;
        set => ChooseMinutes(value, 2);
    }

    public bool Is5Minutes
    {
        get => _minutes == 5;
        set => ChooseMinutes(value, 5);
    }

    public bool Is10Minutes
    {
        get => _minutes == 10;
        set => ChooseMinutes(value, 10);
    }

    public bool CanChooseCpu => !_isRunning && _cpuNeverHere is null;

    public bool CanChooseGpu => !_isRunning && _gpuNeverHere is null;

    public bool CanChooseBoth => !_isRunning && _bothNeverHere is null;

    public bool CanChooseMinutes => !_isRunning;

    /// <summary>Why this load is grey, for the tooltip and a screen reader. Null while it is not.</summary>
    public string? CpuHelp => _cpuNeverHere ?? WhileItRuns;

    /// <inheritdoc cref="CpuHelp"/>
    public string? GpuHelp => _gpuNeverHere ?? WhileItRuns;

    /// <inheritdoc cref="CpuHelp"/>
    public string? BothHelp => _bothNeverHere ?? WhileItRuns;

    /// <summary>The same for the times.</summary>
    public string? WhileItRuns => _isRunning ? LockReason : null;

    /// <summary>
    /// What this laptop can never run, for under the choices. Null when <see cref="Reason"/> says it, and
    /// when nothing is grey for good.
    /// </summary>
    public string? NeverHereNote { get; private set; }

    /// <summary>
    /// Why no test starts: what locks the button, or what was said after the last press. That one goes
    /// with the next press and with another choice.
    /// </summary>
    public string? Reason { get; private set; }

    /// <summary>What locks the button, for its tooltip and a screen reader. Null while it is open.</summary>
    public string? LockReason { get; private set; }

    /// <summary>The last test, until the next one starts, or null.</summary>
    public string? LastTitle { get; private set; }

    /// <summary>How it ended.</summary>
    public string? LastSentence { get; private set; }

    public StatusTone LastTone { get; private set; }

    /// <summary>
    /// The first time someone comes here a process is asked what this laptop can run. It makes no load.
    /// </summary>
    public override void Activate()
    {
        if (!_hasAsked)
        {
            _hasAsked = true;
            if (_test.NeverHere is null)
            {
                _test.AskWhatIsPossible();
            }
        }

        Refresh();
    }

    public override void Refresh()
    {
        FollowRefusal();
        _isRunning = _test.IsRunning;
        _cpuNeverHere = StressTestWords.WhyNeverHere(_test, Connection, StressLoad.Cpu);
        _gpuNeverHere = StressTestWords.WhyNeverHere(_test, Connection, StressLoad.Gpu);
        _bothNeverHere = StressTestWords.WhyNeverHere(_test, Connection, StressLoad.Both);
        MoveToWhatIsLeft();

        string? before = LockReason;
        LockReason = StressTestWords.WhyLocked(_test, Connection, _load);

        // Its process may still be there for a moment. Then only the refusal is news.
        bool isRefusedNow = _isRunning && _test.Refusal is not null && !_test.CannotConfirm;
        Reason = isRefusedNow ? _refusalWords ?? LockReason : LockReason ?? _refusalWords;

        string note = string.Join(" ", new[] { _cpuNeverHere, _gpuNeverHere }
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Where(sentence => sentence != Reason));
        NeverHereNote = note.Length == 0 ? null : note;

        // As long as nobody can confirm that the load is gone, that is all there is to say.
        StressTestEnd? end = _test.CannotConfirm ? null : _test.End;
        LastTitle = end is null
            ? null
            : $"Last test: {StressTestWords.LoadName(end.Load)}, {end.Minutes} min";
        LastSentence = end is null ? null : StressTestWords.Ended(end);
        LastTone = end is null ? StatusTone.Neutral : StressTestWords.ToneOf(end);

        RaiseAll(
            nameof(IsCpu),
            nameof(IsGpu),
            nameof(IsBoth),
            nameof(Is2Minutes),
            nameof(Is5Minutes),
            nameof(Is10Minutes),
            nameof(CanChooseCpu),
            nameof(CanChooseGpu),
            nameof(CanChooseBoth),
            nameof(CanChooseMinutes),
            nameof(CpuHelp),
            nameof(GpuHelp),
            nameof(BothHelp),
            nameof(WhileItRuns),
            nameof(NeverHereNote),
            nameof(Reason),
            nameof(LockReason),
            nameof(LastTitle),
            nameof(LastSentence),
            nameof(LastTone));
        if ((before is null) != (LockReason is null))
        {
            StartCommand.RaiseCanExecuteChanged();
        }
    }

    public void Dispose() => _test.Changed -= Refresh;

    private void ChooseLoad(bool isChosen, string load)
    {
        if (isChosen && load != _load)
        {
            _load = load;
            ForgetRefusal();
        }
    }

    private void ChooseMinutes(bool isChosen, int minutes)
    {
        if (isChosen && minutes != _minutes)
        {
            _minutes = minutes;
            ForgetRefusal();
        }
    }

    /// <summary>It was about another test than the one that is chosen now.</summary>
    private void ForgetRefusal()
    {
        _refusalWords = null;
        Refresh();
    }

    private void FollowRefusal()
    {
        if (!ReferenceEquals(_seenRefusal, _test.Refusal))
        {
            // Once: its words can name a state of the service that is over a moment later.
            _seenRefusal = _test.Refusal;
            _refusalWords = _seenRefusal is null
                ? null
                : StressTestWords.WhyNot(_seenRefusal, Connection);
        }
    }

    /// <summary>What cannot be tested here is not left chosen, as long as something can.</summary>
    private void MoveToWhatIsLeft()
    {
        string? never = _load switch
        {
            StressLoad.Cpu => _cpuNeverHere,
            StressLoad.Gpu => _gpuNeverHere,
            _ => _bothNeverHere
        };
        if (never is not null)
        {
            _load = _cpuNeverHere is null ? StressLoad.Cpu
                : _gpuNeverHere is null ? StressLoad.Gpu
                : _load;
        }
    }
}
