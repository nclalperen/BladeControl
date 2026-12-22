using System.Windows;
using System.Windows.Threading;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

/// <summary>The app looks at the laptop only while one of its windows can be seen.</summary>
[TestClass]
[DoNotParallelize]
public sealed class WindowsOnScreenTests
{
    [TestMethod]
    public void AWindowCountsWhileItIsShownAndNotMinimised()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                bool? seen = null;
                Window small = OffScreen();
                Window full = OffScreen();
                var windows = new WindowsOnScreen(value => seen = value);
                windows.Watch(small);
                windows.Watch(full);
                Assert.AreEqual(false, seen);

                small.Show();
                Assert.AreEqual(true, seen);
                small.Hide();
                Assert.AreEqual(false, seen);

                full.Show();
                Assert.AreEqual(true, seen);
                full.WindowState = WindowState.Minimized;
                Assert.AreEqual(false, seen);
                small.Show();
                Assert.AreEqual(true, seen, "The other one is enough.");
                small.Close();
                Assert.AreEqual(false, seen);
                full.WindowState = WindowState.Normal;
                Assert.AreEqual(true, seen);
                full.Close();
                Assert.AreEqual(false, seen);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                // Closes what a failure left open. A window without its thread ends the test run.
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)), "The window test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }

    private static Window OffScreen() => new()
    {
        Width = 200,
        Height = 100,
        Left = -10_000,
        Top = -10_000,
        ShowInTaskbar = false,
        ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual
    };
}
