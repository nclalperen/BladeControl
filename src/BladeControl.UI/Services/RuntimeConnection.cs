using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Services;

public enum RuntimeConnectionState
{
    Connecting,
    Online,
    Offline
}

/// <summary>Where the currently displayed telemetry came from.</summary>
public enum TelemetryOrigin
{
    None,

    /// <summary>The authoritative sample the thermal controller is acting on.</summary>
    ThermalSession,

    /// <summary>An explicit full diagnostic acquisition.</summary>
    DiagnosticSnapshot,

    /// <summary>A provider-only sample acquired through Runtime Core.</summary>
    ProviderSample
}

public sealed record RuntimeCommandOutcome(bool Succeeded, string Message)
{
    /// <summary>The same in fewer words, or null when the message is short enough itself.</summary>
    public string? Brief { get; init; }

    /// <summary>It worked, and the laptop was in the state asked for already.</summary>
    public bool ChangedNothing { get; init; }

    /// <summary>
    /// It worked, but not as someone who asked for it would expect. So it is no success, and it is
    /// said also when the service locked itself meanwhile.
    /// </summary>
    public bool IsNews { get; init; }

    /// <summary>
    /// What to say in front of the reason instead of what did not happen, or null. A refusal can mean
    /// that there was nothing to do.
    /// </summary>
    public string? Failure { get; init; }

    public static RuntimeCommandOutcome Ok(string message) => new(true, message);

    public static RuntimeCommandOutcome Fail(string message) => new(false, message);
}

/// <summary>Something that the service ended by itself, and locked nothing with it.</summary>
/// <param name="Who">"Dynamic" or "Fixed".</param>
/// <param name="Because">The service's one word for it. It may know more of them than the app.</param>
/// <param name="At">
/// When the service noticed it, or null when it does not say. After a sleep that is when the laptop
/// woke, so nothing here tells when it fell asleep.
/// </param>
public sealed record EndingWithoutLock(string Who, string Because, DateTimeOffset? At);

