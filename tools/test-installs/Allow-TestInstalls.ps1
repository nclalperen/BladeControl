# Installs test builds of BladeControl until a set time, without asking Windows again.
# The owner starts it with the shortcut beside it. It takes requests from one folder, and only
# builds that this repository's own workflows made on the branches named below.
# Loaded with ". <file>" it only defines its functions.

# --- Before anything else: which modules may load ---------------------------------------------
$ErrorActionPreference = 'Stop'
$PSModuleAutoLoadingPreference = 'None'
foreach ($entry in $env:PSModulePath.Split(';')) {
    if ($entry -and -not ($entry.StartsWith('C:\Windows\', 'OrdinalIgnoreCase') -or $entry.StartsWith('C:\Program Files\', 'OrdinalIgnoreCase'))) {
        [Console]::WriteLine('PowerShell would look for modules outside Windows and Program Files. Nothing was started.')
        exit 1
    }
}
$env:PSModulePath = 'C:\Windows\System32\WindowsPowerShell\v1.0\Modules'
foreach ($module in 'Microsoft.PowerShell.Management', 'Microsoft.PowerShell.Utility') {
    Import-Module "C:\Windows\System32\WindowsPowerShell\v1.0\Modules\$module\$module.psd1"
}
Set-StrictMode -Version Latest

# --- What is fixed ----------------------------------------------------------------------------
$Place = 'C:\Program Files\BladeControl test installs'
$LogFolder = "$Place\log"
$WorkFolder = "$Place\work"
$KeptFolder = "$Place\kept"
$StateFile = "$KeptFolder\state.json"
$ProductFolder = 'C:\Program Files\BladeControl'
$Msiexec = 'C:\Windows\System32\msiexec.exe'
$RepositoryId = 1344689220
$AllowedBranches = 'design/one-screen', 'release/v0.1.7-prep', 'release/v0.1.7-slip'
$UpgradeCode = '{559D53D0-73B9-5170-83FA-FA86F23A55EE}'
$DefaultHours = 12
$MaximumHours = 72
$MaximumInstalls = 5
$MaximumRequests = 20
$MaximumBacks = 3
$MaximumBytes = 400MB

# --- What PowerShell cannot do by itself ------------------------------------------------------
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TestInstalls
{
    // A plain "no" with its sentence. Counts is false for a "no" that is not the asker's doing.
    public class No : Exception
    {
        public bool Counts = true;
        public No(string sentence) : base(sentence) { }
    }

    public class Opened { public FileStream Stream; public string Why = ""; }

    public static class RequestFolder
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct Info
        {
            public uint Attributes; public long Created; public long Read; public long Written;
            public uint Volume; public uint SizeHigh; public uint SizeLow; public uint Links;
            public uint IndexHigh; public uint IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint GetFileType(SafeFileHandle file);

        const uint LinkItself = 0x00200000, Folder = 0x02000000, Anonymous = 0x00100000;

        static string Wrong(SafeFileHandle handle, string path, bool folder)
        {
            Info info;
            if (GetFileType(handle) != 1 || !GetFileInformationByHandle(handle, out info)) return "link";
            if ((info.Attributes & 0x400) != 0) return "link";
            if (((info.Attributes & 0x10) != 0) != folder) return "link";
            if (!folder && info.Links != 1) return "link";
            StringBuilder real = new StringBuilder(2048);
            uint length = GetFinalPathNameByHandleW(handle, real, 2048, 0);
            if (length == 0 || length >= 2048) return "link";
            return String.Equals(real.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ? "" : "link";
        }

        // Opens a file of the folder once. While it is open with alone = true nobody can change it.
        // Links are not followed, and Windows is asked where the opened file really lies. A thing
        // at the other end of a trick may not act under our name (Anonymous).
        public static Opened Open(string folder, string name, bool alone)
        {
            Opened result = new Opened();
            using (SafeFileHandle outer = CreateFileW(folder, 0x81, 3, IntPtr.Zero, 3, LinkItself | Folder | Anonymous, IntPtr.Zero))
            {
                if (outer.IsInvalid) { result.Why = Reason(Marshal.GetLastWin32Error()); return result; }
                result.Why = Wrong(outer, folder, true);
                if (result.Why != "") return result;
                string path = folder + "\\" + name;
                SafeFileHandle inner = CreateFileW(path, 0x80000000, alone ? 1u : 7u, IntPtr.Zero, 3, LinkItself | Anonymous, IntPtr.Zero);
                if (inner.IsInvalid) { result.Why = Reason(Marshal.GetLastWin32Error()); return result; }
                result.Why = Wrong(inner, path, false);
                if (result.Why != "") { inner.Dispose(); return result; }
                result.Stream = new FileStream(inner, FileAccess.Read);
                return result;
            }
        }

        static string Reason(int error) { return error == 2 || error == 3 ? "missing" : error == 32 ? "busy" : "closed"; }
    }

    public class Answer { public int Status; public string Body = ""; public string Remaining = ""; public string Reset = ""; }

    public static class GitHub
    {
        // The user's own list of trusted issuers does not count, only the computer's.
        public static bool HoldsForComputer(X509Certificate2 certificate, X509Certificate2Collection others)
        {
            X509Chain chain = new X509Chain(true);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.ExtraStore.AddRange(others);
            try { return chain.Build(certificate); } finally { chain.Reset(); }
        }

        static bool Check(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
        {
            if (errors != SslPolicyErrors.None || certificate == null) return false;
            X509Certificate2Collection others = new X509Certificate2Collection();
            foreach (X509ChainElement element in chain.ChainElements) others.Add(element.Certificate);
            return HoldsForComputer(new X509Certificate2(certificate), others);
        }

        // No login, no proxy, no going on to another address.
        public static Answer Ask(string path)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create("https://api.github.com/" + path);
            if (request.RequestUri.Host != "api.github.com") throw new InvalidOperationException();
            request.Proxy = null;
            request.UseDefaultCredentials = false;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.UserAgent = "BladeControl-test-installs";
            request.Accept = "application/vnd.github+json";
            request.ServerCertificateValidationCallback = Check;
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException problem)
            {
                response = problem.Response as HttpWebResponse;
                if (response == null) return new Answer();
            }
            using (response)
            using (Stream stream = response.GetResponseStream())
            {
                Answer answer = new Answer();
                answer.Status = (int)response.StatusCode;
                answer.Remaining = response.Headers["X-RateLimit-Remaining"] ?? "";
                answer.Reset = response.Headers["X-RateLimit-Reset"] ?? "";
                MemoryStream all = new MemoryStream();
                byte[] part = new byte[65536];
                int read;
                while ((read = stream.Read(part, 0, part.Length)) > 0)
                {
                    all.Write(part, 0, read);
                    if (all.Length > 10000000) return new Answer();
                }
                answer.Body = Encoding.UTF8.GetString(all.ToArray());
                return answer;
            }
        }
    }

    public class Installed { public string Product; public uint Context; }

    public static class Msi
    {
        const string Library = "msi.dll";
        [DllImport(Library, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiOpenDatabaseW(string path, IntPtr mode, out uint database);
        [DllImport(Library, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiDatabaseOpenViewW(uint database, string query, out uint view);
        [DllImport(Library)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiViewExecute(uint view, uint record);
        [DllImport(Library)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiViewFetch(uint view, out uint record);
        [DllImport(Library, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder text, ref uint size);
        [DllImport(Library)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiCloseHandle(uint handle);
        [DllImport(Library, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiEnumRelatedProductsW(string upgradeCode, uint reserved, uint index, StringBuilder product);
        [DllImport(Library, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint MsiEnumProductsExW(string product, string sid, uint contexts, uint index, StringBuilder found, out uint context, StringBuilder foundSid, ref uint size);

        static void Need(uint result) { if (result != 0) throw new InvalidOperationException("Windows Installer answered " + result); }

        // Reads one property of a package. Nothing of the package is started.
        public static string Property(string path, string name)
        {
            uint database = 0, view = 0, record = 0;
            try
            {
                Need(MsiOpenDatabaseW(path, IntPtr.Zero, out database));
                Need(MsiDatabaseOpenViewW(database, "SELECT `Value` FROM `Property` WHERE `Property` = '" + name + "'", out view));
                Need(MsiViewExecute(view, 0));
                uint found = MsiViewFetch(view, out record);
                if (found == 259) return "";
                Need(found);
                uint size = 1024;
                StringBuilder text = new StringBuilder(1024);
                Need(MsiRecordGetStringW(record, 1, text, ref size));
                return text.ToString();
            }
            finally
            {
                if (record != 0) MsiCloseHandle(record);
                if (view != 0) MsiCloseHandle(view);
                if (database != 0) MsiCloseHandle(database);
            }
        }

        // What Windows finds for our upgrade code: for this account and for the whole computer.
        public static string[] Related(string upgradeCode)
        {
            List<string> all = new List<string>();
            for (uint index = 0; ; index++)
            {
                StringBuilder product = new StringBuilder(39);
                uint result = MsiEnumRelatedProductsW(upgradeCode, 0, index, product);
                if (result == 259) return all.ToArray();
                Need(result);
                all.Add(product.ToString());
            }
        }

        // For whom a product is installed, over all accounts. Context 4 is the whole computer.
        // Without a product: everything that is installed.
        public static Installed[] Everywhere(string product)
        {
            if (product == "") product = null;
            List<Installed> all = new List<Installed>();
            for (uint index = 0; ; index++)
            {
                StringBuilder found = new StringBuilder(39), sid = new StringBuilder(256);
                uint context, size = 256;
                uint result = MsiEnumProductsExW(product, "S-1-1-0", 7, index, found, out context, sid, ref size);
                if (result == 259 || result == 1605) return all.ToArray();
                Need(result);
                Installed one = new Installed();
                one.Product = found.ToString();
                one.Context = context;
                all.Add(one);
            }
        }
    }

    public static class Machine
    {
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool SetConsoleMode(IntPtr handle, uint mode);
        [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool GetSystemPowerStatus(byte[] status);

        // Only "extended flags": no quick edit, so a click does not stop the window, and no Ctrl keys.
        public static bool IgnoreInput() { return SetConsoleMode(GetStdHandle(-10), 0x80); }
        public static bool NoQuickEdit() { return SetConsoleMode(GetStdHandle(-10), 0x87); }
        public static bool OnBattery() { byte[] status = new byte[12]; return GetSystemPowerStatus(status) && status[0] == 0; }
    }
}
'@

function Deny {
    param([string]$Sentence, [switch]$NotCounted)
    $no = New-Object TestInstalls.No $Sentence
    if ($NotCounted) { $no.Counts = $false }
    throw $no
}

# --- The folder of this script ----------------------------------------------------------------
$Trusted = @(
    'S-1-5-32-544'   # Administrators
    'S-1-5-18'       # SYSTEM
    'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464' # TrustedInstaller
)

function Test-OwnItem {
    param([string]$Path)
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) { return "$Path is a link." }
    $security = if ([IO.Directory]::Exists($Path)) { [IO.Directory]::GetAccessControl($Path) } else { [IO.File]::GetAccessControl($Path) }
    if ($security.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $Trusted) {
        return "$Path belongs to somebody else than the administrators."
    }
    foreach ($rule in $security.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -ne 'Allow' -or $rule.IdentityReference.Value -in $Trusted) { continue }
        # "Creator owner" on a folder only says what a new file gives to its owner.
        if ($rule.IdentityReference.Value -eq 'S-1-3-0' -and ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly)) { continue }
        # Everything but reading, starting and waiting; also the general rights 0xA0000000 are only those.
        if ([int64]$rule.FileSystemRights -band (-bnot [int64]0x1200A9) -band 0x5FFFFFFF) {
            return "$Path may be changed by somebody else than the administrators."
        }
    }
    ''
}

function Get-OwnFolderFault {
    $files = 'Allow-TestInstalls.ps1', 'Start.cmd', 'Allow test installs.lnk'
    $folders = 'log', 'work', 'kept'
    $fault = Test-OwnItem $Place
    if ($fault) { return $fault }
    foreach ($item in [IO.Directory]::GetFileSystemEntries($Place)) {
        $name = [IO.Path]::GetFileName($item)
        $isFolder = [IO.Directory]::Exists($item)
        if (-not (($isFolder -and $name -in $folders) -or (-not $isFolder -and $name -in $files))) {
            return "$Place holds something that does not belong there."
        }
        $fault = Test-OwnItem $item
        if ($fault) { return $fault }
        if (-not $isFolder) { continue }
        # Start.cmd empties "work". What Windows does not let go of in its "temp" is never used again.
        $depth = if ($name -eq 'work') { 'TopDirectoryOnly' } else { 'AllDirectories' }
        foreach ($inner in [IO.Directory]::GetFileSystemEntries($item, '*', $depth)) {
            $fault = Test-OwnItem $inner
            if ($fault) { return $fault }
        }
    }
    foreach ($name in $files) { if (-not [IO.File]::Exists("$Place\$name")) { return "$Place is not complete." } }
    ''
}

function Set-OwnFolder {
    param([string]$Path, [switch]$UsersRead)
    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetOwner((New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'))
    $security.SetAccessRuleProtection($true, $false)
    $who = [ordered]@{ 'S-1-5-32-544' = 'FullControl'; 'S-1-5-18' = 'FullControl' }
    if ($UsersRead) { $who['S-1-5-32-545'] = 'ReadAndExecute' }
    foreach ($sid in $who.Keys) {
        $rule = New-Object Security.AccessControl.FileSystemAccessRule (New-Object Security.Principal.SecurityIdentifier $sid), $who[$sid], 'ContainerInherit, ObjectInherit', 'None', 'Allow'
        $security.AddAccessRule($rule)
    }
    if ([IO.Directory]::Exists($Path)) { [IO.Directory]::SetAccessControl($Path, $security) }
    else { [IO.Directory]::CreateDirectory($Path, $security) | Out-Null }
}

function Initialize-OwnFolders {
    Set-OwnFolder $LogFolder -UsersRead
    Set-OwnFolder $WorkFolder
    Set-OwnFolder $KeptFolder
    Clear-Work
}

function Clear-Work {
    if ([IO.Directory]::Exists("$WorkFolder\request")) { [IO.Directory]::Delete("$WorkFolder\request", $true) }
}

# --- What it remembers: the next number and the kept installers -------------------------------
# on: the build that belongs on the computer; "back" puts it on if none is there. before: the one
# that "back" puts on in its place.
# coming: a build whose install was started, noted first in case the window is closed in the middle.
function Read-State {
    if ([IO.File]::Exists($StateFile)) {
        $state = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($StateFile))
        $state.builds = @($state.builds)
        return $state
    }
    [pscustomobject]@{ number = [long]1; on = ''; before = ''; coming = ''; builds = @() }
}

function Write-State {
    param($State)
    # An installer is kept only while it is the one on the computer or the one before.
    $State.builds = @($State.builds | Where-Object { $_.product -in $State.on, $State.before, $State.coming })
    [IO.File]::WriteAllText("$StateFile.new", (ConvertTo-Json -InputObject $State -Depth 4))
    if ([IO.File]::Exists($StateFile)) { [IO.File]::Replace("$StateFile.new", $StateFile, [NullString]::Value) }
    else { [IO.File]::Move("$StateFile.new", $StateFile) }
    foreach ($file in [IO.Directory]::GetFiles($KeptFolder, '*.msi')) {
        if ([IO.Path]::GetFileNameWithoutExtension($file) -notin @($State.builds | ForEach-Object { $_.product })) { [IO.File]::Delete($file) }
    }
}

# Asks Windows which build is on the computer now and puts "on" and "before" right.
function Update-State {
    $state = Read-State
    $now = Get-InstalledProduct
    if ($now -and $now -ne $state.on) {
        if ($now -eq $state.coming) { $state.before = $state.on; $state.on = $now }
        elseif ($now -eq $state.before) { $state.before = $state.on; $state.on = $now }
    }
    $state.coming = ''
    Write-State $state
    $now
}

function Get-Sha256 {
    param([string]$Path)
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

# The kept installer of a product, or nothing. The file must still be the one that was checked.
function Get-Kept {
    param($State, [string]$Product)
    foreach ($build in $State.builds) {
        if ($Product -and $build.product -eq $Product) {
            $file = "$KeptFolder\$Product.msi"
            if ([IO.File]::Exists($file) -and (Get-Sha256 $file) -ceq $build.fileSha256) { return $build }
        }
    }
}

function Add-Kept {
    param($State, $Build)
    [IO.File]::Copy($Build.file, "$KeptFolder\$($Build.product).msi", $true)
    $entry = [pscustomobject]@{
        product = $Build.product; version = $Build.version; run = $Build.run; branch = $Build.branch
        commit = $Build.commit; checksum = $Build.checksum; fileSha256 = Get-Sha256 "$KeptFolder\$($Build.product).msi"
    }
    $State.builds = @(@($State.builds | Where-Object { $_.product -ne $Build.product }) + $entry)
}

# --- What it writes for the tester ------------------------------------------------------------
# A normal program may hold these files open. Then the lines wait here and go out later.
$Waiting = New-Object 'System.Collections.Generic.List[string]'

function Write-Waiting {
    if (-not $Waiting.Count) { return }
    try {
        $stream = [IO.File]::Open("$LogFolder\installs.txt", 'Append', 'Write', 'ReadWrite')
        try {
            $bytes = [Text.Encoding]::ASCII.GetBytes(($Waiting -join "`r`n") + "`r`n")
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
        $Waiting.Clear()
    } catch [IO.IOException] { }
}

function Write-Status {
    param($Opening, [string]$Doing)
    if ($Doing) { $Opening.Doing = $Doing }
    $Opening.Renewed = [DateTime]::UtcNow
    $state = Read-State
    $lines = @(
        "state: $($Opening.Doing)"
        "renewed: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
        "new builds until: $($Opening.Until.ToLocalTime().ToString('yyyy-MM-dd HH:mm'))"
        "way back until: $($Opening.BackUntil.ToLocalTime().ToString('yyyy-MM-dd HH:mm'))"
        "next number: $($state.number)"
        "installs: $($Opening.Installs) of $MaximumInstalls"
        "requests: $($Opening.Requests) of $MaximumRequests"
        "back: $($Opening.Backs) of $MaximumBacks"
        "kept, on the computer: $(Get-KeptText $state $state.on)"
        "kept, the one before: $(Get-KeptText $state $state.before)"
        "note: $($Opening.Note)"
    )
    try {
        $stream = [IO.File]::Open("$LogFolder\status.txt", 'Create', 'Write', 'ReadWrite')
        try {
            $bytes = [Text.Encoding]::ASCII.GetBytes(($lines -join "`r`n") + "`r`n")
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } catch [IO.IOException] { }
    Write-Waiting
}

function Get-KeptText {
    param($State, [string]$Product)
    $build = $State.builds | Where-Object { $_.product -eq $Product } | Select-Object -First 1
    if ($build) { "$($build.version), run $($build.run), commit $($build.commit)" } else { 'nothing' }
}

function Get-InstalledText {
    $file = "$ProductFolder\Runtime\BladeControl.Runtime.dll"
    if ([IO.File]::Exists($file)) { [Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion } else { 'nothing' }
}

function Get-ServiceText {
    $service = Get-Service -Name 'BladeControl.Runtime' -ErrorAction SilentlyContinue
    if ($service) { [string]$service.Status } else { 'not registered' }
}

function Write-Answer {
    param([long]$Number, [string]$Asked, $Build, [string]$Result)
    $branch, $commit, $checksum = if ($Build) { $Build.branch, $Build.commit, $Build.checksum } else { '-', '-', '-' }
    $line = @(
        (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), "number $Number", $Asked, "branch $branch", "commit $commit", "checksum $checksum"
        $Result, "installed now: $(Get-InstalledText)", "service: $(Get-ServiceText)"
    ) -join ' | '
    $Waiting.Add($line)
    Write-Waiting
    Write-Host "$(Get-Date -Format 'HH:mm')  $Asked. $Result"
}

# --- The request ------------------------------------------------------------------------------
# Windows' own list of accounts names the owner's folder. A variable could be changed.
function Get-RequestFolder {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid")
    try { $key.GetValue('ProfileImagePath') + '\AppData\Local\BladeControl test installs' } finally { $key.Dispose() }
}

$LinkSentence = 'The request folder or a file in it is a link, or lies in another place.'

# The text of request.txt. Nothing if there is none; "link" with a zero in front if it is bent.
function Read-RequestText {
    $opened = [TestInstalls.RequestFolder]::Open((Get-RequestFolder), 'request.txt', $false)
    if ($opened.Why -eq 'link') { return "`0link" }
    if ($opened.Why) { return $null }
    try {
        $bytes = New-Object byte[] 201
        $count = 0
        while ($count -lt 201 -and ($read = $opened.Stream.Read($bytes, $count, 201 - $count)) -gt 0) { $count += $read }
    } catch [IO.IOException] { return $null } finally { $opened.Stream.Dispose() }
    if (-not $count) { return $null }
    [Text.Encoding]::GetEncoding(28591).GetString($bytes, 0, $count)
}

# One look at the folder. A text is taken once it was the same twice, so it is not read half written.
function Invoke-Poll {
    param($Opening)
    $text = Read-RequestText
    if ($null -eq $text) { $Opening.Old = $null; $Opening.Last = $null; $Opening.Note = ''; return }
    if ($null -ne $Opening.Old -and $text -cne $Opening.Old) { $Opening.Old = $null }
    if ($null -ne $Opening.Old) { return }
    if ($null -eq $Opening.Last -or $text -cne $Opening.Last) { $Opening.Last = $text; return }

    $next = (Read-State).number
    $match = [regex]::Match($text, '\A(?:(?<run>[0-9]{1,15})|back) (?<number>[0-9]{1,15}) *(?:\r?\n)?\z')
    if ($match.Success -and $match.Groups['number'].Value -cne [string]$next) {
        Set-Note $Opening 'The number in request.txt is not the next one. That is not a request.'
        return
    }
    $back = $match.Success -and -not $match.Groups['run'].Success
    if (-not $back -and $Opening.Requests -ge $MaximumRequests) {
        Set-Note $Opening "$MaximumRequests requests were answered. This opening takes no more, only the way back."
        return
    }
    $Opening.Note = ''
    if ($match.Success) { Invoke-Request $Opening $match.Groups['run'].Value; return }
    # An answer raises the number, but this text has none: it is answered once.
    $Opening.Old = $text
    $Opening.Requests++
    $number = Step-Number
    Write-Answer $number 'something else' $null "Refused: $(if ($text -ceq "`0link") { $LinkSentence } else { 'request.txt does not hold a run and a number, or back and a number.' })"
    Write-Status $Opening
}

function Set-Note {
    param($Opening, [string]$Note)
    if ($Opening.Note -ceq $Note) { return }
    $Opening.Note = $Note
    Write-Status $Opening
}

# The number goes up before anything is done. So no request can be answered twice.
function Step-Number {
    $state = Read-State
    $number = [long]$state.number
    $state.number = $number + 1
    Write-State $state
    $number
}

function Invoke-Request {
    param($Opening, [string]$Run)   # No run means "back".
    $number = Step-Number
    $Opening.Old = $Opening.Last   # Answered now. As long as this text stays there, nothing is said about it.
    $asked = if ($Run) { "run $Run" } else { 'back' }
    if ($Run) { $Opening.Requests++ }
    Write-Status $Opening "working on number $number"
    $Opening.Build = $null
    try {
        $result = if ($Run) { Invoke-NewBuild $Opening $Run $number } else { Invoke-Back $Opening $number }
    } catch {
        $problem = $_
        if ($problem.Exception -is [TestInstalls.No]) {
            $result = "Refused: $($problem.Exception.Message)"
            if ($Run -and -not $problem.Exception.Counts) { $Opening.Requests-- }
        } else {
            $result = "Stopped by an error in the window itself ($($problem.Exception.GetType().Name), line $($problem.InvocationInfo.ScriptLineNumber))."
        }
    }
    try { Clear-Work } catch [IO.IOException] { }
    Write-Answer $number $asked $Opening.Build $result
    Write-Status $Opening 'open'
}

# --- The checks -------------------------------------------------------------------------------
function Get-GitHubAnswer {
    param([string]$Path)
    [TestInstalls.GitHub]::Ask("repositories/$RepositoryId/$Path")
}

function Read-GitHub {
    param([string]$Path, [string]$Unknown = 'GitHub does not know this run in the repository.')
    $answer = Get-GitHubAnswer $Path
    if ($answer.Status -eq 200) { return ConvertFrom-Json -InputObject $answer.Body }
    if ($answer.Status -in 403, 429 -and $answer.Remaining -eq '0' -and $answer.Reset -match '\A[0-9]{1,11}\z') {
        $again = [DateTimeOffset]::FromUnixTimeSeconds([long]$answer.Reset).LocalDateTime.ToString('HH:mm')
        Deny "GitHub allows no more questions until $again." -NotCounted
    }
    if ($answer.Status -eq 404) { Deny $Unknown }
    Deny 'GitHub did not answer as expected.'
}

function Get-CheckedPackage {
    param([string]$Run)
    $answer = Read-GitHub "actions/runs/$Run"
    if ([string]$answer.id -cne ([string][long]$Run)) { Deny 'GitHub answered for another run.' }
    if ($null -eq $answer.repository -or $answer.repository.id -ne $RepositoryId) { Deny 'The run is not in the repository.' }
    if ($null -eq $answer.head_repository -or $answer.head_repository.id -ne $RepositoryId) { Deny 'The source of the run is not in the repository. It is a fork.' }
    $artifact = switch -CaseSensitive ("$($answer.path) $($answer.event)") {
        '.github/workflows/ci.yml push' { 'installer-ci' }
        '.github/workflows/release.yml workflow_dispatch' { 'release-assets' }
    }
    if (-not $artifact) { Deny 'The run is not ci.yml after a push, and not release.yml started by hand.' }
    if ($answer.status -cne 'completed' -or $answer.conclusion -cne 'success') { Deny 'The run is not finished and green.' }
    $branch = [string]$answer.head_branch
    if ($branch -cnotin $AllowedBranches) { Deny 'The branch of the run is not one of the allowed ones.' }
    $commit = [string]$answer.head_sha
    if ($commit -cnotmatch '\A[0-9a-f]{40}\z') { Deny 'GitHub names no commit for the run.' }
    # refs/heads, so that a tag with the name of the branch does not count. Page 2 comes without the files.
    $compared = Read-GitHub "compare/$commit...refs/heads/${branch}?per_page=1&page=2" 'GitHub no longer finds the branch of the run, or its commit.'
    if ($compared.status -cnotin 'ahead', 'identical') { Deny 'The commit of the run is not in the history of its branch today.' }
    $listed = Read-GitHub "actions/runs/$Run/artifacts?per_page=100"
    # A run that was started again can have the file twice; the newest belongs to the green end.
    $file = @($listed.artifacts | Where-Object { $_.name -ceq $artifact } | Sort-Object created_at -Descending) | Select-Object -First 1
    if (-not $file -or [string]$file.digest -cnotmatch '\Asha256:[0-9a-f]{64}\z') { Deny 'GitHub names no checksum for the installer of the run.' }
    $checksum = $file.digest.Substring(7)

    Clear-Work
    [IO.Directory]::CreateDirectory("$WorkFolder\request") | Out-Null
    Copy-Request "$WorkFolder\request\request.zip"
    if ((Get-Sha256 "$WorkFolder\request\request.zip") -cne $checksum) { Deny 'The checksum of request.zip is not the one that GitHub names for this run.' }
    $msi = "$WorkFolder\request\new.msi"
    Expand-Installer "$WorkFolder\request\request.zip" $msi
    if ([TestInstalls.Msi]::Property($msi, 'ProductName') -cne 'BladeControl' -or [TestInstalls.Msi]::Property($msi, 'UpgradeCode') -ne $UpgradeCode) {
        Deny 'The installer is not one of BladeControl.'
    }
    New-Build $msi $Run $branch $commit $checksum
}

function New-Build {
    param([string]$File, [string]$Run, [string]$Branch, [string]$Commit, [string]$Checksum)
    $product = [TestInstalls.Msi]::Property($File, 'ProductCode').ToUpperInvariant()
    $version = [TestInstalls.Msi]::Property($File, 'ProductVersion')
    if ($product -notmatch '\A\{[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}\}\z' -or $version -notmatch '\A[0-9]{1,5}(\.[0-9]{1,5}){2,3}\z') {
        Deny 'The installer names no product code or no version.'
    }
    [pscustomobject]@{ file = $File; product = $product; version = $version; run = $Run; branch = $Branch; commit = $Commit; checksum = $Checksum }
}

function Copy-Request {
    param([string]$Target)
    $opened = [TestInstalls.RequestFolder]::Open((Get-RequestFolder), 'request.zip', $true)
    switch ($opened.Why) {
        '' { }
        'link' { Deny $LinkSentence }
        'missing' { Deny 'There is no request.zip.' }
        'busy' { Deny 'request.zip is still open in another program.' }
        default { Deny 'request.zip cannot be read.' }
    }
    try { Copy-Limited $opened.Stream $Target 'request.zip is larger than 400 MB.' }
    catch [IO.IOException] { Deny 'request.zip cannot be read.' }
    finally { $opened.Stream.Dispose() }
}

function Copy-Limited {
    param([IO.Stream]$Source, [string]$Target, [string]$TooLarge)
    $output = [IO.File]::Open($Target, 'CreateNew', 'Write', 'None')
    try {
        $part = New-Object byte[] 1048576
        $total = [long]0
        while (($read = $Source.Read($part, 0, $part.Length)) -gt 0) {
            $total += $read
            if ($total -gt $MaximumBytes) { Deny $TooLarge }
            $output.Write($part, 0, $read)
        }
    } finally { $output.Dispose() }
}

# Takes out the one installer under our own name. No name from the zip becomes a path.
function Expand-Installer {
    param([string]$Zip, [string]$Target)
    Add-Type -AssemblyName 'System.IO.Compression, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089'
    $stream = [IO.File]::OpenRead($Zip)
    try {
        try { $archive = New-Object IO.Compression.ZipArchive $stream, ([IO.Compression.ZipArchiveMode]::Read) }
        catch { Deny 'request.zip is not a zip.' }
        $installers = @($archive.Entries | Where-Object { $_.FullName.EndsWith('.msi', 'OrdinalIgnoreCase') })
        if ($installers.Count -ne 1) { Deny 'request.zip does not hold exactly one installer.' }
        if ($installers[0].FullName -cnotmatch '\ABladeControl-[0-9]+(\.[0-9]+){2}(-test)?-win-x64\.msi\z') { Deny 'The installer in request.zip does not have the expected name.' }
        $source = $installers[0].Open()
        try { Copy-Limited $source $Target 'The installer in request.zip is larger than 400 MB.' } finally { $source.Dispose() }
    } finally { $stream.Dispose() }
}

# The product code of the BladeControl that is installed for the whole computer, or ''.
function Get-InstalledProduct {
    $found = @([TestInstalls.Msi]::Related($UpgradeCode) | Where-Object {
            @([TestInstalls.Msi]::Everywhere($_) | Where-Object { $_.Context -eq 4 }).Count
        })
    if ($found.Count -gt 1) { Deny 'More than one BladeControl is installed.' }
    if ($found.Count) { $found[0].ToUpperInvariant() } else { '' }
}

function Test-OneUserOnly {
    param([string[]]$Products)
    $related = @([TestInstalls.Msi]::Related($UpgradeCode))
    foreach ($product in $related) {
        # Known to Windows for our code, but not for the whole computer.
        $contexts = @([TestInstalls.Msi]::Everywhere($product) | ForEach-Object { $_.Context })
        if (4 -notin $contexts) { return $true }
    }
    foreach ($one in [TestInstalls.Msi]::Everywhere($null)) {
        if ($one.Context -ne 4 -and $one.Product -in ($related + $Products)) { return $true }
    }
    # Other accounts: Windows keeps the upgrade codes of such products in their part of the registry.
    $code = $UpgradeCode.Trim('{}').Split('-')
    $packed = -join (@($code[0..2] | ForEach-Object { $letters = $_.ToCharArray(); [array]::Reverse($letters); -join $letters }) +
        @(($code[3] + $code[4]) -split '(..)' | Where-Object { $_ } | ForEach-Object { "$($_[1])$($_[0])" }))
    foreach ($sid in [Microsoft.Win32.Registry]::Users.GetSubKeyNames()) {
        $key = [Microsoft.Win32.Registry]::Users.OpenSubKey("$sid\Software\Microsoft\Installer\UpgradeCodes\$packed")
        if ($key) { $key.Dispose(); return $true }
    }
    $false
}

function Test-EmergencyLock {
    $root = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    try {
        $key = $root.OpenSubKey('SOFTWARE\BladeControl.EmergencyLock')
        if ($key) { $key.Dispose(); return $true }
        $false
    } catch [Security.SecurityException] { $true } finally { $root.Dispose() }
}

function Assert-ComputerReady {
    param([string[]]$Products)
    if (Test-OneUserOnly $Products) { Deny 'A package with the code of BladeControl is installed for one user only.' }
    if (Test-EmergencyLock) { Deny 'Fan control is locked by an emergency. Only a restart of Windows by the owner ends that.' }
}

# Work that Windows noted for its next start would mix two versions.
function Test-WorkForNextStart {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager')
    try {
        foreach ($name in 'PendingFileRenameOperations', 'PendingFileRenameOperations2') {
            foreach ($entry in @($key.GetValue($name, @()))) {
                if ("$entry\".IndexOf("$ProductFolder\", [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
            }
        }
        $false
    } finally { $key.Dispose() }
}

# --- Installing -------------------------------------------------------------------------------
# The title goes back to the times when the request is answered (Invoke-Window).
function Show-Installing {
    param([string]$What)
    Write-Host "$(Get-Date -Format 'HH:mm')  INSTALLING $What. Do not close this window until the answer stands here." -ForegroundColor Yellow
    try { $Host.UI.RawUI.WindowTitle = 'INSTALLING. Do not close this window.' } catch { }
}

function Invoke-Msiexec {
    param($Opening, [string]$What, [string]$LogName)
    $log = "$LogFolder\$LogName"
    $start = New-Object Diagnostics.ProcessStartInfo $Msiexec, "$What /qn /norestart /l*v `"$log`""
    $start.UseShellExecute = $false
    $start.WorkingDirectory = 'C:\Windows\System32'
    $process = [Diagnostics.Process]::Start($start)
    while (-not $process.WaitForExit(1000)) {
        if (([DateTime]::UtcNow - $Opening.Renewed).TotalSeconds -ge 60) { Write-Status $Opening }
    }
    $code = $process.ExitCode
    $process.Dispose()
    $fault = ''
    if ($code -notin 0, 3010, 1618 -and [IO.File]::Exists($log)) {
        $match = [regex]::Match([IO.File]::ReadAllText($log), '\bError ([0-9]{4})\b')
        if ($match.Success) { $fault = ", Error $($match.Groups[1].Value)" }
    }
    if ($code -eq 3010) { $Opening.RestartWanted = $true }
    [pscustomobject]@{ Code = $code; Fault = $fault; Done = $code -in 0, 3010 }
}

function Wait-Service {
    $end = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $end -and (Get-ServiceText) -ne 'Running') { Start-Sleep -Seconds 1 }
}

function Get-RestartText { param($Opening) if ($Opening.RestartWanted) { ' Windows wants a restart; that waits for the owner.' } else { '' } }

function Invoke-NewBuild {
    param($Opening, [string]$Run, [long]$Number)
    if ([DateTime]::UtcNow -ge $Opening.Until) { Deny 'The time for new builds is over.' }
    $build = Get-CheckedPackage $Run
    $Opening.Build = $build
    Invoke-CheckedBuild $Opening $build $Number
}

function Invoke-CheckedBuild {
    param($Opening, $Build, [long]$Number)
    $on = Get-InstalledProduct
    Assert-ComputerReady @($Build.product, $on)
    if (-not $on) { Deny 'No BladeControl is installed for the whole computer. Only the way back is open.' }
    $state = Read-State
    if ($Build.product -eq $on) {
        if ($state.on -eq $on -and (Get-Kept $state $on)) { return 'Nothing to do: this very build is installed and kept.' }
        Add-Kept $state $Build
        if ($state.on -ne $on) { $state.before = $state.on; $state.on = $on }
        Write-State $state
        return 'Kept: this very build is installed. Nothing was started.'
    }
    if ($state.on -ne $on -or -not (Get-Kept $state $on)) { Deny 'The installer of the build on the computer is not kept yet. Ask for its run first.' }
    if ($Opening.RestartWanted) { Deny 'Windows wants a restart. No new build in this opening any more.' }
    if ($Opening.Installs -ge $MaximumInstalls) { Deny "$MaximumInstalls new builds were installed. This opening takes no more." }
    if ([version]$Build.version -lt [version](Get-Kept $state $on).version) { Deny 'The number of this build is lower than that of the installed one.' }
    if (Test-WorkForNextStart) { Deny 'Windows still has work for its next start in the folder of BladeControl.' }

    Add-Kept $state $Build
    $state.coming = $Build.product
    Write-State $state
    # Looked at again: the checks take time, and the laptop may have slept meanwhile.
    if ([DateTime]::UtcNow -ge $Opening.Until) { Update-State | Out-Null; Deny 'The time for new builds is over.' }
    Show-Installing "run $($Build.run)"
    $setup = Invoke-Msiexec $Opening "/i `"$KeptFolder\$($Build.product).msi`"" "install-$($Build.run)-$Number.log"
    $now = Update-State
    if ($setup.Done -and $now -eq $Build.product) {
        $Opening.Installs++
        Wait-Service
        return "Installed ($($setup.Code)).$(Get-RestartText $Opening)"
    }
    if ($setup.Code -eq 1618) { return 'Not installed (1618): another installation is running. Ask again later.' }
    Wait-Service
    $rest = if ($now -eq $on) { 'The build before is there again.' } elseif ($now) { 'Another build is there.' } else { 'BladeControl is missing. Ask for back.' }
    "Not installed ($($setup.Code)$($setup.Fault)). $rest$(Get-RestartText $Opening)"
}

function Invoke-Back {
    param($Opening, [long]$Number)
    if ([DateTime]::UtcNow -ge $Opening.BackUntil) { Deny 'The time for the way back is over.' }
    $on = Get-InstalledProduct
    # With none on the computer "back" ends what was begun. That is no further use, so it never stops at the limit.
    if ($on -and $Opening.Backs -ge $MaximumBacks) { Deny "The way back was used $MaximumBacks times. This opening takes no more." }
    $state = Read-State
    Assert-ComputerReady @($on, $state.on, $state.before | Where-Object { $_ })
    $target = if ($on) { Get-Kept $state $state.before } else { Get-Kept $state $state.on }
    if (-not $target -and -not $on) { $target = Get-Kept $state $state.before }
    if (-not $target) { Deny 'No installer of a build before is kept.' }
    if ($on -and $on -ne $state.on) { Deny 'The build on the computer is not the one kept last. Ask for its run first.' }
    if (Test-WorkForNextStart) { Deny 'Windows still has work for its next start in the folder of BladeControl.' }
    $Opening.Build = $target

    Show-Installing "the kept build of run $($target.run)"
    if ($on) {
        # The two change places before the removal: from here on the kept one belongs on the computer,
        # also if the window is closed in the middle. If the old one stays, Update-State turns it round.
        $state.on = $target.product
        $state.before = $on
        Write-State $state
        try { $removed = Invoke-Msiexec $Opening "/x $on" "back-$Number-remove.log" } finally { $left = Update-State }
        if ($removed.Code -eq 1618) { return 'Not removed (1618): another installation is running. Ask again later.' }
        $Opening.Backs++
        if (-not $removed.Done -or $left) {
            Wait-Service
            return "Not removed ($($removed.Code)$($removed.Fault)). The installed build stays.$(Get-RestartText $Opening)"
        }
        # Stopping the service can write the lock, and the removal can leave work for the next start.
        $why = if (Test-EmergencyLock) { 'an emergency has locked fan control meanwhile' } elseif (Test-WorkForNextStart) { 'Windows has work for its next start in the folder' } else { '' }
        if ($why) { return "Removed, but $why. BladeControl is missing. The owner must restart Windows and open the window again; then ask for back." }
    }
    $setup = Invoke-Msiexec $Opening "/i `"$KeptFolder\$($target.product).msi`"" "back-$Number-install.log"
    if ((Update-State) -eq $target.product -and $setup.Done) {
        Wait-Service
        return "Back: the kept build is installed ($($setup.Code)).$(Get-RestartText $Opening)"
    }
    "Removed, but the kept build was not installed ($($setup.Code)$($setup.Fault)). BladeControl is missing. Ask for back again.$(Get-RestartText $Opening)"
}

# --- The window -------------------------------------------------------------------------------
function New-Opening {
    param([int]$Hours)
    $until = [DateTime]::UtcNow.AddHours($Hours)
    Update-State | Out-Null
    # One number is left out, so that a request prepared with the last status does not fit.
    Step-Number | Out-Null
    [pscustomobject]@{
        Until = $until; BackUntil = $until.AddHours(1); Installs = 0; Requests = 0; Backs = 0; RestartWanted = $false
        Old = Read-RequestText; Last = $null; Build = $null; Doing = 'open'; Renewed = [DateTime]::UtcNow
        Note = ''
    }
}

function Read-Hours {
    while ($true) {
        Write-Host "For how many hours may new test builds be installed? Enter = $DefaultHours, at most $MaximumHours."
        $text = [Console]::ReadLine()
        if ($null -eq $text) { exit 1 }
        $text = $text.Trim()
        if (-not $text) { return $DefaultHours }
        if ($text -match '\A[0-9]{1,3}\z' -and [int]$text -ge 1 -and [int]$text -le $MaximumHours) { return [int]$text }
    }
}

function Write-Warnings {
    param($Opening)
    if ([TestInstalls.Machine]::OnBattery()) { Write-Host 'The charger is not in.' -ForegroundColor Yellow }
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\WindowsUpdate\UX\Settings')
    $text = if ($key) { [string]$key.GetValue('PauseUpdatesExpiryTime'); $key.Dispose() } else { '' }
    $paused = [DateTimeOffset]::MinValue
    $known = [DateTimeOffset]::TryParse($text, [Globalization.CultureInfo]::InvariantCulture, 'AssumeUniversal', [ref]$paused)
    if (-not $known -or $paused.UtcDateTime -lt $Opening.BackUntil) {
        $what = if ($known -and $paused -gt [DateTimeOffset]::Now) { "paused only until $($paused.LocalDateTime.ToString('ddd d MMM HH:mm'))" } else { 'not paused' }
        Write-Host "Windows' updates are $what. Windows may restart by itself, and that ends this window." -ForegroundColor Yellow
    }
}

function Invoke-Window {
    param($Opening)
    if ($null -ne $Opening.Old) { $Opening.Note = 'The text in request.txt was there before the window opened. That is not a request.' }
    Write-Status $Opening 'open'
    while ([DateTime]::UtcNow -lt $Opening.BackUntil) {
        try { Invoke-Poll $Opening }
        catch { $Opening.Note = "An error in the window itself ($($_.Exception.GetType().Name), line $($_.InvocationInfo.ScriptLineNumber))." }
        try {
            $Host.UI.RawUI.WindowTitle = "New test builds until $($Opening.Until.ToLocalTime().ToString('HH:mm')), $($Opening.Installs) of $MaximumInstalls. The way back until $($Opening.BackUntil.ToLocalTime().ToString('HH:mm'))."
            if (([DateTime]::UtcNow - $Opening.Renewed).TotalSeconds -ge 55) { Write-Status $Opening }
        } catch { }
        Start-Sleep -Seconds 2
    }
    $Opening.Note = ''
    Write-Status $Opening 'closed'
}

function Start-Window {
    [TestInstalls.Machine]::NoQuickEdit() | Out-Null
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host 'This needs the shortcut "Allow test installs" and a Yes to Windows'' question.'
        exit 1
    }
    $fault = if ($PSCommandPath -ne "$Place\Allow-TestInstalls.ps1") { "This works only from $Place." } else { Get-OwnFolderFault }
    if ($fault) { Write-Host "$fault Nothing was started."; exit 1 }
    Initialize-OwnFolders
    # Only one window at a time. Windows lets go of the file when the window ends, however it ends.
    try { $only = [IO.File]::Open("$WorkFolder\window.lock", 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { Write-Host 'Such a window is open already.'; exit 1 }

    $opening = New-Opening (Read-Hours)
    [TestInstalls.Machine]::IgnoreInput() | Out-Null
    Write-Host ''
    Write-Host "New test builds until $($opening.Until.ToLocalTime().ToString('ddd d MMM HH:mm')), at most $MaximumInstalls."
    Write-Host "The way back until $($opening.BackUntil.ToLocalTime().ToString('HH:mm')). Then this window closes itself."
    Write-Host "Allowed: $($AllowedBranches -join ', ')."
    Write-Host 'To end it sooner, close the window, but not while its title says INSTALLING.'
    Write-Warnings $opening
    Write-Host ''
    Invoke-Window $opening
    $only.Dispose()
}

if ($MyInvocation.InvocationName -ne '.') { Start-Window }
