using System.Windows.Input;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// The states of a stress test that is only told. It moves on with <see cref="StressTest.Beat"/> alone,
/// so it stands still in every picture.
/// </summary>
internal sealed partial record Scenario
{
    /// <summary>The one test of the app, or null for an app without one.</summary>
    public Func<StressTest>? Stress { get; init; }

    /// <summary>
    /// By how much the middle of the panel may have to be scrolled at its whole height. Null for not at
    /// all. What is below it is whole all the same.
    /// </summary>
    public double? MiddleMayScroll { get; init; }

    /// <summary>With <see cref="AlsoScaled"/>, pictures the place of the test at 150 and at 200 % as well.</summary>
    public bool ShowsStressScaled { get; init; }

    private static string[] AllFivePages => ["Fans", "Monitoring", "Stress", "Diagnostics", "Settings"];

    /// <summary>
    /// "card-on" is in the names of those with load on the graphics card. This version has that switched off;
    /// they stay for the longest lines of the panel.
    /// </summary>
    /// <remarks>
    /// No field: the fields of two files have no fixed order, and <see cref="All"/> would read null.
    /// </remarks>
    private static IReadOnlyList<Scenario> StressScenarios =>
    [
        new("stress-rest", null, null, AllFivePages)
        {
            Stress = Told,
            HasGraph = true,
            AlsoSmallest = true,
            AlsoBetween = true,
            AlsoScaled = true,
            AlsoKeyboard = true
        },
        new("stress-climbing", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = Told,
            Temperatures = (78.0, 58.0),
            Panel = (_, panel) => RunTest(panel, StressLoad.Cpu, 5, beats: 16),
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // Nobody has heard of the program yet. It can take some seconds.
        new("stress-starting", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => new StressTest(
                () => new MadeUpStressTest { HoldsHello = true },
                AppVersion.Own.Whole),
            Panel = (_, panel) => RunTest(panel, StressLoad.Cpu, 5, beats: 4),
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // The longest lines: both chips, a time of five characters, and the reason why it is held back.
        new("stress-held-back-card-on", SetFixed, (fake, _) => fake.RaiseFixed(), ["Fans", "Stress"])
        {
            Stress = ToldWithCard,
            Temperatures = (88.0, 71.0),
            Panel = HoldBack,
            AlsoSmallest = true
        },
        new("stress-two-speeds-card-on", SetTwoSpeeds, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            Stress = ToldWithCard,
            Temperatures = (88.0, 71.0),
            Panel = HoldBack,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("stress-raised-5000-card-on", SetFixedAtMost, (fake, _) => fake.RaiseFixed(), ["Fans"])
        {
            Stress = ToldWithCard,
            Temperatures = (88.0, 71.0),
            Panel = HoldBack,
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("stress-too-warm-card-on", fake => SetDynamic(fake, 5000), null, ["Fans"])
        {
            Stress = ToldWithCard,
            Temperatures = (92.3, 88.4),
            Decision = RuntimeUiSampleData.Decision(5000, 5000, 5000, 5000, "Equal"),
            Panel = HoldBack,
            AlsoSmallest = true
        },
        new(
            "stress-too-warm-custom-open-card-on",
            fake =>
            {
                SetDynamicInCustom(fake);
                fake.Status = fake.Status with { CurrentEffectiveFanTargetRpm = 5000 };
            },
            null,
            ["Fans"])
        {
            Stress = ToldWithCard,
            Temperatures = (92.0, 76.0),
            Decision = RuntimeUiSampleData.Decision(5000, 5000, 5000, 5000, "Equal"),
            Panel = (fake, panel) =>
            {
                HoldBack(fake, panel);
                panel.Performance.SelectedCpuLevel = "High";
            },
            Applies = "Apply",
            AlsoSmallest = true
        },
        new("stress-levels-not-measured-card-on", SetFixed, null, ["Fans"])
        {
            Stress = ToldWithCard,
            Verdict = RuntimeUiSampleData.ChangeAllowed with
            {
                CustomLevelsAllowed =
                [
                    .. RuntimeUiSampleData.ChangeAllowed.CustomLevelsAllowed
                        .Where(pair => pair != new CustomLevels("Boost", "High"))
                ],
                CustomLevelsReason = "NotMeasured"
            },
            Panel = (fake, panel) =>
            {
                HoldBack(fake, panel);
                panel.SelectCustomCommand.Execute(null);
                panel.Performance.SelectedCpuLevel = "Boost";
                panel.Performance.SelectedGpuLevel = "High";
            },
            Applies = "Apply"
        },

        // Silent was pressed, and the change waits for the load to end. It waits in every picture.
        new("stress-stopping-for-silent", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = Told,
            Temperatures = (78.0, 58.0),
            Panel = (_, panel) =>
            {
                RunTest(panel, StressLoad.Cpu, 5, beats: 16);
                Click(panel.SelectSilentCommand);
            },
            HasMessage = false
        },

        // The result of a change says enough. How the test ended is on the sheet.
        new("stress-over-with-message", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = Told,
            Panel = (_, panel) =>
            {
                RunTest(panel, StressLoad.Cpu, 5, beats: 16);
                Click(panel.SelectSilentCommand);
                EndTestFor(panel, panel.ApplyCustomCommand);
            },
            HasMessage = true,
            AlsoSmallest = true
        },
        new(
            "stress-low-fixed-in-custom-card-on",
            fake =>
            {
                SetPerformance(fake, "Custom");
                SetFixedAt(fake, 2000);
            },
            null,
            ["Fans"])
        {
            Stress = ToldWithCard,
            Panel = HoldBack,
            Applies = "Apply Fixed",
            AlsoScaled = true
        },
        new(
            "stress-refused-fixed-in-custom-card-on",
            fake => SetPerformance(fake, "Custom"),
            null,
            ["Fans", "Stress"])
        {
            Stress = ToldWithCard,
            Panel = (fake, panel) =>
            {
                HoldBack(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                fake.RejectCommandsWith = Longest;
                Click(panel.ApplyFixedCommand);
                EndTestFor(panel, panel.ApplyFixedCommand);
                fake.RejectCommandsWith = null;
                panel.SelectFixedCommand.Execute(null);
                panel.LinkFans = false;
                panel.Fan1Target = 2000;
                panel.Fan2Target = 4200;
            },
            HasMessage = true,
            Applies = "Apply Fixed",
            AlsoScaled = true
        },

        // Fixed was refused, chosen again with two speeds, and then a test was started. It took the message
        // away.
        new(
            "stress-after-refused-fixed-card-on",
            fake => SetPerformance(fake, "Custom"),
            null,
            ["Fans", "Stress"])
        {
            Stress = ToldWithCard,
            Panel = (fake, panel) =>
            {
                RefuseFixed(fake, panel);
                panel.SelectFixedCommand.Execute(null);
                panel.LinkFans = false;
                panel.Fan1Target = 2000;
                panel.Fan2Target = 4200;
                HoldBack(fake, panel);
            },
            HasMessage = false,
            Applies = "Apply Fixed",
            AlsoSmallest = true,
            AlsoScaled = true
        },

        // The longest line at the top and the red sentence. It is the one state in which the middle of the
        // panel gives way.
        new(
            "stress-not-confirmed-in-fault",
            SetFixed,
            (fake, shell) =>
            {
                RunTest(shell.StressTest, StressLoad.Cpu, 5, beats: 16);
                SetFault(fake, stopWouldHandOver: true);
            },
            ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.Fault, loadGone: false),
            MiddleMayScroll = 60,
            AlsoSmallest = true
        },
        new("stress-over", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.TimeOver),
            Panel = (_, panel) => RunTest(panel, StressLoad.Cpu, 5, beats: 14),
            AlsoSmallest = true
        },

        // The grey graphics card with its sentence, and the last test below.
        new("stress-card-off-after-a-test", null, null, ["Stress"])
        {
            Stress = () => Told(StressEndReason.TimeOver),
            Panel = (_, panel) => RunTest(panel, StressLoad.Cpu, 5, beats: 14),
            AlsoSmallest = true,
            AlsoScaled = true,
            ShowsStressScaled = true
        },
        new("stress-too-hot-card-on", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.CpuHeat, switchedOff: []),
            Panel = (_, panel) => RunTest(panel, StressLoad.Both, 10, beats: 14),
            AlsoSmallest = true
        },
        new("stress-not-confirmed", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.LoadFault, loadGone: false),
            Panel = (_, panel) => RunTest(panel, StressLoad.Cpu, 5, beats: 16),
            AlsoSmallest = true
        },
        new(
            "stress-no-contact",
            SetDynamic,
            (fake, shell) =>
            {
                RunTest(shell.StressTest, StressLoad.Cpu, 5, beats: 14);
                fake.IsOnline = false;
            },
            ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.NoContact)
        },
        new("stress-refused", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => new StressTest(
                () => new MadeUpStressTest
                {
                    Refusal = new StressRefused(StressRefusal.OnBattery, null, null, null)
                },
                AppVersion.Own.Whole),
            Panel = (_, panel) => TestOf(panel).Start(StressLoad.Cpu, 5),
            AlsoSmallest = true
        },
        new("stress-program-missing", SetDynamic, null, ["Fans", "Stress"])
        {
            Stress = () => new StressTest(
                () => new MadeUpStressTest
                {
                    Refusal = new StressRefused(StressRefusal.ProgramMissing, null, null, null)
                },
                AppVersion.Own.Whole),
            Panel = (_, panel) => TestOf(panel).Start(StressLoad.Cpu, 5),
            AlsoSmallest = true,
            AlsoScaled = true
        },
        new("stress-no-graphics-card-on", null, null, ["Stress"])
        {
            Stress = () => new StressTest(
                () => new MadeUpStressTest
                {
                    NeverHere = [new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff)]
                },
                AppVersion.Own.Whole,
                switchedOff: []),
            Panel = (_, panel) => TestOf(panel).Start(StressLoad.Gpu, 5),
            AlsoSmallest = true
        },
        new(
            "stress-fault-after-fixed",
            SetFixed,
            (fake, shell) =>
            {
                RunTest(shell.StressTest, StressLoad.Cpu, 5, beats: 14);
                SetFault(fake, stopWouldHandOver: true);
            },
            ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.Fault)
        },
        new(
            "stress-emergency",
            SetDynamic,
            (fake, shell) =>
            {
                RunTest(shell.StressTest, StressLoad.Cpu, 5, beats: 14);
                SetEmergency(fake, "EmergencyHandoff", Heat);
                fake.Status = fake.Status with { PerformanceAfterEmergency = fake.PerformanceState };
            },
            ["Fans", "Stress"])
        {
            Stress = () => Told(StressEndReason.Emergency)
        },

        // Five words at the top beside the longest state.
        new("stress-fans-not-known", null, RejectReads, ["Fans", "Stress"])
        {
            Stress = Told,
            Later = TooOld,
            AlsoSmallest = true
        }
    ];

    /// <summary>One that ends only when its time is over, or when it is stopped.</summary>
    private static StressTest Told() => new(() => new MadeUpStressTest(), AppVersion.Own.Whole);

    /// <summary>The same with nothing switched off, for load on the graphics card too.</summary>
    private static StressTest ToldWithCard() => new(
        () => new MadeUpStressTest(),
        AppVersion.Own.Whole,
        switchedOff: []);

    /// <summary>One that ends after five seconds.</summary>
    /// <param name="reason">Why it ends.</param>
    /// <param name="loadGone">False for a load of which nobody can say that it is gone.</param>
    /// <param name="switchedOff">Empty for load on the graphics card too.</param>
    private static StressTest Told(
        string reason,
        bool loadGone = true,
        IReadOnlyList<StressNeverHere>? switchedOff = null) => new(
        () => new MadeUpStressTest
        {
            EndsWith = new StressEnded(reason, 5, 27, 88, 61, 93, loadGone, null),
            EndsAfterSeconds = 5,
            DiesWhenKilled = loadGone
        },
        AppVersion.Own.Whole,
        switchedOff);

    private static StressTest TestOf(CompactControlViewModel panel) =>
        panel.Connection.RunningTest as StressTest ??
            throw new InvalidOperationException("This scenario has no stress test.");

    private static void RunTest(CompactControlViewModel panel, string load, int minutes, int beats) =>
        RunTest(TestOf(panel), load, minutes, beats);

    /// <summary>Starts it and moves it on by half a second with each beat.</summary>
    private static void RunTest(StressTest? test, string load, int minutes, int beats)
    {
        ArgumentNullException.ThrowIfNull(test);
        test.Start(load, minutes);
        for (int beat = 0; beat < beats; beat++)
        {
            test.Beat();
        }
    }

    /// <summary>Eleven minutes, so that after 20 seconds there are still more than ten left.</summary>
    private static void HoldBack(FakeRuntimeUiClient fake, CompactControlViewModel panel) =>
        RunTest(panel, StressLoad.Both, 11, beats: 40);

    /// <summary>
    /// From within the window's queue, as every click comes. Outside of it a command that has to wait would
    /// go on on another thread.
    /// </summary>
    private static void Click(ICommand command) =>
        Dispatcher.CurrentDispatcher.Invoke(() => command.Execute(null));

    /// <summary>
    /// The change waits for the test, and the test for its beats. So waiting for the change alone would
    /// never end.
    /// </summary>
    private static void EndTestFor(CompactControlViewModel panel, AsyncRelayCommand command)
    {
        StressTest test = TestOf(panel);
        while (test.IsRunning)
        {
            test.Beat();
            Pump.UntilIdle();
        }

        WaitFor(command);
    }
}
