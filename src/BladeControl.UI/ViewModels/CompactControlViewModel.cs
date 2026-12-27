using System.ComponentModel;
using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>The part of the panel that is open. Its button is the one below everything.</summary>
public enum PanelPart
{
    None,
    Levels,
    Fixed,
    Dynamic
}

/// <summary>
/// The panel of both windows: every control for the fans, the modes and the levels. It owns no IPC
/// client, poll loop, hardware object or timer. Each window has a panel of its own over the same
/// <see cref="ShellViewModel"/>, so both show the same choices.
/// </summary>
public sealed class CompactControlViewModel : ObservableObject, IDisposable
{
    private readonly ShellViewModel _shell;

    /// <summary>One of the two sliders was moved to the speed of the other.</summary>
    private bool _keepsTwoFans;
    private (int Fan1, int Fan2)? _fixedInForce;
    private bool _disposed;

    /// <param name="shell">The session both windows share.</param>
    /// <param name="isInFullWindow">
    /// Adds what only the full window has: setting the two fans apart and reading the laptop again.
    /// </param>
    public CompactControlViewModel(ShellViewModel shell, bool isInFullWindow = false)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        IsInFullWindow = isInFullWindow;
        SelectBalancedCommand = new RelayCommand(
            () => ApplyPerformance("Balanced"),
            () => Connection.CanApplyPerformance);
        SelectSilentCommand = new RelayCommand(
            () => ApplyPerformance("Silent"),
            () => Connection.CanApplyPerformance);
        SelectCustomCommand = new RelayCommand(
            () =>
            {
                Ask(levels: true);
                Performance.TrySelectMode("Custom");
            },
            () => Connection.CanApplyPerformance);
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
            () => ChooseCooling(CoolingMode.Fixed),
            () => Connection.CanIssueCommand && Connection.CanChoose);
        SelectDynamicCommand = new RelayCommand(
            () => ChooseCooling(CoolingMode.DynamicCurve),
            () => Connection.CanIssueCommand && Connection.CanChoose);
        ApplyFixedCommand = Fans.ApplyFixedCommand;
        StartDynamicCommand = Fans.StartDynamicCommand;
        StopDynamicCommand = Fans.StopDynamicCommand;
        ShowLevelsCommand = new RelayCommand(() => Ask(levels: true));
        ShowCoolingCommand = new RelayCommand(() => Ask(levels: false));
        UndoCommand = new RelayCommand(
            Performance.Undo,
            () => Performance.HasPendingChanges &&
                Connection.CanIssueCommand &&
                Connection.CanChoose);

        Connection.Updated += Refresh;
        Connection.PropertyChanged += OnConnectionPropertyChanged;
        Performance.PropertyChanged += OnChildPropertyChanged;
        Fans.PropertyChanged += OnChildPropertyChanged;
        _shell.PropertyChanged += OnShellPropertyChanged;
        Refresh();
    }

    public bool IsInFullWindow { get; }

    /// <summary>The button that leads to the other window.</summary>
    public string OtherWindowText => IsInFullWindow ? "Small panel" : "Full window";

    public RuntimeConnection Connection => _shell.Connection;

    public FirstLineViewModel FirstLine => _shell.FirstLine;

    /// <summary>The stress test, or null in an app without one.</summary>
    public StressStripViewModel? StressStrip => _shell.StressStrip;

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

    public string CpuTemperature =>
        Display.Metric(Connection.Telemetry?.CpuPackageTemperatureCelsius, "0.0", "°C");

    public string GpuTemperature =>
        Display.Metric(Connection.Telemetry?.GpuTemperatureCelsius, "0.0", "°C");

    /// <summary>How much the chip draws and how busy it is, as far as either is known.</summary>
    /// <remarks>Without a temperature it says since when, because that is what counts.</remarks>
    public string CpuCaption => CaptionFor(
        Connection.Telemetry?.CpuPackageTemperatureCelsius,
        _shell.Monitoring.LastCpuTemperatureAt,
        Display.Metric(Connection.Telemetry?.CpuPackagePowerWatts, "0.0", "W"),
        Display.Metric(Connection.Telemetry?.CpuTotalLoadPercent, "0", "%"));

    /// <inheritdoc cref="CpuCaption"/>
    public string GpuCaption => CaptionFor(
        Connection.Telemetry?.GpuTemperatureCelsius,
        _shell.Monitoring.LastGpuTemperatureAt,
        Display.Metric(Connection.Telemetry?.GpuPowerWatts, "0.0", "W"),
        Display.Metric(Connection.Telemetry?.GpuUtilizationPercent, "0", "%"));

    // --- How old the readings are, and how close they are to a limit ---------------------

    /// <summary>
    /// The readings are the last ones there were, not what holds now. A service that no longer
    /// answers cannot vouch for them either.
    /// </summary>
    public bool HasOldReadings => Connection.Telemetry is not null &&
        (Connection.IsTelemetryStale || !Connection.ServiceAnswers);

    /// <summary>Stands in for power and load, and is null while the readings are of now.</summary>
    public string? ReadingsNote => Connection.Telemetry is not { } telemetry
        ? "No readings yet."
        : HasOldReadings ? $"Old readings, from {Clock(telemetry.Timestamp)}. Not live." : null;

    public bool HasReadingsNote => ReadingsNote is not null;

    /// <summary>Null without the service: then nothing is said about limits.</summary>
    public TakeoverLine? CpuLine => TakeoverLine.Cpu(Connection);

    /// <inheritdoc cref="CpuLine"/>
    public TakeoverLine? GpuLine => TakeoverLine.Gpu(Connection);

    public bool ShowsLimits => CpuLine is not null;

    /// <summary>The words of both lines in one, for when there is no room to draw them.</summary>
    public string LimitsText =>
        string.Join(" · ", new[] { CpuLine?.InOneRow, GpuLine?.InOneRow }.OfType<string>());

    /// <summary><see cref="LimitsText"/> for a screen reader.</summary>
    public string LimitsSpoken =>
        string.Join(" · ", new[] { CpuLine?.Spoken, GpuLine?.Spoken }.OfType<string>());

    /// <summary>What the white marks mean. Only after Dynamic does heat lock fan control.</summary>
    public string TakeoverSentence =>
        "If a chip stays at its white mark, the laptop takes over and " +
        $"{(Connection.RuntimeStateName is "Running" ? FixedMessage.Locks : "Fixed ends")}.";

    /// <summary>Only while Dynamic runs or Fixed is watched: nobody else follows that rule.</summary>
    public bool ShowsTakeoverSentence => Connection.ServiceAnswers &&
        Connection.IsDynamicOrWatchedFixed &&
        (CpuLine?.Mark is not null || GpuLine?.Mark is not null);

    /// <summary>The temperatures of the last two minutes.</summary>
    public ChartViewModel History => _shell.Monitoring.PanelTemperatures;

    /// <summary>
    /// Not without the service. It is also the first thing to go when the panel has no room for it,
    /// which the panel decides itself.
    /// </summary>
    /// <remarks>A message is no reason: a refusal stays until the next command.</remarks>
    public bool ShowsHistory => Connection.ServiceAnswers && History.HasAnyData;

    public string HistoryTitle => HasOldReadings && Connection.Telemetry is { } telemetry
        ? $"2 minutes up to {Clock(telemetry.Timestamp)}"
        : "Last 2 minutes";

    public string HistoryStart => HasOldReadings && Connection.Telemetry is { } telemetry
        ? Clock(telemetry.Timestamp - MonitoringViewModel.PanelWindow)
        : $"{MonitoringViewModel.PanelWindow.TotalSeconds:0} s ago";

    public string HistoryEnd => HasOldReadings && Connection.Telemetry is { } telemetry
        ? Clock(telemetry.Timestamp)
        : "now";

    // --- The FAN tile -------------------------------------------------------------------
    //
    // The compact window shows CPU, FAN and GPU side by side, and the fan figure is the one that has
    // to be handled carefully: two different numbers exist for it. How fast the fans really turn comes
    // from Razer 0x0D88 through the service. 0x0D81 is only what was asked for, echoed back.
    //
    // The large number is always the real speed and never the target. The target stands small under
    // it. The state decides the words and the colour, whether there is a number or not, so nothing
    // moves or changes its colour when a reading is missing.
    //
    // A service that does not read the real speed has the tile from before: its target, said plainly
    // to be asked for. Under firmware Auto there is none, and then the tile shows no number.

    private const string AskedFor = "RPM, asked for";
    private const string RaisedByHeat = "RPM, raised by heat";
    private const string NotConfirmed = "target · not confirmed";
    private const string NotKnown = "not known";
    private const string BeingRead = "reading";
    private const string NoFixedTarget = "fixed target unavailable";
    private const string NoDynamicTarget = "dynamic target unavailable";

    /// <summary>The large number is the real speed. It hangs on the service alone, not on a reading.</summary>
    public bool ShowsRealFans => Connection.SaysFanSpeed;

    public string FanTitle => ShowsRealFans ? "Fan speed, RPM" : "Fan target";

    /// <summary>
    /// How fast both fans really turn, or an em dash for what is not known. With an older service the
    /// number that was asked for, or an em dash when there is nothing truthful to show.
    /// </summary>
    public string FanValue => !ShowsRealFans ? FanPresentation.Value
        : Connection.RealFans is { } fans ? $"{Number(fans.Fan1Rpm)} / {Number(fans.Fan2Rpm)}"
        : Display.Unavailable;

    /// <summary>
    /// Two speeds of a Fixed stand there as the target. They need smaller letters. The real speeds are
    /// always two and have a size of their own.
    /// </summary>
    public bool HasTwoFanValues => !ShowsRealFans &&
        FanPresentation.Value != Display.Unavailable &&
        !IsRaisedByHeat &&
        InUse.IsFixedAtTwoSpeeds(Connection);

    /// <summary>One speed for both fans then, whatever was chosen for them.</summary>
    private bool IsRaisedByHeat =>
        Connection.FixedRaisedTo is not null && InUse.NamesFixed(Connection);

    /// <summary>
    /// Under the number: what was asked for or who decides. With an older service what the number is, in
    /// the user's words rather than the protocol's.
    /// </summary>
    public string FanCaption
    {
        get
        {
            (string value, string caption, _) = FanPresentation;
            return !ShowsRealFans ? caption : caption switch
            {
                AskedFor => $"target {TwoTargets ?? value}",
                RaisedByHeat => $"raised to {value}",
                NotConfirmed => Connection.FixedTargetsInForce is { } speeds && speeds.Fan1 == speeds.Fan2
                    ? $"{Number(speeds.Fan1)} not confirmed"
                    : "target not confirmed",
                NotKnown or NoFixedTarget or NoDynamicTarget => "target not known",

                // After a sleep nothing at all is known yet, not only the target.
                BeingRead when !Connection.IsAfterWaking => "reading the target",
                _ => caption
            };
        }
    }

    /// <summary>Both speeds of a Fixed that has two, unless heat holds the fans at one.</summary>
    private string? TwoTargets =>
        !IsRaisedByHeat &&
        InUse.IsFixedAtTwoSpeeds(Connection) &&
        Connection.FixedTargetsInForce is { } speeds
            ? $"{Number(speeds.Fan1)} / {Number(speeds.Fan2)}"
            : null;

    /// <summary>White where nothing is wrong, like the numbers of the CPU and the GPU beside it.</summary>
    public StatusTone FanTone
    {
        get
        {
            StatusTone tone = FanPresentation.Tone;
            return ShowsRealFans && tone == StatusTone.Neutral ? StatusTone.Good : tone;
        }
    }

    /// <summary>
    /// The real speeds for a screen reader, which reads them when it gets there. Nothing announces them.
    /// Null with an older service, where the number itself is read.
    /// </summary>
    public string? FanSpoken => !ShowsRealFans ? null
        : Connection.RealFans is { } fans
            ? $"Fan 1 {SpokenNumber(fans.Fan1Rpm)}, fan 2 {SpokenNumber(fans.Fan2Rpm)}"
            : "Fan speed not known";

    private static string Number(int? rpm) =>
        rpm?.ToString("N0", CultureInfo.CurrentCulture) ?? Display.Unavailable;

    private static string SpokenNumber(int? rpm) => rpm is null ? NotKnown : Display.Rpm(rpm);

    /// <summary>
    /// One speed for both fans; both zones still travel over IPC explicitly.
    /// </summary>
    /// <remarks>
    /// This machine has two fans and the protocol addresses them separately, which the runtime
    /// keeps doing. The panel offers one number and keeps the zones together, unless the full
    /// window or the command line gave them two speeds: see <see cref="ShowsTwoFans"/>.
    /// </remarks>
    public int FanTarget
    {
        get => Fans.Fan1Target;
        set
        {
            // A slider that is only shown can hand back what it was given.
            if (value == Fans.Fan1Target)
            {
                return;
            }

            Fans.LinkFans = true;
            Fans.Fan1Target = value;
        }
    }

    /// <summary>
    /// A slider for each fan, while they have different speeds. A slider that is moved to the speed
    /// of the other does not vanish under the hand. In the full window also while they are not linked.
    /// </summary>
    public bool ShowsTwoFans => _keepsTwoFans ||
        Fans.Fan1Target != Fans.Fan2Target ||
        (IsInFullWindow && !Fans.LinkFans);

    /// <summary>What Refresh does, or why it can't now.</summary>
    public string RefreshNote => Performance.RefreshBlockedReason ??
        "Reads the mode and the fans from the laptop again";

    /// <summary>Whether one speed goes to both fans. Only the full window can set them apart.</summary>
    public bool LinkFans
    {
        get => Fans.LinkFans;
        set => Fans.LinkFans = value;
    }

    public int Fan1Target
    {
        get => Fans.Fan1Target;
        set => MoveOneFan(() => Fans.Fan1Target = value, value != Fans.Fan1Target);
    }

    public int Fan2Target
    {
        get => Fans.Fan2Target;
        set => MoveOneFan(() => Fans.Fan2Target = value, value != Fans.Fan2Target);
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

    // The selected ones below open a part of the panel. They say nothing about what is in use.
    public bool IsFirmwareSelected => Fans.Mode == CoolingMode.FirmwareAuto;

    /// <summary>Which firmware curve is running, named rather than duplicated as a control.</summary>
    private string FirmwareCurveLabel =>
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

    public string DynamicState => !Connection.ServiceAnswers &&
        !string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? $"Last reported · {Display.ThermalSession(Connection.RuntimeStateName)}"
        : Display.ThermalSession(Connection.RuntimeStateName);

    public string? DynamicBlockedReason => Fans.StartBlockedReason;

    // --- One part open, and one place to apply it ---------------------------------------

    /// <summary>
    /// The levels, the Fixed speed or Dynamic: there is room for one. The one asked for last wins,
    /// and before anyone asked, a change of the levels that still waits.
    /// </summary>
    public PanelPart OpenPart =>
        CoolingPart == PanelPart.None ? ShowsLevels ? PanelPart.Levels : PanelPart.None
        : !ShowsLevels ? CoolingPart
        : _shell.AsksForLevels ?? Performance.HasPendingChanges ? PanelPart.Levels
        : CoolingPart;

    public bool IsLevelsOpen => OpenPart == PanelPart.Levels;

    public bool IsFixedOpen => OpenPart == PanelPart.Fixed;

    /// <summary>"Link fans" belongs to the speed, and only the full window has it.</summary>
    public bool ShowsLinkFans => IsInFullWindow && IsFixedOpen;

    public bool IsDynamicOpen => OpenPart == PanelPart.Dynamic;

    /// <summary>The levels are a line, because the cooling is open.</summary>
    public bool IsLevelsFolded => ShowsLevels && !IsLevelsOpen;

    /// <summary>The Fixed speed or Dynamic is a line, because the levels are open.</summary>
    public bool IsCoolingFolded => IsLevelsOpen && CoolingPart != PanelPart.None;

    public string LevelsLine =>
        $"CPU {Performance.SelectedCpuLevel} · GPU {Performance.SelectedGpuLevel}";

    /// <summary>The speed that an apply would send, or that Dynamic waits to be started.</summary>
    public string CoolingLine => CoolingPart == PanelPart.Dynamic ? $"Dynamic Cooling: {DynamicState}"
        : ShowsTwoFans ? $"Fan 1 {Fan1Target:N0} · Fan 2 {Fan2Target:N0} RPM"
        : $"Both fans {FanTarget:N0} RPM";

    public string ShowCoolingText =>
        CoolingPart == PanelPart.Dynamic ? "Show Dynamic" : "Show speed";

    public RelayCommand ShowLevelsCommand { get; }

    public RelayCommand ShowCoolingCommand { get; }

    /// <summary>Takes back a Custom, or levels, that were not applied.</summary>
    public RelayCommand UndoCommand { get; }

    public bool ShowsUndo => IsLevelsOpen && Performance.HasPendingChanges;

    /// <summary>
    /// What stands beside the button that applies something: why it is locked, or what it sends.
    /// </summary>
    /// <remarks>
    /// Without a button there, that the service would refuse a change stands under the modes, which
    /// are what it locks.
    /// </remarks>
    public string? ApplyNote =>
        IsFixedOpen ? Fans.ProfileBlockedReason ??
            (WhyNotFixed is null ? FanWords.NeedTime : null)
        : !IsDynamicOpen
            ? IsLevelsOpen || ModeLockedHelp is null ? Performance.ApplyBlockedReason : null
        : WhyNotDynamic is null ? DynamicBlockedReason : null;

    /// <summary>
    /// What Dynamic is missing and what to do. It stands above the button, over the whole width:
    /// beside it there is room for two short lines.
    /// </summary>
    public MissingForDynamic? WhyNotDynamic => IsDynamicOpen ? Connection.WhyNotDynamic : null;

    public bool HasWhyNotDynamic => WhyNotDynamic is not null;

    public bool HasWhatToDoForDynamic => WhyNotDynamic?.WhatToDo is not null;

    /// <summary>The same for Fixed. It always has both sentences.</summary>
    public MissingForDynamic? WhyNotFixed => IsFixedOpen ? Connection.WhyNotFixed : null;

    public bool HasWhyNotFixed => WhyNotFixed is not null;

    /// <summary>
    /// Fixed is open and Custom is in use, not only chosen. The place under the slider stays as long, so
    /// that nothing moves when <see cref="CustomNote"/> comes and goes with the slider.
    /// </summary>
    public bool HasPlaceForCustomNote => IsFixedOpen && IsCustomInUse;

    /// <summary>
    /// That the fans may stay faster than the slider says, and that Firmware can be quieter. With two
    /// speeds the lower one counts, and before "Apply Fixed" as well.
    /// </summary>
    public string? CustomNote =>
        HasPlaceForCustomNote && Math.Min(Fans.Fan1Target, Fans.Fan2Target) < FanWords.CustomFloorRpm
            ? FanWords.InCustom
            : null;

    public bool HasCustomNote => CustomNote is not null;

    /// <summary>
    /// Every change makes the app forget its last look. While the laptop is only being changed or read,
    /// that look still counts here, or the sentence would vanish and come back with each "Apply Fixed".
    /// </summary>
    private bool IsCustomInUse =>
        (InUse.Performance(Connection) ??
            (Connection.IsCommandInFlight || InUse.IsBeingRead(Connection, _shell.IsChanging)
                ? Connection.Performance
                : null))
        is { Mode: { Zone1PerformanceMode: "Custom", Zone2PerformanceMode: "Custom" } };

    public bool HasApplyRow =>
        OpenPart != PanelPart.None || (ApplyNote is not null && !IsApplyNoteSaidAbove);

    /// <summary>
    /// In a fault after Fixed the first line and both headings say all of <see cref="ApplyNote"/>. With
    /// a message as well, the small panel has no room to say it again. Nothing above says that the
    /// service does not answer, or that an emergency locks the choices.
    /// </summary>
    private bool IsApplyNoteSaidAbove =>
        Connection.IsLocked &&
        Connection.ServiceAnswers &&
        (Connection.MayFixedBeOn || (Connection.CanWatchFixed && Connection.StopEndsFixed)) &&
        string.IsNullOrWhiteSpace(Connection.Status?.EmergencyStatus) &&
        HasOperationMessage;

    /// <summary>Why no mode can be applied, where <see cref="ApplyNote"/> speaks of something else.</summary>
    public string? ModeBlockedReason =>
        Performance.ModeBlockedReason is { } reason && reason != ApplyNote ? reason : null;

    public bool HasModeBlockedReason => ModeBlockedReason is not null;

    /// <summary>
    /// The help text of the modes while the service would refuse a change of them, wherever the
    /// sentence stands. Nothing announces it: its numbers change twice a second.
    /// </summary>
    public string? ModeLockedHelp => Connection.PerformanceChangeBlockedReason;

    private PanelPart CoolingPart => Fans.Mode switch
    {
        CoolingMode.Fixed => PanelPart.Fixed,
        CoolingMode.DynamicCurve when !IsDynamicRunning => PanelPart.Dynamic,
        _ => PanelPart.None
    };

    /// <summary>The newest result in a few words. The full window has all of them.</summary>
    public string? OperationBrief => LatestPage.BriefStatusMessage;

    /// <summary>An error whose reason is longer than what the panel shows of it.</summary>
    public bool HasOperationReason => OperationIsError && OperationMessage != OperationBrief;

    /// <summary>The full window has the whole message itself, above its page.</summary>
    public bool ShowsWhy => HasOperationReason && !IsInFullWindow;

    /// <summary>The newest result says more than the few words in the panel.</summary>
    public bool HasWholeMessage => HasOperationMessage && OperationMessage != OperationBrief;

    public PageViewModel SettingsPage => _shell.Settings;

    public PageViewModel DiagnosticsPage => _shell.Diagnostics;

    public string? OperationMessage => OperationPresentation.Message;

    public bool OperationIsError => OperationPresentation.IsError;

    public StatusTone OperationTone => OperationIsError ? StatusTone.Danger
        : LatestPage.StatusIsNews ? StatusTone.Neutral
        : StatusTone.Good;

    public bool HasOperationMessage => OperationPresentation.Message is not null;

    public string FooterText => FooterPresentation.Text;

    public StatusTone FooterTone => FooterPresentation.Tone;

    private PageViewModel LatestPage =>
        Performance.StatusMessageRevision >= Fans.StatusMessageRevision ? Performance : Fans;

    private (string? Message, bool IsError) OperationPresentation
    {
        get
        {
            PageViewModel latest = LatestPage;
            return string.IsNullOrWhiteSpace(latest.StatusMessage)
                ? (null, false)
                : (latest.StatusMessage, latest.StatusIsError);
        }
    }

    /// <summary>
    /// The state of the fans, and the tile of a service that does not read the real speed, word for word.
    /// </summary>
    private (string Value, string Caption, StatusTone Tone) FanPresentation
    {
        get
        {
            if (Connection.IsStillConnecting)
            {
                return (Display.Unavailable, "runtime starting", StatusTone.Neutral);
            }

            if (!Connection.IsOnline)
            {
                return (Display.Unavailable, "runtime offline", StatusTone.Danger);
            }

            if (Connection.IsAfterWaking || Connection.IsGivingBack)
            {
                return Connection.IsGivingBack
                    ? (Display.Unavailable, NotKnown, StatusTone.Warning)
                    : (Display.Unavailable, BeingRead, StatusTone.Neutral);
            }

            if (IsSilent && Connection.RuntimeStateName is not "Stopped")
            {
                return (Display.Unavailable, NotKnown, StatusTone.Warning);
            }

            if (IsEmergencyHandoff)
            {
                return (Display.Unavailable, "firmware owns cooling", StatusTone.Warning);
            }

            bool authoritativeFixed = string.Equals(
                Connection.Status?.CurrentProfile,
                "Fan/Fixed",
                StringComparison.Ordinal);
            if (!authoritativeFixed &&
                Display.HasCurrentCoolingSnapshot(
                    Connection.IsOnline,
                    Connection.RuntimeStateName) &&
                Fans.FirmwareMark == ChoiceMark.InUse)
            {
                // Also while Fixed is only chosen: its speed is on the slider, not on the fans.
                return ("Auto", "the laptop decides", StatusTone.Neutral);
            }

            bool isRead = Connection.IsReadingFans ||
                InUse.IsSettling(Connection, _shell.IsChanging);
            if (!Display.HasCurrentFanTarget(
                    Connection.IsOnline,
                    Connection.RuntimeStateName,
                    Connection.Status?.CurrentProfile))
            {
                string caption = Connection.RuntimeStateName switch
                {
                    "Faulted" => "runtime fault",
                    "Starting" => "session starting",
                    "Stopping" => "session stopping",
                    "Stopped" => isRead ? BeingRead : NotKnown,
                    _ => "target unavailable"
                };
                return (Display.Unavailable, caption,
                    Connection.RuntimeStateName is "Stopped" && !isRead
                        ? StatusTone.Warning
                        : Display.RuntimeStateTone(Connection.RuntimeStateName));
            }

            if (authoritativeFixed)
            {
                if (IsRaisedByHeat && Connection.FixedRaisedTo is { } raisedTo)
                {
                    return (raisedTo.ToString("N0", CultureInfo.CurrentCulture),
                        FixedMessage.IsAlreadyThatFast(Connection) ? AskedFor : RaisedByHeat,
                        StatusTone.Warning);
                }

                bool doubtful = !InUse.NamesFixed(Connection);
                if (doubtful && isRead && Connection.FixedTargetsInForce is not null)
                {
                    return (Display.Unavailable, BeingRead, StatusTone.Neutral);
                }

                return Connection.Status?.CurrentEffectiveFanTargetRpm is { } target
                    ? (Connection.FixedTargetsInForce is { } speeds
                            ? Display.Speeds(speeds.Fan1, speeds.Fan2)
                            : target.ToString("N0", CultureInfo.CurrentCulture),
                        doubtful ? NotConfirmed : AskedFor,
                        doubtful ? StatusTone.Warning : StatusTone.Good)
                    : (Display.Unavailable, NoFixedTarget, StatusTone.Warning);
            }

            return Connection.Status?.CurrentEffectiveFanTargetRpm is { } dynamicTarget
                ? (dynamicTarget.ToString("N0", CultureInfo.CurrentCulture), AskedFor, StatusTone.Good)
                : (Display.Unavailable, NoDynamicTarget, StatusTone.Warning);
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
            if (Connection.IsStillConnecting)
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
            if (HeaderState.For(Connection, _shell.IsChanging) is { } header)
            {
                return (header.Text, header.Tone);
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
        if (Connection.FixedTargetsInForce is var inForce && inForce != _fixedInForce)
        {
            _fixedInForce = inForce;
            _keepsTwoFans = false;
        }

        Raise(nameof(EmergencySubject));
        Raise(nameof(EmergencyAnnouncement));
        RaiseAll(
            nameof(ConnectionText), nameof(ConnectionTone),
            nameof(CpuTemperature), nameof(GpuTemperature),
            nameof(HasOldReadings), nameof(ReadingsNote), nameof(HasReadingsNote),
            nameof(CpuLine), nameof(GpuLine), nameof(ShowsLimits), nameof(LimitsText),
            nameof(LimitsSpoken),
            nameof(TakeoverSentence), nameof(ShowsTakeoverSentence), nameof(ShowsHistory),
            nameof(HistoryTitle), nameof(HistoryStart), nameof(HistoryEnd),
            nameof(IsBalancedSelected), nameof(IsSilentSelected), nameof(IsCustomSelected),
            nameof(ShowsLevels), nameof(LockedLevels), nameof(HasLockedLevels),
            nameof(BalancedMark), nameof(SilentMark), nameof(CustomMark),
            nameof(FirmwareMark), nameof(FixedMark), nameof(DynamicMark),
            nameof(IsFirmwareSelected),
            nameof(IsFixedSelected), nameof(IsDynamicSelected),
            nameof(IsDynamicRunning),
            nameof(DynamicState),
            nameof(DynamicBlockedReason),
            nameof(OperationMessage), nameof(OperationIsError), nameof(OperationTone),
            nameof(HasOperationMessage),
            nameof(FooterText), nameof(FooterTone),
            nameof(ShowsRealFans), nameof(FanTitle), nameof(FanSpoken),
            nameof(FanValue), nameof(HasTwoFanValues), nameof(FanCaption), nameof(FanTone),
            nameof(FanTarget), nameof(ShowsTwoFans), nameof(Fan1Target), nameof(Fan2Target),
            nameof(CpuCaption), nameof(GpuCaption),
            nameof(OpenPart), nameof(IsLevelsOpen), nameof(IsFixedOpen), nameof(ShowsLinkFans), nameof(IsDynamicOpen),
            nameof(IsLevelsFolded), nameof(IsCoolingFolded), nameof(LevelsLine),
            nameof(CoolingLine), nameof(ShowCoolingText), nameof(ShowsUndo),
            nameof(ApplyNote), nameof(HasApplyRow),
            nameof(WhyNotDynamic), nameof(HasWhyNotDynamic), nameof(HasWhatToDoForDynamic),
            nameof(WhyNotFixed), nameof(HasWhyNotFixed),
            nameof(HasPlaceForCustomNote), nameof(CustomNote), nameof(HasCustomNote),
            nameof(ModeBlockedReason), nameof(HasModeBlockedReason), nameof(ModeLockedHelp),
            nameof(OperationBrief), nameof(HasOperationReason),
            nameof(ShowsWhy), nameof(HasWholeMessage), nameof(LinkFans), nameof(RefreshNote),
            nameof(FirmwareDetail), nameof(HasFirmwareDetail),
            nameof(IsEmergencyHandoff));
        SelectBalancedCommand.RaiseCanExecuteChanged();
        SelectSilentCommand.RaiseCanExecuteChanged();
        SelectCustomCommand.RaiseCanExecuteChanged();
        SelectFirmwareCommand.RaiseCanExecuteChanged();
        SelectFixedCommand.RaiseCanExecuteChanged();
        SelectDynamicCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
    }

    private ChoiceMark MarkOf(string mode) =>
        Performance.Modes.Single(option => option.Value == mode).Mark;

    private void Ask(bool levels)
    {
        _shell.AsksForLevels = levels;
        Refresh();
    }

    private void ChooseCooling(CoolingMode mode)
    {
        _keepsTwoFans = false;
        Ask(levels: false);
        Fans.Mode = mode;
    }

    private void MoveOneFan(Action move, bool isMoved)
    {
        if (isMoved)
        {
            _keepsTwoFans = true;
            Fans.LinkFans = false;
            move();
        }
    }

    private string CaptionFor(
        TelemetryMetricDto<double>? temperature,
        DateTimeOffset? last,
        string power,
        string load) =>
        HasReadingsNote ? string.Empty
        : TakeoverLine.ValueOf(temperature) is not null ? PowerAndLoad(power, load)
        : last is { } at ? $"none since {Clock(at)}"
        : "no reading yet";

    /// <summary>With the day when it was another one.</summary>
    private string Clock(DateTimeOffset moment)
    {
        DateTime then = moment.LocalDateTime;
        DateTime today = Connection.Telemetry is { } telemetry && Connection.TelemetryAge is { } age
            ? (telemetry.Timestamp + age).LocalDateTime
            : then;
        return then.ToString(
            then.Date == today.Date ? "HH:mm:ss" : "d MMM, HH:mm",
            CultureInfo.CurrentCulture);
    }

    private static string PowerAndLoad(string power, string load) => string.Join(", ", new[]
    {
        power,
        load == Display.Unavailable ? load : $"{load} busy"
    }.Where(text => text != Display.Unavailable));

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
        else if (args.PropertyName is nameof(ShellViewModel.AsksForLevels))
        {
            Refresh();
        }
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(FansThermalViewModel.LinkFans) && Fans.LinkFans)
        {
            // Linked again, in this window or in the other.
            _keepsTwoFans = false;
        }

        Refresh();
    }
}
