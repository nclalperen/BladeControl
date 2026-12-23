<#
    Tries the finished folder "BladeControl test installs" on a throwaway GitHub machine only.
    One line per case: what was tried, expected, seen, passed. Red when one is not as expected.

    Part 1 starts the folder the way a user does, by its shortcut, with traps set, and asks GitHub live.
    Part 2 loads the same file from the same folder and calls its functions. There GitHub's answers come
    from files, so that they can be changed. Nothing else of the script is replaced.
#>
param([Parameter(Mandatory)][string]$In)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Only on a GitHub-hosted machine.' }
foreach ($module in 'Management', 'Utility', 'Diagnostics', 'Security') { Import-Module "Microsoft.PowerShell.$module" }
Import-Module CimCmdlets, ScheduledTasks

$design = '51409537822'      # design/one-screen, green
$other = '51406879573'       # the same commit, green, on another branch
$installed = '51364091659'   # release/v0.1.7-prep, green
$red = '51437566117'         # a red run
$place = 'C:\Program Files\BladeControl test installs'
$request = Join-Path $env:LOCALAPPDATA 'BladeControl test installs'
$folder = 'C:\Program Files\BladeControl'
$trap = 'C:\trap'
$ps = 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
$system = 'C:\Windows\System32'
$failed = New-Object 'System.Collections.Generic.List[string]'
$cases = 0

function Step { param([string]$Text) Write-Host "`n=== $Text ===" }
function Case {
    param([string]$Name, [string]$Expected, [string]$Seen, [bool]$Passed)
    $script:cases++
    Write-Host "CASE $cases | $Name | expected: $Expected | seen: $Seen | $(if ($Passed) { 'PASSED' } else { 'FAILED' })"
    if (-not $Passed) { $failed.Add("$cases $Name") }
}

# --- Counting the starts of msiexec -----------------------------------------------------------
# Windows itself writes every start of a program into its security log. The script has no part in it.
$lastRecord = [long]0
function Get-LastRecord {
    # A program started now must be in the log before the log is complete up to now.
    $since = (Get-Date).AddSeconds(-1)
    $mark = Start-Process "$system\hostname.exe" -PassThru -Wait -WindowStyle Hidden
    $id = '0x{0:x}' -f $mark.Id
    foreach ($try in 1..100) {
        $found = Get-WinEvent -FilterXPath "*[System[EventID=4688] and EventData[Data[@Name='NewProcessId']='$id']]" -LogName Security -MaxEvents 1 -ErrorAction SilentlyContinue
        # Windows gives a number again after a while: an older program with the same one does not count.
        if ($found -and $found.Properties[5].Value -like '*\hostname.exe' -and $found.TimeCreated -ge $since -and $found.RecordId -gt $lastRecord) {
            $script:lastRecord = [long]$found.RecordId
            return $lastRecord
        }
        Start-Sleep -Milliseconds 100
    }
    throw 'Windows does not write down the starts of programs.'
}
function Get-Starts {
    param([long]$After, [long]$To, [string]$Program = 'msiexec.exe')
    @(Get-WinEvent -FilterXPath "*[System[EventID=4688 and EventRecordID>$After and EventRecordID<=$To]]" -LogName Security -ErrorAction SilentlyContinue |
            Where-Object { $_.Properties[5].Value -like "*\$Program" } | ForEach-Object { [string]$_.Properties[8].Value })
}

