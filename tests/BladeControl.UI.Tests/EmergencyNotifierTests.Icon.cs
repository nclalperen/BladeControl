using System.Collections.Concurrent;
using System.Reflection;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The icon near the clock beside the header of the windows, while the service answers and after it fell
/// silent.
/// </summary>
public sealed partial class EmergencyNotifierTests
{
    private const string Prefix = "BladeControl \u00B7 ";
    private const string NotKnownWho = "Not known who controls the fans";
    private const string MayBeFixed = "Fixed may still be on";
    private const string ReadingWho = "Reading who controls the fans";

    /// <summary>
    /// A request to a service that hangs has no end, so only the clock can tell. Until the last answer is
    /// too old the icon is as it always was.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic", "Dynamic on", "_iconIdle", NotKnownWho)]
    [DataRow("Starting", "Starting", "_iconWarning", NotKnownWho)]
    [DataRow("Stopping", "Stopping", "_iconWarning", NotKnownWho)]
    [DataRow("Stopped", "Dynamic off", "_iconIdle", NotKnownWho)]
    [DataRow("Fixed", "Fixed", "_iconIdle", MayBeFixed)]
    [DataRow("Fixed raised by heat", "Fixed", "_iconIdle", MayBeFixed)]
    [DataRow("Fixed that nobody watches", "Dynamic off", "_iconIdle", MayBeFixed)]
    [DataRow("Emergency", "EmergencyHandoff", "_iconWarning", NotKnownWho)]
    [DataRow("Dynamic, older service", "Dynamic on", "_iconIdle", NotKnownWho)]
    [DataRow("Stopped, older service", "Dynamic off", "_iconIdle", NotKnownWho)]
    [DataRow("Fixed, older service", "Dynamic off", "_iconIdle", MayBeFixed)]
    public void WhenTheServiceFallsSilentTheIconSaysWhatTheHeaderSays(
        string what,
        string before,
        string iconBefore,
        string silent) => WithTheIcon(() =>
    {
        using var tray = new Tray(what);
        tray.AssertIcon(before, iconBefore);

        tray.HoldStatus();
        tray.LetPass(20);
        tray.AssertIcon(before, iconBefore);

        tray.LetPass(8);
        Assert.IsFalse(tray.Shell.Connection.ServiceAnswers);
        tray.AssertIcon(silent, "_iconWarning");
        tray.AssertAsTheHeader();

        tray.AnswerAgain();
        tray.PumpUntil(() => tray.Text == Prefix + before);
        tray.AssertIcon(before, iconBefore);
    });

    /// <summary>A fault never said who has the fans, and it is bad news also when it is old.</summary>
    [TestMethod]
    public void AFaultKeepsItsIconWhileTheServiceIsSilent() => WithTheIcon(() =>
    {
        using var tray = new Tray("Fault");
        tray.AssertIcon("Faulted", "_iconEmergency");
        tray.HoldStatus();
        tray.LetPass(28);
        Assert.IsFalse(tray.Shell.Connection.ServiceAnswers);
        tray.AssertIcon("Faulted", "_iconEmergency");
    });

    /// <summary>
    /// Right after a sleep nothing is called unknown for ten seconds. An older service has no such time,
    /// and an emergency never has.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic", NotKnownWho, true)]
    [DataRow("Stopped", NotKnownWho, true)]
    [DataRow("Fixed", MayBeFixed, true)]
    [DataRow("Emergency", NotKnownWho, false)]
    [DataRow("Dynamic, older service", NotKnownWho, false)]
    [DataRow("Fixed, older service", MayBeFixed, false)]
    public void AfterASleepWithAServiceThatHangsTheIconGoesWithTheHeader(
        string what,
        string silent,
        bool waits) => WithTheIcon(() =>
    {
        using var tray = new Tray(what);
        tray.HoldStatus();
        tray.Advance(TimeSpan.FromHours(8));
        if (waits)
        {
            tray.PumpUntil(() => tray.Text == Prefix + ReadingWho);
            tray.LetPass(8);
            tray.AssertIcon(ReadingWho, "_iconIdle");
            tray.AssertAsTheHeader();
            tray.LetPass(4);
        }

        tray.PumpUntil(() => tray.Text == Prefix + silent);
        tray.LetPass(2);
        tray.AssertIcon(silent, "_iconWarning");
        tray.AssertAsTheHeader();
    });

    /// <summary>A service that is gone, and one that still gives the fans back, look as before.</summary>
    [DataTestMethod]
    [DataRow("Dynamic")]
    [DataRow("Fixed")]
    [DataRow("Emergency")]
    [DataRow("Fault")]
    public void ALostServiceIsOfflineOnTheIconWhateverWasOn(string what) => WithTheIcon(() =>
    {
        using var tray = new Tray(what);
        tray.Client.IsOnline = false;
        tray.Poll();
        tray.AssertIcon("Runtime offline", "_iconIdle");
        tray.Advance(TimeSpan.FromSeconds(30));
        tray.Poll();
        tray.AssertIcon("Runtime offline", "_iconIdle");
    });

    [TestMethod]
    public void WhileTheServiceGivesTheFansBackTheIconSaysSo() => WithTheIcon(() =>
    {
        using var tray = new Tray("Dynamic");
        _ = tray.Client.EndWithoutLock(laptopHasTheFans: false, "No answer.");
        tray.Poll();
        tray.AssertIcon("Giving the fans back", "_iconWarning");
        tray.AssertAsTheHeader();
    });

