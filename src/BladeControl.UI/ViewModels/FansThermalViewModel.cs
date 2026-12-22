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
    private string? _lockedBy;
    private (int Fan1, int Fan2)? _shownFixedInForce;

    public FansThermalViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        Action<string>? copyToClipboard = null)
        : base(
            connection,
            lifetime,
            "Fans",
            "Fans & Thermal",
            "Cooling ownership, fixed targets and the dynamic curve",
            Icons.Fans)
    {
        CurveEditor = new ThermalCurveEditorViewModel(copyToClipboard);
        ApplyFirmwareAutoCommand = new AsyncRelayCommand(
            ApplyFirmwareAutoAsync,
            () => Connection.CanApplyStaticProfile);
        ApplyFixedCommand = new AsyncRelayCommand(
            ApplyFixedAsync,
            () => Connection.CanApplyStaticProfile);
        StartDynamicCommand = new AsyncRelayCommand(
            StartDynamicAsync,
            () => Connection.CanStartThermalControl);
        StopDynamicCommand = new AsyncRelayCommand(
            StopDynamicAsync,
            () => Connection.CanStopThermalControl);
        ReloadCurveCommand = new AsyncRelayCommand(
            ReloadCurveAsync,
            () => Connection.IsOnline);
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
    /// The mode whose part of the page is open. Setting it is a person's choice; without one it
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

            RaiseAll(
                nameof(IsFirmwareAutoSelected),
                nameof(IsFixedSelected),
                nameof(IsDynamicSelected),
                nameof(HasFixedNotice),
                nameof(BlockedReasonWhenClosed),
                nameof(HasBlockedReasonWhenClosed));
        }
    }

    public bool IsFirmwareAutoSelected
    {
        get => _mode == CoolingMode.FirmwareAuto;
        set
        {
            if (value)
            {
                Mode = CoolingMode.FirmwareAuto;
            }
        }
    }

    public bool IsFixedSelected
    {
        get => _mode == CoolingMode.Fixed;
        set
        {
            if (value)
            {
                Mode = CoolingMode.Fixed;
            }
        }
    }

    public bool IsDynamicSelected
    {
        get => _mode == CoolingMode.DynamicCurve;
        set
        {
            if (value)
            {
                Mode = CoolingMode.DynamicCurve;
            }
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
            return StateNote.For(Connection, inUse is not null, _choice is not null && _choice != inUse);
        }
    }

    /// <summary>For how long it stays unknown who has the fans, after a fault.</summary>
    public string? Unknown =>
        StateNote.Unknown(Connection, InUse.Cooling(Connection) is not null);

    /// <summary>
    /// Why nothing can be changed, while no part of the page is open to say it. Each part has its
    /// own.
    /// </summary>
    public string? BlockedReasonWhenClosed => _mode is null ? ProfileBlockedReason : null;

    public bool HasBlockedReasonWhenClosed => !string.IsNullOrEmpty(BlockedReasonWhenClosed);

    public bool HasUnknown => Unknown is not null;

    /// <summary>Whatever is chosen: the way out must not hide behind a choice.</summary>
    public bool ShowsStop => Connection.ShowsStop;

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

                Raise(nameof(FixedSummary));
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

                Raise(nameof(FixedSummary));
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

    public string FixedSummary => $"Fan 1 {_fan1Target:N0} RPM · Fan 2 {_fan2Target:N0} RPM";

    /// <summary>
    /// Fixed ignores heat, so say so while it is being chosen. Once it may be on, the first line
    /// says it instead.
    /// </summary>
    public bool HasFixedNotice => IsFixedSelected && !Connection.MayFixedBeOn;

    public string FixedNoticeTitle => FixedMessage.Title(Connection);

    public string FixedNoticeDetail => FixedMessage.Detail;

    // Live state ------------------------------------------------------------
    public string EffectiveFanTarget => Display.HasCurrentFanTarget(
        Connection.IsOnline,
        Connection.RuntimeStateName,
        Connection.Status?.CurrentProfile)
        ? Display.Rpm(Connection.Status?.CurrentEffectiveFanTargetRpm)
        : Display.Unavailable;

    public string ActiveCurve => Display.HasCurrentFanTarget(
        Connection.IsOnline,
        Connection.RuntimeStateName,
        Connection.Status?.CurrentProfile)
        ? Display.Text(Connection.Status?.CurrentProfile)
        : Display.Unavailable;

    public string ThermalSession => !Connection.IsOnline &&
        !string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? $"Last reported · {Display.ThermalSession(Connection.RuntimeStateName)}"
        : Display.ThermalSession(Connection.RuntimeStateName);

    public StatusTone ThermalSessionTone => Connection.IsOnline
        ? Display.RuntimeStateTone(Connection.RuntimeStateName)
        : StatusTone.Muted;

    public string TelemetryHealth => TelemetryHealthPresentation.Text;

    public string? TelemetryHealthDetail => Connection.Status is null
        ? null
        : !Display.HasThermalSessionEvidence(Connection.Status)
        ? Observation == SessionObservationScope.LastReported
            ? Display.LastReportedNoSessionTelemetryDetail
            : Display.NoSessionTelemetryDetail
        : Connection.Status?.TelemetryHealth?.Reason;

    public StatusTone TelemetryHealthTone => TelemetryHealthPresentation.Tone;

    /// <summary>
    /// The firmware's own fan report. The Razer 0x0D81 field has not been proven to be a
    /// physical tachometer, so it is labelled as a firmware-reported value throughout.
    /// </summary>
    public string FirmwareFan1Value => HasKnownFans
        ? Display.FirmwareFanValue(Connection.Fan?.Fan1Rpm ?? 0)
        : Display.Unavailable;

    public string FirmwareFan2Value => HasKnownFans
        ? Display.FirmwareFanValue(Connection.Fan?.Fan2Rpm ?? 0)
        : Display.Unavailable;

    /// <summary>One word when both fans agree, otherwise each fan by itself.</summary>
    public string FirmwareFanMode =>
        !HasKnownFans || Connection.KnownState?.Mode is not { } mode ? Display.Unavailable
        : mode.Zone1FanMode == mode.Zone2FanMode ? Display.Text(mode.Zone1FanMode)
        : $"Fan 1 {Display.Text(mode.Zone1FanMode)}, fan 2 {Display.Text(mode.Zone2FanMode)}";

    public string? ProfileBlockedReason => Connection.StaticProfileBlockedReason;

    public bool HasProfileBlockedReason => !string.IsNullOrEmpty(ProfileBlockedReason);

    public string? StartBlockedReason => Connection.ThermalStartBlockedReason;

    public bool HasStartBlockedReason => !string.IsNullOrEmpty(StartBlockedReason);

    public override void Refresh()
    {
        FollowWhatIsInUse();
        ShowFixedInForce();
        RaiseMarks();

        RaiseAll(
            nameof(EffectiveFanTarget), nameof(ActiveCurve),
            nameof(ThermalSession), nameof(ThermalSessionTone),
            nameof(TelemetryHealth), nameof(TelemetryHealthDetail), nameof(TelemetryHealthTone),
            nameof(FirmwareFan1Value), nameof(FirmwareFan2Value), nameof(FirmwareFanMode),
            nameof(ProfileBlockedReason), nameof(HasProfileBlockedReason),
            nameof(BlockedReasonWhenClosed), nameof(HasBlockedReasonWhenClosed),
            nameof(StartBlockedReason), nameof(HasStartBlockedReason),
            nameof(HasFixedNotice), nameof(FixedNoticeTitle));
        ApplyFirmwareAutoCommand.RaiseCanExecuteChanged();
        ApplyFixedCommand.RaiseCanExecuteChanged();
        StartDynamicCommand.RaiseCanExecuteChanged();
        StopDynamicCommand.RaiseCanExecuteChanged();
        ReloadCurveCommand.RaiseCanExecuteChanged();
    }

    public override void Activate()
    {
        Refresh();
        if (!_curveLoaded && Connection.IsOnline)
        {
            _ = LoadCurveAsync();
        }
    }

    /// <summary>Reads the runtime's own curve document so the editor shows what is actually in force.</summary>
    public async Task LoadCurveAsync()
    {
        if (!Connection.IsOnline)
        {
            return;
        }

        try
        {
            StoredThermalCurveDocument document = await Connection.Client
                .GetThermalCurveAsync("default", Lifetime).ConfigureAwait(true);
            CurveEditor.Load(document);
            _curveLoaded = true;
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
    }

    private async Task ReloadCurveAsync()
    {
        await LoadCurveAsync().ConfigureAwait(true);
        if (CurveEditor.LoadError is { } error)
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
        Func<IRuntimeUiClient, CancellationToken, Task<RuntimeCommandOutcome>> command)
    {
        await RunCoolingCommandAsync(change, command).ConfigureAwait(true);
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
            return Describe(result, "Cooling returned to firmware Auto");
        }).ConfigureAwait(true);

    private async Task ApplyFixedAsync()
    {
        int fan1 = _fan1Target;
        int fan2 = _fan2Target;
        await RunAndFollowAsync(CoolingChange.Fixed(fan1, fan2), async (client, token) =>
        {
            RuntimeCommandResultDto result = await client.ApplyFanProfileAsync(
                new ApplyFanProfileRequest("Fixed", fan1, fan2),
                token).ConfigureAwait(false);
            return Describe(result, $"Fixed target applied ({fan1:N0} / {fan2:N0} RPM)");
        }).ConfigureAwait(true);
    }

    private async Task StartDynamicAsync() =>
        await RunAndFollowAsync(CoolingChange.Start, async (client, token) =>
        {
            RuntimeStatusDto status = await client
                .StartThermalControlAsync("default", token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(status);
            return Display.IsLiveSession(status.State)
                ? RuntimeCommandOutcome.Ok("Dynamic cooling started on the built-in curve.")
                : RuntimeCommandOutcome.Fail(
                    status.LastFailureReason ??
                    $"Runtime Core reported {status.State} instead of Running.");
        }).ConfigureAwait(true);

    private async Task StopDynamicAsync() =>
        await RunAndFollowAsync(CoolingChange.Stop, async (client, token) =>
        {
            StopThermalControlResultDto result = await client
                .StopThermalControlAsync(token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(result.FinalStatus);
            return result.Succeeded
                ? RuntimeCommandOutcome.Ok(result.Message)
                : RuntimeCommandOutcome.Fail(result.Message);
        }).ConfigureAwait(true);

    private (string Text, StatusTone Tone) TelemetryHealthPresentation
    {
        get
        {
            TelemetryHealthDto? health = Connection.Status?.TelemetryHealth;
            if (Connection.Status is null)
            {
                return (Display.Unavailable, StatusTone.Muted);
            }

            if (!Display.HasThermalSessionEvidence(Connection.Status))
            {
                return Observation == SessionObservationScope.LastReported
                    ? (Display.LastReportedNoSessionTelemetry, StatusTone.Muted)
                    : (Display.NoSessionTelemetry, StatusTone.Muted);
            }

            if (health is null)
            {
                return (Display.Unavailable, StatusTone.Muted);
            }

            string text = health.IsHealthy ? "Healthy" : health.Kind;
            return Observation switch
            {
                SessionObservationScope.Current => (text, Display.HealthTone(health)),
                SessionObservationScope.Starting =>
                    ($"Retained while session starts · {text}", StatusTone.Muted),
                SessionObservationScope.Stopping =>
                    ($"Retained while session stops · {text}", StatusTone.Muted),
                SessionObservationScope.LastReported =>
                    ($"Last reported · {text}", StatusTone.Muted),
                SessionObservationScope.LastSession =>
                    ($"Last session · {text}", StatusTone.Muted),
                _ => (Display.Unavailable, StatusTone.Muted)
            };
        }
    }

    private SessionObservationScope Observation => Display.SessionObservation(
        Connection.IsOnline,
        Connection.RuntimeStateName);

    private bool HasKnownFans => Connection.KnownState is not null;

    private static RuntimeCommandOutcome Describe(RuntimeCommandResultDto result, string success)
    {
        string message = string.IsNullOrWhiteSpace(result.Message)
            ? $"{result.Outcome ?? "Applied"}."
            : $"{result.Outcome ?? "Applied"} — {result.Message}";
        return result.Succeeded
            ? RuntimeCommandOutcome.Ok($"{success}. {message}")
            : RuntimeCommandOutcome.Fail(message);
    }

    private ChoiceMark MarkOf(CoolingMode mode) =>
        InUse.Cooling(Connection) == mode ? ChoiceMark.InUse
        : _choice == mode && Connection.CanChoose ? ChoiceMark.Chosen
        : ChoiceMark.NotInUse;

    private void RaiseMarks() => RaiseAll(
        nameof(FirmwareMark),
        nameof(FixedMark),
        nameof(DynamicMark),
        nameof(Note),
        nameof(Unknown),
        nameof(HasUnknown),
        nameof(ShowsStop));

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
