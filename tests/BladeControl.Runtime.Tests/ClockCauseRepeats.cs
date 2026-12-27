using System.Diagnostics;
using System.Globalization;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The three tests again and again in one process, each one as it stands. For checking only. In a
/// whole test run they come when everything has run before, and are then much faster than in a new
/// process.
/// </summary>
[TestClass]
public sealed class ClockCauseRepeats
{
    [TestMethod]
    public async Task Repeat()
    {
        if (!int.TryParse(
                Environment.GetEnvironmentVariable("CLOCK_CAUSE_REPEATS"),
                CultureInfo.InvariantCulture,
                out int repeats))
        {
            Assert.Inconclusive("Only for the check of the clock.");
        }

        var tests = new (string Name, int Every, Func<FixedLoopTests, Task> Run)[]
        {
            (nameof(FixedLoopTests.ALoopThatHasNotNoticedTheEndOfFixedIsNotInTheWay), 1,
                test => test.ALoopThatHasNotNoticedTheEndOfFixedIsNotInTheWay("Fixed")),
            (nameof(FixedLoopTests.EveryPressWorksInTurnWithoutWaiting), 1,
                test => test.EveryPressWorksInTurnWithoutWaiting()),

            // Waits 50 ms by itself, so there are fewer of it.
            (nameof(FixedLoopTests.APressDuringTheCycleThatEndsFixedAfterAPauseWorks), 5,
                test => test.APressDuringTheCycleThatEndsFixedAfterAPauseWorks("Fixed"))
        };
        int[] runs = new int[tests.Length];
        int[] failures = new int[tests.Length];
        var messages = new List<string>();
        var watch = Stopwatch.StartNew();
        for (int time = 0; time < repeats && watch.Elapsed < TimeSpan.FromMinutes(45); time++)
        {
            for (int index = 0; index < tests.Length; index++)
            {
                if (time % tests[index].Every != 0)
                {
                    continue;
                }

                runs[index]++;
                try
                {
                    await tests[index].Run(new FixedLoopTests());
                }
                catch (Exception error)
                {
                    failures[index]++;
                    messages.Add($"MESSAGE | {tests[index].Name} | {error.GetType().Name}: " +
                        error.Message.ReplaceLineEndings(" "));
                }
            }
        }

        messages.ForEach(ClockCause.Write);
        for (int index = 0; index < tests.Length; index++)
        {
            ClockCause.Write(
                $"REPEATED | clock={ClockCause.Clock} | test={tests[index].Name} | " +
                $"runs={runs[index]} | failures={failures[index]}");
        }

        ClockCause.WritePassed();
    }
}
