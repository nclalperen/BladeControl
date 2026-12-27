using System.Runtime.InteropServices;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The switch of the service's record: it shows the service's word and never the press, and it has
/// nothing to do with the fans. And the button that saves the record, which needs no service.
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

    [TestMethod]
    public void TheWordsBesideTheButtonComeFromTheFolder()
    {
        DateTime at = Later.ToLocalTime().DateTime.AddHours(-1);
        string time = at.ToString("d MMM, HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        foreach ((RecordLook look, bool canSave, string words) in new (RecordLook, bool, string)[]
        {
            (new(false, null, null, null), false, "Nothing recorded yet."),
            (new(true, null, null, null), true,
                "No trouble in the record. The file gets up to the last 10 minutes."),
            (new(true, "emergency", at, null), true, $"Last trouble: emergency, {time}."),
            (new(true, "ended", at, null), true,
                $"Last trouble: Fixed or Dynamic ended by itself, {time}."),
            (new(true, "fault", at, null), true, $"Last trouble: a fault, {time}."),
            (new(true, "somethingnew", at, null), true, $"Last trouble: {time}."),
            (new(false, null, null, "Windows refuses it"), false,
                "The record can't be read: Windows refuses it.")
        })
        {
            // Without a service too.
            using var bench = new Bench(new TestFolder { Look = look });
            Assert.AreEqual("Looking for a record…", bench.Record.SaveWords);
            Assert.IsFalse(bench.Record.SaveCommand.CanExecute(null), words);
            bench.ShowSettings();
            Assert.AreEqual(words, bench.Record.SaveWords);
            Assert.AreEqual(canSave, bench.Record.SaveCommand.CanExecute(null), words);
        }

        using var none = new Bench();
        Assert.AreEqual("Nothing recorded yet.", none.Record.SaveWords);
        Assert.IsFalse(none.Record.SaveCommand.CanExecute(null));
    }

    /// <summary>The words change with the time alone, and nothing new is in the folder.</summary>
    [TestMethod]
    public async Task TheFiveMinutesAfterATroubleEndByThemselves()
    {
        const string notOver = " The 5 minutes after it are not over yet.";
        DateTime at = Later.ToLocalTime().DateTime.AddMinutes(-4);
        using var bench = new Bench(
            new TestFolder { Look = new RecordLook(true, "emergency", at, null) },
            hasLoops: true);
        bench.ShowSettings();
        StringAssert.EndsWith(bench.Record.SaveWords, notOver);
        bench.Shell.Connection.Start();
        bench.Advance(61);
        await UiTestWait.UntilAsync(
            () => !bench.Record.SaveWords.EndsWith(notOver, StringComparison.Ordinal));
        StringAssert.StartsWith(bench.Record.SaveWords, "Last trouble: emergency, ");
    }

    [TestMethod]
    public async Task SavingSaysHowItWentAndStays()
    {
        const string path = "C:\\Users\\Somebody\\record.txt";
        const string read = "Read the file before you share it.";
        DateTime trouble = Later.ToLocalTime().DateTime.Date.AddHours(1).AddMinutes(17).AddSeconds(29);
        string again = trouble.Date.AddHours(1).AddMinutes(23)
            .ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        string? copied = null;
        bool isTaken = false;
        var folder = new TestFolder { Look = new RecordLook(true, "emergency", trouble, null) };
        using var bench = new Bench(folder, copyToClipboard: text => copied = isTaken
            ? throw new COMException("It is taken.")
            : text);
        await bench.PollAsync();
        bench.ShowSettings();
        RecordViewModel record = bench.Record;
        Assert.IsFalse(record.HasSaveResult);

        await PressAsync(new SavedRecord(path, null, null));
        Assert.AreEqual($"Saved. The path is on the clipboard. {read}", record.SaveResult);
        Assert.AreEqual(path, copied);
        AssertStands(path, StatusTone.Neutral);

        // A success of the pages ends after eight seconds. This one has a path to be read.
        string? said = record.SaveResult;
        for (int second = 0; second < 9; second++)
        {
            bench.Advance(1);
            await bench.PollAsync();
        }

        Assert.AreEqual(said, record.SaveResult);
        AssertStands(path, StatusTone.Neutral);

        await PressAsync(new SavedRecord(path, trouble.AddMinutes(5), null));
        Assert.AreEqual(
            "Saved, but the 5 minutes after the trouble are not over: save it again after " +
                $"{again}. The path is on the clipboard. {read}",
            record.SaveResult);
        AssertStands(path, StatusTone.Neutral);

        isTaken = true;
        await PressAsync(new SavedRecord(path, null, null));
        Assert.AreEqual(
            $"Saved. The path is not on the clipboard, another program holds it. {read}",
            record.SaveResult);
        AssertStands(path, StatusTone.Neutral);

        await PressAsync(new SavedRecord(null, null, "there is no room on the disk"));
        Assert.AreEqual("Not saved: there is no room on the disk.", record.SaveResult);
        AssertStands(null, StatusTone.Warning);

        async Task PressAsync(SavedRecord saved)
        {
            TaskCompletionSource gate = Gate();
            folder.SaveGate = gate;
            folder.Saved = saved;
            Assert.IsTrue(record.SaveCommand.CanExecute(null));
            record.SaveCommand.Execute(null);
            Assert.AreEqual("Saving…", record.SaveWords);
            Assert.IsFalse(record.SaveCommand.CanExecute(null));
            Assert.IsFalse(record.HasSaveResult, "The last result went with the press.");
            Assert.IsFalse(record.HasSavedPath);
            int looks = folder.Looks;
            gate.SetResult();
            await UiTestWait.UntilAsync(() => !record.SaveCommand.IsRunning);
            Assert.AreEqual(looks + 1, folder.Looks, "It looks again after a save.");
            Assert.AreEqual(record.SaveResult, bench.Shell.ResultAnnouncement, "It is spoken.");
            StringAssert.StartsWith(record.SaveWords, "Last trouble: emergency, ");
        }

        void AssertStands(string? file, StatusTone tone)
        {
            Assert.IsTrue(record.HasSaveResult);
            Assert.AreEqual(file, record.SavedPath);
            Assert.AreEqual(file is not null, record.HasSavedPath);
            Assert.AreEqual(tone, record.SaveResultTone);
        }
    }

    [TestMethod]
    public async Task NothingWaitsForTheDisk()
    {
        // It never answers.
        TaskCompletionSource look = Gate();
        var folder = new TestFolder { LookGate = look, SaveGate = Gate() };
        using var bench = new Bench(folder);
        await bench.PollAsync();
        bench.ShowSettings();
        Assert.AreEqual(1, folder.Looks);
        Assert.AreEqual("Looking for a record…", bench.Record.SaveWords);
        await AssertTheRestGoesOnAsync();

        // Settings comes into view again, and still only one look is under way.
        bench.Shell.SetAdvancedVisibility(false);
        bench.Shell.SetAdvancedVisibility(true);
        bench.Shell.Show(bench.Shell.FansThermal);
        bench.Shell.Show(bench.Shell.Settings);
        Assert.AreEqual(1, folder.Looks);

        folder.Look = new RecordLook(true, null, null, null);
        look.SetResult();
        await UiTestWait.UntilAsync(() => bench.Record.SaveCommand.CanExecute(null));
        bench.Record.SaveCommand.Execute(null);
        Assert.AreEqual("Saving…", bench.Record.SaveWords);
        await AssertTheRestGoesOnAsync();
        Assert.AreEqual("Saving…", bench.Record.SaveWords);

        async Task AssertTheRestGoesOnAsync()
        {
            bench.Shell.Settings.Refresh();
            bool? before = bench.Record.Box;
            bench.Record.Box = before != true;
            Assert.AreEqual(before != true, bench.Record.Box);
            await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
            await bench.PollAsync();
            AsyncRelayCommand stop = bench.Shell.FansThermal.StopDynamicCommand;
            Assert.IsTrue(stop.CanExecute(null));
            int stops = bench.Client.StopThermalRequestCount;
            stop.Execute(null);
            await UiTestWait.UntilAsync(() => !stop.IsRunning);
            Assert.AreEqual(stops + 1, bench.Client.StopThermalRequestCount);
        }
    }

    [TestMethod]
    public async Task NothingIsLookedAtWhileSettingsIsOutOfView()
    {
        var folder = new TestFolder { Look = new RecordLook(true, null, null, null) };
        using var bench = new Bench(folder, hasLoops: true);
        int passed = 0;
        bench.Shell.Connection.TimePassed += () => Interlocked.Increment(ref passed);
        bench.Shell.Connection.Start();

        // The small panel, and then the full window with another place in view.
        await AssertLooksAfterAsync(11, 0);
        bench.OnUiThread(() => bench.Shell.SetAdvancedVisibility(true));
        await AssertLooksAfterAsync(11, 0);

        bench.OnUiThread(() => bench.Shell.Show(bench.Shell.Settings));
        Assert.AreEqual(1, folder.Looks);
        await AssertLooksAfterAsync(9, 1);
        await AssertLooksAfterAsync(2, 2);

        // Hidden, Settings is still the place in view.
        bench.OnUiThread(() => bench.Shell.SetAdvancedVisibility(false));
        await AssertLooksAfterAsync(11, 2);
        bench.OnUiThread(() => bench.Shell.SetAdvancedVisibility(true));
        Assert.AreEqual(3, folder.Looks);

        bench.OnUiThread(() => bench.Shell.Show(bench.Shell.FansThermal));
        await AssertLooksAfterAsync(11, 3);

        async Task AssertLooksAfterAsync(double seconds, int looks)
        {
            bench.Advance(seconds);
            int from = Volatile.Read(ref passed);
            await UiTestWait.UntilAsync(() => Volatile.Read(ref passed) >= from + 3);
            Assert.AreEqual(looks, folder.Looks);
        }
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

    /// <summary>A folder that can take its time, and counts.</summary>
    private sealed class TestFolder : IRecordFolder
    {
        private int _looks;

        internal RecordLook Look { get; set; } = new(false, null, null, null);

        internal SavedRecord Saved { get; set; } = new(null, null, "nothing was set");

        internal TaskCompletionSource? LookGate { get; init; }

        internal TaskCompletionSource? SaveGate { get; set; }

        internal int Looks => Volatile.Read(ref _looks);

        public async Task<RecordLook> LookAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _looks);
            if (LookGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return Look;
        }

        public async Task<SavedRecord> SaveAsync(CancellationToken cancellationToken)
        {
            if (SaveGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return Saved;
        }
    }

    /// <summary>One thing at a time, as on a real UI thread, while the app's own loops run.</summary>
    private sealed class OneAtATime(object door) : IUiDispatcher
    {
        public bool IsOnUiThread => Monitor.IsEntered(door);

        public void Post(Action action)
        {
            lock (door)
            {
                action();
            }
        }
    }

    /// <summary>The app on a clock of its own.</summary>
    private sealed class Bench : IDisposable
    {
        private readonly object _door = new();
        private long _ticks = Later.UtcTicks;

        /// <summary>It moves only for a sleep, so nothing else is a pause of the app.</summary>
        private TimeSpan _steady;

        /// <param name="folder">Where the record is, or null for none.</param>
        /// <param name="hasLoops">Whether the app's own loops are to be started, and look often.</param>
        /// <param name="copyToClipboard">Gets what is copied.</param>
        internal Bench(
            IRecordFolder? folder = null,
            bool hasLoops = false,
            Action<string>? copyToClipboard = null)
        {
            Client = new FakeRuntimeUiClient(Now);
            Shell = new ShellViewModel(
                new RuntimeConnection(
                    Client,
                    hasLoops ? new OneAtATime(_door) : new ImmediateUiDispatcher(),
                    now: Now,
                    ageCheckInterval: hasLoops ? TimeSpan.FromMilliseconds(10) : null,
                    steadyClock: () => _steady),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                copyToClipboard ?? (_ => { }),
                App,
                folder);
        }

        internal AppVersion App { get; } = new(RuntimeUiSampleData.Build);

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        internal RecordViewModel Record => Shell.Settings.Record;

        public void Dispose() => Shell.Dispose();

        internal void Advance(double seconds) =>
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);

        internal void OnUiThread(Action action)
        {
            lock (_door)
            {
                action();
            }
        }

        internal void ShowSettings()
        {
            Shell.SetAdvancedVisibility(true);
            Shell.Show(Shell.Settings);
        }

        internal Task PollAsync()
        {
            // Fresh readings, or the mode is locked for want of them.
            Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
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

        private DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }
}
