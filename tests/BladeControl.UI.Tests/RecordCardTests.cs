using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The switch of the service's record: it shows the service's word and never the press, and it has
/// nothing to do with the fans.
/// </summary>
[TestClass]
public sealed class RecordCardTests
{
    private const string Folder = "folder C:\\ProgramData\\BladeControl";
    private const string Cannot = "This service can't write a record.";
    private const string Silent = "The service does not answer.";
    private const string Refusal = "The service is busy.";

    private static readonly DateTimeOffset Start = new(2026, 12, 27, 0, 21, 40, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Start.AddMinutes(8);

    /// <summary>Every row of the plan's table, and every reason.</summary>
    private static readonly State[] States =
    [
        new("connecting", bench => Task.CompletedTask, RecordKind.NotKnownYet, null, false,
            "Not known yet.", StatusTone.Muted, "Not known yet", null),
        new("just woken", bench => bench.SleepAsync(), RecordKind.NotKnownYet, null, false,
            "Not known yet.", StatusTone.Muted, "Not known yet", null),
        new("offline", bench => bench.LoseAsync(), RecordKind.NoAnswer, null, false,
            "Not known: the service does not answer.", StatusTone.Muted, "Not known", Silent),
        new("silent", bench => bench.FallSilentAsync(), RecordKind.NoAnswer, null, false,
            "Not known: the service does not answer.", StatusTone.Muted, "Not known", Silent),
        new("writes none", bench => bench.BeOldAsync(RuntimeUiSampleData.Build), RecordKind.CannotRecord,
            false, false, Cannot, StatusTone.Muted, "Not available", Cannot),
        new("another build", bench => bench.BeOldAsync("0.0.9+another"), RecordKind.CannotRecord,
            false, false, $"{Cannot} ABOUT says what to do.", StatusTone.Muted, "Not available", Cannot),
        new("no build", bench => bench.BeOldAsync(null), RecordKind.CannotRecord,
            false, false, $"{Cannot} ABOUT says what to do.", StatusTone.Muted, "Not available", Cannot),
        Says("on", new RecordStatus(true, true, Start, Later), RecordKind.On, true,
            $"On since {Local(Start)}. Last written {Local(Later)}.", "On",
            $"Since {Local(Start)}. Last written {Local(Later)}."),
        Says("on, nothing written yet", new RecordStatus(true, true, Start), RecordKind.On, true,
            $"On since {Local(Start)}.", "On", $"Since {Local(Start)}."),
        Says("on, no start", new RecordStatus(true, true, null, Later), RecordKind.On, true,
            $"On. Last written {Local(Later)}.", "On", $"Last written {Local(Later)}."),
        Says("on, no times", new RecordStatus(true, true), RecordKind.On, true, "On.", "On", null),
        Fails(RecordStatus.DiskFull, "less than 500 MB are free on the disk",
            "Less than 500 MB are free on the disk."),
        Fails(RecordStatus.ForeignFolder, $"the {Folder} belongs to somebody else",
            $"The {Folder} belongs to somebody else."),
        Fails(RecordStatus.Link, $"the {Folder} is a link to another place",
            $"The {Folder} is a link to another place."),
        Fails(RecordStatus.OthersMayWrite, $"others may write in the {Folder}",
            $"Others may write in the {Folder}."),
        Fails(RecordStatus.CannotDelete, "old files of the record can't be deleted",
            "Old files of the record can't be deleted."),
        Fails(RecordStatus.DiskSilent, "the disk does not answer", "The disk does not answer."),
        Fails(RecordStatus.Refused, "Windows refuses it", "Windows refuses it (IOException).",
            "IOException"),
        Fails("SomethingNew", "the service names a reason that this app does not know",
            "The service names a reason that this app does not know (SomethingNew)."),
        Fails("SomethingNew", "the service names a reason that this app does not know",
            "The service names a reason that this app does not know (SomethingNew, IOException).",
            "IOException"),
        Says("turning on", new RecordStatus(true, false), RecordKind.TurningOn, null,
            "Turning on…", "Turning on…", null),
        Says("turning off", new RecordStatus(false, true, Start, Later), RecordKind.TurningOff, false,
            "Turning off…", "Turning off…", null),
        Says("off", new RecordStatus(false, false), RecordKind.Off, false, "Off.", "Off", null)
    ];

    [TestMethod]
    public async Task EveryStateHasItsBoxAndItsWords()
    {
        foreach (State state in States)
        {
            using var bench = new Bench();
            await state.Arrange(bench);
            bench.Shell.Settings.Refresh();
            Assert.AreEqual(
                state.Kind,
                RecordState.For(bench.Shell.Connection, bench.App).Kind,
                state.Name);
            Assert.AreEqual(state.Box, bench.Record.Box, state.Name);
            Assert.AreEqual(state.CanSwitch, bench.Record.CanSwitch, state.Name);
            Assert.AreEqual(state.Words, bench.Record.Words, state.Name);
            Assert.AreEqual(state.Tone, bench.Record.Tone, state.Name);
            Assert.AreEqual(state.Kind == RecordKind.NotRecording, bench.Record.CanTryAgain, state.Name);
        }

        CollectionAssert.AreEquivalent(
            Enum.GetValues<RecordKind>(),
            States.Select(state => state.Kind).Distinct().ToArray(),
            "A kind is missing here.");
    }

    [TestMethod]
    public async Task TheCardAndDiagnosticsNeverDisagree()
    {
        foreach (State state in States)
        {
            using var bench = new Bench();
            await state.Arrange(bench);
            DiagnosticItem row = bench.Shell.Row("Record");
            Assert.AreEqual(state.Row, row.Value, state.Name);
            Assert.AreEqual(state.Detail, row.Detail, state.Name);
            Assert.AreEqual(state.Tone, row.Tone, state.Name);
            StringAssert.Contains(
                bench.Shell.Diagnostics.BuildDiagnosticsText(),
                $"  Record: {state.Row}{Environment.NewLine}" +
                    (state.Detail is null ? "" : $"    {state.Detail}{Environment.NewLine}"),
                state.Name);
        }
    }

    /// <summary>Both places are in view together, so the row follows an order at once as well.</summary>
    [TestMethod]
    public async Task AnOrderOnItsWayIsOnDiagnosticsToo()
    {
        using var bench = new Bench();
        await bench.PollAsync();
        bench.Shell.SetPlacesInView([bench.Shell.Diagnostics, bench.Shell.Settings]);
        TaskCompletionSource gate = Gate();
        bench.Client.RecordGate = gate;
        bench.Record.Box = true;
        Assert.AreEqual("Turning on…", bench.Record.Words);
        Assert.AreEqual("Turning on…", RowNow());

        // The card comes after the row.
        gate.SetResult();
        await UiTestWait.UntilAsync(() => bench.Record.Words.StartsWith("On", StringComparison.Ordinal));
        Assert.AreEqual("On", RowNow());

        // Without reading the page again, as the other tests do.
        string RowNow() => bench.Shell.Diagnostics.Groups
            .SelectMany(group => group.Items)
            .Single(item => item.Label == "Record")
            .Value;
    }

    [TestMethod]
    public async Task ThePressLocksNothingElse()
    {
        using var bench = new Bench();
        await bench.PollAsync();
        Assert.IsTrue(bench.Shell.Performance.TrySelectMode("Silent"));
        Assert.IsTrue(bench.Shell.FansThermal.ApplyFirmwareAutoCommand.CanExecute(null));
        long sent = bench.Shell.Connection.CommandsSent;

        TaskCompletionSource gate = Gate();
        bench.Client.RecordGate = gate;
        bench.Record.Box = true;
        Assert.IsFalse(bench.Shell.Connection.IsCommandInFlight);
        Assert.IsTrue(bench.Shell.FansThermal.ApplyFirmwareAutoCommand.CanExecute(null));
        Assert.IsTrue(bench.Shell.Performance.ApplyCommand.CanExecute(null));
        Assert.AreEqual(sent, bench.Shell.Connection.CommandsSent);

        // The box still shows the service's word, and a second press sends nothing.
        Assert.AreEqual(false, bench.Record.Box);
        Assert.IsTrue(bench.Record.CanSwitch, "A locked box loses the keyboard.");
        bench.Record.Box = true;
        CollectionAssert.AreEqual(new[] { true }, bench.Client.RecordRequests);

        // Dynamic starts and stops meanwhile.
        await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
        await bench.PollAsync();
        AsyncRelayCommand stop = bench.Shell.FansThermal.StopDynamicCommand;
        Assert.IsTrue(stop.CanExecute(null));
        stop.Execute(null);
        await UiTestWait.UntilAsync(() => !stop.IsRunning);
        Assert.AreEqual(1, bench.Client.StopThermalRequestCount);
        Assert.AreEqual("Turning on…", bench.Record.Words, "The order is still on its way.");

        gate.SetResult();
        await UiTestWait.UntilAsync(() => bench.Record.Box == true);
    }

    [TestMethod]
    public async Task ADashTurnsItOffAndTryAgainTurnsItOn()
    {
        using var bench = new Bench();
        var failed = new RecordStatus(true, false, WhyNot: RecordStatus.DiskSilent);
        await bench.SayAsync(failed);
        Assert.IsNull(bench.Record.Box);

        // What WPF makes of a press on a dash.
        bench.Record.Box = false;
        CollectionAssert.AreEqual(new[] { false }, bench.Client.RecordRequests);
        Assert.AreEqual("Off.", bench.Record.Words);
        Assert.IsFalse(bench.Record.CanTryAgain);

        await bench.SayAsync(failed);
        Assert.IsTrue(bench.Record.CanTryAgain);
        Assert.IsTrue(bench.Record.TryAgainCommand.CanExecute(null));
        bench.Client.RecordWhenOn = new RecordStatus(true, false);
        bench.Record.TryAgainCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { false, true }, bench.Client.RecordRequests);

        // The button stays, only locked, until the record is on.
        Assert.AreEqual("Turning on…", bench.Record.Words);
        Assert.IsTrue(bench.Record.CanTryAgain);
        Assert.IsFalse(bench.Record.TryAgainCommand.CanExecute(null));
        await bench.SayAsync(new RecordStatus(true, true, Start, Later));
        Assert.IsFalse(bench.Record.CanTryAgain);
        Assert.AreEqual(true, bench.Record.Box);
    }

