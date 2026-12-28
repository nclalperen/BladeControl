using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The preview starts no program, and the app only the one beside it, and only for a press on Start test.
/// No test starts that one.
/// </summary>
[TestClass]
public sealed partial class StressTestGateTests
{
    [DataTestMethod]
    [DataRow("", false)]
    [DataRow("--emergency", false)]
    [DataRow("--stress", false)]
    [DataRow("stress-child", false)]
    [DataRow("Stress", false)]
    [DataRow("--DESIGN", true)]
    public void ThePreviewIsMadeUpAndTheAppIsReal(string argument, bool isMadeUp)
    {
        RuntimeClientSelection selection =
            RuntimeClientFactory.Create(argument.Length == 0 ? [] : [argument]);
        try
        {
            // Neither of the two is started here.
            using IStressTestChild child = StressTestFactory.CreateChild(
                selection.IsDesignPreview,
                _ => Assert.Fail("Nothing has begun."));
            Assert.AreEqual(
                isMadeUp ? typeof(MadeUpStressTest) : typeof(StressChildProcess),
                child.GetType());
            using StressTest test = StressTestFactory.Create(
                selection.IsDesignPreview,
                Dispatcher.CurrentDispatcher);
            Assert.IsFalse(test.IsRunning);
            Assert.AreEqual(new StressNeverHere("Gpu", "GraphicsLoadOff"), test.NeverHere.Single());
        }
        finally
        {
            (selection.Client as IDisposable)?.Dispose();
        }
    }

    [TestMethod]
    public void TheProgramIsTheOneBesideTheApp()
    {
        Assert.AreEqual(
            Path.Combine(AppContext.BaseDirectory, "Diagnostics", "BladeControl.Cli.exe"),
            StressChildProcess.Program);
        StringAssert.Contains(
            File.ReadAllText(Path.Combine(
                FindRepositoryRoot(), "src", "BladeControl.UI", "Stress", "StressChildProcess.cs")),
            ": this(Program, [\"stress-child\"], post)");
    }

    [TestMethod]
    public void AMissingProgramIsNotStarted()
    {
        int posted = 0;
        using var child = new StressChildProcess(
            Path.Combine(AppContext.BaseDirectory, "NotThere", "Nothing.exe"),
            [],
            _ => posted++);
        using var test = new StressTest(() => child, ScriptedStressChild.Version);
        test.Start(StressLoad.Cpu, 5);

        Assert.AreEqual(StressRefusal.ProgramMissing, test.Refusal?.Reason);
        Assert.AreEqual(
            "BladeControl.Cli.exe is not in the folder Diagnostics.",
            test.Refusal?.Detail);
        Assert.IsFalse(test.IsRunning);
        Assert.IsNull(child.ProcessId);
        Assert.AreEqual(0, posted);
    }

    /// <summary>With this place saved, it is in view from the sign-in on.</summary>
    [TestMethod]
    public async Task ASavedStressPlaceStartsNothing()
    {
        var script = new StressScript();
        using var shell = new ShellViewModel(
            new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher()),
            new UiSettings { SelectedPage = "Stress" }.Sanitized(),
            isDesignPreview: false,
            stressTest: script.Test);
        Assert.AreSame(shell.Stress, shell.SelectedPage);
        shell.SetAdvancedVisibility(true);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        Assert.AreEqual(0, script.ChildrenMade);
    }

    [TestMethod]
    public async Task OpeningThePlaceStartsNothing()
    {
        using StressBench bench = await StressBench.OpenAsync();
        foreach (PageViewModel page in bench.Shell.Pages.Concat(bench.Shell.Pages))
        {
            bench.Shell.Show(page);
            await bench.PollAsync();
        }

        Assert.AreEqual(0, bench.Script.ChildrenMade);
        Assert.IsFalse(bench.Test.NeedsBeat);
    }

    /// <summary>The preview writes the same settings as the installed app.</summary>
    [TestMethod]
    public void ASavedStressPlaceOpensTheCurve()
    {
        using var shell = new ShellViewModel(
            new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher()),
            new UiSettings { SelectedPage = "Stress" }.Sanitized(),
            isDesignPreview: false);

        Assert.AreSame(shell.FansThermal, shell.SelectedPage);
        Assert.AreEqual(4, shell.Pages.Count);
        Assert.IsNull(shell.StressTest);
        Assert.IsNull(shell.StressStrip);
        Assert.IsNull(shell.Connection.RunningTest);
    }

    [TestMethod]
    public void OnlyOneFileCanStartAProcess()
    {
        string root = Path.Combine(FindRepositoryRoot(), "src", "BladeControl.UI");
        string[] files = SourcesIn(root);
        Assert.IsTrue(files.Length > 50, $"Only {files.Length} files were read.");

        string only = Path.Combine("Stress", "StressChildProcess.cs");
        string[] found =
        [
            .. files.Where(file => StartsAProcess().IsMatch(File.ReadAllText(file)))
                .Select(file => Path.GetRelativePath(root, file))
        ];
        CollectionAssert.AreEqual(new[] { only }, found, string.Join(Environment.NewLine, found));

        // Nothing from outside says which program that is, or whether there is one.
        foreach (string file in new[] { only, Path.Combine("Stress", "StressTestFactory.cs") })
        {
            Match outside = ReadsFromOutside().Match(File.ReadAllText(Path.Combine(root, file)));
            Assert.IsFalse(outside.Success, $"{file}: {outside.Value}");
        }
    }

    /// <summary>A test that starts it would put a real load on whatever it runs on.</summary>
    [TestMethod]
    public void NoTestNamesTheRealProgram()
    {
        Assert.IsFalse(File.Exists(StressChildProcess.Program), StressChildProcess.Program);

        const string gate = "StressTestGateTests.cs";
        string root = Path.Combine(FindRepositoryRoot(), "tests");
        string[] files =
        [
            .. SourcesIn(Path.Combine(root, "BladeControl.UI.Tests")),
            .. SourcesIn(Path.Combine(root, "BladeControl.UI.Screenshots"))
        ];
        Assert.IsTrue(files.Length > 50, $"Only {files.Length} files were read.");
        foreach ((string words, string[] allowed) in new (string, string[])[]
        {
            // It only reads the script that packs the program.
            ("BladeControl.Cli.exe", [gate, "ReleaseEngineeringTests.cs"]),
            ("StressChildProcess.Program", [gate]),
            ("CreateChild(", [gate]),

            // The other one reads App.xaml.cs as a text.
            ("StressTestFactory.Create(", [gate, "StressExitTests.cs"])
        })
        {
            string[] found =
            [
                .. files.Where(file => File.ReadAllText(file).Contains(words, StringComparison.Ordinal))
                    .Select(file => Path.GetFileName(file))
            ];
            CollectionAssert.IsSubsetOf(found, allowed, $"{words}: {string.Join(", ", found)}");
            CollectionAssert.Contains(found, gate, "This file itself was not read.");
        }
    }

    private static string[] SourcesIn(string root) =>
    [
        .. Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)[0]
                is not ("bin" or "obj"))
    ];

    internal static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate BladeControl.sln from the test output.");
    }

    [GeneratedRegex(@"\bProcess\.Start\b|\bProcessStartInfo\b|\bnew Process\(|BladeControl\.Cli\b")]
    private static partial Regex StartsAProcess();

    [GeneratedRegex(@"\bEnvironment\.|\bRegistry|Settings\b|\bConfiguration|\bAppContext\.(?!BaseDirectory\b)")]
    private static partial Regex ReadsFromOutside();
}
