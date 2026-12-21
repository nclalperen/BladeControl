using System.Windows.Threading;

namespace BladeControl.UI.Screenshots;

/// <summary>Runs the UI thread's queue from code that is itself on the UI thread.</summary>
internal static class Pump
{
    public static void UntilIdle()
    {
        // One pass runs what is queued now; layout and generated items queue more behind it.
        for (int pass = 0; pass < 3; pass++)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    public static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}
