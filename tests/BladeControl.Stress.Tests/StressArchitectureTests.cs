using System.Xml.Linq;

namespace BladeControl.Stress.Tests;

/// <summary>Where the load may live.</summary>
[TestClass]
public sealed class StressArchitectureTests
{
    /// <summary>
    /// Never in the service, which guards the fans, and never in the app's own process.
    /// </summary>
    [TestMethod]
    public void OnlyTheCommandLineMayUseTheLoad()
    {
        string source = Path.Combine(FindRepositoryRoot(), "src");
        string[] users = Directory
            .GetFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(file => XDocument.Load(file)
                .Descendants("ProjectReference")
                .Any(item => item.Attribute("Include")!.Value.EndsWith(
                    "BladeControl.Stress.csproj",
                    StringComparison.OrdinalIgnoreCase)))
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Where(name => name != "BladeControl.Cli")
            .ToArray();

        CollectionAssert.AreEqual(Array.Empty<string>(), users);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null &&
            !File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ??
            throw new InvalidOperationException("Could not locate BladeControl.sln.");
    }
}
