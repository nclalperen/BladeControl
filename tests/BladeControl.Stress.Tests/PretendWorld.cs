using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>
/// Everything around the guard, on a clock that only moves while the guard waits. No thread, no
/// real time and no load, so nothing here depends on the machine the test runs on.
/// </summary>
internal sealed class PretendWorld
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);

    private readonly List<(TimeSpan At, Action Act)> _plan = [];
    private TimeSpan _now;
    private TimeSpan? _nextWait;

    internal PretendWorld()
    {
        Service = new PretendService(() => _now.TotalSeconds);
        Cpu = new TestLoad(Clock, () => _now);
        Gpu = new TestLoad(Clock, () => _now);
    }

    internal ManualClock Clock { get; } = new();

    internal PretendService Service { get; }

    internal PretendOwner Owner { get; } = new();

    internal PretendMachine Machine { get; } = new();

    internal PretendTurn OneTest { get; } = new();

    internal PretendProcess Process { get; } = new();

    internal PretendThermometer Thermometer { get; } = new();

    internal TestLoad Cpu { get; }

    internal TestLoad Gpu { get; }

    /// <summary>Called for every 50 milliseconds that pass, before the service reads.</summary>
    internal Action<double> Physics { get; set; } = _ => { };

    /// <summary>
    /// The strengths that were in force, and how many readings the service had given out by then.
    /// </summary>
    internal List<(double At, int Cpu, int Gpu, int Readings)> History { get; } = [];

    /// <summary>Does something at a time, counted in seconds from the order.</summary>
    internal void At(double seconds, Action act) => _plan.Add((TimeSpan.FromSeconds(seconds), act));

    /// <summary>The guard hangs from that time on for so long.</summary>
    internal void HangAt(double seconds, double duration) =>
        At(seconds, () => _nextWait = TimeSpan.FromSeconds(duration));

    /// <summary>The guard hangs in the middle of a look, from that time on for so long.</summary>
    internal void HangInALookAt(double seconds, double duration) =>
        At(seconds, () => Machine.WhenRead = () => Pass(TimeSpan.FromSeconds(duration)));

    internal StressResult Run(
        StressLoadKind load = StressLoadKind.Cpu,
        int minutes = 1,
        int strength = 100)
    {
        var request = new StressRequest(load, TimeSpan.FromMinutes(minutes), strength);
        var guard = new StressGuard(new StressSurroundings(
            Service, Owner, Machine, OneTest, Process, Clock, Wait)
        {
            GpuThermometer = Thermometer
        });
        StressResult result = guard.Run(
            request,
            load == StressLoadKind.Gpu ? null : Cpu,
            load == StressLoadKind.Cpu ? null : Gpu);

        Assert.IsTrue(
            result.Refused is null != result.Ended is null,
            "An order is refused or ends, and never both.");
        Assert.IsFalse(Service.WasAskedTwiceAtOnce, "A second question came before the answer.");
        Assert.AreEqual(OneTest.Taken, OneTest.GivenBack, "The turn was not given back.");
        return result;
    }

    /// <summary>Runs a test that has to start, and returns how it ended.</summary>
    internal StressEnded RunToTheEnd(
        StressLoadKind load = StressLoadKind.Cpu,
        int minutes = 1,
        int strength = 100)
    {
        StressResult result = Run(load, minutes, strength);
        Assert.IsNull(result.Refused, $"It did not start: {result.Refused}");
        return result.Ended!;
    }

    private void Wait(TimeSpan by)
    {
        TimeSpan time = _nextWait ?? by;
        _nextWait = null;
        Pass(time);
    }

    private void Pass(TimeSpan left)
    {
        while (left > TimeSpan.Zero)
        {
            TimeSpan step = left < Step ? left : Step;
            left -= step;
            _now += step;
            Clock.Advance(step);
            Owner.PassTime(_now);
            foreach ((_, Action act) in _plan.Where(item => item.At <= _now).ToArray())
            {
                act();
            }

            _ = _plan.RemoveAll(item => item.At <= _now);
            Physics(step.TotalSeconds);
            Service.PassTime();
            History.Add((_now.TotalSeconds, Cpu.Strength, Gpu.Strength, Service.ReadingsGiven));
            Assert.IsTrue(_now < TimeSpan.FromMinutes(20), "The guard does not come to an end.");
        }
    }
}

/// <summary>A service that reads twice a second and answers when the test lets it.</summary>
internal sealed class PretendService : IStressService
{
    private readonly Func<double> _now;
    private TaskCompletionSource<ServiceAnswer>? _asked;
    private TaskCompletionSource<HandoverLimits?>? _askedForLimits;
    private TaskCompletionSource<PerformanceInForce?>? _askedToLook;
    private double _askedAt;
    private ServiceReading? _reading;
    private double _readAt;
    private ServiceReading? _given;
    private bool _isReading;
    private bool _isLooking;
    private double _busyUntil;
    private double _nextReadingAt;

