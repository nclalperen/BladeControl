using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Input;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Both windows show how fast the fans really turn, and small under it what was asked for. Nothing else
/// hangs on that number, and an old one is not shown.
/// </summary>
public sealed partial class HonestStatesTests
{
    // --- The words of the tile ----------------------------------------------------------

    /// <summary>One row for each state. A number of four digits stands here without its separator.</summary>
    [DataTestMethod]
    [DataRow("firmware", "2000 / 1800", "the laptop decides", StatusTone.Good)]
    [DataRow("a Fixed has ended", "2000 / 1800", "the laptop decides", StatusTone.Good)]
    [DataRow("fixed", "3400 / 3400", "target 3500", StatusTone.Good)]
    [DataRow("fixed at two speeds", "3400 / 4100", "target 3500 / 4200", StatusTone.Good)]
    [DataRow("fixed, speeding up", "3100 / 3200", "target 5000", StatusTone.Good)]
    [DataRow("fixed, raised", "4900 / 4900", "raised to 5000", StatusTone.Warning)]
    [DataRow("fixed at two speeds, raised", "4900 / 4900", "raised to 5000", StatusTone.Warning)]
    [DataRow("fixed at 5000, raised", "4900 / 4900", "target 5000", StatusTone.Warning)]
    [DataRow("a low Fixed in Custom", "3800 / 3800", "target 2000", StatusTone.Good)]
    [DataRow("dynamic", "3300 / 3300", "target 3400", StatusTone.Good)]
    [DataRow("fixed, fan 1 in Auto", "3400 / 3400", "3500 not confirmed", StatusTone.Warning)]
    [DataRow("fixed, no answer", "—", "3500 not confirmed", StatusTone.Warning)]
    [DataRow(
        "fixed at two speeds, fan 1 in Auto", "3400 / 4100", "target not confirmed", StatusTone.Warning)]
    [DataRow("fixed, a change failed", "2000 / 1800", "target not confirmed", StatusTone.Warning)]
    [DataRow("fixed without a speed", "2000 / 1800", "target not known", StatusTone.Warning)]
    [DataRow("both fans in Manual", "2000 / 1800", "target not known", StatusTone.Warning)]
    [DataRow("firmware, no answer", "—", "target not known", StatusTone.Warning)]
    [DataRow("dynamic, no answer", "—", "target not known", StatusTone.Warning)]
    [DataRow("dynamic without a target", "2000 / 1800", "target not known", StatusTone.Warning)]
    [DataRow("reading", "2000 / 1800", "reading the target", StatusTone.Good)]
    [DataRow("emergency", "—", "firmware owns cooling", StatusTone.Warning)]
    [DataRow("emergency, a moment ago", "3400 / 3300", "firmware owns cooling", StatusTone.Warning)]
    [DataRow("fault", "—", "runtime fault", StatusTone.Danger)]
    [DataRow("fault, a moment ago", "3400 / 3300", "runtime fault", StatusTone.Danger)]
    [DataRow("starting", "—", "session starting", StatusTone.Warning)]
    [DataRow("stopping", "—", "session stopping", StatusTone.Warning)]
    [DataRow("fixed, offline", "—", "runtime offline", StatusTone.Danger)]
    public async Task TheTileShowsTheRealSpeedLargeAndTheTargetSmall(
        string state,
        string value,
        string caption,
        StatusTone tone)
    {
        using Bench bench = await InStateAsync(state);

        AssertRealTile(WindowsOf(bench), value, caption, tone);
    }

    [TestMethod]
    public void BeforeTheFirstAnswerItIsTheNewTile()
    {
        using var shell = new ShellViewModel(
            new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher()),
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            _ => { });
        using var panel = new CompactControlViewModel(shell);

