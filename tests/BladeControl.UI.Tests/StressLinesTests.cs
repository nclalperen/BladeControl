using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;

namespace BladeControl.UI.Tests;

/// <summary>The lines between the app and the program that makes the load, without any program.</summary>
[TestClass]
public sealed partial class StressLinesTests
{
    private const string State =
        """{"type":"state","phase":"Climbing","strength":40,"cpuStrength":40,"gpuStrength":null,"wantedStrength":100,"secondsLeft":192,"heldBackBy":null,"cpuCelsius":80.5,"gpuCelsius":null}""";

    private const string Ended =
        """{"type":"ended","reason":"TimeOver","secondsRun":184.3,"highestStrength":100,"cpuHighest":88,"gpuHighest":61.4,"limitCelsius":null,"loadGone":true,"detail":null}""";

    [TestMethod]
    public void TheOrdersAreWrittenLetterForLetter()
    {
        Assert.AreEqual(
            """{"type":"go","load":"Cpu","seconds":300,"strength":100,"dryRun":false}""",
            StressLines.Write(new StressGo(StressLoad.Cpu, 300, 100, DryRun: false)));
        Assert.AreEqual("""{"type":"beat"}""", StressLines.Write(new StressBeat()));
        Assert.AreEqual(
            """{"type":"stop","why":"User"}""",
            StressLines.Write(new StressStop(StressStopWhy.User)));
    }

    [TestMethod]
    public void EveryLineOfTheChildIsRead()
    {
        var hello = StressLines.Read(
            """{"type":"hello","protocol":1,"version":"0.2.0+0123","neverHere":[{"load":"Gpu","reason":"GraphicsRescueOff"}]}""")
            as StressHello;
        Assert.AreEqual(1, hello?.Protocol);
        Assert.AreEqual("0.2.0+0123", hello?.Version);
        Assert.AreEqual(
            new StressNeverHere(StressLoad.Gpu, StressRefusal.GraphicsRescueOff),
            hello?.NeverHere.Single());

        Assert.AreEqual(
            new StressRefused(StressRefusal.CpuTooWarm, 84.5, 80, "The CPU."),
            StressLines.Read(
                """{"type":"refused","reason":"CpuTooWarm","celsius":84.5,"belowCelsius":80,"detail":"The CPU."}"""));
        Assert.AreEqual(
            new StressRefused(StressRefusal.OnBattery, null, null, null),
            StressLines.Read(
                """{"type":"refused","reason":"OnBattery","celsius":null,"belowCelsius":null,"detail":null}"""));
        Assert.AreEqual(
            new StressState(StressPhase.Climbing, 40, 40, null, 100, 192, null, 80.5, null),
            StressLines.Read(State));

        // The seconds have a part behind the point, and the app counts whole ones.
        Assert.AreEqual(
            new StressEnded(StressEndReason.TimeOver, 184, 100, 88, 61.4, null, true, null),
            StressLines.Read(Ended));

        // A field and words from the future.
        Assert.AreEqual(
            new StressState("Resting", 0, null, null, 100, 5, "Noise", null, null),
            StressLines.Read(
                """{"type":"state","phase":"Resting","strength":0,"wantedStrength":100,"secondsLeft":5,"heldBackBy":"Noise","fans":[1,2]}"""));
    }

    /// <summary>The program names it in the same words as the app, which has it without any program.</summary>
    [TestMethod]
    public void WhatIsSwitchedOffHasTheSameWordsInTheLine()
    {
        var hello = StressLines.Read(
            """{"type":"hello","protocol":1,"version":"0.2.1+0123","neverHere":[{"load":"Gpu","reason":"GraphicsLoadOff"}]}""")
            as StressHello;
        Assert.AreEqual(StressTest.OffInThisVersion.Single(), hello?.NeverHere.Single());
    }