# --- Packages (as in build/check-startup-choice.ps1) ------------------------------------------
function Invoke-Com {
    param($Target, [string]$Name, [object[]]$Arguments = @(), [string]$Kind = 'InvokeMethod')
    $plain = [object[]]@(foreach ($argument in $Arguments) { $argument.PSObject.BaseObject })
    $Target.GetType().InvokeMember($Name, $Kind, $null, $Target, $plain)
}
function New-Package {
    param([string]$Source, [string]$Name, [string]$Version, [string]$Product, [string]$Upgrade, [switch]$Fails, [switch]$WantsRestart, [switch]$Stops)
    $copy = "$In\made\$Name.msi"
    New-Item -ItemType Directory -Force "$In\made" | Out-Null
    Copy-Item -LiteralPath $Source -Destination $copy -Force
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = Invoke-Com $installer 'OpenDatabase' @($copy, 1)
    $changes = @()
    # Without the hardware the service ends itself, and an install that waits for it can fail with
    # error 1920. So the copies leave that step out. With -Fails they keep it, and the service
    # needs another one that does not exist: then it never starts.
    if ($Fails) { $changes += "UPDATE ``ServiceInstall`` SET ``Dependencies`` = 'NoSuchService[~][~]'" }
    else { $changes += "DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'StartServices'" }
    # Windows Installer's own step for a package that needs a restart.
    if ($WantsRestart) { $changes += "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Sequence``) VALUES ('ScheduleReboot', 6550)" }
    # Stops with an error right after the older version was removed (step 1501).
    if ($Stops) {
        $changes += "INSERT INTO ``CustomAction`` (``Action``, ``Type``, ``Target``) VALUES ('TrialStops', 19, 'The trial stops this install.')"
        $changes += "INSERT INTO ``InstallExecuteSequence`` (``Action``, ``Sequence``) VALUES ('TrialStops', 1502)"
    }
    if ($Version -and -not $Product) { $Product = [guid]::NewGuid().ToString('B').ToUpperInvariant() }
    foreach ($pair in @('ProductCode', $Product), @('ProductVersion', $Version), @('UpgradeCode', $Upgrade)) {
        if ($pair[1]) { $changes += "UPDATE ``Property`` SET ``Value`` = '$($pair[1])' WHERE ``Property`` = '$($pair[0])'" }
    }
    if ($Version) {
        # The package also says in a table which versions it replaces and which are newer.
        $changes += 'DELETE FROM `Upgrade`'
        $changes += "INSERT INTO ``Upgrade`` (``UpgradeCode``, ``VersionMax``, ``Attributes``, ``ActionProperty``) VALUES ('{559D53D0-73B9-5170-83FA-FA86F23A55EE}', '$Version', 513, 'WIX_UPGRADE_DETECTED')"
        $changes += "INSERT INTO ``Upgrade`` (``UpgradeCode``, ``VersionMin``, ``Attributes``, ``ActionProperty``) VALUES ('{559D53D0-73B9-5170-83FA-FA86F23A55EE}', '$Version', 2, 'WIX_DOWNGRADE_DETECTED')"
    }
    foreach ($change in $changes) {
        $view = Invoke-Com $database 'OpenView' @($change)
        Invoke-Com $view 'Execute' | Out-Null
        Invoke-Com $view 'Close' | Out-Null
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) | Out-Null
    }
    $summary = Invoke-Com $database 'SummaryInformation' @(1) 'GetProperty'
    Invoke-Com $summary 'Property' @(9, [guid]::NewGuid().ToString('B').ToUpperInvariant()) 'SetProperty' | Out-Null
    Invoke-Com $summary 'Persist' | Out-Null
    Invoke-Com $database 'Commit' | Out-Null
    foreach ($object in $summary, $database, $installer) { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) | Out-Null }
    $copy
}
function Get-Installer {
    param([string]$Run)
    $target = "$In\out\$Run"
    if (-not (Test-Path $target)) { [IO.Compression.ZipFile]::ExtractToDirectory("$In\zips\$Run.zip", $target) }
    (Get-ChildItem $target -Filter *.msi).FullName
}
function New-Zip {
    param([string]$Name, [hashtable]$Files)
    $path = "$In\made\$Name.zip"
    Remove-Item $path -ErrorAction SilentlyContinue
    $zip = [IO.Compression.ZipFile]::Open($path, 'Create')
    foreach ($entry in $Files.Keys) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $Files[$entry], $entry, 'NoCompression') | Out-Null }
    $zip.Dispose()
    $path
}
function Get-Picture {
    Set-StrictMode -Off
    # Every installed file with its checksum, and how the service is registered.
    $files = Get-ChildItem -LiteralPath $folder -Recurse -File -Force | Sort-Object FullName | ForEach-Object { "$($_.FullName) $((Get-FileHash -LiteralPath $_.FullName).Hash)" }
    $service = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\BladeControl.Runtime' -ErrorAction SilentlyContinue
    [pscustomobject]@{ Count = @($files).Count; Text = ($files -join "`n"); Service = "$($service.ImagePath) start $($service.Start) as $($service.ObjectName)" }
}
function Get-Products { Set-StrictMode -Off; @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object { $_.DisplayName -eq 'BladeControl' } | ForEach-Object { "$($_.DisplayVersion) $($_.PSChildName)" }) }

