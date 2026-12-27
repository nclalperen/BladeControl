namespace BladeControl.Stress.Tests;

/// <summary>The lines as the plan writes them. The app reads and writes the same.</summary>
[TestClass]
public sealed class StressLinesTests
{
    [TestMethod]
    public void TheOwnersLinesAreWrittenAsPlanned()
    {
        Assert.AreEqual(
            """{"type":"go","load":"Both","seconds":300,"strength":80,"dryRun":false}""",
            StressLines.Go(
                new StressRequest(StressLoadKind.Both, TimeSpan.FromMinutes(5), 80), false));
        Assert.AreEqual("""{"type":"beat"}""", StressLines.Beat());
        Assert.AreEqual(
            """{"type":"stop","why":"ModeChange"}""",
            StressLines.Stop(StressStopRequest.ModeChange));
    }

    [TestMethod]
    public void TheChildsLinesAreWrittenAsPlanned()
    {
        Assert.AreEqual(
            """{"type":"hello","protocol":1,"version":"0.2.0\u002Babc","neverHere":[{"load":"Gpu","reason":"GraphicsRescueOff"}]}""",
            StressLines.Hello(new StressHello(
                "0.2.0+abc",
                [new StressNever(StressLoadKind.Gpu, StressRefusal.GraphicsRescueOff)])));
        Assert.AreEqual(
            """{"type":"refused","reason":"CpuTooWarm","celsius":84.5,"belowCelsius":80,"detail":null}""",
            StressLines.Refused(new StressRefused(StressRefusal.CpuTooWarm, null, 84.5, 80)));
        Assert.AreEqual(
            """{"type":"state","phase":"HeldBack","strength":60,"cpuStrength":60,"gpuStrength":null,"wantedStrength":100,"secondsLeft":192,"heldBackBy":"CpuHeat","cpuCelsius":88,"gpuCelsius":61.5}""",
            StressLines.State(new StressState(
                StressPhase.HeldBack, 60, 60, null, 100, 192, StressHeldBackBy.CpuHeat, 88, 61.5)));
        Assert.AreEqual(
            """{"type":"ended","reason":"CpuHeat","secondsRun":12.3,"highestStrength":60,"cpuHighest":94,"gpuHighest":null,"limitCelsius":93,"loadGone":true,"detail":"x"}""",
            StressLines.Ended(new StressEnded(
                StressEndReason.CpuHeat, TimeSpan.FromSeconds(12.34), 60, 94, null, 93, true, "x")));
    }

    [TestMethod]
    public void WhatOneSideWritesTheOtherReads()
    {
        var hello = new StressHello("0.2.0+abc", []);
        ChildWord.Hello read = Read<ChildWord.Hello>(StressLines.Hello(hello));
        Assert.AreEqual(StressLines.Protocol, read.Protocol);
        Assert.AreEqual(hello.Version, read.Said.Version);

        var state = new StressState(
            StressPhase.Climbing, 40, null, 40, 100, 299, null, null, 61.5);
        Assert.AreEqual(state, Read<ChildWord.State>(StressLines.State(state)).Said);

        foreach (StressEndReason reason in Enum.GetValues<StressEndReason>())
        {
            var ended = new StressEnded(
                reason, TimeSpan.FromSeconds(12.3), 60, 94, 61, 93, false, "°\n\"");
            Assert.AreEqual(ended, Read<ChildWord.Ended>(StressLines.Ended(ended)).Said);
        }

        foreach (StressRefusal reason in Enum.GetValues<StressRefusal>())
        {
            var refused = new StressRefused(reason, "why", 84.5, 80);
            Assert.AreEqual(refused, Read<ChildWord.Refused>(StressLines.Refused(refused)).Said);
        }

        var request = new StressRequest(StressLoadKind.Gpu, TimeSpan.FromSeconds(60), 10);
        var go = (OwnerWord.Go)StressLines.ReadOwner(StressLines.Go(request, true))!;
        Assert.AreEqual(
            new StressOrder(go.Order.Request, true), go.Order);
        Assert.AreEqual(StressLoadKind.Gpu, go.Order.Request.Load);
        Assert.AreEqual(TimeSpan.FromSeconds(60), go.Order.Request.Duration);
        Assert.AreEqual(10, go.Order.Request.Strength);

        static T Read<T>(string line)
            where T : ChildWord => (T)StressLines.ReadChild(line)!;
    }

    /// <summary>The worst detail there can be, in which every character becomes six.</summary>
    [TestMethod]
    public void NoLineGetsTooLong()
    {
        string detail = new('°', 10_000);
        string line = StressLines.Ended(new StressEnded(
            StressEndReason.FanControlEnded, TimeSpan.FromMinutes(15), 100, 94.123456789012345,
            61.123456789012345, 93.123456789012345, false, detail));

        Assert.IsTrue(line.Length <= StressLines.LongestLine, $"{line.Length} characters");
        Assert.IsFalse(line.Contains('\n'));
    }

    [TestMethod]
    public void ALineEndsWithItsEndAndACutOneIsNone()
    {
        using var text = new StringReader("one\r\n\ntwo");

        Assert.AreEqual("one", StressLines.ReadLine(text));
        Assert.AreEqual(string.Empty, StressLines.ReadLine(text));
        Assert.IsNull(StressLines.ReadLine(text));
    }
}
