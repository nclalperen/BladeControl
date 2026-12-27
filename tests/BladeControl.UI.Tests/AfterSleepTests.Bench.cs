using System.ComponentModel;
using System.Reflection;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

public sealed partial class AfterSleepTests
{
    /// <summary>
    /// Both windows on one sample service, with the clock of the day and one that nobody can set.
    /// </summary>
    private sealed class Bench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        private long _steadyTicks = TimeSpan.FromDays(3).Ticks;
        private long _timePassed;

        /// <param name="hasLoops">
        /// Whether the app's own loops are to be started later. They are quick then, and only this
        /// clock says how much time has passed.
        /// </param>
        internal Bench(bool hasLoops = false)
        {
            TimeSpan? quick = hasLoops ? TimeSpan.FromMilliseconds(5) : null;

            // The tile here is the one of a service that does not read the real fan speed.
            Client = new FakeRuntimeUiClient(Now) { SaysFanSpeed = false };
            var connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                pollInterval: quick,
                reconnectInterval: quick,
                now: Now,
                ageCheckInterval: quick,
                steadyClock: () => TimeSpan.FromTicks(Interlocked.Read(ref _steadyTicks)));
            connection.TimePassed += () => Interlocked.Increment(ref _timePassed);
            Shell = new ShellViewModel(
                connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Small = new CompactControlViewModel(Shell);
            Full = new CompactControlViewModel(Shell, isInFullWindow: true);
            Shell.Connection.SetWindowOnScreen(true);
        }

        internal FakeRuntimeUiClient Client { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel Small { get; }

        internal CompactControlViewModel Full { get; }

        private CompactControlViewModel[] Windows => [Small, Full];

        internal static Task<Bench> InDynamicAsync() => InAsync("Dynamic");

        /// <param name="what">What is on: "Dynamic", "Fixed" or "Firmware". No message stands.</param>
        /// <param name="hasLoops">As in the constructor.</param>
        internal static async Task<Bench> InAsync(string what, bool hasLoops = false)
        {
            var bench = new Bench(hasLoops);
            await bench.PollFor(1);
            if (what == "Dynamic")
            {
                await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
            }
            else if (what == "Fixed")
            {
                SetFixed(bench.Client);
            }

            await bench.PollFor(3);
            bench.AssertNoMessage();
            return bench;
        }

        /// <summary>Before a change of the mode while Dynamic runs, or before a start.</summary>
        internal static async Task<Bench> BeforeAsync(string what, bool isOldService = false)
        {
            var bench = new Bench();
            bench.Client.IsOldService = isOldService;
            await bench.PollFor(1);
            if (what != "start")
            {
                await bench.Client.StartThermalControlAsync("default", CancellationToken.None);
            }

            await bench.PollFor(3);
            return bench;
        }

        /// <summary>
        /// Changes the mode to Silent, or starts Dynamic, and some seconds later something happens.
        /// </summary>
        /// <param name="what">"change", "start", or "nothing".</param>
        /// <param name="later">Zero for before the app asks again after its command.</param>
        /// <param name="then">What happens in the service.</param>
        internal async Task DoAsync(string what, double later, Action then)
        {
            AsyncRelayCommand? command = what switch
            {
                "change" => Shell.Performance.ApplyCommand,
                "start" => Small.StartDynamicCommand,
                _ => null
            };
            if (what == "change")
            {
                Assert.IsTrue(Shell.Performance.TrySelectMode("Silent"));
            }

            if (command is not null)
            {
                Assert.IsTrue(command.CanExecute(null));
                TaskCompletionSource? gate = later > 0
                    ? null
                    : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Client.StatusGate = gate;
                command.Execute(null);
                if (gate is not null)
                {
                    await UiTestWait.UntilAsync(() => Client.IsStatusHeld);
                    then();
                    Client.StatusGate = null;
                    gate.SetResult();
                }

                await UiTestWait.UntilAsync(() => !command.IsRunning);
            }

            if (later > 0)
            {
                await PollFor(later);
                then();
            }

            await PollFor(0.5);
        }

        internal DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal string Clock() => $"{Now().ToLocalTime():HH:mm}";

        internal string Day() => $"{Now().ToLocalTime():d MMM}";

        internal async Task PollFor(double seconds)
        {
            for (double passed = 0; passed < seconds; passed += 0.5)
            {
                Advance(TimeSpan.FromSeconds(0.5));
                Client.TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now());
                Client.Status = Client.Status with
                {
                    LatestAuthoritativeTelemetry = Client.TelemetrySample
                };
                await Shell.Connection.PollOnceAsync(CancellationToken.None);
            }
        }