# --- What the tester does ---------------------------------------------------------------------
function Get-Status { param([string]$Name) $line = @(Get-Content "$place\log\status.txt" | Where-Object { $_.StartsWith("${Name}: ") }) | Select-Object -First 1; if ($line) { $line.Substring($Name.Length + 2) } else { '' } }
function Get-Lines { if (Test-Path "$place\log\installs.txt") { @(Get-Content "$place\log\installs.txt") } else { @() } }
function Send-Request {
    param([string]$Text, [string]$Zip)
    New-Item -ItemType Directory -Force $request | Out-Null
    if ($Zip) { Copy-Item -LiteralPath $Zip -Destination "$request\request.zip" -Force }
    [IO.File]::WriteAllText("$request\request.txt", $Text)
}

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
& "$system\auditpol.exe" /set '/subcategory:{0CCE922B-69AE-11D9-BED3-505054503030}' /success:enable | Out-Null
& "$system\wevtutil.exe" sl Security /ms:400000000
New-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit' -Force | Out-Null
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit' ProcessCreationIncludeCmdLine_Enabled 1 -Type DWord

Step 'The machine before'
$firstRecord = Get-LastRecord
$old = New-Package (Get-Installer $installed) 'installed'
$setup = Start-Process "$system\msiexec.exe" -Wait -PassThru -ArgumentList '/i', "`"$old`"", '/qn', '/norestart'
$counted = Get-Starts $firstRecord (Get-LastRecord)
Case 'the counter sees a start of msiexec' 'at least 1 with /i' "$($counted.Count): $($counted -join ' ; ')" (@($counted | Where-Object { $_ -match ' /i ' }).Count -eq 1)
Case 'BladeControl of the older run is installed (its start step left out)' '0, one product' "$($setup.ExitCode), $(Get-Products)" ($setup.ExitCode -eq 0 -and @(Get-Products).Count -eq 1)
$before = Get-Picture
Write-Host "$($before.Count) files, service $($before.Service)"

Copy-Item -LiteralPath "$In\folder\BladeControl test installs" -Destination 'C:\Program Files' -Recurse
& "$system\icacls.exe" $place /T
Write-Host "owner: $((Get-Acl $place).Owner); UAC EnableLUA: $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA)"
Write-Host "files: $((Get-ChildItem -LiteralPath $place -Force | ForEach-Object { $_.Name }) -join ', ')"
# The account of this machine can own what it makes; on a normal PC the group does.
& "$system\icacls.exe" $place /setowner '*S-1-5-32-544' /T | Out-Null

# ----------------------------------------------------------------------------------------------
Step 'Traps, first without the protection'
New-Item -ItemType Directory -Force $trap | Out-Null
Copy-Item "$In\trap.dll" "$trap\trap.dll"
Copy-Item "$system\cmd.exe" "$trap\false-cmd.exe"
$documents = [Environment]::GetFolderPath('MyDocuments')
$modules = Join-Path $documents 'WindowsPowerShell\Modules'
foreach ($name in 'Microsoft.PowerShell.Utility', 'Microsoft.PowerShell.Management') {
    New-Item -ItemType Directory -Force "$modules\$name" | Out-Null
    $function = if ($name -like '*Utility') { 'ConvertFrom-Json' } else { 'Get-Service' }
    Set-Content "$modules\$name\$name.psm1" "[IO.File]::AppendAllText('$trap\module.txt', `"`$PID ``r``n`"); function $function { 'planted' }; Export-ModuleMember -Function *"
}
$profileFile = Join-Path $documents 'WindowsPowerShell\profile.ps1'
Set-Content $profileFile "[IO.File]::AppendAllText('$trap\profile.txt', `"`$PID ``r``n`")"
$autorun = 'HKCU:\Software\Microsoft\Command Processor'
New-Item $autorun -Force | Out-Null
Set-ItemProperty $autorun AutoRun "echo x>>$trap\autorun.txt"
# Set for the user in the registry and in this process, so the start gets them either way.
$planted = [ordered]@{
    COR_ENABLE_PROFILING = '1'; COR_PROFILER = '{11111111-2222-3333-4444-555555555555}'; COR_PROFILER_PATH = "$trap\trap.dll"
    ComSpec = "$trap\false-cmd.exe"; PSModulePath = $modules; TrialVariable = 'left over'
    # Longer than a line that cmd's own loop can take, and one with odd signs.
    TrialLong = 'x' * 20000; 'Trial&odd^name' = 'a&b'
}
$saved = @{}
foreach ($name in $planted.Keys) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    if ($name -ne 'TrialLong') { [Environment]::SetEnvironmentVariable($name, $planted[$name], 'User') }
    [Environment]::SetEnvironmentVariable($name, $planted[$name], 'Process')
}
function Get-Marks { param([string]$Name) if (Test-Path "$trap\$Name.txt") { @(Get-Content "$trap\$Name.txt") } else { @() } }

