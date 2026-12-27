using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// One selectable policy value. Values that <see cref="PerformanceLevelPolicy"/> locks are
/// listed with <see cref="IsAvailable"/> false and can never become the selection — there is
/// deliberately no force/raw/unsafe path in this UI.
/// </summary>
public sealed class PolicyOptionViewModel : ObservableObject
{
    private bool _isSelected;
    private ChoiceMark _mark = ChoiceMark.NotInUse;

    public PolicyOptionViewModel(
        string value,
        string label,
        string description,
        bool isAvailable,
        string? blockedReason = null)
    {
        Value = value;
        Label = label;
        Description = description;
        IsAvailable = isAvailable;
        BlockedReason = blockedReason;
    }

    public string Value { get; }

    public string Label { get; }

    public string Description { get; }

    public bool IsAvailable { get; }

    public string? BlockedReason { get; }

    // Screen readers read a listed item by its text.
    public override string ToString() => Label;

    public string Tooltip => IsAvailable ? Description : BlockedReason ?? Description;

    /// <summary>What an apply would send. Says nothing about what is in use.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    public ChoiceMark Mark
    {
        get => _mark;
        internal set => Set(ref _mark, value);
    }
}

public sealed class PerformanceViewModel : PageViewModel
{
    private const string Locked = "Locked in this version. BladeControl does not set this level.";

    // Neither says that choosing helps: the service takes no change then
    // (RazerClient.ValidatePerformanceState).
    private const string TwoModes =
        "The laptop named two different modes. BladeControl cannot set one while that lasts.";

    private const string UnknownMode =
        "The laptop is in a mode that BladeControl does not know. BladeControl cannot change it.";

    private string _selectedMode = "Balanced";
    private PerformanceStateDto? _lastState;

    /// <summary>What was in use when that was last known. See <see cref="IsAlreadyOn"/>.</summary>
    private PerformanceStateDto? _lastInUse;

    /// <summary>The Custom applied last, until the laptop has been read again.</summary>
    private AppliedLevels? _justApplied;
    private string _selectedCpuLevel = "Medium";
    private string _selectedGpuLevel = "Low";
    private string _currentMode = Display.Unavailable;
    private string _currentZone2Mode = Display.Unavailable;
    private string _currentCpuLevel = Display.Unavailable;
    private string _currentGpuLevel = Display.Unavailable;
    private bool _hasCurrentState;
    private bool _pendingInitialized;
    private bool _modeSelectionConfirmed;

    /// <summary>The selection was made by a person, and not copied from the laptop.</summary>
    private bool _isChoice;
    private bool _wasEmergency;
    private readonly Func<bool> _isChanging;