    /// <summary>The icon and what the windows show, on one connection and one thread.</summary>
    private sealed class Tray : IDisposable
    {
        private readonly QueueDispatcher _dispatcher = new();
        private readonly NotificationAreaService _area;
        private long _passed;
        private int _timePassed;

        internal Tray(string what)
        {
            var start = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
            TimeSpan Passed() => TimeSpan.FromTicks(Interlocked.Read(ref _passed));
            DateTimeOffset Now() => start + Passed();
            Client = new FakeRuntimeUiClient(Now)
            {
                IsOldService = what.EndsWith(", older service", StringComparison.Ordinal)
            };
            Client.Status = what.Split(',')[0] switch
            {
                "Dynamic" => RuntimeUiSampleData.Status(state: "Running", sessionId: Guid.NewGuid()),
                "Starting" or "Stopping" => RuntimeUiSampleData.Status(state: what),
                "Fixed" => Fixed(),
                "Fixed raised by heat" => Fixed() with
                {
                    FixedProtection = new FixedProtection(
                        true, 3500, 3500, RaisedToRpm: 4500, RaisedBecause: FixedProtection.Cpu)
                },
                "Fixed that nobody watches" => Fixed() with { FixedProtection = new FixedProtection(false) },
                "Emergency" => RuntimeUiSampleData.Status(state: "EmergencyHandoff", emergencyStatus: Heat),
                "Fault" => RuntimeUiSampleData.Status(state: "Faulted", lastFailureReason: "Unread."),
                _ => RuntimeUiSampleData.Status()
            };

            // Its own loops are quick, and only this clock says how much time has passed.
            TimeSpan quick = TimeSpan.FromMilliseconds(5);
            var connection = new RuntimeConnection(
                Client,
                _dispatcher,
                pollInterval: quick,
                reconnectInterval: quick,
                now: Now,
                ageCheckInterval: quick,
                steadyClock: Passed);
            connection.TimePassed += () => _timePassed++;
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Panel = new CompactControlViewModel(Shell);
            _area = new NotificationAreaService(connection);
            connection.SetWindowOnScreen(true);
            Poll();
            Poll();

            static RuntimeStatusDto Fixed() =>
                RuntimeUiSampleData.Status(currentProfile: "Fan/Fixed", effectiveFanTargetRpm: 3500);
        }

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        private CompactControlViewModel Panel { get; }

        internal string? Text => ReadIcon(_area, "Text");

        internal void Poll()
        {
            Advance(TimeSpan.FromSeconds(0.5));
            Shell.Connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            _dispatcher.Pump();
        }

        internal void Advance(TimeSpan time) => Interlocked.Add(ref _passed, time.Ticks);

        /// <summary>From now on no question about the status gets an answer.</summary>
        internal void HoldStatus()
        {
            Client.StatusGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Shell.Connection.Start();
            PumpUntil(() => Client.IsStatusHeld);

            // The app's own look at the time has begun too, so that it notices a sleep.
            int until = _timePassed + 2;
            PumpUntil(() => _timePassed >= until);
        }

        internal void AnswerAgain()
        {
            TaskCompletionSource gate = Client.StatusGate!;
            Client.StatusGate = null;
            gate.SetResult();
        }

        /// <summary>Time goes on in steps that are no pause, and the app looks at each of them.</summary>
        internal void LetPass(int seconds)
        {
            for (int passed = 0; passed < seconds; passed += 2)
            {
                Advance(TimeSpan.FromSeconds(2));

                // The first one may have begun before the time was over.
                int until = _timePassed + 2;
                PumpUntil(() => _timePassed >= until);
            }
        }

        internal void PumpUntil(Func<bool> condition) => Assert.IsTrue(
            SpinWait.SpinUntil(
                () =>
                {
                    _dispatcher.Pump();
                    return condition();
                },
                TimeSpan.FromSeconds(5)),
            $"Timed out. The icon says: {Text}");

        internal void AssertIcon(string text, string icon)
        {
            Assert.AreEqual(Prefix + text, Text);
            Assert.AreSame(Field(icon), ((System.Windows.Forms.NotifyIcon)Field("_icon")).Icon, icon);
        }

        /// <summary>The same words and the same tone as at the top of both windows.</summary>
        internal void AssertAsTheHeader()
        {
            Assert.AreEqual(Prefix + Shell.StateText, Text);
            Assert.AreEqual(Prefix + Panel.FooterText, Text);
            AssertIcon(
                Shell.StateText,
                Shell.StateTone == StatusTone.Warning ? "_iconWarning" : "_iconIdle");
        }

        public void Dispose()
        {
            _ = Client.StatusGate?.TrySetResult();
            _area.Dispose();
            Panel.Dispose();
            Shell.Dispose();
        }

        private object Field(string name) => typeof(NotificationAreaService)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(_area)!;
    }

    /// <summary>Keeps what the app's loops have to say until the thread of the icon takes it.</summary>
    private sealed class QueueDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _waiting = new();
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public bool IsOnUiThread => Environment.CurrentManagedThreadId == _thread;

        public void Post(Action action) => _waiting.Enqueue(action);

        internal void Pump()
        {
            while (_waiting.TryDequeue(out Action? action))
            {
                action();
            }
        }
    }
}