        AssertRealTile([panel], "—", "runtime starting", StatusTone.Good);
        Assert.AreEqual("Runtime Core is starting.", shell.Row("Real fan speed").Detail);
    }

    [TestMethod]
    public async Task AfterASleepNoOldNumberIsShown()
    {
        using var bench = new LiveBench();
        await bench.PollAsync();
        AssertRealTile(bench.Windows, "3400 / 3400", "target 3500", StatusTone.Good);

        bench.Advance(TimeSpan.FromHours(8));
        bench.Client.IsOnline = false;
        await bench.PollAsync();
        Assert.IsTrue(bench.Connection.IsAfterWaking);
        AssertRealTile(bench.Windows, "—", "reading", StatusTone.Good);

        // The service has dropped its old number, and has read none since.
        bench.Client.IsOnline = true;
        bench.Client.RealFans = new FanSpeed(WhyNot: FanSpeed.NotReadYet);
        await bench.PollAsync();
        AssertRealTile(bench.Windows, "—", "target 3500", StatusTone.Good);
    }

    [DataTestMethod]
    [DataRow(3100, null, "3100 / —", "Fan 1 3100 RPM, fan 2 not known")]
    [DataRow(null, 3200, "— / 3200", "Fan 1 not known, fan 2 3200 RPM")]
    [DataRow(0, 0, "0 / 0", "Fan 1 0 RPM, fan 2 0 RPM")]
    [DataRow(3400, 3400, "3400 / 3400", "Fan 1 3400 RPM, fan 2 3400 RPM")]
    [DataRow(null, null, "—", "Fan speed not known")]
    public async Task EachFanStandsInItsPlace(int? fan1, int? fan2, string value, string spoken)
    {
        using Bench bench = await Bench.InAsync(
            "fixed",
            arrange: client => client.RealFans = new FanSpeed(fan1, fan2, 2));

        AssertRealTile(WindowsOf(bench), value, "target 3500", StatusTone.Good);
        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            Assert.AreEqual(Local(spoken), window.FanSpoken);
        }
    }

    /// <summary>
    /// Word for word: 0.2.0, which watches a Fixed but does not read the speed, and one from before that.
    /// </summary>
    [DataTestMethod]
    [DataRow("firmware", false, "Auto", "the laptop decides", StatusTone.Neutral)]
    [DataRow("firmware", true, "Auto", "the laptop decides", StatusTone.Neutral)]
    [DataRow("fixed", false, "3500", "RPM, asked for", StatusTone.Good)]
    [DataRow("fixed", true, "3500", "RPM, asked for", StatusTone.Good)]
    [DataRow("fixed at two speeds", false, "3500 and 4200", "RPM, asked for", StatusTone.Good)]
    [DataRow("fixed at two speeds", true, "3500 and 4200", "RPM, asked for", StatusTone.Good)]
    [DataRow("fixed, raised", false, "5000", "RPM, raised by heat", StatusTone.Warning)]
    [DataRow("dynamic", false, "3400", "RPM, asked for", StatusTone.Good)]
    [DataRow("dynamic", true, "3400", "RPM, asked for", StatusTone.Good)]
    public async Task AnOlderServiceKeepsTodaysTile(
        string state,
        bool isOldService,
        string value,
        string caption,
        StatusTone tone)
    {
        using Bench bench = await InStateAsync(state, client =>
        {
            client.SaysFanSpeed = false;
            client.IsOldService = isOldService;
        });
        await bench.PollFor(11);

        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            Assert.IsFalse(window.ShowsRealFans);
            Assert.AreEqual("Fan target", window.FanTitle);
            Assert.AreEqual(Local(value), window.FanValue);
            Assert.AreEqual(caption, window.FanCaption);
            Assert.AreEqual(tone, window.FanTone);
            Assert.AreEqual(state == "fixed at two speeds", window.HasTwoFanValues);
            Assert.IsNull(window.FanSpoken);
        }

        Assert.AreEqual(Display.Unavailable, bench.Shell.Row("Real fan speed").Value);
        Assert.AreEqual("This service does not read it.", bench.Shell.Row("Real fan speed").Detail);
    }

    // --- The age of the number ----------------------------------------------------------

    [TestMethod]
    public async Task TheAgeCountsFromTheQuestion()
    {
        using var bench = new LiveBench();
        bench.Client.RealFans = new FanSpeed(3400, 3400, 14);
        await bench.PollAsync();
        AssertRealTile(bench.Windows, "3400 / 3400", "target 3500", StatusTone.Good);

        await bench.PollSlowlyAsync(() => bench.Advance(TimeSpan.FromSeconds(2)));
        Assert.IsNull(bench.Connection.FanSpeedAge);
        AssertRealTile(bench.Windows, "—", "target 3500", StatusTone.Good);
    }

    /// <summary>
    /// The rest of such an answer counts from the end that it names. The number was read before.
    /// </summary>
    [TestMethod]
    public async Task ANumberFromBeforeAnEndDoesNotLookNew()
    {
        using var bench = new LiveBench();
        bench.Client.RealFans = new FanSpeed(3400, 3400, 8);
        await bench.PollAsync();
        Assert.AreEqual(TimeSpan.FromSeconds(8), bench.Connection.FanSpeedAge);

        await bench.PollSlowlyAsync(() =>
        {
            bench.Advance(TimeSpan.FromSeconds(8));
            bench.Client.EndFixedBecause(FixedProtection.Heat);
        });
        Assert.AreEqual(bench.Now(), bench.Connection.LastEnding?.At);
        Assert.IsNull(bench.Connection.FanSpeedAge);
        foreach (CompactControlViewModel window in bench.Windows)
        {
            Assert.AreEqual(Display.Unavailable, window.FanValue);
        }
    }

    /// <param name="setBack">So many seconds the clock of the day is set back meanwhile.</param>
    [DataTestMethod]
    [DataRow(0)]
    [DataRow(8)]
    public async Task AtFifteenSecondsTheNumberGoesWhileThePollHangs(int setBack)
    {
        using var bench = new LiveBench(hasLoops: true);
        await bench.PollAsync();

        // As a binding has it: a value is only read again when its name is raised.
        var shown = new Dictionary<CompactControlViewModel, string>();
        foreach (CompactControlViewModel window in bench.Windows)
        {
            shown[window] = window.FanValue;
            window.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CompactControlViewModel.FanValue))
                {
                    lock (shown)
                    {
                        shown[window] = window.FanValue;
                    }
                }
            };
        }

        bench.Connection.Start();
        await bench.HoldStatusAsync();
        await bench.LetPassAsync(10);
        bench.SetClockBack(TimeSpan.FromSeconds(setBack));
        await bench.LetPassAsync(3);
        AssertShown("3400 / 3400");

        await bench.LetPassAsync(1);
        AssertShown("—");
        Assert.IsTrue(bench.Connection.ServiceAnswers, "Nothing else has become too old.");
        AssertRealTile(bench.Windows, "—", "target 3500", StatusTone.Good);

        void AssertShown(string value)
        {
            lock (shown)
            {
                foreach (CompactControlViewModel window in bench.Windows)
                {
                    Assert.AreEqual(Local(value), shown[window]);
                }
            }
        }
    }

    [TestMethod]
    public async Task AClockSetBackBeforeTheAnswerMakesNoNumberYounger()
    {
        using var bench = new LiveBench();
        bench.Client.RealFans = new FanSpeed(3400, 3400, 14);
        await bench.PollAsync();
        Assert.IsNotNull(bench.Connection.RealFans);

        await bench.PollSlowlyAsync(() =>
        {
            bench.Advance(TimeSpan.FromSeconds(2));
            bench.SetClockBack(TimeSpan.FromSeconds(1.5));
        });
        Assert.IsFalse(bench.Connection.IsAfterWaking, "That would take the number away by itself.");
        Assert.IsNull(bench.Connection.FanSpeedAge);
        AssertRealTile(bench.Windows, "—", "target 3500", StatusTone.Good);
    }

    [TestMethod]
    public async Task TheAgesOnDiagnosticsCountOnWhileThePollHangs()
    {
        using var bench = new LiveBench(hasLoops: true);
        await bench.PollAsync();
        bench.Shell.SetAdvancedVisibility(true);
        bench.Shell.SelectedPage = bench.Shell.Diagnostics;
        StringAssert.EndsWith(Shown("Real fan speed").Detail!, "Read 2 s ago.");
        StringAssert.EndsWith(Shown("Freshness").Value, " 0 s old");

        // Held from the first question of the loop on, so that only the look at the ages is left.
        Task held = bench.HoldStatusAsync();
        bench.Connection.Start();
        await held;
        await bench.LetPassAsync(2);
        StringAssert.EndsWith(Shown("Real fan speed").Detail!, "Read 4 s ago.");
        StringAssert.EndsWith(Shown("Freshness").Value, " 2 s old");

        await bench.LetPassAsync(5);
        StringAssert.EndsWith(Shown("Real fan speed").Detail!, "Read 9 s ago.");

        // As it stands there. Row() would read it again first.
        DiagnosticItem Shown(string label) => bench.Shell.Diagnostics.Groups
            .SelectMany(group => group.Items)
            .Single(item => item.Label == label);
    }

    [TestMethod]
    public async Task ASetBackClockShowsNoNumber()
    {
        using var bench = new LiveBench();
        await bench.PollAsync();
        Assert.IsNotNull(bench.Connection.RealFans);

        bench.SetClockBack(TimeSpan.FromHours(1));
        Assert.IsNull(bench.Connection.FanSpeedAge);
        foreach (CompactControlViewModel window in bench.Windows)
        {
            Assert.AreEqual(Display.Unavailable, window.FanValue);
        }

        await bench.PollAsync();
        AssertRealTile(bench.Windows, "3400 / 3400", "target 3500", StatusTone.Good);
    }

    [DataTestMethod]
    [DataRow(-1.0, false)]
    [DataRow(0.0, true)]
    [DataRow(15.0, true)]
    [DataRow(15.1, false)]
    [DataRow(1e300, false)]
    public async Task OnlyAnAgeUpToFifteenSecondsCounts(double age, bool isShown)
    {
        using Bench bench = await Bench.InAsync(
            "fixed",
            arrange: client => client.RealFans = new FanSpeed(3400, 3400, age));

        Assert.AreEqual(isShown, bench.Shell.Connection.RealFans is not null);
    }

    // --- Only a number ------------------------------------------------------------------

    [TestMethod]
    public async Task NothingButTheNumberChangesWhenAReadingIsMissing()
    {
        using Bench bench = await Bench.InAsync("fixed");
        foreach ((FanSpeed speed, string value) in new[]
        {
            (new FanSpeed(3400, null, 2), "3400 / —"),
            (new FanSpeed(WhyNot: FanSpeed.NotReadYet), "—"),
            (new FanSpeed(3400, 3400, 20, FanSpeed.ReadFailed), "—"),
            (new FanSpeed(3400, 3400, 4, FanSpeed.OddValue), "3400 / 3400"),
            (new FanSpeed(), "—")
        })
        {
            bench.Client.RealFans = speed;
            await bench.PollFor(0.5);
            AssertRealTile(WindowsOf(bench), value, "target 3500", StatusTone.Good);
        }
    }

    /// <summary>Standing fans, impossible ones and none at all: everything else is the same.</summary>
    [DataTestMethod]
    [DataRow("firmware")]
    [DataRow("fixed")]
    [DataRow("a low Fixed in Custom")]
    [DataRow("dynamic")]
    [DataRow("both fans in Manual")]
    [DataRow("emergency")]
    [DataRow("fault")]
    public async Task NothingHangsOnTheNumber(string state)
    {
        string[]? first = null;
        foreach (FanSpeed speed in new[]
        {
            new FanSpeed(0, 0, 2), new FanSpeed(7000, 100, 2), new FanSpeed(WhyNot: FanSpeed.ReadFailed)
        })
        {
            using Bench bench = await InStateAsync(state, client => client.RealFans = speed);
            string[] all = [.. EverythingButTheNumber(bench)];
            Assert.IsTrue(all.Length > 100, $"Only {all.Length} were looked at.");
            first ??= all;
            CollectionAssert.AreEqual(
                first,
                all,
                string.Join(Environment.NewLine, all.Except(first)));
        }
    }

    [DataTestMethod]
    [DataRow(null, 2.0, "In RPM, measured in the laptop (Razer 0x0D88). Read 2 s ago.")]
    [DataRow(
        FanSpeed.ReadFailed, 9.0,
        "In RPM, measured in the laptop (Razer 0x0D88). Read 9 s ago. The last try failed.")]
    [DataRow(
        FanSpeed.OddValue, 9.0,
        "In RPM, measured in the laptop (Razer 0x0D88). Read 9 s ago. The last value made no sense and " +
            "was left out.")]
    [DataRow(
        FanSpeed.TooSlow, 9.0,
        "In RPM, measured in the laptop (Razer 0x0D88). Read 9 s ago. The last answer took too long, so " +
            "the service waits 30 seconds.")]
    [DataRow("SomethingNew", 9.0, "In RPM, measured in the laptop (Razer 0x0D88). Read 9 s ago.")]
    [DataRow(null, 16.0, "The last reading is too old to show.")]
    [DataRow(FanSpeed.ReadFailed, 16.0, "The last try failed.")]
    [DataRow(FanSpeed.NotReadYet, null, "Not read yet.")]
    [DataRow(FanSpeed.ReadFailed, null, "The last try failed.")]
    [DataRow(FanSpeed.OddValue, null, "The last value made no sense and was left out.")]
    [DataRow(FanSpeed.TooSlow, null, "The last answer took too long, so the service waits 30 seconds.")]
    [DataRow("SomethingNew", null, "Not available.")]
    public async Task EveryWordOfTheServiceHasItsSentence(string? word, double? age, string detail)
    {
        using Bench bench = await Bench.InAsync(
            "fixed",
            arrange: client => client.RealFans = age is null
                ? new FanSpeed(WhyNot: word)
                : new FanSpeed(3100, 3200, age, word));
        string value = age <= 15 ? Local("Fan 1 3100 · Fan 2 3200") : Display.Unavailable;

        DiagnosticItem row = bench.Shell.Row("Real fan speed");
        Assert.AreEqual(value, row.Value);
        Assert.AreEqual(detail, row.Detail);
        string copied = bench.Shell.Diagnostics.BuildDiagnosticsText();
        StringAssert.Contains(copied, $"  Real fan speed: {value}{Environment.NewLine}    {detail}");

        bench.Client.IsOnline = false;
        await bench.PollFor(1);
        Assert.AreEqual(Display.Unavailable, bench.Shell.Row("Real fan speed").Value);
        Assert.AreEqual("Runtime Core is offline.", bench.Shell.Row("Real fan speed").Detail);
    }

    /// <summary>
    /// From the service's own mapping to both windows and Diagnostics. A reason beside a good reading
    /// is that of a later try.
    /// </summary>
    [DataTestMethod]
    [DataRow(3100, 3200, 2.0, null, "Read 2 s ago.")]
    [DataRow(3100, 3200, 9.0, FanSpeed.ReadFailed, "Read 9 s ago. The last try failed.")]
    [DataRow(
        3100, 3200, 9.0, FanSpeed.OddValue,
        "Read 9 s ago. The last value made no sense and was left out.")]
    [DataRow(
        3100, 3200, 9.0, FanSpeed.TooSlow,
        "Read 9 s ago. The last answer took too long, so the service waits 30 seconds.")]
    [DataRow(3100, 3200, 16.0, null, "The last reading is too old to show.")]
    [DataRow(null, null, null, FanSpeed.NotReadYet, "Not read yet.")]
    [DataRow(null, null, null, FanSpeed.ReadFailed, "The last try failed.")]
    [DataRow(null, null, null, FanSpeed.OddValue, "The last value made no sense and was left out.")]
    [DataRow(
        null, null, null, FanSpeed.TooSlow,
        "The last answer took too long, so the service waits 30 seconds.")]
    public async Task WhatTheServiceKnowsIsWhatTheAppShows(
        int? fan1,
        int? fan2,
        double? age,
        string? word,
        string detail)
    {
        FanSpeed? arrived = FanSpeedStatusTests.FromServiceToApp(new FanSpeed(fan1, fan2, age, word));
        Assert.IsNotNull(arrived, "Then the app would take the service for an older one.");
        using Bench bench = await Bench.InAsync("fixed", arrange: client => client.RealFans = arrived);
        bool isShown = age <= 15;

        AssertRealTile(
            WindowsOf(bench), isShown ? "3100 / 3200" : "—", "target 3500", StatusTone.Good);
        DiagnosticItem row = bench.Shell.Row("Real fan speed");
        Assert.AreEqual(isShown ? Local("Fan 1 3100 · Fan 2 3200") : Display.Unavailable, row.Value);
        Assert.AreEqual(
            isShown ? $"In RPM, measured in the laptop (Razer 0x0D88). {detail}" : detail,
            row.Detail);
    }

    [TestMethod]
    public async Task AServiceThatSaysNothingOfTheSpeedHasTheTileFromBefore()
    {
        FanSpeed? arrived = FanSpeedStatusTests.FromServiceToApp(null);
        Assert.IsNull(arrived);
        using Bench bench = await Bench.InAsync(
            "fixed",
            arrange: client => client.SaysFanSpeed = arrived is not null);

        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            Assert.AreEqual("Fan target", window.FanTitle);
            Assert.AreEqual(Local("3500"), window.FanValue);
        }

        Assert.AreEqual("This service does not read it.", bench.Shell.Row("Real fan speed").Detail);
    }

    [TestMethod]
    public async Task TheRealSpeedIsReadButNeverSpoken()
    {
        using Bench bench = await Bench.InAsync("fixed");
        (string?, string?, string?)[] announced = Announced();
        var read = new Dictionary<CompactControlViewModel, string?>();
        foreach (CompactControlViewModel window in WindowsOf(bench))
        {
            window.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CompactControlViewModel.FanSpoken))
                {
                    read[window] = window.FanSpoken;
                }
            };
        }

        foreach ((FanSpeed speed, string words) in new[]
        {
            (new FanSpeed(3100, 3200, 2), "Fan 1 3100 RPM, fan 2 3200 RPM"),
            (new FanSpeed(0, 0, 2), "Fan 1 0 RPM, fan 2 0 RPM"),
            (new FanSpeed(WhyNot: FanSpeed.ReadFailed), "Fan speed not known")
        })
        {
            bench.Client.RealFans = speed;
            await bench.PollFor(0.5);
            foreach (CompactControlViewModel window in WindowsOf(bench))
            {
                Assert.AreEqual(Local(words), read[window]);
            }

            CollectionAssert.AreEqual(announced, Announced(), words);
        }

        (string?, string?, string?)[] Announced() =>
        [
            .. WindowsOf(bench).Select(window =>
                (window.EmergencyAnnouncement, window.ResultAnnouncement, window.EmergencySubject))
        ];
    }

    private static void WithoutRealSpeed(FakeRuntimeUiClient client) => client.SaysFanSpeed = false;

    /// <summary>Numbers of four digits in the way of the country.</summary>
    private static string Local(string words) => Regex.Replace(
        words,
        @"\b\d{4}\b",
        number => int.Parse(number.Value, CultureInfo.InvariantCulture)
            .ToString("N0", CultureInfo.CurrentCulture));

    private static void AssertRealTile(
        IEnumerable<CompactControlViewModel> windows,
        string value,
        string caption,
        StatusTone tone)
    {
        foreach (CompactControlViewModel window in windows)
        {
            Assert.IsTrue(window.ShowsRealFans);
            Assert.AreEqual("Fan speed, RPM", window.FanTitle);
            Assert.AreEqual(Local(value), window.FanValue);
            Assert.AreEqual(Local(caption), window.FanCaption);
            Assert.AreEqual(tone, window.FanTone);
            Assert.IsFalse(window.HasTwoFanValues);
        }
    }

    /// <summary>The states of <see cref="Bench.InAsync"/>, and some that need more than one step.</summary>
    private static async Task<Bench> InStateAsync(
        string state,
        Action<FakeRuntimeUiClient>? arrange = null)
    {
        switch (state)
        {
            case "a low Fixed in Custom":
                Bench low = await FixedOpenAsync("custom", 2000, 2000, isInForce: true);
                arrange?.Invoke(low.Client);
                await low.PollFor(1);
                return low;
            case "fixed, speeding up":
                return await FixedAsync(5000, 5000, "fixed", client =>
                    client.RealFans = new FanSpeed(3100, 3200, 2));
            case "fixed at two speeds":
                return await FixedAsync(3500, 4200, "fixed", arrange);
            case "fixed at two speeds, fan 1 in Auto":
                return await FixedAsync(3500, 4200, "fixed, fan 1 in Auto", arrange);
            case "fixed, a change failed":
                return await Bench.InAsync("fixed", change: status => status with
                {
                    FixedProtection = new FixedProtection(false)
                });
            case "dynamic without a target":
                return await Bench.InAsync("dynamic", change: status => status with
                {
                    CurrentEffectiveFanTargetRpm = null
                });
            case "emergency, a moment ago" or "fault, a moment ago":
                return await Bench.InAsync(state.Split(", ")[0], arrange: client =>
                    client.RealFans = new FanSpeed(3400, 3300, 5));
            case "a Fixed has ended":
                Bench ended = await Bench.InAsync("fixed");
                ended.Client.EndFixedBecause(FixedProtection.Heat);
                await ended.PollFor(1);
                return ended;
            case "fixed, raised":
                return await RaisedAsync(await Bench.InAsync("fixed", arrange: arrange));
            case "fixed at two speeds, raised":
                return await RaisedAsync(await FixedAsync(3500, 4200, "fixed", arrange));
            case "fixed at 5000, raised":
                return await RaisedAsync(await FixedAsync(5000, 5000, "fixed", arrange));
            default:
                return await Bench.InAsync(state, arrange: arrange);
        }

        static Task<Bench> FixedAsync(
            int fan1,
            int fan2,
            string state,
            Action<FakeRuntimeUiClient>? arrange)
        {
            return Bench.InAsync(state, change: status => status with
            {
                CurrentEffectiveFanTargetRpm = Math.Max(fan1, fan2)
            }, speeds: (fan1, fan2), arrange: arrange);
        }

        static async Task<Bench> RaisedAsync(Bench bench)
        {
            bench.Client.RaiseFixed();
            await bench.PollFor(1);
            return bench;
        }
    }

    /// <summary>
    /// Every word, colour, mark, lock and button of both windows, but for the number itself and what a
    /// screen reader reads for it.
    /// </summary>
    private static IEnumerable<string> EverythingButTheNumber(Bench bench)
    {
        foreach ((string name, object model) in new (string, object)[]
        {
            ("Shell", bench.Shell), ("Small", bench.Panel), ("Full", bench.Full),
            ("First line", bench.Shell.FirstLine), ("Fans", bench.Shell.FansThermal),
            ("Performance", bench.Shell.Performance)
        })
        {
            foreach (PropertyInfo property in model.GetType().GetProperties()
                .Where(item => item.GetIndexParameters().Length == 0 &&
                    item.Name is not (nameof(CompactControlViewModel.FanValue) or
                        nameof(CompactControlViewModel.FanSpoken))))
            {
                Type type = property.PropertyType;
                if (type == typeof(string) || type == typeof(bool) || type == typeof(int) || type.IsEnum)
                {
                    yield return $"{name}.{property.Name}: {property.GetValue(model)}";
                }
                else if (typeof(ICommand).IsAssignableFrom(type) &&
                    property.GetValue(model) is ICommand command)
                {
                    yield return $"{name}.{property.Name} can be pressed: {command.CanExecute(null)}";
                }
            }
        }

        yield return $"Windows: {TroubleNotice.For(bench.Shell.Connection)}";
    }

    /// <summary>
    /// Both windows on a service with a Fixed of 3,500 RPM, with the clock of the day and one that nobody
    /// can set.
    /// </summary>
    private sealed class LiveBench : IDisposable
    {
        private long _ticks = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        private long _steadyTicks = TimeSpan.FromDays(3).Ticks;
        private long _timePassed;

        /// <param name="hasLoops">
        /// Whether the app's own loops are to be started later. They are quick then, and only this clock
        /// says how much time has passed.
        /// </param>
        internal LiveBench(bool hasLoops = false)
        {
            TimeSpan? quick = hasLoops ? TimeSpan.FromMilliseconds(5) : null;
            Client = new FakeRuntimeUiClient(Now);
            var fans = new RuntimeModeDto("Balanced", "Manual", "Balanced", "Manual");
            Client.PerformanceState = new PerformanceStateDto(fans, "Medium", "Low", 3500, 3500);
            Client.FanState = new FanStateDto(fans, 3500, 3500);
            Client.Status = Client.Status with
            {
                CurrentProfile = "Fan/Fixed",
                CurrentEffectiveFanTargetRpm = 3500,
                StopWouldHandOver = true
            };
            Connection = new RuntimeConnection(
                Client,
                new ImmediateUiDispatcher(),
                pollInterval: quick,
                reconnectInterval: quick,
                now: Now,
                ageCheckInterval: quick,
                steadyClock: () => TimeSpan.FromTicks(Interlocked.Read(ref _steadyTicks)));
            Connection.TimePassed += () => Interlocked.Increment(ref _timePassed);
            Connection.SetWindowOnScreen(true);
            Shell = new ShellViewModel(
                Connection,
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false,
                _ => { });
            Windows =
            [
                new CompactControlViewModel(Shell),
                new CompactControlViewModel(Shell, isInFullWindow: true)
            ];
        }

        internal FakeRuntimeUiClient Client { get; }

        internal RuntimeConnection Connection { get; }

        internal ShellViewModel Shell { get; }

        internal CompactControlViewModel[] Windows { get; }

        internal DateTimeOffset Now() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal void Advance(TimeSpan time)
        {
            Interlocked.Add(ref _ticks, time.Ticks);
            Interlocked.Add(ref _steadyTicks, time.Ticks);
        }

        internal void SetClockBack(TimeSpan time) => Interlocked.Add(ref _ticks, -time.Ticks);

        internal Task PollAsync() => Connection.PollOnceAsync(CancellationToken.None);

        /// <summary>One question whose answer is only given after this.</summary>
        internal async Task PollSlowlyAsync(Action meanwhile)
        {
            TaskCompletionSource gate = Gate();
            Client.StatusGate = gate;
            Task poll = PollAsync();
            await UiTestWait.UntilAsync(() => Client.IsStatusHeld);
            meanwhile();
            Client.StatusGate = null;
            gate.SetResult();
            await poll;
        }

        /// <summary>From now on no question about the status gets an answer.</summary>
        internal async Task HoldStatusAsync()
        {
            Client.StatusGate = Gate();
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

        public void Dispose()
        {
            // A test that fails while a question is held must not end the whole run with it.
            _ = Client.StatusGate?.TrySetResult();
            Client.StatusGate = null;
            foreach (CompactControlViewModel window in Windows)
            {
                window.Dispose();
            }

            Shell.Dispose();
        }
    }
}