    [TestMethod]
    public async Task ARefusalStaysUntilTheNextPressAndTheBoxFollowsTheService()
    {
        using var bench = new Bench();
        await bench.PollAsync();
        bench.Client.RefusesRecordWith = Refusal;
        bench.Record.Box = true;
        Assert.AreEqual($"Could not turn the record on. {Refusal}", bench.Record.SwitchResult);
        Assert.IsTrue(bench.Record.HasSwitchResult);
        Assert.AreEqual(false, bench.Record.Box, "The press is not the service's word.");
        Assert.AreEqual("Off.", bench.Record.Words);

        // A success of the pages ends after eight seconds. This is none.
        for (int second = 0; second < 9; second++)
        {
            bench.Advance(1);
            await bench.PollAsync();
        }

        Assert.AreEqual($"Could not turn the record on. {Refusal}", bench.Record.SwitchResult);

        bench.Client.RefusesRecordWith = null;
        bench.Record.Box = true;
        Assert.IsNull(bench.Record.SwitchResult);
        Assert.IsFalse(bench.Record.HasSwitchResult);
        Assert.AreEqual(true, bench.Record.Box);

        bench.Client.RefusesRecordWith = Refusal;
        bench.Record.Box = false;
        Assert.AreEqual($"Could not turn the record off. {Refusal}", bench.Record.SwitchResult);
        Assert.AreEqual(true, bench.Record.Box);
    }

