using System.Globalization;
using BladeControl.Stress;

namespace BladeControl.Cli;

/// <summary>What <c>stress</c> says. The app uses the same sentences.</summary>
internal static class StressTexts
{
    /// <summary>
    /// For load on the graphics card. The registry says what Windows does with a card that hangs,
    /// but not whether Windows has been restarted since that was changed.
    /// </summary>
    internal const string RestartAfterTdrLevel =
        "After a change of TdrLevel, restart Windows first. BladeControl can't see whether that " +
        "has happened.";

    private const string RestartWindows = "restart Windows. Choose Restart, not Shut down.";

    internal static string Title(StressRequest request) =>
        $"Stress test: {Name(request.Load)}, {Minutes(request.Duration)}, " +
        $"load up to {request.Strength} %. Ctrl+C stops it.";

    internal static string Describe(StressMarks marks)
    {
        string who = marks.Fans switch
        {
            StressFans.Dynamic => "Dynamic",
            StressFans.Fixed => "Fixed",
            _ => "The laptop"
        };
        return
            $"{who} controls the fans. Holds back at " +
            $"CPU {Degrees(marks.CpuHoldsBackFrom)}, GPU {Degrees(marks.GpuHoldsBackFrom)}. Stops at " +
            $"CPU {Degrees(marks.CpuStopsAt)}, GPU {Degrees(marks.GpuStopsAt)}.";
    }

    internal static string Heading(bool dryRun) => dryRun
        ? "  time            load    CPU    GPU"
        : "  time   load    CPU    GPU";

    internal static string Line(TimeSpan ran, StressState state, bool dryRun)
    {
        string load = dryRun ? $"would be {state.Strength,3} %" : $"{state.Strength,3} %";
        string time = string.Create(
            CultureInfo.InvariantCulture, $"{(int)ran.TotalMinutes}:{ran.Seconds:00}");
        string line =
            $"{time,6}  {load}  {Number(state.CpuCelsius),5}  {Number(state.GpuCelsius),5}";
        return state.Phase switch
        {
            StressPhase.Climbing => $"{line}  still climbing",
            StressPhase.HeldBack => $"{line}  held back, because {Because(state.HeldBackBy)}",
            _ => line
        };
    }

    /// <summary>
    /// For a dry run with the graphics card: why the same test with load would not start, or null.
    /// </summary>
    internal static string? WhyNotForReal(StressRequest request, StressHello hello) =>
        request.Load != StressLoadKind.Cpu &&
        hello.NeverHere.FirstOrDefault(never => never.Load == StressLoadKind.Gpu) is { } gpu
            ? $"A real test would be refused: {Describe(new StressRefused(gpu.Reason))}"
            : null;

    /// <summary>Why it did not start, and what to do about it.</summary>
    internal static string Describe(StressRefused refused) => refused.Reason switch
    {
        StressRefusal.ServiceMissing =>
            "Not connected to the BladeControl service. " +
            "The test needs it to watch the temperatures.",
        StressRefusal.ServiceTooOld =>
            "The service is another version. Restart Windows. " +
            "If this stays, install BladeControl again.",
        StressRefusal.Emergency =>
            $"Fan control is locked after an emergency. To unlock it, {RestartWindows}",
        StressRefusal.Fault =>
            "Fan control has a fault. Try: BladeControl.Cli runtime stop-thermal. " +
            $"If that does not help, {RestartWindows}",
        StressRefusal.Busy => "Dynamic is starting or stopping. Try again in a moment.",
        StressRefusal.FixedUnwatched =>
            "BladeControl can't confirm who controls the fans. Choose Firmware first.",
        StressRefusal.NoReadings => "The temperatures can't be read right now.",
        StressRefusal.CpuTooWarm => TooWarm("CPU", refused),
        StressRefusal.GpuTooWarm => TooWarm("GPU", refused),
        StressRefusal.OnBattery => "Plug the laptop in first.",
        StressRefusal.AlreadyRunning => "A stress test is already running.",
        StressRefusal.NoSuitableProcessor => "BladeControl can't put load on this processor.",
        StressRefusal.NoSuitableGraphicsCard =>
            "BladeControl can't put load on this graphics card.",
        StressRefusal.ProgramMissing or StressRefusal.OtherVersion =>
            "The program for the test is missing, did not start, or is another version. " +
            "Install BladeControl again.",
        StressRefusal.CpuBoost =>
            "The test does not run with CPU Boost. Apply another CPU level first.",
        StressRefusal.GraphicsLoadOff => GraphicsLoadSwitch.WhyOff,
        StressRefusal.GraphicsRescueOff =>
            "BladeControl puts no load on the graphics card here, because it is not sure that " +
            "Windows would free the card if it hangs.",
        StressRefusal.Sleep => "The laptop was interrupted, for example by a sleep. Try again.",
        StressRefusal.Locked =>
            "Windows is locked, or another user is at the screen. The test needs you there.",
        _ => $"The test did not start ({refused.Reason})."
    };

