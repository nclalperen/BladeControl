using System.ComponentModel;
using System.Globalization;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>The part of the small panel that is open. Its button is the one below everything.</summary>
public enum PanelPart
{
    None,
    Levels,
    Fixed,
    Dynamic
}

/// <summary>
/// Compact projection of the application-level session. It owns no IPC client, poll loop,
/// hardware object or timer; commands delegate to the same validated view models as Full App.
/// </summary>
public sealed class CompactControlViewModel : ObservableObject, IDisposable
{
    private readonly ShellViewModel _shell;
    private bool _disposed;

    public CompactControlViewModel(ShellViewModel shell)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        SelectBalancedCommand = new RelayCommand(
            () => ApplyPerformance("Balanced"),
            () => Connection.CanApplyStaticProfile);
        SelectSilentCommand = new RelayCommand(
            () => ApplyPerformance("Silent"),
            () => Connection.CanApplyStaticProfile);
        SelectCustomCommand = new RelayCommand(
            () => Performance.TrySelectMode("Custom"),
            () => Connection.CanApplyStaticProfile);
        ApplyCustomCommand = Performance.ApplyCommand;

        // Cooling is about who drives the fans, and nothing else. Putting the firmware profile
        // names in this row conflated two independent things: performance mode is a power
        // ceiling, cooling is fan ownership, and every combination of the two is valid on this
        // hardware. Which firmware curve is running is shown as context beside the control
        // rather than duplicated as a second copy of the performance selector.
        SelectFirmwareCommand = new RelayCommand(
            ApplyFirmwareAuto,
            () => Connection.CanApplyStaticProfile);
        SelectFixedCommand = new RelayCommand(
            () => Fans.Mode = CoolingMode.Fixed,
            () => Connection.CanIssueCommand && Connection.CanChoose);
        SelectDynamicCommand = new RelayCommand(
            () => Fans.Mode = CoolingMode.DynamicCurve,
            () => Connection.CanIssueCommand && Connection.CanChoose);
        ApplyFixedCommand = Fans.ApplyFixedCommand;
        StartDynamicCommand = Fans.StartDynamicCommand;
        StopDynamicCommand = Fans.StopDynamicCommand;

