using System.Diagnostics;
using BladeControl.Stress;

namespace BladeControl.Cli.Tests;

/// <summary>The built program itself, without a service and without any load.</summary>
/// <remarks>
/// Only on GitHub's machines. There is no BladeControl service on them, so no test can get as far as
/// its load, and only dry runs are ordered.
/// </remarks>
[TestClass]
public sealed class StressProgramTests
{
    private static readonly TimeSpan OverAtTheLatest = TimeSpan.FromSeconds(60);

    public required TestContext TestContext { get; set; }

    [TestInitialize]
    public void OnlyOnGitHub()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Starts real processes, so it runs only on GitHub.");
        }
    }

    [TestMethod]
    public void TheHelpNamesStressAndNotItsHiddenHalf()
    {
        (int exitCode, string output, _) = Run("--help");

        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output, StressCommand.Usage);
        Assert.IsFalse(output.Contains("stress-child", StringComparison.Ordinal));
    }

    /// <summary>
    /// The whole way through the real child: started, greeted, ordered, refused. Which refusal
    /// comes first depends on what Windows says on that machine.
    /// </summary>
    [TestMethod]
    public void WithoutTheServiceADryRunIsRefused()
    {
        (int exitCode, string output, string error) = Run("stress", "cpu", "--dry-run");

        TestContext.WriteLine(output);
        TestContext.WriteLine(error);
        Assert.AreEqual(1, exitCode);
        StringAssert.Contains(output, "Dry run");
        string[] possible =
        [
            StressTexts.Describe(new StressRefused(StressRefusal.ServiceMissing)),
            StressTexts.Describe(new StressRefused(StressRefusal.Locked)),
            StressTexts.Describe(new StressRefused(StressRefusal.OnBattery))
        ];
        Assert.IsTrue(possible.Any(sentence => error.StartsWith(sentence, StringComparison.Ordinal)), error);
    }

    /// <summary>Only ever as a dry run: this program is the one that may open a real card.</summary>
    [TestMethod]
    public void ADryRunSaysThatThereIsNoGraphicsCardForARealTest()
    {
        foreach (string load in new[] { "gpu", "both" })
        {
            (int exitCode, string output, string error) = Run("stress", load, "--dry-run");

            TestContext.WriteLine(output);
            TestContext.WriteLine(error);
            Assert.AreEqual(1, exitCode);
            StringAssert.Contains(
                output,
                "A real test would be refused: " +
                "BladeControl can't put load on this graphics card.");
            Assert.IsFalse(error.Contains("graphics card", StringComparison.Ordinal), error);
        }
    }

    /// <summary>As the app may do it, only to hear what is possible here.</summary>
    [TestMethod]
    public void TheChildSaysWhoItIsAndEndsWhenItsInputCloses()
    {
        using Process child = Start("stress-child");
        try
        {
            Task<string?> hello = child.StandardOutput.ReadLineAsync();
            Assert.IsTrue(hello.Wait(OverAtTheLatest), "It said nothing.");
            TestContext.WriteLine(hello.Result!);
            StringAssert.StartsWith(hello.Result, """{"type":"hello","protocol":1,"version":""");
            StringAssert.Contains(
                hello.Result, """{"load":"Gpu","reason":"NoSuitableGraphicsCard"}""");

            var watch = Stopwatch.StartNew();
            child.StandardInput.Close();
            Assert.IsTrue(child.WaitForExit(OverAtTheLatest), "It stayed.");
            TestContext.WriteLine($"Gone after {watch.Elapsed.TotalSeconds:0.000} s");
        }
        finally
        {
            End(child);
        }
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] arguments)
    {
        using Process program = Start(arguments);
        try
        {
            Task<string> output = program.StandardOutput.ReadToEndAsync();
            Task<string> error = program.StandardError.ReadToEndAsync();
            Assert.IsTrue(program.WaitForExit(OverAtTheLatest), "It does not come to an end.");
            return (program.ExitCode, output.Result, error.Result);
        }
        finally
        {
            End(program);
        }
    }

    private static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(FindProgram())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private static void End(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }
    }

    /// <summary>Where the solution's build puts it, in the configuration of this test.</summary>
    private static string FindProgram()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        DirectoryInfo? root = here;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "BladeControl.sln")))
        {
            root = root.Parent;
        }

        Assert.IsNotNull(root, "Could not locate BladeControl.sln.");
        return Path.Combine(
            root.FullName, "src", "BladeControl.Cli", "bin", here.Parent!.Name, here.Name,
            "BladeControl.Cli.exe");
    }
}