/// <summary>
/// Owns the single conversation with Runtime Core: a bounded sequential poll loop while
/// connected, a conservative read-only reconnect probe while offline, and a one-at-a-time
/// gate for state-changing commands. Failed state-changing commands are never retried.
/// </summary>
public sealed class RuntimeConnection : INotifyPropertyChanged, IDisposable
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultReconnectInterval = TimeSpan.FromSeconds(5);

    /// <summary>Telemetry older than this is presented as stale rather than live.</summary>
    public static readonly TimeSpan StaleTelemetryThreshold = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long after launch a runtime that has never answered is presented as still starting
    /// rather than as offline.
    /// </summary>
    /// <remarks>
    /// The UI is registered to start at sign-in, which is exactly when the Runtime service is
    /// itself still coming up — the service uses delayed automatic start so it does not
    /// contend with logon. Without this window the very first probe fails and the panel would
    /// greet every login with a hard error that resolves itself seconds later. This changes
    /// presentation only: the connection state, and therefore every command gate, is
    /// unaffected, and the existing 5-second read-only probe keeps its cadence.
    /// </remarks>
    public static readonly TimeSpan StartupGracePeriod = TimeSpan.FromSeconds(90);

    /// <summary>
    /// The same after a start of Windows, counted from that. The later of the two ends the waiting.
    /// </summary>
    /// <remarks>
    /// Windows starts the service late. It was once still stopped after two minutes, and running by
    /// 166 seconds (docs/engineering-log.md).
    /// </remarks>
    public static readonly TimeSpan ServiceDueAfterWindowsStart = TimeSpan.FromMinutes(4);

    /// <summary>How long a "not ready to start Dynamic" answer stands before it is asked again.</summary>
    /// <remarks>
    /// What blocks a start can go away by itself: the CPU cools down, or the driver catches up
    /// with a performance change. The answer costs a full qualification, so not on every poll.
    /// </remarks>
    public static readonly TimeSpan ReadinessRetryInterval = TimeSpan.FromSeconds(10);

    /// <summary>How often the app looks who has the fans while one of its windows is open.</summary>
    /// <remarks>
    /// Without a session nothing tells the app that another program or a key changed something.
    /// A look only reads and takes about 0.2 seconds. Not for the icon near the clock alone.
    /// </remarks>
    public static readonly TimeSpan LookInterval = TimeSpan.FromSeconds(10);

    /// <summary>An answer older than this no longer says how things are.</summary>
    public static readonly TimeSpan OldestKnownAnswer = TimeSpan.FromSeconds(25);

    /// <summary>A real fan speed older than this is not shown.</summary>
    public static readonly TimeSpan OldestFanSpeed = TimeSpan.FromSeconds(15);

    /// <summary>
    /// For how long the service tries by itself to give the fans back after a pause
    /// (StandstillWatch.CountsFor). After that only a press does.
    /// </summary>
    public static readonly TimeSpan OwnTriesOfTheService = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long after a performance change the driver may still name the limits from before.
    /// </summary>
    /// <remarks>The service waits as long. Nobody has measured it.</remarks>
    public static readonly TimeSpan LimitsSettleTime = BladeRuntime.GpuLimitConfirmationInterval;

    private static readonly TimeSpan DefaultAgeCheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often one reading asks at most. The laptop sometimes answers without values, and the service
    /// takes those for a mode or a level that is not on.
    /// </summary>
    private const int MaximumQuestions = 3;

    private const string NoTwoAnswersAlike = "The laptop gave a different answer each time.";

    private const int EventTickDivisor = 2;

    /// <summary>
    /// How many answers one poll looks through for a change. Dynamic writes a few lines a second,
    /// so one is nearly always enough, and what is left is looked through a second later.
    /// </summary>
    private const int MaximumAnswersLookedThrough = 8;

    private const string Connecting = "Connecting to the BladeControl service.";

    private const string NoAnswer = "The service did not answer.";

    internal const string WaitWhileGivingBack =
        "BladeControl is giving the fans back to the laptop. Wait a moment.";

    private const string NotConnected =
        "Not connected to the BladeControl service. It can't tell you who controls the fans.";

    private readonly IRuntimeUiClient _client;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _reconnectInterval;
    private readonly TimeSpan _startupGracePeriod;
    private readonly TimeSpan _ageCheckInterval;
    private readonly LaptopLooks _looks;
    private readonly Func<TimeSpan>? _sinceWindowsStarted;

    /// <summary>
    /// Null when a clock of the day was handed in without a steady one: then nobody can tell a jump of
    /// that clock from a pause.
    /// </summary>
    private readonly OwnStandstill? _standstill;

    /// <summary>
    /// The real clock counts only while the app's own loops run. Without them nothing beats, and the
    /// time between two polls means nothing.
    /// </summary>
    private volatile bool _beats;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly object _startSync = new();

    private Task? _loop;
    private Task? _ageLoop;
    private long _tick;
    private long _eventCursor;
    private long _stopsAsked;
    private long _commandsSent;
    private DateTimeOffset? _lastTelemetryTimestamp;
    private RuntimeConnectionState _state = RuntimeConnectionState.Connecting;
    private RuntimeStatusDto? _status;

    /// <summary>
    /// When the question was asked whose answer <see cref="Status"/> is. An answer can come hours later,
    /// when the laptop slept in between, and says how things were when it was asked for. If it names an
    /// end that came after the question, it is as new as that end.
    /// </summary>
    private long _statusAskedAtTicks;

    /// <summary>
    /// When that question was asked, whatever the answer names. A fan speed from before a sleep would
    /// look new if it counted from an end that came after the question.
    /// </summary>
    private long _fanSpeedAskedAtTicks;
    private long _commandSentAtTicks;

    /// <summary>The same two moments by <see cref="SteadyNow"/>.</summary>
    private long _fanSpeedAskedAtSteadyTicks;
    private long _commandSentAtSteadyTicks;
    private ThermalTelemetrySampleDto? _telemetry;
    private TelemetryOrigin _telemetryOrigin;
    private PerformanceStateDto? _performance;
    private FanStateDto? _fan;
    private FanStateDto? _fixedFan;
    private RuntimeDoctorReportDto? _doctor;
    private ReportedDecision? _decision;
    private volatile bool _decisionsWanted;
    private string? _transportError;
    private string? _lastReadError;
    private long _performanceReadAtTicks;

    /// <summary>
    /// Changes of the mode or the levels noticed so far, and how many of them the last reading was
    /// asked for after. While the two are the same, that reading still holds.
    /// </summary>
    private long _performanceChanges;
    private long _performanceReadAfterChanges = -1;
    private long _performanceNotReadAfterChanges = -1;

    /// <summary>
    /// The last answer that counted, and how many times mode, levels or fans may have changed: each
    /// command counts at both of its ends, and every change that is noticed.
    /// </summary>
    private volatile CountedAnswer? _lastCounted;
    private long _possibleChanges;

    /// <summary>
    /// The readings of the laptop in the order in which they were asked for: how many there were,
    /// which one is on screen, and which one read everything last. The regular looks count, but a
    /// look that fails is not made up for, so it is never the last one here.
    /// </summary>
    private readonly object _readingSync = new();
    private long _readings;
    private long _readingShown;
    private long _lastFullReading;

    /// <summary>The lines of the service that runs now. A new one for every start of it.</summary>
    private volatile ServiceLines _lines = new();

    /// <summary>
    /// A command that changes the mode or the levels is on its way, how many have ended, and how
    /// many of those the last status was asked for after. Dynamic can have new limits with each.
    /// </summary>
    private volatile bool _isPerformanceChanging;
    private long _performanceCommandsEnded;
    private long _statusAskedAfterCommands;
    private int _commandInFlight;
    private bool? _recordOrder;
    private volatile bool _doctorRefreshRequired = true;
    private volatile bool _profilesRefreshRequired = true;
    private volatile bool _statusConnected;
    private string? _lastPolledState;
    private bool _wasFixedWatched;
    private DateTimeOffset? _lastFixedEndedAt;
    private DateTimeOffset? _lastDynamicEndedAt;
    private LastOn _lastOn;
    private long _lastPerformanceApplyCount;
    private DateTimeOffset _doctorAskedAt;
    private volatile bool _hasEverConnected;
    private DateTimeOffset? _startedAt;
    private bool _disposed;

    /// <param name="client">The service.</param>
    /// <param name="dispatcher">Gets to the UI thread.</param>
    /// <param name="pollInterval">Between two polls while online.</param>
    /// <param name="reconnectInterval">Between two polls while offline.</param>
    /// <param name="now">The clock of the day. Every age is judged by it.</param>
    /// <param name="startupGracePeriod"><see cref="StartupGracePeriod"/>.</param>
    /// <param name="ageCheckInterval">Between two looks at what has become too old.</param>
    /// <param name="steadyClock">
    /// A clock that nobody can set, to notice that the app itself stood still. Null for the real one, or
    /// for none when <paramref name="now"/> is not the real one either.
    /// </param>
    /// <param name="sinceWindowsStarted">How long Windows runs. Null when that is not to count.</param>
    public RuntimeConnection(
        IRuntimeUiClient client,
        IUiDispatcher dispatcher,
        TimeSpan? pollInterval = null,
        TimeSpan? reconnectInterval = null,
        Func<DateTimeOffset>? now = null,
        TimeSpan? startupGracePeriod = null,
        TimeSpan? ageCheckInterval = null,
        Func<TimeSpan>? steadyClock = null,
        Func<TimeSpan>? sinceWindowsStarted = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _reconnectInterval = reconnectInterval ?? DefaultReconnectInterval;
        _startupGracePeriod = startupGracePeriod ?? StartupGracePeriod;
        _ageCheckInterval = ageCheckInterval ?? DefaultAgeCheckInterval;
        _looks = new LaptopLooks(_now);
        _sinceWindowsStarted = sinceWindowsStarted;
        _beats = steadyClock is not null;
        if (steadyClock is not null || now is null)
        {
            _standstill = new OwnStandstill(
                steadyClock ?? (() => Stopwatch.GetElapsedTime(0)));
        }
    }

    /// <summary>
    /// True while the runtime has never answered and we are still inside the startup grace
    /// window, or Windows has only just started — i.e. the service is plausibly still starting
    /// rather than absent.
    /// </summary>
    /// <remarks>
    /// Presentation only. Callers must keep using <see cref="State"/> for gating: this is
    /// deliberately true while the connection is Offline, and commands must stay disabled.
    /// Becomes permanently false after the first successful connection, so a runtime that
    /// later goes away is reported as the genuine fault it is.
    /// </remarks>
    public bool IsAwaitingRuntimeStartup =>
        !_hasEverConnected &&
        State != RuntimeConnectionState.Online &&
        _startedAt is { } started &&
        (_now() - started < _startupGracePeriod ||
            _sinceWindowsStarted?.Invoke() < ServiceDueAfterWindowsStart);

    /// <summary>
    /// True as long as the first line says "Connecting": the service may still be starting, or has not
    /// been heard of at all yet. Nothing calls it offline then. An attempt to connect again is not a
    /// first start: the trouble stays on screen meanwhile.
    /// </summary>
    public bool IsStillConnecting => !IsOnline &&
        (IsAwaitingRuntimeStartup || (Status is null && TransportError is null));

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised on the UI thread after every poll tick, successful or not, and when an answer has
    /// become too old while a request gets none.
    /// </summary>
    public event Action? Updated;

    /// <summary>
    /// Raised on the UI thread about once a second, also while a request gets no answer.
    /// </summary>
    public event Action? TimePassed;

    /// <summary>
    /// Raised on the UI thread when the runtime changes to an emergency or a fault, once per change,
    /// with everything its status says already in place.
    /// </summary>
    public event Action? Locked;

    /// <summary>Raised on the UI thread with newly observed runtime events, in order.</summary>
    public event Action<IReadOnlyList<RuntimeEventDto>, bool>? EventsReceived;

    /// <summary>Raised when Runtime Core's event sequence moved backwards after a restart.</summary>
    public event Action? EventStreamReset;

    /// <summary>Raised on the UI thread once per distinct telemetry timestamp.</summary>
    public event Action<ThermalTelemetrySampleDto>? TelemetryObserved;

    public IRuntimeUiClient Client => _client;

    /// <summary>The time by the clock that every age here is judged by.</summary>
    public DateTimeOffset Now => _now();

    public RuntimeConnectionState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public bool IsOnline => _state == RuntimeConnectionState.Online;

    public RuntimeStatusDto? Status
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value))
            {
                Raise(nameof(RuntimeStateName));
                Raise(nameof(SaysFanSpeed));
                RaiseGating();
            }
        }
    }

    /// <summary>
    /// The service is one that reads the real fan speed, also while it has no number. An older one never
    /// says so. Before the first answer it is taken for one that does.
    /// </summary>
    public bool SaysFanSpeed => _status is null || _status.FanSpeed is not null;

    /// <summary>
    /// How old the last good reading of the real fan speed is, or null when there is none that may be
    /// shown: older than <see cref="OldestFanSpeed"/>, or from before the app stood still.
    /// </summary>
    /// <remarks>
    /// The service says how old it was when it answered. The answer can have been on its way for long,
    /// so the time since the question is added. The longer one of the two clocks counts: when the clock of
    /// the day was set back meanwhile, it can say less than really passed.
    /// </remarks>
    public TimeSpan? FanSpeedAge
    {
        get
        {
            if (!IsOnline ||
                IsAfterWaking ||
                _status?.FanSpeed?.AgeSeconds is not { } seconds ||
                seconds < 0 ||
                seconds > OldestFanSpeed.TotalSeconds)
            {
                return null;
            }

            // First by itself: a clock that was set back gives a time that nothing can be added to.
            TimeSpan sinceAsked = Elapsed(
                new DateTimeOffset(Interlocked.Read(ref _fanSpeedAskedAtTicks), TimeSpan.Zero),
                _now());
            TimeSpan steadily = SteadyNow -
                TimeSpan.FromTicks(Interlocked.Read(ref _fanSpeedAskedAtSteadyTicks));
            if (steadily > sinceAsked)
            {
                sinceAsked = steadily;
            }

            if (sinceAsked > OldestFanSpeed)
            {
                return null;
            }

            TimeSpan age = TimeSpan.FromSeconds(seconds) + sinceAsked;
            return age <= OldestFanSpeed ? age : null;
        }
    }

    /// <summary>
    /// How fast the fans really turn, or null when no number may be shown. One of the two can be missing.
    /// It is only shown: no colour, warning, sentence or lock hangs on it.
    /// </summary>
    public FanSpeed? RealFans =>
        FanSpeedAge is not null && _status?.FanSpeed is { } speed &&
        (speed.Fan1Rpm is not null || speed.Fan2Rpm is not null)
            ? speed
            : null;

    public ThermalTelemetrySampleDto? Telemetry
    {
        get => _telemetry;
        private set => Set(ref _telemetry, value);
    }

    public TelemetryOrigin TelemetryOrigin
    {
        get => _telemetryOrigin;
        private set => Set(ref _telemetryOrigin, value);
    }

    public PerformanceStateDto? Performance
    {
        get => _performance;
        private set => Set(ref _performance, value);
    }

    public FanStateDto? Fan
    {
        get => _fan;
        private set => Set(ref _fan, value);
    }

    public RuntimeDoctorReportDto? Doctor
    {
        get => _doctor;
        private set => Set(ref _doctor, value);
    }

    /// <summary>
    /// Mode, levels and who has the fans, from a reading that is not too old, while the service
    /// is Stopped. Null means not known.
    /// </summary>
    /// <remarks>
    /// <see cref="Performance"/> and <see cref="Fan"/> keep the last reading however old it is.
    /// Kept fresh only while a window is open (<see cref="SetWindowOnScreen"/>).
    /// </remarks>
    public PerformanceStateDto? KnownState =>
        ServiceAnswers && RuntimeStateName is "Stopped" ? _looks.Known : null;

    /// <summary>
    /// True while <see cref="KnownState"/> is only not known yet: the service has just stopped, a
    /// change was just made, or a window was just opened.
    /// </summary>
    public bool IsReadingFans =>
        ServiceAnswers && RuntimeStateName is "Stopped" && _looks.IsReading;

    /// <summary>Where Dynamic acts on the CPU. Null means not known.</summary>
    public HandoverLimits? CpuLimits => ServiceAnswers ? _status?.CpuLimits : null;

    /// <summary>Where Dynamic acts on the GPU, in the mode that is on. Null means not known.</summary>
    /// <remarks>
    /// While Dynamic runs, or a Fixed is watched, these are the limits it uses. While nothing does
    /// they come from the readiness report, and only once the app's own looks tie them to a mode. In
    /// every other state nothing is read, so they are not known. The service moves its limits before
    /// it answers a change of the mode, so from the request until the next status nobody can say.
    /// </remarks>
    public HandoverLimits? GpuLimits => !ServiceAnswers
        ? null
        : RuntimeStateName is "Running" || IsFixedWatched
            ? !_isPerformanceChanging &&
                Interlocked.Read(ref _statusAskedAfterCommands) ==
                    Interlocked.Read(ref _performanceCommandsEnded)
                ? _status?.GpuLimits
                : null
        : RuntimeStateName is "Stopped" ? _looks.GpuLimits
        : null;

    /// <summary>
    /// True while <see cref="GpuLimits"/> are only not known yet, because nothing holds the fans and the
    /// app is still finding out which limits belong to the mode. False once that has failed or takes too
    /// long.
    /// </summary>
    public bool AreGpuLimitsOnTheirWay =>
        ServiceAnswers &&
        RuntimeStateName is "Stopped" &&
        !IsFixedWatched &&
        _looks.AreLimitsOnTheirWay;

    /// <summary>
    /// Whether the service says that a new Stop would hand the fans over or try to again. False
    /// also when it does not say.
    /// </summary>
    public bool StopWouldHandOver => ServiceAnswers && _status?.StopWouldHandOver == true;

    /// <summary>
    /// A fault that is no lock: there was no emergency, and a Stop that works leaves everything free.
    /// </summary>
    public bool StopCouldEndFault => ServiceAnswers && !IsAfterWaking && SaysStopCouldEndFault;

    private bool SaysStopCouldEndFault =>
        RuntimeStateName is "Faulted" &&
        _status?.StopWouldHandOver == true &&
        string.IsNullOrWhiteSpace(_status.EmergencyStatus);

    /// <summary>
    /// The service is still giving the fans back by itself after a pause, and nothing is wrong yet. It
    /// says "Faulted" meanwhile, because the laptop has not confirmed it.
    /// </summary>
    /// <remarks>
    /// Only what makes that certain counts. After a changed clock or a change from outside it does not
    /// try, or does not say so, and that is a fault at once. After a press that was cut it can be one at
    /// once: it says so only after a new speed for a watched Fixed. A press that failed has another reason.
    /// </remarks>
    public bool IsGivingBack =>
        ServiceAnswers &&
        TriedByItselfSince is { } since &&
        Elapsed(since, _now()) <= OwnTriesOfTheService;

    /// <summary>
    /// Since when the service has been giving the fans back by itself, by its last word. Null when it
    /// does not, or does not say so. Whether it still does is a question of time.
    /// </summary>
    private DateTimeOffset? TriedByItselfSince =>
        SaysStopCouldEndFault &&
        LastEnding is { Because: DynamicEnding.Pause, At: { } at } &&
        _status?.LastFailureReason?.StartsWith(
            ServiceSentence.WasInterrupted,
            StringComparison.Ordinal) == true
            ? at
            : null;

    /// <summary>
    /// The app stood still while the service was giving the fans back. That was no fault yet, and before
    /// the next answer nobody knows whether it is one now.
    /// </summary>
    private bool StoodStillWhileGivingBack =>
        TriedByItselfSince is { } since &&
        _standstill?.SinceItRan is { } sinceItRan &&
        Elapsed(since, _now()) is var age &&
        age != TimeSpan.MaxValue &&
        age - sinceItRan <= OwnTriesOfTheService;

    /// <summary>
    /// The service says "Faulted", but nothing is wrong as far as anybody knows: it is still giving the
    /// fans back, or was before the app stood still. Nobody is alarmed meanwhile.
    /// </summary>
    public bool IsNoFaultYet => IsLocked && (IsGivingBack || IsAfterWaking);

    /// <summary>
    /// What the service has ended last by itself without a lock, when nothing was started since. Null
    /// also with a service that is too old to say it.
    /// </summary>
    public EndingWithoutLock? LastEnding => EndingIn(_status);

    private static EndingWithoutLock? EndingIn(RuntimeStatusDto? answer)
    {
        if (answer is not { FixedProtection: { } protection } status)
        {
            return null;
        }

        EndingWithoutLock? ofFixed = protection.EndedBecause is { } because
            ? new EndingWithoutLock("Fixed", because, protection.EndedAt)
            : null;
        return status.DynamicEnding is { } ending &&
            (ofFixed is null || ofFixed.At is not { } at || ending.EndedAt >= at)
                ? new EndingWithoutLock("Dynamic", ending.EndedBecause, ending.EndedAt)
                : ofFixed;
    }

    /// <summary>
    /// <see cref="StopCouldEndFault"/> by the last word of a service that does not answer now, or has
    /// not since the app stood still. It was no lock then, and nobody knows whether that still holds.
    /// </summary>
    public bool StopCouldHaveEndedFault =>
        IsOnline &&
        (!ServiceAnswers || IsAfterWaking) &&
        SaysStopCouldEndFault;

    /// <summary>
    /// A fault or an emergency in which a Stop is about a Fixed: that was on last.
    /// </summary>
    /// <remarks>
    /// The service does not say which of the two it was. What the app saw before does. An older
    /// service does not say either when a Fixed ended: with it, one may still be on, or the
    /// service has run no Dynamic since it started.
    /// </remarks>
    public bool StopEndsFixed => IsAfterEmergency
        ? CanWatchFixed && _lastOn == LastOn.Fixed
        : RuntimeStateName is "Faulted" &&
            (_status?.FixedProtection is null
                ? MayFixedBeOn || _status?.SessionId is null
                : WasFixedLast(_status));

    /// <summary>
    /// After an emergency that began before the app looked. The service does not say whether Dynamic or
    /// Fixed was on. With an older one it can only have been Dynamic: its Fixed has no emergency.
    /// </summary>
    public bool StopEndsSomethingNotSeen =>
        IsAfterEmergency && CanWatchFixed && _lastOn == LastOn.Nobody;

    private bool IsAfterEmergency =>
        RuntimeStateName is "EmergencyHandoff" ||
        (RuntimeStateName is "Faulted" && !string.IsNullOrWhiteSpace(_status?.EmergencyStatus));

    /// <summary>
    /// What the button that stops is called, in every text that names it after an emergency or in a
    /// fault.
    /// </summary>
    public string StopName => StopEndsFixed ? "Stop Fixed"
        : StopEndsSomethingNotSeen ? "Stop fan control"
        : "Stop Dynamic";

    /// <summary>
    /// How often Stop was pressed in either window. A change that ended Dynamic is told from
    /// a Stop by it: the service is Stopped after both.
    /// </summary>
    public long StopsAsked => Interlocked.Read(ref _stopsAsked);

    /// <summary>The stress test, which ends before the laptop is changed. Null without one.</summary>
    public IEndsBeforeAChange? RunningTest { get; set; }

    /// <summary>How many commands of either window were sent.</summary>
    public long CommandsSent => Interlocked.Read(ref _commandsSent);

    /// <summary>Before the Stop is sent, so that no poll can see its end first.</summary>
    internal void NoticeStop() => Interlocked.Increment(ref _stopsAsked);

    /// <summary>
    /// Online, and the last status is not too old: a request has no deadline, so a service that
    /// hangs stays online.
    /// </summary>
    public bool ServiceAnswers =>
        IsOnline &&
        Elapsed(
            new DateTimeOffset(Interlocked.Read(ref _statusAskedAtTicks), TimeSpan.Zero),
            _now()) <= OldestKnownAnswer;

    /// <summary>
    /// The app has just stood still for a while, for example in a sleep, and what the service said
    /// before is too old to count. Its new answer is a moment away, so nothing is called unknown yet.
    /// </summary>
    /// <remarks>
    /// Not in an emergency or a fault, whose words stay, and not with an older service. What was no fault
    /// yet before the pause (<see cref="IsNoFaultYet"/>) does not become one by it, however short it was.
    /// It is a question of its own beside <see cref="IsReadingFans"/>, which asks about the laptop and
    /// not the service.
    /// </remarks>
    public bool IsAfterWaking =>
        IsWaitingAfterWaking &&
        (IsLocked ? StoodStillWhileGivingBack && !IsGivingBack : !ServiceAnswers);

    /// <summary><see cref="IsAfterWaking"/>, also in an emergency and while the last answer counts.</summary>
    internal bool IsWaitingAfterWaking => IsOnline && CanWatchFixed && _standstill?.IsWaiting == true;

    /// <summary>
    /// Mode and levels while Dynamic runs, or null when not known. The service reports every change
    /// made during a session, so a reading holds until it does, or until the app makes one.
    /// </summary>
    public PerformanceStateDto? PerformanceInSession =>
        ServiceAnswers && RuntimeStateName is "Running" && !_isPerformanceChanging &&
        Interlocked.Read(ref _performanceReadAfterChanges) ==
            Interlocked.Read(ref _performanceChanges)
            ? _performance
            : null;

    /// <summary>
    /// True while <see cref="PerformanceInSession"/> is only not known yet: the laptop is being read, or
    /// is about to be. False once that has failed, until the next change. While the service is Stopped,
    /// <see cref="IsReadingFans"/> says it for the mode and the fans together.
    /// </summary>
    public bool IsReadingPerformanceInSession =>
        ServiceAnswers && RuntimeStateName is "Running" && PerformanceInSession is null &&
        Interlocked.Read(ref _performanceReadAfterChanges) !=
            Interlocked.Read(ref _performanceChanges) &&
        Interlocked.Read(ref _performanceNotReadAfterChanges) !=
            Interlocked.Read(ref _performanceChanges);

    /// <summary>
    /// What the service decided last while Dynamic runs. Null when it is too old, from another
    /// session, or not asked for (<see cref="SetDecisionsOnScreen"/>).
    /// </summary>
    public ReportedDecision? LatestDecision =>
        ServiceAnswers && RuntimeStateName is "Running" &&
        _decision is { } latest &&
        latest.SessionId == _status?.SessionId &&
        Elapsed(latest.Decision.Timestamp, _now()) <= StaleTelemetryThreshold
            ? latest
            : null;

    /// <summary>The transport failure that took the connection offline, if any.</summary>
    public string? TransportError
    {
        get => _transportError;
        private set => Set(ref _transportError, value);
    }

    /// <summary>
    /// The most recent rejection of a read operation. Runtime Core refuses reads during
    /// Starting/Stopping/EmergencyHandoff transitions; that is not a disconnect.
    /// </summary>
    public string? LastReadError
    {
        get => _lastReadError;
        private set => Set(ref _lastReadError, value);
    }

    public bool IsCommandInFlight => Volatile.Read(ref _commandInFlight) != 0;

    public bool CanIssueCommand => IsOnline && !IsCommandInFlight;

    /// <summary>
    /// What the service's record is being switched to while that order is on its way, otherwise null.
    /// </summary>
    public bool? RecordOrder
    {
        get => _recordOrder;
        private set => Set(ref _recordOrder, value);
    }

    public string? RuntimeStateName => _status?.State;

    /// <summary>
    /// Runtime Core accepts direct fan profile writes only while it is Stopped
    /// (BladeRuntime.EnsureStaticOperationAllowed), so those controls are disabled during a
    /// thermal session and during every transition rather than failing at the hardware. The mode
    /// and the levels have <see cref="CanApplyPerformance"/>.
    /// </summary>
    public bool CanApplyStaticProfile =>
        CanIssueCommand && string.Equals(RuntimeStateName, "Stopped", StringComparison.Ordinal);

    public string? StaticProfileBlockedReason
    {
        get
        {
            if (!IsOnline)
            {
                return IsAwaitingRuntimeStartup ? Connecting : NotConnected;
            }

            if (IsCommandInFlight)
            {
                return "Another change is still being applied.";
            }

            return RuntimeStateName switch
            {
                "Stopped" => null,
                "Running" => "Stop Dynamic before changing the fans.",
                "Starting" => "Dynamic is starting. Wait a moment.",
                "Stopping" => "Dynamic is stopping. Wait a moment.",
                "EmergencyHandoff" => LockedByEmergency,
                "Faulted" when !string.IsNullOrWhiteSpace(_status?.EmergencyStatus) =>
                    LockedByEmergency,
                "Faulted" when IsGivingBack => WaitWhileGivingBack,
                "Faulted" when StopCouldEndFault =>
                    $"Press {StopName} first. Diagnostics has the reason.",
                "Faulted" when StopCouldHaveEndedFault => "The service does not answer right now.",
                "Faulted" => "Locked by a fault. Diagnostics has the reason.",
                null => "Waiting for the BladeControl service.",
                { } state => $"The BladeControl service is in an unknown state ({state})."
            };
        }
    }

    /// <summary>
    /// The mode and the levels can also be changed while Dynamic runs or a watched Fixed is on: the
    /// service keeps it on (BladeRuntime.EnsurePerformanceOperationAllowed), unless it says that it
    /// would refuse.
    /// </summary>
    public bool CanApplyPerformance => CanIssueCommand && PerformanceBlockedReason is null;

    /// <remarks>
    /// A change sent to a service that hangs would lock Stop for as long as it hangs.
    /// </remarks>
    public string? PerformanceBlockedReason =>
        !CanIssueCommand || RuntimeStateName is not ("Running" or "Stopped") ? StaticProfileBlockedReason
        : IsDynamicOrWatchedFixed && !ServiceAnswers ? "The service does not answer right now."
        : WhyChangeIsLocked;

    /// <summary>
    /// <see cref="PerformanceBlockedReason"/> when it is that the service would refuse a change now,
    /// or that nobody can tell. Null when something else locks the mode, or nothing does.
    /// </summary>
    public string? PerformanceChangeBlockedReason =>
        CanIssueCommand &&
        RuntimeStateName is "Running" or "Stopped" &&
        (!IsDynamicOrWatchedFixed || ServiceAnswers)
            ? WhyChangeIsLocked
            : null;

    /// <summary>Why these Custom levels cannot be applied, where every other change can be.</summary>
    public string? LevelsBlockedReason(string cpuLevel, string gpuLevel) =>
        _status?.PerformanceChange is { } change
            ? PerformanceChangeWords.WhyLevelsLocked(change, cpuLevel, gpuLevel, WasFixedWatched)
            : null;

    /// <remarks>
    /// The service's verdict counts in whatever state it sends one. Without one, a change while
    /// Dynamic runs or Fixed is watched could end it, and nobody would have said so.
    /// </remarks>
    private string? WhyChangeIsLocked =>
        _status?.PerformanceChange is null && !IsDynamicOrWatchedFixed ? null
        : _telemetry is null || IsTelemetryStale ? PerformanceChangeWords.CannotTell(WasFixedWatched)
        : PerformanceChangeWords.WhyLocked(
            _status?.PerformanceChange,
            WasFixedWatched,
            RunningTest?.IsRunning == true);

    /// <summary>
    /// The service's one loop is at work, by its last word: it reads the temperature, follows it with
    /// the fans or watches them, and hands over when it gets too hot.
    /// </summary>
    public bool IsDynamicOrWatchedFixed => RuntimeStateName is "Running" || WasFixedWatched;

    private const string LockedByEmergency =
        "Locked after an emergency. Restart Windows. Choose Restart, not Shut down.";

    /// <summary>
    /// True while a standalone Fixed profile holds the fans. Only the runtime's own status can
    /// say so; the separately read fan state has no timestamp.
    /// </summary>
    public bool IsFixedInForce =>
        IsOnline &&
        RuntimeStateName is "Stopped" &&
        string.Equals(_status?.CurrentProfile, "Fan/Fixed", StringComparison.Ordinal);

    /// <summary>
    /// The service watches the temperature while a Fixed holds the fans, and speeds them up when it
    /// gets too hot. It is "Stopped" then: "Running" is only Dynamic.
    /// </summary>
    public bool IsFixedWatched => ServiceAnswers && WasFixedWatched;

    /// <summary>
    /// <see cref="IsFixedWatched"/> by the last word of a service that may be silent or gone since.
    /// Whether anything watches now is not known then.
    /// </summary>
    public bool WasFixedWatched =>
        RuntimeStateName is "Stopped" && _status?.FixedProtection?.IsWatching == true;

    /// <summary>
    /// The service is one that watches a Fixed. An older one never says so, and with it nothing may be
    /// promised.
    /// </summary>
    public bool CanWatchFixed => _status?.FixedProtection is not null;

    /// <summary>The speed heat has raised both fans to while a Fixed is watched, or null.</summary>
    public int? FixedRaisedTo =>
        IsFixedWatched ? _status?.FixedProtection?.RaisedToRpm : null;

    /// <summary>
    /// True while a Fixed speed is in force, and after a fault or a lost connection for as long as
    /// nobody can say that it ended.
    /// </summary>
    public bool MayFixedBeOn { get; private set; }

    /// <summary>The Fixed speeds in force, or null when there are none.</summary>
    /// <remarks>
    /// The speeds that were chosen, as the service names them while it watches: what is read from the
    /// laptop is higher while heat holds the fans up. When it does not watch, a change failed, and
    /// nobody knows which speeds hold. An older service names one number, the higher of the two fans.
    /// The fan state has both, so it is used whenever it agrees with that number.
    /// </remarks>
    public (int Fan1, int Fan2)? FixedTargetsInForce =>
        !IsFixedInForce ? null
        : _status?.FixedProtection is { } protection
            ? protection is { IsWatching: true, ChosenFan1Rpm: { } fan1, ChosenFan2Rpm: { } fan2 }
                ? (fan1, fan2)
                : null
        : _status?.CurrentEffectiveFanTargetRpm is not { } target
            ? null
            : _fixedFan is { } fan && AreFixedSpeeds(fan, target)
                ? (fan.Fan1Rpm, fan.Fan2Rpm)
                : (target, target);

    private static bool AreFixedSpeeds(FanStateDto fan, int target) =>
        fan is { Fan1Rpm: > 0, Fan2Rpm: > 0 } && Math.Max(fan.Fan1Rpm, fan.Fan2Rpm) == target;

    /// <summary>
    /// Start is offered only from a stopped runtime with qualified thermal ownership, and not
    /// while Fixed holds the fans: the runtime refuses to start over it.
    /// </summary>
    public bool CanStartThermalControl =>
        CanIssueCommand &&
        IsThermalOwnershipReady &&
        !IsFixedInForce &&
        string.Equals(RuntimeStateName, "Stopped", StringComparison.Ordinal);

    public string? ThermalStartBlockedReason => CanStartThermalControl
        ? null
        : ServiceAnswers && RuntimeStateName is "Running"
            ? "Dynamic is already running."
            : StaticProfileBlockedReason ??
                (!IsFixedInForce ? WhyNotDynamic?.ToString()
                : InUse.NamesFixed(this)
                    ? "Fixed is on. Return to Firmware first, then start Dynamic."
                    : "A Fixed speed may still be on. Return to Firmware first, then start Dynamic.");

    /// <summary>
    /// What the service's report says is missing, or that there is no report yet. Null while something
    /// else keeps Dynamic from starting, or nothing does.
    /// </summary>
    public MissingForDynamic? WhyNotDynamic =>
        StaticProfileBlockedReason is null && !IsFixedInForce && !IsThermalOwnershipReady
            ? MissingForDynamic.For(_doctor, InUse.Cooling(this) == CoolingMode.FirmwareAuto)
            : null;

    /// <summary>
    /// What the service's report says is missing for a new Fixed. Null while nothing is known to be
    /// missing or something else is in the way, and while a Fixed may be on: a new speed is never
    /// locked. An older service starts Fixed without looking at any of it.
    /// </summary>
    public MissingForDynamic? WhyNotFixed =>
        CanWatchFixed && StaticProfileBlockedReason is null && !MayFixedBeOn
            ? MissingForDynamic.ForFixed(_doctor, InUse.Cooling(this) == CoolingMode.FirmwareAuto)
            : null;

    public bool CanApplyFixed => CanApplyStaticProfile && WhyNotFixed is null;

    public bool CanStopThermalControl =>
        CanIssueCommand &&
        RuntimeStateName is "Running" or "Faulted" or "EmergencyHandoff";

    /// <summary>
    /// The service takes no change now. After an emergency that lasts until Windows restarts, and in a
    /// fault without one until a Stop works or the service starts anew.
    /// </summary>
    public bool IsLocked => IsOnline && RuntimeStateName is "Faulted" or "EmergencyHandoff";

    /// <summary>
    /// Whether anything chosen could be applied later. A command on its way does not count
    /// against it: that is over in a moment.
    /// </summary>
    public bool CanChoose => IsOnline && !IsLocked;

    /// <summary>The service refuses to read the laptop in every other state.</summary>
    public bool CanRefreshProfiles => IsOnline && RuntimeStateName is "Stopped" or "Running";

    public long EventCursor => Interlocked.Read(ref _eventCursor);

    public long TickCount => Interlocked.Read(ref _tick);

    /// <summary>Age of the displayed telemetry sample, or null when there is none.</summary>
    public TimeSpan? TelemetryAge => _telemetry is null
        ? null
        : _now() - _telemetry.Timestamp;

    public bool IsTelemetryStale
    {
        get
        {
            if (_telemetry is null)
            {
                return false;
            }

            return !IsOnline || TelemetryAge > StaleTelemetryThreshold;
        }
    }

    /// <summary>
    /// True when Runtime Core has qualified thermal ownership. Until the doctor report has
    /// been read this is false, so Start Dynamic Cooling stays disabled by default.
    /// </summary>
    public bool IsThermalOwnershipReady => _doctor?.ThermalOwnershipReady == true;

    /// <summary>The service's own reasons, for Diagnostics. See <see cref="WhyNotDynamic"/>.</summary>
    public string ThermalReadinessReason
    {
        get
        {
            if (!IsOnline)
            {
                return IsAwaitingRuntimeStartup ? Connecting : NotConnected;
            }

            if (_doctor is null)
            {
                return "Waiting for the Runtime Core qualification report.";
            }

            if (_doctor.ThermalOwnershipReady)
            {
                return "Runtime Core has qualified thermal ownership.";
            }

            return _doctor.Reasons is { Count: > 0 } reasons
                ? string.Join(" ", reasons)
                : "Runtime Core has not qualified thermal ownership.";
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_startSync)
        {
            _beats = true;
            _startedAt ??= _now();
            _loop ??= Task.Run(() => RunLoopAsync(_lifetime.Token), CancellationToken.None);
            _ageLoop ??= Task.Run(() => WatchAgeAsync(_lifetime.Token), CancellationToken.None);
        }
    }

    /// <summary>Tells whether one of the app's windows can be seen.</summary>
    /// <remarks>The next poll then looks at once, and further looks follow while it stays open.</remarks>
    public void SetWindowOnScreen(bool onScreen)
    {
        _looks.SetWindowOnScreen(onScreen);
        if (onScreen)
        {
            Publish(RaiseKnowledge);
        }
    }

    /// <summary>Tells whether anything on screen shows what the service decided last.</summary>
    public void SetDecisionsOnScreen(bool onScreen) => _decisionsWanted = onScreen;

    public Task Completion => _loop ?? Task.CompletedTask;

    /// <summary>
    /// Executes exactly one poll tick. The loop calls this on a timer; tests call it
    /// directly so no test depends on wall-clock timing.
    /// </summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        await _pollGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PollOnceCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pollGate.Release();
        }
    }

    /// <summary>
    /// Forces an immediate read-only reconnect refresh. Safe at any time: it uses only
    /// bounded IPC reads and never changes hardware state.
    /// </summary>
    public async Task ReconnectAsync(CancellationToken cancellationToken)
    {
        Publish(() =>
        {
            if (State == RuntimeConnectionState.Offline)
            {
                State = RuntimeConnectionState.Connecting;
            }
        });
        await PollOnceAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a single state-changing command. Refuses to start while another is in flight,
    /// refuses while offline, surfaces the backend message verbatim, and never retries.
    /// </summary>
    /// <param name="command">The one request to send.</param>
    /// <param name="cancellationToken">Gives up waiting for the answer.</param>
    /// <param name="changesPerformance">
    /// It changes the mode or the levels, so while Dynamic runs neither they nor the GPU's limits
    /// are known until they were read again, whether or not it worked.
    /// </param>
    /// <param name="test">
    /// What it does with <see cref="RunningTest"/>. It is sent in any case, also when nobody can confirm
    /// that the test has ended.
    /// </param>
    public async Task<RuntimeCommandOutcome> ExecuteAsync(
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        CancellationToken cancellationToken = default,
        bool changesPerformance = false,
        AtChange test = AtChange.EndsFirst)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!IsOnline)
        {
            return RuntimeCommandOutcome.Fail(
                "Runtime Core is offline. Reconnect before changing hardware state.");
        }

        if (IsCommandInFlight)
        {
            return RuntimeCommandOutcome.Fail(
                "Another Runtime Core request is still in flight.");
        }

        if (Interlocked.CompareExchange(ref _commandInFlight, 1, 0) != 0)
        {
            return RuntimeCommandOutcome.Fail(
                "Another Runtime Core request is still in flight.");
        }

        Interlocked.Increment(ref _commandsSent);
        Interlocked.Exchange(ref _commandSentAtTicks, _now().UtcTicks);
        Interlocked.Exchange(ref _commandSentAtSteadyTicks, SteadyNow.Ticks);
        _looks.ForgetState();
        Interlocked.Increment(ref _possibleChanges);
        _isPerformanceChanging = changesPerformance;
        Publish(NotifyCommandStateChanged);
        try
        {
            if (test != AtChange.GoesOn && RunningTest is { IsRunning: true } running)
            {
                Task ended = running.EndForChangeAsync();
                if (test == AtChange.EndsFirst)
                {
                    // Back on the window's thread, where every other command is sent from too.
                    await ended.WaitAsync(cancellationToken).ConfigureAwait(true);
                    cancellationToken.ThrowIfCancellationRequested();

                    // The answer counts from when it is asked for, and that is now, by both clocks.
                    Interlocked.Exchange(ref _commandSentAtTicks, _now().UtcTicks);
                    Interlocked.Exchange(ref _commandSentAtSteadyTicks, SteadyNow.Ticks);
                }
            }

            return await command(_client, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return RuntimeCommandOutcome.Fail("The request was cancelled.");
        }
        catch (RuntimeUiException exception)
        {
            if (exception.IsDisconnect)
            {
                NoticeDisconnect(exception.Message);
            }

            return RuntimeCommandOutcome.Fail(exception.Message);
        }
        finally
        {
            _looks.ForgetState();
            Interlocked.Increment(ref _possibleChanges);
            if (changesPerformance)
            {
                NoticePerformanceChange();
                Interlocked.Increment(ref _performanceCommandsEnded);
                _isPerformanceChanging = false;
            }

            Interlocked.Exchange(ref _commandInFlight, 0);
            Publish(NotifyCommandStateChanged);
        }
    }

    /// <summary>
    /// Switches the service's record on or off. The answer only says that the service knows it: whether
    /// anything is written is in <see cref="RuntimeStatusDto.Record"/>.
    /// </summary>
    /// <remarks>
    /// Not one of the commands of <see cref="ExecuteAsync"/>: the record has nothing to do with the
    /// fans, so it locks nothing, and nothing that is known of the laptop is forgotten for it.
    /// </remarks>
    /// <param name="on">On or off. On while it is on already means to try again now.</param>
    /// <param name="cancellationToken">The app closes.</param>
    /// <param name="giveUpAfter">
    /// How long to wait for the answer. Null for <see cref="OldestKnownAnswer"/>.
    /// </param>
    public async Task<RuntimeCommandOutcome> SetRecordAsync(
        bool on,
        CancellationToken cancellationToken = default,
        TimeSpan? giveUpAfter = null)
    {
        if (!IsOnline)
        {
            return RuntimeCommandOutcome.Fail(NoAnswer);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(giveUpAfter ?? OldestKnownAnswer);
        RecordStatus? answer = null;
        Publish(() => RecordOrder = on);
        try
        {
            answer = await _client.SetRecordAsync(on, limit.Token).ConfigureAwait(false);
            return RuntimeCommandOutcome.Ok(string.Empty);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return RuntimeCommandOutcome.Fail(NoAnswer);
        }
        catch (RuntimeUiException exception)
        {
            if (!exception.IsDisconnect)
            {
                return RuntimeCommandOutcome.Fail(exception.Message);
            }

            NoticeDisconnect(exception.Message);
            return RuntimeCommandOutcome.Fail(NoAnswer);
        }
        finally
        {
            Publish(() =>
            {
                if (answer is not null && Status is { } status)
                {
                    Status = status with { Record = answer };
                }

                RecordOrder = null;
            });
        }
    }

    /// <summary>Publishes the authoritative state returned by a successful start/stop command.</summary>
    /// <remarks>It counts from when the command was sent.</remarks>
    public void AcceptCommandStatus(RuntimeStatusDto status)
    {
        ArgumentNullException.ThrowIfNull(status);
        long commands = Interlocked.Read(ref _performanceCommandsEnded);
        bool isAnswer = IsCommandInFlight;
        DateTimeOffset askedAt = isAnswer
            ? new DateTimeOffset(Interlocked.Read(ref _commandSentAtTicks), TimeSpan.Zero)
            : _now();
        TimeSpan askedAtSteady = isAnswer
            ? TimeSpan.FromTicks(Interlocked.Read(ref _commandSentAtSteadyTicks))
            : SteadyNow;
        Publish(() =>
        {
            ShowStatus(status, commands, askedAt, askedAtSteady);
        });
    }

    /// <remarks>
    /// After a fault the runtime refuses reads and names no mode. Whatever was read before may
    /// have changed since without being reported, so it is dropped rather than shown.
    /// </remarks>
    /// <param name="status">What the service answered.</param>
    /// <param name="performanceCommands">How many had ended when it was asked.</param>
    /// <param name="askedAt">
    /// When it was asked. The answer counts from then on, or from the end that it names.
    /// </param>
    /// <param name="askedAtSteady">The same moment by <see cref="SteadyNow"/>.</param>
    private void ShowStatus(
        RuntimeStatusDto status,
        long performanceCommands,
        DateTimeOffset askedAt,
        TimeSpan askedAtSteady)
    {
        bool justLocked = status.State is "Faulted" or "EmergencyHandoff" &&
            RuntimeStateName != status.State;
        if (status.State is "Faulted")
        {
            // First, so that whoever reacts to the status does not find the old mode.
            Performance = null;
        }

        _lastOn = status.State switch
        {
            "Running" or "Starting" or "Stopping" => LastOn.Dynamic,
            "Stopped" => status.CurrentProfile is "Fan/Fixed" ? LastOn.Fixed : LastOn.Nobody,
            _ => _lastOn
        };
        MayFixedBeOn = status.State is not ("Running" or "EmergencyHandoff") &&
            (status is { State: "Faulted", FixedProtection: not null }
                ? status.StopWouldHandOver && WasFixedLast(status)
                : status.CurrentProfile is "Fan/Fixed" ||
                    (status.State is not "Stopped" && MayFixedBeOn));

        // An answer can come long after its question, and what it says has ended was there before it. So
        // it is at least as new as that. Not by a clock that was set back since.
        DateTimeOffset countsFrom =
            EndingIn(status)?.At is { } endedAt && endedAt > askedAt && endedAt <= _now()
                ? endedAt
                : askedAt;
        Interlocked.Exchange(ref _statusAskedAtTicks, countsFrom.UtcTicks);
        Interlocked.Exchange(ref _fanSpeedAskedAtTicks, askedAt.UtcTicks);
        Interlocked.Exchange(ref _fanSpeedAskedAtSteadyTicks, askedAtSteady.Ticks);
        Interlocked.Exchange(ref _statusAskedAfterCommands, performanceCommands);
        Status = status;
        LastReadError = null;
        State = RuntimeConnectionState.Online;
        if (status.PerformanceAfterEmergency is { } left)
        {
            // The runtime refuses to read the performance state after an emergency, but
            // reports what the handoff itself read back.
            Performance = left;
        }

        if (justLocked)
        {
            Locked?.Invoke();
        }
    }

    /// <summary>
    /// Whether a fault is about a Fixed. The app says who was on when it began. When it saw nobody,
    /// the service's times tell: it names the last Dynamic also after a Fixed.
    /// </summary>
    private bool WasFixedLast(RuntimeStatusDto status) =>
        status.CurrentProfile is "Fan/Fixed" ||
        _lastOn switch
        {
            LastOn.Fixed => true,
            LastOn.Dynamic => false,
            _ => status.SessionId is null ||
                status.FixedProtection?.EndedAt > status.StartTimestamp
        };

    /// <summary>Re-reads the performance and fan state after a state change.</summary>
    /// <remarks>
    /// A change is reported once, so a read that fails stays due and the next poll tries again.
    /// Not after an emergency or in a fault, for as long as the runtime refuses these reads.
    /// After an emergency its status names the state. After a fault nothing does.
    /// </remarks>
    public async Task<bool> RefreshProfilesNowAsync(CancellationToken cancellationToken)
    {
        AskedReading order = AskForReading(isFull: true);
        LaptopLooks.Reading? reading = BeginReading();
        DateTimeOffset askedAt = _now();
        try
        {
            PerformanceStateDto performance = await AskUntilAlikeAsync(
                _client.GetPerformanceStateAsync,
                cancellationToken).ConfigureAwait(false);
            FanStateDto fan = await _client.GetFanStateAsync(cancellationToken)
                .ConfigureAwait(false);
            Publish(() =>
            {
                if (IsOvertaken(order))
                {
                    return;
                }

                if (reading is { } asked && RuntimeStateName is "Stopped")
                {
                    _looks.Accept(asked, performance);
                }

                // The service can fault while the answer is on its way.
                Performance = RuntimeStateName is "Faulted" ? null : performance;
                Interlocked.Exchange(ref _performanceReadAtTicks, askedAt.UtcTicks);
                NoticeShown(order);
                _fixedFan = fan;
                Fan = fan;
                LastReadError = null;
                RaiseKnowledge();
            });
            return true;
        }
        catch (OperationCanceledException)
        {
            RequireAnotherReading(order);
            throw;
        }
        catch (RuntimeUiException exception) when (exception.IsDisconnect)
        {
            NoticeDisconnect(exception.Message);
            return false;
        }
        catch (RuntimeUiException exception)
        {
            if (_lastPolledState is not ("Faulted" or "EmergencyHandoff"))
            {
                RequireAnotherReading(order);
            }

            if (reading is { } asked)
            {
                _looks.Fail(asked);
            }

            if (IsOvertaken(order))
            {
                return true;
            }

            Interlocked.Exchange(ref _performanceNotReadAfterChanges, order.Changes);
            Publish(() =>
            {
                LastReadError = exception.Message;
                RaiseKnowledge();
            });
            return false;
        }
    }

    /// <summary>
    /// To be called right before the laptop is read. Everything the answer will know of is taken
    /// down first, in one step, so that a change noticed meanwhile is not lost.
    /// </summary>
    /// <remarks>
    /// The service writes a line only after the change it tells of. So the answer knows of every
    /// line up to the newest one now, and of a later one perhaps not.
    /// </remarks>
    /// <param name="isFull">Not a regular look, so it is also the reading that was due.</param>
    private AskedReading AskForReading(bool isFull)
    {
        lock (_readingSync)
        {
            long number = ++_readings;
            if (isFull)
            {
                _profilesRefreshRequired = false;
                _lastFullReading = number;
            }

            ServiceLines lines = _lines;
            return new AskedReading(
                number,
                Interlocked.Read(ref _performanceChanges),
                lines,
                lines.Newest);
        }
    }

    /// <summary>An answer that was asked for later is on screen, so this one is out of date.</summary>
    private bool IsOvertaken(AskedReading reading) =>
        Interlocked.Read(ref _readingShown) > reading.Number;

    private void NoticeShown(AskedReading reading)
    {
        Interlocked.Exchange(ref _readingShown, reading.Number);
        Interlocked.Exchange(ref _performanceReadAfterChanges, reading.Changes);
        reading.Lines.ReadUpTo = reading.NewestLine;
    }

    /// <summary>
    /// A reading got no answer. It is made up for unless another one was asked for since: that one
    /// knows more, and is made up for itself should it fail.
    /// </summary>
    private void RequireAnotherReading(AskedReading failed)
    {
        lock (_readingSync)
        {
            if (failed.Number == _lastFullReading)
            {
                _profilesRefreshRequired = true;
            }
        }
    }

    /// <summary>The mode or the levels may have changed: not known until they were read again.</summary>
    private void ReadAgainAfterChange()
    {
        lock (_readingSync)
        {
            NoticePerformanceChange();
            _profilesRefreshRequired = true;
        }
    }

    /// <summary>
    /// Performs the heavyweight diagnostic reads only when the user explicitly requests
    /// them. Ordinary polling never calls this method.
    /// </summary>
    public async Task<bool> RefreshDiagnosticsNowAsync(CancellationToken cancellationToken)
    {
        try
        {
            RuntimeDoctorReportDto doctor = await ReadDoctorAsync(cancellationToken)
                .ConfigureAwait(false);
            _doctorRefreshRequired = false;
            Publish(() =>
            {
                Doctor = doctor;
                LastReadError = null;
                Raise(nameof(IsThermalOwnershipReady));
                Raise(nameof(ThermalReadinessReason));
                RaiseGating();
            });

            TelemetrySnapshotDto snapshot = await _client
                .GetTelemetrySnapshotAsync(cancellationToken).ConfigureAwait(false);
            ApplyTelemetry(snapshot.Telemetry, TelemetryOrigin.DiagnosticSnapshot);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (RuntimeUiException exception) when (exception.IsDisconnect)
        {
            NoticeDisconnect(exception.Message);
            return false;
        }
        catch (RuntimeUiException exception)
        {
            Publish(() => LastReadError = exception.Message);
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        (_client as IDisposable)?.Dispose();
    }

    /// <summary>Stops and awaits the background poller before the IPC client is disposed.</summary>
    public async Task StopAsync()
    {
        _lifetime.Cancel();
        Task? loop;
        Task? ageLoop;
        lock (_startSync)
        {
            loop = _loop;
            ageLoop = _ageLoop;
        }

        if (loop is null || ageLoop is null)
        {
            return;
        }

        try
        {
            await Task.WhenAll(loop, ageLoop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    private async Task RefreshTelemetryAsync(
        RuntimeStatusDto status,
        CancellationToken cancellationToken)
    {
        if (string.Equals(status.State, "Running", StringComparison.Ordinal) &&
            status.LatestAuthoritativeTelemetry is { } authoritative)
        {
            ApplyTelemetry(authoritative, TelemetryOrigin.ThermalSession);
            return;
        }

        try
        {
            ThermalTelemetrySampleDto sample = await _client
                .GetTelemetrySampleAsync(cancellationToken).ConfigureAwait(false);
            ApplyTelemetry(sample, TelemetryOrigin.ProviderSample);
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            // Runtime Core refuses reads during Starting/Stopping transitions. Keep the last
            // known sample and let the staleness indicator tell the truth about its age.
            Publish(() => LastReadError = exception.Message);
        }
    }

    private void ApplyTelemetry(ThermalTelemetrySampleDto sample, TelemetryOrigin origin)
    {
        bool isNew = _lastTelemetryTimestamp != sample.Timestamp;
        _lastTelemetryTimestamp = sample.Timestamp;
        Publish(() =>
        {
            Telemetry = sample;
            TelemetryOrigin = origin;
            Raise(nameof(TelemetryAge));
            Raise(nameof(IsTelemetryStale));
            if (isNew)
            {
                TelemetryObserved?.Invoke(sample);
            }
        });
    }

    /// <summary>Reads the newest events for the decision among them, on every poll.</summary>
    /// <remarks>
    /// The ordinary reading takes the events in their order. When the app is opened during a long
    /// session, that one needs minutes to get to those of now.
    /// </remarks>
    private async Task RefreshDecisionAsync(
        RuntimeStatusDto status,
        CancellationToken cancellationToken)
    {
        if (!_decisionsWanted || status.State is not "Running")
        {
            return;
        }

        try
        {
            RuntimeEventBatchDto newest = await _client.GetEventsAsync(
                Math.Max(0, status.TotalEventCount - RuntimeIpcDispatcher.MaximumEventBatchSize),
                RuntimeIpcDispatcher.MaximumEventBatchSize,
                cancellationToken).ConfigureAwait(false);
            if (ReportedDecision.In(newest) is { } decision)
            {
                Publish(() => _decision = decision);
            }
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            // The last one stands until it is too old.
        }
    }

    private async Task RefreshEventsAsync(long tick, CancellationToken cancellationToken)
    {
        if (tick % EventTickDivisor != 0)
        {
            return;
        }

        try
        {
            long cursor = Interlocked.Read(ref _eventCursor);
            ServiceLines lines = _lines;
            RuntimeEventBatchDto batch = await _client.GetEventsAsync(
                cursor,
                RuntimeIpcDispatcher.MaximumEventBatchSize,
                cancellationToken).ConfigureAwait(false);
            bool isOfTheSameService = _lines == lines;
            if (isOfTheSameService)
            {
                NoticeNewestLine(batch.LatestAvailableSequence);
            }

            if (cursor > 0 && batch.LatestAvailableSequence < cursor)
            {
                Interlocked.Exchange(ref _eventCursor, 0);
                Publish(() => EventStreamReset?.Invoke());
                return;
            }

            if (batch.Events.Count == 0)
            {
                return;
            }

            RuntimeEventDto[] fresh = batch.Events
                .Where(item => item.Sequence > cursor)
                .OrderBy(item => item.Sequence)
                .ToArray();
            if (fresh.Length == 0)
            {
                return;
            }

            Interlocked.Exchange(ref _eventCursor, fresh[^1].Sequence);
            if (isOfTheSameService)
            {
                // Otherwise the laptop is read again anyway, and that covers these lines.
                _ = FindChange(_lines, fresh);
            }

            Publish(() => EventsReceived?.Invoke(fresh, batch.GapDetected));
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            Publish(() => LastReadError = exception.Message);
        }
    }

    /// <summary>
    /// Looks through the new lines for a change while the list is still at older ones. After a long
    /// session it needs minutes to get to those of now, and until then the old mode would stand.
    /// </summary>
    /// <remarks>
    /// Begins at the line that the last good reading counts for and leaves none out. The list gets
    /// these lines later, in their order. Once it has every line it finds the changes itself.
    /// </remarks>
    private async Task FindNewChangeAsync(
        RuntimeStatusDto status,
        long tick,
        CancellationToken cancellationToken)
    {
        ServiceLines lines = _lines;
        if (tick % EventTickDivisor != 0 || status.State is not "Running" || !lines.WasReadUnder)
        {
            return;
        }

        try
        {
            for (int answers = 0; answers < MaximumAnswersLookedThrough; answers++)
            {
                long from = Math.Max(lines.KnownUpTo, Interlocked.Read(ref _eventCursor));
                if (from >= lines.Newest)
                {
                    return;
                }

                RuntimeEventBatchDto batch = await _client.GetEventsAsync(
                    from,
                    RuntimeIpcDispatcher.MaximumEventBatchSize,
                    cancellationToken).ConfigureAwait(false);
                if (_lines != lines)
                {
                    // The service was gone meanwhile. The laptop is read again anyway.
                    return;
                }

                NoticeNewestLine(batch.LatestAvailableSequence);
                if (_lines != lines || batch.Events.Count == 0 || FindChange(lines, batch.Events))
                {
                    // After a change the laptop is read, and that covers the lines that are left.
                    return;
                }
            }
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            // It begins at the same line again a second later.
        }
    }

    /// <summary>
    /// A <c>RecoveryResult</c> is how the runtime reports a performance change made during a
    /// session, by a shortcut or other software as much as by the app. It keeps such lines for
    /// days, and one from before the last reading, or one found already, says nothing new. Nor does
    /// the one that only confirms the limits. Any other counts, also one the app does not know.
    /// </summary>
    private bool FindChange(ServiceLines lines, IReadOnlyList<RuntimeEventDto> events)
    {
        long knownUpTo = lines.KnownUpTo;
        bool found = events.Any(
            item => item.Kind is "RecoveryResult" &&
                item.Sequence > knownUpTo &&
                !item.Message.StartsWith(ServiceSentence.LimitsConfirmed, StringComparison.Ordinal));
        if (found)
        {
            ReadAgainAfterChange();
        }

        lines.LookedThroughUpTo = Math.Max(
            lines.LookedThroughUpTo,
            events.Max(item => item.Sequence));
        return found;
    }

    private async Task RefreshProfilesAsync(CancellationToken cancellationToken)
    {
        if (!_profilesRefreshRequired)
        {
            return;
        }

        _ = await RefreshProfilesNowAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The regular look at who has the fans and which mode is on, when it is due.
    /// </summary>
    /// <remarks>
    /// Says nothing when it fails: the next one is ten seconds away, and until then the last
    /// answer stands or becomes too old.
    /// </remarks>
    private async Task LookAsync(RuntimeStatusDto status, CancellationToken cancellationToken)
    {
        // A refresh that is due in this same poll reads the same and more.
        if (status.State is not "Stopped" || _profilesRefreshRequired || !_looks.IsDue ||
            BeginReading() is not { } reading)
        {
            return;
        }

        AskedReading order = AskForReading(isFull: false);
        try
        {
            PerformanceStateDto state = await AskUntilAlikeAsync(ReadLookAsync, cancellationToken)
                .ConfigureAwait(false);
            Publish(() =>
            {
                if (IsOvertaken(order) ||
                    RuntimeStateName is not "Stopped" ||
                    !_looks.Accept(reading, state))
                {
                    return;
                }

                var fan = new FanStateDto(state.Mode, state.Fan1Rpm, state.Fan2Rpm);

                // Something else moving the fans does not change which speeds Fixed was set to,
                // and the sliders follow those.
                if (!IsFixedInForce ||
                    _status?.CurrentEffectiveFanTargetRpm is not { } target ||
                    AreFixedSpeeds(fan, target))
                {
                    _fixedFan = fan;
                }

                Performance = state;
                Interlocked.Exchange(ref _performanceReadAtTicks, reading.AskedAt.UtcTicks);
                NoticeShown(order);
                Fan = fan;
                RaiseKnowledge();
            });
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            _looks.Fail(reading);
            Publish(RaiseKnowledge);
        }
    }

    private async Task<PerformanceStateDto> ReadLookAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _client.LookAtPerformanceStateAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RuntimeUiException exception) when (
            exception.Kind == RuntimeUiFailureKind.Protocol)
        {
            // A service from before the regular looks does not know the request.
            return await _client.GetPerformanceStateAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asks for mode, levels and fans. The first answer counts at once if it equals the last one that
    /// counted. Otherwise the first answer that comes twice counts, among three at most. From the
    /// second question on the last one that counted has no say. Three different answers are no answer.
    /// </summary>
    /// <remarks>
    /// <para>Every reading whose mode, fans or levels are shown goes through here. While nothing
    /// changes it is one question. The speeds differ from one to the next and are not compared.</para>
    /// <para>The last one that counted has no say later, because an odd answer can look just like the
    /// state before a change. With one odd answer among three the real state still comes twice.</para>
    /// <para>After a command or a change that was noticed the last answer vouches for nothing: an
    /// answer without values can look just like the state from before.</para>
    /// </remarks>
    /// <param name="ask">One question to the service.</param>
    /// <param name="cancellationToken">Gives up waiting for the answers.</param>
    /// <exception cref="RuntimeUiException">
    /// A question got no answer, or no two answers were alike.
    /// </exception>
    private async Task<PerformanceStateDto> AskUntilAlikeAsync(
        Func<CancellationToken, Task<PerformanceStateDto>> ask,
        CancellationToken cancellationToken)
    {
        long changes = Interlocked.Read(ref _possibleChanges);
        var before = new List<PerformanceStateDto>(MaximumQuestions);
        for (int question = 0; question < MaximumQuestions; question++)
        {
            PerformanceStateDto answer = await ask(cancellationToken).ConfigureAwait(false);
            PerformanceStateDto withoutSpeeds = answer with { Fan1Rpm = 0, Fan2Rpm = 0 };
            bool isAsLastCounted = question == 0 &&
                _lastCounted is { } last &&
                last.PossibleChanges == Interlocked.Read(ref _possibleChanges) &&
                last.WithoutSpeeds == withoutSpeeds;
            if (isAsLastCounted || before.Contains(withoutSpeeds))
            {
                _lastCounted = new CountedAnswer(withoutSpeeds, changes);
                return answer;
            }

            before.Add(withoutSpeeds);
        }

        throw new RuntimeUiException(RuntimeUiFailureKind.Rejected, NoTwoAnswersAlike);
    }

    /// <summary>
    /// Null while a command is on its way: the answer could be from before it or after it. The
    /// order matters: a command that starts in between makes the reading void.
    /// </summary>
    private LaptopLooks.Reading? BeginReading()
    {
        LaptopLooks.Reading reading = _looks.BeginReading();
        return IsCommandInFlight ? null : reading;
    }

    private async Task<RuntimeDoctorReportDto> ReadDoctorAsync(CancellationToken cancellationToken)
    {
        if (_looks.BeginReport() is not { } report)
        {
            return await _client.GetDoctorAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            RuntimeDoctorReportDto doctor = await _client.GetDoctorAsync(cancellationToken)
                .ConfigureAwait(false);
            _looks.AcceptReport(report, doctor.GpuLimits);
            return doctor;
        }
        catch (RuntimeUiException)
        {
            _looks.FailReport(report);
            throw;
        }
    }

    private async Task RefreshDoctorAsync(CancellationToken cancellationToken)
    {
        if (!_doctorRefreshRequired)
        {
            return;
        }

        _doctorAskedAt = _now();
        try
        {
            RuntimeDoctorReportDto doctor = await ReadDoctorAsync(cancellationToken)
                .ConfigureAwait(false);
            _doctorRefreshRequired = false;
            Publish(() =>
            {
                Doctor = doctor;
                Raise(nameof(IsThermalOwnershipReady));
                Raise(nameof(ThermalReadinessReason));
                RaiseGating();
            });
        }
        catch (RuntimeUiException exception) when (!exception.IsDisconnect)
        {
            _doctorRefreshRequired = false;
            Publish(() => LastReadError = exception.Message);
        }
    }

    private void NoticePerformanceChange()
    {
        Interlocked.Increment(ref _performanceChanges);
        Interlocked.Increment(ref _possibleChanges);
    }

    /// <summary>
    /// A number that went down means that the service has restarted and counts anew. What was read
    /// before then counts for none of its lines.
    /// </summary>
    private void NoticeNewestLine(long number)
    {
        ServiceLines lines = _lines;
        if (number < lines.Newest)
        {
            lines = new ServiceLines();
            _lines = lines;
        }

        lines.Newest = number;
    }

    private bool WasReadLately() =>
        Elapsed(
            new DateTimeOffset(Interlocked.Read(ref _performanceReadAtTicks), TimeSpan.Zero),
            _now()) <= OldestKnownAnswer;

    /// <summary>
    /// A question found no service. Right after the app itself stood still that says little: what was
    /// under way was cut. So the service has some seconds to answer the next one, half a second later.
    /// </summary>
    private void NoticeDisconnect(string reason)
    {
        _ = Beat();
        if (!IsWaitingAfterWaking)
        {
            GoOffline(reason);
            return;
        }

        // It may have started anew meanwhile, so nothing that was read before holds.
        ForgetWhatWasRead();
    }

    private void ForgetWhatWasRead()
    {
        _statusConnected = false;
        _lines = new ServiceLines();
        _looks.ForgetMode();
        _doctorRefreshRequired = true;
        ReadAgainAfterChange();
    }

    /// <summary>
    /// The time by the clock that nobody can set. It stands still when there is none, and then only the
    /// clock of the day counts.
    /// </summary>
    private TimeSpan SteadyNow => _standstill?.Now ?? TimeSpan.Zero;

    private TimeSpan Beat() => _beats && _standstill is { } standstill
        ? standstill.Beat()
        : TimeSpan.Zero;

    private void GoOffline(string reason)
    {
        ForgetWhatWasRead();
        Publish(() =>
        {
            State = RuntimeConnectionState.Offline;
            TransportError = reason;
            Doctor = null;
            Raise(nameof(IsTelemetryStale));
            Raise(nameof(IsThermalOwnershipReady));
            Raise(nameof(ThermalReadinessReason));
            RaiseGating();
            RaiseKnowledge();
        });
    }

    /// <summary>
    /// Tells the screens when an answer has become too old, and that time passes. The poll loop
    /// cannot: it tells them something only when a poll ends, and one that gets no answer does not
    /// end.
    /// </summary>
    private async Task WatchAgeAsync(CancellationToken cancellationToken)
    {
        bool stateWasKnown = false;
        bool serviceAnswered = false;
        bool readingsWereStale = false;
        bool wasAfterWaking = false;
        bool wasWaitingAfterWaking = false;
        bool wasGivingBack = false;
        bool wereLimitsOnTheirWay = false;
        bool hadRealFans = false;
        while (true)
        {
            try
            {
                await Task.Delay(_ageCheckInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // First of all, so that whatever is found too old below is not called unknown.
            _ = Beat();
            bool stateIsKnown = KnownState is not null;
            bool serviceAnswers = ServiceAnswers;
            bool isAfterWaking = IsAfterWaking;
            bool isWaitingAfterWaking = IsWaitingAfterWaking;
            bool isGivingBack = IsGivingBack;
            bool areLimitsOnTheirWay = AreGpuLimitsOnTheirWay;
            bool hasRealFans = RealFans is not null;
            if ((stateWasKnown && !stateIsKnown) ||
                (serviceAnswered && !serviceAnswers) ||
                (wereLimitsOnTheirWay && !areLimitsOnTheirWay && GpuLimits is null) ||
                (hadRealFans && !hasRealFans) ||
                wasAfterWaking != isAfterWaking ||

                // In an emergency nothing on screen waits for this, but the voice does.
                (wasWaitingAfterWaking && !isWaitingAfterWaking) ||
                wasGivingBack != isGivingBack)
            {
                Publish(() =>
                {
                    RaiseKnowledge();
                    Updated?.Invoke();
                });
            }

            bool readingsAreStale = IsTelemetryStale;
            if (readingsAreStale && !readingsWereStale)
            {
                Publish(() =>
                {
                    Raise(nameof(IsTelemetryStale));

                    // Whether a change of the mode is safe cannot be told from old readings.
                    RaiseGating();
                    Updated?.Invoke();
                });
            }

            Publish(() => TimePassed?.Invoke());
            readingsWereStale = readingsAreStale;
            stateWasKnown = stateIsKnown;
            serviceAnswered = serviceAnswers;
            wasAfterWaking = isAfterWaking;
            wasWaitingAfterWaking = isWaitingAfterWaking;
            wasGivingBack = isGivingBack;
            wereLimitsOnTheirWay = areLimitsOnTheirWay;
            hadRealFans = hasRealFans;
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            TimeSpan delay = State == RuntimeConnectionState.Online
                ? _pollInterval
                : _reconnectInterval;
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Publish(Action action) => _dispatcher.Post(action);

    private async Task PollOnceCoreAsync(CancellationToken cancellationToken)
    {
        long tick = Interlocked.Increment(ref _tick);
        try
        {
            long performanceCommands = Interlocked.Read(ref _performanceCommandsEnded);
            TimeSpan askedAtBeat = Beat();
            TimeSpan askedAtSteady = SteadyNow;
            DateTimeOffset askedAt = _now();
            RuntimeStatusDto status = await _client.GetStatusAsync(cancellationToken)
                .ConfigureAwait(false);
            _ = Beat();
            if (status.FixedProtection is not null && _standstill?.IsUnanswered == true)
            {
                // The last look is from before. Its age alone would call the fans unknown.
                _looks.ForgetOldState();
            }

            bool reconnected = !_statusConnected;
            _statusConnected = true;
            _hasEverConnected = true;
            NoticeNewestLine(status.TotalEventCount);
            if (reconnected)
            {
                _doctorRefreshRequired = true;
                _profilesRefreshRequired = true;
            }

            // Ending a session puts a performance state back, whoever ended it, and without a
            // session the count is the only sign that something else changed one.
            bool sessionEnded =
                status.State is "Stopped" && _lastPolledState is not (null or "Stopped");
            bool performanceChanged =
                status.PerformanceApplyCount != _lastPerformanceApplyCount;
            if (status.State is not "Stopped" && _lastPolledState is "Stopped" && !WasReadLately())
            {
                // Only changes made during a session are reported, not one made before it. After a
                // fault or an emergency the service refuses to read the laptop.
                if (status.State is "Faulted" or "EmergencyHandoff")
                {
                    NoticePerformanceChange();
                }
                else
                {
                    ReadAgainAfterChange();
                }
            }

            // A Fixed begins and ends without leaving "Stopped". What was read before says nothing
            // about who has the fans now.
            bool isWatched =
                status is { State: "Stopped", FixedProtection.IsWatching: true };
            bool fixedEnded = !reconnected &&
                status.State is "Stopped" &&
                ((_wasFixedWatched && !isWatched) ||
                 (status.FixedProtection?.EndedAt is { } endedAt && endedAt != _lastFixedEndedAt));
            bool fixedChanged = fixedEnded ||
                (!reconnected && isWatched && !_wasFixedWatched);
            _wasFixedWatched = isWatched;
            _lastFixedEndedAt = status.FixedProtection?.EndedAt;

            // A Dynamic can begin and end between two polls. An older service does not say it.
            DateTimeOffset? dynamicEndedAt =
                status.FixedProtection is null ? null : status.DynamicEnding?.EndedAt;
            bool dynamicEnded = !reconnected &&
                status.State is "Stopped" &&
                dynamicEndedAt is not null &&
                dynamicEndedAt != _lastDynamicEndedAt;
            _lastDynamicEndedAt = dynamicEndedAt;

            _lastPolledState = status.State;
            _lastPerformanceApplyCount = status.PerformanceApplyCount;
            if ((sessionEnded || performanceChanged || fixedChanged || dynamicEnded) &&
                status.State is not "EmergencyHandoff")
            {
                ReadAgainAfterChange();
            }

            if (reconnected || performanceChanged || fixedChanged || dynamicEnded ||
                status.State is not "Stopped")
            {
                _looks.ForgetMode();
            }

            // Whether Dynamic may start depends on the performance state. Only asked while
            // stopped: during a session, and while a Fixed is watched, it would hold up the control
            // loop for an answer nobody needs.
            if (status.State is "Stopped" && !isWatched &&
                (sessionEnded || performanceChanged || fixedEnded || dynamicEnded ||
                 (!IsThermalOwnershipReady && _now() - _doctorAskedAt >= ReadinessRetryInterval)))
            {
                _doctorRefreshRequired = true;
            }

            Publish(() =>
            {
                if (reconnected)
                {
                    Doctor = null;
                }

                TransportError = null;
                ShowStatus(status, performanceCommands, askedAt, askedAtSteady);
                _standstill?.Answer(askedAtBeat);
            });

            await LookAsync(status, cancellationToken).ConfigureAwait(false);
            await RefreshTelemetryAsync(status, cancellationToken).ConfigureAwait(false);
            await RefreshDecisionAsync(status, cancellationToken).ConfigureAwait(false);
            await RefreshEventsAsync(tick, cancellationToken).ConfigureAwait(false);
            await FindNewChangeAsync(status, tick, cancellationToken).ConfigureAwait(false);
            await RefreshProfilesAsync(cancellationToken).ConfigureAwait(false);
            if (status.State is "Stopped" && !isWatched && _looks.WantsReport)
            {
                _doctorRefreshRequired = true;
            }

            await RefreshDoctorAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (RuntimeUiException exception) when (exception.IsDisconnect)
        {
            NoticeDisconnect(exception.Message);
        }
        catch (RuntimeUiException exception)
        {
            Publish(() => LastReadError = exception.Message);
        }

        Publish(() => Updated?.Invoke());
    }

    private void NotifyCommandStateChanged()
    {
        Raise(nameof(IsCommandInFlight));
        Raise(nameof(CanIssueCommand));
        RaiseGating();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        if (name == nameof(State))
        {
            Raise(nameof(IsOnline));
            Raise(nameof(CanIssueCommand));
            RaiseGating();
        }

        return true;
    }

    private void RaiseGating()
    {
        Raise(nameof(CanApplyStaticProfile));
        Raise(nameof(StaticProfileBlockedReason));
        Raise(nameof(CanApplyPerformance));
        Raise(nameof(PerformanceBlockedReason));
        Raise(nameof(PerformanceChangeBlockedReason));
        Raise(nameof(IsFixedInForce));
        Raise(nameof(IsFixedWatched));
        Raise(nameof(FixedRaisedTo));
        Raise(nameof(CanStartThermalControl));
        Raise(nameof(ThermalStartBlockedReason));
        Raise(nameof(WhyNotDynamic));
        Raise(nameof(WhyNotFixed));
        Raise(nameof(CanApplyFixed));
        Raise(nameof(CanStopThermalControl));
        Raise(nameof(MayFixedBeOn));
        Raise(nameof(IsLocked));
        Raise(nameof(StopCouldEndFault));
        Raise(nameof(StopCouldHaveEndedFault));
        Raise(nameof(IsGivingBack));
        Raise(nameof(IsNoFaultYet));
        Raise(nameof(LastEnding));
        Raise(nameof(StopEndsFixed));
        Raise(nameof(StopEndsSomethingNotSeen));
        Raise(nameof(StopName));
        Raise(nameof(CanChoose));
        Raise(nameof(CanRefreshProfiles));
    }

    private void RaiseKnowledge()
    {
        Raise(nameof(KnownState));
        Raise(nameof(IsReadingFans));
        Raise(nameof(PerformanceInSession));
        Raise(nameof(IsReadingPerformanceInSession));
        Raise(nameof(CpuLimits));
        Raise(nameof(GpuLimits));
        Raise(nameof(AreGpuLimitsOnTheirWay));
        Raise(nameof(StopWouldHandOver));
        Raise(nameof(StopCouldEndFault));
        Raise(nameof(StopCouldHaveEndedFault));
        Raise(nameof(IsGivingBack));
        Raise(nameof(IsNoFaultYet));
        Raise(nameof(IsAfterWaking));
        Raise(nameof(FanSpeedAge));
        Raise(nameof(RealFans));
        Raise(nameof(StaticProfileBlockedReason));
    }

    /// <summary>
    /// How long ago something was. A clock that was set back cannot tell, so that counts as long.
    /// </summary>
    internal static TimeSpan Elapsed(DateTimeOffset since, DateTimeOffset now) =>
        now < since ? TimeSpan.MaxValue : now - since;

    private void Raise(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>What held the fans when the service last said so. A fault does not say it.</summary>
    private enum LastOn
    {
        Nobody,
        Fixed,
        Dynamic
    }

    /// <summary>An answer about mode, levels and fans that counted.</summary>
    /// <param name="WithoutSpeeds">What it said, with 0 for both speeds.</param>
    /// <param name="PossibleChanges">How many there had been when it was asked for.</param>
    private sealed record CountedAnswer(PerformanceStateDto WithoutSpeeds, long PossibleChanges);

    /// <summary>A reading of the laptop that was asked for, and what its answer will know of.</summary>
    /// <param name="Number">Counts them in the order in which they were asked for.</param>
    /// <param name="Changes">How many changes had been noticed.</param>
    /// <param name="Lines">The service that was asked.</param>
    /// <param name="NewestLine">The newest line it was known to have.</param>
    private sealed record AskedReading(
        long Number,
        long Changes,
        ServiceLines Lines,
        long NewestLine);

    /// <summary>
    /// The numbers of the lines that one run of the service wrote. A reading keeps the one it was
    /// asked for under, so an answer from before a restart changes nothing about the lines after it.
    /// </summary>
    private sealed class ServiceLines
    {
        private long _newest;
        private long _readUpTo = -1;
        private long _lookedThroughUpTo;

        /// <summary>The newest line it is known to have.</summary>
        public long Newest
        {
            get => Interlocked.Read(ref _newest);
            set => Interlocked.Exchange(ref _newest, value);
        }

        /// <summary>
        /// The newest line it was known to have when the last good reading was asked for, or -1 as
        /// long as there was none.
        /// </summary>
        public long ReadUpTo
        {
            get => Interlocked.Read(ref _readUpTo);
            set => Interlocked.Exchange(ref _readUpTo, value);
        }

        public bool WasReadUnder => ReadUpTo >= 0;

        /// <summary>The newest line that was looked through for a change.</summary>
        public long LookedThroughUpTo
        {
            get => Interlocked.Read(ref _lookedThroughUpTo);
            set => Interlocked.Exchange(ref _lookedThroughUpTo, value);
        }

        /// <summary>A line up to this one says nothing about the mode that is not known already.</summary>
        public long KnownUpTo => Math.Max(ReadUpTo, LookedThroughUpTo);
    }
}
