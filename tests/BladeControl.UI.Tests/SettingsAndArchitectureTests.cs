using System.IO;
using System.Xml.Linq;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

[TestClass]
public sealed class SettingsAndArchitectureTests
{
    [TestMethod]
    public void SettingsSanitizationRestoresSafeBoundsAndSupportedChoices()
    {
        var unsafeSettings = new UiSettings
        {
            Version = 99,
            WindowWidth = double.NaN,
            WindowHeight = 9_000,
            SelectedPage = " ",
            MinimizeToTray = false,
            GraphWindowSeconds = 30
        };

        UiSettings sanitized = unsafeSettings.Sanitized();

        Assert.AreEqual(UiSettings.CurrentVersion, sanitized.Version);
        Assert.AreEqual(1_400d, sanitized.WindowWidth);
        Assert.AreEqual(4_000d, sanitized.WindowHeight);
        Assert.AreEqual("Fans", sanitized.SelectedPage);
        Assert.IsFalse(sanitized.MinimizeToTray);
        Assert.AreEqual(120, sanitized.GraphWindowSeconds);
        Assert.AreEqual(UiLaunchMode.Compact, sanitized.LaunchMode);
        Assert.AreEqual(CompactCloseBehavior.Hide, sanitized.CompactCloseBehavior);
    }

    /// <summary>
    /// The file can come from a version that had these pages, or from one that will have others.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dashboard", "Fans")]
    [DataRow("Performance", "Fans")]
    [DataRow("Overview", "Fans")]
    [DataRow("Fans", "Fans")]
    [DataRow("Monitoring", "Monitoring")]
    [DataRow("Diagnostics", "Diagnostics")]
    [DataRow("Settings", "Settings")]
    public void APageThatIsGoneOpensTheCurve(string saved, string expected)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "BladeControl.UI.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new UiSettingsStore(directory);
            store.Save(new UiSettings { SelectedPage = saved });
            using var shell = new ShellViewModel(
                new RuntimeConnection(new FakeRuntimeUiClient(), new ImmediateUiDispatcher()),
                store.Load(),
                isDesignPreview: false);

            Assert.AreEqual(expected, shell.SelectedPage.Key);
            Assert.AreEqual(expected, shell.CaptureSettings(1100, 720, false).SelectedPage);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void SettingsStoreRoundTripsUiOnlyPreferencesAndRecoversFromCorruptJson()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "BladeControl.UI.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new UiSettingsStore(directory);
            var expected = new UiSettings
            {
                WindowWidth = 1_440,
                WindowHeight = 900,
                WindowLeft = -1_430,
                WindowTop = 25,
                WindowMaximized = true,
                SelectedPage = "Diagnostics",
                MinimizeToTray = false,
                GraphWindowSeconds = 60,
                LaunchMode = UiLaunchMode.Full,
                CompactCloseBehavior = CompactCloseBehavior.Exit
            };

            store.Save(expected);

            Assert.IsTrue(File.Exists(store.Path));
            Assert.AreEqual(expected.Sanitized(), store.Load());
            Assert.AreEqual(expected, store.Load());

            File.WriteAllText(store.Path, "{ definitely not valid JSON");
            Assert.AreEqual(new UiSettings(), store.Load());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ProductionFactoryCreatesOnlyLiveNamedPipeClientWithoutConnecting()
    {
        RuntimeClientSelection production = RuntimeClientFactory.Create([]);
        try
        {
            Assert.IsFalse(production.IsDesignPreview);
            Assert.IsTrue(production.Client.IsLiveRuntimeChannel);
            Assert.IsInstanceOfType(production.Client, typeof(NamedPipeRuntimeUiClient));
            Assert.IsNotInstanceOfType(production.Client, typeof(FakeRuntimeUiClient));
        }
        finally
        {
            (production.Client as IDisposable)?.Dispose();
        }
    }

    /// <summary>RuntimePipeSecurity lets in everyone who is signed in at this computer.</summary>
    [TestMethod]
    public void DiagnosticsSaysWhoMayUseThePipe()
    {
        RuntimeClientSelection production = RuntimeClientFactory.Create([]);
        try
        {
            using var connection = new RuntimeConnection(production.Client, new ImmediateUiDispatcher());
            DiagnosticItem pipe = connection.Row("Pipe");
            Assert.AreEqual(NamedPipeRuntimeUiClient.PipeName, pipe.Value);
            Assert.AreEqual("Local named pipe, for users signed in on this PC.", pipe.Detail);
            Assert.AreEqual(StatusTone.Neutral, pipe.Tone);
        }
        finally
        {
            (production.Client as IDisposable)?.Dispose();
        }
    }

    [TestMethod]
    public void FakeClientRequiresExplicitDesignSwitch()
    {
        RuntimeClientSelection preview = RuntimeClientFactory.Create(["--DESIGN"]);

        Assert.IsTrue(preview.IsDesignPreview);
        Assert.IsFalse(preview.Client.IsLiveRuntimeChannel);
        Assert.IsInstanceOfType(preview.Client, typeof(FakeRuntimeUiClient));
    }

    [TestMethod]
    public void UiProjectReferencesOnlyRuntimeContractProject()
    {
        string root = FindRepositoryRoot();
        string projectPath = Path.Combine(
            root,
            "src",
            "BladeControl.UI",
            "BladeControl.UI.csproj");
        XDocument project = XDocument.Load(projectPath);
        XNamespace xmlNamespace = project.Root?.Name.Namespace ?? XNamespace.None;
        string[] references = project
            .Descendants(xmlNamespace + "ProjectReference")
            .Select(element => (string?)element.Attribute("Include"))
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => include!)
            .ToArray();

        // BladeControl.Ipc carries the pipe endpoint identity and its access-control policy
        // and has no dependencies of its own, so referencing it keeps the GUI free of the
        // hardware providers while letting both ends of the channel share one definition.
        CollectionAssert.AreEquivalent(
            new[]
            {
                @"..\BladeControl.Ipc\BladeControl.Ipc.csproj",
                @"..\BladeControl.Runtime\BladeControl.Runtime.csproj"
            },
            references);
        Assert.IsFalse(references.Any(reference =>
            reference.Contains("Hardware.Windows", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(references.Any(reference =>
            reference.Contains("BladeControl.Service", StringComparison.OrdinalIgnoreCase)));
    }

    private static string FindRepositoryRoot()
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
}