    [DataTestMethod]
    [DataRow("hello")]
    [DataRow("")]
    [DataRow("""[{"type":"beat"}]""")]
    [DataRow("""{"type":"later"}""")]
    [DataRow("""{"type":5}""")]
    [DataRow("""{"protocol":1,"version":"0.2.0","neverHere":[]}""")]
    [DataRow("""{"type":"hello","protocol":1,"version":"0.2.0"}""")]
    [DataRow("""{"type":"hello","protocol":1,"version":"0.2.0","neverHere":["Gpu"]}""")]
    [DataRow("""{"type":"hello","protocol":"1","version":"0.2.0","neverHere":[]}""")]
    [DataRow("""{"type":"refused","detail":"No."}""")]
    [DataRow("""{"type":"state","phase":"Holding","strength":100,"wantedStrength":100}""")]
    [DataRow("""{"type":"state","phase":"Holding","strength":"100","wantedStrength":100,"secondsLeft":5}""")]
    [DataRow("""{"type":"ended","reason":"TimeOver","secondsRun":5,"highestStrength":100}""")]
    [DataRow("""{"type":"ended","reason":"TimeOver","secondsRun":-1,"highestStrength":100,"loadGone":true}""")]
    [DataRow("""{"type":"ended","reason":"TimeOver","secondsRun":100001,"highestStrength":100,"loadGone":true}""")]
    [DataRow("""{"type":"ended","reason":"TimeOver","secondsRun":5,"highestStrength":100,"loadGone":"yes"}""")]
    public void ALineThatIsNotUnderstoodIsNothing(string line)
    {
        Assert.IsNull(StressLines.Read(line));

        var said = new List<StressMessage>();
        Assert.AreEqual(
            "A line was not understood.",
            StressLines.Listen(new StringReader($"{State}\n{line}\n{Ended}\n"), said.Add));
        Assert.AreEqual(1, said.Count, "Nothing is read behind it.");
    }

    [TestMethod]
    public void ALineMayHave4096CharactersAndNoMore()
    {
        string longest = new('x', 4096);
        Assert.AreEqual(longest, StressLines.ReadLine(new StringReader(longest + "\n")));
        Assert.ThrowsException<FormatException>(() =>
        {
            _ = StressLines.ReadLine(new StringReader(longest + "x\n"));
        });

        Assert.AreEqual(
            "A line was too long.",
            StressLines.Listen(new EndlessLine(), _ => Assert.Fail("It never ended.")));
    }

    [TestMethod]
    public void ALineThatWasCutOffIsNothing()
    {
        var said = new List<StressMessage>();
        Assert.AreEqual(
            "The output ended.",
            StressLines.Listen(new StringReader($"{State}\r\n{Ended}"), said.Add));
        Assert.IsInstanceOfType(said.Single(), typeof(StressState));
    }

    [TestMethod]
    public void TenThousandLinesAreTheEnd()
    {
        int said = 0;
        string lines = string.Concat(Enumerable.Repeat(State + "\n", 10_001));
        Assert.AreEqual(
            "There were too many lines.",
            StressLines.Listen(new StringReader(lines), _ => said++));
        Assert.AreEqual(10_000, said);
    }

    [DataTestMethod]
    [DataRow(Ended)]
    [DataRow("""{"type":"refused","reason":"OnBattery"}""")]
    public void NothingIsReadAfterTheLastWord(string last)
    {
        var said = new List<StressMessage>();
        using var output = new StringReader($"{State}\n{last}\n{State}\n");
        Assert.IsNull(StressLines.Listen(output, said.Add));
        Assert.AreEqual(2, said.Count);
        Assert.AreEqual(State, output.ReadLine());
    }

