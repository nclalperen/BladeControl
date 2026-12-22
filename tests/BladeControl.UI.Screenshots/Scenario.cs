using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>One state of the laptop, and the Full App pages worth seeing in it.</summary>
/// <param name="Name">Names the picture files, so keep it stable.</param>
/// <param name="Arrange">Sets up the sample runtime before the app first asks it anything.</param>
/// <param name="Change">What happens once the app is connected and showing readings.</param>
/// <param name="Pages">Page keys. The compact panel is always captured.</param>
internal sealed record Scenario(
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

    private static readonly string[] AllPages =
        ["Dashboard", "Performance", "Fans", "Monitoring", "Diagnostics"];

    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("firmware", null, null, AllPages)
        {
            Focused =
            [
                ("Compact", "Silent"),
                ("Compact", "Full App"),
                ("Dashboard", "Start Dynamic Cooling"),
                ("Dashboard", "Close to notification area"),
                ("Performance", "Performance"),
                ("Performance", "Silent"),
                ("Performance", "Apply performance policy"),
                ("Monitoring", "60 s"),
                ("Diagnostics", "Show events of kind")
            ]
        },
        new("custom", fake => SetPerformance(fake, "Custom"), null, ["Dashboard", "Performance"]),
        new("fixed-chosen", null, (_, shell) => shell.FansThermal.Mode = CoolingMode.Fixed, ["Fans"])
        {
            Focused = [("Fans", "Fixed"), ("Fans", "Fan 1 target in RPM")]
        },
        new("fixed", SetFixed, null, AllPages),
        new(
            "fixed-dynamic-chosen",
            SetFixed,
            (_, shell) => shell.FansThermal.Mode = CoolingMode.DynamicCurve,
            ["Fans"])
        {
            Focused = [("Fans", "Temperature, 60 °C")]
        },
        new("dynamic", SetDynamic, null, AllPages),
        new(
            "emergency-heat",
            SetDynamic,
            (fake, _) => SetEmergency(
                fake,
                "EmergencyHandoff",
                "Emergency firmware handoff required: CPU Package temperature reached 100.0 C, " +
                    "at or above the 100 C immediate limit."),
            ["Dashboard", "Performance", "Fans", "Diagnostics"]),
        new(
            "emergency-no-readings",
            SetDynamic,
            (fake, _) => SetEmergency(
                fake,
                "EmergencyHandoff",
                "Emergency firmware handoff required: CPU Package temperature is stale " +
                    "(age 3.2 s, limit 3.0 s)."),
            ["Dashboard", "Fans"]),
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
            ["Dashboard", "Performance"]),
        new(
            "emergency-unconfirmed",
            SetDynamic,
            (fake, _) => SetEmergency(
                fake,
                "Faulted",
                "Emergency handoff to firmware Auto failed: the watchdog could not confirm Auto."),
            ["Dashboard", "Performance", "Fans"]),
        new(
            "performance-failed",
            fake => SetPerformance(fake, "Balanced"),
            (fake, shell) =>
            {
                fake.RejectCommandsWith = "The firmware did not confirm the change.";
                shell.Performance.TrySelectMode("Custom");
                shell.Performance.ApplyCommand.Execute(null);
            },
            ["Performance"]),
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
        new("offline", SetFixed, (fake, _) => fake.IsOnline = false, AllPages),
        new(
            "emergency-then-offline",
            SetDynamic,
            (fake, shell) =>
            {
                SetEmergency(
                    fake,
                    "EmergencyHandoff",
                    "Emergency firmware handoff required: CPU Package temperature reached 100.0 C, " +
                        "at or above the 100 C immediate limit.");
                Pump.Wait(shell.Connection.PollOnceAsync(CancellationToken.None));
                fake.IsOnline = false;
            },
            ["Dashboard", "Performance"]),
        new("never-connected", fake => fake.IsOnline = false, null, ["Dashboard", "Fans"])
    ];

    private static void SetPerformance(FakeRuntimeUiClient fake, string mode) =>
        fake.PerformanceState = fake.PerformanceState with
        {
            Mode = new RuntimeModeDto(mode, "Auto", mode, "Auto")
        };

    private static void SetFixed(FakeRuntimeUiClient fake)
    {
        fake.Status = fake.Status with
        {
            CurrentProfile = "Fan/Fixed",
            CurrentEffectiveFanTargetRpm = 3500
        };
        fake.FanState = new FanStateDto(
            new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual"),
            3500,
            3500);
    }

    private static void SetDynamic(FakeRuntimeUiClient fake) =>
        fake.Status = fake.Status with
        {
            State = "Running",
            SessionId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            StartTimestamp = DateTimeOffset.UtcNow.AddMinutes(-3),
            CurrentProfile = "Thermal/default",
            CurrentEffectiveFanTargetRpm = 3400,
            Scheduler = RuntimeUiSampleData.Scheduler(360, 0, 500, 370, 390)
        };

    private static void SetEmergency(FakeRuntimeUiClient fake, string state, string reason) =>
        fake.Status = fake.Status with
        {
            State = state,
            CurrentProfile = null,
            CurrentEffectiveFanTargetRpm = null,
            EmergencyStatus = reason,
            LastFailureReason = reason
        };
}
