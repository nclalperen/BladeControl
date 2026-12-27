using System.IO;
using System.Text.RegularExpressions;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>The installed app has no stress test, and nothing leads to one.</summary>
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
    public void OnlyThePreviewHasTheTest(string argument, bool hasTest)
    {
        RuntimeClientSelection selection =
            RuntimeClientFactory.Create(argument.Length == 0 ? [] : [argument]);
        try
        {
            using StressTest? test = StressTestFactory.Create(selection.IsDesignPreview);
            Assert.AreEqual(hasTest, test is not null);
        }
        finally
        {
            (selection.Client as IDisposable)?.Dispose();
        }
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
    public void NothingInTheAppCanStartAProcess()
    {
        string root = Path.Combine(FindRepositoryRoot(), "src", "BladeControl.UI");
        string[] files =
        [
            .. Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(file => Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)[0]
                    is not ("bin" or "obj"))
        ];
        Assert.IsTrue(files.Length > 50, $"Only {files.Length} files were read.");

        string[] found =
        [
            .. files.SelectMany(file => StartsAProcess()
                .Matches(File.ReadAllText(file))
                .Select(match => $"{Path.GetRelativePath(root, file)}: {match.Value}"))
        ];
        Assert.AreEqual(0, found.Length, string.Join(Environment.NewLine, found));
    }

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
}