    /// <param name="connection">What is known.</param>
    /// <param name="lifetime">Ends with the app.</param>
    /// <param name="allowsCpu">
    /// Which CPU levels can be chosen. <see cref="PerformanceLevelPolicy"/> unless a test locks
    /// one.
    /// </param>
    /// <param name="allowsGpu">The same for the GPU.</param>
    /// <param name="isChanging">
    /// Whether a change of the app is not over yet, reading the laptop included. Null for never.
    /// </param>
    public PerformanceViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        Func<RazerCpuPerformanceLevel, bool>? allowsCpu = null,
        Func<RazerGpuPerformanceLevel, bool>? allowsGpu = null,
        Func<bool>? isChanging = null)
        : base(
            connection,
            lifetime,
            "Performance",
            "Performance")
    {
        _isChanging = isChanging ?? (() => false);
        Modes =
        [
            new PolicyOptionViewModel(
                "Balanced",
                "Balanced",
                "Firmware balanced profile with automatic fan control.",
                true),
            new PolicyOptionViewModel(
                "Silent",
                "Silent",
                "Firmware silent profile; lowest acoustics.",
                true),
            new PolicyOptionViewModel(
                "Custom",
                "Custom",
                "Choose CPU and GPU performance levels explicitly.",
                true)
        ];
        Func<RazerCpuPerformanceLevel, bool> cpuAllowed = allowsCpu ?? PerformanceLevelPolicy.Allows;
        Func<RazerGpuPerformanceLevel, bool> gpuAllowed = allowsGpu ?? PerformanceLevelPolicy.Allows;
        CpuLevels =
        [
            Cpu(RazerCpuPerformanceLevel.Low, "Lowest CPU power ceiling."),
            Cpu(RazerCpuPerformanceLevel.Medium, "Balanced CPU power ceiling."),
            Cpu(RazerCpuPerformanceLevel.High, "Raised CPU power ceiling."),
            Cpu(RazerCpuPerformanceLevel.Boost, "Highest CPU power ceiling.")

            // Overclock is deliberately absent. It is excluded so BladeControl cannot interfere
            // with tuning done in XTU, and the runtime will not send it either. A machine
            // already sitting in Overclock is still read and reported accurately; it simply
            // cannot be selected here.
        ];
        GpuLevels =
        [
            Gpu(RazerGpuPerformanceLevel.Low, "Lowest GPU power ceiling."),
            Gpu(RazerGpuPerformanceLevel.Medium, "Raised GPU power ceiling."),
            Gpu(RazerGpuPerformanceLevel.High, "Highest GPU power ceiling.")
        ];

        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => CanApply);
        RefreshCommand = new AsyncRelayCommand(RefreshFromRuntimeAsync, () => Connection.CanRefreshProfiles);
        SyncSelectionFlags();

        PolicyOptionViewModel Cpu(RazerCpuPerformanceLevel level, string description) =>
            new(level.ToString(), level.ToString(), description, cpuAllowed(level), Locked);

        PolicyOptionViewModel Gpu(RazerGpuPerformanceLevel level, string description) =>
            new(level.ToString(), level.ToString(), description, gpuAllowed(level), Locked);
    }

    public IReadOnlyList<PolicyOptionViewModel> Modes { get; }

    public IReadOnlyList<PolicyOptionViewModel> CpuLevels { get; }

    public IReadOnlyList<PolicyOptionViewModel> GpuLevels { get; }

    public AsyncRelayCommand ApplyCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public string SelectedMode
    {
        get => _selectedMode;
        set => TrySelectMode(value);
    }

    public string SelectedCpuLevel
    {
        get => _selectedCpuLevel;
        set => TrySelectCpuLevel(value);
    }

    public string SelectedGpuLevel
    {
        get => _selectedGpuLevel;
        set => TrySelectGpuLevel(value);
    }

    public bool IsCustomSelected => string.Equals(_selectedMode, "Custom", StringComparison.Ordinal);

    public bool HasPendingChanges => _hasCurrentState &&
        (!string.Equals(_currentMode, _currentZone2Mode, StringComparison.Ordinal) ||
         !string.Equals(_selectedMode, _currentMode, StringComparison.Ordinal) ||
         string.Equals(_currentMode, "Custom", StringComparison.Ordinal) &&
         (!string.Equals(_selectedCpuLevel, _currentCpuLevel, StringComparison.Ordinal) ||
          !string.Equals(_selectedGpuLevel, _currentGpuLevel, StringComparison.Ordinal)));

    public bool CanApply =>
        Connection.CanApplyPerformance &&
        IsPendingSelectionValid &&
        !IsAlreadyOn &&
        LevelsBlockedReason is null;

    public string? ApplyBlockedReason => ModeBlockedReason ??
        (IsAlreadyOn ? "These levels are already on." : LevelsBlockedReason);

    /// <summary>Why the service would refuse just these levels. They can be chosen all the same.</summary>
    private string? LevelsBlockedReason => IsCustomSelected
        ? Connection.LevelsBlockedReason(_selectedCpuLevel, _selectedGpuLevel)
        : null;

    /// <summary>
    /// Custom with these levels is in use, so to apply it would change nothing. False while it is not
    /// known what is in use, but the last answer counts while the laptop is being read again. Right
    /// after a change that is the service's answer to it.
    /// </summary>
    private bool IsAlreadyOn => IsCustomSelected &&
        (_justApplied is { } applied
            ? applied.CpuLevel == _selectedCpuLevel && applied.GpuLevel == _selectedGpuLevel
            : _lastInUse is { Mode.Zone1PerformanceMode: "Custom" } inUse &&
                inUse.CpuLevel == _selectedCpuLevel &&
                inUse.GpuLevel == _selectedGpuLevel);

    /// <summary>Why nothing can be applied, whatever is chosen, or why this choice never can.</summary>
    public string? ModeBlockedReason => Connection.PerformanceBlockedReason ??
        (!_pendingInitialized
            ? "Waiting for Runtime Core to report the current performance policy."
            : !_modeSelectionConfirmed
                ? _currentMode != _currentZone2Mode ? TwoModes : UnknownMode
                : !HasAvailableMode(_selectedMode) ||
                  IsCustomSelected &&
                  (!HasAvailableCpuLevel(_selectedCpuLevel) ||
                   !HasAvailableGpuLevel(_selectedGpuLevel))
                    ? "BladeControl does not set the reported Custom levels. Choose CPU and " +
                        "GPU levels that are not locked before applying."
                    : null);

    /// <summary>The few words beside the modes.</summary>
    public string? Note => StateNote.For(
        Connection,
        IsModeKnown,
        Modes.Concat(CpuLevels).Concat(GpuLevels).Any(option => option.Mark == ChoiceMark.Chosen),
        _isChanging());

    /// <summary>For how long the mode stays unknown, after an emergency or a fault.</summary>
    public string? Unknown => StateNote.Unknown(Connection, IsModeKnown);

    public bool HasUnknown => Unknown is not null;

    /// <summary>Why the laptop cannot be read again. The service refuses it in these states.</summary>
    public string? RefreshBlockedReason =>
        !Connection.IsOnline || Connection.CanRefreshProfiles ? null
        : Connection.RuntimeStateName is not ("Faulted" or "EmergencyHandoff")
            ? Connection.StaticProfileBlockedReason
        : Unknown is { } unknown ? $"{Note}. {unknown}."
        : $"{Note?.TrimEnd('…')}.";

    private bool IsModeKnown => InUse.Performance(Connection) is not null;

    private bool CanApplyCustomSelection =>
        _pendingInitialized &&
        HasAvailableCpuLevel(_selectedCpuLevel) &&
        HasAvailableGpuLevel(_selectedGpuLevel);

    private bool IsPendingSelectionValid =>
        _pendingInitialized &&
        _modeSelectionConfirmed &&
        HasAvailableMode(_selectedMode) &&
        (!IsCustomSelected || CanApplyCustomSelection);

    public bool TrySelectMode(string value)
    {
        PolicyOptionViewModel? option = Modes.FirstOrDefault(item =>
            string.Equals(item.Value, value, StringComparison.Ordinal));
        if (option is null || !option.IsAvailable || Connection.IsLocked)
        {
            return false;
        }

        bool changed = Set(ref _selectedMode, value, nameof(SelectedMode));
        bool confirmed = !_modeSelectionConfirmed;
        _modeSelectionConfirmed = true;
        if (changed || confirmed)
        {
            _isChoice = true;
            SyncSelectionFlags();
            NotifyPendingSelectionChanged();
        }

        return true;
    }

    public bool TrySelectCpuLevel(string value)
    {
        PolicyOptionViewModel? option = CpuLevels.FirstOrDefault(item =>
            string.Equals(item.Value, value, StringComparison.Ordinal));
        if (option is null || !option.IsAvailable || Connection.IsLocked)
        {
            return false;
        }

        if (Set(ref _selectedCpuLevel, value, nameof(SelectedCpuLevel)))
        {
            _isChoice = true;
            SyncSelectionFlags();
            NotifyPendingSelectionChanged();
        }

        return true;
    }

    public bool TrySelectGpuLevel(string value)
    {
        PolicyOptionViewModel? option = GpuLevels.FirstOrDefault(item =>
            string.Equals(item.Value, value, StringComparison.Ordinal));
        if (option is null || !option.IsAvailable || Connection.IsLocked)
        {
            return false;
        }

        if (Set(ref _selectedGpuLevel, value, nameof(SelectedGpuLevel)))
        {
            _isChoice = true;
            SyncSelectionFlags();
            NotifyPendingSelectionChanged();
        }

        return true;
    }

    public override void Refresh()
    {
        if (!Connection.IsOnline)
        {
            ClearSelection();
        }

        PerformanceStateDto? state = Connection.Performance;
        if (state is not null)
        {
            // Something else changed the mode. The selection follows it, unless it is a choice
            // the person has made and not yet applied. The fans are read with it, regularly, and
            // are no reason to touch the selection.
            bool followsChange = _hasCurrentState &&
                !HasSameModeAndLevels(state, _lastState) &&
                (!HasPendingChanges || !_modeSelectionConfirmed);
            _lastState = state;
            _hasCurrentState = true;
            _currentMode = state.Mode.Zone1PerformanceMode;
            _currentZone2Mode = state.Mode.Zone2PerformanceMode;
            _currentCpuLevel = state.CpuLevel;
            _currentGpuLevel = state.GpuLevel;
            if (Connection.IsOnline && (!_pendingInitialized || followsChange))
            {
                SynchronizePendingFromCurrent(state);
            }
        }
        else
        {
            _hasCurrentState = false;
            if (Connection.IsOnline && Connection.RuntimeStateName is "Faulted")
            {
                ClearCurrent();
                ClearSelection();
            }
        }

        // Nothing can be applied after an emergency, so no choice waits for it.
        bool isEmergency = Connection.RuntimeStateName is "EmergencyHandoff";
        if (isEmergency && !_wasEmergency && Connection.IsOnline && state is not null)
        {
            SynchronizePendingFromCurrent(state);
        }

        _wasEmergency = isEmergency;
        if (IsModeKnown && !HasPendingChanges)
        {
            _isChoice = false;
        }

        PerformanceStateDto? inUse = InUse.Performance(Connection);
        if (inUse is not null || (Connection.CanApplyPerformance && !Connection.IsReadingFans))
        {
            _lastInUse = inUse;
        }

        if (inUse is not null || !StillHolds(_justApplied))
        {
            _justApplied = null;
        }

        SyncMarks();
        RaiseAll(
            nameof(HasPendingChanges),
            nameof(CanApply),
            nameof(ApplyBlockedReason),
            nameof(ModeBlockedReason));
        RaiseNotes();
        ApplyCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// What the service answered to a change holds no longer than a reading would, and not beyond a
    /// start or an end of Dynamic, which can change the levels too.
    /// </summary>
    private bool StillHolds(AppliedLevels? applied) =>
        applied is not null &&
        Connection.IsOnline &&
        Connection.RuntimeStateName == applied.RuntimeState &&
        RuntimeConnection.Elapsed(applied.At, Connection.Now) <= RuntimeConnection.OldestKnownAnswer;

    private sealed record AppliedLevels(
        string CpuLevel,
        string GpuLevel,
        string? RuntimeState,
        DateTimeOffset At);

    private static bool HasSameModeAndLevels(PerformanceStateDto state, PerformanceStateDto? other) =>
        other is not null &&
        state.Mode.Zone1PerformanceMode == other.Mode.Zone1PerformanceMode &&
        state.Mode.Zone2PerformanceMode == other.Mode.Zone2PerformanceMode &&
        state.CpuLevel == other.CpuLevel &&
        state.GpuLevel == other.GpuLevel;

    public override void Activate() => Refresh();

    /// <summary>
    /// Takes back a choice that was not applied. Every message stays where it is.
    /// </summary>
    public void Undo()
    {
        if (_hasCurrentState && Connection.Performance is { } state)
        {
            SynchronizePendingFromCurrent(state);
        }
    }

    private async Task ApplyAsync()
    {
        if (!CanApply)
        {
            return;
        }

        string mode = _selectedMode;
        string? cpu = IsCustomSelected ? _selectedCpuLevel : null;
        string? gpu = IsCustomSelected ? _selectedGpuLevel : null;
        string? runtimeState = Connection.RuntimeStateName;
        _justApplied = null;
        await RunPerformanceCommandAsync(mode, cpu, gpu, async (client, token) =>
        {
            RuntimeCommandResultDto result = await client.ApplyPerformanceProfileAsync(
                new ApplyPerformanceProfileRequest(mode, cpu, gpu),
                token).ConfigureAwait(false);
            if (result.Succeeded && cpu is not null && gpu is not null)
            {
                // Here, before anything on screen learns that the change is over.
                _justApplied = new AppliedLevels(cpu, gpu, runtimeState, Connection.Now);
            }

            return Describe(result, mode);
        }).ConfigureAwait(true);

        // A rejected apply must leave the panel showing what the firmware actually reports.
        // RunCommandAsync has already refreshed the authoritative profile state; mirror it
        // instead of retrying.
        if (StatusIsError && Connection.Performance is { } authoritative)
        {
            SynchronizePendingFromCurrent(authoritative);
        }
    }

    private async Task RefreshFromRuntimeAsync()
    {
        ClearStatus(keepsOrder: true);
        bool succeeded = await Connection.RefreshProfilesNowAsync(Lifetime).ConfigureAwait(true);
        if (succeeded && Connection.Performance is { } state)
        {
            SynchronizePendingFromCurrent(state);
        }

        Refresh();
        if (succeeded)
        {
            Announce(CurrentStateMessage.Performance(Connection) is { } now
                ? $"Refreshed. The laptop is on {now}."
                : "Refreshed.");
        }
        else if (Connection.IsOnline)
        {
            // Losing the service is announced on its own.
            Announce($"Could not refresh. {Connection.LastReadError}".TrimEnd());
        }
    }

    private void SynchronizePendingFromCurrent(PerformanceStateDto state)
    {
        bool zonesAgree = string.Equals(
            state.Mode.Zone1PerformanceMode,
            state.Mode.Zone2PerformanceMode,
            StringComparison.Ordinal);
        _selectedMode = zonesAgree
            ? state.Mode.Zone1PerformanceMode
            : $"{state.Mode.Zone1PerformanceMode} / {state.Mode.Zone2PerformanceMode}";
        _selectedCpuLevel = state.CpuLevel;
        _selectedGpuLevel = state.GpuLevel;
        _isChoice = false;
        _pendingInitialized = Connection.IsOnline;
        _modeSelectionConfirmed = zonesAgree && HasAvailableMode(_selectedMode);
        SyncSelectionFlags();
        RaiseAll(nameof(SelectedMode), nameof(SelectedCpuLevel), nameof(SelectedGpuLevel));
        NotifyPendingSelectionChanged();
    }

    private void ClearCurrent()
    {
        _currentMode = Display.Unavailable;
        _currentZone2Mode = Display.Unavailable;
        _currentCpuLevel = Display.Unavailable;
        _currentGpuLevel = Display.Unavailable;
    }

    /// <summary>
    /// Selects nothing after a fault or without the service: the mode is unknown and none can be
    /// applied. The next state that is read fills the selection again.
    /// </summary>
    private void ClearSelection()
    {
        _isChoice = false;
        _selectedMode = string.Empty;
        _selectedCpuLevel = string.Empty;
        _selectedGpuLevel = string.Empty;
        _pendingInitialized = false;
        _modeSelectionConfirmed = false;
        SyncSelectionFlags();
        RaiseAll(nameof(SelectedMode), nameof(SelectedCpuLevel), nameof(SelectedGpuLevel));
        NotifyPendingSelectionChanged();
    }

    private bool HasAvailableMode(string value) => Modes.Any(item =>
        item.IsAvailable && string.Equals(item.Value, value, StringComparison.Ordinal));

    private bool HasAvailableCpuLevel(string value) => CpuLevels.Any(item =>
        item.IsAvailable && string.Equals(item.Value, value, StringComparison.Ordinal));

    private bool HasAvailableGpuLevel(string value) => GpuLevels.Any(item =>
        item.IsAvailable && string.Equals(item.Value, value, StringComparison.Ordinal));

    private void NotifyPendingSelectionChanged()
    {
        RaiseAll(
            nameof(IsCustomSelected),
            nameof(HasPendingChanges),
            nameof(CanApply),
            nameof(ApplyBlockedReason),
            nameof(ModeBlockedReason));
        RaiseNotes();
        ApplyCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Also once a change is over, which the words beside the choices wait for.
    /// </summary>
    internal void RaiseNotes() => RaiseAll(
        nameof(Note),
        nameof(Unknown),
        nameof(HasUnknown),
        nameof(RefreshBlockedReason));

    /// <summary>
    /// The tick goes to what is in use, the dashed edge to a choice that is not. The levels apply
    /// only in Custom.
    /// </summary>
    private void SyncMarks()
    {
        PerformanceStateDto? inUse = InUse.Performance(Connection);
        string? mode = inUse?.Mode.Zone1PerformanceMode;
        bool isCustom = mode is "Custom";
        bool isChoice = _isChoice && Connection.CanChoose;
        Mark(Modes, mode, isChoice ? _selectedMode : null);
        bool choosesLevels = isChoice && IsCustomSelected;
        Mark(CpuLevels, isCustom ? inUse!.CpuLevel : null, choosesLevels ? _selectedCpuLevel : null);
        Mark(GpuLevels, isCustom ? inUse!.GpuLevel : null, choosesLevels ? _selectedGpuLevel : null);

        static void Mark(IReadOnlyList<PolicyOptionViewModel> options, string? used, string? chosen)
        {
            foreach (PolicyOptionViewModel option in options)
            {
                option.Mark = option.Value == used ? ChoiceMark.InUse
                    : option.Value == chosen ? ChoiceMark.Chosen
                    : ChoiceMark.NotInUse;
            }
        }
    }

    private void SyncSelectionFlags()
    {
        foreach (PolicyOptionViewModel option in Modes)
        {
            option.IsSelected = string.Equals(option.Value, _selectedMode, StringComparison.Ordinal);
        }

        foreach (PolicyOptionViewModel option in CpuLevels)
        {
            option.IsSelected =
                string.Equals(option.Value, _selectedCpuLevel, StringComparison.Ordinal);
        }

        foreach (PolicyOptionViewModel option in GpuLevels)
        {
            option.IsSelected =
                string.Equals(option.Value, _selectedGpuLevel, StringComparison.Ordinal);
        }

        SyncMarks();
    }
}