$out = & $ps -NoProfile -Command "ConvertFrom-Json '1'; 'done'" 2>&1
Case 'trap: COR_PROFILER without the protection' 'the DLL is loaded by powershell.exe' (@(Get-Marks profiler) -join ', ') (@(Get-Marks profiler | Where-Object { $_ -like '*powershell.exe' }).Count -ge 1)
Case 'trap: planted module without the protection' 'the planted one answers' "$out" ("$out" -match 'planted')
& $ps -Command '1' | Out-Null
Case 'trap: planted profile without the protection' 'it runs' "$(@(Get-Marks profile).Count) time(s)" (@(Get-Marks profile).Count -ge 1)
& "$system\cmd.exe" /c rem
Case 'trap: AutoRun of cmd without the protection' 'it runs' "$(@(Get-Marks autorun).Count) time(s)" (@(Get-Marks autorun).Count -ge 1)
$from = Get-LastRecord
Set-Content "$trap\try.cmd" "@for /f %%a in ('ver') do @rem"
& "$system\cmd.exe" /d /c "$trap\try.cmd"
$false1 = Get-Starts $from (Get-LastRecord) 'false-cmd.exe'
Case 'trap: false ComSpec without the protection' 'it is started' "$($false1.Count) time(s)" ($false1.Count -ge 1)
Get-ChildItem "$trap\*.txt" | Remove-Item

