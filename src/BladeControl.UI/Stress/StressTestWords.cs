using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Stress;

/// <summary>Every sentence about the stress test, in one place.</summary>
/// <remarks>
/// The child says fixed words, and may know more of them than this app. Such a word gets a sentence that
/// is true for all of them, and never an empty text.
/// </remarks>
public static class StressTestWords
{
    /// <summary>The process was ended by force, and nobody confirmed that it is gone.</summary>
    public const string CannotConfirm =
        "BladeControl can't confirm that the load has stopped. Save your work and restart Windows.";

    public const string Starting = "Starting the test.";

    public const string Stopping = "Stopping the test.";

    private const string TestRuns = "The test is running. Stop it with Stop test in the panel.";

    private const string StillEnding = "The last test is still ending.";

    private const string NothingStarted = "The test did not start";

    private const string Connecting = "Connecting to the BladeControl service.";

    private const string NotConnected =
        "Not connected to the BladeControl service. The test needs it to watch the temperatures.";

    private const string Silent = "The service does not answer right now.";

    private const string TooOld =
        "The service is another version. Restart Windows. If this stays, install BladeControl again.";

    private const string ReadingFans = "Reading who controls the fans.";

    private const string FansNotKnown =
        "BladeControl can't confirm who controls the fans. Choose Firmware first.";

    private const string CpuBoost =
        "The test does not run with CPU Boost. Apply another CPU level first.";

    private const string CannotStart = "The test can't start right now.";

    /// <summary>Behind the reason why the graphics card is grey, and nowhere else.</summary>
    private const string AfterAChangeOfTheRescue =
        "After a change of the Windows setting TdrLevel, restart Windows before you test.";

    public static string LoadName(string load) => load switch
    {
        StressLoad.Cpu => "CPU",
        StressLoad.Gpu => "GPU",
        _ => "CPU and GPU"
    };

    // --- While it runs ------------------------------------------------------------------------

    /// <param name="load">One of <see cref="StressLoad"/>.</param>
    /// <param name="state">Null while there is no time left to name: it starts or stops.</param>
    public static string Title(string load, StressState? state)
    {
        string title = $"Stress test, {LoadName(load)}";
        if (state is null)
        {
            return title;
        }

        int seconds = Math.Max(0, state.SecondsLeft);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{title}: {seconds / 60}:{seconds % 60:00} left");
    }

    public static string Detail(StressState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string at = $"At {ShownStrength(state)} %";
        return state.Phase switch
        {
            StressPhase.Climbing => $"{at}, still climbing.",
            StressPhase.Holding => "At full strength.",
            StressPhase.Stopping => Stopping,
            StressPhase.HeldBack => HeldBackBecause(state) is { } cause
                ? $"{at}. Held back, because {cause}."
                : $"{at}. Held back for now.",
            _ => $"{at}."
        };
    }

    /// <summary>What a screen reader says once the load has begun.</summary>
    public static string Started(string load, int minutes) =>
        $"Stress test started: {LoadName(load)}, {minutes} minutes.";

    /// <summary>What a screen reader says the first time a test is held back.</summary>
    public static string HeldBack(StressState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return HeldBackBecause(state) is { } cause
            ? $"Stress test held back, because {cause}."
            : "Stress test held back.";
    }

    private static string? HeldBackBecause(StressState state) => state.HeldBackBy switch
    {
        StressHeldBy.CpuHeat => "the CPU is hot",
        StressHeldBy.GpuHeat => "the GPU is hot",
        StressHeldBy.SlowReading => "readings are slow",
        _ => null
    };

    /// <summary>That of the chip which is named, else the lower of the two.</summary>
    private static int ShownStrength(StressState state) =>
        (state.Phase == StressPhase.HeldBack ? state.HeldBackBy : null) switch
        {
            StressHeldBy.CpuHeat => state.CpuStrength,
            StressHeldBy.GpuHeat => state.GpuStrength,
            _ when state is { CpuStrength: { } cpu, GpuStrength: { } gpu } => Math.Min(cpu, gpu),
            _ => null
        } ?? state.Strength;

    // --- How it ended -------------------------------------------------------------------------

