using BladeControl.Razer;
using BladeControl.Runtime;


namespace BladeControl.Service.Tests;

/// <summary>
/// The files in RecordSamples are what the recorder writes today. The tests of the app read the
/// same ones, so a change of the format cannot go unnoticed there.
/// </summary>
/// <remarks>All numbers in them are made up.</remarks>
[TestClass]
public sealed class RecordSampleTests
{
    [TestMethod]
    public async Task TheSamplesAreWhatTheRecorderWrites()
    {
        await using RecordRig quiet = AnEveningWithoutTrouble();
        AssertIsTheSample("record 2026-08-17 030000.txt", quiet, isWhole: true);
        Assert.AreEqual(1, quiet.Disk.Names().Length);

        await using RecordRig trouble = AnEmergency(TimeSpan.Zero);
        AssertIsTheSample("event 2026-08-17 030042 emergency.txt", trouble, isWhole: true);

        await using RecordRig cut = AnEmergency(TimeSpan.FromDays(-1));
        AssertIsTheSample("event 2026-08-16 030042 emergency.txt", cut, isWhole: false);

        await using RecordRig early = AnEmergency(TimeSpan.FromDays(1), theServiceEnds: true);
        AssertIsTheSample("event 2026-08-18 030042 emergency.txt", early, isWhole: true);

        await using RecordRig next = TheNextStart();
        AssertIsTheSample("record 2026-08-18 030220.txt", next, isWhole: true);
        Assert.AreEqual(1, next.Disk.Names().Length);
    }

    private static void AssertIsTheSample(string name, RecordRig rig, bool isWhole)
    {
        // Git may change the ends of the lines, the recorder always writes both signs.
        string sample = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RecordSamples", name))
            .ReplaceLineEndings("\n");
        string written = rig.Disk.Text(name);
        Assert.IsFalse(written.Replace("\r\n", string.Empty).Contains('\n'));
        written = written.Replace("\r\n", "\n");
        if (isWhole)
        {
            Assert.AreEqual(sample, written, $"The recorder writes:\n{written}");
        }
        else
        {
            Assert.IsFalse(sample.EndsWith('\n'), "It must end in the middle of a line.");
            StringAssert.StartsWith(written, sample);
        }
    }

