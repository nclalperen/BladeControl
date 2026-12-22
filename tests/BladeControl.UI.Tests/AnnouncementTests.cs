using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Listens the way a screen reader does, through Windows' own accessibility interface, so these
/// fail when an announcement is prepared but never sent.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AnnouncementTests
{
    [TestMethod]
    public void EveryAnnouncementIsReallySentAndOnlyOnce()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Listen();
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
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "Announcement test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }

    private static void Listen()
    {
        var client = new FakeRuntimeUiClient();
        var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        Poll();
        using var shell = new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });

        // The two elements that speak in both windows, bound as they are there.
        var state = new TextBlock { Text = "Stopped" };
        BindingOperations.SetBinding(
            state,
            LiveRegion.AnnouncementProperty,
            new Binding(nameof(ShellViewModel.EmergencyAnnouncement)));
        var result = new Announcer();
        BindingOperations.SetBinding(
            result,
            Announcer.TextProperty,
            new Binding(nameof(ShellViewModel.ResultAnnouncement)));
        var sample = new TextBlock { Text = "Sample" };
        var window = new Window
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            Width = 300,
            Height = 200,
            ShowInTaskbar = false,
            DataContext = shell,
            Content = new StackPanel { Children = { state, result, sample } }
        };
        window.Show();
        var heard = new ConcurrentQueue<string>();
        int copies = 0;
        nint handle = new WindowInteropHelper(window).Handle;
        try
        {
            // Windows asks this thread for its answers, so the listening is done from another.
            Task listening = Task.Run(() => Automation.AddAutomationEventHandler(
                AutomationElementIdentifiers.LiveRegionChangedEvent,
                AutomationElement.FromHandle(handle),
                TreeScope.Subtree,
                (sender, _) => heard.Enqueue(((AutomationElement)sender).Current.Name)));
            PumpUntil(() => listening.IsCompleted, "nobody could listen");
            listening.GetAwaiter().GetResult();

            // Windows may deliver one event more than once. Send exactly one to see how often.
            UIElementAutomationPeer.CreatePeerForElement(sample)
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            PumpUntil(() => !heard.IsEmpty, "nothing was heard of the sample");
            PumpFor(500);
            copies = heard.Count;
            heard.Clear();

            client.RejectCommandsWith = "The firmware did not confirm the change.";
            shell.Performance.TrySelectMode("Silent");
            shell.Performance.ApplyCommand.Execute(null);
            Expect(shell.Performance.StatusMessage);

            client.Status = client.Status with
            {
                State = "EmergencyHandoff",
                EmergencyStatus = "CPU Package temperature reached 100.0 C"
            };
            Poll();
            Expect(shell.Dashboard.RuntimeAlert);

            client.IsOnline = false;
            Poll();
            Expect($"{shell.ConnectionNoticeTitle}. {shell.ConnectionNoticeDetail}");

            const string Back = "Connected to the BladeControl service again.";
            client.Status = RuntimeUiSampleData.Status();
            client.IsOnline = true;
            Poll();
            Expect(Back);

            // The same words are news again the second time.
            client.IsOnline = false;
            Poll();
            Expect($"{shell.ConnectionNoticeTitle}. {shell.ConnectionNoticeDetail}");
            client.IsOnline = true;
            Poll();
            Expect(Back);

            shell.Performance.RefreshCommand.Execute(null);
            Expect("Refreshed. The laptop is on Balanced.");
            client.RejectReadsWith = "The service is busy.";
            shell.Performance.RefreshCommand.Execute(null);
            Expect("Could not refresh. The service is busy.");
            client.RejectReadsWith = null;

            shell.Monitoring.ClearCommand.Execute(null);
            Expect("History cleared.");
            shell.Monitoring.ClearCommand.Execute(null);
            Expect("History cleared.");

            // Only this one read fails; the connection itself has not noticed anything.
            client.IsOnline = false;
            shell.FansThermal.ReloadCurveCommand.Execute(null);
            client.IsOnline = true;
            Expect(shell.FansThermal.CurveEditor.LoadError);
        }
        finally
        {
            Task done = Task.Run(Automation.RemoveAllEventHandlers);
            PumpUntil(() => done.IsCompleted, "the listener did not stop");
            window.Close();
        }

        void Poll() => connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();

        void Expect(string? text)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(text));
            PumpUntil(() => !heard.IsEmpty, $"nothing was sent for: {text}");

            // Said once, not once per poll.
            Poll();
            PumpFor(500);
            CollectionAssert.AreEqual(
                Enumerable.Repeat(text, copies).ToArray(),
                heard.ToArray(),
                $"One event arrives {copies} times. Heard: {string.Join(" | ", heard)}");
            heard.Clear();
        }
    }

    private static void PumpFor(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        PumpUntil(() => clock.ElapsedMilliseconds > milliseconds, "");
    }

    private static void PumpUntil(Func<bool> done, string otherwise)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(15), $"Timed out: {otherwise}");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
    }
}
