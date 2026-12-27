using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using BladeControl.Telemetry;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.Service.Tests;

/// <summary>
/// The record cannot change what happens to the fans, and what it holds is on the disk when it is
/// needed. Only the disk, the hardware and the clock are made up.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RecordTests
{
    private const string Dynamic = "Dynamic";
    private const string Fixed = "Fixed";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // --- It does not disturb the fans ------------------------------------------------------------

    [DataTestMethod]
    [DataRow(Fixed, "hangs")]
    [DataRow(Fixed, "fails")]
    [DataRow(Dynamic, "hangs")]
    [DataRow(Dynamic, "fails")]
    public async Task ADiskThatHangsOrFailsChangesNoCommand(string kind, string disk)
    {
        await using var without = new RecordRig(withRecord: false);
        string[] expected = await PlayWithHeatAsync(without, kind);
        Assert.AreEqual(0, without.Record.Taken);
        Assert.IsTrue(expected.Contains("Set 5000"), "The heat must bring full fans.");

        // Few places, so that the queue is full long before the end.
        await using var with = new RecordRig(places: 192);
        if (disk == "hangs")
        {
            with.Disk.Hang();
        }
        else
        {
            with.Disk.Refusal = new IOException("injected");
        }

        with.Record.Start();
        if (disk == "hangs")
        {
            Assert.IsTrue(with.Disk.IsWaitedFor.Wait(Patience));
        }

        string[] commands = await PlayWithHeatAsync(with, kind);

        CollectionAssert.AreEqual(expected, commands);
        AssertNothingWasMissed(with);
        Assert.IsTrue(disk != "hangs" || with.Record.Lost > 0, "The queue must have been full.");
    }

    /// <summary>
    /// The made-up clock cannot show that somebody waits, so this one uses the real one.
    /// </summary>
    [TestMethod]
    public async Task TheControlSideNeverWaits()
    {
        await using var rig = new RecordRig();
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));

        Assert.AreEqual("nothing", WhatIsWrongWith(rig.Record.Take, rig));

        Assert.AreEqual(10_000, rig.Record.Taken + rig.Record.Lost);
        Assert.IsTrue(rig.Record.Lost > 5_000, "The queue must have been full.");

        RazerExchangeTrace speed = RecordRig.Trace(0x88, [0, 1, 0], [0, 1, 38]);
        Assert.AreEqual(
            "nothing",
            WhatIsWrongWith(item => rig.Record.TakeFanSpeed(item.Timestamp, speed), rig));
        Assert.AreEqual(20_000, rig.Record.Taken + rig.Record.Lost);
    }

    /// <summary>The check above is worth something only if it can fail.</summary>
    [TestMethod]
    public async Task TheSameCheckFindsAListenerThatWaitsAndOneThatMakesText()
    {
        await using var rig = new RecordRig();
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));

        string waiting = WhatIsWrongWith(
            item =>
            {
                rig.Record.Take(item);
                _ = rig.Disk.WaitForAnAnswer(TimeSpan.FromSeconds(3));
            },
            rig);
        string writing = WhatIsWrongWith(item => _ = rig.Text.Describe(item), rig);

        StringAssert.StartsWith(waiting, "it waited");
        Assert.AreEqual("it made text", writing);
    }

    [TestMethod]
    public async Task NoErrorLeavesTheWriter()
    {
        await using var rig = new RecordRig(
            text: new WatchedText { Unspeakable = 2 },
            logger: new MadeUpLogger { Fails = true });
        rig.Disk.Refusal = new InvalidOperationException("injected");
        rig.Record.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Record.Status.WhyNot is not null, Patience));
        Assert.AreEqual(RecordStatus.Refused, rig.Record.Status.WhyNot);
        Assert.AreEqual(nameof(InvalidOperationException), rig.Record.Status.WhyNotDetail);

        rig.Disk.Refusal = null;
        _ = rig.Record.Set(true);
        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Record.Status.Writing, Patience));
        rig.Record.Take(rig.Notice("one"));
        rig.Record.Take(rig.Notice("two"));
        rig.Record.Take(rig.Notice("three"));

        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Disk.All().Contains("three"), Patience));
        StringAssert.Contains(rig.Disk.All(), "event #2 could not be written: InvalidOperationException");
    }

    /// <summary>The service has to give back fans that a crash has left behind, whatever fails.</summary>
    [TestMethod]
    public void WithoutARecordTheServiceStartsAllTheSame()
    {
        var logger = new MadeUpLogger { Fails = true };

        Assert.IsNull(RuntimeRecord.StartOrWarn(
            () => throw new InvalidOperationException("injected"),
            logger));

        Assert.AreEqual(1, logger.Warnings);
    }

    [DataTestMethod]
    [DataRow(Fixed, true)]
    [DataRow(Dynamic, true)]
    [DataRow("off", true)]
    [DataRow("off", false)]
    public async Task RecordingReadsNothing(string kind, bool appIsOpen)
    {
        string without = await CountAsync(withRecord: false);
        string with = await CountAsync(withRecord: true);

        Assert.AreEqual(without, with);

        async Task<string> CountAsync(bool withRecord)
        {
            await using var rig = new RecordRig(withRecord, wanted: withRecord);
            Assert.IsTrue(rig.Runtime.InitializeHost());
            rig.Record.Ready(rig.Runtime.GetStatus);
            int exchanges = 0;
            rig.Hardware.ExchangeCompleted += _ => exchanges++;
            Begin(rig, kind);
            for (int second = 0; second < 20; second++)
            {
                if (kind != "off")
                {
                    await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 2);
                }

                rig.Clock.Advance(TimeSpan.FromSeconds(1));
                if (appIsOpen)
                {
                    _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
                    _ = await rig.AskAsync(RuntimeIpcOperation.GetTelemetrySample);
                    _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
                }

                rig.Record.Round();
            }

            if (withRecord)
            {
                Assert.IsTrue(rig.Record.Status.Writing);
                Assert.AreEqual(appIsOpen, rig.Disk.All().Contains("  temp    "));

                // The state at the start, and three answers in each of the 20 seconds.
                AssertNothingWasMissed(rig, besides: appIsOpen ? 61 : 1);
            }

            return $"{rig.Telemetry.ControlReads} readings, {rig.Telemetry.QualificationReads} " +
                $"qualifications, {rig.Hardware.ModeReads} looks, {exchanges} commands, " +
                string.Join(", ", rig.Hardware.Operations);
        }
    }

    // --- The queue -------------------------------------------------------------------------------

    [TestMethod]
    public async Task AFullQueueSaysWhatIsMissingAndKeepsAPlaceForTrouble()
    {
        await using var rig = new RecordRig(places: 192);
        rig.Record.Round();
        for (int count = 0; count < 300; count++)
        {
            rig.Record.Take(rig.Exchange());
        }

        rig.Clock.Advance(TimeSpan.FromSeconds(4));
        for (int count = 0; count < 100; count++)
        {
            ((IPipeListener)rig.Record).Asked(
                RecordRig.Request(RuntimeIpcOperation.StopThermalControl, null));
        }

        Assert.AreEqual(128, rig.Record.Taken);
        Assert.AreEqual(272, rig.Record.Lost);
        rig.Record.Take(rig.Emergency());
        Assert.AreEqual(129, rig.Record.Taken);
        rig.Record.Round();

        StringAssert.Contains(
            rig.Disk.All(),
            "2026-08-17 03:00:04.000  lost    lost 272 things between 03:00:00 and 03:00:04");
        Assert.AreEqual(1, rig.Disk.Names("event").Length);
    }

    [TestMethod]
    public async Task TheRealSpeedLeavesThePlacesForOrdersAndTroubleFree()
    {
        await using var rig = new RecordRig(places: 192);
        rig.Record.Round();
        for (int count = 0; count < 300; count++)
        {
            rig.Record.TakeFanSpeed(
                rig.Clock.UtcNow,
                RecordRig.Trace(0x88, [0, 1, 0], [0, 1, 38]));
        }

        Assert.AreEqual(64, rig.Record.Taken);
        ((IPipeListener)rig.Record).Asked(
            RecordRig.Request(RuntimeIpcOperation.StopThermalControl, null));
        rig.Record.Take(rig.Emergency());

        Assert.AreEqual(66, rig.Record.Taken);
        Assert.AreEqual(236, rig.Record.Lost);
    }

    [TestMethod]
    public async Task OnlyTenOrdersASecondGetALine()
    {
        await using var rig = new RecordRig();
        for (int count = 0; count < 25; count++)
        {
            rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null);
        }

        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.Record.Round();

        Assert.AreEqual(10, Count(rig.Disk.All(), "  order   Stop"));
        Assert.AreEqual(10, Count(rig.Disk.All(), "  answer  "));
        StringAssert.Contains(rig.Disk.All(), "  order   15 more orders");
    }

    /// <summary>A sender chooses how long a refusal is, and a disk that hangs lets them pile up.</summary>
    [TestMethod]
    public async Task ALongRefusalIsNotKeptInTheQueue()
    {
        await using var rig = new RecordRig();
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));
        string text = new('z', 60_000);

        RuntimeIpcResponse order = await rig.AskAsync(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Custom", text, "Low"));
        RuntimeIpcResponse question = await rig.AskAsync(
            RuntimeIpcOperation.GetThermalCurve,
            new Dictionary<string, int> { [text] = 1 });

        Assert.IsTrue(order.Error!.Length > text.Length);
        Assert.IsTrue(question.Error!.Length > text.Length);
        string[] waiting = [.. rig.Record.InTheQueue.Select(item => item.ToString()!)];
        Assert.AreEqual(3, waiting.Length, "The order and two answers.");
        Assert.IsTrue(waiting.All(item => item.Length < 2 * RecordText.LongestLine));
    }

    /// <summary>The app asks all the time, also while a disk that hangs lets the answers pile up.</summary>
    [TestMethod]
    public async Task OnlyWhatIsWrittenIsKeptInTheQueue()
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Round();

        rig.Tell(RuntimeIpcOperation.GetRuntimeDoctor, null, "the doctor's report");
        rig.Tell(RuntimeIpcOperation.ListBuiltInCurves, null, new[] { "default" });
        _ = await rig.AskAsync(RuntimeIpcOperation.GetThermalCurve, new GetThermalCurveRequest("default"));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetFanState);
        AssertAreKept(null, null, null, null);
        rig.Record.Round();

        _ = await rig.AskAsync(RuntimeIpcOperation.GetTelemetrySnapshot);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await rig.AskAsync(
            RuntimeIpcOperation.GetRuntimeEvents,
            new GetRuntimeEventsRequest(0, 16));
        AssertAreKept(
            nameof(ThermalTelemetrySampleDto),
            nameof(RuntimeStatusDto),
            nameof(RuntimeStatusDto));
        rig.Record.Round();
        Assert.AreEqual(1, Count(rig.Disk.All(), "  temp    "));
        Assert.AreEqual(1, Count(rig.Disk.All(), "  state   "));

        void AssertAreKept(params string?[] kinds)
        {
            // What waits and what it holds are records, so their texts begin with their names.
            string[] waiting =
            [
                .. rig.Record.InTheQueue
                    .Select(item => item.ToString()!)
                    .Where(text => text.StartsWith("Answer {", StringComparison.Ordinal))
            ];
            Assert.AreEqual(kinds.Length, waiting.Length);
            for (int index = 0; index < kinds.Length; index++)
            {
                StringAssert.Contains(
                    waiting[index],
                    kinds[index] is { } kind ? $", Data = {kind} {{" : ", Data = , ");
            }
        }
    }

    /// <summary>The words of a refusal get in only for an order that was seen to be valid.</summary>
    [TestMethod]
    public async Task AnAnswerWhoseOrderWasLostGetsNoLine()
    {
        await using var rig = new RecordRig();
        rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null);
        RuntimeIpcRequest lost = RecordRig.Request(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Custom", "forged", "Low"));
        ((IPipeListener)rig.Record).Answered(
            lost,
            await rig.Dispatcher.DispatchAsync(lost),
            TimeSpan.Zero,
            1);
        rig.Record.Round();

        Assert.AreEqual(1, Count(rig.Disk.All(), "  answer  "));
        Assert.IsFalse(rig.Disk.All().Contains("forged"));
    }

    // --- On the disk -----------------------------------------------------------------------------

    [TestMethod]
    public async Task TroubleIsOnTheDiskAtOnce()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));
        rig.Record.Take(rig.Sample(60));
        rig.Record.Round();
        Assert.IsFalse(rig.Disk.All(onlyPressed: true).Contains("CPU 60.0"), "It can wait.");

        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));
        rig.Record.Take(rig.Sample(91));
        rig.Record.Round();
        StringAssert.Contains(rig.Disk.All(onlyPressed: true), "CPU 91.0");

        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));
        int before = rig.Disk.Log.Length;
        rig.Record.Take(rig.Emergency());
        rig.Record.Round();

        string record = rig.Disk.Names("record").Single();
        string @event = rig.Disk.Names("event").Single();
        CollectionAssert.AreEqual(
            new[]
            {
                $"write {record}",
                $"press {record}",
                $"create {@event}",
                $"write {@event}",
                $"press {record}",
                $"press {@event}"
            },
            rig.Disk.Log[before..]);
        StringAssert.Contains(rig.Disk.All("event", onlyPressed: true), "CPU 60.0");
        StringAssert.Contains(rig.Disk.All("event", onlyPressed: true), "TROUBLE emergency: made-up heat");
        Assert.AreEqual("event 2026-08-17 030000 emergency.txt", @event);
    }

    [TestMethod]
    public async Task ACalmLineIsOnTheDiskAfterTwoSeconds()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        rig.Record.Take(rig.Sample(60));
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1_999));
        rig.Record.Round();
        Assert.IsFalse(rig.Disk.All(onlyPressed: true).Contains("CPU 60.0"));

        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        rig.Record.Round();
        StringAssert.Contains(rig.Disk.All(onlyPressed: true), "CPU 60.0");
    }

    [TestMethod]
    public async Task HeatIsPressedOnceASecond()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        Assert.IsTrue(IsPressedAtOnce(91));
        rig.Clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.IsFalse(IsPressedAtOnce(92));
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(IsPressedAtOnce(93));

        bool IsPressedAtOnce(int cpu)
        {
            rig.Record.Take(rig.Sample(cpu));
            rig.Record.Round();
            return rig.Disk.All(onlyPressed: true).Contains($"CPU {cpu}.0");
        }
    }

    [DataTestMethod]
    [DataRow("order")]
    [DataRow("answer")]
    [DataRow("power notice")]
    [DataRow("raised fans")]
    [DataRow("raised fans after an order")]
    [DataRow("raised fans after an end")]
    [DataRow("another try")]
    public async Task WhatMattersIsPressedAtOnce(string what)
    {
        await using var rig = new RecordRig();
        var listener = (IPipeListener)rig.Record;
        RuntimeIpcRequest stop = RecordRig.Request(RuntimeIpcOperation.StopThermalControl, null);
        if (what.StartsWith("raised fans after"))
        {
            rig.Record.Take(rig.Target(5000));
        }

        if (what is "answer" or "raised fans after an order")
        {
            listener.Asked(stop);
        }

        if (what is "another try" or "raised fans after an end")
        {
            rig.Record.Take(rig.Stopped());
        }

        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(250));
        rig.Record.Take(rig.Sample(60));
        switch (what)
        {
            case "order":
                listener.Asked(stop);
                break;
            case "answer":
                listener.Answered(
                    stop,
                    new RuntimeIpcResponse(1, stop.RequestId, true, null, null),
                    TimeSpan.Zero,
                    1);
                break;
            case "power notice":
                rig.Record.Take(rig.Notice("The laptop goes to sleep."));
                break;
            case "another try":
                rig.Record.Take(rig.Stopped());
                break;
            default:
                rig.Record.Take(rig.Target(5000));
                break;
        }

        rig.Record.Round();

        StringAssert.Contains(rig.Disk.All(onlyPressed: true), "CPU 60.0");
    }

    /// <summary>Otherwise 11 hours of control would not fit into the limit.</summary>
    [TestMethod]
    public async Task WhatIsTheSameAsBeforeGetsNoSecondLine()
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Take(rig.Sample(60));
        for (int time = 0; time < 2; time++)
        {
            _ = await rig.AskAsync(RuntimeIpcOperation.GetTelemetrySample);
            rig.Record.Take(rig.Decision(60, "calm", shouldWrite: false));
            rig.Record.Take(new RazerWatchdogCheckEvent(
                rig.NextNumber,
                rig.Clock.UtcNow,
                "check",
                rig.Hardware.ModeState));
        }

        rig.Record.Round();
        Assert.AreEqual(1, Count(rig.Disk.All(), "  temp    "));
        Assert.AreEqual(1, Count(rig.Disk.All(), "  decide  "));
        Assert.AreEqual(1, Count(rig.Disk.All(), "mode seen: "));

        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetTelemetrySample);
        rig.Record.Round();
        Assert.AreEqual(2, Count(rig.Disk.All(), "  temp    "));
    }

    [TestMethod]
    public async Task ALookThatFailedSaysSoAndThereAreSixHundredAMinuteAtMost()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        for (int count = 0; count < 650; count++)
        {
            rig.Tell(RuntimeIpcOperation.LookAtPerformanceState, null, null);
        }

        rig.Record.Round();
        Assert.AreEqual(600, Count(rig.Disk.All(), "  look    failed\r\n"));

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.Record.Round();
        rig.Tell(RuntimeIpcOperation.LookAtPerformanceState, null, null);
        rig.Record.Round();
        StringAssert.Contains(rig.Disk.All(), "  looks   app 650\r\n");
        Assert.AreEqual(601, Count(rig.Disk.All(), "  look    failed\r\n"));
    }

    [TestMethod]
    public async Task AnEventFileSaysWhenItsFiveMinutesAreOver()
    {
        await using var rig = new RecordRig();
        rig.Record.Take(rig.Emergency());
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromSeconds(299));
        rig.Record.Take(rig.Notice("still in it"));
        rig.Record.Round();
        Assert.IsFalse(rig.Disk.All("event").Contains(RecordText.EndOfFile));

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.Record.Round();
        rig.Record.Take(rig.Notice("too late"));
        rig.Record.Round();

        string text = rig.Disk.All("event", onlyPressed: true);
        StringAssert.Contains(text, "still in it");
        StringAssert.EndsWith(
            text,
            "  end     end of this file: The 5 minutes after the trouble are over.\r\n");
        StringAssert.Contains(rig.Disk.All(), "too late");
    }

    [TestMethod]
    public async Task WhatWasNotWrittenIsCountedAndAFullDiskThatIsFreeAgainIsUsed()
    {
        var logger = new MadeUpLogger();
        await using var rig = new RecordRig(logger: logger);
        rig.Record.Round();
        Assert.IsTrue(rig.Record.Status.Writing);
        DateTimeOffset? since = rig.Record.Status.Since;

        rig.Disk.WriteError = new IOException("full", unchecked((int)0x80070070));
        rig.Record.Take(rig.Notice("lost one"));
        rig.Record.Round();
        RecordStatus status = rig.Record.Status;
        Assert.IsTrue(status is { Wanted: true, Writing: false, Since: null });
        Assert.AreEqual(RecordStatus.DiskFull, status.WhyNot);
        rig.Clock.Advance(TimeSpan.FromSeconds(29));
        rig.Disk.WriteError = null;
        rig.Record.Take(rig.Notice("lost two"));
        rig.Record.Round();
        Assert.IsFalse(rig.Record.Status.Writing, "The next try comes after 30 seconds.");

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.Record.Take(rig.Notice("kept"));
        rig.Record.Round();

        status = rig.Record.Status;
        Assert.IsTrue(status is { Writing: true, WhyNot: null, WhyNotDetail: null });
        Assert.IsTrue(status.Since > since);
        string text = rig.Disk.Text(rig.Disk.Names("record").Single());
        StringAssert.Contains(text, "lost 2 things between 03:00:00 and 03:00:30");
        StringAssert.Contains(text, "kept");
        Assert.IsFalse(text.Contains("lost one"));
        Assert.AreEqual(1, logger.Warnings);

        rig.Disk.Free = RuntimeRecord.FreeBytesNeeded - 1;
        rig.Record.Take(rig.Notice("no room"));
        rig.Record.Round();
        Assert.AreEqual(RecordStatus.DiskFull, rig.Record.Status.WhyNot);
        Assert.AreEqual(1, logger.Warnings, "One in each start of the service is enough.");
    }

    [TestMethod]
    public async Task TroubleWhileTheDiskFailsGetsItsFileLater()
    {
        await using var rig = new RecordRig();
        rig.Disk.Refusal = new IOException("injected");
        rig.Record.Take(rig.Notice("before"));
        rig.Record.Take(rig.Emergency());
        rig.Record.Round();
        Assert.AreEqual(0, rig.Disk.Names().Length);

        rig.Disk.Refusal = null;
        rig.Clock.Advance(TimeSpan.FromSeconds(30));
        rig.Record.Round();

        StringAssert.Contains(rig.Disk.All("event"), "before");
        StringAssert.Contains(rig.Disk.All("event"), "TROUBLE emergency");
    }

    [TestMethod]
    public async Task ADiskThatDoesNotAnswerIsReported()
    {
        await using var rig = new RecordRig();
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));
        Assert.IsTrue(rig.Record.Status is { Wanted: true, Writing: false, WhyNot: null });

        rig.Clock.Advance(TimeSpan.FromSeconds(11));
        Assert.AreEqual(RecordStatus.DiskSilent, rig.Record.Status.WhyNot);

        rig.Disk.Answer();
        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Record.Status.Writing, Patience));
        Assert.IsNull(rig.Record.Status.WhyNot);
    }

    [TestMethod]
    public async Task ADiskThatFallsSilentIsABreak()
    {
        await using var rig = new RecordRig();
        rig.Record.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Record.Status.Writing, Patience));
        DateTimeOffset? since = rig.Record.Status.Since;

        rig.Disk.Hang();
        rig.Record.Take(rig.Notice("something to write"));
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));
        Assert.IsTrue(rig.Record.Status.Writing);
        rig.Clock.Advance(TimeSpan.FromSeconds(11));
        RecordStatus silent = rig.Record.Status;
        Assert.IsTrue(silent is { Wanted: true, Writing: false, Since: null });
        Assert.AreEqual(RecordStatus.DiskSilent, silent.WhyNot);

        RecordStatus answer = rig.Record.Set(true);
        Assert.IsTrue(answer is { Wanted: true, Writing: false, WhyNot: null });
        Assert.AreEqual(RecordStatus.DiskSilent, rig.Record.Status.WhyNot);

        rig.Disk.Answer();
        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Record.Status.Writing, Patience));
        Assert.IsTrue(rig.Record.Status.Since > since);
        Assert.IsNull(rig.Record.Status.WhyNot);
    }

    // --- Limits ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task ThereAreNeverMoreThanFiftyMegabytes()
    {
        await using var rig = new RecordRig();
        for (int day = 1; day <= 28; day++)
        {
            rig.Disk.Put($"record 2026-01-{day:00} 000000.txt", 1_500_000);
        }

        foreach (string word in new[] { "emergency", "ended", "fault" })
        {
            for (int day = 1; day <= 7; day++)
            {
                rig.Disk.Put($"event 2026-01-{day:00} 000000 {word}.txt", 2_000_000);
            }
        }

        string filler = new('x', 990);
        for (int round = 0; round < 5; round++)
        {
            for (int count = 0; count < 3_900; count++)
            {
                rig.Record.Take(rig.Notice(filler));
            }

            rig.Record.Round();
            IReadOnlyList<(string Name, long Length)> records =
                [.. rig.Disk.Files().Where(file => file.Name.StartsWith("record"))];
            Assert.IsTrue(records.Sum(file => file.Length) <= 30_000_000);
            Assert.IsTrue(records.Max(file => file.Length) <= 5_000_000);
        }

        CollectionAssert.DoesNotContain(rig.Disk.Names(), "record 2026-01-01 000000.txt");
        Assert.AreEqual(21, rig.Disk.Names("event").Length, "Each kind pushes out only its own.");
        AssertEveryFileBeginsWithTheHeader(rig, "record 2026-08");

        rig.Record.Take(rig.Emergency());
        rig.Record.Round();
        Assert.AreEqual(5, rig.Disk.Names("event").Count(name => name.Contains("emergency")));
        Assert.AreEqual(7, rig.Disk.Names("event").Count(name => name.Contains("fault")));

        rig.Record.Take(rig.Notice(filler));
        for (int count = 0; count < 3_000; count++)
        {
            rig.Record.Take(rig.Notice(filler));
        }

        rig.Record.Round();
        string text = rig.Disk.All("event 2026-08");
        Assert.IsTrue(text.Length is > 1_900_000 and <= 2_000_000, $"{text.Length}");
        StringAssert.EndsWith(
            text,
            "  end     end of this file: The file is full, the rest is in the record files.\r\n");
        StringAssert.StartsWith(text, "BladeControl record, format 1.");
    }

    [TestMethod]
    public async Task ThereAreNeverMoreThanFortyRecordFiles()
    {
        await using var rig = new RecordRig();
        for (int second = 0; second < 50; second++)
        {
            rig.Disk.Put($"record 2026-01-01 0000{second:00}.txt", 10);
        }

        rig.Record.Round();

        Assert.AreEqual(40, rig.Disk.Names("record").Length);
        CollectionAssert.DoesNotContain(rig.Disk.Names(), "record 2026-01-01 000010.txt");
        CollectionAssert.Contains(rig.Disk.Names(), "record 2026-01-01 000011.txt");
    }

    [TestMethod]
    public async Task OldFilesThatCannotGoStopTheRecord()
    {
        await using var rig = new RecordRig();
        for (int day = 1; day <= 6; day++)
        {
            string name = $"record 2026-01-0{day} 000000.txt";
            rig.Disk.Put(name, 5_000_000);
            _ = rig.Disk.Held.Add(name);
        }

        rig.Record.Round();
        Assert.AreEqual(RecordStatus.CannotDelete, rig.Record.Status.WhyNot);
        Assert.AreEqual(6, rig.Disk.Names().Length);

        // One that somebody holds is not in the way while a newer one can go.
        _ = rig.Disk.Held.Remove("record 2026-01-03 000000.txt");
        _ = rig.Record.Set(true);
        rig.Record.Round();
        Assert.IsTrue(rig.Record.Status.Writing);
        CollectionAssert.DoesNotContain(rig.Disk.Names(), "record 2026-01-03 000000.txt");
    }

    // --- What counts as trouble ------------------------------------------------------------------

    /// <summary>The same for both, apart from the lock: heat ends a watched Fixed without one.</summary>
    [DataTestMethod]
    [DataRow(Dynamic, "emergency")]
    [DataRow(Fixed, "ended")]
    public async Task HeatThatLastsGetsAFileAndStopsAfterItNone(string kind, string word)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Ready(rig.Runtime.GetStatus);
        Begin(rig, kind);
        rig.Telemetry.FixedCpuTemperature = 100;
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 14);

        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.StopThermalControl);
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.StopThermalControl);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), $" {word}.txt");
        Assert.AreEqual(1, Count(rig.Disk.All(), "TROUBLE"));
        AssertNothingWasMissed(rig, besides: 7);
    }

    [TestMethod]
    public async Task FansThatSomethingElseTookAreAnEmergency()
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new OwnershipLostEvent(1, rig.Clock.UtcNow, "Both fans are in Auto."));
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " emergency.txt");
    }

    /// <summary>
    /// A Stop makes the event of an end itself. While another order waits for its turn, the cycle that
    /// is running can still end Fixed, and then the runtime forgets it: only the event tells of it.
    /// </summary>
    [DataTestMethod]
    [DataRow(RuntimeIpcOperation.StopThermalControl, "", false)]
    [DataRow(RuntimeIpcOperation.ApplyFanProfile, "Auto", true)]
    [DataRow(RuntimeIpcOperation.StartThermalControl, "default", true)]
    public async Task OnlyTheEndThatAStopMakesIsNoTrouble(
        RuntimeIpcOperation order,
        string payload,
        bool isTrouble)
    {
        await using var rig = new RecordRig();
        var listener = (IPipeListener)rig.Record;
        RuntimeIpcRequest request = RecordRig.Request(order, order switch
        {
            RuntimeIpcOperation.ApplyFanProfile => new ApplyFanProfileRequest(payload, null, null),
            RuntimeIpcOperation.StartThermalControl => new StartThermalControlRequest(payload),
            _ => null
        });
        listener.Asked(request);
        rig.Record.Take(rig.Stopped());
        listener.Answered(
            request,
            new RuntimeIpcResponse(1, request.RequestId, true, null, null),
            TimeSpan.Zero,
            1);
        rig.Record.Round();
        Assert.AreEqual(isTrouble ? 1 : 0, rig.Disk.Names("event").Length);

        rig.Record.Take(rig.Stopped());
        rig.Record.Round();
        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " ended.txt");
    }

    [TestMethod]
    public async Task FirmwareOverAFixedIsNoTrouble()
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, Fixed);
        RuntimeIpcResponse answer = await rig.AskAsync(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Auto", null, null));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Record.Round();

        Assert.IsTrue(answer.Data is ApplyProfileResultDto { Succeeded: true });
        Assert.AreEqual(0, rig.Disk.Names("event").Length);
        AssertNothingWasMissed(rig, besides: 3);
    }

    /// <summary>After a pause the service tries by itself until the laptop has its fans.</summary>
    [TestMethod]
    public async Task TheTriesAfterAnEndAreTheSameTrouble()
    {
        await using var rig = new RecordRig();
        for (int count = 0; count < 3; count++)
        {
            rig.Record.Take(rig.Stopped());
            rig.Record.Round();
            rig.Clock.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.AreEqual(1, Count(rig.Disk.All(), "TROUBLE"));
        Assert.AreEqual(2, Count(rig.Disk.All("event"), "  event   made-up end"));

        rig.Tell(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"),
            null);
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();
        Assert.AreEqual(2, Count(rig.Disk.All(), "TROUBLE"), "This one had begun anew.");
    }

    /// <summary>The first one ends while the order waits, and the second what the order began.</summary>
    [DataTestMethod]
    [DataRow(Fixed, true, 2)]
    [DataRow(Fixed, false, 1)]
    [DataRow(Dynamic, true, 2)]
    [DataRow(Dynamic, false, 1)]
    public async Task AnEndBeforeAnOrderIsCarriedOutHidesNoLaterOne(
        string kind,
        bool isCarriedOut,
        int files)
    {
        await using var rig = new RecordRig();
        var listener = (IPipeListener)rig.Record;
        RuntimeIpcRequest request = kind == Fixed
            ? RecordRig.Request(
                RuntimeIpcOperation.ApplyFanProfile,
                new ApplyFanProfileRequest(Fixed, 3000, 3000))
            : RecordRig.Request(
                RuntimeIpcOperation.StartThermalControl,
                new StartThermalControlRequest("default"));
        listener.Asked(request);
        rig.Record.Take(rig.Stopped());
        listener.Answered(
            request,
            kind == Fixed
                ? new RuntimeIpcResponse(
                    1,
                    request.RequestId,
                    true,
                    new ApplyProfileResultDto(isCarriedOut, "made-up", "made-up"),
                    null)
                : new RuntimeIpcResponse(1, request.RequestId, isCarriedOut, null, null),
            TimeSpan.Zero,
            1);
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        rig.Record.Round();
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();

        Assert.AreEqual(files, rig.Disk.Names("event").Count(name => name.EndsWith(" ended.txt")));
    }

    [TestMethod]
    public async Task TheTriesAfterAFaultInAStatusAreTheSameTrouble()
    {
        await using var rig = new RecordRig();
        RuntimeStatusDto status = (await rig.StatusAsync()) with
        {
            State = "Faulted",
            LastFailureReason = "made-up fault"
        };
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        rig.Record.Round();
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " fault.txt");
        Assert.AreEqual(1, Count(rig.Disk.All(), "TROUBLE"));
    }

    [DataTestMethod]
    [DataRow(Dynamic, "Pause")]
    [DataRow(Fixed, "Emergency")]
    public async Task AnEndThatOnlyTheStatusShowsIsTroubleOnce(string kind, string because)
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        RuntimeStatusDto status = Ended(await rig.StatusAsync());
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " ended.txt");
        string line = $"TROUBLE ended: {kind} ended by itself: {because}";
        Assert.AreEqual(1, Count(rig.Disk.All(), line));

        // The next one is news too when the clock of the computer was set back in between.
        rig.Clock.ClockChange = TimeSpan.FromHours(-2);
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, Ended(status));
        rig.Record.Round();
        Assert.AreEqual(2, Count(rig.Disk.All(), line));

        RuntimeStatusDto Ended(RuntimeStatusDto before) => kind == Dynamic
            ? before with { DynamicEnding = new DynamicEnding(rig.Clock.UtcNow, because) }
            : before with
            {
                FixedProtection = new FixedProtection(
                    IsWatching: false,
                    EndedAt: rig.Clock.UtcNow,
                    EndedBecause: because)
            };
    }

    [TestMethod]
    public async Task AStopWhoseAnswerWasLostHidesNoLaterEnd()
    {
        await using var rig = new RecordRig();
        ((IPipeListener)rig.Record).Asked(
            RecordRig.Request(RuntimeIpcOperation.StopThermalControl, null));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " ended.txt");
    }

    /// <summary>An end that the laptop did not confirm is told by its event and by the status.</summary>
    [DataTestMethod]
    [DataRow("made-up end", 0)]
    [DataRow("another fault", 1)]
    public async Task AFaultAfterAnEndIsNewsOnlyWithOtherWords(string failure, int files)
    {
        await using var rig = new RecordRig();
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        rig.Record.Round();
        RuntimeStatusDto status = (await rig.StatusAsync()) with
        {
            State = "Faulted",
            LastFailureReason = failure,
            TotalEventCount = 9
        };
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Record.Round();

        Assert.AreEqual(files, rig.Disk.Names("event").Count(name => name.EndsWith(" fault.txt")));
    }

    [DataTestMethod]
    [DataRow("Faulted")]
    [DataRow("EmergencyHandoff")]
    public async Task AFaultThatOnlyTheStatusShowsIsTroubleOnce(string state)
    {
        await using var rig = new RecordRig();
        RuntimeStatusDto status = (await rig.StatusAsync()) with
        {
            State = state,
            LastFailureReason = "made-up fault"
        };
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, status);
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " fault.txt");
        Assert.AreEqual(1, Count(rig.Disk.All(), $"TROUBLE fault: {state}: made-up fault"));
    }

    [TestMethod]
    public async Task AStatusFromBeforeTheTroubleSaysNothingNew()
    {
        await using var rig = new RecordRig();
        RuntimeStatusDto status = await rig.StatusAsync();
        RuntimeStatusDto after = status with { State = "EmergencyHandoff", TotalEventCount = 9 };
        rig.Record.Take(new EmergencyHandoffEvent(9, rig.Clock.UtcNow, "made-up heat", true));
        rig.Tell(
            RuntimeIpcOperation.GetRuntimeStatus,
            null,
            status with { State = "Running", TotalEventCount = 8 });
        rig.Tell(RuntimeIpcOperation.GetRuntimeStatus, null, after);
        rig.Record.Round();

        Assert.AreEqual(1, Count(rig.Disk.All(), "TROUBLE"));
    }

    [TestMethod]
    public async Task AnEmergencyAfterOtherTroubleGetsItsOwnFile()
    {
        await using var rig = new RecordRig();
        rig.Record.Take(rig.Stopped());
        rig.Record.Take(rig.Stopped());
        rig.Record.Round();
        Assert.AreEqual(1, rig.Disk.Names("event").Length);

        rig.Record.Take(rig.Emergency());
        rig.Record.Take(rig.Stopped());
        rig.Record.Take(rig.Emergency());
        rig.Record.Round();

        Assert.AreEqual(2, rig.Disk.Names("event").Length, "The second one goes into the same file.");
        string ended = rig.Disk.Text(rig.Disk.Names("event").Single(name => name.Contains("ended")));
        StringAssert.EndsWith(
            ended,
            "  end     end of this file: An emergency came, and has a file of its own.\r\n");
        string emergency = rig.Disk.Text(
            rig.Disk.Names("event").Single(name => name.Contains("emergency")));
        Assert.AreEqual(2, Count(emergency, "TROUBLE emergency"));
    }

    /// <summary>The whole host with a real pipe server, ended by a stop somebody asked for.</summary>
    [TestMethod]
    public async Task TheEndOfTheServiceIsNoTroubleAndItsLastLineSaysSo()
    {
        await using var rig = new RecordRig(withRecord: false) { HostEndsTheRuntime = true };
        using var stop = new CancellationTokenSource();
        string endpoint = $"BladeControl.Tests.{Guid.NewGuid():N}";
        string? end = null;
        rig.Runtime.EventPublished += item => end = item is SessionStoppedEvent ? item.Message : end;
        rig.Record.Gpu("Made-up GPU");
        Task<int> serving = RuntimeWindowsHost.ServeAsync(
            rig.Runtime,
            rig.Dispatcher,
            stop.Token,
            pipeName: endpoint,
            record: rig.Record);
        _ = rig.Runtime.LookAtPerformanceState();
        Begin(rig, Fixed);
        StringAssert.Contains(
            await AskThePipeAsync(endpoint, "\"SetRecord\",\"Payload\":{\"On\":true}"),
            "\"Succeeded\":true");
        stop.Cancel();
        Assert.AreEqual(RuntimeHostExitCode.Success, await serving.WaitAsync(Patience));
        rig.Record.Dispose();

        string text = rig.Disk.All(onlyPressed: true);
        Assert.AreEqual(0, rig.Disk.Names("event").Length, text);
        StringAssert.Contains(text, "ready. State Stopped. Both zones Custom + Auto. GPU Made-up GPU");
        StringAssert.Contains(text, "  host    the service ends");
        StringAssert.EndsWith(text, "  host    service ended\r\n");

        // The host itself has connected the record with the runtime and with the pipe.
        StringAssert.Contains(text, "  razer   0D82 ");
        StringAssert.Contains(text, "  razer   0D88 ");
        StringAssert.Contains(text, "  order   record on\r\n");
        StringAssert.Contains(text, "  answer  taken, after ");
        Assert.IsNotNull(end);
        StringAssert.Contains(
            text[text.IndexOf("the service ends", StringComparison.Ordinal)..],
            $"  event   {end}");
    }

    [TestMethod]
    public async Task AStartThatFailsIsAFault()
    {
        await using var rig = new RecordRig(withRecord: false) { HostEndsTheRuntime = true };
        rig.Hardware.AutoSucceeds = false;
        rig.Hardware.SetMode(RazerPerformanceMode.Balanced, RazerFanMode.Manual);

        int code = await RuntimeWindowsHost.ServeAsync(
            rig.Runtime,
            rig.Dispatcher,
            CancellationToken.None,
            record: rig.Record).WaitAsync(Patience);
        rig.Record.Dispose();

        Assert.AreEqual(RuntimeHostExitCode.HostFailure, code);
        StringAssert.EndsWith(rig.Disk.Names("event").Single(), " fault.txt");
        StringAssert.Contains(rig.Disk.All("event"), "ORPHANED MANUAL MODE RECOVERY FAILED");
        StringAssert.EndsWith(
            rig.Disk.All("event"),
            "  end     end of this file: The service ended.\r\n");
    }

    [TestMethod]
    public async Task AStartThatFindsAnOldLockIsNoTrouble()
    {
        await using var rig = new RecordRig(emergencyLock: new SavedLock("made-up old heat"));
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Ready(rig.Runtime.GetStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Record.Round();

        Assert.AreEqual(0, rig.Disk.Names("event").Length);
        StringAssert.Contains(rig.Disk.All(), "ready. State EmergencyHandoff.");
        StringAssert.Contains(rig.Disk.All(), "made-up old heat");
        AssertNothingWasMissed(rig, besides: 2);
    }

    /// <summary>The app shows the newest file as the last trouble, and two of these are kept.</summary>
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SwitchingItOnFindsNoNewTroubleInAnOldLock(bool wasOnBefore)
    {
        await using var rig = new RecordRig(
            wanted: wasOnBefore,
            emergencyLock: new SavedLock("made-up old heat"));
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Ready(rig.Runtime.GetStatus);
        if (wasOnBefore)
        {
            rig.Record.Take(rig.Emergency());
            rig.Record.Round();
            _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        }

        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        rig.Record.Round();

        StringAssert.Contains(rig.Disk.All(), "  state   EmergencyHandoff.");
        CollectionAssert.AreEqual(
            wasOnBefore ? ["event 2026-08-17 030000 emergency.txt"] : Array.Empty<string>(),
            rig.Disk.Names("event"));
    }

    // --- What the line about the state says of the mode ------------------------------------------

    /// <summary>
    /// The last look of the control loop stays in the status after its end. It must not be written as
    /// the state of a laptop that has its fans back.
    /// </summary>
    [DataTestMethod]
    [DataRow(Dynamic, "Stop", "Running.")]
    [DataRow(Fixed, "Stop", "Stopped.")]
    [DataRow(Fixed, "Firmware", "Stopped.")]
    public async Task TheStateNamesTheZonesOnlyWhileTheFansAreHeld(string kind, string end, string on)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Ready(rig.Runtime.GetStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        Begin(rig, kind);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        await HoldTheFansAsync(rig);

        _ = end == "Stop"
            ? await rig.AskAsync(RuntimeIpcOperation.StopThermalControl)
            : await rig.AskAsync(
                RuntimeIpcOperation.ApplyFanProfile,
                new ApplyFanProfileRequest("Auto", null, null));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);

        // Fixed is no state of its own, so there is nothing to say before its first look.
        AssertStatesAre(
            rig,
            [
                .. kind == Dynamic ? [on] : Array.Empty<string>(),
                $"{on} Both zones Custom + Manual.",
                "Stopped."
            ]);
        StringAssert.Contains(rig.Disk.All(), "ready. State Stopped. Both zones Custom + Auto. GPU ");
    }

    [TestMethod]
    public async Task ANewDynamicIsNotDescribedWithTheModeOfTheLastOne()
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, Dynamic);
        await HoldTheFansAsync(rig);
        _ = await rig.AskAsync(RuntimeIpcOperation.StopThermalControl);

        ChangeToBalanced(rig);
        Begin(rig, Dynamic);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        await HoldTheFansAsync(rig);

        AssertStatesAre(
            rig,
            "Running. Both zones Custom + Manual.",
            "Stopped.",
            "Running.",
            "Running. Both zones Balanced + Manual.");
    }

    /// <summary>
    /// Nothing in the status says when a Fixed began, and Firmware makes no event. So the end of the
    /// one before can be seen only in the order, or not at all.
    /// </summary>
    [DataTestMethod]
    [DataRow("seen")]
    [DataRow("while the record is off")]
    [DataRow("while the queue is full")]
    public async Task ANewFixedIsNotDescribedWithTheModeOfTheLastOne(string end)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, Fixed);
        await HoldTheFansAsync(rig);
        rig.Record.Round();

        if (end == "seen")
        {
            _ = await rig.AskAsync(
                RuntimeIpcOperation.ApplyFanProfile,
                new ApplyFanProfileRequest("Auto", null, null));
        }
        else
        {
            if (end == "while the record is off")
            {
                _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
            }

            for (int count = 0; end == "while the queue is full" && count < 5_000; count++)
            {
                rig.Record.Take(rig.Exchange());
            }

            Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);
        }

        ChangeToBalanced(rig);
        Begin(rig, Fixed);
        if (end == "while the record is off")
        {
            _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        }

        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        await HoldTheFansAsync(rig);

        AssertStatesAre(
            rig,
            "Stopped. Both zones Custom + Manual.",
            "Stopped.",
            "Stopped. Both zones Balanced + Manual.");
    }

    [TestMethod]
    public async Task ARecordSwitchedOnLongAfterASessionDoesNotTellOfIt()
    {
        await using var rig = new RecordRig(wanted: false);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, Dynamic);
        await HoldTheFansAsync(rig);
        _ = await rig.AskAsync(RuntimeIpcOperation.StopThermalControl);
        rig.Clock.Advance(TimeSpan.FromMinutes(22));

        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);

        AssertStatesAre(rig, "Stopped.");
    }

    /// <summary>The next look comes within seconds.</summary>
    [DataTestMethod]
    [DataRow(Dynamic, "Running.")]
    [DataRow(Fixed, "Stopped.")]
    public async Task ARecordSwitchedOnDuringControlNamesTheZonesFromTheNextLookOn(
        string kind,
        string on)
    {
        await using var rig = new RecordRig(wanted: false);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, kind);
        await HoldTheFansAsync(rig);

        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        await HoldTheFansAsync(rig);

        AssertStatesAre(rig, on, $"{on} Both zones Custom + Manual.");
    }

    [DataTestMethod]
    [DataRow(Dynamic, "heat", "EmergencyHandoff. Emergency: ")]
    [DataRow(Fixed, "heat", "Stopped.")]
    [DataRow(Dynamic, "taken", "Faulted. Failure: ")]
    public async Task AfterAnEndByItselfTheStateDoesNotSayThatTheFansAreHeld(
        string kind,
        string why,
        string state)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, kind);
        await HoldTheFansAsync(rig);
        if (why == "heat")
        {
            rig.Telemetry.FixedCpuTemperature = 100;
        }
        else
        {
            rig.Hardware.SetMode(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        }

        await HoldTheFansAsync(rig, cycles: 30);

        string[] states = States(rig);
        Assert.AreEqual(2, states.Length, string.Join('|', states));
        StringAssert.EndsWith(states[0], " Both zones Custom + Manual.");
        StringAssert.StartsWith(states[1], state);
        Assert.IsFalse(states[1].Contains("Both zones"), states[1]);
        StringAssert.Contains(rig.Disk.All("event"), $"  state   {states[1]}\r\n");
    }

    /// <summary>
    /// What was seen before a change of the mode is not the state after it. A change that failed may
    /// have written something all the same.
    /// </summary>
    [DataTestMethod]
    [DataRow(Dynamic, "Running.", true)]
    [DataRow(Dynamic, "Running.", false)]
    [DataRow(Fixed, "Stopped.", true)]
    [DataRow(Fixed, "Stopped.", false)]
    public async Task AfterAnOrderForTheModeTheZonesAreNamedFromTheNextLookOn(
        string kind,
        string on,
        bool taken)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, kind);
        await HoldTheFansAsync(rig);

        // The made-up laptop does not change its mode by itself.
        ChangeToBalanced(rig, held: true);
        var order = new ApplyPerformanceProfileRequest("Balanced", null, null);
        if (taken)
        {
            RuntimeIpcResponse answer =
                await rig.AskAsync(RuntimeIpcOperation.ApplyPerformanceProfile, order);
            Assert.IsTrue(answer.Data is ApplyProfileResultDto { Succeeded: true }, answer.Error);
        }
        else
        {
            rig.Tell(
                RuntimeIpcOperation.ApplyPerformanceProfile,
                order,
                new ApplyProfileResultDto(false, "RestorationFailed", "made-up failure"));
        }

        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        await HoldTheFansAsync(rig);

        AssertStatesAre(
            rig,
            $"{on} Both zones Custom + Manual.",
            on,
            $"{on} Both zones Balanced + Manual.");
    }

    /// <summary>
    /// The control loop may look while the order waits for its turn, and also between the change and
    /// its answer. Only the second look shows the new mode.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, "Running.")]
    [DataRow(true, "Running. Both zones Balanced + Manual.")]
    public async Task ALookBeforeTheAnswerCountsOnlyWhenItCameAfterTheChange(
        bool afterTheChange,
        string state)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, Dynamic);
        await HoldTheFansAsync(rig);

        RuntimeIpcRequest order = RecordRig.Request(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Balanced", null, null));
        ((IPipeListener)rig.Record).Asked(order);
        Look(RazerPerformanceMode.Custom);
        foreach (byte zone in new byte[] { 1, 2 })
        {
            rig.Record.Take(new ProtocolExchangeEvent(
                rig.NextNumber,
                rig.Clock.UtcNow,
                "made-up change",
                RecordRig.Trace(0x02, [0, zone, 0, 1], [0, zone, 0, 1])));
        }

        if (afterTheChange)
        {
            Look(RazerPerformanceMode.Balanced);
        }

        ((IPipeListener)rig.Record).Answered(
            order,
            new RuntimeIpcResponse(
                1,
                order.RequestId,
                true,
                new ApplyProfileResultDto(true, "Applied", "ok"),
                null),
            TimeSpan.FromMilliseconds(96),
            1);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);

        AssertStatesAre(rig, "Running. Both zones Custom + Manual.", state);

        void Look(RazerPerformanceMode mode) => rig.Record.Take(new RazerWatchdogCheckEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "made-up look",
            new RuntimeRazerModeState(mode, RazerFanMode.Manual, mode, RazerFanMode.Manual, [])));
    }

    /// <summary>
    /// The laptop may change its mode while it sleeps. However often the app asks, and although
    /// Windows says it twice, there is one line without the zones.
    /// </summary>
    [DataTestMethod]
    [DataRow(Dynamic, "Running.")]
    [DataRow(Fixed, "Stopped.")]
    public async Task AfterAPowerNoticeTheZonesAreNamedFromTheNextLookOn(string kind, string on)
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        Begin(rig, kind);
        await HoldTheFansAsync(rig);

        ChangeToBalanced(rig, held: true);
        foreach (string way in new[] { "service message", "callback" })
        {
            rig.Runtime.NotePowerNotice($"Windows says the laptop is awake again (18, {way}).");
            _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
            _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        }

        await HoldTheFansAsync(rig);

        AssertStatesAre(
            rig,
            $"{on} Both zones Custom + Manual.",
            on,
            $"{on} Both zones Balanced + Manual.");
    }

    /// <summary>Seven seconds, so with one look at the mode, and then the app asks.</summary>
    private static async Task HoldTheFansAsync(RecordRig rig, int cycles = 14)
    {
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: cycles);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
    }

    private static void ChangeToBalanced(RecordRig rig, bool held = false)
    {
        rig.Hardware.SetMode(
            RazerPerformanceMode.Balanced,
            held ? RazerFanMode.Manual : RazerFanMode.Auto);
        rig.Telemetry.GpuThermalLimits = FakeRuntimeTelemetry.BalancedGpuLimits;
    }

    private static string[] States(RecordRig rig)
    {
        const string kind = "  state   ";
        rig.Record.Round();
        return
        [
            .. rig.Disk.All().Split("\r\n")
                .Where(line => line.Contains(kind, StringComparison.Ordinal))
                .Select(line => line[(line.IndexOf(kind, StringComparison.Ordinal) + kind.Length)..])
        ];
    }

    private static void AssertStatesAre(RecordRig rig, params string[] expected) =>
        Assert.AreEqual(string.Join('\n', expected), string.Join('\n', States(rig)));

    // --- The switch ------------------------------------------------------------------------------

    [TestMethod]
    public async Task OffKeepsNothingAndOnGoesOnInTheSameFile()
    {
        var stored = new List<bool>();
        await using var rig = new RecordRig(store: stored.Add);
        rig.Record.Round();

        RuntimeIpcResponse answer =
            await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        Assert.AreEqual(new RecordStatus(false, false, LastWritten: rig.Clock.UtcNow), answer.Data);
        rig.Record.Round();
        StringAssert.EndsWith(rig.Disk.All(onlyPressed: true), "  answer  taken, after 3 ms, from app\r\n");
        StringAssert.Contains(rig.Disk.All(), "  order   record off");

        long taken = rig.Record.Taken;
        int log = rig.Disk.Log.Length;
        rig.Record.Take(rig.Emergency());
        _ = await rig.AskAsync(RuntimeIpcOperation.StopThermalControl);
        rig.Clock.Advance(TimeSpan.FromHours(2));
        rig.Record.Round();
        Assert.AreEqual(taken, rig.Record.Taken);
        Assert.AreEqual(log, rig.Disk.Log.Length);

        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        Assert.IsTrue((await rig.StatusAsync()).Record is { Wanted: true, Writing: false });
        rig.Record.Round();
        Assert.IsTrue((await rig.StatusAsync()).Record is { Wanted: true, Writing: true });
        Assert.AreEqual(1, rig.Disk.Names("record").Length);
        StringAssert.Contains(rig.Disk.All(), "  order   record on");
        CollectionAssert.AreEqual(new[] { false, true }, stored);
    }

    /// <summary>A quick "off, on" shortly before must not cut it off.</summary>
    [TestMethod]
    public async Task TheAnswerToOffIsTheLastLineAlsoWhenARoundComesInBetween()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        _ = rig.Record.Set(false);
        rig.Record.Round();
        _ = rig.Record.Set(true);
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromSeconds(3));

        var listener = (IPipeListener)rig.Record;
        RuntimeIpcRequest request =
            RecordRig.Request(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        listener.Asked(request);
        RecordStatus status = rig.Record.Set(false);
        rig.Record.Round();
        listener.Answered(
            request,
            new RuntimeIpcResponse(1, request.RequestId, true, status, null),
            TimeSpan.FromMilliseconds(3),
            1);
        rig.Record.Round();

        StringAssert.EndsWith(
            rig.Disk.All(onlyPressed: true),
            "  answer  taken, after 3 ms, from app\r\n");
    }

    /// <summary>Otherwise a record that somebody has switched off looks like a crash.</summary>
    [TestMethod]
    public async Task OffAndItsSenderAreTheLastLineAlsoAfterTooManyOrders()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        for (int count = 0; count < 10; count++)
        {
            _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(null));
        }

        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        rig.Record.Round();

        StringAssert.Contains(rig.Disk.All(), "  order   1 more orders\r\n");
        StringAssert.EndsWith(rig.Disk.All(onlyPressed: true), "  order   record off, from app\r\n");
    }

    [DataTestMethod]
    [DataRow("looks", "  looks   app 1\r\n", "  answer  taken, after 3 ms, from app\r\n")]
    [DataRow("lost", "  lost    lost 236 things between ", "  answer  taken, after 3 ms, from app\r\n")]
    [DataRow("orders", "  order   3 more orders\r\n", "  order   record off, from app\r\n")]
    public async Task OffIsTheLastLineAlsoWhenAnotherOneIsDue(string what, string due, string last)
    {
        await using var rig = new RecordRig(places: 192);
        rig.Record.Round();
        if (what == "looks")
        {
            _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
            rig.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        for (int count = 0; what == "lost" && count < 300; count++)
        {
            rig.Record.Take(rig.Exchange());
        }

        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        for (int count = 0; what == "orders" && count < 12; count++)
        {
            _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(null));
        }

        rig.Record.Round();

        string text = rig.Disk.All(onlyPressed: true);
        StringAssert.Contains(text, due);
        StringAssert.EndsWith(text, last);
        Assert.AreEqual(1, Count(text, "  answer  taken, after 3 ms, from app\r\n"));
    }

    [TestMethod]
    public async Task OffIsTheLastLineAlsoWhenItFoundNoPlaceInTheQueue()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        _ = rig.Record.Set(false);
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromSeconds(2));
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.All(onlyPressed: true), "  order   record off\r\n");
    }

    [TestMethod]
    public async Task TheAnswerToOffIsThereAlsoWhenTheServiceEndsAtOnce()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        rig.Record.Dispose();

        string[] lines = rig.Disk.All(onlyPressed: true).Split("\r\n");
        StringAssert.EndsWith(lines[^3], "  answer  taken, after 3 ms, from app");
        StringAssert.EndsWith(lines[^2], "  host    service ended");
    }

    [TestMethod]
    public async Task TheAnswerToOffIsThereAlsoWhenItIsOnAgainBeforeTheNextRound()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        _ = rig.Record.Set(true);
        rig.Record.Round();
        rig.Record.Round();

        StringAssert.EndsWith(rig.Disk.All(), "  answer  taken, after 3 ms, from app\r\n");
    }

    [TestMethod]
    public async Task TheAnswerToOnHasNoReasonBeforeTheNewTryHasFailed()
    {
        await using var rig = new RecordRig();
        rig.Disk.Refusal = new IOException("full", unchecked((int)0x80070070));
        rig.Record.Round();
        Assert.AreEqual(RecordStatus.DiskFull, rig.Record.Status.WhyNot);

        RuntimeIpcResponse answer =
            await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        Assert.AreEqual(new RecordStatus(Wanted: true, Writing: false), answer.Data);
        Assert.IsNull(rig.Record.Status.WhyNot);

        rig.Record.Round();
        Assert.AreEqual(RecordStatus.DiskFull, rig.Record.Status.WhyNot);
    }

    [TestMethod]
    public async Task AChoiceThatCannotBeStoredIsRefusedAndChangesNothing()
    {
        await using var rig = new RecordRig(store: _ => throw new IOException("injected"));

        RuntimeIpcResponse answer =
            await rig.AskAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));

        Assert.IsFalse(answer.Succeeded);
        Assert.IsTrue(rig.Record.Status.Wanted);
    }

    [TestMethod]
    public void TheChoiceIsKeptInTheRegistryAndATestBuildBeginsWithOn()
    {
        const string release = "0.2.1+0123abc-def";
        const string test = "0.2.1-test+0123abc";
        string path = $@"Software\BladeControl.Tests.{Guid.NewGuid():N}";
        try
        {
            var choice = new RecordSwitch(RegistryHive.CurrentUser, path);
            Assert.IsFalse(choice.Read(release));
            Assert.IsTrue(choice.Read(test));

            choice.Save(true);
            Assert.IsTrue(new RecordSwitch(RegistryHive.CurrentUser, path).Read(release));
            choice.Save(false);
            Assert.IsFalse(new RecordSwitch(RegistryHive.CurrentUser, path).Read(test));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    // --- The end ---------------------------------------------------------------------------------

    [TestMethod]
    public async Task ADiskThatHangsHoldsUpTheEndForTwoSeconds()
    {
        await using var rig = new RecordRig();
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));

        var watch = Stopwatch.StartNew();
        rig.Record.Dispose();

        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    // --- What is in it ---------------------------------------------------------------------------

    [TestMethod]
    public async Task ALineHoldsNothingPrivate()
    {
        await using var rig = new RecordRig();
        rig.Record.Take(rig.Notice(
            "one 'C:\\Users\\Some Body\\x.txt' two on laptop-of-somebody, " +
            "GPU-01234567-89ab-cdef-0123-456789abcdef at 00000000:01:00.0\r\n" +
            "2026-01-01 00:00:00.000  TROUBLE forged"));
        rig.Record.Take(rig.Notice(@"device \\?\hid#vid_1532&pid_0000#7&1&0&0000 is gone"));
        rig.Record.Take(rig.Notice(new string('y', 5000)));
        rig.Record.Round();

        string[] lines = rig.Disk.All().Split("\r\n");
        StringAssert.EndsWith(
            lines[^4],
            "event   one '<path>' two on <computer>, GPU-<id> at <id>  " +
            "2026-01-01 00:00:00.000  TROUBLE forged | #1");
        StringAssert.EndsWith(lines[^3], "event   device <path> | #2");
        Assert.AreEqual(RecordText.LongestLine, lines[^2].Length);
        StringAssert.EndsWith(lines[^2], "y | #3");
    }

    /// <summary>The service opens the laptop after it has made the record.</summary>
    [TestMethod]
    public async Task TheNameOfTheComputerIsAskedForOnTheWritersThread()
    {
        using var mayAnswer = new ManualResetEventSlim();
        var askedOn = new ConcurrentQueue<int>();
        await using var rig = new RecordRig(text: new WatchedText(() =>
        {
            askedOn.Enqueue(Environment.CurrentManagedThreadId);
            _ = mayAnswer.Wait(Patience);
            return ["LAPTOP-OF-SOMEBODY"];
        }));
        Assert.AreEqual(0, askedOn.Count, "Making the record does not ask.");

        try
        {
            rig.Record.Start();
            Assert.IsTrue(SpinWait.SpinUntil(() => !askedOn.IsEmpty, Patience));

            // The writer waits for Windows now, and the laptop is opened.
            Assert.IsTrue(rig.Runtime.InitializeHost());
            rig.Record.Take(rig.Notice("on laptop-of-somebody"));
        }
        finally
        {
            mayAnswer.Set();
        }

        Assert.IsTrue(SpinWait.SpinUntil(() => rig.Disk.All().Contains("on <computer>"), Patience));
        Assert.AreNotEqual(Environment.CurrentManagedThreadId, askedOn.Single());
    }

    /// <summary>Its bytes would read as a mode or a speed that nobody reported for this question.</summary>
    [TestMethod]
    public async Task AnAnswerToAnotherRequestGivesNoValues()
    {
        await using var rig = new RecordRig();
        Take(0x82, [0, 1, 0, 0], [0, 1, 4, 1], answerTo: 1);
        Take(0x82, [0, 1, 0, 0], [0, 1, 4, 1], answerTo: 2);
        Take(0x81, [0, 1, 0], [0, 1, 50], answerTo: 2);
        Take(0x87, [0, 1, 0], [0, 1, 3], answerTo: 2);
        rig.Record.Round();

        string[] lines = rig.Disk.All().Split("\r\n");
        StringAssert.EndsWith(
            lines[^5],
            "razer   0D82 ask zone 1: Custom + Manual | sent 00 01 00 00 | got 00 01 04 01 | #1");
        StringAssert.EndsWith(
            lines[^4],
            "razer   0D82 ask zone 1 | sent 00 01 00 00 | " +
            "answer to another request (0D82), got 00 01 04 01 | #2");
        StringAssert.EndsWith(
            lines[^3],
            "razer   0D81 ask fan 1 | sent 00 01 00 | " +
            "answer to another request (0D81), got 00 01 32 | #3");
        StringAssert.EndsWith(
            lines[^2],
            "razer   0D87 ask CPU level | sent 00 01 00 | " +
            "answer to another request (0D87), got 00 01 03 | #4");

        void Take(byte command, byte[] sent, byte[] got, byte answerTo) =>
            rig.Record.Take(new ProtocolExchangeEvent(
                rig.NextNumber,
                rig.Clock.UtcNow,
                "exchange",
                RecordRig.Trace(command, sent, got, answerTo)));
    }

    /// <summary>Another program may have asked for the serial number.</summary>
    [TestMethod]
    [DataRow((byte)2, "answer to another request (0082)")]
    [DataRow((byte)1, "answer to another command (0082)")]
    public async Task TheBytesOfAnAnswerOfAnotherClassStayOut(byte answerTo, string words)
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            RecordRig.Trace(0x82, [0, 1, 0, 0], [0x42, 0x59, 0x31, 0x32], answerTo, answerClass: 0)));
        rig.Record.Round();

        StringAssert.EndsWith(
            rig.Disk.All().Split("\r\n")[^2],
            $"razer   0D82 ask zone 1 | sent 00 01 00 00 | {words} | #1");
    }

    /// <summary>A busy laptop can send the question back, and its zeros are no mode.</summary>
    [TestMethod]
    public async Task AnAnswerThatIsNoSuccessGivesNoValues()
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            RecordRig.Trace(0x82, [0, 1, 0, 0], [0, 1, 0, 0], status: 1)));
        rig.Record.Round();

        StringAssert.EndsWith(
            rig.Disk.All().Split("\r\n")[^2],
            "razer   0D82 ask zone 1 | sent 00 01 00 00 | got 00 01 00 00, status 01 | #1");
    }

    /// <summary>The other speed, 0D81, is the one that was asked for.</summary>
    [TestMethod]
    public async Task TheMeasuredSpeedSaysThatItIsMeasured()
    {
        await using var rig = new RecordRig();
        Take(RecordRig.Trace(0x81, [0, 1, 0], [0, 1, 34]));
        Take(RecordRig.Trace(0x88, [0, 1, 0], [0, 1, 34]));
        Take(RecordRig.Trace(0x88, [0, 2, 0], [0, 2, 0]));
        Take(RecordRig.Trace(0x88, [0, 2, 0], null));
        Take(RecordRig.Trace(0x88, [0, 1, 0], [0, 1, 34], status: 1));
        Take(RecordRig.Trace(0x88, [0, 1, 0], [0, 1, 34], answerTo: 2));
        rig.Record.Round();

        string[] lines = rig.Disk.All().Split("\r\n");
        StringAssert.EndsWith(
            lines[^7],
            "razer   0D81 ask fan 1: 3400 rpm | sent 00 01 00 | got 00 01 22 | #1");
        StringAssert.EndsWith(
            lines[^6],
            "razer   0D88 ask measured speed of fan 1: 3400 rpm | sent 00 01 00 | got 00 01 22 | #2");
        StringAssert.EndsWith(
            lines[^5],
            "razer   0D88 ask measured speed of fan 2: 0 rpm or no value | " +
            "sent 00 02 00 | got 00 02 00 | #3");
        StringAssert.EndsWith(
            lines[^4],
            "razer   0D88 ask measured speed of fan 2 | sent 00 02 00 | no answer | #4");
        StringAssert.EndsWith(
            lines[^3],
            "razer   0D88 ask measured speed of fan 1 | sent 00 01 00 | got 00 01 22, status 01 | #5");
        StringAssert.EndsWith(
            lines[^2],
            "razer   0D88 ask measured speed of fan 1 | sent 00 01 00 | " +
            "answer to another request (0D88), got 00 01 22 | #6");

        void Take(RazerExchangeTrace trace) =>
            rig.Record.Take(new ProtocolExchangeEvent(
                rig.NextNumber,
                rig.Clock.UtcNow,
                "exchange",
                trace));
    }

    /// <summary>The speed asked for would read as the measured one, or a level as a speed.</summary>
    [DataTestMethod]
    [DataRow((byte)0x88, (byte)0x81, "0D88 ask measured speed of fan 1", "0D81")]
    [DataRow((byte)0x81, (byte)0x88, "0D81 ask fan 1", "0D88")]
    [DataRow((byte)0x87, (byte)0x81, "0D87 ask CPU level", "0D81")]
    public async Task AnAnswerToAnotherCommandGivesNoValues(
        byte command,
        byte answerCommand,
        string words,
        string answered)
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            RecordRig.Trace(command, [0, 1, 0], [0, 1, 3], answerCommand: answerCommand)));
        rig.Record.Round();

        StringAssert.EndsWith(
            rig.Disk.All().Split("\r\n")[^2],
            $"razer   {words} | sent 00 01 00 | answer to another command ({answered}), got 00 01 03 | #1");
    }

    /// <summary>A speed of fan 2 would read as the one of fan 1, or the GPU's level as the CPU's.</summary>
    [DataTestMethod]
    [DataRow((byte)0x88, "0D88 ask measured speed of fan 1", "fan")]
    [DataRow((byte)0x81, "0D81 ask fan 1", "fan")]
    [DataRow((byte)0x82, "0D82 ask zone 1", "zone")]
    [DataRow((byte)0x87, "0D87 ask CPU level", "chip")]
    public async Task AnAnswerForAnotherFanZoneOrChipGivesNoValues(
        byte command,
        string words,
        string what)
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            RecordRig.Trace(command, [0, 1, 0, 0], [0, 2, 3, 1])));
        rig.Record.Round();

        StringAssert.EndsWith(
            rig.Disk.All().Split("\r\n")[^2],
            $"razer   {words} | sent 00 01 00 00 | answer for another {what}, got 00 02 03 01 | #1");
    }

    /// <summary>BladeControl refuses these answers, so none of them is a speed in the record.</summary>
    [DataTestMethod]
    [DataRow((byte)0x88, (byte)2, true, "0D88 ask measured speed of fan 1", "damaged answer (0D88)")]
    [DataRow((byte)0x88, (byte)0, false, "0D88 ask measured speed of fan 1", "answer without a number (0D88)")]
    [DataRow((byte)0x88, (byte)1, true, "0D88 ask measured speed of fan 1", "damaged answer (0D88)")]
    [DataRow((byte)0x81, (byte)1, true, "0D81 ask fan 1", "damaged answer (0D81)")]
    public async Task AnAnswerThatBladeControlRefusesGivesNoValues(
        byte command,
        byte answerTo,
        bool wrongChecksum,
        string words,
        string wrong)
    {
        string line = await LineOfAsync(RecordRig.Trace(
            command,
            [0, 1, 0],
            [0, 1, 34],
            answerTo,
            spoil: report => wrongChecksum ? With(report, 89, (byte)(report[89] ^ 0xFF)) : report));

        StringAssert.EndsWith(line, $"razer   {words} | sent 00 01 00 | {wrong}, got 00 01 22 | #1");
    }

    [TestMethod]
    public async Task ADamagedAnswerOfAnotherClassKeepsItsBytesOut()
    {
        string line = await LineOfAsync(RecordRig.Trace(
            0x88,
            [0, 1, 0],
            [0x42, 0x59, 0x31],
            answerClass: 0,
            answerCommand: 0x82,
            spoil: report => With(report, 89, (byte)(report[89] ^ 0xFF))));

        StringAssert.EndsWith(
            line,
            "razer   0D88 ask measured speed of fan 1 | sent 00 01 00 | damaged answer (0082) | #1");
    }

    [TestMethod]
    public async Task APartOfALongerAnswerGivesNoValues()
    {
        string line = await LineOfAsync(RecordRig.Trace(
            0x88,
            [0, 1, 0],
            [0, 1, 34],
            spoil: report =>
            {
                report[3] = 1;
                return With(report, 89, RazerPacketCodec.CalculateChecksum(report.AsSpan(1)));
            }));

        StringAssert.EndsWith(
            line,
            "razer   0D88 ask measured speed of fan 1 | sent 00 01 00 | " +
            "part of a longer answer (0D88), got 00 01 22 | #1");
    }

    [DataTestMethod]
    [DataRow(0, "no answer")]
    [DataRow(1, "damaged answer")]
    [DataRow(2, "damaged answer")]
    [DataRow(8, "damaged answer")]
    [DataRow(9, "damaged answer (0D88), got nothing")]
    [DataRow(11, "damaged answer (0D88), got 00 01")]
    [DataRow(90, "damaged answer (0D88), got 00 01 22")]
    [DataRow(92, "damaged answer (0D88), got 00 01 22")]
    public async Task AnAnswerOfAWrongLengthGetsItsLine(int length, string words)
    {
        string line = await LineOfAsync(RecordRig.Trace(
            0x88,
            [0, 1, 0],
            [0, 1, 34],
            spoil: report =>
            {
                Array.Resize(ref report, length);
                return report;
            }));

        StringAssert.EndsWith(
            line,
            $"razer   0D88 ask measured speed of fan 1 | sent 00 01 00 | {words} | #1");
    }

    private static async Task<string> LineOfAsync(RazerExchangeTrace trace)
    {
        await using var rig = new RecordRig();
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            trace));
        rig.Record.Round();
        return rig.Disk.All().Split("\r\n")[^2];
    }

    private static byte[] With(byte[] report, int at, byte value)
    {
        report[at] = value;
        return report;
    }

    // --- The real speed of the fans --------------------------------------------------------------

    [DataTestMethod]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task DuringControlEachReadingOfTheRealSpeedIsOneLineAndNoEvent(string kind)
    {
        StatefulPerformanceTransport laptop = Laptop();
        await using RecordRig rig = WithLaptop(laptop);
        Begin(rig, kind);
        long total = rig.Runtime.GetStatus().TotalEventCount;
        var published = new List<RuntimeEvent>();
        rig.Runtime.EventPublished += published.Add;

        // The first cycle asks fan 1, and the fifth one, two seconds later, fan 2.
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 5);
        rig.Record.Round();

        string[] lines = SpeedLines(rig);
        Assert.AreEqual(2, lines.Length, rig.Disk.All());
        AssertIsASpeed(lines[0], fan: 1, "3800 rpm", "26");
        AssertIsASpeed(lines[1], fan: 2, "3700 rpm", "25");
        Assert.AreEqual(new FanSpeed(3800, 3700, 2), rig.Runtime.GetStatus().FanSpeed);

        Assert.AreEqual(total + published.Count, rig.Runtime.GetStatus().TotalEventCount);
        Assert.IsFalse(published.OfType<ProtocolExchangeEvent>().Any(IsForTheRealSpeed));
        Assert.IsFalse(rig.Runtime.GetStatus().RecentEvents
            .OfType<ProtocolExchangeEvent>().Any(IsForTheRealSpeed));
        RuntimeIpcResponse answer = await rig.Dispatcher.DispatchAsync(RecordRig.Request(
            RuntimeIpcOperation.GetRuntimeEvents,
            new GetRuntimeEventsRequest(total)));
        var batch = (RuntimeEventBatchDto)answer.Data!;
        Assert.IsTrue(batch.Events.Count > 0);
        Assert.IsFalse(JsonSerializer.Serialize(batch.Events).Contains("0D88"));
        AssertNothingWasMissed(rig);
    }

    [TestMethod]
    public async Task ALookOfTheAppGivesOneLineForEachFanAndNoneForItsOtherCommands()
    {
        StatefulPerformanceTransport laptop = Laptop();
        await using RecordRig rig = WithLaptop(laptop);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Round();
        int razer = Count(rig.Disk.All(), "  razer   ");
        long total = rig.Runtime.GetStatus().TotalEventCount;
        int asked = laptop.Requests.Count;

        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);
        rig.Record.Round();

        Assert.AreEqual(asked + 6, laptop.Requests.Count);
        string written = rig.Disk.All();
        Assert.AreEqual(razer + 2, Count(written, "  razer   "), written);
        Assert.AreEqual(1, Count(written, "  look    "), written);
        string[] lines = SpeedLines(rig);
        Assert.AreEqual(2, lines.Length, written);
        AssertIsASpeed(lines[0], fan: 1, "3800 rpm", "26");
        AssertIsASpeed(lines[1], fan: 2, "3700 rpm", "25");
        Assert.AreEqual(total, rig.Runtime.GetStatus().TotalEventCount);
    }

    /// <summary>The command line asks this way, and the app after a command.</summary>
    [TestMethod]
    public async Task AFullReadingGivesSixNumberedLinesAndOneWithoutANumberForEachFan()
    {
        await using RecordRig rig = WithLaptop(Laptop());
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Round();
        int before = RazerLines().Length;
        long total = rig.Runtime.GetStatus().TotalEventCount;

        _ = await rig.AskAsync(RuntimeIpcOperation.GetPerformanceState);
        rig.Record.Round();

        string[] lines = RazerLines()[before..];
        Assert.AreEqual(8, lines.Length, rig.Disk.All());
        for (int index = 0; index < 6; index++)
        {
            StringAssert.EndsWith(lines[index], $" | #{total + index + 1}");
            Assert.IsFalse(lines[index].Contains("0D88"), lines[index]);
        }

        AssertIsASpeed(lines[6], fan: 1, "3800 rpm", "26");
        AssertIsASpeed(lines[7], fan: 2, "3700 rpm", "25");
        Assert.AreEqual(total + 6, rig.Runtime.GetStatus().TotalEventCount);

        string[] RazerLines() =>
            [.. rig.Disk.All().Split("\r\n").Where(line => line.Contains("  razer   "))];
    }

    /// <summary>
    /// The next listener gets its turn, and the error does not reach the caller, so nothing depends
    /// on what that catches.
    /// </summary>
    [DataTestMethod]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task AListenerThatThrowsDisturbsNeitherTheReadingNorTheRecord(string kind)
    {
        StatefulPerformanceTransport laptop = Laptop();
        await using RecordRig rig = WithLaptop(laptop, withRecord: false);
        int thrown = 0;
        rig.Runtime.FanSpeedExchangeCompleted += (_, _) =>
        {
            thrown++;
            throw new InvalidOperationException("injected");
        };
        rig.Runtime.FanSpeedExchangeCompleted += rig.Record.TakeFanSpeed;
        Begin(rig, kind);

        // Fifteen seconds. A pause would leave three questions.
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 30);
        rig.Record.Round();

        Assert.AreEqual(8, laptop.FanSpeedRequests.Count);
        Assert.AreEqual(8, thrown);
        Assert.AreEqual(8, SpeedLines(rig).Length, "The next listener has its turn.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(3800, status.FanSpeed?.Fan1Rpm);
        Assert.AreEqual(3700, status.FanSpeed?.Fan2Rpm);
        Assert.IsNull(status.FanSpeed?.WhyNot);
        AssertIsOn(rig, kind);
    }

    /// <summary>How often the service asks again is not said here.</summary>
    [DataTestMethod]
    [DataRow("an error", " | no answer")]
    [DataRow("another request", " | answer to another request (0D88), got 00 01 26")]
    [DataRow("a wrong checksum", " | damaged answer (0D88), got 00 01 26")]
    [DataRow("another request and a wrong checksum", " | damaged answer (0D88), got 00 01 26")]
    [DataRow("no number", " | answer without a number (0D88), got 00 01 26")]
    [DataRow("another command", " | answer to another command (0D81), got 00 01 26")]
    [DataRow("another fan", " | answer for another fan, got 00 02 26")]
    [DataRow("no success", " | got 00 01 26, status 03")]
    public async Task AFailedOrForeignAnswerReadsAsSuchAndNeverAsASpeed(string fault, string words)
    {
        StatefulPerformanceTransport laptop = Laptop();
        laptop.AnswerFanSpeed = request =>
        {
            if (fault == "an error")
            {
                throw new IOException("injected");
            }

            byte[] report = RazerPacketCodec.EncodeHidFeatureReport(ScriptedRazerTransport.CreateResponse(
                request,
                status: (byte)(fault == "no success"
                    ? RazerResponseStatus.Failure
                    : RazerResponseStatus.Success),
                transactionId: fault.StartsWith("another request", StringComparison.Ordinal)
                    ? (byte)(request.TransactionId ^ 0x40)
                    : fault == "no number" ? (byte)0 : null,
                commandId: fault == "another command" ? RazerCommands.GetFanRpmCommandId : null,
                arguments: [0, (byte)(fault == "another fan" ? 2 : 1), 38]));
            return fault.EndsWith("wrong checksum", StringComparison.Ordinal)
                ? With(report, 89, (byte)(report[89] ^ 0xFF))
                : report;
        };
        await using RecordRig rig = WithLaptop(laptop);
        Begin(rig, Dynamic);

        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
        rig.Record.Round();

        string[] lines = SpeedLines(rig);
        Assert.IsTrue(lines.Length > 0);
        Assert.AreEqual(laptop.FanSpeedRequests.Count, lines.Length);
        foreach (string line in lines)
        {
            StringAssert.EndsWith(
                line,
                "  razer   0D88 ask measured speed of fan 1 | sent 00 01 00" + words);
        }

        Assert.IsNull(rig.Runtime.GetStatus().FanSpeed?.Fan1Rpm);
        Assert.AreEqual(0, rig.Disk.Names("event").Length, "It is no trouble.");
        AssertIsOn(rig, Dynamic);
    }

    [TestMethod]
    public async Task WithTheRecordOffTheRealSpeedIsNotPutIntoTheQueue()
    {
        await using RecordRig rig = WithLaptop(Laptop(), wanted: false);
        Assert.IsTrue(rig.Runtime.InitializeHost());

        _ = await rig.AskAsync(RuntimeIpcOperation.LookAtPerformanceState);

        Assert.AreEqual(3800, rig.Runtime.GetStatus().FanSpeed?.Fan1Rpm);
        Assert.AreEqual(2, rig.FanSpeedQuestions, "The record was told.");
        Assert.AreEqual(0, rig.Record.InTheQueue.Count());
        Assert.AreEqual(0, rig.Record.Taken + rig.Record.Lost);
    }

    /// <summary>Its fans turn at 3800 and 3700 RPM, whatever they are told.</summary>
    private static StatefulPerformanceTransport Laptop() => new(
        RazerPerformanceMode.Balanced,
        RazerCpuPerformanceLevel.Low,
        RazerGpuPerformanceLevel.Low);

    private static RecordRig WithLaptop(
        StatefulPerformanceTransport laptop,
        bool withRecord = true,
        bool wanted = true)
    {
        var rig = new RecordRig(withRecord, wanted, laptop: laptop);
        rig.Telemetry.GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName;
        rig.Telemetry.GpuThermalLimits = FakeRuntimeTelemetry.BalancedGpuLimits;
        rig.Telemetry.FixedCpuTemperature = 50;
        rig.Telemetry.FixedGpuTemperature = 45;
        return rig;
    }

    private static bool IsForTheRealSpeed(ProtocolExchangeEvent item) =>
        item.Exchange.CombinedCommand == 0x0D88;

    private static string[] SpeedLines(RecordRig rig) =>
        [.. rig.Disk.All().Split("\r\n").Where(line => line.Contains("  razer   0D88 "))];

    /// <summary>The whole line after its time, so it has no number of an event.</summary>
    private static void AssertIsASpeed(string line, int fan, string speed, string hex) =>
        StringAssert.EndsWith(
            line,
            $"  razer   0D88 ask measured speed of fan {fan}: {speed} | " +
            $"sent 00 0{fan} 00 | got 00 0{fan} {hex}");

    private static void AssertIsOn(RecordRig rig, string kind)
    {
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsTrue(kind == Fixed
            ? status.FixedProtection.IsWatching
            : status.State == RuntimeState.Running);
    }

    [TestMethod]
    public void ASenderIsKnownByItsWholePath()
    {
        const string own = @"C:\Program Files\BladeControl\Runtime";
        Assert.AreEqual(
            PipeSender.App,
            NativePipeMethods.SenderAt(@"C:\Program Files\BladeControl\BladeControl.UI.exe", own));
        Assert.AreEqual(
            PipeSender.CommandLine,
            NativePipeMethods.SenderAt(
                @"c:\program files\bladecontrol\Diagnostics\BladeControl.Cli.exe",
                own));
        Assert.AreEqual(
            PipeSender.AnotherProgram,
            NativePipeMethods.SenderAt(@"C:\Users\x\BladeControl.UI.exe", own));

        const string native = @"\Device\HarddiskVolume3\Program Files\BladeControl\";
        Assert.AreEqual(
            PipeSender.App,
            NativePipeMethods.SenderAt(native + "BladeControl.UI.exe", native + "Runtime"));
        Assert.AreEqual(PipeSender.AnotherProgram, NativePipeMethods.SenderAt(null, own));

        // A real process: this one is neither of the two.
        using IAskingProgram? me = NativePipeMethods.Open((uint)Environment.ProcessId);
        Assert.AreEqual(PipeSender.AnotherProgram, me!.Which());
        Assert.IsNull(NativePipeMethods.Open(null));
    }

    /// <summary>The command line ends as soon as it has its answer, and the writer asks later.</summary>
    [TestMethod]
    public void AProgramThatHasEndedStillHasItsPath()
    {
        using Process program = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        using SafeProcessHandle opened = NativePipeMethods.HandleOf((uint)program.Id)!;
        string? before = NativePipeMethods.PathOf(opened);
        program.Kill();
        Assert.IsTrue(program.WaitForExit(Patience));

        StringAssert.EndsWith(before!, @"\cmd.exe");
        Assert.AreEqual(before, NativePipeMethods.PathOf(opened));
    }

    [TestMethod]
    public async Task ThePipeDoesNotWaitForTheNameOfAProgram()
    {
        await using var rig = new RecordRig();
        using var isAsked = new ManualResetEventSlim();
        using var mayAnswer = new ManualResetEventSlim();
        int askedOn = 0;
        rig.Asked = () =>
        {
            askedOn = Environment.CurrentManagedThreadId;
            isAsked.Set();
            _ = mayAnswer.Wait(Patience);
        };
        rig.Record.Start();
        try
        {
            rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null);
            Assert.IsTrue(isAsked.Wait(Patience));

            // The writer waits for Windows now, and the pipe goes on.
            var watch = Stopwatch.StartNew();
            rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null);
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
            Assert.AreNotEqual(Environment.CurrentManagedThreadId, askedOn);
        }
        finally
        {
            mayAnswer.Set();
        }

        Assert.IsTrue(SpinWait.SpinUntil(
            () => rig.Programs.All(program => program.TimesClosed == 1),
            Patience));
    }

    [DataTestMethod]
    [DataRow("written")]
    [DataRow("no place in the queue")]
    [DataRow("forgotten after off")]
    [DataRow("cannot be written")]
    [DataRow("the writer is gone")]
    [DataRow("waiting at the end")]
    public async Task EveryProgramThatWasOpenedIsClosedOnce(string what)
    {
        await using var rig = new RecordRig(places: what == "no place in the queue" ? 0 : 192);
        rig.Record.Round();
        switch (what)
        {
            case "forgotten after off":
                _ = rig.Record.Set(false);
                rig.Clock.Advance(TimeSpan.FromSeconds(3));
                rig.Record.Round();
                rig.Clock.Advance(TimeSpan.FromSeconds(3));
                rig.Record.Round();
                break;
            case "cannot be written":
                rig.Asked = () => throw new InvalidOperationException("injected");
                break;
            case "the writer is gone":
                rig.Record.Dispose();
                break;
        }

        // Its answer is put into the queue also while the record is off.
        rig.Tell(RuntimeIpcOperation.SetRecord, new SetRecordRequest(null), null);
        int waiting = rig.Record.InTheQueue.Count();
        if (what == "waiting at the end")
        {
            rig.Record.Dispose();
        }
        else if (waiting > 0)
        {
            Assert.AreEqual(0, rig.Programs.Single().TimesClosed);
            rig.Record.Round();
        }

        Assert.AreEqual(what is "no place in the queue" or "the writer is gone" ? 0 : 2, waiting);
        Assert.AreEqual(1, rig.Programs.Single().TimesClosed);
        Assert.AreEqual(0, rig.Record.InTheQueue.Count());
        Assert.AreEqual(
            what == "cannot be written",
            rig.Disk.All().Contains("something could not be written: InvalidOperationException"));
    }

    [TestMethod]
    public async Task OnceAMinuteAndOnceAnHourThereIsALine()
    {
        await using var rig = new RecordRig();
        rig.Record.Round();
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await rig.AskAsync(RuntimeIpcOperation.GetRuntimeStatus, client: 2);
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.Record.Round();
        StringAssert.EndsWith(rig.Disk.All(), "  looks   app 2, command line 1\r\n");

        rig.Clock.Advance(TimeSpan.FromMinutes(59));
        rig.Record.Round();
        Assert.IsFalse(rig.Disk.All().Contains("still recording"));
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.Record.Round();
        StringAssert.EndsWith(rig.Disk.All(), "  host    still recording\r\n");
    }

    // --- The real pipe ---------------------------------------------------------------------------

    [TestMethod]
    public async Task ARecorderThatFailsAtEveryCallChangesNoAnswer()
    {
        await using var rig = new RecordRig(withRecord: false);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Hardware.SetMode(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        var failing = new FailingListener();
        const string firmware = "\"ApplyFanProfile\",\"Payload\":{\"Mode\":\"Auto\"}";

        string without = await ExchangeAsync(rig, null, firmware);
        string with = await ExchangeAsync(rig, failing, firmware);

        Assert.AreEqual(without, with);
        StringAssert.Contains(with, "\"Data\":{\"Succeeded\":true,\"Outcome\":\"Applied\",\"Message\":");
        Assert.AreEqual(2, failing.Calls);
        Assert.AreEqual((uint)Environment.ProcessId, failing.Client);
    }

    [TestMethod]
    public async Task ADiskThatHangsHoldsUpNoOrder()
    {
        await using var rig = new RecordRig();
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Disk.Hang();
        rig.Record.Start();
        Assert.IsTrue(rig.Disk.IsWaitedFor.Wait(Patience));

        foreach (string order in new[]
        {
            "\"SetRecord\",\"Payload\":{\"On\":true}",
            "\"StopThermalControl\",\"Payload\":null",
            "\"SetRecord\",\"Payload\":{\"On\":false}",
            "\"ApplyFanProfile\",\"Payload\":{\"Mode\":\"Auto\"}",
            "\"GetRuntimeStatus\",\"Payload\":null"
        })
        {
            var watch = Stopwatch.StartNew();
            string answer = await ExchangeAsync(rig, rig.Record, order);
            StringAssert.Contains(answer, "\"Succeeded\":true");
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5), $"{order}: {watch.Elapsed}");
        }
    }

    /// <summary>A whole file of forged lines comes out as one short line.</summary>
    [TestMethod]
    public async Task WhatASenderWroteDoesNotGetIn()
    {
        await using var rig = new RecordRig();
        string level = "Low\r\n2026-01-01 00:00:00.000  TROUBLE emergency: forged" + new string('z', 60_000);

        string answer = await ExchangeAsync(
            rig,
            rig.Record,
            "\"ApplyPerformanceProfile\",\"Payload\":" + JsonSerializer.Serialize(
                new ApplyPerformanceProfileRequest("Custom", level, "Low")));
        rig.Record.Round();

        StringAssert.Contains(answer, "forged", "The answer itself repeats what was sent.");
        string text = rig.Disk.All();
        Assert.IsFalse(text.Contains("forged"), text);
        Assert.IsFalse(text.Contains("zz"), text);
        StringAssert.Contains(text, "  order   not valid\r\n");
        StringAssert.Contains(text, "  answer  not taken, after ");
    }

    [DataTestMethod]
    [DataRow(RuntimeIpcOperation.StopThermalControl, null, "Stop")]
    [DataRow(RuntimeIpcOperation.StartThermalControl, "{\"Curve\":\"default\"}", "Dynamic, curve default")]
    [DataRow(RuntimeIpcOperation.StartThermalControl, "{\"Curve\":\"mine\"}", null)]
    [DataRow(RuntimeIpcOperation.SetRecord, "{\"On\":true}", "record on")]
    [DataRow(RuntimeIpcOperation.SetRecord, "{}", null)]
    [DataRow(RuntimeIpcOperation.SetRecord, "{\"On\":true,\"More\":1}", null)]
    [DataRow(RuntimeIpcOperation.ApplyFanProfile, "{\"Mode\":\"Auto\"}", "Firmware")]
    [DataRow(RuntimeIpcOperation.ApplyFanProfile,
        "{\"Mode\":\"Fixed\",\"Fan1Rpm\":2000,\"Fan2Rpm\":2600}", "Fixed 2000/2600 rpm")]
    [DataRow(RuntimeIpcOperation.ApplyFanProfile, "{\"Mode\":\"Fixed\",\"Fan1Rpm\":\"x\"}", null)]
    [DataRow(RuntimeIpcOperation.ApplyPerformanceProfile, "{\"Mode\":\"Silent\"}", "mode Silent")]
    [DataRow(RuntimeIpcOperation.ApplyPerformanceProfile,
        "{\"Mode\":\"Custom\",\"CpuLevel\":\"High\",\"GpuLevel\":\"Low\"}",
        "mode Custom, CPU High, GPU Low")]
    [DataRow(RuntimeIpcOperation.ApplyPerformanceProfile, "[1]", null)]
    public void AnOrderIsPutIntoTheServicesOwnWords(
        RuntimeIpcOperation operation,
        string? payload,
        string? expected)
    {
        var request = new RuntimeIpcRequest(
            1,
            Guid.NewGuid(),
            operation,
            payload is null ? null : JsonSerializer.Deserialize<JsonElement>(payload));

        Assert.AreEqual(expected, RecordText.Order(request));
    }

    // --- Helpers ---------------------------------------------------------------------------------

    private static void Begin(RecordRig rig, string kind)
    {
        if (kind == Fixed)
        {
            Assert.IsTrue(rig.Runtime.ApplyFanProfile(
                FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000))).Succeeded);
        }
        else if (kind == Dynamic)
        {
            rig.Runtime.StartThermalControl();
        }
    }

    /// <summary>200 cycles, with a short heat and one that lasts, and every command they led to.</summary>
    private static async Task<string[]> PlayWithHeatAsync(RecordRig rig, string kind)
    {
        var commands = new List<string>();
        rig.Hardware.ExchangeCompleted += exchange => commands.Add($"{exchange.CombinedCommand:X4}");
        rig.Telemetry.BeforeRead = sample => rig.Telemetry.FixedCpuTemperature = sample switch
        {
            >= 30 and < 40 => 92,
            >= 185 => 97,
            _ => 60
        };
        Begin(rig, kind);
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 200);
        return [.. rig.Hardware.Operations, .. commands];
    }

    /// <summary>
    /// The check of <see cref="TheControlSideNeverWaits"/>: 10,000 events within 2 real seconds, and
    /// no text made on this thread.
    /// </summary>
    private static string WhatIsWrongWith(Action<RuntimeEvent> listener, RecordRig rig)
    {
        RuntimeEvent item = rig.Exchange();
        var watch = Stopwatch.StartNew();
        for (int count = 0; count < 10_000; count++)
        {
            listener(item);
            if (watch.Elapsed > TimeSpan.FromSeconds(2))
            {
                return $"it waited: {count + 1} events in {watch.Elapsed}";
            }
        }

        return rig.Text.WasMadeOn(Environment.CurrentManagedThreadId) ? "it made text" : "nothing";
    }

    /// <summary>Every event and every question for the speed was taken or counted as lost. Otherwise a test could pass without one.</summary>
    private static void AssertNothingWasMissed(RecordRig rig, int besides = 0) => Assert.AreEqual(
        rig.Runtime.GetStatus().TotalEventCount + rig.FanSpeedQuestions + besides,
        rig.Record.Taken + rig.Record.Lost);

    private static void AssertEveryFileBeginsWithTheHeader(RecordRig rig, string begin)
    {
        foreach (string name in rig.Disk.Names(begin))
        {
            StringAssert.StartsWith(rig.Disk.Text(name), "BladeControl record, format 1.", name);
        }
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    /// <summary>One exchange over a real pipe of its own name.</summary>
    /// <param name="order">The name of the operation and what follows it, as JSON.</param>
    private static async Task<string> ExchangeAsync(
        RecordRig rig,
        IPipeListener? listener,
        string order)
    {
        string endpoint = $"BladeControl.Tests.{Guid.NewGuid():N}";
        var server = new RuntimeNamedPipeServer(rig.Dispatcher, pipeName: endpoint)
        {
            Listener = listener
        };
        using var stop = new CancellationTokenSource(Patience);
        Task serving = Task.Run(() => server.RunAsync(stop.Token), CancellationToken.None);
        try
        {
            return await AskThePipeAsync(endpoint, order);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await serving;
            }
            catch (OperationCanceledException)
            {
                // How the loop is asked to stop.
            }
        }
    }

    private static async Task<string> AskThePipeAsync(string endpoint, string order)
    {
        using var pipe = new NamedPipeClientStream(
            ".",
            endpoint,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await pipe.ConnectAsync((int)Patience.TotalMilliseconds);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true
        };
        await writer.WriteLineAsync(
            "{\"Version\":1,\"RequestId\":\"55555555-5555-5555-5555-555555555555\"," +
            $"\"Operation\":{order}}}");
        return (await reader.ReadLineAsync().WaitAsync(Patience))!;
    }

    private sealed class FailingListener : IPipeListener
    {
        internal int Calls { get; private set; }

        internal uint? Client { get; private set; }

        public void Asked(RuntimeIpcRequest request) => Fail();

        public void Answered(
            RuntimeIpcRequest request,
            RuntimeIpcResponse response,
            TimeSpan duration,
            uint? client)
        {
            Client = client;
            Fail();
        }

        private void Fail()
        {
            Calls++;
            throw new InvalidOperationException("injected");
        }
    }
}