    /// <summary>How it ended, one sentence or two.</summary>
    /// <param name="ended">What the child said.</param>
    /// <param name="request">What was asked for.</param>
    /// <param name="dryRun">Whether there was no load at all.</param>
    /// <param name="fans">Who had the fans at the start, or null when that is not known.</param>
    /// <param name="isGone">Whether Windows confirmed that the process with the load is gone.</param>
    internal static IEnumerable<string> Describe(
        StressEnded ended,
        StressRequest request,
        bool dryRun,
        StressFans? fans,
        bool isGone)
    {
        if (Why(ended, request, fans) is { } why)
        {
            yield return why;
        }
        else if (dryRun)
        {
            yield return "The test ended because of an error.";
        }
        else if (isGone)
        {
            yield return "The test ended because of an error. There is no load any more.";
        }

        if (!isGone && !dryRun)
        {
            yield return
                "BladeControl can't confirm that the load has stopped. " +
                "Save your work and restart Windows.";
        }
    }

    /// <summary>What the load was at the end, or null when a test ended before its first word.</summary>
    /// <param name="lastStrength">The last strength before the end, or null.</param>
    /// <param name="dryRun">Whether there was no load at all.</param>
    internal static string? LoadAtTheEnd(int? lastStrength, bool dryRun) => (dryRun, lastStrength) switch
    {
        (true, { } strength) => $"Dry run: there was no load. At the end it would be {strength} %.",
        (true, null) => "Dry run: there was no load.",
        (false, { } strength) => $"Load at the end: {strength} %.",
        _ => null
    };

    /// <summary>Null when it was an error of the test itself.</summary>
    private static string? Why(StressEnded ended, StressRequest request, StressFans? fans) =>
        ended.Reason switch
        {
            StressEndReason.TimeOver =>
                $"The test ran for {Minutes(request.Duration)}.{Warmest(ended)}",
            StressEndReason.StoppedByUser => $"You stopped the test.{Warmest(ended)}",
            StressEndReason.CpuHeat => TooHot("CPU", ended.CpuHighest),
            StressEndReason.GpuHeat => TooHot("GPU", ended.GpuHighest),
            StressEndReason.Emergency => "The test was stopped by an emergency.",
            StressEndReason.Fault => "The test was stopped by a fault.",
            StressEndReason.FanControlEnded => Stopped(fans switch
            {
                StressFans.Dynamic => "Dynamic ended",
                StressFans.Fixed => "Fixed ended",
                _ => "Dynamic or Fixed ended"
            }),
            StressEndReason.ModeChanged => Stopped("the performance or the cooling was changed"),
            StressEndReason.NoContact => Stopped("the BladeControl service did not answer"),
            StressEndReason.NoReadings => Stopped("there were no new temperatures"),
            StressEndReason.SlowReadings => Stopped("reading the temperatures took too long"),
            StressEndReason.OnBattery => Stopped("the laptop switched to battery"),
            StressEndReason.Sleep =>
                Stopped("BladeControl was interrupted, for example by a sleep"),
            StressEndReason.Locked => Stopped("Windows was locked or the user was switched"),
            StressEndReason.SignOut => Stopped("Windows signed you out or was shut down"),
            StressEndReason.OwnerSilent => Stopped("BladeControl did not respond for a moment"),
            StressEndReason.Hidden => Stopped("no BladeControl window was on the screen"),
            StressEndReason.LoadFault => Stopped(request.Load switch
            {
                StressLoadKind.Cpu => "the load on the processor reported an error",
                StressLoadKind.Gpu => "the graphics card reported an error",
                _ => "the load reported an error"
            }),
            _ => null
        };

    private static string Stopped(string because) => $"The test was stopped, because {because}.";

    private static string TooHot(string chip, double? celsius) =>
        $"Too hot to go on: {chip} {Degrees(celsius)}. The test was stopped.";

    private static string TooWarm(string chip, StressRefused refused) =>
        $"Too warm to start: {chip} {Degrees(refused.Celsius)}, " +
        $"works below {Degrees(refused.BelowCelsius)}.";

    private static string Warmest(StressEnded ended) =>
        ended.CpuHighest is null && ended.GpuHighest is null
            ? string.Empty
            : $" Warmest: CPU {Degrees(ended.CpuHighest)}, GPU {Degrees(ended.GpuHighest)}.";

    private static string Because(StressHeldBackBy? by) => by switch
    {
        StressHeldBackBy.CpuHeat => "the CPU is hot",
        StressHeldBackBy.GpuHeat => "the GPU is hot",
        _ => "reading the temperatures is slow"
    };

    private static string Name(StressLoadKind load) => load switch
    {
        StressLoadKind.Cpu => "CPU",
        StressLoadKind.Gpu => "GPU",
        _ => "CPU and GPU"
    };

    private static string Minutes(TimeSpan duration) =>
        duration.TotalMinutes == 1 ? "1 minute" : $"{(int)duration.TotalMinutes} minutes";

    private static string Degrees(double? celsius) => $"{Number(celsius)} °C";

    private static string Number(double? celsius) =>
        celsius?.ToString("0", CultureInfo.InvariantCulture) ?? "-";
}
