using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// An emergency with no BladeControl window in front: what is handed to Windows, when, and how
/// often. Windows itself is replaced by a stand-in, except for the click on the real icon.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed partial class EmergencyNotifierTests
{
    private const string Heat =
        "CPU Package temperature reached 100.0 C, at or above the 100 C immediate limit.";

    // What Windows has room for, without the closing zero.
    private const int LongestTitle = 63;
    private const int LongestText = 255;

    [DataTestMethod]
    [DataRow(
        "EmergencyHandoff",
        Heat,
        "Too hot. The laptop now controls the fans.",
        "CPU reached 100 °C. Fan control is locked until you restart Windows. Choose Restart, not Shut down.",
        StatusTone.Warning)]
    [DataRow(
        "Faulted",
        Heat,
        "BladeControl can't confirm who controls the fans.",
        "CPU reached 100 °C. Restart Windows. Choose Restart, not Shut down.",
        StatusTone.Danger)]
    [DataRow(
        "Faulted",
        null,
        "BladeControl can't confirm who controls the fans.",
        "Diagnostics has the reason. Restart Windows. Choose Restart, not Shut down.",
        StatusTone.Danger)]
    public async Task EachTroubleIsToldOnceInTheWordsOfTheApp(
        string state,
        string? emergency,
        string title,
        string text,
        StatusTone tone)
    {
        using var desk = new Desk();
        await desk.ReportAsync(state, emergency);
        await desk.PollAsync();
        await desk.PollAsync();

        Assert.AreEqual(new TroubleNotice(title, text, tone), desk.Shown.Single());
        Assert.AreEqual(
            FirstLineMessage.For(desk.Connection).FullText,
            $"{title} {text}");
    }

    [DataTestMethod]
    [DataRow(Heat)]
    [DataRow("GPU core temperature held at or above the 77 C hardware slowdown limit for 4 consecutive samples (latest 78.0 C).")]
    [DataRow("CPU Package temperature is stale (age 3.2 s, limit 3.0 s).")]
    [DataRow("Telemetry provider failure: timed out")]
    [DataRow("Razer watchdog read failed: timeout.")]
    public async Task WindowsHasRoomForEveryEmergency(string emergency)
    {
        foreach (string state in new[] { "EmergencyHandoff", "Faulted" })
        {
            using var desk = new Desk();
            await desk.ReportAsync(state, emergency);

            TroubleNotice notice = desk.Shown.Single();
            Assert.IsTrue(notice.Title.Length is > 0 and <= LongestTitle, notice.Title);
            Assert.IsTrue(notice.Text.Length is > 0 and <= LongestText, notice.Text);
        }
    }

    [DataTestMethod]
    [DataRow("EmergencyHandoff", Heat)]
    [DataRow("Faulted", Heat)]
    [DataRow("Faulted", null)]
    public async Task WhatWasSeenInAWindowIsNotToldAgain(string state, string? emergency)
    {
        using var desk = new Desk { IsWindowInFront = true };
        await desk.ReportAsync(state, emergency);
        Assert.AreEqual(0, desk.Shown.Count);

        desk.IsWindowInFront = false;
        await desk.PollAsync();
        Assert.AreEqual(0, desk.Shown.Count);

        await desk.ReportAsync("Stopped");
        await desk.ReportAsync(state, emergency);
        Assert.AreEqual(1, desk.Shown.Count);
    }

    [TestMethod]
    public async Task NothingElseIsTold()
    {
        using var desk = new Desk();
        await desk.PollAsync();

        // A refused start, and an earlier failure the service has got over.
        await desk.ReportAsync(RuntimeUiSampleData.Status(
            startRejectionReason: "Not qualified.",
            lastFailureReason: "Something earlier."));

        // Missing readings while Dynamic is off.
        await desk.ReportAsync(RuntimeUiSampleData.Status(
            health: new TelemetryHealthDto("Unavailable", "No sample.", false)));

        // A change that did not work.
        desk.Client.RejectCommandsWith = "Refused.";
        RuntimeCommandOutcome refused = await desk.ApplyAutoAsync();
        Assert.IsFalse(refused.Succeeded);
        await desk.PollAsync();

        // A mode changed from outside.
        desk.Client.PerformanceState = desk.Client.PerformanceState with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Silent", "Auto")
        };
        await desk.Connection.RefreshProfilesNowAsync(CancellationToken.None);
        await desk.PollAsync();

        foreach (string state in new[] { "Starting", "Running", "Stopping", "Stopped" })
        {
            await desk.ReportAsync(state);
        }

        // The service goes away and comes back.
        desk.Client.IsOnline = false;
        await desk.PollAsync();
        desk.Client.IsOnline = true;
        await desk.PollAsync();

        Assert.AreEqual(0, desk.Shown.Count);
    }

    [TestMethod]
    public async Task TheSameEmergencyAfterALostConnectionOrARestartIsNotToldAgain()
    {
        using var desk = new Desk();
        await desk.ReportAsync("EmergencyHandoff", Heat);
        desk.Client.IsOnline = false;
        await desk.PollAsync();
        desk.Client.IsOnline = true;
        await desk.PollAsync();
        await desk.ReportAsync("Stopping");
        await desk.ReportAsync("Starting");
        await desk.ReportAsync("EmergencyHandoff", Heat);

        Assert.AreEqual(1, desk.Shown.Count);
    }

    [DataTestMethod]
    [DataRow("Stopped")]
    [DataRow("Running")]
    public async Task ANewEmergencyIsToldAgain(string between)
    {
        using var desk = new Desk();
        await desk.ReportAsync("EmergencyHandoff", Heat);
        await desk.ReportAsync(between);
        await desk.ReportAsync("EmergencyHandoff", Heat);

        Assert.AreEqual(2, desk.Shown.Count);
    }

    [TestMethod]
    public async Task ItWaitsUntilSomeoneCanSeeItAndThenSaysWhatIsTrue()
    {
        using var desk = new Desk { CanSeeMessage = false };
        await desk.ReportAsync("EmergencyHandoff", Heat);
        await desk.PollAsync();
        await desk.ReportAsync("Faulted", Heat);
        Assert.AreEqual(0, desk.Shown.Count);

        // Nothing is known to be true while the service does not answer.
        desk.CanSeeMessage = true;
        desk.Client.IsOnline = false;
        await desk.PollAsync();
        Assert.AreEqual(0, desk.Shown.Count);

        desk.Client.IsOnline = true;
        await desk.PollAsync();
        await desk.PollAsync();
        Assert.AreEqual(
            "BladeControl can't confirm who controls the fans.",
            desk.Shown.Single().Title);
    }

    [TestMethod]
    public async Task ItDoesNotComeWhenTheServiceIsFineAgain()
    {
        using var desk = new Desk { CanSeeMessage = false };
        await desk.ReportAsync("EmergencyHandoff", Heat);
        await desk.ReportAsync("Stopped");
        desk.CanSeeMessage = true;
        await desk.PollAsync();

        Assert.AreEqual(0, desk.Shown.Count);
    }

    [TestMethod]
    public async Task AFaultDuringAChangeWaitsForItsOwnWords()
    {
        using var desk = new Desk();
        await desk.PollAsync();
        desk.Client.CommandGate = new TaskCompletionSource();
        Task<RuntimeCommandOutcome> change = desk.ApplyAutoAsync();
        await desk.ReportAsync("Faulted");
        Assert.AreEqual(0, desk.Shown.Count);

        desk.Client.CommandGate.SetResult();
        await change;
        await desk.PollAsync();
        Assert.AreEqual(
            "BladeControl can't confirm who controls the fans.",
            desk.Shown.Single().Title);
    }

    [DataTestMethod]
    [DataRow(1, false, "locked or screen saver")]
    [DataRow(2, false, "full screen")]
    [DataRow(3, false, "full-screen game")]
    [DataRow(4, false, "presentation")]
    [DataRow(5, true, "accepts messages")]
    [DataRow(6, false, "first hour after setup")]
    [DataRow(7, false, "full-screen store app")]
    public void OnlyAnAcceptingWindowsTakesMessages(int state, bool takes, string meaning) =>
        Assert.AreEqual(takes, WindowsAttention.TakesMessages(state), meaning);

    [DataTestMethod]
    [DataRow(100_000u, 100_000u, true)]
    [DataRow(100_000u, 40_001u, true)]
    [DataRow(100_000u, 40_000u, false)]
    [DataRow(20_000u, 4_294_957_296u, true)]
    [DataRow(80_000u, 4_294_957_296u, false)]
    public void AMinuteWithoutKeyOrMouseIsNobodyThere(uint now, uint lastInput, bool there) =>
        Assert.AreEqual(there, WindowsAttention.IsSomeoneThere(now, lastInput));

    [TestMethod]
    public void TheIconShowsItAndAClickOpensThePanel() => WithTheIcon(() =>
    {
        using var desk = new Desk();
        using var area = new NotificationAreaService(desk.Connection);
        int opened = 0;
        area.OpenRequested += () => opened++;

        area.ShowMessage(new TroubleNotice("A title.", "A text.", StatusTone.Warning));
        AssertBalloon(area, "A title.", "A text.", "Warning");
        area.ShowMessage(new TroubleNotice("Another.", "And more.", StatusTone.Danger));
        AssertBalloon(area, "Another.", "And more.", "Error");
        Assert.AreEqual(0, opened);

        ClickMessage();
        Assert.AreEqual(1, opened);
    });

    /// <summary>At sign-in the service comes up after the app, and that is no lost service.</summary>
    [TestMethod]
    public void TheIconSaysThatTheServiceIsStartingBeforeItCallsItOffline() => WithTheIcon(() =>
    {
        long ticks = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        var client = new FakeRuntimeUiClient { IsOnline = false };

        // Its own loop asks once and then rests, so that only this thread touches the icon.
        using var connection = new RuntimeConnection(
            client,
            new ImmediateUiDispatcher(),
            reconnectInterval: TimeSpan.FromHours(1),
            now: () => new DateTimeOffset(Interlocked.Read(ref ticks), TimeSpan.Zero),
            ageCheckInterval: TimeSpan.FromHours(1));
        int polls = 0;
        connection.Updated += () => Interlocked.Increment(ref polls);
        connection.Start();
        Assert.IsTrue(SpinWait.SpinUntil(
            () => Volatile.Read(ref polls) > 0,
            TimeSpan.FromSeconds(5)));
        using var area = new NotificationAreaService(connection);
        Assert.AreEqual("BladeControl \u00B7 Runtime starting", ReadIcon(area, "Text"));

        Interlocked.Add(ref ticks, (RuntimeConnection.StartupGracePeriod * 2).Ticks);
        Poll();
        Assert.AreEqual("BladeControl \u00B7 Runtime offline", ReadIcon(area, "Text"));

        client.IsOnline = true;
        Poll();
        Assert.AreEqual("BladeControl \u00B7 Stopped", ReadIcon(area, "Text"));

        void Poll() => connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
    });

    /// <summary>
    /// After a sleep the icon says what the windows say, and not what was on in the evening. It has no
    /// warning sign then, also when the fans were on their way back.
    /// </summary>
    [TestMethod]
    public void AfterASleepTheIconDoesNotShowWhatWasOnBefore() => WithTheIcon(() =>
    {
        foreach ((string what, string before) in new[]
        {
            ("Dynamic", "Running"), ("Fixed", "Fixed"), ("way back", "Giving the fans back")
        })
        {
            TimeSpan passed = TimeSpan.Zero;
            var start = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            var client = new FakeRuntimeUiClient(() => start + passed);
            using var connection = new RuntimeConnection(
                client,
                new ImmediateUiDispatcher(),
                now: () => start + passed,
                steadyClock: () => passed);
            using var area = new NotificationAreaService(connection);
            Poll();
            if (what == "Fixed")
            {
                client.Status = RuntimeUiSampleData.Status(
                    currentProfile: "Fan/Fixed",
                    effectiveFanTargetRpm: 3500);
            }
            else
            {
                client.StartThermalControlAsync("default", CancellationToken.None).GetAwaiter().GetResult();
                Poll();
            }

            if (what == "way back")
            {
                _ = client.EndWithoutLock(laptopHasTheFans: false, "No answer.");
            }

            Poll();
            Assert.AreEqual($"BladeControl \u00B7 {before}", ReadIcon(area, "Text"));

            passed += TimeSpan.FromHours(8);
            client.IsOnline = false;
            Poll();
            Assert.AreEqual(
                "BladeControl \u00B7 Reading who controls the fans",
                ReadIcon(area, "Text"),
                what);
            Assert.AreSame(Field("_iconIdle"), ((System.Windows.Forms.NotifyIcon)Field("_icon")).Icon, what);

            client.IsOnline = true;
            Poll();
            Assert.AreNotEqual(
                "BladeControl \u00B7 Reading who controls the fans",
                ReadIcon(area, "Text"),
                what);

            void Poll()
            {
                passed += TimeSpan.FromSeconds(0.5);
                connection.PollOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            object Field(string name) => typeof(NotificationAreaService)
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(area)!;
        }
    });

    /// <summary>The menu names the button as the windows do, in the words of its own entries.</summary>
    [TestMethod]
    public void TheMenuNamesWhatAStopEnds() => WithTheIcon(() =>
    {
        foreach (bool afterFixed in new[] { true, false })
        {
            using var desk = new Desk();
            using var area = new NotificationAreaService(desk.Connection);
            Poll();
            Assert.AreEqual("Start Dynamic Cooling", Entry());

            desk.Client.Status = afterFixed
                ? RuntimeUiSampleData.Status(currentProfile: "Fan/Fixed", effectiveFanTargetRpm: 3500)
                : RuntimeUiSampleData.Status(state: "Running", sessionId: Guid.NewGuid());
            Poll();
            Assert.AreEqual(
                afterFixed ? "Start Dynamic Cooling" : "Stop Dynamic Cooling",
                Entry());

            _ = afterFixed
                ? desk.Client.EndFixedWithoutLock(laptopHasTheFans: false, "No answer.")
                : desk.Client.EndWithoutLock(laptopHasTheFans: false, "No answer.");
            Poll();
            Assert.AreEqual(afterFixed ? "Stop Fixed" : "Stop Dynamic Cooling", Entry());

            desk.Client.StopThermalControlAsync(CancellationToken.None).GetAwaiter().GetResult();
            Poll();
            Assert.AreEqual("Start Dynamic Cooling", Entry());

            void Poll() => desk.PollAsync().GetAwaiter().GetResult();

            string? Entry() => ((System.Windows.Forms.ToolStripMenuItem)typeof(NotificationAreaService)
                .GetField("_dynamicItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(area)!).Text;
        }
    });

    /// <summary>After an emergency too, and it names nobody that the app did not see.</summary>
    [TestMethod]
    public void TheMenuNamesWhoWasSeenBeforeAnEmergency() => WithTheIcon(() =>
    {
        foreach ((string seen, string entry) in new[]
        {
            ("Fixed", "Stop Fixed"), ("Dynamic", "Stop Dynamic Cooling"), ("nobody", "Stop fan control")
        })
        {
            using var desk = new Desk();
            using var area = new NotificationAreaService(desk.Connection);
            desk.Client.Status = seen switch
            {
                "Fixed" => RuntimeUiSampleData.Status(
                    currentProfile: "Fan/Fixed",
                    effectiveFanTargetRpm: 3500),
                "Dynamic" => RuntimeUiSampleData.Status(state: "Running", sessionId: Guid.NewGuid()),
                _ => desk.Client.Status
            };
            desk.PollAsync().GetAwaiter().GetResult();
            desk.ReportAsync("EmergencyHandoff", Heat).GetAwaiter().GetResult();
            desk.PollAsync().GetAwaiter().GetResult();
            Assert.AreEqual(entry, ((System.Windows.Forms.ToolStripMenuItem)typeof(NotificationAreaService)
                .GetField("_dynamicItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(area)!).Text);
        }
    });

    /// <summary>Dynamic ends by itself under the pointer, and the press on Stop does not start it again.</summary>
    [TestMethod]
    public void AStopInTheOpenMenuNeverTurnsIntoAStart() => WithTheIcon(() =>
    {
        using var entry = new MenuEntry();
        entry.Report("Running");
        entry.Menu.Show(0, 0);
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);

        entry.Report("Stopped");
        entry.AssertSays("Stop Dynamic Cooling", enabled: false);
        entry.Item.PerformClick();
        Assert.AreEqual(string.Empty, entry.Pressed);

        entry.Report("Running");
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);
        entry.Report("Stopped");
        entry.Menu.Close();
        entry.AssertSays("Start Dynamic Cooling", enabled: true);

        entry.Menu.Show(0, 0);
        entry.AssertSays("Start Dynamic Cooling", enabled: true);
        entry.Item.PerformClick();
        Assert.AreEqual("Start", entry.Pressed);
    });

    /// <summary>Dynamic is started from the command line while the menu is open.</summary>
    [TestMethod]
    public void AStartInTheOpenMenuNeverTurnsIntoAStop() => WithTheIcon(() =>
    {
        using var entry = new MenuEntry();
        entry.Menu.Show(0, 0);
        entry.AssertSays("Start Dynamic Cooling", enabled: true);

        entry.Report("Running");
        entry.AssertSays("Start Dynamic Cooling", enabled: false);
        entry.Item.PerformClick();
        Assert.AreEqual(string.Empty, entry.Pressed);

        entry.Menu.Close();
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);
        entry.Menu.Show(0, 0);
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);
        entry.Item.PerformClick();
        Assert.AreEqual("Stop", entry.Pressed);
    });

    [TestMethod]
    public void AChangeOnItsWayOnlyTurnsTheEntryOfTheOpenMenuGrey() => WithTheIcon(() =>
    {
        using var entry = new MenuEntry();
        entry.Report("Running");
        entry.Menu.Show(0, 0);
        entry.DuringAChange(() => entry.AssertSays("Stop Dynamic Cooling", enabled: false));
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);
        entry.Menu.Close();

        // Opened during the change it says Start, as it always did, and it stays with that.
        entry.DuringAChange(() =>
        {
            entry.AssertSays("Start Dynamic Cooling", enabled: false);
            entry.Menu.Show(0, 0);
        });
        entry.AssertSays("Start Dynamic Cooling", enabled: false);
        entry.Item.PerformClick();
        Assert.AreEqual(string.Empty, entry.Pressed);
        entry.Menu.Close();
        entry.AssertSays("Stop Dynamic Cooling", enabled: true);
    });

    /// <summary>The menu is closed before the press is told, and the state can be another one by then.</summary>
    [DataTestMethod]
    [DataRow("Running", "Running", "Stop")]
    [DataRow("Running", "Stopped", "")]
    [DataRow("Stopped", "Stopped", "Start")]
    [DataRow("Stopped", "Running", "")]
    public void APressToldAfterTheClosingDoesWhatTheEntrySaid(
        string opened,
        string closed,
        string pressed) => WithTheIcon(() =>
    {
        using var entry = new MenuEntry();
        entry.Report(opened);
        bool wasClosedFirst = false;
        entry.Menu.Closed += (_, _) =>
        {
            wasClosedFirst = entry.Pressed.Length == 0;
            entry.Report(closed);
        };
        entry.Menu.Show(0, 0);
        entry.Item.PerformClick();
        Assert.IsTrue(wasClosedFirst);
        Assert.AreEqual(pressed, entry.Pressed);
        entry.AssertSays(
            closed == "Running" ? "Stop Dynamic Cooling" : "Start Dynamic Cooling",
            enabled: true);
    });

    /// <summary>All names of Stop are the same press, so they may change while the menu is open.</summary>
    [TestMethod]
    public void AStopInTheOpenMenuMayGetAnotherNameOfStop() => WithTheIcon(() =>
    {
        using var entry = new MenuEntry();
        entry.Report("Running");
        entry.Menu.Show(0, 0);
        entry.Desk.ReportAsync(RuntimeUiSampleData.Status(
            currentProfile: "Fan/Fixed",
            effectiveFanTargetRpm: 3500)).GetAwaiter().GetResult();
        entry.AssertSays("Stop Dynamic Cooling", enabled: false);

        _ = entry.Desk.Client.EndFixedWithoutLock(laptopHasTheFans: false, "No answer.");
        entry.Desk.PollAsync().GetAwaiter().GetResult();
        entry.AssertSays("Stop Fixed", enabled: true);
        entry.Item.PerformClick();
        Assert.AreEqual("Stop", entry.Pressed);
    });

    /// <summary>The entry of Dynamic in the real menu, and what its presses asked for.</summary>
    private sealed class MenuEntry : IDisposable
    {
        private readonly NotificationAreaService _area;

        internal MenuEntry()
        {
            _area = new NotificationAreaService(Desk.Connection);
            _area.StartCoolingRequested += () => Pressed += "Start";
            _area.StopCoolingRequested += () => Pressed += "Stop";
            Item = (System.Windows.Forms.ToolStripMenuItem)typeof(NotificationAreaService)
                .GetField("_dynamicItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(_area)!;
            Menu = (System.Windows.Forms.ContextMenuStrip)Item.Owner!;
            Report("Stopped");
        }

        internal Desk Desk { get; } = new();

        internal System.Windows.Forms.ToolStripMenuItem Item { get; }

        internal System.Windows.Forms.ContextMenuStrip Menu { get; }

        internal string Pressed { get; private set; } = string.Empty;

        internal void Report(string state) => Desk.ReportAsync(RuntimeUiSampleData.Status(
            state: state,
            sessionId: state == "Running" ? Guid.NewGuid() : null)).GetAwaiter().GetResult();

        /// <summary>Looks while a command of the app is on its way.</summary>
        internal void DuringAChange(Action look) => Desk.Connection.ExecuteAsync((_, _) =>
        {
            look();
            return Task.FromResult(RuntimeCommandOutcome.Ok(string.Empty));
        }).GetAwaiter().GetResult();

        internal void AssertSays(string text, bool enabled)
        {
            Assert.AreEqual(text, Item.Text);
            Assert.AreEqual(enabled, Item.Enabled, text);
        }

        public void Dispose()
        {
            _area.Dispose();
            Desk.Dispose();
        }
    }

    /// <summary>Looks at the real icon, on a thread that can have one.</summary>
    private static void WithTheIcon(Action look)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Makes the addresses of packed resources known without starting an app.
                RuntimeHelpers.RunClassConstructor(typeof(System.Windows.Application).TypeHandle);
                look();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)), "The icon test timed out.");
        Assert.IsNull(failure, failure?.ToString());
    }

    [TestMethod]
    public async Task ThePreviewInventsAnEmergencyOnlyWhenAsked()
    {
        var plain = (FakeRuntimeUiClient)RuntimeClientFactory.Create(["--design"]).Client;
        Assert.IsNull(plain.EmergencyAfter);

        var asked = (FakeRuntimeUiClient)RuntimeClientFactory
            .Create(["--design", "--EMERGENCY"]).Client;
        Assert.AreEqual(TimeSpan.FromSeconds(10), asked.EmergencyAfter);

        RuntimeClientSelection production = RuntimeClientFactory.Create(["--emergency"]);
        (production.Client as IDisposable)?.Dispose();
        Assert.IsFalse(production.IsDesignPreview);
        Assert.IsTrue(production.Client.IsLiveRuntimeChannel);

        using var desk = new Desk();
        desk.Client.EmergencyAfter = TimeSpan.FromHours(1);
        await desk.PollAsync();
        Assert.AreEqual(0, desk.Shown.Count);
        desk.Client.EmergencyAfter = TimeSpan.Zero;
        await desk.PollAsync();
        Assert.AreEqual("Too hot. The laptop now controls the fans.", desk.Shown.Single().Title);
    }

    private static void AssertBalloon(
        NotificationAreaService area,
        string title,
        string text,
        string sign)
    {
        Assert.AreEqual(title, ReadIcon(area, "BalloonTipTitle"));
        Assert.AreEqual(text, ReadIcon(area, "BalloonTipText"));
        Assert.AreEqual(sign, ReadIcon(area, "BalloonTipIcon"));
    }

    private static string? ReadIcon(NotificationAreaService area, string name)
    {
        object icon = typeof(NotificationAreaService)
            .GetField("_icon", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(area)!;
        return icon.GetType().GetProperty(name)!.GetValue(icon)?.ToString();
    }

    /// <summary>Sends the icon's hidden window what Windows sends it for a click on the message.</summary>
    private static void ClickMessage()
    {
        const uint TrayCallback = 0x0800;
        const nint BalloonClicked = 0x0405;
        var windows = new List<nint>();
        EnumThreadWindows(
            GetCurrentThreadId(),
            (window, _) =>
            {
                var name = new StringBuilder(256);
                _ = GetClassName(window, name, name.Capacity);
                if (name.ToString().StartsWith("WindowsForms", StringComparison.Ordinal))
                {
                    windows.Add(window);
                }

                return true;
            },
            0);
        foreach (nint window in windows)
        {
            _ = SendMessage(window, TrayCallback, 0, BalloonClicked);
        }
    }

    private delegate bool WindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint thread, WindowCallback callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>A service that says what it is told to, and a stand-in for Windows.</summary>
    private sealed class Desk : IUserAttention, IDisposable
    {
        private readonly EmergencyNotifier _notifier;

        public Desk()
        {
            Connection = new RuntimeConnection(Client, new ImmediateUiDispatcher());
            _notifier = new EmergencyNotifier(Connection, this, Shown.Add);
        }

        public FakeRuntimeUiClient Client { get; } = new();

        public RuntimeConnection Connection { get; }

        public List<TroubleNotice> Shown { get; } = [];

        public bool IsWindowInFront { get; set; }

        public bool CanSeeMessage { get; set; } = true;

        public Task PollAsync() => Connection.PollOnceAsync(CancellationToken.None);

        public Task ReportAsync(string state, string? emergency = null) =>
            ReportAsync(RuntimeUiSampleData.Status(state: state, emergencyStatus: emergency));

        public Task ReportAsync(RuntimeStatusDto status)
        {
            Client.Status = status;
            return PollAsync();
        }

        public Task<RuntimeCommandOutcome> ApplyAutoAsync() => Connection.ExecuteAsync(
            async (client, token) =>
            {
                RuntimeCommandResultDto result = await client.ApplyFanProfileAsync(
                    new ApplyFanProfileRequest("Auto", null, null),
                    token);
                return RuntimeCommandOutcome.Ok(result.ToString());
            });

        public void Dispose()
        {
            _notifier.Dispose();
            Connection.Dispose();
        }
    }
}
