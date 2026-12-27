using System.IO;
using BladeControl.UI.Stress;

namespace BladeControl.UI.Tests;

/// <summary>No load outlives the app.</summary>
[TestClass]
public sealed class StressExitTests
{
    [DataTestMethod]
    [DataRow(StressStopWhy.User, false, StressEndReason.StoppedByUser)]
    [DataRow(StressStopWhy.SignOut, false, StressEndReason.SignOut)]
    [DataRow(StressStopWhy.User, true, StressEndReason.StoppedByUser)]
    public async Task ExitAndSignOutEndTheTest(string why, bool isStarting, string reason)
    {
        using StressBench bench = await StressBench.OpenAsync();
        if (isStarting)
        {
            bench.Test.Start(StressLoad.Cpu, 5);
        }
        else
        {
            _ = bench.Script.Run();
        }

        ScriptedStressChild child = bench.Script.Child;
        bench.Test.EndNow(why);

        // A sign-out also asks for the ordinary exit. Its reason stays.
        bench.Test.EndNow(StressStopWhy.User);
        CollectionAssert.AreEqual(isStarting ? [] : new[] { why }, child.Stops);
        Assert.AreEqual(1, child.Kills, "Without waiting for an answer.");

        await bench.Shell.DisposeAsync();
        Assert.IsTrue(child.IsDisposed);
        Assert.IsFalse(bench.Test.IsRunning);
        bench.Test.Start(StressLoad.Cpu, 5);
        Assert.AreEqual(1, bench.Script.ChildrenMade, "Nothing starts after the end.");
        Assert.AreEqual(isStarting ? reason : null, bench.Script.EndReason);
    }

    [TestMethod]
    public void AnEndWithoutWaitingSaysItsOwnReason()
    {
        var script = new StressScript(() => new ScriptedStressChild { DiesWhenKilled = true });
        _ = script.Run();
        script.Test.EndNow(StressStopWhy.SignOut);
        Assert.AreEqual(StressEndReason.SignOut, script.EndReason);
        Assert.IsFalse(script.Test.IsRunning);
    }

    [TestMethod]
    public async Task DisposingTheShellEndsTheTest()
    {
        using StressBench bench = await StressBench.OpenAsync();
        ScriptedStressChild child = bench.Script.Run();
        bench.Shell.Dispose();
        Assert.IsTrue(child.IsDisposed);
        Assert.IsFalse(bench.Test.NeedsBeat);
    }

    /// <summary>Nothing else would notice an app that is not wired.</summary>
    [TestMethod]
    public void TheAppIsWiredAsPlanned()
    {
        string app = File.ReadAllText(Path.Combine(
            StressTestGateTests.FindRepositoryRoot(), "src", "BladeControl.UI", "App.xaml.cs"));

        AssertInOrder(app, "StressTestFactory.Create(selection.IsDesignPreview, Dispatcher);",
            "new StressTimer(stressTest, Dispatcher)", "stressTest: stressTest");
        AssertInOrder(app, "new WindowsOnScreen(onScreen =>",
            "connection.SetWindowOnScreen(onScreen);",
            "stressTest.SetWindowOnScreen(onScreen);", "_windowsOnScreen.Watch(_compactWindow);");
        AssertInOrder(app, "void OnSessionEnding(", "EndNow(\"SignOut\")", "RequestExit();",
            "void OnExit(");
        AssertInOrder(app, "void OnExit(", "_shell?.Dispose();", "bool ComeToFront()");
        AssertInOrder(app, "void RequestExit()", "_exiting = true;", "EndNow(\"User\")",
            "_shell.DisposeAsync()");
        Assert.AreEqual(1, app.Split("StressTestFactory.Create(").Length - 1);
        Assert.AreEqual("User", StressStopWhy.User);
        Assert.AreEqual("SignOut", StressStopWhy.SignOut);
    }

    private static void AssertInOrder(string text, params string[] parts)
    {
        int from = 0;
        foreach (string part in parts)
        {
            int at = text.IndexOf(part, from, StringComparison.Ordinal);
            Assert.IsTrue(at >= 0, $"Not there, or not after what comes before it: {part}");
            from = at + part.Length;
        }
    }
}