    /// <summary>The app keeps words of its own. A new one on the other side has to be seen here.</summary>
    [TestMethod]
    public void TheWordsAndFieldsAreThoseOfTheChild()
    {
        var kept = new Dictionary<string, Type>
        {
            ["StressLoadKind"] = typeof(StressLoad),
            ["StressPhase"] = typeof(StressPhase),
            ["StressHeldBackBy"] = typeof(StressHeldBy),
            ["StressStopRequest"] = typeof(StressStopWhy),
            ["StressEndReason"] = typeof(StressEndReason),
            ["StressRefusal"] = typeof(StressRefusal)
        };
        string words = Comments().Replace(ReadSource("BladeControl.Stress", "StressWords.cs"), string.Empty);
        Match[] enums = Enums().Matches(words).ToArray();
        CollectionAssert.AreEquivalent(
            kept.Keys.ToArray(),
            enums.Select(found => found.Groups["name"].Value).ToArray());
        foreach (Match found in enums)
        {
            string name = found.Groups["name"].Value;
            string[] theirs = found.Groups["words"].Value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] ours =
            [
                .. kept[name].GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Select(field => (string)field.GetRawConstantValue()!)
            ];
            CollectionAssert.AreEquivalent(theirs, ours, name);
        }

        string[] theirFields = FieldsOf(ReadSource("BladeControl.Stress", "StressLines.cs"));
        string own = ReadSource("BladeControl.UI", "Stress", "StressLines.cs");
        Assert.IsTrue(theirFields.Length > 25, $"Only {theirFields.Length} fields.");
        foreach (string field in theirFields)
        {
            StringAssert.Contains(own, $"\"{field}\"");
        }

        string[] unknown = [.. FieldsOf(own).Except(theirFields)];
        Assert.AreEqual(0, unknown.Length, string.Join(", ", unknown));
    }

    /// <summary>Load on the graphics card comes back on both sides or on none, and both say the same.</summary>
    [TestMethod]
    public void TheGraphicsCardIsOffHereAsLongAsItIsInTheProgram()
    {
        string source = ReadSource("BladeControl.Stress", "GraphicsLoadSwitch.cs");
        Match isOff = IsOff().Match(source);
        Match whyOff = WhyOff().Match(source);
        Assert.IsTrue(isOff.Success && whyOff.Success, "The switch of the program is written otherwise.");
        Assert.AreEqual(
            isOff.Groups["value"].Value == "true",
            StressTest.OffInThisVersion.Any(never => never.Load == StressLoad.Gpu));

        using var connection = new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher());
        Assert.AreEqual(
            whyOff.Groups["words"].Value,
            StressTestWords.WhyNot(
                new StressRefused(StressRefusal.GraphicsLoadOff, null, null, null), connection));
    }

    /// <summary>So what the tests of the child show about it holds for the app too.</summary>
    [TestMethod]
    public void TheJobIsTheOneOfTheChild() => Assert.AreEqual(
        ReadSource("BladeControl.Stress", "KillOnCloseJob.cs").Replace(
            "namespace BladeControl.Stress;",
            "namespace BladeControl.UI.Stress;",
            StringComparison.Ordinal),
        ReadSource("BladeControl.UI", "Stress", "KillOnCloseJob.cs"));

    private static string[] FieldsOf(string source) =>
        [.. Fields().Matches(source).Select(found => found.Groups["name"].Value).Distinct()];

    private static string ReadSource(params string[] path) => File.ReadAllText(
            Path.Combine([StressTestGateTests.FindRepositoryRoot(), "src", .. path]))
        .Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Written with <c>["name"]</c>, or read with <c>TextOf(line, "name")</c> and the like.</summary>
    [GeneratedRegex("""(?:\["|Of(?:<\w+>)?\(\w+, "|TryGetProperty\(")(?<name>\w+)"(?:\]|\)|,)""")]
    private static partial Regex Fields();

    [GeneratedRegex(@"public enum (?<name>\w+)\s*\{(?<words>[^}]*)\}")]
    private static partial Regex Enums();

    [GeneratedRegex(@"public static bool IsOff => (?<value>true|false);")]
    private static partial Regex IsOff();

    [GeneratedRegex("""public const string WhyOff = "(?<words>[^"]*)";""")]
    private static partial Regex WhyOff();

    [GeneratedRegex("//[^\n]*")]
    private static partial Regex Comments();

    private sealed class EndlessLine : TextReader
    {
        public override int Read() => 'x';
    }
}
