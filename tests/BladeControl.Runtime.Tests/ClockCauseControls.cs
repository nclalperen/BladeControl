using static BladeControl.Runtime.Tests.FixedLoopTests;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Whether the record finds what it is there to find. For checking only. They run by themselves
/// and never count among the failures.
/// </summary>
[TestClass]
public sealed class ClockCauseControls
{
    /// <summary>The wait for another try comes every time here. The old clock fails.</summary>
    [TestMethod]
    public async Task ControlShortWait()
    {
        OnlyForTheCheck();
        await using Rig rig = new();
        var limit = TimeSpan.FromSeconds(30);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.HoldTheNextLoop = hold.Task;
        AssertApplied(await rig.PressFixed(2000, 2600));
        _ = rig.Runtime.GetStatus();
        var question = new Thread(() => _ = rig.Runtime.GetStatus()) { IsBackground = true };
        rig.Telemetry.DuringRead = _ =>
        {
            rig.Telemetry.DuringRead = null;
            question.Start();
            Assert.IsTrue(SpinWait.SpinUntil(
                () => question.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                limit));
        };
        var goOn = new ManualResetEventSlim();
        rig.Time.BeforeTimeOfDay = () =>
        {
            if (Thread.CurrentThread == question)
            {
                _ = goOn.Wait(limit);
            }
        };
        rig.Time.BeforeDelay = () =>
        {
            rig.Time.BeforeDelay = null;
            goOn.Set();
            _ = question.Join(limit);
        };

        hold.SetResult();
        await rig.Ready();
        await rig.AssertTheLoopProtects();
    }

    /// <summary>
    /// The record sees 91 degrees and the protection gets 50, so a whole hot cycle leaves the fans
    /// as they are. Both clocks fail, and the record has to call it a fault.
    /// </summary>
    [TestMethod]
    public async Task ControlFault()
    {
        OnlyForTheCheck();
        await using Rig rig = await Rig.WithFixed();
        rig.Telemetry.DuringRead = _ => rig.Telemetry.FixedCpuTemperature = 50;
        await rig.AssertTheLoopProtects();
    }

    private static void OnlyForTheCheck()
    {
        if (ClockCause.File is null)
        {
            Assert.Inconclusive("Only for the check of the clock.");
        }
    }
}
