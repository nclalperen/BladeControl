param([Parameter(Mandatory)][string]$In, [string]$Part)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Only on a GitHub-hosted machine.' }
$env:PSModulePath = 'C:\Windows\System32\WindowsPowerShell\v1.0\Modules'
foreach ($module in 'Management', 'Utility', 'Diagnostics', 'Security') { Import-Module "Microsoft.PowerShell.$module" }
Import-Module CimCmdlets
$design = '51409537822'; $installed = '51364091659'
$place = 'C:\Program Files\BladeControl test installs'
$request = Join-Path $env:LOCALAPPDATA 'BladeControl test installs'
$folder = 'C:\Program Files\BladeControl'
$trap = 'C:\trap'; New-Item -ItemType Directory -Force $trap | Out-Null
$ps = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
$system = 'C:\Windows\System32'
$failed = New-Object 'System.Collections.Generic.List[string]'
$cases = 0; $lastRecord = [long]0; $planted = @{}; $during = @{}
# The helpers of the trial, word for word.
$trial = (Resolve-Path "$PSScriptRoot\..\trial").Path
$tree = [Management.Automation.Language.Parser]::ParseFile("$trial\Trial.ps1", [ref]$null, [ref]$null)
$text = ($tree.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.FunctionDefinitionAst] } | ForEach-Object { $_.Extent.Text }) -join "`n"
. ([scriptblock]::Create($text.Replace('$PSScriptRoot', $trial)))
# With a clock that does not follow the time of day.
function Wait-For { param([scriptblock]$What, [int]$Seconds) $clock = [Diagnostics.Stopwatch]::StartNew(); while ($clock.Elapsed.TotalSeconds -lt $Seconds) { if (& $What) { return $true }; Start-Sleep -Milliseconds 300 }; $false }

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
& "$system\auditpol.exe" /set '/subcategory:{0CCE922B-69AE-11D9-BED3-505054503030}' /success:enable | Out-Null
& "$system\wevtutil.exe" sl Security /ms:400000000
New-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit' ProcessCreationIncludeCmdLine_Enabled 1 -Type DWord

$old = New-Package (Get-Installer $installed) 'installed'
$genuine = Get-Installer $design
Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/i', "`"$old`"", '/qn', '/norestart'
Copy-Item -LiteralPath "$In\folder\BladeControl test installs" -Destination 'C:\Program Files' -Recurse
& "$system\icacls.exe" $place /setowner '*S-1-5-32-544' /T | Out-Null
Get-ChildItem $place | Get-FileHash | ForEach-Object { "$($_.Hash.ToLower())  $(Split-Path -Leaf $_.Path)" }
# Only its functions, to lay out the kept installers. Every request below goes to the real window.
. "$place\Allow-TestInstalls.ps1"
Set-StrictMode -Off

