using System.Reflection;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>Which version the app is, whether the service is the same, and what a report says.</summary>
[TestClass]
public sealed class AppVersionTests
{
    private const string Unknown = "The service's version is not known.";
    private const string None =
        "The service is older and does not say its version. Install BladeControl again.";

    private static readonly AppVersion App = new("0.1.8-test+aaaaaaaaaaaa");

    /// <summary>A version written by hand would miss the commit, which is another with every change.</summary>
    [TestMethod]
    public async Task TheAppNamesTheVersionOfItsOwnBuiltFile()
    {
        string built = Stamp(typeof(BladeControl.UI.App).Assembly);
        StringAssert.Contains(built, "+", "Without a commit this proves less.");
        Assert.AreEqual(built, AppVersion.Own.Whole);

        using ShellViewModel shell = await OpenAsync(new FakeRuntimeUiClient(), version: null);
        Assert.AreEqual($"BladeControl {built.Split('+')[0]}", shell.Settings.Version);
        Assert.AreEqual(built, shell.Row("App version").Value);
        StringAssert.Contains(shell.Diagnostics.BuildDiagnosticsText(), $"App version: {built}");
    }

    /// <summary>The service reports the stamp of this assembly. If the two differed, all would be told.</summary>
    [TestMethod]
    public void AppAndServiceOfOneBuildCarryTheSameIdentifier() =>
        Assert.AreEqual(Stamp(typeof(RuntimeIpcDispatcher).Assembly), AppVersion.Own.Whole);

    [DataTestMethod]
    [DataRow("0.1.8-test+aaaaaaaaaaaa", "0.1.8-test")]
    [DataRow("0.1.8", "0.1.8")]
    [DataRow("0.1.8+a+b", "0.1.8")]
    public void TheShortFormEndsBeforeTheCommit(string whole, string expected) =>
        Assert.AreEqual(expected, new AppVersion(whole).Short);

    [DataTestMethod]
    [DataRow(
        "0.1.8-test+aaaaaaaaaaaa", "BladeControl 0.1.8-test", "The service is the same version.", false)]
    [DataRow(
        "0.1.7+bbbbbbbbbbbb",
        "BladeControl 0.1.8-test",
        "The service is another version: 0.1.7. Restart Windows. If this stays, install BladeControl again.",
        true)]
    [DataRow(
        "0.1.8-test+bbbbbbbbbbbb",
        "BladeControl 0.1.8-test+aaaaaaaaaaaa",
        "The service is another version: 0.1.8-test+bbbbbbbbbbbb. Restart Windows. If this stays, " +
            "install BladeControl again.",
        true)]
    [DataRow(null, "BladeControl 0.1.8-test", None, true)]
    [DataRow("", "BladeControl 0.1.8-test", None, true)]
    public async Task SettingsSaysWhetherTheServiceIsTheSame(
        string? service,
        string app,
        string words,
        bool isWarning)
    {
        using ShellViewModel shell = await OpenAsync(ServiceOf(service));
        AssertSays(shell, app, words, isWarning ? StatusTone.Warning : StatusTone.Neutral);

        // Lost: what it was is no longer known to be so.
        var client = (FakeRuntimeUiClient)shell.Connection.Client;
        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        AssertSays(shell, "BladeControl 0.1.8-test", Unknown, StatusTone.Neutral);

        // Back, and updated meanwhile. Nobody opened Settings anew.
        var raised = new List<string?>();
        shell.Settings.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        client.Status = client.Status with { RuntimeBuild = App.Whole };
        client.IsOnline = true;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        AssertSays(
            shell, "BladeControl 0.1.8-test", "The service is the same version.", StatusTone.Neutral);
        CollectionAssert.Contains(raised, nameof(SettingsViewModel.ServiceVersion));
    }

    [TestMethod]
    public void BeforeTheFirstAnswerTheServicesVersionIsNotKnown()
    {
        using ShellViewModel shell = Open(new FakeRuntimeUiClient());
        AssertSays(shell, "BladeControl 0.1.8-test", Unknown, StatusTone.Neutral);
        string[] first = FirstLines(shell);
        Assert.AreEqual("Service version: not known", first[2]);
    }