    public static string Ended(StressTestEnd end)
    {
        ArgumentNullException.ThrowIfNull(end);
        StressEnded message = end.Message;
        return message.Reason switch
        {
            StressEndReason.TimeOver => $"The test ran for {end.Minutes} minutes.{Warmest(message)}",
            StressEndReason.StoppedByUser => $"You stopped the test.{Warmest(message)}",
            StressEndReason.ModeChanged =>
                "The test was stopped for a change of the performance or the cooling.",
            StressEndReason.FanControlEnded =>
                $"The test was stopped, because {end.FanControl ?? "fan control"} ended.",
            StressEndReason.CpuHeat => TooHot("CPU", message.LimitCelsius),
            StressEndReason.GpuHeat => TooHot("GPU", message.LimitCelsius),
            StressEndReason.Emergency => "The test was stopped by an emergency.",
            StressEndReason.Fault => "The test was stopped by a fault.",
            StressEndReason.NoContact =>
                "The test was stopped, because the BladeControl service did not answer.",
            StressEndReason.NoReadings =>
                "The test was stopped, because there were no new temperatures.",
            StressEndReason.SlowReadings =>
                "The test was stopped, because reading the temperatures took too long.",
            StressEndReason.OnBattery =>
                "The test was stopped, because the laptop switched to battery.",
            StressEndReason.Sleep =>
                "The test was stopped, because BladeControl was interrupted, for example by a sleep.",
            StressEndReason.Locked =>
                "The test was stopped, because Windows was locked or the user was switched.",
            StressEndReason.SignOut =>
                "The test was stopped, because you signed out of Windows.",
            StressEndReason.OwnerSilent =>
                "The test was stopped, because BladeControl did not respond for a moment.",
            StressEndReason.Hidden =>
                "The test was stopped, because no BladeControl window was on the screen.",
            StressEndReason.LoadFault =>
                "The load reported an error, so the test was stopped. There is no load any more.",
            _ => "The test ended because of an error. There is no load any more."
        };
    }

    public static StatusTone ToneOf(StressTestEnd end)
    {
        ArgumentNullException.ThrowIfNull(end);
        return end.Message.Reason switch
        {
            StressEndReason.TimeOver or
                StressEndReason.StoppedByUser or
                StressEndReason.ModeChanged or
                StressEndReason.FanControlEnded or
                StressEndReason.Emergency or
                StressEndReason.Fault => StatusTone.Neutral,
            { } reason when SaysThereIsNoLoad(reason) => StatusTone.Danger,
            _ => StatusTone.Warning
        };
    }

    /// <summary>
    /// The sentence of this end promises that there is no load any more. So it is said only once the
    /// process is gone. Every word that this app does not know is one of them.
    /// </summary>
    public static bool SaysThereIsNoLoad(string reason) => reason is not (
        StressEndReason.TimeOver or
        StressEndReason.StoppedByUser or
        StressEndReason.CpuHeat or
        StressEndReason.GpuHeat or
        StressEndReason.Emergency or
        StressEndReason.Fault or
        StressEndReason.FanControlEnded or
        StressEndReason.ModeChanged or
        StressEndReason.NoContact or
        StressEndReason.NoReadings or
        StressEndReason.SlowReadings or
        StressEndReason.OnBattery or
        StressEndReason.Sleep or
        StressEndReason.Locked or
        StressEndReason.SignOut or
        StressEndReason.OwnerSilent or
        StressEndReason.Hidden);

    private static string TooHot(string chip, double? limit) => limit is { } celsius
        ? $"Too hot to go on: {chip} {Degrees(celsius)}. The test was stopped."
        : "Too hot to go on. The test was stopped.";

    private static string Warmest(StressEnded message)
    {
        string chips = string.Join(", ", new[]
        {
            message.CpuHighest is { } cpu ? $"CPU {Degrees(cpu)}" : null,
            message.GpuHighest is { } gpu ? $"GPU {Degrees(gpu)}" : null
        }.OfType<string>());
        return chips.Length == 0 ? string.Empty : $" Warmest: {chips}.";
    }

    // --- Why it does not start ----------------------------------------------------------------

    /// <summary>What a screen reader says of a press after which nothing started.</summary>
    /// <remarks>Some sentences begin with these words themselves.</remarks>
    public static string DidNotStart(string sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        return sentence.StartsWith(NothingStarted, StringComparison.Ordinal)
            ? sentence
            : $"{NothingStarted}. {sentence}";
    }

