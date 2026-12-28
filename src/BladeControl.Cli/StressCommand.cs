using System.Globalization;
using BladeControl.Stress;

namespace BladeControl.Cli;

/// <summary>
/// <c>stress</c>: orders one test from a child process, shows how it stands, and says how it ended.
/// </summary>
/// <param name="start">Starts the child process, or a stand-in for it.</param>
/// <param name="readMarks">Asks the service for the limits, or returns null.</param>
/// <param name="isStopAsked">Whether Ctrl+C was pressed.</param>
/// <param name="clock">Only its running clock is used.</param>
/// <param name="wait">Lets time pass. A test moves its clock here.</param>
/// <param name="output">Where the test is shown.</param>
/// <param name="error">Where a refusal and an early end are told.</param>
internal sealed class StressCommand(
    Func<IStressRun> start,
    Func<StressMarks?> readMarks,
    Func<bool> isStopAsked,
    TimeProvider clock,
    Action<TimeSpan> wait,
    TextWriter output,
    TextWriter error)
{
    internal const string Usage =
        "BladeControl.Cli stress cpu [--minutes 1-15] [--load 10-100] [--dry-run]";

    internal const int RanToItsEnd = 0;
    internal const int NotStartedOrFailed = 1;
    internal const int WrongUsage = 2;
    internal const int StoppedByARule = 3;

    internal static readonly TimeSpan BetweenLines = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan BetweenBeats = TimeSpan.FromMilliseconds(500);

    /// <summary>Only a test of what lies behind it says something else.</summary>
    internal bool GraphicsLoadIsOff { get; init; } = GraphicsLoadSwitch.IsOff;

    internal int Run(string[] args)
    {
        if (args.Any(IsHelp))
        {
            PrintHelp();
            return RanToItsEnd;
        }

        if (!TryParse(args, out StressRequest? request, out bool dryRun, out string? wrong))
        {
            error.WriteLine(wrong);
            error.WriteLine($"Expected: {Usage}");
            return WrongUsage;
        }

        if (GraphicsLoadIsOff && request!.Load != StressLoadKind.Cpu)
        {
            error.WriteLine(StressTexts.Describe(new StressRefused(StressRefusal.GraphicsLoadOff)));
            return NotStartedOrFailed;
        }

        output.WriteLine(StressTexts.Title(request!));
        if (dryRun)
        {
            output.WriteLine("Dry run: everything is checked and watched, but there is no load.");
        }

        StressMarks? marks = readMarks();
        if (marks is not null)
        {
            output.WriteLine(StressTexts.Describe(marks));
        }

        // Pressed while the service was asked. There is no child yet.
        if (isStopAsked())
        {
            output.WriteLine("Nothing was started.");
            return RanToItsEnd;
        }

        using IStressRun run = start();
        (StressOutcome? outcome, int? lastStrength) = Stay(run, request!, dryRun);
        if (outcome is null)
        {
            output.WriteLine("Nothing was started.");
            return RanToItsEnd;
        }

        return Tell(outcome, request!, dryRun, marks, lastStrength);
    }

    /// <summary>Stays with the child until its end. Nothing comes of it when it got no order.</summary>
    private (StressOutcome? Outcome, int? LastStrength) Stay(
        IStressRun run,
        StressRequest request,
        bool dryRun)
    {
        long? orderedAt = null;
        long beatAt = clock.GetTimestamp();
        bool isStopped = false;
        bool saysRestart = request.Load != StressLoadKind.Cpu;
        int lines = 0;
        int? lastStrength = null;
        while (!run.Result.IsCompleted)
        {
            if (isStopAsked() && !isStopped)
            {
                if (orderedAt is null)
                {
                    return (null, null);
                }

                isStopped = true;
                run.Stop(StressStopRequest.User);
            }

            if (orderedAt is null && run.Hello is { IsCompletedSuccessfully: true, Result: not null })
            {
                orderedAt = clock.GetTimestamp();
                beatAt = orderedAt.Value;
                run.Go(request, dryRun);
                run.Beat();
                if (dryRun && StressTexts.WhyNotForReal(request, run.Hello.Result) is { } whyNot)
                {
                    output.WriteLine(whyNot);
                    saysRestart = false;
                }
            }

            if (clock.GetElapsedTime(beatAt) >= BetweenBeats)
            {
                beatAt = clock.GetTimestamp();
                run.Beat();
            }

            // The first word about a running test: it was not refused.
            if (saysRestart && orderedAt is not null && run.Latest is not null)
            {
                saysRestart = false;
                output.WriteLine(StressTexts.RestartAfterTdrLevel);
            }

            if (orderedAt is { } since && run.Latest is { Phase: not StressPhase.Stopping } state)
            {
                lastStrength = state.Strength;
                TimeSpan ran = clock.GetElapsedTime(since);
                if (ran >= BetweenLines * (lines + 1))
                {
                    if (lines == 0)
                    {
                        output.WriteLine(StressTexts.Heading(dryRun));
                    }

                    // After a pause the missed ones are not made up for.
                    lines = (int)(ran / BetweenLines);
                    output.WriteLine(StressTexts.Line(ran, state, dryRun));
                }
            }

            wait(BetweenLooks);
        }

        return (run.Result.Result, lastStrength);
    }

    private int Tell(
        StressOutcome outcome,
        StressRequest request,
        bool dryRun,
        StressMarks? marks,
        int? lastStrength)
    {
        if (outcome.Refused is { } refused)
        {
            error.WriteLine(StressTexts.Describe(refused));
            WriteDetail(error, refused.Detail);
            return NotStartedOrFailed;
        }

        StressEnded ended = outcome.Ended!;
        int exitCode = ended.Reason switch
        {
            _ when !outcome.IsGone => NotStartedOrFailed,
            StressEndReason.TimeOver or StressEndReason.StoppedByUser => RanToItsEnd,

            // The test itself failed. The rest is a rule that did its work.
            StressEndReason.LoadFault or StressEndReason.GuardLate or StressEndReason.LoadStuck or
                StressEndReason.ProcessLost or StressEndReason.BadOrder => NotStartedOrFailed,
            _ => StoppedByARule
        };
        TextWriter writer = exitCode == RanToItsEnd ? output : error;
        foreach (string line in StressTexts.Describe(
            ended, request, dryRun, marks?.Fans, outcome.IsGone))
        {
            writer.WriteLine(line);
        }

        if (StressTexts.LoadAtTheEnd(lastStrength, dryRun) is { } load)
        {
            writer.WriteLine(load);
        }

        WriteDetail(writer, ended.Detail);
        return exitCode;
    }

    private static void WriteDetail(TextWriter writer, string? detail)
    {
        if (!string.IsNullOrWhiteSpace(detail))
        {
            writer.WriteLine(detail);
        }
    }

    private void PrintHelp()
    {
        output.WriteLine(Usage);
        output.WriteLine();
        output.WriteLine("  Puts load on the processor, so you can see what the fans do. Needs the");
        output.WriteLine("  running service and mains power. Starts gently, holds back when it gets hot,");
        output.WriteLine("  and stops by itself. Ctrl+C stops it at once. It changes no fan speed and no");
        output.WriteLine($"  mode. {GraphicsLoadSwitch.WhyOff}");
        output.WriteLine();
        output.WriteLine("  --minutes N   how long, 5 without it");
        output.WriteLine("  --load N      never more than N percent, 100 without it");
        output.WriteLine("  --dry-run     checks and watches everything, but makes no load");
        output.WriteLine();
        output.WriteLine("  It also stops when Windows is locked, when the laptop sleeps or runs on");
        output.WriteLine("  battery, when the mode or the cooling is changed, and when this window closes.");
        output.WriteLine();
        output.WriteLine("  Exit codes: 0 it ran its whole time or you stopped it, 1 it did not start or");
        output.WriteLine("  failed, 2 wrong usage, 3 it started and a rule stopped it early.");
    }

    private static bool IsHelp(string argument) =>
        argument.ToUpperInvariant() is "--HELP" or "-H" or "HELP";

    private static bool TryParse(
        string[] args,
        out StressRequest? request,
        out bool dryRun,
        out string? wrong)
    {
        request = null;
        dryRun = false;
        wrong = null;
        StressLoadKind? load = null;
        int? minutes = null;
        int? strength = null;
        for (int index = 0; index < args.Length; index++)
        {
            switch (args[index].ToLowerInvariant())
            {
                case "cpu" when load is null:
                    load = StressLoadKind.Cpu;
                    break;
                case "gpu" when load is null:
                    load = StressLoadKind.Gpu;
                    break;
                case "both" when load is null:
                    load = StressLoadKind.Both;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--minutes" when minutes is null:
                    minutes = NumberAt(args, ++index, 1, 15);
                    if (minutes is null)
                    {
                        wrong = "--minutes needs a whole number from 1 to 15.";
                        return false;
                    }

                    break;
                case "--load" when strength is null:
                    strength = NumberAt(args, ++index, StressRequest.LowestStrength, 100);
                    if (strength is null)
                    {
                        wrong = "--load needs a whole number from 10 to 100.";
                        return false;
                    }

                    break;
                default:
                    wrong = $"Not understood here: {args[index]}";
                    return false;
            }
        }

        if (load is null)
        {
            wrong = "What to put load on is missing: cpu.";
            return false;
        }

        request = new StressRequest(load.Value, TimeSpan.FromMinutes(minutes ?? 5), strength ?? 100);
        return true;
    }

    private static int? NumberAt(string[] args, int index, int least, int most) =>
        index < args.Length &&
        int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number >= least &&
        number <= most
            ? number
            : null;
}
