using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using BladeControl.Runtime;

namespace BladeControl.Service.Tests;

/// <summary>The folder of the record on a real disk, below the folder for temporary files.</summary>
/// <remarks>
/// Only a folder made with administrator rights belongs to administrators, so these need them.
/// </remarks>
[TestClass]
public sealed class RecordFolderTests
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"BladeControl.Tests.{Guid.NewGuid():N}");

    private string Folder => Path.Combine(_root, "BladeControl");

    [TestInitialize]
    public void Begin()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Assert.Inconclusive("Needs administrator rights.");
        }

        _ = Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void End()
    {
        if (new DirectoryInfo(Folder).LinkTarget is not null)
        {
            Directory.Delete(Folder);
        }

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void OnlyTheServiceAndAdministratorsMayWriteInIt()
    {
        new RecordFolder(Folder).Prepare();
        new RecordFolder(Folder).Prepare();

        var rules = new DirectoryInfo(Folder)
            .GetAccessControl()
            .GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToDictionary(rule => rule.IdentityReference.Value);
        Assert.AreEqual(3, rules.Count);
        Assert.IsTrue(rules.Values.All(rule => !rule.IsInherited));
        Assert.AreEqual(FileSystemRights.FullControl, rules["S-1-5-18"].FileSystemRights);
        Assert.AreEqual(FileSystemRights.FullControl, rules["S-1-5-32-544"].FileSystemRights);
        Assert.AreEqual(
            FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize,
            rules["S-1-5-32-545"].FileSystemRights);
    }

    [TestMethod]
    public void AFileCanBeReadWhileItIsWrittenAndIsGoneOnWith()
    {
        const string name = "record 2026-01-02 030405.txt";
        string path = Path.Combine(Folder, name);
        var folder = new RecordFolder(Folder);
        folder.Prepare();
        using (IRecordFile file = folder.Create(name))
        {
            file.Write("one two"u8);
            file.Press();
            using var reader = new StreamReader(new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete));
            Assert.AreEqual("one two", reader.ReadToEnd());
        }

        _ = Assert.ThrowsException<IOException>(() => folder.Create(name));
        using (IRecordFile file = folder.GoOn(name, length: 4))
        {
            file.Write("three"u8);
        }

        Assert.AreEqual("one three", File.ReadAllText(path, Encoding.UTF8));
        File.WriteAllText(Path.Combine(Folder, "record of somebody.txt"), "x");
        CollectionAssert.AreEqual(new[] { (name, 9L) }, folder.Files().ToArray());
        Assert.IsTrue(folder.FreeBytes() > 0);
        folder.Delete(name);
        Assert.AreEqual(0, folder.Files().Count);
    }

    /// <param name="late">It appears after the folder was found to be missing.</param>
    [DataTestMethod]
    [DataRow(RecordStatus.ForeignFolder, false)]
    [DataRow(RecordStatus.ForeignFolder, true)]
    [DataRow(RecordStatus.OthersMayWrite, false)]
    [DataRow(RecordStatus.OthersMayWrite, true)]
    [DataRow(RecordStatus.Link, false)]
    [DataRow(RecordStatus.Link, true)]
    public void AFolderThatIsNotOursIsNotUsedAndNotRepaired(string word, bool late)
    {
        Action make = word switch
        {
            RecordStatus.ForeignFolder => MakeAForeignFolder,
            RecordStatus.Link => MakeALink,
            _ => MakeAnOpenFolder
        };
        if (!late)
        {
            make();
        }

        bool wasMissing = false;
        var folder = new RecordFolder(Folder)
        {
            BeforeMaking = () =>
            {
                wasMissing = true;
                make();
            }
        };
        RecordRefusedException refused =
            Assert.ThrowsException<RecordRefusedException>(folder.Prepare);

        Assert.AreEqual(word, refused.Word);
        Assert.AreEqual(late, wasMissing);
        Assert.IsTrue(Directory.Exists(Folder));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(Folder).Length);

        // Still the same after another try.
        Assert.AreEqual(
            word,
            Assert.ThrowsException<RecordRefusedException>(new RecordFolder(Folder).Prepare).Word);
    }

    private void MakeAForeignFolder()
    {
        // With the right rights, so that only the owner is wrong: he could change them back.
        new RecordFolder(Folder).Prepare();
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        var folder = new DirectoryInfo(Folder);
        DirectorySecurity rights = folder.GetAccessControl();
        rights.SetOwner(me.User!);
        folder.SetAccessControl(rights);
    }

    private void MakeAnOpenFolder()
    {
        new RecordFolder(Folder).Prepare();
        var folder = new DirectoryInfo(Folder);
        DirectorySecurity rights = folder.GetAccessControl();
        rights.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.CreateFiles,
            AccessControlType.Allow));
        folder.SetAccessControl(rights);
    }

    private void MakeALink()
    {
        string target = Path.Combine(_root, "elsewhere");
        new RecordFolder(target).Prepare();
        _ = Directory.CreateSymbolicLink(Folder, target);
    }
}