    [TestMethod]
    public async Task AServiceThatDoesNotAnswerIsGivenUp()
    {
        using var bench = new Bench();
        await bench.PollAsync();
        RuntimeConnection connection = bench.Shell.Connection;
        bench.Client.RecordGate = Gate();
        Task<RuntimeCommandOutcome> order =
            connection.SetRecordAsync(on: true, giveUpAfter: TimeSpan.FromMilliseconds(200));
        Assert.AreEqual("Turning on…", bench.Record.Words);
        RuntimeCommandOutcome outcome = await order.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(outcome.Succeeded);
        Assert.AreEqual("The service did not answer.", outcome.Message);
        Assert.AreEqual("Off.", bench.Record.Words);

        // Closing the app is no failure of the service.
        using var closing = new CancellationTokenSource();
        order = connection.SetRecordAsync(on: true, closing.Token);
        closing.Cancel();
        try
        {
            _ = await order;
            Assert.Fail("It should have been cancelled.");
        }
        catch (OperationCanceledException cancelled)
        {
            Assert.IsTrue(cancelled.CancellationToken.IsCancellationRequested);
        }

        // The service is gone, and the app notices it with this press.
        bench.Client.RecordGate = null;
        bench.Client.IsOnline = false;
        bench.Record.Box = true;
        Assert.AreEqual(
            "Could not turn the record on. The service did not answer.",
            bench.Record.SwitchResult);
        Assert.IsFalse(connection.IsOnline);
        Assert.AreEqual("Not known: the service does not answer.", bench.Record.Words);

        outcome = await connection.SetRecordAsync(on: true);
        Assert.AreEqual("The service did not answer.", outcome.Message);
    }