    private static RecordRig AnEveningWithoutTrouble()
    {
        RecordRig rig = Begin(TimeSpan.Zero);
        Wait(rig, 9_250);
        rig.Tell(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Balanced", null, null),
            new ApplyProfileResultDto(true, "Applied", "ok"),
            milliseconds: 96);
        Wait(rig, 1_500);
        rig.Tell(
            RuntimeIpcOperation.LookAtPerformanceState,
            null,
            new PerformanceStateDto(
                new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto"),
                "Medium",
                "Low",
                2000,
                2000),
            milliseconds: 14);
        Wait(rig, 4_000);
        RuntimeIpcRequest order = RecordRig.Request(
            RuntimeIpcOperation.ApplyFanProfile,
            new ApplyFanProfileRequest("Fixed", 2600, 2400));
        ((IPipeListener)rig.Record).Asked(order);
        Razer(rig, 0x02, [0, 1, 0, 1], [0, 1, 0, 1]);
        Razer(rig, 0x01, [0, 1, 26], [0, 1, 26]);
        Razer(rig, 0x01, [0, 2, 24], [0, 2, 24]);
        Razer(rig, 0x82, [0, 1, 0, 0], [0, 1, 0, 1]);
        ((IPipeListener)rig.Record).Answered(
            order,
            new RuntimeIpcResponse(
                1,
                order.RequestId,
                true,
                new ApplyProfileResultDto(true, "Applied", "ok"),
                null),
            TimeSpan.FromMilliseconds(58),
            1);
        Wait(rig, 500);
        rig.Record.Take(rig.Sample(62));
        Wait(rig, 500);
        rig.Record.Take(rig.Sample(64, 52));
        Wait(rig, 45_000);
        rig.Record.Take(rig.Notice("The screen went off."));
        Wait(rig, 20_000);
        rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null, milliseconds: 41, client: 2);
        Wait(rig, 1_000);
        rig.Record.ServiceEnds();
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(120));
        rig.Record.Dispose();
        return rig;
    }

    private static RecordRig AnEmergency(TimeSpan clockChange, bool theServiceEnds = false)
    {
        RecordRig rig = Begin(clockChange);
        Wait(rig, 5_000);
        rig.Tell(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("default"),
            null,
            milliseconds: 310);
        rig.Record.Take(new SessionStartedEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "Dynamic has the fans.",
            new Guid("0a1b2c3d-0000-0000-0000-000000000000")));
        Wait(rig, 35_000);
        rig.Record.Take(rig.Sample(88, 60));
        Wait(rig, 500);
        rig.Record.Take(rig.Sample(92, 62));
        rig.Record.Take(rig.Decision(92, "CPU 92.0 C asks for full fans."));
        Razer(rig, 0x01, [0, 1, 50], [0, 1, 50]);
        Razer(rig, 0x01, [0, 2, 50], null);
        Wait(rig, 1_000);
        rig.Record.Take(new SchedulerOverrunEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "late",
            TimeSpan.FromMilliseconds(130)));
        Wait(rig, 500);
        rig.Record.Take(rig.Sample(100, 64));
        Razer(rig, 0x02, [0, 1, 0, 0], [0, 1, 0, 0]);
        rig.Record.Take(new EmergencyHandoffEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "CPU 100.0 C, at or above 100 C.",
            true));
        Wait(rig, 30_000);
        rig.Tell(
            RuntimeIpcOperation.StartThermalControl,
            new StartThermalControlRequest("something else"),
            null);
        if (!theServiceEnds)
        {
            Wait(rig, 270_000);
            return rig;
        }

        Wait(rig, 57_250);
        rig.Record.ServiceEnds();
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(120));
        rig.Record.Dispose();
        return rig;
    }

    /// <summary>It begins within the five minutes after the trouble, so it holds the rest of them.</summary>
    private static RecordRig TheNextStart()
    {
        RecordRig rig = Begin(
            TimeSpan.FromDays(1) + TimeSpan.FromSeconds(140),
            new SavedLock("CPU 100.0 C, at or above 100 C."));
        Wait(rig, 4_000);
        rig.Tell(
            RuntimeIpcOperation.LookAtPerformanceState,
            null,
            new PerformanceStateDto(
                new RuntimeModeDto("Custom", "Auto", "Custom", "Auto"),
                "Medium",
                "Low",
                2000,
                2000),
            milliseconds: 14);
        Wait(rig, 40_000);
        rig.Tell(RuntimeIpcOperation.StopThermalControl, null, null, milliseconds: 41);
        Wait(rig, 240_000);
        return rig;
    }

    private static RecordRig Begin(TimeSpan clockChange, IEmergencyLock? emergencyLock = null)
    {
        // The runtime only gives its state. What is in the files is made up here.
        var rig = new RecordRig(
            withRecord: false,
            emergencyLock: emergencyLock,
            clockChange: clockChange);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(750));
        rig.Record.Gpu("NVIDIA GeForce RTX 4080 Laptop GPU");
        rig.Record.Ready(rig.Runtime.GetStatus);
        rig.Record.Round();
        return rig;
    }

    private static void Wait(RecordRig rig, int milliseconds)
    {
        rig.Record.Round();
        rig.Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        rig.Record.Round();
    }

    private static void Razer(RecordRig rig, byte command, byte[] sent, byte[]? got) =>
        rig.Record.Take(new ProtocolExchangeEvent(
            rig.NextNumber,
            rig.Clock.UtcNow,
            "exchange",
            RecordRig.Trace(command, sent, got)));
}
