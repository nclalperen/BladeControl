using System.Globalization;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>The one line about the last stress test in the text of Copy diagnostics.</summary>
[TestClass]
public sealed class StressDiagnosticsTests
{
    private const string Heading = "[Stress test]";

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WithoutATestNothingIsThere(bool hasTest)
    {
        using StressBench bench = await StressBench.OpenAsync(hasTest: hasTest);
        string text = bench.Shell.Diagnostics.BuildDiagnosticsText();
        Assert.IsFalse(text.Contains("Stress", StringComparison.OrdinalIgnoreCase), text);
    }

    [TestMethod]
    public async Task EveryStateHasItsLine()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        using StressBench bench = await StressBench.OpenAsync(switchedOff: []);
        try
        {
            // The numbers are the same in every country.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            bench.Test.Start(StressLoad.Cpu, 5);
            AssertLine(bench, "CPU, 5 min. Starting.");

            ScriptedStressChild child = bench.Script.Child;
            child.Say(ScriptedStressChild.Hello());
            child.Say(ScriptedStressChild.State(
                StressPhase.HeldBack, strength: 47, secondsLeft: 192, heldBackBy: StressHeldBy.CpuHeat, cpu: 47));
            AssertLine(bench, "CPU, 5 min. Running: HeldBack at 47 %, 192 s left.");

            child.Say(new StressEnded(
                StressEndReason.CpuHeat, 184, 87, 92.5, 61, 93, true, "Slowest temperature reading: 0.40 s."));
            child.Vanish();
            AssertLine(
                bench,
                "CPU, 5 min. Ended: CpuHeat after 184 s, highest strength 87 %, CPU at most 92.5 °C, " +
                    "GPU at most 61 °C, limit 93 °C, load gone: yes. Slowest temperature reading: 0.40 s.");

            bench.Test.Start(StressLoad.Gpu, 5);
            bench.Script.Child.Say(new StressRefused(
                StressRefusal.ProgramMissing, null, null, "The output ended. Exit code 0xC0000135."));
            bench.Script.Child.Vanish();
            AssertLine(
                bench,
                "GPU, 5 min. Did not start: ProgramMissing. The output ended. Exit code 0xC0000135.");

            child = bench.Script.Run();
            bench.Script.Beat(10);
            AssertLine(bench, "CPU, 5 min. Ended by force, not confirmed gone.");

            // A number that nobody knows is left out.
            child.Vanish();
            AssertLine(
                bench,
                "CPU, 5 min. Ended: ProcessLost after 108 s, highest strength 40 %, load gone: yes. " +
                    "No line for 3 seconds.");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    /// <summary>The copy is meant for a public page.</summary>
    [TestMethod]
    public void TheLineNamesNobody()
    {
        var script = new StressScript(() => new ScriptedStressChild
        {
            Begins = false,
            WhyGone = "C:\\Users\\ann\\BladeControl could not be opened.\r\nTry again."
        });
        script.Test.Start(StressLoad.Cpu, 5);
        using var connection = new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        var diagnostics = new DiagnosticsViewModel(
            connection,
            CancellationToken.None,
            appVersion: new AppVersion("0.2.0"),
            publicText: new PublicText(@"C:\Users\ann", ["ANN-PC"], "ANN-PC", "ann"),
            stressTest: () => StressTestWords.ForDiagnostics(script.Test));
        AssertLine(
            diagnostics,
            @"CPU, 5 min. Did not start: ProgramMissing. [user's folder]\BladeControl could not be opened. Try again.");
    }

    private static void AssertLine(StressBench bench, string line) =>
        AssertLine(bench.Shell.Diagnostics, line);

    /// <summary>One line below its heading, after the groups and before the events.</summary>
    private static void AssertLine(DiagnosticsViewModel diagnostics, string line)
    {
        string[] lines = diagnostics.BuildDiagnosticsText().Split(Environment.NewLine);
        int at = Array.IndexOf(lines, Heading);
        Assert.IsTrue(at > 0, "There is no heading.");
        Assert.AreEqual(string.Empty, lines[at - 1]);
        Assert.AreEqual($"  {line}", lines[at + 1]);
        Assert.AreEqual(string.Empty, lines[at + 2]);
        StringAssert.StartsWith(lines[at + 3], "[Runtime events]");
    }
}