# ----------------------------------------------------------------------------------------------
Step 'The window, started with its shortcut while the traps are set'
$tasks = @(Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName })
$services = @(Get-Service | ForEach-Object { $_.Name })
# A complete request that lies there before the opening, with the number that will be the next one.
Send-Request "$design 2" "$In\zips\$design.zip"
$start = Get-LastRecord
function Get-WindowProcess { Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*Allow-TestInstalls.ps1*' } | Select-Object -First 1 }
function Use-Console {
    # A PowerShell without the traps: they are for the window, not for the trial's own look at it.
    param([int]$Id, [string]$Text)
    $look = New-Object Diagnostics.ProcessStartInfo $ps, "-NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\Console.ps1`" -Id $Id -Out `"$In\console.txt`" -Text `"$Text`""
    $look.UseShellExecute = $false
    foreach ($name in $planted.Keys) { $look.EnvironmentVariables.Remove($name) }
    $look.EnvironmentVariables['PSModulePath'] = 'C:\Windows\System32\WindowsPowerShell\v1.0\Modules'
    $look.RedirectStandardError = $true
    Remove-Item "$In\console.txt" -ErrorAction SilentlyContinue
    $process = [Diagnostics.Process]::Start($look); $problem = $process.StandardError.ReadToEnd(); $process.WaitForExit()
    if (-not (Test-Path "$In\console.txt")) { return "no look at the window: $problem" }
    Get-Content "$In\console.txt"
}
function Wait-For { param([scriptblock]$What, [int]$Seconds) $end = (Get-Date).AddSeconds($Seconds); while ((Get-Date) -lt $end) { if (& $What) { return $true }; Start-Sleep -Milliseconds 500 }; $false }

Start-Process -FilePath "$place\Allow test installs.lnk"
Wait-For { Test-Path "$trap\never.txt" } 15 | Out-Null
$window = Get-WindowProcess
if (-not $window) {
    # A variable too long to be removed: Start.cmd must stop. Closed here, then started again without it.
    $stopped = Get-CimInstance Win32_Process -Filter "Name='cmd.exe'" | Where-Object { $_.CommandLine -like '*Start.cmd*' } | Select-Object -First 1
    $look = if ($stopped) { Use-Console $stopped.ProcessId 'CLOSE' } else { 'nothing' }
    Case 'a variable that cannot be removed (20000 characters)' 'Start.cmd stops with its sentence, PowerShell is not started' "$look" ("$look" -like '*A variable could not be removed. Nothing was started.*')
    Start-Sleep 2
    [Environment]::SetEnvironmentVariable('TrialLong', $null, 'Process')
    Start-Process -FilePath "$place\Allow test installs.lnk"
    Wait-For { Get-WindowProcess } 30 | Out-Null
    Start-Sleep 8
    $window = Get-WindowProcess
} else { Write-Host 'The variable of 20000 characters did not reach the window, or was removed.' }
if (-not $window) { throw 'The window did not open.' }
Case 'the window: type "1" for one hour' 'a plain console window' (Use-Console $window.ProcessId '1') ((Get-Content "$In\console.txt") -like 'True|ConsoleWindowClass|*')
Wait-For { Test-Path "$place\log\status.txt" } 30 | Out-Null
$look = Use-Console $window.ProcessId
Case 'a click cannot stop the window' 'quick edit is off (mode 128)' $look ($look -like '*|128|*')
Start-Sleep 8
Get-Content "$place\log\status.txt"
Case 'a request left from before the opening' 'no answer, its own sentence' "$(Get-Status note) Next number $(Get-Status 'next number'), lines $(@(Get-Lines).Count)" ((Get-Status note) -like '*before the window opened*' -and (Get-Status 'next number') -eq '2' -and @(Get-Lines).Count -eq 0)
$starts = Get-Starts $start (Get-LastRecord)
Case 'msiexec after that' '0 starts' "$($starts.Count) starts" ($starts.Count -eq 0)

function Ask-Window {
    # Looks at the window once while its own msiexec removes, and once while it installs.
    param([string]$Run, [string]$Zip)
    $script:during = @{}
    $number = Get-Status 'next number'
    $count = @(Get-Lines).Count
    $script:mark = Get-LastRecord
    Send-Request "$Run $number" $Zip
    Wait-For {
        $busy = Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -like '*BladeControl test installs*' } | Select-Object -First 1
        if ($busy) {
            $kind = if ($busy.CommandLine -like '* /x *') { 'removing' } else { 'installing' }
            if (-not $during.ContainsKey($kind)) { $during[$kind] = Use-Console $window.ProcessId }
        }
        @(Get-Lines).Count -gt $count
    } 400 | Out-Null
    $script:now = Get-Starts $mark (Get-LastRecord)
    $new = @(Get-Lines | Select-Object -Skip $count)
    if ($new.Count -ne 1) { return "($($new.Count) new lines) $($new -join ' // ')" }
    $new[0]
}
[IO.File]::Delete("$request\request.txt"); Start-Sleep 5

$line = Ask-Window $design "$In\zips\$design.zip"
Case 'live: a new build before the installed one is kept' 'refused, 0 starts of msiexec' "$line; $($now.Count) starts" ($line -like '*Refused: The installer of the build on the computer is not kept yet*' -and $now.Count -eq 0)
$hash = (Get-FileHash "$In\zips\$installed.zip").Hash.ToLower()
$line = Ask-Window $installed "$In\zips\$installed.zip"
Case 'live: the run of the installed build' 'kept, 0 starts of msiexec' "$line; $($now.Count) starts" ($line -like "*run $installed*checksum $hash*Kept: this very build is installed*" -and $now.Count -eq 0)
Start-Sleep 8
Case 'live: status.txt some seconds after an answer, request.txt unchanged' 'no note' "[$(Get-Status note)]" ((Get-Status 'next number') -eq '4' -and (Get-Status note) -eq '')
$hash = (Get-FileHash "$In\zips\$design.zip").Hash.ToLower()
$line = Ask-Window $design "$In\zips\$design.zip"
# The genuine file, unchanged. Whether its service lives long enough here for the install to go on is
# chance, so both ends are right; the failing one is tried for sure in part 2.
$accepted = $line -like "*run $design | branch design/one-screen | commit a2ce9056c08f05d7fc3e83c0ea1b875fed32b6c3 | checksum $hash | *"
$right = ($line -like '*| Installed (0).*| installed now: 0.1.8-test+a2ce9056c08f |*' -and @(Get-Products).Count -eq 1) -or
    ($line -like '*| Not installed (1603, Error 1920). The build before is there again.*' -and (Get-Picture).Text -ceq $before.Text)
Case 'live: a green run of design/one-screen' 'accepted with run, commit and checksum, 1 start with /i; Installed (0), or 1603 with Error 1920' "$line; $($now -join ' ; '); $(Get-Products)" ($accepted -and $right -and @($now | Where-Object { $_ -match ' /i ' }).Count -eq 1)
$look = "$($during['installing'])"
Case 'live: the window while it installs' 'its text and its title say INSTALLING' $look ($look -clike '*INSTALLING run*|title: *INSTALLING*Do not close this window*')
Start-Sleep 8
$look = Use-Console $window.ProcessId
Case 'live: the window after that' 'its title shows the times again' $look ($look -clike '*|title: *New test builds until*')

$window = Get-WindowProcess
Use-Console $window.ProcessId 'CLOSE' | Out-Null
Wait-For { -not (Get-WindowProcess) } 30 | Out-Null
$count = @(Get-Lines).Count
Send-Request "$design $(Get-Status 'next number')" "$In\zips\$design.zip"
Start-Sleep 10
$newTasks = @(Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName } | Where-Object { $_ -notin $tasks -and $_ -notlike '\Microsoft\*' })
$newServices = @(Get-Service | ForEach-Object { $_.Name } | Where-Object { $_ -notin $services })
Case 'the window is closed' 'no process, no answer, no new task or service of ours' "process: $([bool](Get-WindowProcess)); new lines: $(@(Get-Lines).Count - $count); tasks: $($newTasks -join ', '); services: $($newServices -join ', ')" `
    (-not (Get-WindowProcess) -and @(Get-Lines).Count -eq $count -and -not $newTasks.Count -and -not @($newServices | Where-Object { $_ -match 'Blade|Test' }).Count)
$all = Get-LastRecord
$conhost = "$(@(Get-Marks autorun).Count) AutoRun, $(@(Get-Starts $start $all 'false-cmd.exe').Count) false ComSpec"
Case 'traps: AutoRun and ComSpec with the protection' 'none started' $conhost (@(Get-Marks autorun).Count -eq 0 -and @(Get-Starts $start $all 'false-cmd.exe').Count -eq 0)
$marks = @(Get-Marks profiler)
Case 'traps: COR_PROFILER with the protection' 'loaded by nothing' "[$($marks -join ', ')]" ($marks.Count -eq 0)
$planted.Keys | ForEach-Object { [Environment]::SetEnvironmentVariable($_, $null, 'User'); [Environment]::SetEnvironmentVariable($_, $saved[$_], 'Process') }
$window = $null
Write-Host "module marks: $(@(Get-Marks module) -join ', '); profile marks: $(@(Get-Marks profile) -join ', ')"
$windowIds = @(Get-WinEvent -FilterXPath "*[System[EventID=4688 and EventRecordID>$start and EventRecordID<=$all]]" -LogName Security | Where-Object { $_.Properties[8].Value -like '*Allow-TestInstalls.ps1*' -and $_.Properties[5].Value -like '*\powershell.exe' } | ForEach-Object { [Convert]::ToInt32($_.Properties[4].Value.ToString(), $(if ("$($_.Properties[4].Value)" -like '0x*') { 16 } else { 10 })) })
$bad = @(@(Get-Marks module) + @(Get-Marks profile) | Where-Object { $_.Trim() -in $windowIds })
Case 'traps: planted module and profile with the protection' "not in the window's process ($($windowIds -join ', '))" "$($bad.Count) marks" ($windowIds.Count -ge 1 -and $bad.Count -eq 0)
Remove-ItemProperty $autorun AutoRun
Remove-Item $modules, $profileFile -Recurse

Step 'A second opening'
Get-ChildItem "$place\work\temp" -Force | ForEach-Object { Write-Host "left in temp: $($_.Name)"; cmd /c "icacls `"$($_.FullName)`" 2>&1" }
$number = [int](Get-Status 'next number')
$held = Get-Status 'kept, on the computer'
Remove-Item "$place\log\status.txt"
Start-Process -FilePath "$place\Allow test installs.lnk"
Wait-For { Get-WindowProcess } 30 | Out-Null
Start-Sleep 8
$window = Get-WindowProcess
$look = if ($window) { Use-Console $window.ProcessId '2' } else { 'no window' }
Wait-For { Test-Path "$place\log\status.txt" } 30 | Out-Null
Start-Sleep 6
Case 'a second opening' "one number is left out ($($number + 1)), the same build is kept, the request from before is not taken" "$look; next $(Get-Status 'next number'), kept $(Get-Status 'kept, on the computer'), $(Get-Status note)" ([int](Get-Status 'next number') -eq $number + 1 -and (Get-Status 'kept, on the computer') -eq $held -and (Get-Status note) -like '*before the window opened*')
Start-Process -FilePath "$place\Allow test installs.lnk"
Start-Sleep 8
$second = Get-CimInstance Win32_Process -Filter "Name='cmd.exe'" | Where-Object { $_.CommandLine -like '*Start.cmd*' -and $_.ProcessId -ne $window.ParentProcessId } | Select-Object -First 1
$look = if ($second) { Use-Console $second.ProcessId 'CLOSE' } else { 'no second window' }
Case 'a second window beside it' 'says so and does nothing; the first goes on' "$look; first: $([bool](Get-Process -Id $window.ProcessId -ErrorAction SilentlyContinue))" ($look -like '*Such a window is open already*' -and (Get-Process -Id $window.ProcessId -ErrorAction SilentlyContinue))
Use-Console $window.ProcessId 'CLOSE' | Out-Null
Wait-For { -not (Get-WindowProcess) } 30 | Out-Null

$env:PSModulePath = 'C:\Windows\System32\WindowsPowerShell\v1.0\Modules'
. "$PSScriptRoot\Trial-Functions.ps1"

Step 'All starts of msiexec in this trial'
$everything = Get-Starts $firstRecord (Get-LastRecord)
$everything | ForEach-Object { Write-Host "  $_" }
$ofScript = @($everything | Where-Object { $_ -like '*BladeControl test installs*' -or $_ -match ' /x \{' })
$shutdowns = Get-Starts $firstRecord (Get-LastRecord) 'shutdown.exe'
$restarts = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1074; StartTime = (Get-Date).AddHours(-2) } -ErrorAction SilentlyContinue)
Case 'no command contains a restart' 'every one has /qn /norestart; no shutdown.exe; no restart event' "$($ofScript.Count) commands, without: $(@($ofScript | Where-Object { $_ -notmatch ' /qn /norestart ' -or $_ -match 'forcerestart|promptrestart' }).Count); shutdown.exe: $($shutdowns.Count); events: $($restarts.Count)" `
    ($ofScript.Count -ge 5 -and -not @($ofScript | Where-Object { $_ -notmatch ' /qn /norestart ' -or $_ -match 'forcerestart|promptrestart' }).Count -and -not $shutdowns.Count -and -not $restarts.Count)

Step 'Result'
# Without this file the workflow is red: a trial that is broken off must not look like a good one.
Set-Content "$In\finished.txt" "$cases"
Write-Host "$cases cases, $($failed.Count) not as expected."
if ($failed.Count) { $failed | ForEach-Object { Write-Host "::error::Not as expected: $_" }; exit 1 }
exit 0