    [TestMethod]
    public async Task AnOldAnswerIsNotShownAsNow()
    {
        using var bench = new Bench();
        await bench.SayAsync(new RecordStatus(true, true, Start, Later));
        Assert.AreEqual(true, bench.Record.Box);

        bench.Advance(26);
        bench.Shell.Settings.Refresh();
        Assert.IsNull(bench.Record.Box);
        Assert.IsFalse(bench.Record.CanSwitch);
        Assert.AreEqual("Not known: the service does not answer.", bench.Record.Words);
        Assert.AreEqual("Not known", bench.Shell.Row("Record").Value);

        await bench.PollAsync();
        Assert.AreEqual(true, bench.Record.Box);
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The day and the time as this computer has them.</summary>
    private static string Local(DateTimeOffset time) =>
        time.ToLocalTime().ToString("d MMM, HH:mm", System.Globalization.CultureInfo.CurrentCulture);

    private static State Says(
        string name,
        RecordStatus record,
        RecordKind kind,
        bool? box,
        string words,
        string row,
        string? detail) =>
        new(name, bench => bench.SayAsync(record), kind, box, true, words, StatusTone.Neutral, row, detail);

    private static State Fails(string whyNot, string reason, string detail, string? type = null) => new(
        $"{whyNot} {type}",
        bench => bench.SayAsync(new RecordStatus(true, false, WhyNot: whyNot, WhyNotDetail: type)),
        RecordKind.NotRecording,
        null,
        true,
        $"Not recording: {reason}.",
        StatusTone.Warning,
        "Not recording",
        detail);

    private sealed record State(
        string Name,
        Func<Bench, Task> Arrange,
        RecordKind Kind,
        bool? Box,
        bool CanSwitch,
        string Words,
        StatusTone Tone,
        string Row,
        string? Detail);

    /// <summary>The app on a clock of its own.</summary>
    private sealed class Bench : IDisposable
    {
        private DateTimeOffset _now = Later;

        /// <summary>It moves only for a sleep, so nothing else is a pause of the app.</summary>
        private TimeSpan _steady;

        internal Bench()
        {
            Client = new FakeRuntimeUiClient(() => _now);
            Shell = new ShellViewModel(
                new RuntimeConnection(
                    Client,
                    new ImmediateUiDispatcher(),
                    now: () => _now,
                    steadyClock: () => _steady),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { },
                App);
        }

        internal AppVersion App { get; } = new(RuntimeUiSampleData.Build);

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        internal RecordViewModel Record => Shell.Settings.Record;

        public void Dispose() => Shell.Dispose();

        internal void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds);

        internal Task PollAsync()
        {
            // Fresh readings, or the mode is locked for want of them.
            Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: _now);
            Client.Status = Client.Status with { LatestAuthoritativeTelemetry = Client.TelemetrySample };
            return Shell.Connection.PollOnceAsync(CancellationToken.None);
        }

        internal Task SayAsync(RecordStatus record)
        {
            Client.Status = Client.Status with { Record = record };
            return PollAsync();
        }

        internal Task BeOldAsync(string? build)
        {
            Client.IsOldService = true;
            Client.Status = Client.Status with { RuntimeBuild = build };
            return PollAsync();
        }

        internal async Task LoseAsync()
        {
            await PollAsync();
            Client.IsOnline = false;
            await PollAsync();
        }

        internal async Task FallSilentAsync()
        {
            await SayAsync(new RecordStatus(true, true, Start, Later));
            Advance(26);
        }

        /// <summary>A night passes, and the first question after it fails.</summary>
        internal async Task SleepAsync()
        {
            await SayAsync(new RecordStatus(true, true, Start, Later));
            _steady += TimeSpan.FromHours(8);
            Advance(TimeSpan.FromHours(8).TotalSeconds);
            Client.IsOnline = false;
            await PollAsync();
            Assert.IsTrue(Shell.Connection.IsAfterWaking);
        }
    }
}