    /// <summary>The sentence for what the child, or the app in its place, said after the press.</summary>
    /// <param name="refused">What was said.</param>
    /// <param name="connection">Has the words for an emergency, a fault and a service that is busy.</param>
    public static string WhyNot(StressRefused refused, RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(refused);
        ArgumentNullException.ThrowIfNull(connection);
        return refused.Reason switch
        {
            // The app has its answers, so the service was only too slow for the program of the test.
            StressRefusal.ServiceMissing => connection.IsOnline ? Silent : NotConnected,
            StressRefusal.ServiceTooOld => TooOld,
            StressRefusal.Emergency or StressRefusal.Fault or StressRefusal.Busy =>
                WhyBusy(connection) ?? CannotStart,
            StressRefusal.FixedUnwatched => FansNotKnown,
            StressRefusal.NoReadings => "BladeControl can't read the temperatures right now.",
            StressRefusal.CpuBoost => CpuBoost,
            StressRefusal.CpuTooWarm => TooWarm("CPU", refused),
            StressRefusal.GpuTooWarm => TooWarm("GPU", refused),
            StressRefusal.OnBattery => "Plug the laptop in first.",
            StressRefusal.AlreadyRunning => "A stress test is already running.",
            StressRefusal.NoSuitableProcessor => "BladeControl can't put load on this processor.",
            StressRefusal.NoSuitableGraphicsCard =>
                "BladeControl can't put load on this graphics card.",
            StressRefusal.GraphicsRescueOff =>
                "BladeControl puts no load on the graphics card here, because it is not sure that " +
                    "Windows would free the card if it hangs.",
            StressRefusal.GraphicsLoadOff =>
                "Load on the graphics card is switched off in this version.",
            StressRefusal.ProgramMissing or StressRefusal.OtherVersion =>
                "The program for the test is missing, did not start, or is another version. " +
                    "Install BladeControl again.",
            StressRefusal.Sleep =>
                "The test did not start, because BladeControl was interrupted, for example by a sleep.",
            StressRefusal.Locked =>
                "The test did not start, because Windows was locked or the user was switched.",
            _ => CannotStart
        };
    }

    /// <summary>
    /// The same for the place on the sheet, where the choices are that can be grey. Beside a load nothing
    /// there asks for a restart of Windows; a refused test has none.
    /// </summary>
    public static string WhyNotInPlace(StressTest test, StressRefused refused, RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(test);
        string sentence = WhyNot(refused, connection);
        bool mayHaveLoad = test.CannotConfirm || (test.IsRunning && test.Refusal is null);
        return refused.Reason == StressRefusal.GraphicsRescueOff &&
            !mayHaveLoad &&
            test.NeverHere.Any(never => never.Reason == StressRefusal.GraphicsRescueOff)
            ? $"{sentence} {AfterAChangeOfTheRescue}"
            : sentence;
    }

