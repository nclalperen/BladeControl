using System.Collections.Specialized;
using System.ComponentModel;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// After each change the app reads the laptop anew and claims nothing until the answer is there. The
/// words beside the choices, the row in Diagnostics and the fan tile say so in that moment, and "Not
/// known" only when it really is not known.
/// </summary>
[TestClass]
public sealed class ModeBeingReadTests
{
    private const string Reading = "Reading…";
    private const string NotKnown = "Not known";
    private const string AskedFor = "RPM, asked for";

    /// <param name="before">What is on.</param>
    /// <param name="press">What is pressed.</param>
    /// <param name="isOldService">One that does not watch a Fixed.</param>
    /// <param name="mode">The words beside "Performance" while the laptop is being read.</param>
    /// <param name="cooling">The words beside "Cooling" then.</param>
    /// <param name="tile">The small word of the fan tile then.</param>
    [DataTestMethod]
    [DataRow("Firmware", "Silent", false, Reading, Reading, "reading")]
    [DataRow("Firmware", "Custom", false, Reading, Reading, "reading")]
    [DataRow("Firmware", "Fixed", false, Reading, Reading, "reading")]
    [DataRow("Firmware", "Dynamic", false, null, null, AskedFor)]
    [DataRow("Fixed", "Firmware", false, Reading, null, AskedFor)]
    [DataRow("Fixed", "Silent", false, Reading, null, AskedFor)]
    [DataRow("Dynamic", "Stop", false, Reading, Reading, "reading")]
    [DataRow("Dynamic", "Silent", false, Reading, null, AskedFor)]
    [DataRow("Firmware", "Silent", true, Reading, Reading, "reading")]
    [DataRow("Firmware", "Fixed", true, Reading, Reading, "reading")]
    [DataRow("Fixed", "Firmware", true, Reading, Reading, AskedFor)]
    [DataRow("Fixed", "Silent", true, Reading, Reading, AskedFor)]
    [DataRow("Dynamic", "Stop", true, Reading, Reading, "reading")]
    public async Task AfterAPressTheWordsSayReadingUntilTheAnswerIsThere(
        string before,
        string press,
        bool isOldService,
        string? mode,
        string? cooling,
        string tile)
    {
        using Bench bench = await Bench.InAsync(before, isOldService);
        bench.Screen.Forget();
        AsyncRelayCommand command = await bench.PressAndHoldTheReadingAsync(press);

        bench.Screen.AssertShows(mode, cooling, tile);
        Assert.AreEqual(mode ?? "Balanced", bench.Shell.Row("Performance").Value);

        bench.ReleaseTheReading();
        await UiTestWait.UntilAsync(() => !command.IsRunning);
        bench.Screen.AssertNeverSaid(NotKnown);
        AssertKnown(bench);
    }

    /// <summary>While the command itself runs the word is still "Changing…".</summary>
    [TestMethod]
    public async Task WhileTheCommandRunsItIsStillBeingChanged()
    {
        using Bench bench = await Bench.InAsync("Firmware");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.CommandGate = gate;
        AsyncRelayCommand command = bench.Press("Silent");
        await UiTestWait.UntilAsync(() => bench.Client.PerformanceRequests.Count == 1);

        bench.Screen.AssertShows("Changing…", "Changing…", "reading");
        Assert.AreEqual("Changing…", bench.Shell.Row("Performance").Value);

        gate.SetResult();
        await UiTestWait.UntilAsync(() => !command.IsRunning);
        AssertKnown(bench);
    }

    /// <summary>
    /// The laptop has been read, but not yet the status that says what was asked of the fans. The words
    /// change at the moment the reading ends, and not with the next poll.
    /// </summary>
    [DataTestMethod]
    [DataRow("Firmware", "Silent", null, "the laptop decides")]
    [DataRow("Firmware", "Fixed", Reading, "reading")]
    [DataRow("Fixed", "Firmware", Reading, "reading")]
    public async Task TheWordsFollowTheReadingAtOnce(
        string before,
        string press,
        string? cooling,
        string tile)
    {
        using Bench bench = await Bench.InAsync(before);
        AsyncRelayCommand command = await bench.PressAndHoldTheReadingAsync(press);
        var status = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bench.Client.StatusGate = status;
        bench.ReleaseTheReading();
        await UiTestWait.UntilAsync(() => bench.Client.IsStatusHeld);

        bench.Screen.AssertShows(null, cooling, tile);
        Assert.AreEqual(press == "Silent" ? "Silent" : "Balanced", bench.Screen.ModeInDiagnostics);
        Assert.AreEqual(
            cooling is null ? "The laptop controls the fans." : "Reading who controls the fans.",
            bench.Shell.FirstLine.Title);
        Assert.AreEqual(
            press == "Silent" ? ChoiceMark.InUse : ChoiceMark.NotInUse,
            bench.Small.SilentMark);

        bench.Client.StatusGate = null;
        status.SetResult();
        await UiTestWait.UntilAsync(() => !command.IsRunning);
        AssertKnown(bench);
    }

