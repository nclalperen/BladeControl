using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using BladeControl.Runtime;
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
    private const string Back = "Connected to the BladeControl service again.";

    [TestMethod]
    public void EveryAnnouncementIsReallySentAndOnlyOnce() => Listen(ear =>
    {
        ear.Client.RejectCommandsWith = "The firmware did not confirm the change.";
        ear.Shell.Performance.TrySelectMode("Silent");
        ear.Shell.Performance.ApplyCommand.Execute(null);
        ear.Expect(ear.Shell.Performance.StatusMessage);

        ear.Client.Status = ear.Client.Status with
        {
            State = "EmergencyHandoff",
            EmergencyStatus = "CPU Package temperature reached 100.0 C"
        };
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);

        ear.Client.IsOnline = false;
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);

        ear.Client.Status = RuntimeUiSampleData.Status();
        ear.Client.IsOnline = true;
        ear.Poll();
        ear.Expect(Back);

        // The same words are news again the second time.
        ear.Client.IsOnline = false;
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);
        ear.Client.IsOnline = true;
        ear.Poll();
        ear.Expect(Back);

        ear.Shell.Performance.RefreshCommand.Execute(null);
        ear.Expect("Refreshed. The laptop is on Balanced.");
        ear.Client.RejectReadsWith = "The service is busy.";
        ear.Shell.Performance.RefreshCommand.Execute(null);
        ear.Expect("Could not refresh. The service is busy.");
        ear.Client.RejectReadsWith = null;

        ear.Shell.Monitoring.ClearCommand.Execute(null);
        ear.Expect("Charts cleared.");
        ear.Shell.Monitoring.ClearCommand.Execute(null);
        ear.Expect("Charts cleared.");

        // Only this one read fails; the connection itself has not noticed anything.
        ear.Client.IsOnline = false;
        ear.Shell.FansThermal.ReloadCurveCommand.Execute(null);
        ear.Client.IsOnline = true;
        ear.Expect(ear.Shell.FansThermal.CurveEditor.LoadError);

        for (int time = 0; time < 2; time++)
        {
            ear.Shell.FansThermal.ReloadCurveCommand.Execute(null);
            ear.Expect("Curve loaded.");
        }
    });

    /// <summary>Said once, and its end is no news. The same words are news again after it.</summary>
    [TestMethod]
    public void ASuccessIsSpokenOnceAndItsEndIsSilent() => Listen(ear =>
    {
        ear.Shell.Performance.TrySelectMode("Silent");
        ear.Shell.Performance.ApplyCommand.Execute(null);
        ear.Expect(ear.Shell.Performance.StatusMessage);
        ear.LetPass(8);
        ear.ExpectNothing();
        Assert.IsFalse(ear.Shell.Performance.HasStatusMessage);

        for (int time = 0; time < 2; time++)
        {
            ear.Shell.Diagnostics.CopyDiagnosticsCommand.Execute(null);
            ear.Expect("Diagnostics copied to the clipboard.");
            ear.LetPass(8);
            ear.ExpectNothing();
            Assert.IsFalse(ear.Shell.Diagnostics.HasStatusMessage);
        }
    });

    /// <summary>The service hangs during an emergency and answers again.</summary>
    [TestMethod]
    public void ASilentServiceDoesNotRepeatTheEmergency() => Listen(ear =>
    {
        ear.Client.Status = Emergency;
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);

        for (int time = 0; time < 2; time++)
        {
            ear.FallSilent();
            StringAssert.StartsWith(ear.Shell.FirstLine.Title, "Not known who controls the fans.");
            ear.ExpectWithoutPoll(
                "Not known who controls the fans. BladeControl can't read them right now.");
            Assert.AreEqual(
                ear.Shell.FirstLine.Message.FullText,
                AutomationProperties.GetName(ear.State),
                "Someone who asks for it gets the words of the line.");

            ear.Poll();
            ear.Expect("The BladeControl service answers again.");
        }
    });

    [TestMethod]
    public void AFaultWhoseAdviceChangesIsSpokenOnce() => Listen(ear =>
    {
        ear.Client.Status = Fault with { StopWouldHandOver = true };
        ear.Poll();
        string first = ear.Shell.FirstLine.Message.FullText;
        ear.Expect(first);

        foreach (bool stopWouldHandOver in new[] { false, true })
        {
            ear.Client.Status = Fault with { StopWouldHandOver = stopWouldHandOver };
            ear.Poll();
            ear.ExpectNothing();
            Assert.AreEqual(stopWouldHandOver, first == ear.Shell.FirstLine.Message.FullText);
            Assert.AreEqual(
                ear.Shell.FirstLine.Message.FullText,
                AutomationProperties.GetName(ear.State));
        }

        ear.FallSilent();
        ear.ExpectNothing();
        ear.Poll();
        ear.ExpectNothing();
    });

    [TestMethod]
    public void AServiceThatComesBackWithAFaultSpeaksItOnce() => Listen(ear =>
    {
        ear.Client.IsOnline = false;
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);

        ear.Client.Status = Fault;
        ear.Client.IsOnline = true;
        ear.Poll();
        ear.Expect(Back, ear.Shell.FirstLine.Message.FullText);
    });

    [TestMethod]
    public void AServiceThatComesBackWithTheSameTroubleDoesNotRepeatIt() => Listen(ear =>
    {
        foreach (RuntimeStatusDto trouble in new[] { Emergency, Fault })
        {
            ear.Client.Status = trouble;
            ear.Poll();
            ear.Expect(ear.Shell.FirstLine.Message.FullText);

            ear.Client.IsOnline = false;
            ear.Poll();
            ear.Expect(ear.Shell.FirstLine.Message.FullText);
            ear.Client.IsOnline = true;
            ear.Poll();
            ear.Expect(Back);

            ear.Client.Status = RuntimeUiSampleData.Status();
            ear.Poll();
            ear.ExpectNothing();
        }
    });

    [TestMethod]
    public void TheSameWordsAreSpokenAgainForANewEmergencyAndInANewlyOpenedWindow() => Listen(ear =>
    {
        for (int time = 0; time < 2; time++)
        {
            ear.Client.Status = Emergency;
            ear.Poll();
            ear.Expect(ear.Shell.FirstLine.Message.FullText);
            ear.Client.Status = RuntimeUiSampleData.Status();
            ear.Poll();
            ear.ExpectNothing();
        }

        ear.Client.Status = Emergency;
        ear.Poll();
        ear.Expect(ear.Shell.FirstLine.Message.FullText);
        ear.State.Visibility = Visibility.Collapsed;
        ear.ExpectNothing();
        ear.State.Visibility = Visibility.Visible;
        ear.Expect(ear.Shell.FirstLine.Message.FullText);
    });

    /// <summary>
    /// The end of the app's own press, and a record that fails by itself. Nothing else of it is news.
    /// </summary>
    [TestMethod]
    public void TheRecordIsSpokenAfterAPressAndWhenItFailsByItself() => Listen(ear =>
    {
        RecordViewModel record = ear.Shell.Settings.Record;
        var turningOn = new RecordStatus(true, false);

        // The answer only says that the service knows it. Nothing is on the disk yet.
        ear.Client.RecordWhenOn = turningOn;
        record.Box = true;
        ear.ExpectNothing();
        Say(new RecordStatus(true, true, ear.Client.Now, ear.Client.Now));
        ear.Expect("The record is on.");
        record.Box = false;
        ear.Expect("The record is off.");

        // Somebody else pressed it.
        Say(new RecordStatus(true, true, ear.Client.Now, ear.Client.Now));
        ear.ExpectNothing();

        // It fails by itself. A second reason is no news, and neither is that it works again.
        Say(NotRecording(RecordStatus.DiskFull));
        ear.Expect("Not recording: less than 500 MB are free on the disk.");
        Say(NotRecording(RecordStatus.DiskSilent));
        ear.ExpectNothing();
        Say(new RecordStatus(true, true, ear.Client.Now, ear.Client.Now));
        ear.ExpectNothing();
        Say(NotRecording(RecordStatus.DiskSilent));
        ear.Expect("Not recording: the disk does not answer.");

        // Pressed, and it fails: one sentence.
        record.TryAgainCommand.Execute(null);
        ear.ExpectNothing();
        Say(NotRecording(RecordStatus.Refused));
        ear.Expect("Not recording: Windows refuses it.");

        ear.Client.RefusesRecordWith = "The service is busy.";
        for (int time = 0; time < 2; time++)
        {
            record.TryAgainCommand.Execute(null);
            ear.Expect("Could not turn the record on. The service is busy.");
        }

        record.Box = false;
        ear.Expect("Could not turn the record off. The service is busy.");

        static RecordStatus NotRecording(string whyNot) => new(true, false, WhyNot: whyNot);

        void Say(RecordStatus news)
        {
            ear.Client.Status = ear.Client.Status with { Record = news };
            ear.Poll();
        }
    });

    private static RuntimeStatusDto Emergency => RuntimeUiSampleData.Status(
        state: "EmergencyHandoff",
        emergencyStatus: "CPU Package temperature reached 100.0 C");

    private static RuntimeStatusDto Fault => RuntimeUiSampleData.Status(
        state: "Faulted",
        lastFailureReason: "The fans could not be read back.");

    private static void Listen(Action<Ear> script)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var ear = new Ear();
                script(ear);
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

    /// <summary>A window with the two elements that speak in both windows, and its listener.</summary>
    private sealed class Ear : IDisposable
    {
        private readonly ConcurrentQueue<string> _heard = new();
        private readonly RuntimeConnection _connection;
        private readonly Window _window;
        private readonly int _copies;
        private TimeSpan _passed;

        internal Ear()
        {
            _connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                now: () => DateTimeOffset.UtcNow + _passed);
            _connection.SetWindowOnScreen(true);
            Poll();
            Shell = new ShellViewModel(
                _connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });

            // Bound as they are in both windows.
            BindingOperations.SetBinding(
                State,
                LiveRegion.SubjectProperty,
                new Binding(nameof(ShellViewModel.EmergencySubject)));
            BindingOperations.SetBinding(
                State,
                LiveRegion.AnnouncementProperty,
                new Binding(nameof(ShellViewModel.EmergencyAnnouncement)));
            var result = new Announcer();
            BindingOperations.SetBinding(
                result,
                Announcer.TextProperty,
                new Binding(nameof(ShellViewModel.ResultAnnouncement)));
            var sample = new TextBlock { Text = "Sample" };
            _window = new Window
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                Width = 300,
                Height = 200,
                ShowInTaskbar = false,
                DataContext = Shell,
                Content = new StackPanel { Children = { State, result, sample } }
            };
            _window.Show();
            nint handle = new WindowInteropHelper(_window).Handle;
            try
            {
                // Windows asks this thread for its answers, so the listening is done from another.
                Task listening = Task.Run(() => Automation.AddAutomationEventHandler(
                    AutomationElementIdentifiers.LiveRegionChangedEvent,
                    AutomationElement.FromHandle(handle),
                    TreeScope.Subtree,
                    (sender, _) => _heard.Enqueue(((AutomationElement)sender).Current.Name)));
                PumpUntil(() => listening.IsCompleted, "nobody could listen");
                listening.GetAwaiter().GetResult();

                // Windows may deliver one event more than once. Send exactly one to see how often.
                UIElementAutomationPeer.CreatePeerForElement(sample)
                    .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                PumpUntil(() => !_heard.IsEmpty, "nothing was heard of the sample");
                PumpFor(500);
                _copies = _heard.Count;
                _heard.Clear();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal FakeRuntimeUiClient Client { get; } = new();

        internal ShellViewModel Shell { get; }

        internal TextBlock State { get; } = new() { Text = "Stopped" };

        public void Dispose()
        {
            Task done = Task.Run(Automation.RemoveAllEventHandlers);
            PumpUntil(() => done.IsCompleted, "the listener did not stop");
            _window.Close();
            Shell.Dispose();
        }

        internal void Poll() =>
            _connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();

        internal void LetPass(double seconds)
        {
            _passed += TimeSpan.FromSeconds(seconds);
            Poll();
        }

        /// <summary>The service gives no answer for longer than its last one counts.</summary>
        internal void FallSilent()
        {
            _passed += TimeSpan.FromSeconds(26);
            _connection.SetWindowOnScreen(false);
            _connection.SetWindowOnScreen(true);
        }

        /// <summary>All of these are said, each once and not once per poll, and nothing else.</summary>
        internal void Expect(params string?[] texts)
        {
            PumpUntil(() => !_heard.IsEmpty, $"nothing was sent for: {string.Join(" | ", texts)}");
            Poll();
            ExpectWithoutPoll(texts);
        }

        internal void ExpectWithoutPoll(params string?[] texts)
        {
            Assert.IsFalse(texts.Any(string.IsNullOrWhiteSpace));
            PumpUntil(() => !_heard.IsEmpty, $"nothing was sent for: {string.Join(" | ", texts)}");
            PumpFor(500);
            CollectionAssert.AreEquivalent(
                texts.SelectMany(text => Enumerable.Repeat(text, _copies)).ToArray(),
                _heard.ToArray(),
                $"One event arrives {_copies} times. Heard: {string.Join(" | ", _heard)}");
            _heard.Clear();
        }

        internal void ExpectNothing()
        {
            PumpFor(500);
            Assert.IsTrue(_heard.IsEmpty, $"Heard: {string.Join(" | ", _heard)}");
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