    [DataTestMethod]
    [DataRow("0.1.8-test+aaaaaaaaaaaa", StatusTone.Neutral)]
    [DataRow("0.1.8-test+bbbbbbbbbbbb", StatusTone.Warning)]
    [DataRow("0.1.7+bbbbbbbbbbbb", StatusTone.Warning)]
    [DataRow(null, StatusTone.Muted)]
    public async Task DiagnosticsHasBothVersionsAndWarnsWhenTheyDiffer(string? service, StatusTone tone)
    {
        using ShellViewModel shell = await OpenAsync(ServiceOf(service));
        shell.Diagnostics.Refresh();
        string[] labels = [.. shell.Diagnostics.Runtime.Items.Select(item => item.Label)];
        Assert.AreEqual(
            Array.IndexOf(labels, "Runtime version") - 1,
            Array.IndexOf(labels, "App version"));
        Assert.AreEqual(App.Whole, shell.Row("App version").Value);
        DiagnosticItem runtime = shell.Row("Runtime version");
        Assert.AreEqual(service ?? Display.Unavailable, runtime.Value);
        Assert.AreEqual(tone, runtime.Tone);

        // Not by the colour alone.
        Assert.AreEqual(
            tone == StatusTone.Warning,
            runtime.Detail!.Contains("It is not the app's version.", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ACopyBeginsWithTheThreeVersionsWithAndWithoutAService()
    {
        using ShellViewModel shell = await OpenAsync(ServiceOf("0.1.7+bbbbbbbbbbbb"));
        AssertBeginsWith("0.1.7+bbbbbbbbbbbb");

        ((FakeRuntimeUiClient)shell.Connection.Client).IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        AssertBeginsWith("not known now; last reported: 0.1.7+bbbbbbbbbbbb");

        void AssertBeginsWith(string service) => CollectionAssert.AreEqual(
            new[]
            {
                "BladeControl UI diagnostics",
                $"App version: {App.Whole}",
                $"Service version: {service}",
                $"Windows version: {Environment.OSVersion.Version}"
            },
            FirstLines(shell));
    }

    /// <summary>Diagnostics rests while it is out of view, and Settings can be all that is in view.</summary>
    [TestMethod]
    public async Task ACopyFromSettingsHasWhatIsTrueNow()
    {
        string? copied = null;
        var client = new FakeRuntimeUiClient();
        using ShellViewModel shell = await OpenAsync(client, App, text => copied = text);
        shell.SetPlacesInView([shell.Settings]);
        client.Status = client.Status with { LastFailureReason = "Something new." };
        await shell.Connection.PollOnceAsync(CancellationToken.None);

        shell.Diagnostics.CopyDiagnosticsCommand.Execute(shell.Settings);
        StringAssert.Contains(copied!, "  Last failure: Something new.");
        Assert.AreEqual("Diagnostics copied to the clipboard.", shell.Diagnostics.CopyResult);
        Assert.AreEqual("Diagnostics copied to the clipboard.", shell.ResultAnnouncement);
        Assert.IsFalse(shell.Diagnostics.ShowsMessage, "It would push Settings down.");

        shell.Diagnostics.CopyDiagnosticsCommand.Execute(null);
        Assert.IsTrue(shell.Diagnostics.ShowsMessage);
    }

    [TestMethod]
    public async Task OnlyWhatCameOfACopyStandsBesideTheButton()
    {
        using ShellViewModel shell = await OpenAsync(
            new FakeRuntimeUiClient(),
            App,
            _ => throw new System.Runtime.InteropServices.ExternalException("It is in use."));
        shell.Diagnostics.CopyDiagnosticsCommand.Execute(shell.Settings);
        Assert.AreEqual("Clipboard unavailable: It is in use.", shell.Diagnostics.CopyResult);
        Assert.AreEqual(StatusTone.Warning, shell.Diagnostics.CopyResultTone);

        shell.Diagnostics.RefreshDiagnosticsCommand.Execute(null);
        await UiTestWait.UntilAsync(() => !shell.Diagnostics.RefreshDiagnosticsCommand.IsRunning);
        Assert.AreEqual("Diagnostics refreshed from Runtime Core.", shell.Diagnostics.StatusMessage);
        Assert.IsTrue(shell.Diagnostics.ShowsMessage);
        Assert.IsNull(shell.Diagnostics.CopyResult);
    }

    /// <summary>With the names of the computer this runs on, in every text that comes from elsewhere.</summary>
    [TestMethod]
    public async Task ACopyNamesNeitherThePersonNorTheComputer()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string account = $@"{Environment.MachineName}\{Environment.UserName}";
        string error = $@"Access to '{folder}\AppData\x.json' was denied to {account} on " +
            $"{Environment.MachineName.ToLowerInvariant()}.";
        var client = new FakeRuntimeUiClient();
        client.Status = client.Status with { LastFailureReason = error, EmergencyStatus = error };
        client.Doctor = client.Doctor with { GpuThermalLimitDiagnostic = error };
        client.Append("RecoveryResult", error);
        using ShellViewModel shell = await OpenAsync(client);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        shell.Diagnostics.Refresh();
        AssertClean(4);

        client.IsOnline = false;
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        shell.Diagnostics.Refresh();
        AssertClean(3);

        void AssertClean(int times)
        {
            string copied = shell.Diagnostics.BuildDiagnosticsText();
            foreach (string secret in new[] { folder, account, Environment.MachineName })
            {
                Assert.IsFalse(
                    copied.Contains(secret, StringComparison.OrdinalIgnoreCase),
                    $"\"{secret}\" is in the copy.");
            }

            int found = copied.Split(
                @"Access to '[user's folder]\AppData\x.json' was denied to [computer]\[user] on [computer].")
                .Length - 1;
            Assert.IsTrue(found >= times, $"The error is there {found} times:\n{copied}");
        }
    }

    [DataTestMethod]
    [DataRow(@"C:\Users\ann\a.txt", @"[user's folder]\a.txt")]
    [DataRow(@"c:/users/ANN/a.txt", "[user's folder]/a.txt")]
    [DataRow(@"""C:\\Users\\ann\\a.txt""", @"""[user's folder]\\a.txt""")]
    [DataRow(@"C:\Users\anna\a.txt", @"C:\Users\anna\a.txt")]
    [DataRow(@"D:\Backup\ann\a.txt", @"D:\Backup\[user]\a.txt")]
    [DataRow("D:/Backup/ann/a.txt", "D:/Backup/[user]/a.txt")]
    [DataRow("D:/Backup/anna/ann", "D:/Backup/anna/[user]")]
    [DataRow(@"Denied to BLADE\ann.smith.", @"Denied to [computer]\[user].")]
    [DataRow(@"Denied to OFFICE\Ann.Smith", @"Denied to [computer]\[user]")]
    [DataRow(@"Denied to AzureAD\ann.smith", @"Denied to AzureAD\[user]")]
    [DataRow(@"\\blade\share", @"\\[computer]\share")]
    [DataRow("No answer from blade-of-ann-smith-2.", "No answer from [computer].")]
    [DataRow("BladeControl, Blade-Control, ann", "BladeControl, [computer]-Control, ann")]
    [DataRow(@"C:\Windows\System32\drivers\PawnIO.sys", @"C:\Windows\System32\drivers\PawnIO.sys")]
    public void OnlyThePersonAndTheComputerAreTakenOut(string text, string expected)
    {
        var names = new PublicText(
            @"C:\Users\ann", ["BLADE", "blade-of-ann-smith-2"], "OFFICE", "ann.smith");
        Assert.AreEqual(expected, names.Clean(text));
    }

    [TestMethod]
    public void WithoutNamesNothingIsTakenOut()
    {
        const string text = @"C:\Users\ann on BLADE, \ and nothing";
        Assert.AreEqual(text, new PublicText(null, [null, " "], string.Empty, null).Clean(text));
    }

    private static string Stamp(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private static void AssertSays(ShellViewModel shell, string app, string service, StatusTone tone)
    {
        Assert.AreEqual(app, shell.Settings.Version);
        Assert.AreEqual(service, shell.Settings.ServiceVersion);
        Assert.AreEqual(tone, shell.Settings.ServiceVersionTone);
    }

    private static string[] FirstLines(ShellViewModel shell) =>
        [.. shell.Diagnostics.BuildDiagnosticsText().Split(Environment.NewLine).Take(4)];

    private static FakeRuntimeUiClient ServiceOf(string? build)
    {
        var client = new FakeRuntimeUiClient();
        client.Status = client.Status with { RuntimeBuild = build };
        return client;
    }

    private static Task<ShellViewModel> OpenAsync(FakeRuntimeUiClient client) => OpenAsync(client, App);

    private static async Task<ShellViewModel> OpenAsync(
        FakeRuntimeUiClient client,
        AppVersion? version,
        Action<string>? copy = null)
    {
        ShellViewModel shell = Open(client, version, copy);
        await shell.Connection.PollOnceAsync(CancellationToken.None);
        return shell;
    }

    private static ShellViewModel Open(FakeRuntimeUiClient client) => Open(client, App, null);

    private static ShellViewModel Open(
        FakeRuntimeUiClient client,
        AppVersion? version,
        Action<string>? copy)
    {
        var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        connection.SetWindowOnScreen(true);
        return new ShellViewModel(
            connection,
            new UiSettings { MinimizeToTray = false },
            isDesignPreview: false,
            copy ?? (_ => { }),
            version);
    }
}