    [DataTestMethod]
    [DataRow("Firmware", "Silent", NotKnown, "not known")]
    [DataRow("Firmware", "Fixed", null, AskedFor)]
    [DataRow("Dynamic", "Silent", null, AskedFor)]
    [DataRow("Dynamic", "Stop", NotKnown, "not known")]
    public async Task AReadingThatFailsIsNotKnown(
        string before,
        string press,
        string? cooling,
        string tile)
    {
        using Bench bench = await Bench.InAsync(before);
        AsyncRelayCommand command = await bench.PressAndHoldTheReadingAsync(press);
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        bench.ReleaseTheReading();
        await UiTestWait.UntilAsync(() => !command.IsRunning);

        bench.Screen.AssertShows(NotKnown, cooling, tile);
        Assert.AreEqual(NotKnown, bench.Screen.ModeInDiagnostics);

        await bench.PollFor(2);
        bench.Screen.AssertShows(NotKnown, cooling, tile);

        bench.Client.RejectReadsWith = null;
        await bench.PollFor(10.5);
        AssertKnown(bench);
    }

    /// <summary>The service hangs while the laptop is being read, so no answer is on its way.</summary>
    [DataTestMethod]
    [DataRow("Firmware")]
    [DataRow("Dynamic")]
    public async Task AReadingWithoutAnAnswerIsNotKnownOnceTheServiceIsSilent(string before)
    {
        using Bench bench = await Bench.InAsync(before);
        AsyncRelayCommand command = await bench.PressAndHoldTheReadingAsync("Silent");
        bench.FallSilent();

        bench.Screen.AssertShows(NotKnown, NotKnown, "not known");
        Assert.AreEqual(NotKnown, bench.Shell.Row("Performance").Value);

        bench.ReleaseTheReading();
        await UiTestWait.UntilAsync(() => !command.IsRunning);
    }

    [DataTestMethod]
    [DataRow("Firmware", Reading)]
    [DataRow("Fixed", null)]
    [DataRow("Dynamic", null)]
    public async Task AfterOpeningTheWordsSayReadingUntilTheAnswerIsThere(
        string on,
        string? cooling)
    {
        using Bench bench = await Bench.NotAskedYetAsync(on);
        bench.Screen.AssertShows(Reading, Reading, "runtime starting");
        Assert.AreEqual(Reading, bench.Shell.Row("Performance").Value);

        bench.HoldReadings();
        Task poll = bench.Shell.Connection.PollOnceAsync(CancellationToken.None);
        await UiTestWait.UntilAsync(() => bench.Client.IsReadHeld);
        bench.Screen.AssertShows(Reading, cooling, on == "Firmware" ? "reading" : AskedFor);
        Assert.AreEqual(Reading, bench.Screen.ModeInDiagnostics);

        bench.ReleaseTheReading();
        await poll;
        bench.Screen.AssertNeverSaid(NotKnown);
        AssertKnown(bench);
    }

    [DataTestMethod]
    [DataRow("Firmware", true)]
    [DataRow("Dynamic", true)]
    [DataRow("Firmware", false)]
    public async Task AfterOpeningWithoutAnAnswerItIsNotKnown(string on, bool isThere)
    {
        using Bench bench = await Bench.NotAskedYetAsync(on);
        bench.Client.IsOnline = isThere;
        bench.Client.RejectReadsWith = "The laptop did not answer.";
        await bench.PollFor(0.5);

        Assert.AreEqual(NotKnown, bench.Shell.Performance.Note);
        Assert.AreEqual(on == "Dynamic" ? null : NotKnown, bench.Shell.FansThermal.Note);
        Assert.AreEqual(NotKnown, bench.Shell.Row("Performance").Value);
    }