function Open-Window {
    Remove-Item "$place\log\status.txt" -ErrorAction SilentlyContinue
    Start-Process -FilePath "$place\Allow test installs.lnk"
    Wait-For { Get-WindowProcess } 40 | Out-Null
    Start-Sleep 8
    $script:window = Get-WindowProcess
    Use-Console $window.ProcessId '1' | Out-Null
    if (-not (Wait-For { Test-Path "$place\log\status.txt" } 60)) { throw 'The window did not open.' }
    Start-Sleep 5
}
function Close-Window { Use-Console $window.ProcessId 'CLOSE' | Out-Null; Wait-For { -not (Get-WindowProcess) } 30 | Out-Null }
function Wait-Msiexec { Wait-For { -not (Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -match ' /(i|x) ' }) } 600 | Out-Null; Start-Sleep 3 }
function Show-State { $s = Read-State; "on computer: $(Get-InstalledProduct); state on: $($s.on); before: $($s.before); coming: [$($s.coming)]; kept: $((Get-ChildItem "$place\kept" -Filter *.msi).Count); lock: $(Test-EmergencyLock); work: $(Test-WorkForNextStart)" }
function Starts { ($now | Where-Object { $_ -match ' /(i|x) ' } | ForEach-Object { if ($_ -match ' /x ') { '/x' } else { '/i' } }) -join ' then ' }
# Asks the window and closes it once an msiexec with this switch runs.
function Ask-AndClose { param([string]$Run, [string]$Zip, [string]$Switch)
    $mark = Get-LastRecord
    Send-Request "$Run $(Get-Status 'next number')" $Zip
    $seen = Wait-For { Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -like "* $Switch *" } } 200
    Start-Sleep 2
    Close-Window
    $goes = [bool](Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -like "* $Switch *" })
    Wait-Msiexec
    $script:now = Get-Starts $mark (Get-LastRecord)
    "msiexec $Switch seen: $seen, still going after the window closed: $goes; commands: $(Starts)"
}
# Lays out: $before is kept as the one before, $on is installed and kept.
function Lay-Out { param([string]$BeforeFile, [string]$OnFile)
    $p = Get-InstalledProduct
    if ($p) { Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/x', $p, '/qn', '/norestart' }
    Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/i', "`"$OnFile`"", '/qn', '/norestart'
    Initialize-OwnFolders
    $b = New-Build $BeforeFile '901' 'design/one-screen' ('0' * 40) ('0' * 64); $o = New-Build $OnFile '902' 'design/one-screen' ('0' * 40) ('0' * 64)
    $s = Read-State; Add-Kept $s $b; Add-Kept $s $o; $s.on = $o.product; $s.before = $b.product; $s.coming = ''; Write-State $s
    Write-Host "laid out: $(Show-State)"
    $script:A = $b.product; $script:B = $o.product
}
$a1 = New-Package $genuine 'a1' '0.90.1'
$b1 = New-Package $genuine 'b1' '0.90.2'

if ($Part -eq 'service') {
    # A service in the place of the real one: stopping it takes some seconds, then it writes the lock.
    Add-Type -OutputAssembly "$trap\svc.exe" -OutputType ConsoleApplication -ReferencedAssemblies System.ServiceProcess -TypeDefinition @'
using System; using System.IO; using System.ServiceProcess; using System.Threading; using Microsoft.Win32;
class S : ServiceBase {
  static void Log(string t) { File.AppendAllText(@"C:\trap\svc.txt", DateTime.Now.ToString("HH:mm:ss.fff ") + t + "\r\n"); }
  S() { ServiceName = "BladeControl.Runtime"; }
  protected override void OnStart(string[] a) { Log("started"); }
  protected override void OnStop() {
    string[] w = File.ReadAllText(@"C:\trap\stop.txt").Trim().Split(' '); int s = int.Parse(w[0]);
    Log("asked to stop, takes " + s); RequestAdditionalTime((s + 10) * 1000); Thread.Sleep(s * 1000);
    if (w[1] == "lock") RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(@"SOFTWARE\BladeControl.EmergencyLock", RegistryKeyPermissionCheck.Default, RegistryOptions.Volatile).Dispose();
    Log("stopped, " + w[1]); }
  static void Main() { ServiceBase.Run(new S()); } }
'@
    function Use-Service { param([string]$How)
        [IO.File]::WriteAllText("$trap\stop.txt", $How)
        Copy-Item "$trap\svc.exe" "$folder\Runtime\BladeControl.Service.exe" -Force
        Start-Service 'BladeControl.Runtime'; Write-Host "service: $(Get-ServiceText), $How"
    }
    function Drop-Lock { if (Test-EmergencyLock) { [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey('SOFTWARE\BladeControl.EmergencyLock') } }

    Step '1 the service itself writes the lock at the end of a stop of 12 seconds'
    Lay-Out $a1 $b1; Use-Service '12 lock'; Open-Window
    $line = Ask-Window 'back' ''
    Get-Content "$trap\svc.txt"
    Case 'lock written by the service during the removal' 'removed, no /i' "$line; $(Starts); $(Show-State)" ($line -like '*an emergency has locked fan control meanwhile*' -and (Starts) -eq '/x')
    $line = Ask-Window 'back' ''
    Case 'back again under it' 'refused, nothing started' "$line; [$(Starts)]" ($line -like '*locked by an emergency*' -and -not (Starts))
    Close-Window; Drop-Lock; Open-Window
    $line = Ask-Window 'back' ''
    Case 'back in a new window' 'the kept one is on' "$line; $(Show-State)" ((Get-InstalledProduct) -eq $A)

    Step '2 the same with a stop of 45 seconds, longer than the installer waits'
    Close-Window; Lay-Out $a1 $b1; Use-Service '45 lock'; Open-Window
    $line = Ask-Window 'back' ''
    Get-Content "$trap\svc.txt"
    Case 'lock written after 45 seconds' 'no /i' "$line; $(Starts); $(Show-State)" (-not ((Starts) -like '*/i*'))
    Start-Sleep 30; Get-Content "$trap\svc.txt"; Show-State
    Close-Window; Drop-Lock
    Get-Process svc, BladeControl.Service -ErrorAction SilentlyContinue | Stop-Process -Force
    $session = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager'
    (Get-Item $session).GetValue('PendingFileRenameOperations') | Where-Object { $_ -like '*BladeControl*' }
    Remove-ItemProperty $session PendingFileRenameOperations -ErrorAction SilentlyContinue

    Step '3 the window is closed while back removes'
    Start-Sleep 5; Lay-Out $a1 $b1; Use-Service '15 nothing'; Open-Window
    $did = Ask-AndClose 'back' '' '/x'
    Write-Host "$did; $(Show-State)"; Get-Content "$trap\svc.txt" -Tail 3
    Open-Window; Get-Content "$place\log\status.txt"
    $line = Ask-Window 'back' ''
    Case 'closed during the removal, then a new window and back' 'the one before is on' "$did; $line; $(Starts); $(Show-State)" ((Get-InstalledProduct) -eq $A)

    Step '4 the window is closed while back installs'
    $did = Ask-AndClose 'back' '' '/i'
    Write-Host "$did; $(Show-State)"
    Open-Window; Get-Content "$place\log\status.txt"
    Case 'closed during the second half, then a new window' 'one is on and it is kept as such' "$did; $(Show-State)" ((Get-InstalledProduct) -and (Read-State).on -eq (Get-InstalledProduct))
    $was = Get-InstalledProduct; $line = Ask-Window 'back' ''
    Case 'back after that' 'the other one' "$line; $(Show-State)" ((Get-InstalledProduct) -and (Get-InstalledProduct) -ne $was)

    Step '5 another installation runs (1618)'
    $made = $false; $mutex = New-Object Threading.Mutex $true, 'Global\_MSIExecute', ([ref]$made); Write-Host "held: $made"
    $was = Show-State; $line = Ask-Window 'back' ''
    Case '1618 at the removal' 'not removed, no use counted, the state as before' "$line; back: $(Get-Status 'back'); $(Show-State)" ($line -like '*1618*' -and (Show-State) -eq $was)
    if ($made) { $mutex.ReleaseMutex() }; $mutex.Dispose()

    Step '6 a kept build that never installs'
    Close-Window; Lay-Out (New-Package $genuine 'bad' '0.90.1' -Fails) $b1; Open-Window
    foreach ($n in 1..5) { $line = Ask-Window 'back' ''; Write-Host "back $n | $line | $(Starts) | uses: $(Get-Status 'back')" }
    Write-Host (Show-State)
    Close-Window
} else {
    function Ask-AndJump { param([string]$Run, [string]$Zip, [int]$Minutes, [int]$Wait)
        $count = @(Get-Lines).Count; $mark = Get-LastRecord
        Send-Request "$Run $(Get-Status 'next number')" $Zip
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ((Get-Status state) -notlike 'working*' -and $clock.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 10 }
        Start-Sleep -Milliseconds $Wait
        $real = [DateTime]::Now; $since = [Diagnostics.Stopwatch]::StartNew()
        Set-Date $real.AddMinutes($Minutes) | Out-Null
        Wait-For { @(Get-Lines).Count -gt $count } 400 | Out-Null
        $script:now = Get-Starts $mark (Get-LastRecord)
        Set-Date ($real + $since.Elapsed) | Out-Null
        Write-Host "clock put $Minutes minutes on at $($real.ToString('HH:mm:ss.fff')), new builds until $(Get-Status 'new builds until'), way back until $(Get-Status 'way back until')"
        @(Get-Lines)[-1]
    }
    Stop-Service vmictimesync, w32time -Force -ErrorAction SilentlyContinue
    Step '1 the time ends while the real window asks GitHub'
    Open-Window
    $line = Ask-Window $installed "$In\zips\$installed.zip"; Write-Host $line
    $line = Ask-AndJump $design "$In\zips\$design.zip" 70 300
    Case 'new build, 70 minutes pass during the checks of an opening of one hour' 'time over, nothing started' "$line; [$(Starts)]; $(Show-State)" ($line -like '*The time for new builds is over*' -and -not (Starts))

    Step '2 the window is closed while a genuine new build installs'
    $did = Ask-AndClose $design "$In\zips\$design.zip" '/i'
    Write-Host "$did; $(Show-State)"
    Open-Window; Get-Content "$place\log\status.txt"
    Case 'closed during a new build, then a new window' 'one is on and it is kept as such' "$did; $(Show-State)" ((Get-InstalledProduct) -and (Read-State).on -eq (Get-InstalledProduct))
    Close-Window

    Step '3 the time of the way back ends just after it was looked at'
    Lay-Out $a1 $b1; Open-Window
    $line = Ask-AndJump 'back' '' 125 100
    Case 'back, 125 minutes pass in an opening of one hour' 'time over, nothing started' "$line; [$(Starts)]; $(Show-State)" (-not (Starts))
    Close-Window
}
Step 'installs.txt'; Get-Lines
Write-Host "$cases cases, $($failed.Count) not as expected."; $failed