        /// <summary>The app was open all the time, but only the last seconds of it matter.</summary>
        internal async Task LaterAsync(TimeSpan time)
        {
            Interlocked.Add(ref _ticks, time.Ticks);
            await PollFor(1);
        }

        /// <summary>Nothing runs for so long, neither the app nor the service.</summary>
        internal void Sleep(TimeSpan time) => Advance(time);

        private void Advance(TimeSpan time)
        {
            Interlocked.Add(ref _ticks, time.Ticks);
            Interlocked.Add(ref _steadyTicks, time.Ticks);
        }

        /// <summary>
        /// The service hangs while the app runs on. The app notices by the clock, not by an answer.
        /// </summary>
        internal void FallSilent()
        {
            Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(26).Ticks);
            Shell.Connection.SetWindowOnScreen(false);
            Shell.Connection.SetWindowOnScreen(true);
            Shell.FirstLine.Refresh();
            Shell.Performance.Refresh();
            Shell.FansThermal.Refresh();
            Small.Refresh();
            Full.Refresh();
            Assert.IsTrue(Shell.Connection.IsOnline);
            Assert.IsFalse(Shell.Connection.ServiceAnswers);
        }

        /// <summary>From now on no question about the status gets an answer.</summary>
        internal async Task HoldStatusAsync()
        {
            Client.StatusGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await UiTestWait.UntilAsync(() => Client.IsStatusHeld);
        }

        /// <summary>Time goes on second by second, and the app's own loop looks at each of them.</summary>
        internal async Task LetPassAsync(int seconds)
        {
            for (int second = 0; second < seconds; second++)
            {
                Advance(TimeSpan.FromSeconds(1));

                // The first one may have begun before the second was over.
                long until = Interlocked.Read(ref _timePassed) + 2;
                await UiTestWait.UntilAsync(() => Interlocked.Read(ref _timePassed) >= until);
            }
        }

        /// <summary>Every title of the first line from now on, once per change.</summary>
        internal List<string> RecordTitles() => Record(() => Shell.FirstLine.Title);

        internal List<StatusTone> RecordTones() => Record(() => Shell.FirstLine.Tone);

        private List<T> Record<T>(Func<T> read)
        {
            var seen = new List<T>();
            T last = read();
            Shell.FirstLine.PropertyChanged += (object? _, PropertyChangedEventArgs args) =>
            {
                if (args.PropertyName == nameof(FirstLineViewModel.Message) &&
                    read() is { } now &&
                    !EqualityComparer<T>.Default.Equals(now, last))
                {
                    last = now;
                    seen.Add(now);
                }
            };
            return seen;
        }

        /// <summary>The first line, which both windows show and a screen reader reads.</summary>
        internal void AssertLine(
            StatusTone tone,
            string title,
            string? detail = null,
            string? action = null,
            string? warning = null)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                FirstLineViewModel line = window.FirstLine;
                Assert.AreEqual(title, line.Title);
                Assert.AreEqual(detail, line.Detail);
                Assert.AreEqual(action, line.Action);
                Assert.AreEqual(warning, line.FixedWarning);
                Assert.AreEqual(tone, line.Tone);
            }
        }

        /// <summary>The top right of the full window, and the last line of the panel.</summary>
        internal void AssertHeader(string words, StatusTone tone, bool isInFullWindowToo = true)
        {
            if (isInFullWindowToo)
            {
                Assert.AreEqual(words, Shell.StateText);
                Assert.AreEqual(tone, Shell.StateTone);
            }

            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(words, window.FooterText);
                Assert.AreEqual(tone, window.FooterTone);
            }
        }

        internal void AssertTile(string value, string caption, StatusTone tone)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(value, window.FanValue);
                Assert.AreEqual(caption, window.FanCaption);
                Assert.AreEqual(tone, window.FanTone);
            }
        }

        internal void AssertMarks(ChoiceMark firmware, ChoiceMark isFixed, ChoiceMark dynamic)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(firmware, window.FirmwareMark, "Firmware");
                Assert.AreEqual(isFixed, window.FixedMark, "Fixed");
                Assert.AreEqual(dynamic, window.DynamicMark, "Dynamic");
            }
        }

        /// <summary>Beside the choices, and under the locked buttons.</summary>
        internal void AssertNoNotes()
        {
            Assert.IsNull(Shell.Performance.Note);
            Assert.IsNull(Shell.FansThermal.Note);
            Assert.IsNull(Shell.Connection.StaticProfileBlockedReason);
            Assert.IsTrue(Small.StartDynamicCommand.CanExecute(null));
        }

        /// <summary>No steps, no message of Windows, and nothing that is spoken by itself.</summary>
        internal void AssertNobodyIsAlarmed()
        {
            Assert.IsNull(Shell.WhatToDo?.ToString());
            Assert.IsNull(TroubleNotice.For(Shell.Connection));
            Assert.IsNull(Shell.EmergencyAnnouncement);
            Assert.IsNull(Shell.EmergencySubject);
            Assert.IsFalse(Shell.HasConnectionNotice, Shell.ConnectionNoticeDetail);
        }

        /// <summary>The message as it was said first: on screen, and by a screen reader.</summary>
        internal void AssertMessage(string whole, string brief, StatusTone tone)
        {
            AssertShownMessage(whole, brief, tone);
            Assert.AreEqual(whole, Shell.ResultAnnouncement, "What a screen reader says.");
        }

        /// <summary>The message on screen, where a part of it came or went since.</summary>
        internal void AssertShownMessage(
            string whole,
            string brief,
            StatusTone tone = StatusTone.Danger)
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.AreEqual(whole, window.OperationMessage);
                Assert.AreEqual(brief, window.OperationBrief);
                Assert.AreEqual(tone, window.OperationTone);
            }
        }

        internal void AssertNoMessage()
        {
            foreach (CompactControlViewModel window in Windows)
            {
                Assert.IsFalse(window.HasOperationMessage, window.OperationMessage);
            }
        }

        internal void AssertNoTextHas(params string[] words) =>
            AssertTexts(text => !words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)));

        internal void AssertNoTextHasOutsideDiagnostics(params string[] words) => AssertTexts(
            text => !words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)),
            hasDiagnostics: false);

        internal void AssertNoTextHasBut(string word, string allowed) => AssertTexts(text => !text
            .Replace(allowed, string.Empty, StringComparison.Ordinal)
            .Contains(word, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Every text of both windows, of Diagnostics with its event list, and of Windows' message.
        /// </summary>
        private void AssertTexts(Func<string, bool> isRight, bool hasDiagnostics = true)
        {
            Shell.Monitoring.Refresh();
            var texts = new List<(string Place, string Text)>
            {
                ("First line", Shell.FirstLine.Message.FullText),
                ("Under the first line", Shell.FirstLine.Note ?? string.Empty),
                ("What to do", Shell.WhatToDo?.ToString() ?? string.Empty),
                ("Windows", TroubleNotice.For(Shell.Connection)?.ToString() ?? string.Empty)
            };
            if (hasDiagnostics)
            {
                Shell.Diagnostics.Refresh();
                texts.Add(("Diagnostics", Shell.Diagnostics.BuildDiagnosticsText()));
            }

            foreach ((string name, object model) in new (string, object)[]
            {
                ("Shell", Shell), ("Small", Small), ("Full", Full), ("Fans", Shell.FansThermal),
                ("Performance", Shell.Performance), ("Monitoring", Shell.Monitoring)
            })
            {
                foreach (PropertyInfo property in model.GetType().GetProperties().Where(item =>
                    item.PropertyType == typeof(string) && item.GetIndexParameters().Length == 0))
                {
                    // Drawn only while there is a notice.
                    if (property.Name.StartsWith("ConnectionNotice", StringComparison.Ordinal) &&
                        !Shell.HasConnectionNotice)
                    {
                        continue;
                    }

                    texts.Add(($"{name}.{property.Name}", (string?)property.GetValue(model) ?? string.Empty));
                }
            }

            string[] wrong =
            [
                .. texts.Where(item => !isRight(item.Text)).Select(item => $"{item.Place}: {item.Text}")
            ];
            Assert.AreEqual(0, wrong.Length, string.Join(Environment.NewLine, wrong));
        }

        public void Dispose()
        {
            _ = Client.CommandGate?.TrySetResult();
            _ = Client.StatusGate?.TrySetResult();
            Client.StatusGate = null;
            Full.Dispose();
            Small.Dispose();
            Shell.Dispose();
        }
    }
}