    /// <summary>The window was closed for a while, and nobody has looked since.</summary>
    [TestMethod]
    public async Task AfterTheWindowIsOpenedAgainTheWordsSayReading()
    {
        using Bench bench = await Bench.InAsync("Firmware");
        bench.Shell.Connection.SetWindowOnScreen(false);
        await bench.PollFor(30);
        bench.Shell.Connection.SetWindowOnScreen(true);

        bench.Screen.AssertShows(Reading, Reading, "reading");
        Assert.AreEqual(Reading, bench.Screen.ModeInDiagnostics);

        await bench.PollFor(0.5);
        AssertKnown(bench);
    }

    /// <summary>
    /// The answer is there, and it says that the two halves of the laptop disagree, or that a fan is in
    /// Manual that nobody has set.
    /// </summary>
    [TestMethod]
    public async Task AnAnswerThatDoesNotFitIsNotKnown()
    {
        using Bench bench = await Bench.InAsync("Firmware");
        bench.Client.PerformanceState = bench.Client.PerformanceState with
        {
            Mode = new RuntimeModeDto("Silent", "Auto", "Balanced", "Manual")
        };
        await bench.PollFor(10.5);

        bench.Screen.AssertShows(NotKnown, NotKnown, "not known");
        Assert.AreEqual(NotKnown, bench.Screen.ModeInDiagnostics);
        Assert.AreEqual(StatusTone.Warning, bench.Small.FanTone);
    }

    private static void AssertKnown(Bench bench)
    {
        Assert.IsNull(bench.Screen.Mode);
        Assert.IsNull(bench.Screen.Cooling);
        foreach (string caption in new[] { bench.Screen.SmallTile, bench.Screen.FullTile })
        {
            Assert.IsTrue(caption is AskedFor or "the laptop decides", caption);
        }

        Assert.IsTrue(
            bench.Screen.ModeInDiagnostics is "Balanced" or "Silent" or "Custom",
            bench.Screen.ModeInDiagnostics);
    }

    /// <summary>
    /// What stands on the screen by the notifications alone, as a binding would have it, and everything
    /// that has stood there whenever the UI thread was done with something.
    /// </summary>
    private sealed class Screen : IUiDispatcher
    {
        private readonly object _sync = new();
        private readonly HashSet<string> _said = new(StringComparer.OrdinalIgnoreCase);
        private Bench? _bench;

        public bool IsOnUiThread => true;

        internal string? Mode { get; private set; }

        internal string? Cooling { get; private set; }

        internal string SmallTile { get; private set; } = string.Empty;

        internal string FullTile { get; private set; } = string.Empty;

        internal string ModeInDiagnostics { get; private set; } = string.Empty;

        public void Post(Action action)
        {
            lock (_sync)
            {
                action();
                TakeDown();
            }
        }