    internal PretendService(Func<double> now)
    {
        _now = now;
    }

    internal RuntimeStatusDto Status { get; set; } = Answers.Dynamic;

    /// <summary>What a look at the mode finds, or null when the service refuses it.</summary>
    internal PerformanceInForce? Performance { get; set; } = Answers.BalancedMode;

    internal double SecondsToLook { get; set; }

    /// <summary>
    /// Whether readings and looks take their time one after the other, as in the real service. A
    /// look then waits for the reading that is under way, and the next reading waits for the look.
    /// </summary>
    internal bool DoesOneThingAtATime { get; set; }

    /// <summary>When it was asked to look at the mode.</summary>
    internal List<double> LookedAt { get; } = [];

    internal double? CpuCelsius { get; set; } = 60;

    internal double? GpuCelsius { get; set; } = 50;

    internal double ReadingTook { get; set; } = 0.4;

    internal double SecondsBetweenReadings { get; set; } = 0.5;

    internal double SecondsToAnswer { get; set; }

    internal bool IsSilent { get; set; }

    /// <summary>What a question fails with, or null when it is answered.</summary>
    internal string? Fails { get; set; }

    internal bool AnswersAboutLimits { get; set; } = true;

    internal HandoverLimits? GpuLimitsWhenAsked { get; set; } = Answers.Balanced;

    internal bool WasAskedTwiceAtOnce { get; private set; }

    internal int Questions { get; private set; }

    internal int QuestionsAboutLimits { get; private set; }

    /// <summary>When the last answer arrived.</summary>
    internal double LastAnswerAt { get; private set; }

    /// <summary>When the last answer with a new reading arrived.</summary>
    internal double LastNewReadingAt { get; private set; }

    internal int ReadingsGiven { get; private set; }

    public Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken)
    {
        NoteQuestion();
        Questions++;
        _askedAt = _now();
        _asked = new TaskCompletionSource<ServiceAnswer>();
        return _asked.Task;
    }

    public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken)
    {
        NoteQuestion();
        QuestionsAboutLimits++;
        var asked = new TaskCompletionSource<HandoverLimits?>();
        _ = cancellationToken.Register(() => asked.TrySetCanceled(cancellationToken));
        _askedForLimits = asked;
        return asked.Task;
    }

    public Task<PerformanceInForce?> LookAtPerformanceAsync(CancellationToken cancellationToken)
    {
        NoteQuestion();
        LookedAt.Add(_now());
        _askedToLook = new TaskCompletionSource<PerformanceInForce?>();
        return _askedToLook.Task;
    }

    internal void PassTime()
    {
        if (DoesOneThingAtATime)
        {
            WorkOneAfterTheOther();
        }
        else
        {
            if (_reading is null || _now() - _readAt >= SecondsBetweenReadings - 0.001)
            {
                Read();
            }

            if (_askedToLook is not null && _now() - LookedAt[^1] >= SecondsToLook - 0.001)
            {
                AnswerTheLook();
            }
        }

        if (AnswersAboutLimits)
        {
            _ = _askedForLimits?.TrySetResult(GpuLimitsWhenAsked);
        }

        if (IsSilent || _asked is not { } asked || _now() - _askedAt < SecondsToAnswer - 0.001)
        {
            return;
        }

        _asked = null;
        if (Fails is not null)
        {
            asked.SetException(new IOException(Fails));
            return;
        }

        LastAnswerAt = _now();
        if (_reading != _given)
        {
            _given = _reading;
            LastNewReadingAt = _now();
            ReadingsGiven++;
        }

        asked.SetResult(new ServiceAnswer(Status, _reading));
    }

    private void Read()
    {
        _readAt = _now();
        _reading = Answers.Reading(CpuCelsius, GpuCelsius, _readAt, ReadingTook);
    }

    private void WorkOneAfterTheOther()
    {
        if (_now() < _busyUntil - 0.001)
        {
            return;
        }

        if (_isReading)
        {
            _isReading = false;
            Read();
        }

        if (_isLooking)
        {
            _isLooking = false;
            AnswerTheLook();
        }

        if (_askedToLook is not null)
        {
            _isLooking = true;
            _busyUntil = _now() + SecondsToLook;
        }
        else if (_now() >= _nextReadingAt - 0.001)
        {
            _isReading = true;
            _nextReadingAt = _now() + SecondsBetweenReadings;
            _busyUntil = _now() + ReadingTook;
        }
    }

    private void AnswerTheLook()
    {
        if (IsSilent || _askedToLook is not { } asked)
        {
            return;
        }

        _askedToLook = null;
        if (Fails is not null)
        {
            asked.SetException(new IOException(Fails));
            return;
        }

        asked.SetResult(Performance);
    }

    private void NoteQuestion() =>
        WasAskedTwiceAtOnce |= _asked is not null ||
            _askedToLook is not null ||
            _askedForLimits is { Task.IsCompleted: false };
}

