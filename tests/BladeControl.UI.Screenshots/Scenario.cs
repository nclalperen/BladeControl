using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>One state of the laptop, and the Full App pages worth seeing in it.</summary>
/// <param name="Name">Names the picture files, so keep it stable.</param>
/// <param name="Arrange">Sets up the sample runtime before the app first asks it anything.</param>
/// <param name="Change">What happens once the app is connected and showing readings.</param>
/// <param name="Pages">
/// Page keys. Without any, only the first place on the sheet is pictured. The small panel is always
/// captured.
/// </param>
internal sealed partial record Scenario(
    string Name,
    Action<FakeRuntimeUiClient>? Arrange,
    Action<FakeRuntimeUiClient, ShellViewModel>? Change,
    IReadOnlyList<string> Pages)
{
    /// <summary>
    /// Controls to picture with the keyboard focus on them: the page, or "Compact" for the small
    /// panel, and the control's name for screen readers.
    /// </summary>
    public IReadOnlyList<(string Page, string Control)> Focused { get; init; } = [];

    /// <summary>How much time passes, by the app's clock, after <see cref="Change"/>.</summary>
    public TimeSpan Later { get; init; }

    /// <summary>The service still answers, but its temperatures are from ten seconds ago.</summary>
    public bool HasOldReadings { get; init; }

    /// <summary>
    /// The service stops answering after <see cref="Change"/>, for longer than its last word counts.
    /// </summary>
    public bool FallsSilent { get; init; }

    /// <summary>
    /// After <see cref="Change"/> nothing runs for a night, and the app's first question fails. It is
    /// the moment right after, for every picture.
    /// </summary>
    public bool Sleeps { get; init; }

    /// <summary>
    /// The service has just ended something, and still gives the fans back by itself. It is that
    /// moment for every picture.
    /// </summary>
    public bool KeepsGivingBack { get; init; }

    /// <summary>The app was started a moment ago, as at sign-in.</summary>
    public bool JustStarted { get; init; }

    /// <summary>Pictures every page in the smallest window, not only the first.</summary>
    public bool AlsoSmallest { get; init; }

    /// <summary>
    /// Pictures every page in a window between the smallest and the first size too, and looks for
    /// words cut off around the width at which the columns change.
    /// </summary>
    public bool AlsoBetween { get; init; }

    /// <summary>Pictures both windows as Windows shows them at 150 and at 200 % too.</summary>
    public bool AlsoScaled { get; init; }

    /// <summary>
    /// Pictures Settings in the smallest window, at 150 and at 200 %, and after a copy as well.
    /// </summary>
    public bool ShowsAbout { get; init; }

    /// <summary>Goes through both windows with the Tab and arrow keys alone.</summary>
    public bool AlsoKeyboard { get; init; }

    /// <summary>What is then pressed in the small panel, one after the other.</summary>
    public Action<FakeRuntimeUiClient, CompactControlViewModel>? Panel { get; init; }

    /// <summary>How much time passes, by the app's clock, after <see cref="Panel"/>.</summary>
    public TimeSpan PanelLater { get; init; }

    /// <summary>Whether the small panel must show a message, or must not. Null for either.</summary>
    public bool? HasMessage { get; init; }

    /// <summary>The button that must be there to apply what is open in the small panel.</summary>
    public string? Applies { get; init; }

    /// <summary>What keeps Dynamic or Fixed from starting and what to do, below each other in both windows.</summary>
    public (string Missing, string ToDo)? SaysWhyNot { get; init; }

    /// <summary>The height of the small panel on a screen that has no room for all of it.</summary>
    public double? PanelHeight { get; init; }

    /// <summary>How far such a panel may scroll at most: as far as it did without the limits.</summary>
    public double MostScroll { get; init; }

    /// <summary>
    /// The app was opened a moment ago, and the limits of the GPU are still being read in every picture.
    /// </summary>
    public bool IsInFirstSeconds { get; init; }

    /// <summary>The temperatures the service reads. Null for one it cannot read.</summary>
    public (double? Cpu, double? Gpu) Temperatures { get; init; } = (61.5, 52.0);

    /// <summary>What it reads after <see cref="Panel"/>. Null for the same as before.</summary>
    public (double? Cpu, double? Gpu)? HeatsUpTo { get; init; }

    /// <summary>The CPU temperature that the small panel must show, or null for any.</summary>
    public double? ShowsCpu { get; init; }

    /// <summary>
    /// What the service says of a change of the mode, or null for what follows from the temperatures.
    /// </summary>
    public PerformanceChangeVerdict? Verdict { get; init; }

    /// <summary>
    /// Pictures one opened row of the event list, and Diagnostics at 150 and at 200 % as well.
    /// </summary>
    public bool OpensAnEvent { get; init; }

    /// <summary>A service from before it said whether it would take a change of the mode.</summary>
    public bool IsOldService { get; init; }

    /// <summary>
    /// What the app finds in the folder of the record. Never a real one, and never a real path.
    /// </summary>
    public IRecordFolder Folder { get; init; } = new SampleRecordFolder();

    /// <summary>Whether the last two minutes must be in the small panel, or must not. Null for either.</summary>
    public bool? HasGraph { get; init; }

    /// <summary>
    /// What the service decides with every reading while Dynamic runs. It is as old as the reading:
    /// on one that is too old the service decides nothing but to hand over.
    /// </summary>
    public ThermalDecisionDto Decision { get; init; } = RuntimeUiSampleData.Decision();

    /// <summary>The table with the points of the curve is open.</summary>
    public bool ShowsPoints { get; init; }

    private static readonly string[] AllPages =
        ["Fans", "Monitoring", "Diagnostics", "Settings"];

    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("firmware", null, null, AllPages)
        {
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoKeyboard = true,
            HasGraph = true,
            Focused =
            [
                ("Compact", "Silent"),
                ("Compact", "Full window"),
                ("Fans", "Curve"),
                ("Fans", "Curve points"),
                ("Fans", "Silent"),
                ("Fans", "Refresh"),
                ("Fans", "Small panel"),
                ("Settings", "Launch mode"),
                ("Settings", "Close to notification area"),
                ("Monitoring", "60 s"),
                ("Diagnostics", "Show events of kind")
            ]
        },
        new("version-same", null, null, ["Settings"]) { AlsoScaled = true, ShowsAbout = true },
        new("version-other", fake => SetBuild(fake, "0.0.9+another"), null, ["Diagnostics", "Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true
        },
        new("version-other-commit", fake => SetBuild(fake, "0.1.0+another"), null, ["Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true
        },
        new("version-none", fake => SetBuild(fake, null), null, ["Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true
        },
        new("version-offline", fake => fake.IsOnline = false, null, ["Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true
        },
        new(
            "record-on",
            fake => SetRecord(fake, new RecordStatus(true, true, fake.Now.AddMinutes(-4), fake.Now)),
            null,
            ["Diagnostics", "Settings"])
        {
            AlsoKeyboard = true,
            Focused = [("Settings", "Write a record to disk"), ("Settings", "Save the record")],
            Folder = Recorded("emergency", minutesAgo: 252)
        },
        new(
            "record-turning-on",
            fake => fake.RecordWhenOn = new RecordStatus(true, false),
            (_, shell) => shell.Settings.Record.Box = true,
            ["Settings"])
        {
            Folder = new SampleRecordFolder { Look = new RecordLook(true, null, null, null) }
        },

        // The longest of its reasons.
        new(
            "record-not-recording",
            fake => SetRecord(fake, new RecordStatus(
                true,
                false,
                WhyNot: RecordStatus.ForeignFolder,
                WhyNotDetail: "UnauthorizedAccessException")),
            null,
            ["Diagnostics", "Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true
        },
        new(
            "record-refused",
            fake => fake.RefusesRecordWith = "This service does not write a record.",
            (_, shell) => shell.Settings.Record.Box = true,
            ["Settings"]),

        // What is in the folder can be saved all the same.
        new("record-old-service", fake => SetBuild(fake, "0.0.9+another"), null, ["Settings"])
        {
            IsOldService = true,
            Folder = Recorded("fault", minutesAgo: 252)
        },

        // The longest words of both.
        new("record-saved", null, (_, shell) => SaveTheRecord(shell), ["Settings"])
        {
            AlsoScaled = true,
            ShowsAbout = true,
            Folder = Recorded("ended", minutesAgo: 2, new SavedRecord(
                @"C:\Users\Somebody\AppData\Local\BladeControl\records\BladeControl record 2026-03-02 143000.txt",
                LocalStart.AddMinutes(3),
                null))
        },
        new("record-not-saved", null, (_, shell) => SaveTheRecord(shell), ["Settings"])
        {
            Folder = Recorded(
                "emergency",
                minutesAgo: 252,
                new SavedRecord(null, null, "there is no room on the disk"))
        },
        new("record-not-readable", null, null, ["Settings"])
        {
            Folder = new SampleRecordFolder
            {
                Look = new RecordLook(
                    false,
                    null,
                    null,
                    @"the folder C:\ProgramData\BladeControl does not belong to the service")
            }
        },
        new("custom", fake => SetPerformance(fake, "Custom"), null, ["Diagnostics"])
        {
            AlsoKeyboard = true
        },
        new("fixed-chosen", null, (_, shell) => shell.FansThermal.Mode = CoolingMode.Fixed, ["Fans"])
        {
            AlsoKeyboard = true,
            Focused = [("Fans", "Fixed"), ("Fans", "Fan target in RPM"), ("Fans", "Link fans")]
        },

        // The longest words of the box: at the highest speed heat has nothing to speed up.
        new(
            "fixed-chosen-5000",
            null,
            (_, shell) =>
            {
                shell.FansThermal.Mode = CoolingMode.Fixed;
                shell.FansThermal.Fan1Target = 5000;
            },
            ["Fans"])
        {
            Applies = "Apply Fixed",
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("fixed", SetFixed, null, AllPages) { AlsoSmallest = true, HasGraph = true },
        new("fixed-two-speeds", SetTwoSpeeds, null, ["Fans"]) { AlsoScaled = true },
        new("fixed-5000", SetFixedAtMost, null, ["Fans"]),

        // Heat speeds both fans up, and can end Fixed. The longest of these lines at every size.
        new("fixed-raised", SetFixed, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            // As it cools down again. From 90 °C on the sentence about the mode takes the graph's place.
            Temperatures = (88.0, 71.0),
            AlsoScaled = true,
            HasGraph = true
        },
        new("fixed-raised-two-speeds", SetTwoSpeeds, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            Temperatures = (88.0, 71.0),
            AlsoScaled = true
        },
        new("fixed-raised-5000", SetFixedAtMost, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            Temperatures = (88.0, 71.0),
            AlsoScaled = true
        },
        new("fixed-raised-new-speed", SetFixed, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            Panel = (_, panel) =>
            {
                panel.Fans.Fan1Target = 4200;
                Press(panel.ApplyFixedCommand);
            },
            HasMessage = true
        },
        new("fixed-ended-heat", SetFixed, EndFixed(FixedProtection.Heat), ["Fans"]) { AlsoScaled = true },
        new("fixed-ended-emergency", SetFixed, EndFixed(FixedProtection.Emergency), ["Fans", "Diagnostics"])
        {
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // The same heat, but the laptop has not confirmed that it has the fans: a fault that Stop can end.
        new(
            "fixed-ended-emergency-unconfirmed",
            SetFixed,
            (fake, _) => fake.EndFixedBecause(FixedProtection.Emergency, laptopHasTheFans: false),
            ["Fans", "Diagnostics"]),
        new("fixed-ended-pause", SetFixed, EndFixed(FixedProtection.Pause), ["Fans"]),
        new("fixed-ended-outside", SetFixed, EndFixed("OutsideChange"), ["Fans"]) { AlsoScaled = true },
        new("fixed-ended-unknown", SetFixed, EndFixed("SomethingNew"), ["Fans"]),
        new("fixed-too-warm", null, null, ["Fans"])
        {
            Temperatures = (96, 71),
            Panel = (fake, panel) =>
            {
                fake.RefusesFixedWith = "Too warm to start Fixed now: CPU 96 °C, works below 95 °C.";
                panel.SelectFixedCommand.Execute(null);
                Press(panel.ApplyFixedCommand);
            },
            HasMessage = true
        },
        new(
            "fixed-fan-in-auto",
            SetFixed,
            (fake, _) => SetFans(fake, "Manual", "Auto", 3500),
            ["Fans"])
        {
            Later = TimeSpan.FromSeconds(11)
        },
        new("fixed-old-service", SetFixed, null, ["Fans"]) { IsOldService = true },

        // How fast the fans really turn: on their way, not read yet, too old, and with a service that
        // watches a Fixed but does not read it.
        new(
            "fixed-speeding-up",
            fake =>
            {
                SetFixedAtMost(fake);
                fake.RealFans = new FanSpeed(3100, 3200, 2);
            },
            null,
            ["Fans", "Diagnostics"])
        {
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "fan-speed-not-read",
            fake => fake.RealFans = new FanSpeed(WhyNot: FanSpeed.NotReadYet),
            null,
            ["Fans"]),
        new(
            "fan-speed-old",
            fake =>
            {
                SetFixed(fake);
                fake.RealFans = new FanSpeed(3400, 3400, 16);
            },
            null,
            ["Fans"]),
        new(
            "fixed-service-without-speed",
            fake =>
            {
                SetFixed(fake);
                fake.SaysFanSpeed = false;
            },
            null,
            ["Fans"]),

        // In Custom a low Fixed may stay faster than it was set.
        new(
            "fixed-low-in-custom",
            fake =>
            {
                SetPerformance(fake, "Custom");
                SetFixedAt(fake, 2000);
            },
            null,
            ["Fans"])
        {
            Applies = "Apply Fixed",
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("fixed-low-chosen-in-custom", fake => SetPerformance(fake, "Custom"), null, ["Fans"])
        {
            Panel = (_, panel) =>
            {
                panel.SelectFixedCommand.Execute(null);
                panel.FanTarget = 2000;
            },
            Applies = "Apply Fixed",
            AlsoScaled = true
        },

        // The least room: a refusal, the box about heat and two sliders.
        new("fixed-low-refused-in-custom", fake => SetPerformance(fake, "Custom"), null, ["Fans"])
        {
            Panel = (fake, panel) =>
            {
                RefuseFixed(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                panel.LinkFans = false;
                panel.Fan1Target = 2000;
                panel.Fan2Target = 4200;
            },
            HasMessage = true,
            Applies = "Apply Fixed",
            AlsoScaled = true
        },

        // Heat has held the fans up for a while: Diagnostics and the chart.
        new(
            "fixed-raised-a-while",
            SetFixed,
            (fake, _) => fake.RaiseFixed(),
            ["Monitoring", "Diagnostics"])
        {
            Temperatures = (91.4, 71.0),
            PanelLater = TimeSpan.FromSeconds(20)
        },

        // Fixed was chosen, but something is missing.
        new("fixed-no-pawnio", fake => fake.Doctor = RuntimeUiSampleData.DoctorWithoutPawnIo, null, ["Fans"])
        {
            Temperatures = (null, 52.0),
            Panel = ChooseFixed,
            Applies = "Apply Fixed",
            SaysWhyNot = (
                "Fixed needs the driver PawnIO to read the processor's temperature. It is not installed.",
                "Install PawnIO from its maker, then restart Windows."),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "fixed-pawnio-not-trusted",
            fake => fake.Doctor = RuntimeUiSampleData.DoctorWithUntrustedPawnIo,
            null,
            ["Fans"])
        {
            Temperatures = (null, 52.0),
            Panel = ChooseFixed,
            Applies = "Apply Fixed",
            SaysWhyNot = (
                "Windows does not confirm that the installed PawnIO driver is genuine.",
                "Install PawnIO again from its maker. Diagnostics has the details."),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "fixed-limits-not-known",
            fake => fake.Doctor = RuntimeUiSampleData.DoctorWithoutLimits,
            null,
            ["Fans"])
        {
            Panel = ChooseFixed,
            Applies = "Apply Fixed",
            SaysWhyNot = (
                "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
                "Firmware is on. It works without them."),
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // A chip that is only warm locks nothing.
        new(
            "fixed-chosen-just-warm",
            fake => fake.Doctor = RuntimeUiSampleData.DoctorJustWarm,
            null,
            ["Fans", "Diagnostics"])
        {
            Temperatures = (90.4, 71.0),
            Panel = ChooseFixed,
            Applies = "Apply Fixed"
        },

        // The service would not take a change of the mode now, and Fixed is on. Only the graphics card
        // is too warm: a processor as warm as that would have raised the fans.
        new("fixed-change-too-warm", SetFixed, null, ["Fans"])
        {
            Temperatures = (84.0, 78.0),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("fixed-change-cannot-tell", SetFixed, null, ["Fans"])
        {
            Temperatures = (null, 52.0),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("fixed-levels-not-measured", SetFixed, null, ["Fans"])
        {
            Verdict = RuntimeUiSampleData.ChangeAllowed with
            {
                CustomLevelsAllowed =
                [
                    .. RuntimeUiSampleData.ChangeAllowed.CustomLevelsAllowed
                        .Where(pair => pair != new CustomLevels("Boost", "High"))
                ],
                CustomLevelsReason = "NotMeasured"
            },
            Panel = (_, panel) =>
            {
                panel.SelectCustomCommand.Execute(null);
                panel.Performance.SelectedCpuLevel = "Boost";
                panel.Performance.SelectedGpuLevel = "High";
            },
            Applies = "Apply",
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // An emergency in Fixed that the app saw begin, and one that was there before the app.
        new(
            "emergency-in-fixed",
            SetFixed,
            (fake, _) => SetEmergency(fake, "EmergencyHandoff", WatchdogFailed),
            ["Fans", "Diagnostics"])
        {
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "emergency-before-the-app",
            fake => SetEmergency(fake, "EmergencyHandoff", WatchdogFailed),
            null,
            ["Fans", "Diagnostics"])
        {
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "fixed-dynamic-chosen",
            SetFixed,
            (_, shell) => shell.FansThermal.Mode = CoolingMode.DynamicCurve,
            ["Fans"])
        {
            ShowsPoints = true,
            AlsoKeyboard = true,
            Focused = [("Fans", "Temperature, 60 °C")]
        },
        new("dynamic", SetDynamic, null, AllPages)
        {
            HasGraph = true,
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoScaled = true,
            AlsoKeyboard = true,
            OpensAnEvent = true
        },
        new(
            "dynamic-silent",
            fake =>
            {
                SetPerformance(fake, "Silent");
                SetDynamic(fake);
                fake.Status = fake.Status with { GpuLimits = LowGpuLimits };
            },
            null,
            ["Fans"])
        {
            HasGraph = true
        },
        new("dynamic-close", fake => SetDynamic(fake, 5000), null, ["Fans"])
        {
            Temperatures = (94.2, 87.6),
            Decision = RuntimeUiSampleData.Decision(
                5000,
                5000,
                5000,
                5000,
                "Equal",
                "Critical cooling override: CPU Package 94.2 C and GPU core 87.6 C at or above the " +
                    "critical threshold; holding 5000 RPM until every critical sensor recovers."),
            HasGraph = true
        },
        new("dynamic-gpu-asks-more", fake => SetDynamic(fake, 4000), null, ["Fans"])
        {
            Temperatures = (58, 67.2),
            Decision = RuntimeUiSampleData.Decision(3300, 4000, 4000, 4000, "Gpu"),
            HasGraph = true
        },
        new("dynamic-same", fake => SetDynamic(fake, 3300), null, ["Fans"])
        {
            Temperatures = (60, 55),
            Decision = RuntimeUiSampleData.Decision(3300, 3300, 3300, 3300, "Equal"),
            HasGraph = true
        },
        new("dynamic-waits", fake => SetDynamic(fake, 4100), null, ["Fans"])
        {
            Decision = RuntimeUiSampleData.Decision(
                effective: 4100,
                reason: "Lower request qualification sample 1/3."),
            ShowsPoints = true,
            HasGraph = true
        },
        new(
            "gpu-limits-not-known",
            fake => fake.Doctor = RuntimeUiSampleData.Doctor(gpuThermalLimitsKnown: false),
            null,
            [])
        {
            HasGraph = true
        },
        new("gpu-limits-being-read", null, null, [])
        {
            IsInFirstSeconds = true,
            HasGraph = true
        },
        new("gpu-reading-missing", SetDynamic, null, [])
        {
            Temperatures = (61.5, null),
            Decision = NoDemand,
            HasGraph = true
        },
        new(
            "old-service",
            fake =>
            {
                SetDynamic(fake);
                fake.Status = fake.Status with { CpuLimits = null, GpuLimits = null };
            },
            null,
            [])
        {
            IsOldService = true,
            HasGraph = true
        },
        new(
            "emergency-heat",
            SetDynamic,
            (fake, _) =>
            {
                SetEmergency(fake, "EmergencyHandoff", Heat);
                fake.Status = fake.Status with { PerformanceAfterEmergency = fake.PerformanceState };
            },
            AllPages)
        {
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoScaled = true,
            AlsoKeyboard = true
        },
        new(
            "emergency-custom",
            SetDynamicInCustom,
            (fake, _) => SetEmergencyInCustom(fake, Heat),
            ["Fans", "Diagnostics"]),

        // The longest message with the most below it.
        new(
            "emergency-custom-no-readings",
            SetDynamicInCustom,
            (fake, _) => SetEmergencyInCustom(fake, NoReadings),
            []),
        new(
            "emergency-custom-clicked",
            SetDynamic,
            (fake, shell) =>
            {
                SetEmergency(fake, "EmergencyHandoff", NoReadings);
                Pump.Wait(shell.Connection.PollOnceAsync(CancellationToken.None));
                shell.Performance.TrySelectMode("Custom");
            },
            []),
        new("dynamic-custom", SetDynamicInCustom, null, []),

        // The mode changed while Dynamic runs: taken, still to be applied, refused, and taken but
        // on a laptop too warm to go on.
        new("dynamic-changed-to-silent", SetDynamic, null, ["Fans"])
        {
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.Status = fake.Status with { GpuLimits = LowGpuLimits }),
            HasMessage = true
        },
        new("dynamic-custom-chosen", SetDynamic, null, ["Fans"])
        {
            Panel = (_, panel) => panel.SelectCustomCommand.Execute(null),
            Applies = "Apply"
        },
        new("dynamic-change-refused", SetDynamic, null, ["Fans"])
        {
            Panel = (fake, panel) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                ChangeToSilent(fake, panel, () => { });
                fake.RejectCommandsWith = null;
            },
            HasMessage = true
        },
        new("dynamic-ended-by-change", SetDynamic, null, ["Fans"])
        {
            Temperatures = (84.0, 74.0),
            HeatsUpTo = (91.0, 74.0),
            ShowsCpu = 91.0,
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
            {
                // The app sees the reading that ends Dynamic before it hears of the end.
                ToolClock.Advance(TimeSpan.FromSeconds(0.5));
                fake.TelemetrySample = RuntimeUiSampleData.Telemetry(91.0, 74.0, timestamp: fake.Now);
                fake.Status = fake.Status with { LatestAuthoritativeTelemetry = fake.TelemetrySample };
                Pump.Wait(panel.Connection.PollOnceAsync(CancellationToken.None));
                SetEmergency(fake, "EmergencyHandoff", TooWarm, secondsAgo: 0);
                fake.Status = fake.Status with
                {
                    GpuLimits = null,
                    PerformanceAfterEmergency = fake.PerformanceState with
                    {
                        Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
                    }
                };
                fake.RejectReadsWith = "Runtime read rejected during the EmergencyHandoff transition.";
            }),
            HasMessage = true
        },

        // The service asks three times for the GPU's limits before it gives up, and the message of the
        // change has been gone for a while then.
        new("dynamic-ended-late-by-change", SetDynamic, null, ["Fans", "Diagnostics"])
        {
            Panel = (fake, panel) =>
            {
                ChangeToSilent(fake, panel, () => { });
                for (int poll = 0; poll < 20; poll++)
                {
                    ToolClock.Advance(TimeSpan.FromSeconds(0.5));
                    fake.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: fake.Now);
                    fake.Status = fake.Status with { LatestAuthoritativeTelemetry = fake.TelemetrySample };
                    Pump.Wait(panel.Connection.PollOnceAsync(CancellationToken.None));
                }

                SetEmergency(
                    fake,
                    "EmergencyHandoff",
                    "Emergency handoff to Silent + Auto completed: " + NoLimits,
                    secondsAgo: 0);
                fake.Status = fake.Status with
                {
                    GpuLimits = null,
                    PerformanceAfterEmergency = fake.PerformanceState with
                    {
                        Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
                    }
                };
                fake.RejectReadsWith = "Runtime read rejected during the EmergencyHandoff transition.";
            },
            HasMessage = true,
            AlsoSmallest = true
        },

        // The service ended Dynamic by itself without a lock, and the first line says when and why.
        new("dynamic-ended-pause", SetDynamic, EndDynamic(DynamicEnding.Pause), ["Fans", "Diagnostics"])
        {
            HasMessage = false,
            AlsoSmallest = true
        },
        new("dynamic-ended-outside", SetDynamic, EndDynamic(DynamicEnding.OutsideChange), ["Fans"])
        {
            HasMessage = false,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("dynamic-ended-limits-unknown", SetDynamic, EndDynamic("LimitsUnknown"), ["Fans"])
        {
            HasMessage = false,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("dynamic-ended-unknown", SetDynamic, EndDynamic("SomethingNew"), ["Fans"])
        {
            HasMessage = false,
            AlsoSmallest = true
        },
        new(
            "dynamic-ended-another-day",
            SetDynamic,
            (fake, _) => fake.EndWithoutLock(
                laptopHasTheFans: true,
                Unread,
                DynamicEnding.OutsideChange,
                fake.Now.AddDays(-1)),
            ["Fans"])
        {
            HasMessage = false,
            AlsoSmallest = true
        },
        new("dynamic-ended-pause-by-change", SetDynamic, null, ["Fans"])
        {
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.EndWithoutLock(laptopHasTheFans: true, Unread)),
            HasMessage = true,
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // The laptop has not confirmed yet that it has the fans, and the service tries again by itself.
        new(
            "giving-back",
            SetDynamic,
            (fake, _) => fake.EndWithoutLock(laptopHasTheFans: false, Unread),
            AllPages)
        {
            KeepsGivingBack = true,
            HasMessage = false,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "giving-back-after-fixed",
            SetFixed,
            (fake, _) => fake.EndFixedBecause(FixedProtection.Pause, laptopHasTheFans: false),
            ["Fans"])
        {
            KeepsGivingBack = true,
            HasMessage = false,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("giving-back-by-change", SetDynamic, null, ["Fans"])
        {
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.EndWithoutLock(laptopHasTheFans: false, Unread)),
            KeepsGivingBack = true,
            HasMessage = true,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("after-waking", SetDynamic, null, AllPages)
        {
            Sleeps = true,
            HasMessage = false,
            AlsoSmallest = true
        },

        // After a pause of the laptop Dynamic can end without a lock: with a change that was taken,
        // with one that was refused, and in a fault that Stop can end, with a change and without.
        new("dynamic-ended-without-lock", SetDynamic, null, ["Fans", "Diagnostics"])
        {
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.EndWithoutLock(laptopHasTheFans: true, NoLimits)),
            HasMessage = true,
            AlsoSmallest = true
        },
        new("dynamic-ended-by-refused-change", SetDynamic, null, ["Fans"])
        {
            Panel = (fake, panel) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                ChangeToSilent(fake, panel, () =>
                    fake.EndWithoutLock(laptopHasTheFans: true, NoLimits));
                fake.RejectCommandsWith = null;
            },
            HasMessage = true
        },
        new("fault-nothing-locked-by-change", SetDynamic, null, ["Monitoring"])
        {
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.EndWithoutLock(laptopHasTheFans: false, NoLimits)),
            PanelLater = AfterItsTries,
            HasMessage = true
        },
        new(
            "fault-nothing-locked",
            SetDynamic,
            (fake, _) => fake.EndWithoutLock(laptopHasTheFans: false, NoLimits),
            ["Fans", "Diagnostics"])
        {
            Later = AfterItsTries,
            HasMessage = false,
            AlsoSmallest = true
        },
        new(
            "fault-nothing-locked-no-answer",
            SetDynamic,
            (fake, _) => fake.EndWithoutLock(laptopHasTheFans: false, NoLimits),
            AllPages)
        {
            FallsSilent = true,
            HasMessage = false,
            AlsoSmallest = true
        },
        new("dynamic-started-ended-without-lock", null, null, ["Fans"])
        {
            Panel = (fake, panel) =>
            {
                StartDynamic(fake, panel);
                fake.EndWithoutLock(laptopHasTheFans: true, NoReadings);
            },
            PanelLater = TimeSpan.FromSeconds(1),
            HasMessage = true,
            AlsoSmallest = true
        },

        // The service would not take a change of the mode now: too warm, no reading to go by, too
        // warm with a level already chosen, and too warm only by the time it was asked.
        new("change-too-warm", fake => SetDynamic(fake, 5000), null, ["Fans"])
        {
            Temperatures = (70.0, 78.0),
            Decision = RuntimeUiSampleData.Decision(3800, 5000, 5000, 5000, "Gpu"),
            AlsoSmallest = true
        },
        new("change-too-warm-both", fake => SetDynamic(fake, 5000), null, ["Fans"])
        {
            Temperatures = (92.3, 88.4),
            Decision = RuntimeUiSampleData.Decision(5000, 5000, 5000, 5000, "Equal"),
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // It cooled down a moment ago, and the service waits some seconds before it says yes.
        new("change-too-warm-a-moment-ago", fake => SetDynamic(fake, 4400), null, ["Fans"])
        {
            Temperatures = (66.0, 74.2),
            Decision = RuntimeUiSampleData.Decision(3800, 4400, 4400, 4400, "Gpu"),
            Verdict = RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 74.2, 75)),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("change-cannot-tell", SetDynamic, null, ["Fans"])
        {
            Temperatures = (null, 52.0),
            Decision = NoDemand with
            {
                Reason = "Required telemetry failure 1/2: CPU Package temperature is unavailable: " +
                    "no sample."
            },
            AlsoSmallest = true
        },
        new(
            "change-too-warm-custom-open",
            fake =>
            {
                SetDynamicInCustom(fake);
                fake.Status = fake.Status with { CurrentEffectiveFanTargetRpm = 5000 };
            },
            null,
            ["Fans"])
        {
            Temperatures = (92.0, 76.0),
            Decision = RuntimeUiSampleData.Decision(5000, 5000, 5000, 5000, "Equal"),
            Panel = (_, panel) => panel.Performance.SelectedCpuLevel = "High",
            Applies = "Apply",
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("change-refused-too-warm", fake => SetDynamic(fake, 4400), null, ["Fans"])
        {
            Temperatures = (66.0, 74.0),
            HeatsUpTo = (66.0, 75.4),
            Decision = RuntimeUiSampleData.Decision(3800, 4400, 4400, 4400, "Gpu"),
            Panel = (fake, panel) => ChangeToSilent(fake, panel, () =>
                fake.Status = fake.Status with
                {
                    PerformanceChange =
                        RuntimeUiSampleData.ChangeTooWarm(new WarmChip("GPU", 75.4, 75))
                }),
            HasMessage = true,
            AlsoSmallest = true
        },
        new(
            "emergency-no-readings",
            SetDynamic,
            (fake, _) => SetEmergency(
                fake,
                "EmergencyHandoff",
                "Emergency firmware handoff required: CPU Package temperature is stale " +
                    "(age 3.2 s, limit 3.0 s)."),
            ["Fans", "Diagnostics"]),
        new(
            "emergency-silent",
            SetDynamic,
            (fake, _) =>
            {
                SetEmergency(
                    fake,
                    "EmergencyHandoff",
                    "Emergency handoff to Silent + Auto completed: GPU core temperature reached " +
                        "78.5 C, within 2 C of the 80 C hardware shutdown limit.");
                fake.Status = fake.Status with
                {
                    PerformanceAfterEmergency = fake.PerformanceState with
                    {
                        Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
                    }
                };
            },
            ["Diagnostics"]),
        new(
            "emergency-unconfirmed",
            SetDynamic,
            (fake, _) => SetEmergency(
                fake,
                "Faulted",
                "Emergency handoff to firmware Auto failed: the watchdog could not confirm Auto."),
            AllPages)
        {
            AlsoSmallest = true
        },
        new(
            "emergency-unconfirmed-stop-again",
            SetDynamic,
            (fake, _) =>
            {
                SetEmergency(
                    fake,
                    "Faulted",
                    "Emergency handoff to firmware Auto failed: the watchdog could not confirm Auto.");
                fake.Status = fake.Status with { StopWouldHandOver = true };
            },
            ["Monitoring"]),

        // Stop pressed when Dynamic is over already, and when the laptop takes the fans after all.
        new(
            "emergency-stop-pressed",
            SetDynamic,
            (fake, _) =>
            {
                SetEmergency(fake, "EmergencyHandoff", Heat);
                fake.Status = fake.Status with { PerformanceAfterEmergency = fake.PerformanceState };
            },
            [])
        {
            Panel = (_, panel) => Press(panel.StopDynamicCommand),
            HasMessage = true
        },
        new(
            "emergency-unconfirmed-stopped",
            SetDynamic,
            (fake, _) =>
            {
                SetEmergency(
                    fake,
                    "Faulted",
                    "Emergency handoff to firmware Auto failed: the watchdog could not confirm Auto.");
                fake.Status = fake.Status with { StopWouldHandOver = true };
                fake.RejectReadsWith = "Runtime host initialization failed.";
            },
            [])
        {
            Panel = (_, panel) => Press(panel.StopDynamicCommand),
            HasMessage = true
        },
        new(
            "performance-failed",
            fake => SetPerformance(fake, "Balanced"),
            (fake, shell) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                shell.Performance.TrySelectMode("Custom");
                shell.Performance.ApplyCommand.Execute(null);
            },
            ["Diagnostics"]),
        new(
            "fixed-failed",
            null,
            (fake, shell) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                shell.FansThermal.Mode = CoolingMode.Fixed;
                shell.FansThermal.ApplyFixedCommand.Execute(null);
            },
            ["Fans"]),
        new(
            "fault-stop-again",
            SetDynamic,
            (fake, _) => SetFault(fake, stopWouldHandOver: true),
            AllPages)
        {
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoKeyboard = true
        },
        new(
            "fault",
            SetDynamic,
            (fake, _) => SetFault(fake, stopWouldHandOver: false),
            AllPages)
        {
            AlsoSmallest = true
        },

        // The longest line there is.
        new(
            "fault-after-fixed",
            SetFixed,
            (fake, _) => SetFault(fake, stopWouldHandOver: true),
            AllPages)
        {
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // BladeControl found the fans in Auto, so no Fixed can be on, and a Stop changes nothing.
        new(
            "fault-after-fixed-fans-in-auto",
            SetFixed,
            (fake, _) => SetFault(fake, stopWouldHandOver: false),
            ["Fans"]),
        new(
            "stop-nothing-to-hand-over",
            SetFixed,
            (fake, _) => SetFault(fake, stopWouldHandOver: false),
            ["Fans"])
        {
            Panel = (_, panel) => Press(panel.Fans.StopDynamicCommand),
            HasMessage = true
        },

        // Firmware was pressed, and a pause of the laptop came while the service gave the fans back.
        new("firmware-cut-after-fixed", SetFixed, null, ["Fans", "Diagnostics"])
        {
            Panel = CutFirmware,
            HasMessage = true,
            AlsoSmallest = true
        },

        // The same, and what can follow it, with temperatures that are old: the first line and the
        // panel have the most to say then.
        new("firmware-cut-after-fixed-old-readings", SetFixed, null, ["Fans", "Diagnostics"])
        {
            HasOldReadings = true,
            Panel = CutFirmware,
            HasMessage = true,
            AlsoSmallest = true
        },
        new("stop-fixed-failed-old-readings", SetFixed, null, ["Fans", "Diagnostics"])
        {
            HasOldReadings = true,
            Panel = (fake, panel) =>
            {
                CutFirmware(fake, panel);
                fake.CutsEndOfFixed = Unread;
                Press(panel.Fans.StopDynamicCommand);
            },
            HasMessage = true,
            AlsoSmallest = true
        },
        new("stop-fixed-under-way-old-readings", SetFixed, null, ["Fans", "Diagnostics"])
        {
            HasOldReadings = true,
            Panel = (fake, panel) =>
            {
                CutFirmware(fake, panel);
                fake.CommandGate = new TaskCompletionSource();
                panel.Fans.StopDynamicCommand.Execute(null);
            },
            HasMessage = false,
            AlsoSmallest = true
        },

        // The laptop has the fans, but the mode could not be put back. No Stop ends that.
        new("firmware-not-put-back-after-fixed", SetFixed, null, ["Fans", "Diagnostics"])
        {
            HasOldReadings = true,
            Panel = (fake, panel) =>
            {
                fake.FailsToPutBackAfterFixed =
                    "Verification mismatch: performance or fan mode differs between zones.";
                Press(panel.Fans.ApplyFirmwareAutoCommand);
            },
            HasMessage = true,
            AlsoSmallest = true
        },
        new("one-fan-manual", fake => SetFans(fake, "Auto", "Manual", 0), null, ["Fans"]),
        new("fixed-unconfirmed", SetFixedUnconfirmed, null, ["Fans", "Diagnostics"]),
        new("offline", SetFixed, (fake, _) => fake.IsOnline = false, AllPages)
        {
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoKeyboard = true
        },
        new(
            "emergency-then-offline",
            SetDynamic,
            (fake, shell) =>
            {
                SetEmergency(fake, "EmergencyHandoff", Heat);
                Pump.Wait(shell.Connection.PollOnceAsync(CancellationToken.None));
                fake.IsOnline = false;
            },
            AllPages)
        {
            AlsoSmallest = true
        },
        new("never-connected", fake => fake.IsOnline = false, null, ["Fans", "Diagnostics"]),
        new("service-starting", fake => fake.IsOnline = false, null, AllPages)
        {
            JustStarted = true,
            AlsoSmallest = true
        },
        new("fans-not-known", null, RejectReads, ["Fans", "Diagnostics"]) { Later = TooOld },
        new("fixed-not-known", SetFixed, RejectReads, ["Fans", "Diagnostics"]) { Later = TooOld },
        new(
            "dynamic-starting",
            null,
            (fake, shell) =>
            {
                fake.Status = fake.Status with { State = "Starting" };
                RejectReads(fake, shell);
            },
            ["Fans", "Diagnostics"]),
        new(
            "dynamic-stopping",
            SetDynamic,
            (fake, shell) =>
            {
                fake.Status = fake.Status with { State = "Stopping" };
                RejectReads(fake, shell);
            },
            ["Fans", "Diagnostics"]),
        new(
            "emergency-no-answer",
            SetDynamic,
            (fake, _) => SetEmergency(fake, "EmergencyHandoff", Heat),
            AllPages)
        {
            FallsSilent = true
        },
        new("dynamic-no-answer", SetDynamic, null, AllPages) { FallsSilent = true },
        new("fixed-no-answer", SetFixed, null, AllPages) { FallsSilent = true },
        new("old-readings", SetDynamic, null, ["Fans", "Diagnostics"])
        {
            HasOldReadings = true,
            HasGraph = true
        },
        new(
            "changing",
            SetFixed,
            (fake, shell) =>
            {
                fake.CommandGate = new TaskCompletionSource();
                shell.FansThermal.ApplyFirmwareAutoCommand.Execute(null);
            },
            ["Fans", "Diagnostics"]),
        new(
            "changing-stop",
            SetDynamic,
            (fake, shell) =>
            {
                fake.CommandGate = new TaskCompletionSource();
                shell.FansThermal.StopDynamicCommand.Execute(null);
            },
            ["Fans", "Diagnostics"]),
        new(
            "stop-failed",
            SetDynamic,
            (fake, shell) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                shell.FansThermal.StopDynamicCommand.Execute(null);
            },
            ["Monitoring", "Fans"]),

        // What a success leaves behind: a message for eight seconds, and then nothing.
        new("dynamic-started", null, null, []) { Panel = StartDynamic, HasMessage = true, HasGraph = true },
        new("dynamic-started-message-over", null, null, [])
        {
            Panel = StartDynamic,
            PanelLater = MessageTime,
            HasMessage = false,
            HasGraph = true
        },
        new("dynamic-stopped", SetDynamic, null, [])
        {
            Panel = (_, panel) => Press(panel.StopDynamicCommand),
            HasMessage = true,
            HasGraph = true
        },
        new("silent-pressed-again", fake => SetPerformance(fake, "Silent"), null, [])
        {
            Panel = (_, panel) =>
            {
                panel.SelectSilentCommand.Execute(null);
                WaitFor(panel.ApplyCustomCommand);
            },
            HasMessage = true
        },
        new("fixed-applied", null, null, []) { Panel = ApplyFixed, HasMessage = true, HasGraph = false },
        new("fixed-applied-message-over", null, null, [])
        {
            Panel = ApplyFixed,
            PanelLater = MessageTime,
            HasMessage = false,
            HasGraph = true,
            AlsoScaled = true
        },

        // Every mix that has to share the room above the bottom line, each with a refusal.
        new("mix-fixed-refused-again", null, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseFixed(fake, panel);
                panel.SelectFixedCommand.Execute(null);
            },
            Applies = "Apply Fixed"
        },
        new("mix-custom-refused-fixed-chosen", null, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectFixedCommand.Execute(null);
            },
            Applies = "Apply Fixed"
        },
        new("mix-custom-changed-fixed-refused", fake => SetPerformance(fake, "Custom"), null, [])
        {
            Panel = (fake, panel) =>
            {
                panel.Performance.SelectedCpuLevel = "High";
                RefuseFixed(fake, panel);
            },
            Applies = "Apply"
        },
        new("mix-fixed-chosen-custom-open", null, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                panel.SelectCustomCommand.Execute(null);
            },
            AlsoScaled = true,
            AlsoKeyboard = true,
            Applies = "Apply"
        },
        new("mix-old-readings", null, null, [])
        {
            HasOldReadings = true,
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                panel.SelectCustomCommand.Execute(null);
            },
            Applies = "Apply"
        },
        new(
            "fault-old-readings",
            SetFixed,
            (fake, _) => SetFault(fake, stopWouldHandOver: true),
            [])
        {
            HasOldReadings = true
        },
        new("mix-two-speeds-custom-open", SetTwoSpeeds, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectCustomCommand.Execute(null);
            },
            Applies = "Apply"
        },
        new("mix-two-speeds-refused", SetTwoSpeeds, null, ["Fans", "Monitoring", "Diagnostics"])
        {
            Panel = RefuseFixed,
            Applies = "Apply Fixed"
        },
        new("mix-fans-apart-refused-again", null, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseFixed(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                panel.LinkFans = false;
            },
            Applies = "Apply Fixed"
        },
        new("mix-fixed-custom-open-dynamic-chosen", SetFixed, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectCustomCommand.Execute(null);
                panel.SelectDynamicCommand.Execute(null);
            },
            Applies = "Start Dynamic Cooling"
        },
        new("mix-fixed-dynamic-chosen-custom-open", SetFixed, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectDynamicCommand.Execute(null);
                panel.SelectCustomCommand.Execute(null);
            },
            Applies = "Apply"
        },
        new(
            "mix-dynamic-not-possible",
            fake => fake.Doctor = fake.Doctor with { ThermalOwnershipReady = false, Reasons = [Longest] },
            null,
            [])
        {
            Panel = (fake, panel) =>
            {
                RefuseCustom(fake, panel);
                panel.SelectDynamicCommand.Execute(null);
            },
            Applies = "Start Dynamic Cooling"
        },
        // Dynamic was chosen, but something is missing.
        new("dynamic-no-pawnio", fake => fake.Doctor = RuntimeUiSampleData.DoctorWithoutPawnIo, null, ["Fans"])
        {
            Temperatures = (null, 52.0),
            Panel = ChooseDynamic,
            Applies = "Start Dynamic Cooling",
            SaysWhyNot = (
                "Dynamic needs the driver PawnIO to read the processor's temperature. It is not installed.",
                "Install PawnIO from its maker, then restart Windows."),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new(
            "dynamic-pawnio-not-trusted",
            fake => fake.Doctor = RuntimeUiSampleData.DoctorWithUntrustedPawnIo,
            null,
            ["Fans"])
        {
            Temperatures = (null, 52.0),
            Panel = ChooseDynamic,
            Applies = "Start Dynamic Cooling",
            SaysWhyNot = (
                "Windows does not confirm that the installed PawnIO driver is genuine.",
                "Install PawnIO again from its maker. Diagnostics has the details."),
            AlsoSmallest = true
        },
        new(
            "dynamic-limits-not-known",
            fake => fake.Doctor = RuntimeUiSampleData.DoctorWithoutLimits,
            null,
            ["Fans"])
        {
            Panel = ChooseDynamic,
            Applies = "Start Dynamic Cooling",
            SaysWhyNot = (
                "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
                "Firmware is on. It works without them."),
            AlsoSmallest = true
        },
        new("dynamic-too-warm-to-start", fake => fake.Doctor = RuntimeUiSampleData.DoctorTooWarm, null, [])
        {
            Temperatures = (92.3, 88.4),
            Panel = ChooseDynamic,
            Applies = "Start Dynamic Cooling",
            SaysWhyNot = (
                $"It is too warm to start Dynamic now: CPU {92.3:0.#} °C, GPU {88.4:0.#} °C.",
                "Firmware is on. Start Dynamic once the laptop is cooler.")
        },
        new("low-fixed-refused-again", null, null, [])
        {
            Panel = (fake, panel) =>
            {
                RefuseFixed(fake, panel);
                panel.SelectFixedCommand.Execute(null);
            },
            Applies = "Apply Fixed",
            PanelHeight = 560,
            MostScroll = 66
        },
        new("low-fault-after-fixed", SetFixed, (fake, _) => SetFault(fake, stopWouldHandOver: true), [])
        {
            PanelHeight = 560,
            MostScroll = 128
        },
        .. StressScenarios
    ];

    /// <summary>Where Dynamic acts on the GPU in Silent, and in Custom with low levels.</summary>
    private static readonly HandoverLimits LowGpuLimits = new(75, 77, 79);

    /// <summary>Longer than any sentence found in the service's code.</summary>
    private const string Longest =
        "Razer HID transaction failed: the controller answered with status 0x03 for command 0x0D01 " +
            "on zone 2 after three attempts, and the read-back of fan mode Manual did not match the " +
            "requested value. The previous fan mode was restored and confirmed on both zones. No " +
            "further SET was sent. Check that no other software uses the laptop's fan controls, and " +
            "see the event list for the exchange that failed.";

    /// <summary>The service holds the speed while it has no temperature to go by.</summary>
    private static ThermalDecisionDto NoDemand => RuntimeUiSampleData.Decision(
        null,
        null,
        null,
        3400,
        null,
        "Required telemetry failure 1/2: GPU core temperature is unavailable: no sample.");

    private static TimeSpan MessageTime => TimeSpan.FromSeconds(8);

    private static void StartDynamic(FakeRuntimeUiClient fake, CompactControlViewModel panel)
    {
        panel.SelectDynamicCommand.Execute(null);
        Press(panel.StartDynamicCommand);
    }

    private static void ChooseDynamic(FakeRuntimeUiClient fake, CompactControlViewModel panel) =>
        panel.SelectDynamicCommand.Execute(null);

    private static void ChooseFixed(FakeRuntimeUiClient fake, CompactControlViewModel panel) =>
        panel.SelectFixedCommand.Execute(null);

    private static void ApplyFixed(FakeRuntimeUiClient fake, CompactControlViewModel panel)
    {
        panel.SelectFixedCommand.Execute(null);
        Press(panel.ApplyFixedCommand);
    }

    private static void RefuseFixed(FakeRuntimeUiClient fake, CompactControlViewModel panel)
    {
        panel.SelectFixedCommand.Execute(null);
        Refuse(fake, panel.ApplyFixedCommand);
    }

    private static void RefuseCustom(FakeRuntimeUiClient fake, CompactControlViewModel panel)
    {
        panel.SelectCustomCommand.Execute(null);
        Refuse(fake, panel.ApplyCustomCommand);
    }

    private static void Refuse(FakeRuntimeUiClient fake, AsyncRelayCommand command)
    {
        fake.RejectCommandsWith = Longest;
        Press(command);
        fake.RejectCommandsWith = null;
    }

    /// <summary>Presses Silent.</summary>
    /// <param name="meanwhile">What the service does before it answers.</param>
    private static void ChangeToSilent(
        FakeRuntimeUiClient fake,
        CompactControlViewModel panel,
        Action meanwhile)
    {
        var gate = new TaskCompletionSource();
        fake.CommandGate = gate;
        panel.SelectSilentCommand.Execute(null);
        Pump.UntilIdle();
        meanwhile();
        fake.CommandGate = null;
        gate.SetResult();
        WaitFor(panel.ApplyCustomCommand);
    }

    /// <summary>Firmware is pressed after Fixed, and a pause of the laptop cuts it.</summary>
    private static void CutFirmware(FakeRuntimeUiClient fake, CompactControlViewModel panel)
    {
        fake.CutsEndOfFixed = Unread;
        Press(panel.Fans.ApplyFirmwareAutoCommand);
    }

    private static void Press(AsyncRelayCommand command)
    {
        command.Execute(null);
        WaitFor(command);
    }

    private static void WaitFor(AsyncRelayCommand command)
    {
        while (command.IsRunning)
        {
            Pump.UntilIdle();
        }
    }

    private static void SetTwoSpeeds(FakeRuntimeUiClient fake)
    {
        SetFixed(fake);
        fake.Status = fake.Status with { CurrentEffectiveFanTargetRpm = 4200 };
        fake.PerformanceState = fake.PerformanceState with { Fan2Rpm = 4200 };
        fake.FanState = fake.FanState with { Fan2Rpm = 4200 };
    }

    /// <summary>Both fans at the highest speed, so heat cannot raise them.</summary>
    private static void SetFixedAtMost(FakeRuntimeUiClient fake) => SetFixedAt(fake, 5000);

    private static void SetFixedAt(FakeRuntimeUiClient fake, int rpm)
    {
        SetFixed(fake);
        fake.Status = fake.Status with { CurrentEffectiveFanTargetRpm = rpm };
        SetFans(fake, "Manual", "Manual", rpm);
    }

    /// <summary>The service ends Fixed by itself, and the laptop has the fans.</summary>
    private static Action<FakeRuntimeUiClient, ShellViewModel> EndFixed(string because) =>
        (fake, _) => fake.EndFixedBecause(because);

    /// <summary>The service ends Dynamic by itself, and the laptop has the fans.</summary>
    private static Action<FakeRuntimeUiClient, ShellViewModel> EndDynamic(string because) =>
        (fake, _) => fake.EndWithoutLock(laptopHasTheFans: true, Unread, because);

    private static TimeSpan TooOld => TimeSpan.FromSeconds(26);

    /// <summary>
    /// After a pause the service tries by itself to give the fans back. Then it is a fault.
    /// </summary>
    private static TimeSpan AfterItsTries => TimeSpan.FromSeconds(16);

    private const string Unread = "Both fans were read in Auto, but a later read did not confirm it.";

    private const string Heat =
        "Emergency firmware handoff required: CPU Package temperature held at or above 95 C for 10 " +
            "consecutive samples (latest 100.0 C).";

    /// <summary>Not about a temperature.</summary>
    private const string WatchdogFailed =
        "Emergency handoff to Balanced + Auto completed: Razer watchdog read failed: timeout.";

    private const string TooWarm =
        "Emergency handoff to Silent + Auto completed: Performance mode changed from Balanced to " +
            "Silent, and the new state does not qualify for thermal ownership: CPU Package " +
            "temperature reached 91.0 C.";

    private const string NoLimits =
        "Performance mode changed from Balanced to Silent, and the new state does not qualify for " +
            "thermal ownership: GPU thermal limits could not be established, so no GPU safety " +
            "thresholds exist: the driver reported no limits.";

    private const string NoReadings =
        "Emergency firmware handoff required: CPU Package temperature is stale (age 3.2 s, " +
            "limit 3.0 s).";

    private static void RejectReads(FakeRuntimeUiClient fake, ShellViewModel shell) =>
        fake.RejectReadsWith = "The laptop did not answer.";

    private static void SetDynamicInCustom(FakeRuntimeUiClient fake)
    {
        SetPerformance(fake, "Custom");
        SetDynamic(fake);
        fake.Status = fake.Status with { GpuLimits = LowGpuLimits };
    }

    private static void SetEmergencyInCustom(FakeRuntimeUiClient fake, string reason)
    {
        SetEmergency(fake, "EmergencyHandoff", reason);
        fake.Status = fake.Status with { PerformanceAfterEmergency = fake.PerformanceState };
    }

    private static void SetPerformance(FakeRuntimeUiClient fake, string mode)
    {
        fake.PerformanceState = fake.PerformanceState with
        {
            Mode = new RuntimeModeDto(mode, "Auto", mode, "Auto")
        };
        if (mode != "Balanced")
        {
            fake.Doctor = fake.Doctor with
            {
                GpuLimits = LowGpuLimits,
                GpuThermalLimitDiagnostic =
                    "max operating 75 C, hardware slowdown 77 C, hardware shutdown 80 C"
            };
        }
    }

    private static DateTime LocalStart => ToolClock.Start.ToLocalTime().DateTime;

    /// <summary>A record with one trouble in it.</summary>
    private static SampleRecordFolder Recorded(
        string word,
        int minutesAgo,
        SavedRecord? saved = null)
    {
        var folder = new SampleRecordFolder
        {
            Look = new RecordLook(true, word, LocalStart.AddMinutes(-minutesAgo), null)
        };
        folder.Saved = saved ?? folder.Saved;
        return folder;
    }

    /// <summary>The button is open only after a look, and that needs the place on the screen.</summary>
    private static void SaveTheRecord(ShellViewModel shell)
    {
        shell.SetAdvancedVisibility(true);
        shell.Show(shell.Settings);
        Press(shell.Settings.Record.SaveCommand);
        shell.SetAdvancedVisibility(false);
        if (!shell.Settings.Record.HasSaveResult)
        {
            throw new InvalidOperationException("Nothing was saved, so the pictures would not show it.");
        }
    }

    private static void SetRecord(FakeRuntimeUiClient fake, RecordStatus record) =>
        fake.Status = fake.Status with { Record = record };

    private static void SetBuild(FakeRuntimeUiClient fake, string? build) =>
        fake.Status = fake.Status with { RuntimeBuild = build };

    private static void SetFixed(FakeRuntimeUiClient fake)
    {
        fake.Status = fake.Status with
        {
            CurrentProfile = "Fan/Fixed",
            CurrentEffectiveFanTargetRpm = 3500
        };
        SetFans(fake, "Manual", "Manual", 3500);
    }

    /// <summary>A Fixed that failed and could not be taken back. The service names no speed.</summary>
    private static void SetFixedUnconfirmed(FakeRuntimeUiClient fake)
    {
        fake.Status = fake.Status with { CurrentProfile = "Fan/Fixed" };
        SetFans(fake, "Manual", "Auto", 0);
    }

    private static void SetFans(FakeRuntimeUiClient fake, string fan1, string fan2, int rpm)
    {
        RuntimeModeDto mode = fake.PerformanceState.Mode with
        {
            Zone1FanMode = fan1,
            Zone2FanMode = fan2
        };
        fake.PerformanceState = fake.PerformanceState with
        {
            Mode = mode,
            Fan1Rpm = rpm,
            Fan2Rpm = rpm
        };
        fake.FanState = new FanStateDto(mode, rpm, rpm);
    }

    private static void SetFault(FakeRuntimeUiClient fake, bool stopWouldHandOver)
    {
        fake.Status = fake.Status with
        {
            State = "Faulted",
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            LastFailureReason = "The watchdog could not confirm that the laptop has the fans.",
            PerformanceChange = null,
            TelemetryHealth = RuntimeUiSampleData.StaleTelemetry,
            StopWouldHandOver = stopWouldHandOver
        };
        fake.RejectReadsWith = "Runtime host initialization failed.";
    }

    private static void SetDynamic(FakeRuntimeUiClient fake) => SetDynamic(fake, 3400);

    private static void SetDynamic(FakeRuntimeUiClient fake, int target)
    {
        SchedulerMetrics cycles =
            RuntimeUiSampleData.Scheduler(360, 0, 500, 370, 390, recentWindowSize: 120);
        fake.Status = fake.Status with
        {
            State = "Running",
            SessionId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            StartTimestamp = fake.Now.AddMinutes(-3),
            LastRazerWatchdogState =
                RuntimeUiSampleData.Watchdog(isAuto: false, fake.PerformanceState.Mode.Zone1PerformanceMode),
            LastRazerWatchdogObservedAt = fake.Now,
            CurrentProfile = "Thermal/default",
            CurrentEffectiveFanTargetRpm = target,
            Scheduler = cycles,
            SchedulerHealth = RuntimeUiSampleData.SchedulerHealth(cycles),
            GpuLimits = RuntimeUiSampleData.GpuLimits,
            PerformanceChange = RuntimeUiSampleData.ChangeAllowed,
            StopWouldHandOver = true
        };
    }

    /// <param name="fake">The service.</param>
    /// <param name="state">The state it ends in.</param>
    /// <param name="reason">What the service says of it.</param>
    /// <param name="secondsAgo">
    /// Half a minute, so that the charts show what came before and after.
    /// </param>
    private static void SetEmergency(
        FakeRuntimeUiClient fake,
        string state,
        string reason,
        double secondsAgo = 30)
    {
        // The watchdog looks every five seconds, and not after the end of the session.
        DateTimeOffset at = fake.Now.AddSeconds(-secondsAgo);
        DateTimeOffset seen = at.AddSeconds(-2);
        if (fake.Status.LastRazerWatchdogObservedAt is { } before && before < seen)
        {
            seen = before;
        }

        fake.Status = fake.Status with
        {
            State = state,
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            EmergencyStatus = reason,
            LastFailureReason = reason,
            PerformanceChange = null,
            TelemetryHealth = RuntimeUiSampleData.StaleTelemetry,
            StopWouldHandOver = false,
            LastRazerWatchdogObservedAt = seen
        };
        fake.Append("EmergencyHandoff", reason, at);
    }
}