        internal void Show(Bench bench)
        {
            _bench = bench;
            Follow(bench.Shell.Performance, nameof(PerformanceViewModel.Note), () =>
                Mode = bench.Shell.Performance.Note);
            Follow(bench.Shell.FansThermal, nameof(FansThermalViewModel.Note), () =>
                Cooling = bench.Shell.FansThermal.Note);
            Follow(bench.Small, nameof(CompactControlViewModel.FanCaption), () =>
                SmallTile = bench.Small.FanCaption);
            Follow(bench.Full, nameof(CompactControlViewModel.FanCaption), () =>
                FullTile = bench.Full.FanCaption);
            bench.Shell.Diagnostics.CoolingAndPerformance.Items.CollectionChanged += (_, args) =>
            {
                if (args is { Action: NotifyCollectionChangedAction.Add, NewItems: [DiagnosticItem row] } &&
                    row.Label == "Performance")
                {
                    ModeInDiagnostics = row.Value;
                }
            };
            bench.Shell.Diagnostics.Refresh();

            // The same rows again are not added again.
            ModeInDiagnostics = bench.Shell.Diagnostics.CoolingAndPerformance.Items
                .Single(row => row.Label == "Performance").Value;
            Forget();

            static void Follow(INotifyPropertyChanged source, string property, Action show)
            {
                source.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == property)
                    {
                        show();
                    }
                };
                show();
            }
        }

        internal void Forget()
        {
            lock (_sync)
            {
                _said.Clear();
                TakeDown();
            }
        }

        internal void AssertShows(string? mode, string? cooling, string tile)
        {
            lock (_sync)
            {
                Assert.AreEqual(mode, Mode, "Beside Performance");
                Assert.AreEqual(cooling, Cooling, "Beside Cooling");
                Assert.AreEqual(tile, SmallTile, "The tile of the small panel");
                Assert.AreEqual(tile, FullTile, "The tile of the full window");
            }
        }

        internal void AssertNeverSaid(string words)
        {
            lock (_sync)
            {
                TakeDown();
                Assert.IsFalse(_said.Contains(words), string.Join(", ", _said));
            }
        }

        private void TakeDown()
        {
            if (_bench is not null)
            {
                _said.UnionWith(
                    [Mode ?? string.Empty, Cooling ?? string.Empty, SmallTile, FullTile, ModeInDiagnostics]);
            }
        }
    }

    /// <summary>Both windows on one sample service, with a clock of their own.</summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        private TaskCompletionSource? _reading;

        private Bench()
        {
            // The tile here is the one of a service that does not read the real fan speed.
            Client = new FakeRuntimeUiClient(Now) { SaysFanSpeed = false };
            Shell = new ShellViewModel(
                new RuntimeConnection(Client, Screen, now: Now),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
            Shell.SetPlacesInView([Shell.Diagnostics]);
            Shell.Connection.SetWindowOnScreen(true);
        }

        internal FakeRuntimeUiClient Client { get; }

        internal Screen Screen { get; } = new();

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        /// <summary>The app has just been opened, and the service has not been asked anything.</summary>
        internal static async Task<Bench> NotAskedYetAsync(string on, bool isOldService = false)
        {
            var bench = new Bench();
            bench.Client.IsOldService = isOldService;
            if (on == "Dynamic")
            {
                await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
            }
            else if (on == "Fixed")
            {
                await bench.Client.ApplyFanProfileAsync(
                    new ApplyFanProfileRequest("Fixed", 3500, 3500),
                    CancellationToken.None);
            }

            bench.Screen.Show(bench);
            return bench;
        }

        internal static async Task<Bench> InAsync(string on, bool isOldService = false)
        {
            Bench bench = await NotAskedYetAsync(on, isOldService);
            await bench.PollFor(3);
            AssertKnown(bench);
            return bench;
        }

        internal AsyncRelayCommand Press(string what)
        {
            FansThermalViewModel fans = Shell.FansThermal;
            AsyncRelayCommand command = what switch
            {
                "Firmware" => fans.ApplyFirmwareAutoCommand,
                "Fixed" => fans.ApplyFixedCommand,
                "Dynamic" => fans.StartDynamicCommand,
                "Stop" => fans.StopDynamicCommand,
                _ => Shell.Performance.ApplyCommand
            };
            if (what is "Silent" or "Custom")
            {
                Assert.IsTrue(Shell.Performance.TrySelectMode(what));
            }

            Assert.IsTrue(command.CanExecute(null));
            command.Execute(null);
            return command;
        }

        /// <summary>The command is over, and the app is reading what became of the laptop.</summary>
        internal async Task<AsyncRelayCommand> PressAndHoldTheReadingAsync(string what)
        {
            HoldReadings();
            AsyncRelayCommand command = Press(what);
            await UiTestWait.UntilAsync(() => Client.IsReadHeld);
            return command;
        }

        internal void HoldReadings()
        {
            _reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Client.ReadGate = _reading;
        }

        internal void ReleaseTheReading()
        {
            Client.ReadGate = null;
            _reading?.TrySetResult();
        }

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(0.5).Ticks);
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>The service hangs. The screens are told as the app's own loop does it.</summary>
        internal void FallSilent()
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(26).Ticks);
            Shell.Performance.Refresh();
            Shell.FansThermal.Refresh();
            Shell.Diagnostics.Refresh();
            Small.Refresh();
            Full.Refresh();
            Assert.IsTrue(Shell.Connection.IsOnline);
            Assert.IsFalse(Shell.Connection.ServiceAnswers);
        }

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public void Dispose()
        {
            ReleaseTheReading();
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }
    }
}