/// <summary>An owner that beats twice a second until it is told not to.</summary>
internal sealed class PretendOwner : IStressOwner
{
    private double _now;

    internal OwnerSignals Signals { get; set; }

    internal bool Beats { get; set; } = true;

    /// <summary>When it beat the last time.</summary>
    internal double LastBeatAt { get; private set; }

    internal List<StressState> Heard { get; } = [];

    internal List<double> HeardAt { get; } = [];

    public OwnerSignals Read() => Signals;

    public void Say(StressState state)
    {
        Heard.Add(state);
        HeardAt.Add(_now);
    }

    internal void PassTime(TimeSpan now)
    {
        _now = now.TotalSeconds;
        if (Beats && _now - LastBeatAt >= 0.499)
        {
            LastBeatAt = _now;
            Signals = Signals with { Beats = Signals.Beats + 1 };
        }
    }
}

internal sealed class PretendMachine : IMachineSignals
{
    internal MachineSignals Signals { get; set; } = new(GraphicsRescueOff: false);

    /// <summary>Happens once, while the guard asks for the signals.</summary>
    internal Action? WhenRead { get; set; }

    public MachineSignals Read()
    {
        Action? act = WhenRead;
        WhenRead = null;
        act?.Invoke();
        return Signals;
    }
}

internal sealed class PretendTurn : IOneStressTest
{
    internal bool IsTakenByAnother { get; set; }

    internal int Taken { get; private set; }

    internal int GivenBack { get; private set; }

    public IDisposable? TryTake()
    {
        if (IsTakenByAnother)
        {
            return null;
        }

        Taken++;
        return new Turn(() => GivenBack++);
    }

    private sealed class Turn(Action giveBack) : IDisposable
    {
        public void Dispose() => giveBack();
    }
}

internal sealed class PretendProcess : IStressProcess
{
    internal List<StressEnded> Ends { get; } = [];

    public void EndNow(StressEnded end) => Ends.Add(end);
}

internal sealed class PretendThermometer : IGpuThermometer
{
    public double? Celsius { get; set; }
}

/// <summary>A load that makes none, and can fail in every way a real one can.</summary>
internal sealed class TestLoad : IStressLoad
{
    private readonly LoadPermission _permission;
    private readonly Func<TimeSpan> _now;
    private long _workDone;

    internal TestLoad(TimeProvider clock, Func<TimeSpan> now)
    {
        _permission = new LoadPermission(clock);
        _now = now;
    }

    internal string? WhyNot { get; set; }

    internal string? Fault { get; set; }

    internal bool DoesNothing { get; set; }

    internal bool DoesNotStop { get; set; }

    internal bool CannotStart { get; set; }

    internal int Strength => _permission.Strength;

    /// <summary>When it was started, in seconds from the order, or null.</summary>
    internal double? StartedAt { get; private set; }

    internal TimeSpan Deadline { get; private set; }

    /// <summary>When it was first told to stop.</summary>
    internal double? StoppedAt { get; private set; }

    internal TimeSpan? WaitedAtMost { get; private set; }

    internal bool IsDisposed { get; private set; }

    public StressLoadReport Report
    {
        get
        {
            if (Strength > 0 && !DoesNothing)
            {
                _workDone++;
            }

            return new StressLoadReport(_workDone == 0 ? null : TimeSpan.Zero, _workDone, Fault);
        }
    }

    public string? WhyNotPossible() => WhyNot;

    public void Start(TimeSpan deadline)
    {
        if (CannotStart)
        {
            throw new InvalidOperationException("It cannot start.");
        }

        StartedAt = _now().TotalSeconds;
        Deadline = deadline;
        _permission.Start(deadline);
    }

    public void Allow(int strength) => _permission.Allow(strength);

    public void RequestStop()
    {
        StoppedAt ??= _now().TotalSeconds;
        _permission.RequestStop();
    }

    public bool WaitUntilGone(TimeSpan atMost)
    {
        WaitedAtMost = atMost;
        return !DoesNotStop && (StartedAt is null || _permission.IsOver);
    }

    public void Dispose()
    {
        IsDisposed = true;
        RequestStop();
    }
}
