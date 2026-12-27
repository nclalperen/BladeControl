using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

public enum CoolingMode
{
    /// <summary>Cooling handed back to the firmware's own Auto controller.</summary>
    FirmwareAuto,

    /// <summary>A constant commanded fan target held by the firmware.</summary>
    Fixed,

    /// <summary>Runtime Core's closed-loop controller drives the target from telemetry.</summary>
    DynamicCurve
}

public sealed class FansThermalViewModel : PageViewModel
{
    private CoolingMode? _mode;
    private CoolingMode? _choice;
    private int _fan1Target = 3000;
    private int _fan2Target = 3000;
    private bool _linkFans = true;
    private bool _curveLoaded;
    private StoredThermalCurveDocument? _curve;
    private CurvePicture? _picture;
    private TakeoverLine? _cpuBar;
    private TakeoverLine? _gpuBar;
    private string? _cpuRow;
    private string? _gpuRow;
    private string _curveNote = CurvePicture.NotKnownYet;
    private bool _showsPoints;
    private bool _curveAsked;
    private string? _lockedBy;
    private (int Fan1, int Fan2)? _shownFixedInForce;
    private readonly Func<bool> _isChanging;

    /// <param name="connection">What is known.</param>
    /// <param name="lifetime">Ends with the app.</param>
    /// <param name="copyToClipboard">Null where there is no clipboard.</param>
    /// <param name="isChanging">
    /// Whether a change of the app is not over yet, reading the laptop included. Null for never.
    /// </param>
    public FansThermalViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        Action<string>? copyToClipboard = null,
        Func<bool>? isChanging = null)
        : base(
            connection,
            lifetime,
            "Fans",
            "Curve")
    {
        _isChanging = isChanging ?? (() => false);
        CurveEditor = new ThermalCurveEditorViewModel(copyToClipboard);
        ApplyFirmwareAutoCommand = new AsyncRelayCommand(
            ApplyFirmwareAutoAsync,
            () => Connection.CanApplyStaticProfile);
        ApplyFixedCommand = new AsyncRelayCommand(
            ApplyFixedAsync,
            () => Connection.CanApplyFixed);
        StartDynamicCommand = new AsyncRelayCommand(
            StartDynamicAsync,
            () => Connection.CanStartThermalControl);
        StopDynamicCommand = new AsyncRelayCommand(
            StopDynamicAsync,
            () => Connection.CanStopThermalControl);
        ReloadCurveCommand = new AsyncRelayCommand(
            ReloadCurveAsync,
            () => Connection.IsOnline);

        // Also while a request gets no answer, so that what was asked for does not stay too long.
        Connection.TimePassed += RefreshPicture;
        RefreshPicture();
    }

    /// <summary>The service's curve and what is in use, or null while the curve is not known.</summary>
    public CurvePicture? Picture
    {
        get => _picture;
        private set => Set(ref _picture, value);
    }

    /// <summary>Whether the curve is in use, in words.</summary>
    public string CurveNote
    {
        get => _curveNote;
        private set => Set(ref _curveNote, value);
    }

    /// <summary>Where the service acts on the CPU. Null unless Dynamic runs or Fixed is watched.</summary>
    public string? CpuRow
    {
        get => _cpuRow;
        private set => Set(ref _cpuRow, value);
    }

    /// <summary>Where the service acts on the GPU. Null unless Dynamic runs or Fixed is watched.</summary>
    public string? GpuRow
    {
        get => _gpuRow;
        private set => Set(ref _gpuRow, value);
    }

    /// <summary>The line under <see cref="CpuRow"/>, or null when the limits are not known.</summary>
    public TakeoverLine? CpuBar
    {
        get => _cpuBar;
        private set => Set(ref _cpuBar, value);
    }

    /// <summary>The line under <see cref="GpuRow"/>, or null when the limits are not known.</summary>
    public TakeoverLine? GpuBar
    {
        get => _gpuBar;
        private set => Set(ref _gpuBar, value);
    }

    /// <summary>Whether the table with the curve's points is open. Possible in every state.</summary>
    public bool ShowsPoints
    {
        get => _showsPoints;
        set => Set(ref _showsPoints, value);
    }

    public ThermalCurveEditorViewModel CurveEditor { get; }

    public AsyncRelayCommand ApplyFirmwareAutoCommand { get; }

    public AsyncRelayCommand ApplyFixedCommand { get; }

    public AsyncRelayCommand StartDynamicCommand { get; }

    public AsyncRelayCommand StopDynamicCommand { get; }

    public AsyncRelayCommand ReloadCurveCommand { get; }

    public int MinimumFanRpm => RuntimeUiPolicy.MinimumFanRpm;

    public int MaximumFanRpm => RuntimeUiPolicy.MaximumFanRpm;

    public int FanRpmIncrement => RuntimeUiPolicy.FanRpmIncrement;

    /// <summary>
    /// The mode whose part of the panel is open. Setting it is a person's choice; without one it
    /// follows what is in use. It never says what is in use: the marks do. After an emergency or
    /// a fault there is nothing to choose.
    /// </summary>
    public CoolingMode? Mode
    {
        get => _mode;
        set
        {
            if (Connection.IsLocked)
            {
                return;
            }

            _choice = value;
            Open(value);
            RaiseMarks();
        }
    }

    private void Open(CoolingMode? mode)
    {
        if (Set(ref _mode, mode, nameof(Mode)))
        {
            if (mode == CoolingMode.Fixed)
            {
                // Opening Fixed starts from the speed in force, not from an old edit.
                _shownFixedInForce = null;
                ShowFixedInForce();
            }

            Raise(nameof(HasFixedNotice));
        }
    }

    public ChoiceMark FirmwareMark => MarkOf(CoolingMode.FirmwareAuto);

    public ChoiceMark FixedMark => MarkOf(CoolingMode.Fixed);

    public ChoiceMark DynamicMark => MarkOf(CoolingMode.DynamicCurve);

    /// <summary>The few words beside the modes.</summary>
    public string? Note
    {
        get
        {
            CoolingMode? inUse = InUse.Cooling(Connection);
            return StateNote.For(
                Connection,
                inUse is not null,
                _choice is not null && _choice != inUse,
                _isChanging());
        }
    }

    /// <summary>For how long it stays unknown who has the fans, after a fault.</summary>
    public string? Unknown =>
        StateNote.Unknown(Connection, InUse.Cooling(Connection) is not null);

    public bool HasUnknown => Unknown is not null;

    public int Fan1Target
    {
        get => _fan1Target;
        set
        {
            int snapped = Snap(value);
            if (Set(ref _fan1Target, snapped))
            {
                if (_linkFans && _fan2Target != snapped)
                {
                    _fan2Target = snapped;
                    Raise(nameof(Fan2Target));
                }

                Raise(nameof(FixedNoticeDetail));
            }
        }
    }

    public int Fan2Target
    {
        get => _fan2Target;
        set
        {
            int snapped = Snap(value);
            if (Set(ref _fan2Target, snapped))
            {
                if (_linkFans && _fan1Target != snapped)
                {
                    _fan1Target = snapped;
                    Raise(nameof(Fan1Target));
                }

                Raise(nameof(FixedNoticeDetail));
            }
        }
    }

    /// <summary>Keeps both fans on one value. Runtime IPC still receives both explicitly.</summary>
    public bool LinkFans
    {
        get => _linkFans;
        set
        {
            if (Set(ref _linkFans, value) && value)
            {
                Fan2Target = _fan1Target;
            }
        }
    }

    /// <summary>
    /// What Fixed does when the laptop gets hot is said while it is being chosen. Once it may be on,
    /// the first line says it instead, and while it can't start, what it is missing stands here.
    /// </summary>
    public bool HasFixedNotice => _mode == CoolingMode.Fixed &&
        !Connection.MayFixedBeOn &&
        Connection.WhyNotFixed is null;

    public string FixedNoticeTitle => FixedNotice.Title;

    /// <summary>It follows the sliders: at the highest speed heat has nothing to speed up.</summary>
    public string FixedNoticeDetail => FixedNotice.Detail;

    /// <summary>A warning only with an older service, whose Fixed ignores heat.</summary>
    public StatusTone FixedNoticeTone => FixedNotice.Tone;

    private CoolingWords FixedNotice => FixedMessage.Chosen(Connection, _fan1Target, _fan2Target);

    // Live state ------------------------------------------------------------
    public string EffectiveFanTarget => InUse.Target(Connection);

    public string? ProfileBlockedReason => Connection.StaticProfileBlockedReason;

    /// <summary>What a screen reader says of the locked button for Fixed.</summary>
    public string? FixedBlockedReason => Connection.WhyNotFixed?.ToString();

    public string? StartBlockedReason => Connection.ThermalStartBlockedReason;

    public override void Refresh()
    {
        FollowWhatIsInUse();
        ShowFixedInForce();
        RaiseMarks();

        RaiseAll(
            nameof(EffectiveFanTarget),
            nameof(ProfileBlockedReason), nameof(FixedBlockedReason), nameof(StartBlockedReason),
            nameof(HasFixedNotice), nameof(FixedNoticeTitle),
            nameof(FixedNoticeDetail), nameof(FixedNoticeTone));
        ApplyFirmwareAutoCommand.RaiseCanExecuteChanged();
        ApplyFixedCommand.RaiseCanExecuteChanged();
        StartDynamicCommand.RaiseCanExecuteChanged();
        StopDynamicCommand.RaiseCanExecuteChanged();
        ReloadCurveCommand.RaiseCanExecuteChanged();
        LoadCurveOnce();
        RefreshPicture();
    }

    private void RefreshPicture()
    {
        Picture = CurvePicture.For(Connection, _curve);
        CurveNote = _curve is null ? CurvePicture.NotKnownYet : CurvePicture.WordsFor(Connection);
        CpuRow = CurvePicture.RowFor(Connection, ChartLine.Cpu);
        GpuRow = CurvePicture.RowFor(Connection, ChartLine.Gpu);
        CpuBar = CpuRow is null || Connection.CpuLimits is null ? null : TakeoverLine.Cpu(Connection);
        GpuBar = GpuRow is null || Connection.GpuLimits is null ? null : TakeoverLine.Gpu(Connection);
    }

    /// <summary>Opening the page is a reason to try again what failed before.</summary>
    public override void Activate()
    {
        _curveAsked = false;
        Refresh();
    }

    /// <summary>
    /// Reads the curve as soon as the service answers, once for each connection until it worked. It
    /// never writes over what a person has typed: that is what Reload is for.
    /// </summary>
    private void LoadCurveOnce()
    {
        if (!Connection.IsOnline)
        {
            _curveAsked = false;
        }
        else if (!_curveLoaded && !_curveAsked)
        {
            _curveAsked = true;
            _ = LoadCurveAsync(isReload: false);
        }
    }

    /// <summary>Reads the runtime's own curve document so the editor shows what is actually in force.</summary>
    private async Task<bool> LoadCurveAsync(bool isReload)
    {
        if (!Connection.IsOnline)
        {
            return false;
        }

        try
        {
            StoredThermalCurveDocument document = await Connection.Client
                .GetThermalCurveAsync("default", Lifetime).ConfigureAwait(true);
            if (isReload || !CurveEditor.IsDirty)
            {
                CurveEditor.Load(document);
            }
            else
            {
                CurveEditor.EndLoadFailure();
            }

            _curveLoaded = true;
            _curve = document;
            RefreshPicture();
            return true;
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (RuntimeUiException exception)
        {
            CurveEditor.ReportLoadFailure(
                $"Could not read the runtime curve: {exception.Message}");
        }

        return false;
    }

    private async Task ReloadCurveAsync()
    {
        if (await LoadCurveAsync(isReload: true).ConfigureAwait(true))
        {
            Announce("Curve loaded.");
        }
        else if (CurveEditor.LoadError is { } error)
        {
            Announce(error);
        }
    }

    /// <summary>
    /// Opens the part of what is in use, unless the person has chosen another. When it is not known
    /// what is in use, what is open stays open: that can be over in a second. After a fault or
    /// without the service it closes, and an emergency ends every choice too.
    /// </summary>
    private void FollowWhatIsInUse()
    {
        CoolingMode? inUse = InUse.Cooling(Connection);
        string? lockedBy = !Connection.IsOnline ? "Offline"
            : Connection.RuntimeStateName is "Faulted" or "EmergencyHandoff"
                ? Connection.RuntimeStateName
                : null;
        if (lockedBy is not null && lockedBy != _lockedBy)
        {
            _choice = null;
            Open(inUse);
        }

        _lockedBy = lockedBy;
        if (inUse is not null && (_choice is null || _choice == inUse))
        {
            _choice = null;
            Open(inUse);
        }
    }

    /// <summary>
    /// Moves the sliders to the Fixed speeds in force, once each time those change, so that a
    /// poll never fights someone who is moving a slider.
    /// </summary>
    private void ShowFixedInForce()
    {
        (int Fan1, int Fan2)? inForce = Connection.FixedTargetsInForce;
        if (inForce == _shownFixedInForce)
        {
            return;
        }

        _shownFixedInForce = inForce;
        if (inForce is not { } targets)
        {
            return;
        }

        if (targets.Fan1 != targets.Fan2)
        {
            LinkFans = false;
        }

        Fan1Target = targets.Fan1;
        Fan2Target = targets.Fan2;
    }

    /// <summary>
    /// Runs a cooling command and, when it fails, drops the choice for what is in use. When that is
    /// not known, the choice stays where it was.
    /// </summary>
    private async Task RunAndFollowAsync(
        CoolingChange change,
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command,
        string? ended = null,
        AtChange test = AtChange.EndsFirst)
    {
        await RunCoolingCommandAsync(change, command, ended, test).ConfigureAwait(true);
        if (StatusIsError && InUse.Cooling(Connection) is not null)
        {
            _choice = null;
            Refresh();
        }
    }

    private async Task ApplyFirmwareAutoAsync() =>
        await RunAndFollowAsync(CoolingChange.Firmware, async (client, token) =>
        {
            RuntimeCommandResultDto result = await client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest("Auto", null, null),
                token).ConfigureAwait(false);
            return Describe(result, "Firmware");
        }, test: AtChange.EndsBeside).ConfigureAwait(true);

    private async Task ApplyFixedAsync()
    {
        int fan1 = _fan1Target;
        int fan2 = _fan2Target;

        // A new speed for the Fixed that is on changes nothing that a stress test goes by.
        AtChange test = Connection.IsFixedInForce ? AtChange.GoesOn : AtChange.EndsFirst;
        await RunAndFollowAsync(CoolingChange.Fixed(fan1, fan2), async (client, token) =>
        {
            RuntimeCommandResultDto result = await client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest("Fixed", fan1, fan2),
                token).ConfigureAwait(false);
            return Describe(result, "Fixed");
        }, test: test).ConfigureAwait(true);
    }

    private async Task StartDynamicAsync() =>
        await RunAndFollowAsync(CoolingChange.Start, async (client, token) =>
        {
            RuntimeStatusDto status = await client
                .StartThermalControlAsync("default", token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(status);
            var started = RuntimeCommandOutcome.Ok("Dynamic cooling started on the built-in curve.");
            return Display.IsLiveSession(status.State)
                ? started with { Brief = "Dynamic was started." }
                : RuntimeCommandOutcome.Fail(
                    status.LastFailureReason ??
                    $"Runtime Core reported {status.State} instead of Running.");
        }, "Dynamic was started, but ended again.").ConfigureAwait(true);

    private async Task StopDynamicAsync()
    {
        string? before = Connection.RuntimeStateName;

        // Only a service that says when a Fixed ended can tell that one is over.
        string? takenForOn = before is "Running" ? "Dynamic"
            : Connection.StopEndsFixed && Connection.CanWatchFixed ? "Fixed"
            : null;
        CoolingChange stop = Connection.StopEndsFixed ? CoolingChange.StopFixed
            : Connection.StopEndsSomethingNotSeen ? CoolingChange.StopFanControl
            : CoolingChange.Stop;
        Connection.NoticeStop();
        await RunAndFollowAsync(stop, async (client, token) =>
        {
            StopThermalControlResultDto result = await client
                .StopThermalControlAsync(token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(result.FinalStatus);
            return result.Succeeded
                ? DescribeStop(
                    before,
                    result.FinalStatus.State,
                    result.SessionWasActive ? null : takenForOn)
                : RuntimeCommandOutcome.Fail(result.Message) with
                {
                    Failure = result.Message == ServiceSentence.NothingToHandOver
                        ? "Nothing was changed."
                        : null
                };
        }, test: AtChange.EndsBeside).ConfigureAwait(true);
    }

    /// <summary>
    /// What a Stop did that the service calls a success. After an emergency there was nothing left to
    /// stop, and in a fault it is the laptop taking the fans that counts.
    /// </summary>
    /// <param name="before">The state in which Stop was pressed, as far as the app knew.</param>
    /// <param name="after">The state it ended in.</param>
    /// <param name="alreadyOver">
    /// "Dynamic" or "Fixed" when the app took it for on, but the service had nothing left to stop.
    /// </param>
    private static RuntimeCommandOutcome DescribeStop(string? before, string after, string? alreadyOver)
    {
        string? news = (before, after) switch
        {
            (_, "Stopped") when alreadyOver is not null =>
                $"{alreadyOver} had already ended. Nothing was changed.",
            ("EmergencyHandoff", "EmergencyHandoff") =>
                "Fan control had already ended. Nothing was changed.",
            ("Faulted", "EmergencyHandoff") =>
                "The laptop has taken the fans. Fan control stays locked.",
            ("Faulted", "Stopped") => "The laptop has taken the fans.",
            ("Faulted", "Faulted") => "Nothing was changed. The fault is still there.",
            _ => null
        };
        var outcome = RuntimeCommandOutcome.Ok(news ?? "Dynamic was stopped.");
        return outcome with { IsNews = news is not null };
    }

    private ChoiceMark MarkOf(CoolingMode mode) =>
        InUse.Cooling(Connection) == mode ? ChoiceMark.InUse
        : _choice == mode && Connection.CanChoose ? ChoiceMark.Chosen
        : ChoiceMark.NotInUse;

    /// <summary>A change is over, which the words beside the choices wait for.</summary>
    internal void RaiseNote() => Raise(nameof(Note));

    private void RaiseMarks() => RaiseAll(
        nameof(FirmwareMark),
        nameof(FixedMark),
        nameof(DynamicMark),
        nameof(Note),
        nameof(Unknown),
        nameof(HasUnknown));

    private int Snap(int value)
    {
        int clamped = Math.Clamp(
            value,
            RuntimeUiPolicy.MinimumFanRpm,
            RuntimeUiPolicy.MaximumFanRpm);
        int rounded = (int)Math.Round(
            clamped / (double)RuntimeUiPolicy.FanRpmIncrement,
            MidpointRounding.AwayFromZero) * RuntimeUiPolicy.FanRpmIncrement;
        return Math.Clamp(
            rounded,
            RuntimeUiPolicy.MinimumFanRpm,
            RuntimeUiPolicy.MaximumFanRpm);
    }
}
