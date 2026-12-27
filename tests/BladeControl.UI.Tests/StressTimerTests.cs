using System.Diagnostics;
using System.Windows.Threading;
using BladeControl.UI.Screenshots;
using BladeControl.UI.Stress;

namespace BladeControl.UI.Tests;

/// <summary>The child must notice when the window hangs. So the beats come from the window's thread.</summary>
[TestClass]
[DoNotParallelize]
public sealed class StressTimerTests
{
    [TestMethod]
    public void TheBeatComesFromTheWindowsThread() => OnStaThread(() =>
    {
        var script = new StressScript();
        using var timer = new StressTimer(script.Test, Dispatcher.CurrentDispatcher);
        Assert.IsFalse(timer.IsRunning, "There is nothing to do yet.");
        ScriptedStressChild child = script.Run();
        Assert.IsTrue(timer.IsRunning);

        int window = Environment.CurrentManagedThreadId;
        var threads = new List<int>();
        script.Test.Changed += () => threads.Add(Environment.CurrentManagedThreadId);
        PumpUntil(() => child.Beats >= 2);
        Assert.IsTrue(threads.Count >= 2);
        Assert.IsTrue(threads.All(thread => thread == window));

        // The window hangs for more than three beats.
        child.Say(ScriptedStressChild.State());
        int before = child.Beats;
        Thread.Sleep(1800);
        Assert.AreEqual(before, child.Beats, "Nothing beats for a window that hangs.");
        PumpUntil(() => child.Beats > before);
        Pump.UntilIdle();
        Assert.AreEqual(before + 1, child.Beats, "The missed ones are not made up for.");

        child.Say(ScriptedStressChild.Ended(StressEndReason.OnBattery));
        child.Vanish();
        PumpUntil(() => !timer.IsRunning, seconds: 20);
        Assert.IsFalse(script.Test.NeedsBeat);
    });

    [TestMethod]
    public void ADisposedTimerRests() => OnStaThread(() =>
    {
        var script = new StressScript();
        var timer = new StressTimer(script.Test, Dispatcher.CurrentDispatcher);
        _ = script.Run();
        timer.Dispose();
        Assert.IsFalse(timer.IsRunning);
        script.Beat();
        Assert.IsFalse(timer.IsRunning);
    });

    /// <summary>Runs the queue of this thread, as a window does, until something is so.</summary>
    private static void PumpUntil(Func<bool> condition, double seconds = 10)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            Assert.IsTrue(
                Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(seconds),
                "Timed out while the queue was running.");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
    }

    private static void OnStaThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "The timer test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }
}