    /// <summary>
    /// What is known to keep a test from starting before anyone presses, or null. The first that fits.
    /// </summary>
    /// <param name="test">The one test of the app.</param>
    /// <param name="connection">What is known of the service and the laptop.</param>
    /// <param name="load">What is to be tested. One of <see cref="StressLoad"/>.</param>
    public static string? WhyLocked(StressTest test, RuntimeConnection connection, string load)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(connection);
        return test.CannotConfirm ? CannotConfirm
            : test.IsRunning ? test.End is null && test.Refusal is null ? TestRuns : StillEnding
            : !connection.IsOnline
                ? connection.IsStillConnecting || connection.IsAwaitingRuntimeStartup
                    ? Connecting
                    : NotConnected
            : !connection.ServiceAnswers ? Silent
            : !connection.CanWatchFixed ? TooOld
            : WhyBusy(connection) ??
                WhyFansNotKnown(connection) ??
                WhyNoReadings(connection, load) ??
                (load != StressLoad.Gpu && IsCpuBoostOn(connection) ? CpuBoost : null) ??
                WhyNeverHere(test, connection, load);
    }

    /// <summary>
    /// Why this can never run here, or null. Both together need each of them. The first reason is said, and
    /// that is what this version has switched off, whatever a child says of the laptop.
    /// </summary>
    public static string? WhyNeverHere(StressTest test, RuntimeConnection connection, string load)
    {
        ArgumentNullException.ThrowIfNull(test);
        return test.NeverHere.FirstOrDefault(never =>
            never.Load == load || load == StressLoad.Both) is { } found
            ? WhyNotInPlace(test, new StressRefused(found.Reason, null, null, null), connection)
            : null;
    }

    /// <summary>The words that lock the fans too. That Dynamic runs is no reason here.</summary>
    private static string? WhyBusy(RuntimeConnection connection) =>
        connection.RuntimeStateName is "Running" ? null : connection.StaticProfileBlockedReason;

    private static string? WhyFansNotKnown(RuntimeConnection connection) =>
        InUse.Cooling(connection) is not null &&
        (!connection.MayFixedBeOn || connection.IsFixedWatched) ? null
        : connection.IsReadingFans ? ReadingFans
        : FansNotKnown;

    private static string? WhyNoReadings(RuntimeConnection connection, string load)
    {
        ThermalTelemetrySampleDto? now = connection.IsTelemetryStale ? null : connection.Telemetry;
        return load != StressLoad.Gpu && TakeoverLine.ValueOf(now?.CpuPackageTemperatureCelsius) is null
            ? MissingForDynamic.NoProcessorTemperature.Sentence
            : load != StressLoad.Cpu && TakeoverLine.ValueOf(now?.GpuTemperatureCelsius) is null
                ? MissingForDynamic.NoGraphicsCardTemperature.Sentence
                : null;
    }

    private static bool IsCpuBoostOn(RuntimeConnection connection) =>
        InUse.Performance(connection) is { Mode.Zone1PerformanceMode: "Custom", CpuLevel: "Boost" };

    private static string TooWarm(string chip, StressRefused refused) =>
        refused is { Celsius: { } celsius, BelowCelsius: { } below }
            ? $"Too warm to start: {chip} {Degrees(celsius)}, works below {Degrees(below)}."
            : "Too warm to start. Wait until the laptop is cooler.";

    // --- For Copy diagnostics -----------------------------------------------------------------

    /// <summary>
    /// One line about the last test since the app was opened, or null without one. It has the fixed words
    /// of the messages and not the sentences.
    /// </summary>
    public static string? ForDiagnostics(StressTest? test)
    {
        if (test is null)
        {
            return null;
        }

        string? story = test.CannotConfirm ? "Ended by force, not confirmed gone."
            : test.End is { } end ? Story(end.Message)
            : test.Refusal is { } refusal ? $"Did not start: {refusal.Reason}.{Behind(refusal.Detail)}"
            : test.State is { } state ? Story(state, test.IsStopping ? StressPhase.Stopping : state.Phase)
            : test.IsStopping ? "Stopping."
            : test.IsRunning ? "Starting."
            : null;
        return story is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{LoadName(test.Load)}, {test.Minutes} min. {story}");
    }

    private static string Story(StressState state, string phase) => string.Create(
        CultureInfo.InvariantCulture,
        $"Running: {phase} at {ShownStrength(state)} %, {state.SecondsLeft} s left.");

    private static string Story(StressEnded ended)
    {
        string numbers = string.Join(", ", new[]
        {
            string.Create(CultureInfo.InvariantCulture, $"{ended.Reason} after {ended.SecondsRun} s"),
            string.Create(CultureInfo.InvariantCulture, $"highest strength {ended.HighestStrength} %"),
            Number("CPU at most", ended.CpuHighest),
            Number("GPU at most", ended.GpuHighest),
            Number("limit", ended.LimitCelsius),

            // By now the process is gone, and the load with it.
            ended.LoadGone ? "load gone: yes" : "load gone: only with its process"
        }.OfType<string>());
        return $"Ended: {numbers}.{Behind(ended.Detail)}";

        static string? Number(string name, double? celsius) => celsius is { } number
            ? string.Create(CultureInfo.InvariantCulture, $"{name} {number:0.#} °C")
            : null;
    }

    /// <summary>On the same line, whatever it has inside.</summary>
    private static string Behind(string? detail)
    {
        string words = string.Join(' ', (detail ?? string.Empty).Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return words.Length == 0 ? string.Empty : $" {words}";
    }

    /// <summary>Whole degrees. A line must not end between a number and its unit.</summary>
    private static string Degrees(double celsius) =>
        $"{celsius.ToString("0", CultureInfo.CurrentCulture)}\u00A0°C";
}