        Connection.Updated += Refresh;
        Connection.PropertyChanged += OnConnectionPropertyChanged;
        Performance.PropertyChanged += OnChildPropertyChanged;
        Fans.PropertyChanged += OnChildPropertyChanged;
        _shell.PropertyChanged += OnShellPropertyChanged;
        Refresh();
    }

    public RuntimeConnection Connection => _shell.Connection;

    public FirstLineViewModel FirstLine => _shell.FirstLine;

    public PerformanceViewModel Performance => _shell.Performance;

    public FansThermalViewModel Fans => _shell.FansThermal;

    public RelayCommand SelectBalancedCommand { get; }

    public RelayCommand SelectSilentCommand { get; }

    public RelayCommand SelectCustomCommand { get; }

    public AsyncRelayCommand ApplyCustomCommand { get; }

    public RelayCommand SelectFirmwareCommand { get; }

    public RelayCommand SelectFixedCommand { get; }

    public RelayCommand SelectDynamicCommand { get; }

    public AsyncRelayCommand ApplyFixedCommand { get; }

    public AsyncRelayCommand StartDynamicCommand { get; }

    public AsyncRelayCommand StopDynamicCommand { get; }

    public IReadOnlyList<UiLaunchMode> LaunchModes { get; } = Enum.GetValues<UiLaunchMode>();

    public IReadOnlyList<CompactCloseBehavior> CloseBehaviors { get; } =
        Enum.GetValues<CompactCloseBehavior>();

    public UiLaunchMode LaunchMode
    {
        get => _shell.LaunchMode;
        set
        {
            if (_shell.LaunchMode != value)
            {
                _shell.LaunchMode = value;
                Raise();
            }
        }
    }

    /// <summary>
    /// Sign-in launch preference, surfaced in the compact Settings expander because that is
    /// where a daily-use utility's own behaviour belongs. Delegates to the shell so the
    /// registry write and the persisted setting stay in step.
    /// </summary>
    public bool StartWithWindows
    {
        get => _shell.StartWithWindows;
        set
        {
            if (_shell.StartWithWindows != value)
            {
                _shell.StartWithWindows = value;
                Raise();
            }
        }
    }

    public CompactCloseBehavior CompactCloseBehavior
    {
        get => _shell.CompactCloseBehavior;
        set
        {
            if (_shell.CompactCloseBehavior != value)
            {
                _shell.CompactCloseBehavior = value;
                Raise();
            }
        }
    }

    public string ConnectionText => Connection.State == RuntimeConnectionState.Online
        ? "Online"
        : Connection.IsAwaitingRuntimeStartup ? "Starting…"
        : Connection.State == RuntimeConnectionState.Connecting ? "Connecting"
        : "Offline";

    public StatusTone ConnectionTone => Connection.State == RuntimeConnectionState.Online
        ? StatusTone.Good
        : Connection.IsAwaitingRuntimeStartup ||
            Connection.State == RuntimeConnectionState.Connecting
            ? StatusTone.Warning
            : StatusTone.Danger;

    public string? EmergencyAnnouncement => _shell.EmergencyAnnouncement;

    public string? EmergencySubject => _shell.EmergencySubject;

    public string? ResultAnnouncement => _shell.ResultAnnouncement;

    public string CpuTemperature => _shell.Dashboard.CpuTemperature;

    public string GpuTemperature => _shell.Dashboard.GpuTemperature;

    public string TelemetryCaption => TelemetryPresentation.Text;

    public StatusTone TelemetryTone => TelemetryPresentation.Tone;

    // --- The FAN tile -------------------------------------------------------------------
    //
    // The compact window shows CPU, FAN and GPU side by side, and the fan figure is the one
    // that has to be handled carefully. No physical tachometer signal has been found on this
    // machine: 0x0D81 returns the firmware's commanded target echoed back, LibreHardwareMonitor
    // reports no fan sensors, and NVML reports fan speed as unavailable. So there is no measured
    // RPM to show, and presenting a commanded value as though it were one would be a claim the
    // evidence does not support.
    //
    // What is shown instead is what BladeControl actually knows: the target it asked for, said
    // plainly to be a target. Under firmware Auto there is no BladeControl target at all, and
    // the last one is meaningless, so the tile shows nothing rather than a stale number.

    /// <summary>The number under FAN, or an em dash when there is nothing truthful to show.</summary>
    public string FanValue => FanPresentation.Value;

    /// <summary>What the number above it is, in the user's words rather than the protocol's.</summary>
    public string FanCaption => FanPresentation.Caption;

    /// <summary>Reads "Firmware Auto" where a measured speed would otherwise sit.</summary>
    public string FanHeading => FanPresentation.Heading;

    public StatusTone FanTone => FanPresentation.Tone;

    /// <summary>
    /// One fan control for the user; both zones still travel over IPC explicitly.
    /// </summary>
    /// <remarks>
    /// This machine has two fans and the protocol addresses them separately, which the runtime
    /// keeps doing. Exposing that as two sliders asked the user to make a decision they have no
    /// basis for, and invited them to desynchronise the zones for no benefit. The compact window
    /// offers one number and keeps the zones together.
    /// </remarks>
    public int FanTarget
    {
        get => Fans.Fan1Target;
        set
        {
            Fans.LinkFans = true;
            Fans.Fan1Target = value;
            Raise(nameof(FanTarget));
            Raise(nameof(FanValue));
        }
    }

    public int MinimumFanRpm => Fans.MinimumFanRpm;

    public int MaximumFanRpm => Fans.MaximumFanRpm;

    public int FanRpmIncrement => Fans.FanRpmIncrement;

    // --- Emergency handoff --------------------------------------------------------------
    //
    // A latched terminal state for the session, not a transient one. The interface used to
    // describe it as in progress, which reads as "wait and it will resolve"; nothing resolves,
    // because resuming automatically after a thermal emergency is how a loop starts.

    public bool IsEmergencyHandoff => Connection.IsOnline &&
        string.Equals(Connection.RuntimeStateName, "EmergencyHandoff", StringComparison.Ordinal);

    // --- Performance levels -------------------------------------------------------------

    /// <summary>
    /// The modelled CPU levels, including the ones this build will not send.
    /// </summary>
    /// <remarks>
    /// Shown disabled rather than omitted. A level that is simply absent looks like the hardware
    /// does not have it; a level that is present and greyed out says it exists and this build
    /// does not set it.
    /// </remarks>
    public IReadOnlyList<PolicyOptionViewModel> CpuLevels => Performance.CpuLevels;

    public IReadOnlyList<PolicyOptionViewModel> GpuLevels => Performance.GpuLevels;

    public bool IsBalancedSelected => Performance.SelectedMode == "Balanced";

    public bool IsSilentSelected => Performance.SelectedMode == "Silent";

    public bool IsCustomSelected => Performance.IsCustomSelected;

    /// <summary>Not after an emergency or a fault: the space is for Stop, and none can be chosen.</summary>
    public bool ShowsLevels => IsCustomSelected && Connection.CanChoose;

    /// <summary>The levels in use, in words, while <see cref="ShowsLevels"/> hides them.</summary>
    public string? LockedLevels =>
        Connection.IsLocked &&
        InUse.Performance(Connection) is { Mode.Zone1PerformanceMode: "Custom" } state
            ? $"CPU {state.CpuLevel} · GPU {state.GpuLevel}"
            : null;

    public bool HasLockedLevels => LockedLevels is not null;

    public ChoiceMark BalancedMark => MarkOf("Balanced");

    public ChoiceMark SilentMark => MarkOf("Silent");

    public ChoiceMark CustomMark => MarkOf("Custom");

    public ChoiceMark FirmwareMark => Fans.FirmwareMark;

    public ChoiceMark FixedMark => Fans.FixedMark;

    public ChoiceMark DynamicMark => Fans.DynamicMark;

    public bool ShowsStop => Fans.ShowsStop;

    // The selected ones below open a part of the panel. They say nothing about what is in use.
    public bool IsFirmwareSelected => Fans.Mode == CoolingMode.FirmwareAuto;

    /// <summary>Which firmware curve is running, named rather than duplicated as a control.</summary>
    public string FirmwareCurveLabel =>
        InUse.Performance(Connection)?.Mode.Zone1PerformanceMode switch
        {
            "Silent" => "Silent curve",
            "Balanced" => "Balanced curve",
            _ => "firmware curve"
        };

    /// <summary>
    /// The line under Firmware. It claims the fans for the firmware only when Firmware is in use.
    /// </summary>
    public string? FirmwareDetail => EmergencyMessage.For(Connection) is not null
        ? null
        : InUse.Cooling(Connection) == CoolingMode.FirmwareAuto
            ? $"Firmware owns cooling · following the {FirmwareCurveLabel}."
            : CurrentStateMessage.Cooling(Connection);

    public bool HasFirmwareDetail => IsFirmwareSelected && FirmwareDetail is not null;

    public bool IsFixedSelected => Fans.Mode == CoolingMode.Fixed;

    public bool IsDynamicSelected => Fans.Mode == CoolingMode.DynamicCurve;

    public bool IsDynamicRunning => Display.IsDynamicSessionEngaged(
        Connection.IsOnline,
        Connection.RuntimeStateName);

    public bool IsDynamicStopped => !IsDynamicRunning;

    public string DynamicState => !Connection.ServiceAnswers &&
        !string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? $"Last reported · {Display.ThermalSession(Connection.RuntimeStateName)}"
        : Display.ThermalSession(Connection.RuntimeStateName);

    public string DynamicTarget => Fans.EffectiveFanTarget;

    public string? DynamicBlockedReason => Fans.StartBlockedReason;

    public bool HasDynamicBlockedReason => !string.IsNullOrWhiteSpace(DynamicBlockedReason);

    // The new layout is not built yet. These keep what the panel does today.
    public PanelPart OpenPart => PanelPart.None;

    public RelayCommand ShowLevelsCommand { get; } = new(() => { }, () => false);

    public RelayCommand ShowCoolingCommand { get; } = new(() => { }, () => false);

    public RelayCommand UndoCommand { get; } = new(() => { }, () => false);

    public bool ShowsTwoFans => false;

    public int Fan1Target
    {
        get => FanTarget;
        set => FanTarget = value;
    }

    public int Fan2Target
    {
        get => FanTarget;
        set => FanTarget = value;
    }

    public string? ApplyNote => DynamicBlockedReason;

    public string? OperationBrief => OperationMessage;

    public string? OperationMessage => OperationPresentation.Message;

    public bool OperationIsError => OperationPresentation.IsError;

    public StatusTone OperationTone => OperationIsError ? StatusTone.Danger : StatusTone.Good;

    public bool HasOperationMessage => OperationPresentation.Message is not null;

    public string FooterText => FooterPresentation.Text;

    public StatusTone FooterTone => FooterPresentation.Tone;

    private (string Text, StatusTone Tone) TelemetryPresentation
    {
        get
        {
            if (Connection.Telemetry is null)
            {
                return ("No telemetry yet", StatusTone.Muted);
            }

            if (!Connection.IsOnline)
            {
                return ("Last known telemetry · Runtime Core offline", StatusTone.Muted);
            }

            // Only Running owns cooling. A fresh provider sample in any other state is a
            // monitoring snapshot; a stale one is the last observation, never live session
            // telemetry. Text and tone come from this one classification so they cannot drift.
            SessionObservationScope observation = Display.SessionObservation(
                Connection.IsOnline,
                Connection.RuntimeStateName);
            if (observation != SessionObservationScope.Current)
            {
                string text = observation switch
                {
                    SessionObservationScope.Starting =>
                        "Retained telemetry · session starting",
                    SessionObservationScope.Stopping =>
                        "Retained telemetry · session stopping",
                    SessionObservationScope.LastSession when Connection.IsTelemetryStale =>
                        $"Last known telemetry · " +
                            $"{Display.ThermalSession(Connection.RuntimeStateName)}",
                    _ => "Monitoring snapshot"
                };
                return (text, StatusTone.Muted);
            }

            return Connection.IsTelemetryStale
                ? ("Telemetry stale", StatusTone.Warning)
                : ("Live telemetry", StatusTone.Good);
        }
    }

    private (string? Message, bool IsError) OperationPresentation
    {
        get
        {
            PageViewModel latest = Performance.StatusMessageRevision >=
                Fans.StatusMessageRevision
                ? Performance
                : Fans;
            return string.IsNullOrWhiteSpace(latest.StatusMessage)
                ? (null, false)
                : (latest.StatusMessage, latest.StatusIsError);
        }
    }

    private (string Heading, string Value, string Caption, StatusTone Tone) FanPresentation
    {
        get
        {
            if (!Connection.IsOnline)
            {
                return ("FAN", Display.Unavailable, "runtime offline", StatusTone.Danger);
            }

            if (IsSilent && Connection.RuntimeStateName is not "Stopped")
            {
                return ("FAN", Display.Unavailable, "not known", StatusTone.Warning);
            }

            if (IsEmergencyHandoff)
            {
                return ("FIRMWARE", Display.Unavailable, "firmware owns cooling",
                    StatusTone.Warning);
            }

            bool authoritativeFixed = string.Equals(
                Connection.Status?.CurrentProfile,
                "Fan/Fixed",
                StringComparison.Ordinal);
            if (!authoritativeFixed &&
                Display.HasCurrentCoolingSnapshot(
                    Connection.IsOnline,
                    Connection.RuntimeStateName) &&
                Fans.FirmwareMark == ChoiceMark.InUse &&
                !IsFixedSelected)
            {
                // The direct fan profile has no timestamp. Stable Stopped state lets us show
                // the snapshot as context, but not promote it to a current ownership claim.
                return ("FIRMWARE", Display.Unavailable,
                    $"profile snapshot · {FirmwareCurveLabel}", StatusTone.Muted);
            }

            if (!authoritativeFixed &&
                Connection.RuntimeStateName is "Stopped" &&
                Fans.Mode == CoolingMode.Fixed)
            {
                // This is the editor value, not a command known to be in force. Keep the useful
                // preview but name it as unapplied so it cannot impersonate the current target.
                return ("FAN", Fans.Fan1Target.ToString("N0", CultureInfo.CurrentCulture),
                    "selected target · not applied", StatusTone.Neutral);
            }

            if (!Display.HasCurrentFanTarget(
                    Connection.IsOnline,
                    Connection.RuntimeStateName,
                    Connection.Status?.CurrentProfile))
            {
                string caption = Connection.RuntimeStateName switch
                {
                    "Faulted" => "runtime fault · open Diagnostics",
                    "Starting" => "session starting",
                    "Stopping" => "session stopping",
                    "Stopped" => "not known",
                    _ => "target unavailable"
                };
                return ("FAN", Display.Unavailable, caption,
                    Display.RuntimeStateTone(Connection.RuntimeStateName));
            }

            if (authoritativeFixed)
            {
                bool doubtful = !InUse.NamesFixed(Connection);
                return Connection.Status?.CurrentEffectiveFanTargetRpm is { } target
                    ? ("FAN", target.ToString("N0", CultureInfo.CurrentCulture),
                        doubtful ? "target · not confirmed" : "target",
                        doubtful ? StatusTone.Warning : StatusTone.Good)
                    : ("FAN", Display.Unavailable,
                        "fixed target unavailable", StatusTone.Warning);
            }

            return Connection.Status?.CurrentEffectiveFanTargetRpm is { } dynamicTarget
                ? ("FAN", Display.Rpm(dynamicTarget), "dynamic target", StatusTone.Good)
                : ("FAN", Display.Unavailable,
                    "dynamic target unavailable", StatusTone.Warning);
        }
    }

    /// <summary>
    /// Online, but the service no longer answers, so what it said last holds no longer. A fault
    /// never said who has the fans, so it stays as it is.
    /// </summary>
    private bool IsSilent => Connection.IsOnline &&
        !Connection.ServiceAnswers &&
        Connection.RuntimeStateName is not "Faulted";

    private (string Text, StatusTone Tone) FooterPresentation
    {
        get
        {
            if (Connection.IsAwaitingRuntimeStartup)
            {
                return ("Connecting to BladeControl Runtime…", StatusTone.Muted);
            }

            // A retained status snapshot must never colour a transport failure. Previously a
            // disconnect after Running produced the literal text "Runtime offline" in green.
            if (!Connection.IsOnline)
            {
                return ("Runtime offline", StatusTone.Danger);
            }

            string? state = Connection.RuntimeStateName;
            if (Connection.IsFixedInForce && !InUse.NamesFixed(Connection))
            {
                return ("Fixed may still be on", StatusTone.Warning);
            }

            if (IsSilent)
            {
                return ("Not known who controls the fans", StatusTone.Warning);
            }

            if (state is "Running" && Fans.EffectiveFanTarget == Display.Unavailable)
            {
                return ("Dynamic · target unavailable", StatusTone.Warning);
            }

            string text = state switch
            {
                "EmergencyHandoff" => "The laptop controls the fans",
                "Faulted" when EmergencyMessage.For(Connection) is not null =>
                    "Fan control not confirmed",
                "Faulted" =>
                    $"Runtime fault · {Connection.Status?.LastFailureReason ?? "open Diagnostics"}",
                "Running" => $"Dynamic · {Fans.EffectiveFanTarget}",
                "Starting" => "Dynamic · Starting",
                "Stopping" => "Dynamic · Stopping",
                "Stopped" when
                    string.Equals(
                        Connection.Status?.CurrentProfile,
                        "Fan/Fixed",
                        StringComparison.Ordinal) =>
                    Fans.EffectiveFanTarget == Display.Unavailable
                        ? "Fixed fan target"
                        : $"Fixed · {Fans.EffectiveFanTarget}",
                "Stopped" => "Stopped · no Dynamic session",
                _ => $"Runtime {Display.Text(state)}"
            };
            return (text, Display.RuntimeStateTone(state));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Connection.Updated -= Refresh;
        Connection.PropertyChanged -= OnConnectionPropertyChanged;
        Performance.PropertyChanged -= OnChildPropertyChanged;
        Fans.PropertyChanged -= OnChildPropertyChanged;
        _shell.PropertyChanged -= OnShellPropertyChanged;
    }

    public void Refresh()
    {
        Raise(nameof(EmergencySubject));
        Raise(nameof(EmergencyAnnouncement));
        RaiseAll(
            nameof(ConnectionText), nameof(ConnectionTone),
            nameof(CpuTemperature), nameof(GpuTemperature),
            nameof(TelemetryCaption), nameof(TelemetryTone),
            nameof(IsBalancedSelected), nameof(IsSilentSelected), nameof(IsCustomSelected),
            nameof(ShowsLevels), nameof(LockedLevels), nameof(HasLockedLevels),
            nameof(BalancedMark), nameof(SilentMark), nameof(CustomMark),
            nameof(FirmwareMark), nameof(FixedMark), nameof(DynamicMark), nameof(ShowsStop),
            nameof(IsFirmwareSelected), nameof(FirmwareCurveLabel),
            nameof(IsFixedSelected), nameof(IsDynamicSelected),
            nameof(IsDynamicRunning), nameof(IsDynamicStopped),
            nameof(DynamicState), nameof(DynamicTarget),
            nameof(DynamicBlockedReason), nameof(HasDynamicBlockedReason),
            nameof(OperationMessage), nameof(OperationIsError), nameof(OperationTone),
            nameof(HasOperationMessage),
            nameof(FooterText), nameof(FooterTone),
            nameof(StartWithWindows),
            nameof(FanValue), nameof(FanCaption), nameof(FanHeading), nameof(FanTone),
            nameof(FanTarget),
            nameof(FirmwareDetail), nameof(HasFirmwareDetail),
            nameof(IsEmergencyHandoff));
        SelectBalancedCommand.RaiseCanExecuteChanged();
        SelectSilentCommand.RaiseCanExecuteChanged();
        SelectCustomCommand.RaiseCanExecuteChanged();
        SelectFirmwareCommand.RaiseCanExecuteChanged();
        SelectFixedCommand.RaiseCanExecuteChanged();
        SelectDynamicCommand.RaiseCanExecuteChanged();
    }

    private ChoiceMark MarkOf(string mode) =>
        Performance.Modes.Single(option => option.Value == mode).Mark;

    private void ApplyPerformance(string mode)
    {
        if (Performance.TrySelectMode(mode))
        {
            Performance.ApplyCommand.Execute(null);
        }
    }

    private void ApplyFirmwareAuto()
    {
        Fans.Mode = CoolingMode.FirmwareAuto;
        Fans.ApplyFirmwareAutoCommand.Execute(null);
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs args) => Refresh();

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ResultAnnouncement))
        {
            Raise(nameof(ResultAnnouncement));
        }
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs args) => Refresh();
}
