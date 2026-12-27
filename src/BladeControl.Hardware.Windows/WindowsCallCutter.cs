using BladeControl.Hardware.Windows.Interop;
using BladeControl.Razer;

namespace BladeControl.Hardware.Windows;

/// <summary>Has Windows cancel the call that one thread is waiting in.</summary>
/// <remarks>
/// <c>CancelSynchronousIo</c> only marks the call and does not wait for it. The driver may end it as
/// cancelled, end it normally or do nothing at all. It hits whatever the thread waits in at that
/// moment, so the thread has to belong to this one call.
/// </remarks>
internal sealed class WindowsCallCutter : ICallCutter
{
    public ICuttableCall? Begin()
    {
        SafeThreadHandle thread = NativeMethods.OpenThread(
            NativeMethods.ThreadTerminate,
            inheritHandle: false,
            NativeMethods.GetCurrentThreadId());
        if (thread.IsInvalid)
        {
            thread.Dispose();
            return null;
        }

        return new CallOfThisThread(thread);
    }

    private sealed class CallOfThisThread(SafeThreadHandle thread) : ICuttableCall
    {
        /// <summary>A cut is over before the thread goes on to anything else.</summary>
        private readonly object _sync = new();

        public void Cut()
        {
            lock (_sync)
            {
                if (!thread.IsClosed)
                {
                    // False when it waits in nothing just now. The next try comes soon.
                    _ = NativeMethods.CancelSynchronousIo(thread);
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                thread.Dispose();
            }
        }
    }
}
