# Tests of fan-run.ps1 against a made-up service. They never touch BladeControl's pipe or a device: every run gets a pipe
# named BladeControl.Tests.<guid>, and hooks that replace keys, yes, charger and the long waits. The reader is made up too.
# Each case starts the real script as its own hidden process; the made-up service is a runspace in here.
# A comment "Rule:" names a place where the result differs on purpose from the older scripts this one replaces.
param([string]$Only = '', [int]$AtOnce = 4, [string]$Folder,
    [string]$StopFile)   # when this file appears, no further case begins and the tests end as wrong
$ErrorActionPreference = 'Stop'
$leastCases = 420
$engine = Join-Path $PSScriptRoot 'fan-run.ps1'
$testBuild = '0.2.0-test+made.up'
if (-not $Folder) { $Folder = Join-Path ([IO.Path]::GetTempPath()) 'fan-run-tests' }
$Folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Folder)
$runFolder = Join-Path $Folder (Get-Date -Format 'yyyyMMdd-HHmmss'); $null = New-Item -ItemType Directory -Force -Path $runFolder
$script:count = 0; $script:bad = 0; $script:begun = @()
function Write-Result([string]$Name, $Wrong, $Seconds) {
    $script:count++; if ($Wrong) { $script:bad++ }
    '{0} {1}{2}{3}' -f $(if ($Wrong) { 'WRONG' } else { 'ok   ' }), $(if ($null -ne $Seconds) { '{0:000}s ' -f $Seconds }), $Name, $(if ($Wrong) { " -- $($Wrong -join '; ')" }) | Out-Host
}
function Test-That([string]$TestName, [scriptblock]$Test) {   # Test returns what is wrong
    if ($TestName -match $Only) { Write-Result $TestName @(try { & $Test } catch { $_.Exception.Message }) }
}

# ---------- Without a process: numbers, lists, owner, files ----------

$errors = $null; $tokens = $null
$tree = [Management.Automation.Language.Parser]::ParseFile($engine, [ref]$tokens, [ref]$errors)
function Get-Definition([string]$Name) { $tree.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $Name }, $true).Extent.Text }
$numbers = $tree.Find({ param($n) $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$script:T' }, $true).Right.Extent.Text
$script:T = & ([scriptblock]::Create($numbers))
. ([scriptblock]::Create((Get-Definition 'Get-ModeText'))); . ([scriptblock]::Create((Get-Definition 'Read-List'))); . ([scriptblock]::Create((Get-Definition 'Test-OwnerSid')))

$wantedNumbers = 'RpmMin 2000, RpmMax 5000, RpmStep 100, RpmWeak 3500, PartMin 10, WeakMax 120, WeakPointMax 150, PointMax 300, ModeChangesMax 2, RunMax 2700, BesidesUsual 135, BesidesLongest 510, ' +
    'Settle 20, Calm 60, CalmCpu 85, CalmGpu 60, CalmHalfBelow 75, CalmCount 20, CalmMax 300, CalmGap 4, CalmLook 0.8, CalmOld 45, ' +
    'Gpu 70, WeakCpuOnce 90, WeakCpuThrice 85, CpuThrice 95, Thrice 3, CpuAsleep 90, Twice 2, CpuWarm 90, Warm 10, ' +
    'Fresh 3, FreshAtStart 5, Answer 3, Stall 5, OtherMode 12, WeakClock 130, LookFixed 1, LookDynamic 0.5, ChangeWait 60, ' +
    'Ask 3, AskShort 2, AskAgain 1, Order 8, StartOrder 15, NextPhase 10, StopEvery 2, Again 1, StuckLooks 3, Proofs 2, ' +
    'GuardStart 20, GuardMore 90, GuardMoreForModes 60, GuardEnd 5, Readings 3, EventBatch 16, EventRequests 200, EventAnswer 10, EventPause 0.1'
Test-That 'numbers: every number of the script is the one written here, none is missing, none is new' {
    $is = $script:T.Keys | ForEach-Object { "$_ $(([double]$script:T[$_]).ToString([Globalization.CultureInfo]::InvariantCulture))" }
    Compare-Object ($wantedNumbers -split ', ') $is | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }
}
# Every list of this repository: its points, the seconds of its guards, and the orders the made-up service has to see.
$M = 'Custom Medium/Low'; $ml = 'Custom (CPU Medium, GPU Low)'; $f = { param($rpm) "Fixed $rpm/$rpm" }
$sets = [ordered]@{
    'short-look' = 'Balanced: F5000 75 [165]', "Balanced, Fixed 5000/5000, Auto, $M"
    'session-dynamic' = 'Balanced: Dynamic 120, mode Silent 30, mode Balanced 150 [450]', "Balanced, Start, Silent, Balanced, Stop, $M"
    'session-fixed' = 'Balanced: F3500 60, mode Silent 10, mode Balanced 10 [230]', "Balanced, Fixed 3500/3500, Silent, Balanced, Auto, $M"
    'long-look-a' = 'Balanced: F2000 120 [210]', "Balanced, Fixed 2000/2000, Auto, $M"
    'long-look-b' = 'Balanced: F2000 120, F5000 30 [240]', "Balanced, Fixed 2000/2000, Fixed 5000/5000, Auto, $M"
    'long-look-c' = "${ml}: F2000 120 [210]", 'Fixed 2000/2000, Auto'
    'curves-a' = ((3000, 4500, 2500, 3500, 4000 | ForEach-Object { "${ml}: F$_ 90 [180]" }) -join '; '), ((3000, 4500, 2500, 3500, 4000 | ForEach-Object { "Fixed $_/$_, Auto" }) -join ', ')
    'curves-b' = 'Balanced: F2000 70, F5000 10 [170]; Balanced: F2000 70, F5000 20 [180]; Balanced: F2000 70, F5000 45 [205]; Balanced: F2000 70, F5000 60 [220]; Balanced: F3000 70, F5000 20 [180]',
        "Balanced, $('Fixed 2000/2000, Fixed 5000/5000, Auto, ' * 4)Fixed 3000/3000, Fixed 5000/5000, Auto, $M"
    'curves-c' = "${ml}: F2000 70, F5000 20 [180]", 'Fixed 2000/2000, Fixed 5000/5000, Auto'
    'curves-d' = 'Balanced: F5000 90, F2000 20 [200]; Balanced: F5000 90, F2000 60 [240]', "Balanced, Fixed 5000/5000, Fixed 2000/2000, Auto, Fixed 5000/5000, Fixed 2000/2000, Auto, $M"
    'curves-e' = 'Silent: F2000 90 [180]', "Silent, Fixed 2000/2000, Auto, $M"
    'curves-f' = (('Medium, GPU Medium', 'Medium, GPU High', 'Low, GPU Low', 'High, GPU Low' | ForEach-Object { "Custom (CPU $_): F2000 90 [180]" }) -join '; '),
        "$(('Medium/Medium', 'Medium/High', 'Low/Low', 'High/Low' | ForEach-Object { "Custom $_, Fixed 2000/2000, Auto" }) -join ', '), $M"
}
function Get-Points([string]$Text) { (@(Read-List $Text) | ForEach-Object { "$(Get-ModeText $_.Mode): $(($_.Parts | ForEach-Object { "$($_.Text -replace 'Fixed (\d+) RPM', 'F$1') $($_.Seconds)" }) -join ', ') [$($_.Guard)]" }) -join '; ' }
Test-That 'lists: exactly these files' { Compare-Object @($sets.Keys) @((Get-ChildItem "$PSScriptRoot\lists").BaseName) | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" } }
foreach ($name in $sets.Keys) {
    Test-That "lists: $name has its points, seconds and guard times" {
        $text = [IO.File]::ReadAllText("$PSScriptRoot\lists\$name.txt"); $is = Get-Points $text
        if ($is -cne $sets[$name][0]) { $is }
        if ($text -notmatch '^# [^\n]+\?[^\n]*\n# About \d+ minutes\.\n[^#]') { 'the two comment lines: the question, and how long it takes' }
        $s = @(Read-List $text); $minutes = [math]::Ceiling((($s | Measure-Object Seconds -Sum).Sum + 135 * $s.Count) / 60)
        if ($text -notmatch "About $minutes minutes") { "it takes $minutes minutes" }
    }
}
$good = [ordered]@{
    'mode Balanced|fixed 2000 for 120' = 'Balanced: F2000 120 [210]'
    "mode Balanced`r`nfixed 2000 for 120   # words`r`n`r`n   " = 'Balanced: F2000 120 [210]'
    "`tmode   Custom  High`tHigh | fixed 3500 for 10 " = 'Custom (CPU High, GPU High): F3500 10 [100]'
    'mode Silent|fixed 5000 for 300' = 'Silent: F5000 300 [390]'
    'mode Silent|dynamic for 300' = 'Silent: Dynamic 300 [390]'
    'mode Balanced|dynamic for 280 then mode Silent for 10 then mode Balanced for 10' = 'Balanced: Dynamic 280, mode Silent 10, mode Balanced 10 [450]'
    'mode Balanced|fixed 3400 for 120 then 3500 for 30' = 'Balanced: F3400 120, F3500 30 [240]'
    'mode Balanced|fixed 2000 for 20 then 3500 for 60 then mode Silent for 10' = 'Balanced: F2000 20, F3500 60, mode Silent 10 [240]'
    'mode Custom Low Low|fixed 3500 for 20 then mode Silent for 10' = 'Custom (CPU Low, GPU Low): F3500 20, mode Silent 10 [180]'
}
foreach ($text in $good.Keys) { Test-That "list accepted: $($text -replace '\s+', ' ')" { $is = Get-Points ($text -replace '\|', "`n"); if ($is -cne $good[$text]) { $is } } }
$notALine = 'not one of the three'; $onlyMode = 'mode Balanced|'
$refused = [ordered]@{
    '' = 'no line with'; '# only words' = 'no line with'; 'mode Balanced' = 'no line with'; 'fixed 3500 for 60' = 'no mode above'
    'mode Boost|fixed 3500 for 60' = $notALine; 'mode Custom Boost Low|fixed 3500 for 60' = $notALine; 'mode Custom Medium|fixed 3500 for 60' = $notALine; 'mode balanced|fixed 3500 for 60' = $notALine
    ($onlyMode + 'fixed 3500') = $notALine; ($onlyMode + 'fixed 3500 for 60.5') = $notALine; ($onlyMode + 'fixed 3500 for -60') = $notALine; ($onlyMode + 'fixed 3500 for 60 then') = $notALine
    ($onlyMode + 'fixed 3500 4000 for 60') = $notALine; ($onlyMode + 'fixed 3500 for 60; Get-Date') = $notALine; ($onlyMode + 'auto for 60') = $notALine; ($onlyMode + 'fixed 3500 for 60 then mode Custom for 10') = $notALine
    ($onlyMode + 'fixed 3500 for 60 then mode Silent for 10 then 4000 for 10') = $notALine; ($onlyMode + 'dynamic for 60 then 3500 for 60') = $notALine; ($onlyMode + "fixed $([char]0x0663)500 for 60") = $notALine
    ($onlyMode + 'fixed 1900 for 60') = 'speed has to be'; ($onlyMode + 'fixed 5100 for 60') = 'speed has to be'; ($onlyMode + 'fixed 3550 for 60') = 'speed has to be'; ($onlyMode + 'fixed 3500 for 60 then 0 for 60') = 'speed has to be'
    ($onlyMode + 'fixed 3500 for 9') = '10 seconds or more'; ($onlyMode + 'dynamic for 60 then mode Silent for 9') = '10 seconds or more'
    ($onlyMode + 'fixed 3500 for 301') = 'longer than 300'; ($onlyMode + 'dynamic for 200 then mode Silent for 101') = 'longer than 300'
    ($onlyMode + 'fixed 3400 for 121') = 'more than 120 seconds are below'; ($onlyMode + 'fixed 2000 for 61 then 5000 for 10 then 3400 for 60') = 'more than 120 seconds are below'
    ($onlyMode + 'fixed 2000 for 120 then 5000 for 31') = 'may last 150 seconds in all'; ($onlyMode + 'fixed 5000 for 141 then 2000 for 10') = 'may last 150 seconds in all'
    ($onlyMode + 'fixed 2000 for 20 then 3500 for 61 then mode Silent for 10') = 'may last 90 seconds in all'
    ($onlyMode + 'dynamic for 60 then mode Silent for 10 then mode Balanced for 10 then mode Silent for 10') = 'more than 2 times'
    'mode Custom Medium Low|dynamic for 60' = 'Dynamic is only for'; ($onlyMode + 'fixed 3400 for 20 then mode Silent for 10') = 'mode is changed below'
    ('mode Balanced' + '|fixed 5000 for 300' * 7) = 'longer than 45 minutes'
}
foreach ($text in $refused.Keys) {
    Test-That "list refused: $(if ($text) { $text -replace '[^ -~]', '?' } else { 'empty' })" {
        $said = try { Get-Points ($text -replace '\|', "`n") } catch { "refused: $($_.Exception.Message)" }
        if ($said -notmatch "^refused: .*$($refused[$text]).*Nothing was sent") { $said }
    }
}
Test-That 'owner of the pipe: LocalSystem and Administrators, nobody else' {
    $script:IsTest = $false; $sid = [Security.Principal.SecurityIdentifier]
    $is = foreach ($who in 'S-1-5-18', 'S-1-5-32-544', 'S-1-5-32-545', 'S-1-5-21-1-2-3-1001', 'S-1-1-0') { Test-OwnerSid (New-Object $sid $who) }
    $is += (Test-OwnerSid $null), (Test-OwnerSid ([Security.Principal.WindowsIdentity]::GetCurrent().User))
    if ("$is" -cne 'True True False False False False False') { "$is" }
}
Test-That 'the normal folder: in the documents, with the name of the list and the time' {
    . ([scriptblock]::Create((Get-Definition 'Get-DefaultFolder'))); $time = ' \d{4}-\d\d-\d\d \d\d-\d\d-\d\d$'; $start = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'BladeControl fan runs\'
    foreach ($pair in ('lists\short-look.txt', 'short-look'), ('', 'no list')) { $is = Get-DefaultFolder $pair[0]; if ($is -cnotmatch ('^' + [regex]::Escape($start + $pair[1]) + $time)) { $is } }
}
Test-That 'the script can be read by Windows PowerShell, and names the real pipe and the pipe class once each' {
    $errors | ForEach-Object { $_.Message }
    foreach ($name in 'BladeControl.Runtime.v1', 'IO.Pipes.NamedPipeClientStream') {
        $found = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.StringConstantExpressionAst] -and $n.Value -match [regex]::Escape($name) }, $true)).Count
        if ($found -ne 1) { "$name stands there $found times" }
    }
    # No case can start it without -OutFolder, because it would write into the real documents.
    if (@($tree.FindAll({ param($n) $n -is [Management.Automation.Language.IfStatementAst] -and $n.Extent.Text -ceq 'if (-not $OutFolder) { $OutFolder = Get-DefaultFolder $List }' }, $true)).Count -ne 1) { 'the normal folder is not used' }
    if ($tree.Extent.Text -match 'Invoke-Expression|DownloadString|Net\.WebClient|Invoke-WebRequest') { 'it loads or runs something else' }
}
Test-That 'the files are fit for everybody: no personal folder, device, address or strange sign' {
    $patterns = [ordered]@{ 'a personal folder' = '[A-Za-z]:[\\/]+' + 'Users'; 'a device path' = '\\\\\?' + '\\'; 'a device name' = '(?i)hid' + '#|vi' + 'd_|pi' + 'd_[0-9a-f]'
        'an e-mail address' = '[\w.+-]+@' + '[\w-]+\.[a-z]{2,}'; 'a sign that is not plain ASCII' = '[^\x09\x0A\x20-\x7E]' }
    foreach ($file in Get-ChildItem $PSScriptRoot -Recurse -File -Force) {
        $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($file.FullName))
        foreach ($name in $patterns.Keys) { if ($text -cmatch $patterns[$name]) { "$($file.Name) holds ${name}: $($matches[0] -replace '[^ -~]', '?')" } }
    }
}

# ---------- The made-up service: one request at a time, like the real one ----------
$service = {
    param($S)
    function Test-On { $S.Watching -or $S.State -in 'Starting', 'Running' }
    function Get-Metric($v) { @{ Value = $v; IsValid = ($null -ne $v); HasValue = ($null -ne $v) } }
    function Get-Sample {
        if (-not $S.StampStands) { $S.Tick++ }
        @{ Timestamp = "2026-01-01T00:00:$($S.Tick)+00:00"; CpuPackageTemperatureCelsius = (Get-Metric $S.Cpu); GpuTemperatureCelsius = (Get-Metric $S.Gpu) }
    }
    function Get-Status {
        $on = Test-On; $dog = if ($S.Dog) { $S.Dog } else { $S.Mode }
        $d = @{ State = $S.State; SessionId = $S.Session; StartTimestamp = $S.Start; RuntimeBuild = $S.Build; PerformanceApplyCount = $S.Count; StopWouldHandOver = $S.HandOver; TotalEventCount = $S.Total
            LastFailureReason = $S.Failure; CpuLimits = $S.Limits; CurrentEffectiveFanTargetRpm = $S.Target; LatestAuthoritativeTelemetry = $null; TelemetryHealth = $null
            FixedProtection = @{ IsWatching = $S.Watching; ChosenFan1Rpm = $S.Rpm; ChosenFan2Rpm = $(if ($S.Rpm2) { $S.Rpm2 } else { $S.Rpm }); RaisedToRpm = $S.Raised; RaisedBecause = $(if ($S.Raised) { 'CPU' }); EndedBecause = $S.EndedBecause }
            PerformanceChange = $(if ($on -and $S.Allows) { @{ Verdict = $S.Allows } }); LastRazerWatchdogState = @{ Zone1PerformanceMode = $dog; Zone2PerformanceMode = $(if ($S.Dog2) { $S.Dog2 } else { $dog }) }
            CapturedOriginalPerformanceState = $(if ($S.Watching) { @{ CpuLevel = $S.AtStart[0]; GpuLevel = $S.AtStart[1] } }) }
        if ($S.EmergencyField) { $d.EmergencyStatus = $S.Emergency }
        # The first look after the start of Dynamic shows no temperature yet, as the real one.
        if ($S.Watching -or ($on -and $S.Looks -gt 1)) { $d.LatestAuthoritativeTelemetry = Get-Sample; $d.TelemetryHealth = @{ Kind = $(if ($S.Cpu -ge 90) { 'Critical' } else { $S.Health }) } }
        $d
    }
    function Stop-All {
        $S.Watching = $false; $S.Rpm = $null; $S.Rpm2 = $null; $S.Raised = $null; $S.HandOver = $false; $S.Target = $null; if ($S.State -ne 'EmergencyHandoff') { $S.State = 'Stopped' }
        $S.Fan = if ($S.KeepsManual) { 'Manual' } else { 'Auto' }
    }
    function Start-Session($Id, $When) { $S.State = 'Running'; $S.Session = $Id; $S.Start = $When.ToString('o'); $S.HandOver = $true; $S.Fan = 'Manual'; $S.Target = 3200 }
    function Set-Foreign($Rpm) { $S.Watching = $true; $S.Rpm = $Rpm; $S.HandOver = $true; $S.Fan = 'Manual' }
    # Exactly these lines, nothing else, may come as an order.
    $levels = '"CpuLevel":"(Low|Medium|High|Boost)","GpuLevel":"(Low|Medium|High)"'
    $payloads = @{ ApplyFanProfile = '\{"Mode":"(Auto","Fan1Rpm":null,"Fan2Rpm":null|Fixed","Fan1Rpm":(\d{4}),"Fan2Rpm":\2)\}'; StopThermalControl = 'null'; StartThermalControl = '\{"Curve":"default"\}'
        ApplyPerformanceProfile = '\{"Mode":"((Balanced|Silent)","CpuLevel":null,"GpuLevel":null|Custom",' + $levels + ')\}'; GetRuntimeEvents = '\{"AfterSequence":\d+,"MaximumEvents":16\}' }
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $do = [scriptblock]::Create($S.Do)
    while (-not $S.End) {
        if ($S.Away -gt 0) { Start-Sleep -Milliseconds $S.Away; $S.Away = 0 }
        $pipe = New-Object IO.Pipes.NamedPipeServerStream($S.Pipe, 'InOut', 1, 'Byte', 'Asynchronous', 65536, 65536)
        try {
            $wait = $pipe.WaitForConnectionAsync()
            while (-not $wait.Wait(100)) { if ($S.End) { return } }
            $S.Connections++
            $reader = New-Object IO.StreamReader($pipe); $line = $reader.ReadLine()
            if (-not $line) { continue }
            $q = $line | ConvertFrom-Json; $op = $q.Operation; $p = $q.Payload
            $form = if ($payloads.Contains($op)) { $payloads[$op] } else { 'null' }
            if ($line -cnotmatch ('^\{"Version":1,"RequestId":"[0-9a-f-]{36}","Operation":"\w+","Payload":' + $form + '\}$')) { $null = $S.Faults.Add("strange line: $line") }
            if ($op -eq 'GetRuntimeStatus' -and (Test-On)) { $S.Looks++; $S.OnLooks++ }
            if ($op -eq 'GetRuntimeStatus' -and $S.Killed) { $S.GuardLooks++ }
            $S.Error = $null; $S.Outcome = 'Applied'; $S.Silent = 0; $S.Slow = 0; $S.FanSays = $null; $S.OddAnswer = ''
            $what = switch ($op) {
                'ApplyFanProfile' { if ($p.Mode -eq 'Auto') { 'Auto' } else { "$($p.Mode) $($p.Fan1Rpm)/$($p.Fan2Rpm)" } }
                'ApplyPerformanceProfile' { ("$($p.Mode) $($p.CpuLevel)/$($p.GpuLevel)" -replace ' /$', '') }
                'StopThermalControl' { 'Stop' }
                'StartThermalControl' { 'Start' }
                default { $op }
            }
            $isOrder = $op -in 'ApplyFanProfile', 'ApplyPerformanceProfile', 'StopThermalControl', 'StartThermalControl'
            $null = $S.All.Add($what)
            if ($isOrder) { $null = $S.Orders.Add($what); $S.Total++; if ($what -like 'Fixed*' -or $what -eq 'Start') { $S.Presses++; $S.OnLooks = 0 } }
            if ($op -eq 'GetRuntimeStatus' -and (Test-On)) { $S.Total++ }
            . $do                                     # the case may change the state or refuse here
            $on = Test-On
            if ($op -eq 'ApplyFanProfile' -and $S.State -ne 'Stopped') { $S.Error = "rejected while $($S.State)" }
            if ($what -eq 'Start' -and $on) { $S.Error = 'Thermal control is already running.' }
            if ($op -eq 'ApplyPerformanceProfile' -and $S.State -in 'Starting', 'Faulted', 'EmergencyHandoff') { $S.Error = "rejected while $($S.State)" }
            if ($S.State -eq 'Faulted' -and $op -eq 'GetFanState') { $S.Error = 'rejected while Faulted' }
            if (-not $S.Error -and $S.Outcome -eq 'Applied') {
                if ($op -eq 'ApplyPerformanceProfile') { $S.Mode = $p.Mode; if ($p.CpuLevel) { $S.CpuLevel = $p.CpuLevel; $S.GpuLevel = $p.GpuLevel } }
                elseif ($what -eq 'Auto') { $S.KeepsManual = $false; Stop-All; $S.EndedBecause = $null }
                elseif ($what -eq 'Stop') { Stop-All }
                elseif ($what -eq 'Start') { Start-Session ([guid]::NewGuid().ToString()) ([DateTime]::UtcNow) }
                elseif ($op -eq 'ApplyFanProfile') { Set-Foreign $p.Fan1Rpm; $S.AtStart = $S.CpuLevel, $S.GpuLevel }
            }
            if ($op -eq 'ApplyPerformanceProfile' -and -not $S.Error -and $S.Outcome -ne 'Refused') { $S.Count++ }   # also for one that fails
            $fans = if ($S.FanSays) { $S.FanSays } else { $S.Fan }
            $modes = @{ Zone1PerformanceMode = $S.Mode; Zone2PerformanceMode = $(if ($S.OddZone) { $S.OddZone } else { $S.Mode }); Zone1FanMode = 'Auto'; Zone2FanMode = $fans }
            if ($fans -eq 'Manual' -and -not $S.OneFan) { $modes.Zone1FanMode = 'Manual' }
            $data = switch ($op) {
                { $_ -in 'GetRuntimeStatus', 'StartThermalControl' } { Get-Status }
                'GetTelemetrySample' { Get-Sample }
                'GetFanState' { @{ Mode = $modes; Fan1Rpm = 3500; Fan2Rpm = 3500 } }
                'LookAtPerformanceState' { @{ Mode = $modes; CpuLevel = $(if ($S.OddLevel) { 'Low' } else { $S.CpuLevel }); GpuLevel = $(if ($S.OddLevel) { 'Low' } else { $S.GpuLevel }); Fan1Rpm = $S.ModeRpm; Fan2Rpm = $S.ModeRpm } }
                'GetRuntimeEvents' {
                    $from = [long]$p.AfterSequence + 1; $to = [math]::Min($S.Total, $from + 15)
                    @{ Events = @(for ($i = $from; $i -le $to; $i++) { if ($i -ne $S.LostEvent) { @{ Sequence = $i; Message = "made up for $env:USERNAME" } } }); LatestAvailableSequence = $S.Total; GapDetected = $S.OldGap }
                }
                default { @{ Succeeded = $S.Outcome -eq 'Applied'; Outcome = $S.Outcome; Message = $S.Words } }
            }
            if ($what -eq $S.KillOn) { $S.Script.Kill(); $S.Script.WaitForExit(); $S.Killed = $true; continue }   # done, but never answered
            if ($S.Silent) { Start-Sleep -Milliseconds $S.Silent; continue }
            if ($S.Slow) { Start-Sleep -Milliseconds $S.Slow }
            $a = @{ Version = $(if ($S.OddAnswer -eq 'Version') { 2 } else { 1 }); RequestId = $(if ($S.OddAnswer -eq 'RequestId') { [guid]::NewGuid() } else { $q.RequestId }); Succeeded = -not $S.Error; Data = $(if ($S.Error) { $null } else { $data }); Error = $S.Error }
            $bytes = [Text.Encoding]::UTF8.GetBytes(($a | ConvertTo-Json -Depth 8 -Compress) + "`n")
            $pipe.Write($bytes, 0, $bytes.Length); $pipe.WaitForPipeDrain()
        } catch { if ("$_" -notmatch 'pipe') { $null = $S.Faults.Add($_.Exception.Message) } } finally { $pipe.Dispose() }
    }
}

# ---------- What replaces the person, the reader and the long waits ----------
$hooks = @'
if (-not $script:IsTest) { throw 'hooks without a test' }
$realNumbers = $script:T.Clone()
foreach ($pair in 'Settle 0.3, Calm 1, CalmCount 3, CalmMax 5, CalmGap 1.5, CalmLook 0.1, Answer 1.5, Fresh 1.2, FreshAtStart 2, Stall 3, OtherMode 1, Warm 1, LookFixed 0.3, LookDynamic 0.2, ChangeWait 2.5, AskAgain 0.3, Order 2, StartOrder 3, NextPhase 3, StopEvery 0.3, Again 0.3, GuardStart 30, GuardEnd 4, EventPause 0' -split ', ') {
    $name, $value = $pair -split ' '; if (-not $script:T.ContainsKey($name)) { throw "no number $name" }; $script:T[$name] = [double]::Parse($value, [Globalization.CultureInfo]::InvariantCulture)
}
# The list is read with its real numbers; then the parts are made short.
$script:Short = 2.4, 1.4, 1; $script:ShortGuard = 12
$readList = ${function:Read-List}
function Read-List($Text) {
    foreach ($p in & $readList $Text) {
        for ($i = 0; $i -lt $p.Parts.Count; $i++) { $p.Parts[$i].Seconds = $script:Short[$i] }
        $p.Seconds = ($p.Parts | Measure-Object Seconds -Sum).Sum; $p.Guard = [int]($p.Seconds + $script:ShortGuard); $p
    }
}
function Read-Yes { 'yes' }
function Get-PowerLine { 'Online' }
$script:Loops = 0
function Invoke-During { }      # called about every 0.1 to 0.3 seconds while a point is on
$realKeys = ${function:Test-KeyPressed}
function Test-KeyPressed { if ($script:Pressed -and $script:Pressed.WaitOne(0) -and -not $script:FansBack.WaitOne(0)) { $script:Loops++; [bool](Invoke-During) } else { $false } }
$showWindow = ${function:Show-GuardWindow}
function Show-GuardWindow { Write-Record 'WINDOW shown' }
function Wait-ForReader { }
$global:WordBefore = 'good'; $global:WordsAfter = 'good', 'good', 'good'; $global:Nth = 0
'@
# Its names are the ones a real reader may use. In its own module they must not get in the script's way.
$madeUpReader = @'
function Ask { 'a name of the reader' }
function Say { 'a name of the reader' }
$time = 'x'; $good = 5; $no = 'x'; $look = 'x'; $script:P = 'x'; $script:T = 'x'; $script:Session = 'x'
function Invoke-FanReading([Diagnostics.Stopwatch]$SinceAuto, [scriptblock]$OnLine) {
    $time = 'x'; $good = 5; $text = 'x'; $fan = 'x'; $pairs = 'x'
    $null = & $OnLine 'made-up reading'
    $word = if ($SinceAuto) { $global:WordsAfter[$global:Nth]; $global:Nth++ } else { $global:WordBefore }
    if ($word -eq 'throws') { throw 'device' }
    $since = if ($SinceAuto) { [math]::Round($SinceAuto.Elapsed.TotalSeconds, 2) }
    $null = & $OnLine 'made-up reading ends'
    if ($global:Nth -ge 3) { $global:Nth = 0 }
    [pscustomobject]@{ Word = $word; Reason = 'made up.'; Pairs = @([pscustomobject]@{ Time = 'x'; SecondsSinceAuto = $since; Fan1 = 4700; Fan2 = 4800; Good = $true }) }
}
'@

# ---------- The cases ----------
$cases = New-Object Collections.ArrayList
# List: a name of lists\, or the lines with | between them. Orders: exactly these, in this order (a pattern if it begins with ^).
# Say, Not: patterns for fan-run.txt. Guard: for the file of the last guard. Code: the exit code; without it the one that belongs
# to the last line. FanStays: a fan is meant to stay in Manual. Command: how the script is started, if not in the usual way.
function Case($Name, $Orders, $Say, $State = @{}, $Do = '', $Hook = '', $Guard = '', $Not = '', $Check = $null, $More = '', $List = 'curves-e', $Code = $null, [switch]$NoReader, [switch]$FanStays, $Command = '') {
    if ($Name -match $Only) { $null = $cases.Add([pscustomobject]@{ Name = $Name; Orders = $Orders; Say = $Say; State = $State; Do = $Do; Hook = $Hook; Guard = $Guard; Not = $Not; Check = $Check; More = $More; List = $List; Code = $Code
        NoReader = $NoReader; FanStays = $FanStays; Command = $Command }) }
}
$L = 'Fixed 2000/2000'; $H = 'Fixed 5000/5000'; $G = 'Fixed 3500/3500'
$all = "Silent, $L, Auto, $M"; $allB = "Balanced, $L, $H, Auto, $M"; $allB1 = "Balanced, $L, Auto, $M"
$allD = "Balanced, Start, Silent, Balanced, Stop, $M"; $earlyD = "Balanced, Start, Stop, $M"; $allF = "Balanced, $G, Silent, Balanced, Auto, $M"; $earlyF = "Balanced, $G, Auto, $M"
$done = 'VERDICT: complete\r\n$'; $notDone = 'VERDICT: not complete'
$one = { param($mode, $line) "mode $mode|$line" }
$a3 = & $one 'Custom Medium Low' 'fixed 2500 for 90'; $a4 = & $one 'Custom Medium Low' 'fixed 3500 for 90'; $two = & $one 'Custom Medium Low' 'fixed 3000 for 90|fixed 4500 for 90'
$V = 'Fixed 2500/2500'

# The lists, from start to end, with the real files.
foreach ($name in $sets.Keys) {
    $points = @(Read-List ([IO.File]::ReadAllText("$PSScriptRoot\lists\$name.txt"))); $checks = ($points | ForEach-Object { $_.Parts.Count + 1 } | Measure-Object -Sum).Sum + 1
    Case "list $name from start to end" $sets[$name][1] $done -List $name -Code 0 -Guard 'nothing to do' -Not 'DIFFERS|FEWER|NOT|Yellow' -Check ([scriptblock]::Create("param(`$S, `$text, `$dir)
        ([regex]::Matches(`$text, '  CHECK [^|]+\| as it should be \|')).Count -eq $checks -and (Get-ChildItem `$dir -Filter guard-*.txt).Count -eq $($points.Count)"))
}
# With the real numbers and seconds, about two and three minutes.
$real = '$script:T = $realNumbers; ${function:Read-List} = $readList; function Test-KeyPressed { $false }'; $brief = & $one 'Custom Medium Low' 'fixed 3500 for 10'
Case 'real times: 20 seconds of rest, 60 of calm, 10 of Fixed' "$G, Auto" $done -List $brief -Hook $real -Code 0 -Do 'if (-not $S.All.Contains("GetTelemetrySample")) { $now = Get-Date; if ($S.LastAt) { $S.Rest = [math]::Max($S.Rest, ($now - $S.LastAt).TotalSeconds) }; $S.LastAt = $now }; if ($what -eq "Fixed 3500/3500") { $S.OnAt = Get-Date }; if ($what -eq "Auto") { $S.OnFor = ((Get-Date) - $S.OnAt).TotalSeconds }' -Check { param($S, $text)
    $S.Rest -ge 20 -and $S.OnFor -ge 10 -and $S.OnFor -lt 15 -and ([regex]::Matches($text, '  CALM\? ')).Count -ge 40 -and $text -match 'acts 100 s after the press' }
Case 'real times: the script hangs, its guard acts 100 seconds after the press' "$G, Auto" '' -List $brief -Hook "$real; function Get-StopReason { Start-Sleep 1000 }" -Guard 'took too long[\s\S]*proven' -Do 'if ($what -eq "Fixed 3500/3500") { $S.OnAt = Get-Date }; if ($what -eq "Auto") { $S.OnFor = ((Get-Date) - $S.OnAt).TotalSeconds }' -Check { param($S) $S.OnFor -ge 98 -and $S.OnFor -lt 108 }
$inOrder = '"Mode":"Silent"[\s\S]*SCREEN 0\.3 seconds of rest[\s\S]*READER BEFORE: made-up reading[\s\S]*Reading BEFORE: good[\s\S]*CALM\?[\s\S]*GUARD PROCESS[\s\S]*"Mode":"Fixed"[\s\S]*' +
    '(READER AFTER: made-up reading\r[\s\S]*READER AFTER: made-up reading ends[\s\S]*){3}"Mode":"Custom"[\s\S]*old mode is back: Custom \(CPU Medium, GPU Low\)[\s\S]*CHECK at the end[\s\S]*EVENTS saved[\s\S]*' + $done
Case 'everything in its order, only the status is asked while Fixed is on' $all $inOrder -Code 0 -Check { param($S, $text)
    $from = $S.All.IndexOf($L); $to = $S.All.IndexOf('Auto'); $on = $S.All.GetRange($from + 1, $to - $from - 1)
    # Rule: check. One fan question at the end of the part, right before the way back.
    ($on | Sort-Object -Unique) -join ',' -eq 'GetFanState,GetRuntimeStatus' -and @($on | Where-Object { $_ -eq 'GetFanState' }).Count -eq 1 -and $on.IndexOf('GetFanState') -eq $on.Count - 2 }
Case 'the second speed follows directly after a good look at the first' $allB $done -List long-look-b -Check { param($S) $S.All[$S.All.IndexOf($H) - 1] -eq 'GetRuntimeStatus' }
Case 'Dynamic: the change of mode follows directly after a good look; its last speed stands beside the reading' $allD "asked for before the Stop: 3200 RPM[\s\S]*$done" -List session-dynamic -Check { param($S) $S.All[$S.All.IndexOf('Silent') - 1] -eq 'GetRuntimeStatus' }
Case 'levels on already: no mode is sent' "$V, Auto" $done -List $a3 -Not 'old mode is'
Case 'from Silent' "$M, $V, Auto, Silent" 'old mode is back: Silent' @{ Mode = 'Silent' } -List $a3 -Code 0
Case 'from other levels' "$M, $V, Auto, Custom Boost/High" 'old mode is back: Custom \(CPU Boost, GPU High\)' @{ CpuLevel = 'Boost'; GpuLevel = 'High' } -List $a3 -Code 0
Case 'from one other level' "$M, $V, Auto, Custom Medium/Medium" 'old mode is back: Custom \(CPU Medium, GPU Medium\)' @{ GpuLevel = 'Medium' } -List $a3 -Code 0
Case 'the mode is on already: rested all the same' "$L, Auto" "seconds of rest[\s\S]*$done" @{ Mode = 'Silent' }
Case 'the record holds the list and the sums of list and script; the events hold no user name' $all "ENGINE SHA-256 [0-9A-F]{64}\. LIST curves-e\.txt, SHA-256 [0-9A-F]{64}:\r\n# Do the fans[\s\S]*$done" -Check { param($S, $text, $dir)
    $e = @(Get-Content "$dir\events.jsonl" | ForEach-Object { ($_ | ConvertFrom-Json).Data.Events.Sequence } | Where-Object { $_ }); $e[0] -eq 467 -and $e[-1] -eq $S.Total -and $e.Count -eq $S.Total - 466 -and
        [IO.File]::ReadAllText("$dir\events.jsonl") -match '<user>' -and $text -match (Get-FileHash $engine).Hash -and $text -match (Get-FileHash "$PSScriptRoot\lists\curves-e.txt").Hash }

# The yes, and starts that end before any order.
$asked = 'function Read-Yes { Write-Record "TYPED YES WANTED"; "no" }'
Case 'no yes' '' 'TYPED YES WANTED[\s\S]*No yes' -Hook $asked -Code 2
Case 'a yes that is not exactly yes' '' 'No yes' -Hook "function Read-Yes { 'Yes' }" -Code 2
Case 'yes handed over: not asked, stands in the file, not given to the guard' $all "A yes was handed over: A person, some day, `"yes, do it`"[\s\S]*$done" -More '-YesFrom "A person, some day, \"yes, do it\""' -Not 'TYPED YES WANTED' -Hook "$asked; if (`$script:IsGuard -and `$YesFrom) { [Environment]::Exit(1) }"
Case 'yes handed over but empty: asked' '' 'TYPED YES WANTED[\s\S]*No yes' -More '-YesFrom ""' -Hook $asked -Not 'handed over' -Code 2
Case 'yes handed over but only spaces: asked' '' 'TYPED YES WANTED[\s\S]*No yes' -More '-YesFrom "   "' -Hook $asked -Not 'handed over' -Code 2
Case 'the plan names every point, the risk and the last words before the yes' '' ('2 point\(s\), about 8 minutes, 45 at most[\s\S]* 1\. Mode Custom \(CPU Medium, GPU Low\): Fixed 3000 RPM for [\s\S]* 2\. Mode Custom[^\n]*Fixed 4500 RPM[\s\S]*comes back that was on before: Custom \(CPU Medium[\s\S]*' +
    'RISK: [\s\S]*GPU 70; below 3500 RPM at one CPU reading of 90 degrees or 3 in a row[\s\S]*of 85; otherwise at 3 in a row of 95\. A Fixed also ends when BladeControl raises[\s\S]*from 3500 RPM to below 5000 RPM at 2 in a row of 90 without a raise; Dynamic also at 90 for 10 seconds' +
    '[\s\S]*new temperature for 3 seconds or no answer for 3, this[\s\S]*stood still for 5 [\s\S]*below 3500 RPM for 130, another service[\s\S]*answers, a check does not fit, a mode change is not allowed for 60 seconds, or somebody else' +
    '[\s\S]*not begun at CPU 85 or GPU 60, and at CPU 85 it ends before a step down to less than 3500 RPM[\s\S]*Two missing temperature readings[\s\S]*SAVE YOUR OPEN WORK[\s\S]*Close every BladeControl window, also beside the clock, and leave it closed\. Do not use the laptop, but stay here[\s\S]*Any key stops[\s\S]*press Firmware[\s\S]*listen[\s\S]*TYPED YES WANTED') -List $two -Hook "$asked; `$script:T = `$realNumbers; `$script:Short = 90, 0" -Code 2
Case 'without a build: one question, the plan, the build and the command, no order' '' "RISK[\s\S]*The service is build '$([regex]::Escape($testBuild))'[\s\S]*-File `"[^\n]*fan-run\.ps1`" -List `"[^\n]*curves-e\.txt`" -Build `"$([regex]::Escape($testBuild))`" -Reader " -Code 2 -Command 'no build' -Check { param($S) "$($S.All)" -eq 'GetRuntimeStatus' }
$nothing = { param($S, $text) $S.Connections -eq 0 -and $text -eq '' }
Case 'a refused list: nothing is asked' '' '' -List 'mode Balanced|fixed 1000 for 60' -Code 1 -Check $nothing
Case 'no list: nothing is asked' '' '' -Command 'no list' -Code 1 -Check $nothing
Case 'a list that is not there: nothing is asked' '' '' -Command 'missing list' -Code 1 -Check $nothing
Case 'input from another program: no pipe is opened' '' '' -Command 'redirected' -Code 1 -Check $nothing
Case 'a second run at the same time, also of the older scripts' '' '' -Command 'locked' -Code 2 -Check $nothing
Case 'the folder holds a run already' '' '' -Command 'used folder' -Code 2 -Check { param($S) $S.Connections -eq 0 }
Case 'the pipe belongs to somebody else: no line arrives' '' 'does not belong to the service' -Hook 'function Test-OwnerSid { $false }' -Code 2 -Check { param($S) $S.Connections -gt 0 -and $S.All.Count -eq 0 }
Case 'a pipe name that is not one of a test: refused at the connection' '' 'not a test pipe; nothing sent' -Hook '$script:PipeName = "x$($script:PipeName)"' -Code 2 -Check { param($S) $S.Connections -eq 0 }
Case 'the reader without its sum' '' '' -Command 'reader without sum' -Code 1 -Check $nothing
Case 'the sum without a reader' '' '' -NoReader -More '-ReaderSha256 ab' -Code 1 -Check $nothing
Case 'a wrong sum of the reader: not even loaded' '' '' -Command 'wrong sum' -Code 1 -Check $nothing
Case 'a reader from another folder in a test' '' '' -Command 'other reader' -Code 1 -Check $nothing
Case 'a file without the one function is no reader' '' '' -Command 'no function' -Code 1 -Check $nothing
Case 'wrong build' '' 'The service is build' @{ Build = '0.1.7' } -Code 2
foreach ($old in @{ Name = 'HandsOverAtOnce 100'; State = @{ Limits = @{ FullFans = 90; HandsOverAtOnce = 100 } } }, @{ Name = 'HandsOverAtOnce missing'; State = @{ Limits = @{ FullFans = 90 } } }, @{ Name = 'CpuLimits missing'; State = @{ Limits = $null } }, @{ Name = 'EmergencyStatus missing'; State = @{ EmergencyField = $false } }) {
    Case "an older service: $($old.Name)" '' 'Update BladeControl to 0\.2\.0 or later' $old.State -Code 2 }
Case 'emergency' '' 'reports an emergency' @{ State = 'EmergencyHandoff'; Emergency = 'CPU 100' } -Code 2
Case 'Fixed already on' '' 'Fixed or Dynamic is on' @{ Watching = $true; Rpm = 3000; HandOver = $true; Fan = 'Manual' } -FanStays -Code 2
Case 'watched, but nothing to hand over' '' 'Fixed or Dynamic is on' @{ Watching = $true; Rpm = 3000 } -Code 2
Case 'Dynamic already on' '' 'Fixed or Dynamic is on' @{ State = 'Running' } -Code 2
Case 'a stop would hand over' '' 'Fixed or Dynamic is on' @{ HandOver = $true } -Code 2
Case 'one fan in Manual' '' 'controls both fans' @{ Fan = 'Manual'; OneFan = $true } -FanStays -Code 2
Case 'a mode that cannot be put back' '' 'could not be put back' @{ CpuLevel = 'Overclock' } -Code 2
Case 'charger out before the start' '' 'charger is not' -Hook "function Get-PowerLine { 'Offline' }" -Code 2
Case 'charger not known before the start' '' 'charger is not' -Hook "function Get-PowerLine { 'Unknown' }" -Code 2
Case 'the service does not answer' '' 'does not answer' -Do '$S.Silent = 4000' -Code 2
Case 'the mode was changed between the first look and the yes' '' "Somebody else changed[\s\S]*No order was sent" -Hook '$script:Asked = 0; $find = ${function:Find-Obstacle}; function Find-Obstacle { $script:Asked++; if ($script:Asked -eq 2) { $script:Counts = @($script:Counts[0] - 1) }; & $find }' -Code 2

# Before the press.
$notPressed = "Silent, $M"
Case 'mode refused' 'Silent' 'Silent did not work' -Do 'if ($what -eq "Silent") { $S.Outcome = "Refused" }' -Code 3
Case 'mode failed: counted, put back' "Silent" 'Silent did not work' -Do 'if ($what -eq "Silent") { $S.Outcome = "Failed" }' -Code 3
Case 'mode failed half: the old one is put back' $notPressed 'Silent did not work[\s\S]*old mode is back' -Do 'if ($what -eq "Silent") { $S.Outcome = "Failed"; $S.Mode = "Silent" }' -Code 3
Case 'mode answered as good, but not on' 'Silent' 'Silent did not come on' -Do 'if ($what -eq "Silent") { $what = "nothing"; $S.Count++; $op = "none"; $S.Words = "x" }' -Code 3 -Not 'READER'
Case 'a level did not come on' $M 'GPU Low\) did not come on' @{ Mode = 'Balanced' } -List $a3 -Do 'if ($op -eq "LookAtPerformanceState" -and $S.Count -gt 7) { $S.GpuLevel = "High" }' -Not 'READER' -Code 3
Case 'a fan in Manual during the rest: no reading, no press' 'Silent' 'not certain that the laptop controls both fans' -Do 'if ($what -eq "Silent") { $S.Fan = "Manual" }' -Not 'READER' -FanStays -Code 4
Case 'the level was changed before the press' $M 'The mode is Custom \(CPU High, GPU Low\), not Custom \(CPU Medium, GPU Low\)' @{ Mode = 'Balanced' } -List $a3 -Do 'if ($op -eq "GetTelemetrySample") { $S.CpuLevel = "High" }' -Code 3
foreach ($word in 'failed', 'not free', 'throws', 'strange') { Case "the first reading: $word, nothing is pressed" $notPressed 'without a good reading before it nothing was pressed' -Hook "`$global:WordBefore = '$word'" -Not 'CALM\?|READER AFTER' -Code 3 }
Case 'the first reading: few, said, goes on' $all "Reading BEFORE: few[\s\S]*FEWER THAN FIVE[\s\S]*$done" -Hook "`$global:WordBefore = 'few'"
Case 'not calm: CPU 85' $notPressed 'too busy' @{ Cpu = 85 } -Code 3
Case 'not calm: a CPU reading of 85 begins the time again, though half of them are cool' $notPressed 'too busy' -Do 'if (-not $S.Watching) { $S.Cpu = 74 + 11 * ($S.Tick % 2) } else { $S.Cpu = 65 }' -Code 3
Case 'not calm: GPU 60' $notPressed 'too busy' @{ Gpu = 60 } -Code 3
Case 'not calm: all at 75' $notPressed 'too busy' @{ Cpu = 75 } -Code 3
Case 'not calm: the same time stamp' $notPressed 'too busy' @{ StampStands = $true } -Code 3
Case 'not calm: no reading' $notPressed 'too busy' @{ Cpu = $null } -Code 3
Case 'not calm: too few readings' $notPressed 'too busy' -Hook '$script:T.CalmCount = 1000' -Code 3
Case 'a break in the readings begins the calm time again' $all $done -Hook '$script:T.CalmGap = 0.8; $script:T.CalmMax = 12; $script:T.Calm = 2' -Do 'if ($op -eq "GetTelemetrySample") { $S.N++; if ($S.N -eq 8) { $S.Silent = 1200; $S.Broke = Get-Date } }; if ($what -like "Fixed*") { $S.Gone = ((Get-Date) - $S.Broke).TotalSeconds }' -Check { param($S) $S.Gone -gt 3.2 }
Case 'calm: half at 84, half at 74' $all $done -Do 'if (-not $S.Watching) { $S.Cpu = 74 + 10 * ($S.Tick % 2) } else { $S.Cpu = 65 }'
Case 'key during the rest' $notPressed 'a key was pressed' -Hook 'function Test-KeyPressed { [bool]($script:Count2++ -ge 1) }' -Not 'READER' -Code 3
Case 'key before the first order' '' 'No order was sent\. Point 1: a key was pressed' -Hook 'function Test-KeyPressed { $true }' -Not 'READER' -Code 2
Case 'key during the first reading: ends after it' $notPressed 'Reading BEFORE: good[\s\S]*a key was pressed' -Hook '$read = ${function:Read-RealSpeed}; function Read-RealSpeed([switch]$Before) { $script:Key = $true; & $read -Before:$Before }; function Test-KeyPressed { [bool]$script:Key }' -Not 'CALM\?' -Code 3
Case 'key while it waits for calm' $notPressed 'a key was pressed' -Hook '$script:Keys = 0; function Test-KeyPressed { $script:Keys++; $script:Keys -gt 8 }' -Not 'GUARD PROCESS' -Code 3
$start2 = '$start2 = ${function:Start-Guard}; function Start-Guard($Point) { $r = & $start2 $Point; DOIT; $r }'
Case 'the guard is killed before the press' $notPressed 'nothing was pressed: the guard was gone' -Hook $start2.Replace('DOIT', '$script:Guard.Kill(); $script:Guard.WaitForExit()') -Code 3
Case 'the guard does not start' $notPressed 'the guard did not start' -Hook 'if ($script:IsGuard) { [Environment]::Exit(1) }; $script:T.GuardStart = 3' -Code 3
foreach ($line in @{ N = 'an unknown kind'; O = '\|Fixed\|'; W = '|Other|' }, @{ N = 'another start time of the script'; O = '^(\d+)\|(\d+)'; W = '$1|1$2' }) {
    Case "the guard refuses its command line: $($line.N)" $notPressed 'the guard did not start' -Hook "if (`$script:IsGuard) { `$GuardOf = `$GuardOf -replace '$($line.O)', '$($line.W)' }; `$script:T.GuardStart = 4" -Code 3 }
Case 'the file cannot be written before the press: nothing is pressed' $notPressed '' -Hook ($start2.Replace('DOIT', '$script:Out.Dispose()')) -Code 3
Case 'the file of the script was changed' $notPressed 'the file of this script was changed' -Command 'copied' -Hook '$start2 = ${function:Start-Guard}; function Start-Guard($Point) { [IO.File]::AppendAllText((Join-Path $script:OutFolder "copy.ps1"), "# more"); & $start2 $Point }' -Not 'GUARD PROCESS' -Code 3
$late = 'if ($op -eq "GetTelemetrySample") { $S.Last = Get-Date } elseif ($S.Last -and -not (Test-On) -and ((Get-Date) - $S.Last).TotalSeconds -gt 1.8) '
$slowGuard = $start2.Replace('DOIT', 'Start-Sleep 3')
Case 'a Dynamic appears while the guard starts: no order' 'Silent' 'nothing was pressed: Fixed or Dynamic is on' -Hook $slowGuard -Do ($late + '{ Start-Session "foreign" ([DateTime]::UtcNow) }') -Not 'ORDER ApplyFan' -FanStays -Code 4
Case 'another Fixed appears while the guard starts: no order' 'Silent' 'nothing was pressed: Fixed or Dynamic is on' -Hook $slowGuard -Do ($late + '{ Set-Foreign 3000 }') -Not 'ORDER ApplyFan' -FanStays -Code 4
# One reading more, after the guard is up and everything is checked again.
$atPress = $start2.Replace('DOIT', '$null = Ask "TestSignal"; Start-Sleep 2')
foreach ($last in @{ N = 'CPU 85'; D = '$S.Cpu = 85'; W = 'CPU at 85 degrees' }, @{ N = 'GPU 60'; D = '$S.Gpu = 60'; W = 'GPU at 60 degrees' }, @{ N = 'no temperature'; D = '$S.Cpu = $null'; W = 'no good temperature' },
    @{ N = 'no answer'; D = '$S.Late = $true'; W = 'no good temperature' }, @{ N = 'an old one'; D = '$S.StampStands = $true'; W = 'no new temperature for 1\.5 seconds' }) {
    Case "the last reading before the press: $($last.N): no order" $notPressed "nothing was pressed: $($last.W) in the last reading before the press" -Hook $atPress -Do "if (`$op -eq 'TestSignal') { $($last.D) }; if (`$op -eq 'GetTelemetrySample' -and `$S.Late) { `$S.Silent = 2300 }" -Not 'ORDER ApplyFan' -Code 3 }
Case 'the last reading before the press: Dynamic too' $allD.Replace('Start, Silent, Balanced, Stop, ', '') 'nothing was pressed: CPU at 85 degrees in the last reading before the press' -List session-dynamic -Hook $atPress -Do 'if ($op -eq "TestSignal") { $S.Cpu = 85 }' -Not 'ORDER Start' -Code 3
Case 'the last reading before the press: 84 and 59, and the service gives the last calm one again: goes on' $all "READING before the press CPU 84 GPU 59[\s\S]*$done" @{ Cpu = 74 } -Hook "$($start2.Replace('DOIT', '$null = Ask "TestSignal"')); `$script:T.CalmGap = 30" -Do 'if ($op -eq "TestSignal") { $S.StampStands = $true; $S.Cpu = 84; $S.Gpu = 59 }; if ($S.Watching) { $S.StampStands = $false; $S.Cpu = 65 }'
Case 'the calm time is too long ago' $notPressed 'the calm time was too long ago' -Hook "$slowGuard; `$script:T.CalmOld = 2" -Not 'ORDER ApplyFan' -Code 3
Case 'the charger goes out while the guard starts' $notPressed 'nothing was pressed: The charger' -Hook ($start2.Replace('DOIT', '$script:Unplugged = $true') + '; function Get-PowerLine { if ($script:Unplugged) { "Offline" } else { "Online" } }') -Code 3

# Heat, below 3500 RPM.
$at3 = 'if ($S.Looks -ge 3 -and (Test-On)) '
Case 'below 3500: CPU 90 once' $all 'at Fixed 2000 RPM: CPU at 90 degrees' -Do 'if ($S.Looks -eq 3) { $S.Cpu = 90 } else { $S.Cpu = 65 }' -Not 'READER AFTER' -Code 3
Case 'below 3500: CPU 90 once, GPU missing' $all 'CPU at 90 degrees' -Do 'if ($S.Looks -eq 3) { $S.Cpu = 90; $S.Gpu = $null }' -Code 3
Case 'below 3500: CPU 85 three times' $all 'CPU at 85 degrees or more 3 times in a row' -Do "$at3 { `$S.Cpu = 85 }" -Not 'READER AFTER' -Code 3
Case 'below 3500: 89 twice, then 84, and so on: goes on' $all $done -Do 'if ($S.Watching) { $S.Cpu = if ($S.Looks % 3 -eq 0) { 84 } else { 89 } } else { $S.Cpu = 65 }'
Case 'below 3500: one reading of 85 seen in three looks counts once' $all $done -Do 'if ($S.Looks -eq 2) { $S.Cpu = 85 } elseif ($S.Looks -in 3, 4) { $S.StampStands = $true } else { $S.StampStands = $false; $S.Cpu = 65 }' -Hook '$script:T.Fresh = 3'
Case 'below 3500: raised' $all 'BladeControl raised the fans to 5000 because of .CPU. \(CPU 65, GPU 45\)' -Do 'if ($S.Looks -eq 3) { $S.Raised = 5000 }' -Not 'READER AFTER' -Code 3
Case '3000: the rules below 3500 hold' "Balanced, Fixed 3000/3000, Auto, $M" 'at Fixed 3000 RPM: CPU at 90' -List 'mode Balanced|fixed 3000 for 60 then 5000 for 20' -Do 'if ($S.Looks -eq 3) { $S.Cpu = 90 }' -Code 3
Case '3400: the rules below 3500 hold' "Balanced, Fixed 3400/3400, Auto, $M" 'at Fixed 3400 RPM: CPU at 85 degrees or more 3' -List 'mode Balanced|fixed 3400 for 60' -Do "$at3 { `$S.Cpu = 85 }" -Code 3
Case 'GPU 69 goes on' $all $done -Do 'if ($S.Watching) { $S.Gpu = 69 } else { $S.Gpu = 45 }'
Case 'GPU 70 once' $all 'at Fixed 2000 RPM: GPU at 70' -Do 'if ($S.Looks -eq 3) { $S.Gpu = 70 }' -Not 'READER AFTER' -Code 3
Case 'the time below 3500 ends by the clock' $all '1\.5 seconds below 3500 RPM by the clock' -Hook '$script:T.WeakClock = 1.5' -Code 3
Case 'the clock counts all parts below 3500 together' "Balanced, $L, $H, $L, Auto, $M" 'at Fixed 2000 RPM: 3 seconds below 3500 RPM by the clock' -List 'mode Balanced|fixed 2000 for 20 then 5000 for 10 then 2000 for 20' -Hook '$script:Short = 2, 1, 2; $script:T.WeakClock = 3' -Code 3
Case 'the clock does not count from 3500 on' $allF $done -List session-fixed -Hook '$script:T.WeakClock = 1'

# Heat, from 3500 RPM on.
Case '5000: CPU 94 for long and one 97, raised to the same speed: goes on' "Balanced, $H, Auto, $M" $done -List short-look -Do 'if ($S.Watching) { $S.Raised = 5000; $S.Cpu = if ($S.Looks % 3 -eq 0) { 97 } else { 94 } } else { $S.Cpu = 65 }'
Case '5000: CPU 95 three times' "Balanced, $H, Auto, $M" 'at Fixed 5000 RPM: CPU at 95 degrees or more 3 times in a row' -List short-look -Do "$at3 { `$S.Cpu = 95 }" -Not 'READER AFTER' -Code 3
Case '5000: CPU 94, not raised: goes on, there is nothing to raise' "Balanced, $H, Auto, $M" $done -List short-look -Do 'if ($S.Watching) { $S.Cpu = 94 } else { $S.Cpu = 65 }'
Case '5000: GPU 70 once' "Balanced, $H, Auto, $M" 'GPU at 70' -List short-look -Do 'if ($S.Looks -eq 3) { $S.Gpu = 70 }' -Code 3
# Rule: heat raises the fans. The older script for 3500 waited until a raise was over.
Case '3500: raised ends it too' "$G, Auto" 'at Fixed 3500 RPM: BladeControl raised the fans to 5000' -List $a4 -Do 'if ($S.Looks -eq 3) { $S.Raised = 5000 }' -Code 3
Case '4500: raised ends it too' 'Fixed 4500/4500, Auto' 'BladeControl raised the fans to 5000' -List 'mode Custom Medium Low|fixed 4500 for 90' -Do 'if ($S.Looks -eq 3) { $S.Raised = 5000 }' -Code 3
Case '3500: CPU 90 twice and not raised' "$G, Auto" 'NOT raised: the protection of Fixed does not work' -List $a4 -Do "$at3 { `$S.Cpu = 90 }" -Code 3
Case '4900: CPU 90 twice and not raised' 'Fixed 4900/4900, Auto' 'NOT raised' -List 'mode Custom Medium Low|fixed 4900 for 90' -Do "$at3 { `$S.Cpu = 90 }" -Code 3
Case '3500: CPU 90 once, then less, and again: goes on' "$G, Auto" $done -List $a4 -Do 'if ($S.Watching) { $S.Cpu = if ($S.Looks % 2) { 93 } else { 89 } } else { $S.Cpu = 65 }'
Case '3500: one reading of 90 seen in two looks counts once' "$G, Auto" $done -List $a4 -Do 'if ($S.Looks -eq 3) { $S.Cpu = 90 } elseif ($S.Looks -in 4, 5) { $S.StampStands = $true } else { $S.StampStands = $false; $S.Cpu = 65 }' -Hook '$script:T.Fresh = 3'
Case 'two speeds: heat at 2000: no 5000' $allB1 'at Fixed 2000 RPM: CPU at 90' -List long-look-b -Do 'if ($S.Looks -eq 3) { $S.Cpu = 90 }' -Code 3
Case 'two speeds: CPU 95 three times at 5000' $allB 'at Fixed 5000 RPM: CPU at 95' -List long-look-b -Do 'if ($S.Rpm -eq 5000) { $S.Cpu = 95 }' -Code 3
$down = 'mode Balanced|fixed 5000 for 90 then 2000 for 20'; $downOrders = "Balanced, $H, $L, Auto, $M"
# Rule: a step down. The older scripts ordered less air with a hot reading in hand.
Case 'down to 2000 with CPU 92: not ordered' "Balanced, $H, Auto, $M" 'at Fixed 5000 RPM: CPU at 92 degrees, too hot for Fixed 2000 RPM' -List $down -Do 'if ($S.Rpm) { $S.Cpu = 92 }' -Code 3
$low = 'mode Balanced|fixed 3400 for 60 then 2000 for 20'; $checkDone = '$check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { & $check $Name $Wanted $Status $Fans; if ($Name -like "1, *") { $null = Ask "CheckDone" } }'
Case 'down from 3400 to 2000 with CPU 85: not ordered' "Balanced, Fixed 3400/3400, Auto, $M" 'at Fixed 3400 RPM: CPU at 85 degrees, too hot for Fixed 2000 RPM' -List $low -Hook $checkDone -Do 'if ($op -eq "CheckDone") { $S.Cpu = 85 }' -Code 3
Case 'down from 3400 to 2000 with CPU 84: goes on' "Balanced, Fixed 3400/3400, $L, Auto, $M" $done -List $low -Do 'if ($S.Rpm) { $S.Cpu = 84 } else { $S.Cpu = 65 }'
Case 'down from 5000 to 3500 with CPU 92: goes on' "Balanced, $H, $G, Auto, $M" 'ON Fixed 3500 RPM' -List 'mode Balanced|fixed 5000 for 60 then 3500 for 20' -Do 'if ($S.Rpm -eq 5000) { $S.Cpu = 92 } else { $S.Cpu = 65 }' -Code 0
Case 'up from 2000 to 5000 with CPU 85: goes on' $allB $done -List long-look-b -Hook $checkDone -Do 'if ($op -eq "CheckDone") { $S.Cpu = 85 }'
Case 'down to 2000, then CPU 90: ends at the first look there' $downOrders 'ON Fixed 5000[\s\S]*at Fixed 2000 RPM: CPU at 90 degrees' -List $down -Do 'if ($S.Rpm -eq 2000) { $S.Cpu = 90 }' -Code 3 -Not 'ON Fixed 2000'
Case 'down to 2000 with a raise that stays: ends' $downOrders 'at Fixed 2000 RPM: BladeControl raised' -List $down -Do 'if ($S.Rpm) { $S.Raised = 5000 }' -Code 3 -Not 'ON Fixed 2000'
Case 'down to 2000: CPU 85 three times there' $downOrders 'at Fixed 2000 RPM: CPU at 85 degrees or more 3' -List $down -Do 'if ($S.Rpm -eq 2000) { $S.Cpu = 85 }' -Hook '$script:Short = 2, 2.5' -Code 3

# Heat in Dynamic.
Case 'Dynamic: CPU 95 three times, at the real pace: Stop within 4 seconds' $earlyD 'at Dynamic: CPU at 95 degrees or more 3 times in a row' -List session-dynamic -Do "$at3 { `$S.Cpu = 95; if (-not `$S.HotAt) { `$S.HotAt = [DateTime]::UtcNow } }; if (`$what -eq 'Stop') { `$S.StopAt = [DateTime]::UtcNow }" -Hook '$script:T.LookDynamic = 0.5; $script:Short = 9, 1, 1; $script:T.Warm = 9' -Check { param($S) ($S.StopAt - $S.HotAt).TotalSeconds -lt 4 } -Code 3
Case 'Dynamic: CPU 95 twice, then less: goes on' $allD $done -List session-dynamic -Do '$S.Cpu = if ($S.Looks -in 3, 4) { 96 } else { 70 }'
Case 'Dynamic: CPU 90 for long' $earlyD 'CPU at 90 degrees or more for 1 seconds' -List session-dynamic -Do "$at3 { `$S.Cpu = 90 }" -Code 3
Case 'Dynamic: CPU 90 with a break: goes on' $allD $done -List session-dynamic -Do 'if (Test-On) { $S.Cpu = if ($S.Looks % 4) { 91 } else { 89 } } else { $S.Cpu = 65 }'
Case 'Dynamic: GPU 70 once' $earlyD 'GPU at 70' -List session-dynamic -Do 'if ($S.Looks -eq 3) { $S.Gpu = 70 }' -Code 3

# Readings, answers, the script itself.
foreach ($way in @{ N = 'Fixed'; L = 'curves-e'; O = $all }, @{ N = 'Dynamic'; L = 'session-dynamic'; O = $earlyD }) {
    Case "$($way.N): the same time stamp for long" $way.O 'no good new temperature for 1\.2' -List $way.L -Do "$at3 { `$S.StampStands = `$true }" -Hook '$script:Short = 5, 1, 1' -Code 3
    Case "$($way.N): temperature missing" $way.O 'no good new temperature' -List $way.L -Do "$at3 { `$S.Cpu = `$null }" -Hook '$script:Short = 5, 1, 1' -Code 3
    Case "$($way.N): the service is silent" $way.O 'does not answer' -List $way.L -Do 'if ($op -eq "GetRuntimeStatus" -and (Test-On) -and $S.Looks -ge 3) { $S.Silent = 1800 }' -Code 3
    Case "$($way.N): another build answers" $way.O 'another build' -List $way.L -Do 'if ($S.Looks -eq 3) { $S.Build = "x" }' -Code 3
    Case "$($way.N): the count of events fell" $way.O 'service was restarted' -List $way.L -Do 'if ($S.Looks -eq 3) { $S.Total = 5 }' -Code 3
    Case "$($way.N): the charger goes out" $way.O 'charger was unplugged' -List $way.L -Hook 'function Get-PowerLine { if ($script:Loops -lt 5) { "Online" } else { "Offline" } }' -Code 3
    Case "$($way.N): a key" $way.O 'a key was pressed' -List $way.L -Hook 'function Invoke-During { $script:Loops -eq 5 }' -Not 'READER AFTER' -Code 3
    Case "$($way.N): the script stood still" $way.O '(at Fixed 2000 RPM|at Dynamic): this script stood still for \d+ seconds' -List $way.L -Hook 'function Invoke-During { if ($script:Loops -eq 5) { Start-Sleep 4 }; $false }' -Code 3
    Case "$($way.N): the file cannot be written" $way.O '' -List $way.L -Hook 'function Invoke-During { if ($script:Loops -eq 5) { $script:Out.Dispose() }; $false }' -Code 3
    Case "$($way.N): the guard is killed" $way.O 'the guard is gone' -List $way.L -Hook 'function Invoke-During { if ($script:Loops -eq 5) { $script:Guard.Kill() }; $false }' -Code 3
    Case "$($way.N): the mode is changed in BladeControl: not put back" ($way.O -replace ", $M$") 'somebody changed the mode[\s\S]*NOT put back: somebody else' -List $way.L -Do 'if ($S.Looks -eq 3 -and $S.Mode -ne "Custom") { $S.Mode = "Custom"; $S.CpuLevel = "High"; $S.Count++ }' -Code 3
    Case "$($way.N): the mode is changed outside BladeControl: not put back" ($way.O -replace ", $M$") 'changed outside BladeControl[\s\S]*did not leave' -List $way.L -Do 'if ($S.Looks -ge 3) { $S.Mode = "Unknown(0x07)" }' -Hook '$script:Short = 5, 1, 1' -Code 3
    Case "$($way.N): one half of the mode is another one" $way.O 'changed outside BladeControl' -List $way.L -Do 'if (Test-On) { $S.Dog2 = "Performance" } else { $S.Dog2 = $null }' -Code 3
    Case "$($way.N): the service names the old mode for a short while: goes on" $(if ($way.N -eq 'Fixed') { $all } else { $allD }) $done -List $way.L -Do 'if ($S.Looks -in 1, 2) { $S.Dog = "Custom" } else { $S.Dog = $null }'
}
$lock = '$script:Lock = [IO.File]::Open((Join-Path $script:OutFolder "fan-run.txt"), "Open", "Read", "ReadWrite"); $script:Lock.Lock($script:Lock.Length, 1MB)'
Case 'the file cannot be written any more, as on a full disk: the code is 3, not 1' $all '' -Hook "function Invoke-During { if (`$script:Loops -eq 5) { $lock }; `$false }" -Code 3
Case 'verdict: the last bytes are lost when the file is closed: the code is 3, not 0' $all $done -Hook ('$verdict = ${function:Show-Verdict}; function Show-Verdict([string]$Ended) { & $verdict $Ended; ' + $lock + '; $script:Out.BaseStream.WriteByte(65) }') -Code 3
foreach ($odd2 in 'RequestId', 'Version') { Case "an answer with another ${odd2}: does not count" $all 'does not answer: not a clear answer' -Do "$at3 { if (`$op -eq 'GetRuntimeStatus' -and `$S.Watching) { `$S.OddAnswer = '$odd2' } }" -Code 3 }
Case 'Fixed is watched, but the state is Faulted: Stop' "Silent, $L, Stop" "at Fixed 2000 RPM: BladeControl says 'Faulted'[\s\S]*NOT put back" -Do 'if ($S.Looks -eq 3 -and $S.Watching) { $S.State = "Faulted" }' -Code 3
Case 'a reading called stale' $all 'no good new temperature' -Do "$at3 { `$S.Health = 'Stale' }" -Hook '$script:Short = 5, 1' -Code 3
Case 'no temperature from the start' $all 'no good new temperature for 2 seconds' -Do 'if ($S.Watching) { $S.Cpu = $null }' -Hook '$script:Short = 5, 1' -Code 3
Case 'busy for a second: goes on' $all $done -Do 'if ($S.Looks -eq 3) { $S.Away = 800 }'
Case 'the pipe is gone for some seconds, then Auto' $all 'does not answer' -Do 'if ($S.Looks -eq 3) { $S.Away = 3500 }' -Code 3
Case 'Fixed: another session' $all 'service was restarted' -Do 'if ($S.Looks -eq 3) { $S.Session = "x" }' -Code 3
# Rule: somebody else's Fixed stays, in the script too. The older scripts sent Auto.
Case 'Fixed: speeds changed by somebody else: left alone' "Silent, $L" 'other speeds[\s\S]*Another Fixed is on' -Do 'if ($S.Looks -eq 3) { $S.Rpm = 3000 }' -FanStays -Code 4
Case 'Fixed: one fan at another speed: left alone' "Silent, $L" 'other speeds[\s\S]*Another Fixed is on' -Do 'if ($S.Looks -eq 3) { $S.Rpm2 = 3000 }' -FanStays -Code 4
Case 'Fixed ended by itself, no lock: no Auto' "Silent, $L, $M" 'ended Fixed by itself \(Heat\)[\s\S]*' -Do 'if ($S.Looks -eq 3) { Stop-All; $S.EndedBecause = "Heat" }' -Not 'READER AFTER' -Code 3
Case 'Firmware pressed by somebody: no Auto' "Silent, $L, $M" 'Fixed is not on' -Do 'if ($S.Looks -eq 3) { Stop-All }' -Code 3
Case 'not watched any more: Auto' $all 'nobody watches it' -Do 'if ($S.Looks -eq 3) { $S.Watching = $false }' -Code 3
# Rule: after a lock the fans are asked for once, and the words say it.
Case 'a lock during Fixed: no order after it, back but locked' "Silent, $L" 'The laptop has the fans back, but BladeControl has locked fan control[\s\S]*VERDICT: not proven' -Do 'if ($S.Looks -eq 3) { Stop-All; $S.State = "EmergencyHandoff"; $S.Emergency = "x" }' -Guard 'nothing to do' -Code 4 -Check { param($S) $S.All.GetRange($S.All.IndexOf('Fixed 2000/2000'), 8) -contains 'GetFanState' }
Case 'a lock, and a fan in Manual' "Silent, $L" 'locked fan control, and it is NOT CERTAIN' -Do 'if ($S.Looks -eq 3) { Stop-All; $S.State = "EmergencyHandoff"; $S.Emergency = "x"; $S.Fan = "Manual" }' -FanStays -Code 4
Case 'a lock during Dynamic: no order after it' 'Balanced, Start' 'has locked fan control' -List session-dynamic -Do 'if ($S.Looks -eq 3) { Stop-All; $S.State = "EmergencyHandoff"; $S.Emergency = "x" }' -Code 4
Case 'Dynamic of somebody during Fixed: no order after it' "Silent, $L" 'this script did not start\. It lets go' -Do 'if ($S.Looks -eq 3) { Stop-All; Start-Session "foreign" ([DateTime]::UtcNow) }' -Guard 'nothing to do' -FanStays -Code 4
Case 'our Dynamic ended by somebody: no order' "Balanced, Start, $M" 'not on any more, BladeControl says .Stopped.' -List session-dynamic -Do 'if ($S.Looks -eq 3) { Stop-All }' -Code 3
Case 'another Dynamic instead of ours: left alone' 'Balanced, Start' 'another Dynamic is on[\s\S]*did not start\. It lets go' -List session-dynamic -Do 'if ($S.Looks -eq 3) { Start-Session "foreign" ([DateTime]::UtcNow) }' -FanStays -Code 4 -Check { param($S) -not $S.All.Contains('GetRuntimeEvents') }
Case 'another Fixed instead of our Dynamic: left alone' 'Balanced, Start' 'Another Fixed is on' -List session-dynamic -Do 'if ($S.Looks -eq 3) { Stop-All; Set-Foreign 3500 }' -FanStays -Code 4
Case 'Custom: a point longer than the time for another mode is complete' "$V, Auto" $done -List $a3 -Hook '$script:Short = 4, 1'
Case 'Custom: levels changed before Fixed took them: ends' "$V, Auto" 'changed outside BladeControl' -List $a3 -Do 'if ($S.Watching) { $S.AtStart = "High", "Low" }' -Hook '$script:Short = 5, 1' -Code 3
Case 'Custom: a level changed outside, seen at the end: not complete' "$V, Auto" "The mode is .Custom \(CPU High" -List $a3 -Do 'if ($S.Looks -eq 3) { $S.CpuLevel = "High" }' -Code 3
Case 'the highest CPU and GPU, with the look that ended it' $all 'HIGHEST CPU 91 GPU 66\r' -Do 'if ($S.Looks -eq 2) { $S.Gpu = 66 } else { $S.Gpu = 45 }; if ($S.Looks -eq 4) { $S.Cpu = 91 }' -Code 3

# The orders.
Case 'Fixed refused' "Silent, $L, $M" 'Fixed 2000 RPM did not start: Too warm' -Do 'if ($what -like "Fixed*") { $S.Outcome = "Refused"; $S.Words = "Too warm" }' -Code 3
Case 'two speeds: the first refused: no second' "Balanced, $L, $M" 'did not start' -List long-look-b -Do 'if ($what -like "Fixed*") { $S.Outcome = "Failed" }' -Code 3
Case 'two speeds: the second refused' $allB 'Fixed 5000 RPM did not start' -List long-look-b -Do 'if ($what -eq "Fixed 5000/5000") { $S.Outcome = "Failed" }' -Code 3
Case 'the answer to Fixed is lost: back, not repeated' $all 'did not start: no answer' -Do 'if ($what -like "Fixed*") { $S.Silent = 2500 }' -Code 3
Case 'the answer to the second speed is lost: back, not repeated' $allB 'did not start: no answer' -List long-look-b -Do 'if ($what -eq "Fixed 5000/5000") { $S.Silent = 2500 }' -Code 3
Case 'the answer to Auto is lost: status first, no second Auto, no reading' $all "VERDICT: not complete\. Point 1: no Auto or Stop of this script was answered" -Do 'if ($what -eq "Auto") { $S.Silent = 2500 }' -Not 'READER AFTER' -Code 3
Case 'Auto refused, then Stop works' "Silent, $L, Auto, Stop" 'NOT put back' -Do 'if ($what -eq "Auto") { $S.Error = "no" }' -Not 'READER AFTER|old mode is back' -Code 3
Case 'Auto says yes, but nothing changes: Stop after a while' '^Silent, Fixed 2000/2000, Auto(, Auto)+, Stop$' 'proven' -Do 'if ($what -eq "Auto") { $what = "nothing"; $op = "none" }' -Code 3
Case 'Faulted, the second Stop works' "Silent, $L, Stop, Stop" 'proven[\s\S]*NOT put back' -Do 'if ($S.Looks -eq 3 -and $S.Watching) { $S.Watching = $false; $S.State = "Faulted" }; if ($what -eq "Stop") { $S.Stops++; if ($S.Stops -lt 2) { $S.Error = "not confirmed" } }' -Not 'READER AFTER' -Code 3
Case 'Faulted for long: red words, goes on until it works' '^Silent, Fixed 2000/2000(, Stop){5,}$' 'NOT CERTAIN[\s\S]*proven' -Do 'if ($S.Looks -eq 3 -and $S.Watching) { $S.Watching = $false; $S.State = "Faulted" }; if ($what -eq "Stop") { if (-not $S.First) { $S.First = Get-Date }; if (((Get-Date) - $S.First).TotalSeconds -lt 4) { $S.Error = "not confirmed" } }' -Code 3
Case 'Dynamic: Stop fails for long: red words, goes on' '^Balanced, Start, Silent, Balanced(, Stop){5,}$' 'NOT CERTAIN[\s\S]*proven' -List session-dynamic -Do 'if ($what -eq "Stop") { if (-not $S.First) { $S.First = Get-Date }; if (((Get-Date) - $S.First).TotalSeconds -lt 4) { $S.Error = "not confirmed" } }' -Code 3
Case 'no connection for the way back is not sent, not refused: Auto again, no Stop' "Silent, $L, Auto, $M" 'proven' -Hook 'function Invoke-During { $script:Loops -eq 5 }; $connect = ${function:Connect-Pipe}; function Connect-Pipe($Ms) { if ($script:Loops -ge 5 -and $script:Lost -lt 2) { $script:Lost++; throw "no pipe" }; & $connect $Ms }' -Code 3
Case 'Dynamic: refused at the start: nothing is ours, the laptop has the fans' "Balanced, Start, $M" 'did not start: refused: too warm' -List session-dynamic -Do 'if ($what -eq "Start") { $S.Error = "too warm" }' -Code 3
Case 'Dynamic: a slow start is waited for' $allD $done -List session-dynamic -Do 'if ($what -eq "Start") { $S.Slow = 2300 }'
Case 'Dynamic: the answer to the start is lost: ours is ended' $earlyD 'did not start: no answer' -List session-dynamic -Do 'if ($what -eq "Start") { $S.Silent = 3500 }' -Code 3
Case 'Dynamic: the start answers with Faulted: Stop' "Balanced, Start, Stop" 'did not start: state Faulted' -List session-dynamic -Do 'if ($S.State -eq "Running" -and $S.OnLooks -eq 0 -and -not $S.Once) { $S.Once = $true }; if ($what -eq "Start") { $S.StartFails = $true }' -Hook '$ask = ${function:Ask}; function Ask([string]$Operation, [string]$Payload = "null", [double]$Seconds = 3, [scriptblock]$BeforeSending) { $r = & $ask $Operation $Payload $Seconds $BeforeSending; if ($Operation -eq "StartThermalControl") { $r.Data.State = "Faulted"; $script:FaultNext = $true } elseif ($script:FaultNext -and $Operation -eq "GetRuntimeStatus") { $script:FaultNext = $false; $r.Data.State = "Faulted" }; $r }' -Code 3
Case 'Dynamic: the start fails after its first write into Faulted: Stop until proven' 'Balanced, Start, Stop, Stop' 'refused: Dynamic could not start[\s\S]*proven[\s\S]*NOT put back' -List session-dynamic -Do 'if ($what -eq "Start") { $S.Error = "Dynamic could not start"; $S.State = "Faulted"; $S.HandOver = $true; $S.Fan = "Manual"; $S.Failure = "x" }; if ($what -eq "Stop") { $S.Stops++; if ($S.Stops -lt 2) { $S.Error = "not confirmed" } }' -Code 3
Case 'Dynamic: the start is refused because somebody else''s runs: left alone' 'Balanced, Start' 'did not start: refused[\s\S]*lets go' -List session-dynamic -Do 'if ($what -eq "Start") { Start-Session "foreign" ([DateTime]::UtcNow.AddSeconds(1)); $S.Error = "already running" }' -FanStays -Code 4
Case 'Dynamic: the answer is lost, but an older one runs: left alone' 'Balanced, Start' 'did not start: no answer[\s\S]*lets go' -List session-dynamic -Do 'if ($what -eq "Start") { $S.Silent = 3500; $S.Error = "x"; Start-Session "foreign" ([DateTime]::UtcNow.AddHours(-1)) }' -FanStays -Code 4
Case 'whose Dynamic: the same tick as the first byte is ours, one tick before is not, nothing before the first byte' '' 'same True, before False, not sent False' -List session-dynamic -Hook 'function Read-Yes { $script:Dynamic = $true; $now = $script:SentAt = [DateTime]::UtcNow; $is = foreach ($t in $now, $now.AddTicks(-1)) { Test-OurDynamic ([pscustomobject]@{ SessionId = "a"; StartTimestamp = $t.ToString("o") }) }; $script:SentAt = $script:NotSent; $not = Test-OurDynamic ([pscustomobject]@{ SessionId = "a"; StartTimestamp = $now.ToString("o") }); Say "same $($is[0]), before $($is[1]), not sent $not"; "no" }' -Code 2

# The way back and its proof.
$notNormal = 'proven[\s\S]*NOT put back: the fans did not come back in the normal way[\s\S]*VERDICT: not complete\. Point 1: the fans did not come back in the normal way'
$deadEnd = 'if ($S.Looks -ge 3 -and $S.Rpm) { $S.Watching = $false; $S.HandOver = $false; $S.Rpm = $null; $S.State = "Faulted" }; if ($what -eq "Stop") { $S.Error = "nothing to hand over" }'
Case 'Faulted and nothing to hand over: three looks, red words, not proven' "Silent, $L, Stop, Stop, Stop" 'NOT CERTAIN[\s\S]*NOT PROVEN: BladeControl stays Faulted[\s\S]*restart of the Windows service "BladeControl Runtime" can be enough[\s\S]*VERDICT: not proven' -Do $deadEnd -Code 4 -FanStays -Not 'READER AFTER' -Guard 'nothing to do'
Case 'Faulted and nothing to hand over: a look without an answer begins the count again' '^Silent, Fixed 2000/2000(, Stop){4,}$' 'VERDICT: not proven' -Do ($deadEnd + '; if ($op -eq "GetRuntimeStatus" -and $S.Orders.Count -eq 4 -and -not $S.Once) { $S.Once = $true; $S.Error = "no" }') -Code 4 -FanStays
Case 'Faulted, no Stop is answered: goes on' '^Silent, Fixed 2000/2000(, Stop){4,}$' 'proven' -Do 'if ($S.Looks -ge 3 -and $S.Rpm) { $S.Watching = $false; $S.HandOver = $false; $S.Rpm = $null; $S.State = "Faulted" }; if ($what -eq "Stop") { $S.Stops++; if ($S.Stops -le 3) { $S.Outcome = "Failed"; $S.Silent = 2500 } }' -Code 3
# Rule: a fan left in Manual gets Auto, also after Dynamic. The older script sent Stop for ever.
# A way back that needed a second order or red words is not a normal one: not complete, and the old mode is not written.
Case 'Dynamic: after the Stop one fan stays in Manual: Auto' "Balanced, Start, Silent, Balanced, Stop, Auto" $notNormal @{ KeepsManual = $true } -List session-dynamic -Do 'if ($what -eq "Stop") { $S.OneFan = $true }' -Code 3
Case 'Dynamic: one single answer with a fan in Manual is enough for Auto' "Balanced, Start, Silent, Balanced, Stop, Auto" $notNormal -List session-dynamic -Do 'if ($op -eq "GetFanState" -and $S.Orders[-1] -eq "Stop" -and -not $S.Once) { $S.Once = $true; $S.FanSays = "Manual" }' -Code 3
Case 'Dynamic: no answer about the fans after the Stop: Stop, no Auto' "Balanced, Start, Silent, Balanced, Stop, Stop" $notNormal -List session-dynamic -Do 'if ($op -eq "GetFanState" -and $S.Orders[-1] -eq "Stop" -and -not $S.Once) { $S.Once = $true; $S.Error = "no" }' -Code 3
Case 'Fixed: a fan stays in Manual for long: Auto, never a Stop' '^Silent, Fixed 2000/2000(, Auto){6,}$' "NOT CERTAIN[\s\S]*$notNormal" @{ KeepsManual = $true } -Do 'if ($what -eq "Auto") { if (-not $S.First) { $S.First = Get-Date }; if (((Get-Date) - $S.First).TotalSeconds -lt 7) { $what = "nothing"; $op = "none"; Stop-All } }' -Code 3
Case 'Dynamic: no connection for long: red words, not a normal way back though one Stop was enough' 'Balanced, Start, Silent, Balanced, Stop' "NOT CERTAIN[\s\S]*$notNormal" -List session-dynamic -Hook '$script:ShortGuard = 30; $back = ${function:Give-FansBack}; function Give-FansBack { $script:Gone = [Diagnostics.Stopwatch]::StartNew(); & $back }; $connect = ${function:Connect-Pipe}; function Connect-Pipe($Ms) { if ($script:Gone -and $script:Gone.Elapsed.TotalSeconds -lt 7) { throw "no pipe" }; & $connect $Ms }' -Code 3
Case 'points: the way back of the first needed a second Auto: no second point' 'Fixed 3000/3000, Auto, Auto' 'Point 1: the fans did not come back in the normal way' -List $two -Do 'if ($op -eq "GetFanState" -and $S.Orders[-1] -eq "Auto" -and -not $S.Once) { $S.Once = $true; $S.FanSays = "Manual" }' -Code 3 -Not 'POINT 2'
# Rule: proof. The controller can answer empty, and that reads as Auto.
Case 'one false Auto is no proof' "Silent, $L, Auto, Auto" $notNormal -Do 'if ($what -eq "Auto" -and -not $S.Once) { $S.Once = $true; $S.KeepsManual = $true; $what = "nothing"; $op = "none"; Stop-All } elseif ($op -eq "GetFanState" -and $S.Once -and -not $S.Second) { $S.Second = $true; $S.FanSays = "Auto" }' -Code 3
Case 'the proof is two answers, a while apart' $all $done -Do 'if ($op -eq "GetFanState" -and $S.Orders[-1] -eq "Auto") { $S.Asked = @($S.Asked) + (Get-Date) }' -Check { param($S) $a = @($S.Asked | Where-Object { $_ }); ($a[1] - $a[0]).TotalSeconds -ge 0.29 }

# The guard.
$kill = 'function Invoke-During { if ($script:Loops -eq 5) { [Diagnostics.Process]::GetCurrentProcess().Kill() }; $false }'
Case 'killed during Fixed: the guard sends Auto and names the mode' "Silent, $L, Auto" '' -Hook $kill -Guard 'WINDOW shown[\s\S]*was gone[\s\S]*proven[\s\S]*The mode may still be Silent\. Choose yours'
Case 'killed: the guard names every mode of the point' "Balanced, $G, Auto" '' -List session-fixed -Hook $kill -Guard 'The mode may still be Balanced or Silent\.'
$at2 = '$watch = ${function:Watch-For}; function Watch-For($Seconds, $Part, $Memory) { $script:Now = $Part.Rpm; & $watch $Seconds $Part $Memory }; function Invoke-During { if ($script:Now -eq 5000) { DOIT }; $false }'
Case 'killed at the second speed: the guard sends Auto' "Balanced, $L, $H, Auto" 'ON Fixed 5000' -List long-look-b -Hook $at2.Replace('DOIT', '[Diagnostics.Process]::GetCurrentProcess().Kill()') -Guard 'proven'
Case 'killed between the order and the answer of the first speed: the guard sends Auto' "Silent, $L, Auto" '' @{ KillOn = $L } -Guard 'proven'
Case 'killed between the order and the answer of the second speed: the guard sends Auto' "Balanced, $L, $H, Auto" '' @{ KillOn = $H } -List long-look-b -Guard 'proven'
Case 'the list is changed after the start, then the script is killed: the guard sends Auto' "Balanced, $L, $H, Auto" '' -List 'mode Balanced|fixed 2000 for 120 then 5000 for 30' -Hook $at2.Replace('DOIT', '[IO.File]::WriteAllText($List, "nonsense"); [Diagnostics.Process]::GetCurrentProcess().Kill()') -Guard 'proven'
Case 'the list is deleted after the start, then the script is killed: the guard sends Auto' "Balanced, $L, $H, Auto" '' -List 'mode Balanced|fixed 2000 for 120 then 5000 for 30' -Hook $at2.Replace('DOIT', '[IO.File]::Delete($List); [Diagnostics.Process]::GetCurrentProcess().Kill()') -Guard 'proven'
Case 'the list is changed after the start: the run goes on with what it read' $allB $done -List 'mode Balanced|fixed 2000 for 120 then 5000 for 30' -Hook 'function Invoke-During { [IO.File]::WriteAllText($List, "nonsense"); $false }'
# The real Show-GuardWindow in the real, hidden guard. The window appears for a moment.
$visible = 'Add-Type -Namespace T -Name W -MemberDefinition ''[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr w);''
    function Show-GuardWindow { $w = [GuardNative]::GetConsoleWindow(); $was = [T.W]::IsWindowVisible($w); & $showWindow; Write-Record "VISIBLE before $was, after $([T.W]::IsWindowVisible($w))" }'
Case 'the guard really makes its window visible' "Silent, $L, Auto" '' -Hook "$kill; if (`$script:IsGuard) { $visible }" -Guard 'VISIBLE before False, after True'
Case 'killed, Auto refused: the guard sends Stop' "Silent, $L, Auto, Stop" '' -Hook $kill -Do 'if ($what -eq "Auto") { $S.Error = "no" }' -Guard 'proven'
Case 'killed, then a lock: the guard sends nothing' "Silent, $L" '' -Hook $kill -Do 'if ($S.Script.HasExited) { Stop-All; $S.State = "EmergencyHandoff" }' -Guard 'has the fans back, but BladeControl has locked'
Case 'killed, then a Dynamic: the guard sends nothing' "Silent, $L" '' -Hook $kill -Do 'if ($S.Script.HasExited) { Stop-All; Start-Session "foreign" ([DateTime]::UtcNow) }' -Guard 'did not start\. It lets go' -FanStays
Case 'killed, somebody chose another Fixed: it stays' "Silent, $L" '' -Hook $kill -Do 'if ($S.Script.HasExited) { $S.Rpm = 5000 }' -Guard 'Another Fixed' -FanStays
Case 'killed, somebody chose two speeds of the point mixed: it stays' "Balanced, $L" '' -List long-look-b -Hook $kill -Do 'if ($S.Script.HasExited) { $S.Rpm2 = 5000 }' -Guard 'Another Fixed' -FanStays
Case 'killed, Faulted and nothing to hand over: the guard ends too and shows itself' "Silent, $L, Stop, Stop, Stop" '' -Hook $kill -Do $deadEnd.Replace('$S.Looks -ge 3', '$S.Script.HasExited') -Guard 'WINDOW shown[\s\S]*NOT CERTAIN[\s\S]*was gone[\s\S]*NOT PROVEN' -FanStays
Case 'killed, and the guard cannot write its file' "Silent, $L, Auto" '' -Hook "$kill; if (`$script:IsGuard) { function Open-Record { throw 'disk full' } }"
Case 'hangs: the guard ends it and sends Auto' "Silent, $L, Auto" '' -Hook 'function Invoke-During { if ($script:Loops -eq 5) { Start-Sleep 100 }; $false }; $script:ShortGuard = 6' -Guard 'took too long[\s\S]*proven'
Case 'hangs between the two speeds: the guard ends it, no second speed' "Balanced, $L, Auto" '' -List long-look-b -Hook '$check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { & $check $Name $Wanted $Status $Fans; if ($Name -like "1, *") { Start-Sleep 100 } }; $script:ShortGuard = 6' -Guard 'took too long[\s\S]*proven'
Case 'killed before the press, somebody''s Dynamic runs: the guard leaves it' 'Balanced' '' -List session-dynamic -Hook $start2.Replace('DOIT', 'Start-Sleep 1; [Diagnostics.Process]::GetCurrentProcess().Kill()') -Do 'if ($S.Script.HasExited -and -not (Test-On)) { Start-Session "foreign" ([DateTime]::UtcNow) }' -Guard 'Nothing had been pressed, so no order was sent[\s\S]*may still be Balanced'
Case 'killed before the press, a fan in Manual: the guard sends nothing' 'Silent' '' -Hook $start2.Replace('DOIT', 'Start-Sleep 1; [Diagnostics.Process]::GetCurrentProcess().Kill()') -Do 'if ($S.Script.HasExited) { $S.Fan = "Manual" }' -Guard 'Nothing had been pressed, so no order was sent'
# A second start while the guard still works: refused, and it writes nothing. The guard gets a clear answer only after it.
Case 'killed: until its guard is done no other run starts' '^Silent, Fixed 2000/2000, Auto(, Stop)+$' '' -NoReader -Hook $kill -Guard 'proven' -Do 'if ($S.Script.HasExited -and -not $S.Second) {
        $null = New-Item -ItemType Directory "$($S.Dir)\second"; Copy-Item "$($S.Dir)\test-hooks.ps1" "$($S.Dir)\second"
        $S.Second = Start-Process "$PSHOME\powershell.exe" $S.Command.Replace("-OutFolder `"$($S.Dir)`"", "-OutFolder `"$($S.Dir)\second`"") -WindowStyle Hidden -PassThru; $null = $S.Second.Handle }
    if ($what -in "Auto", "Stop" -and -not $S.Second.HasExited) { $S.Error = "not yet" }' -Check { param($S, $text, $dir) $S.Second.ExitCode -eq 2 -and -not (Test-Path "$dir\second\*.txt") }
# Between "pressed" and our first byte nothing is ours. The older script took a Dynamic of that moment for its own.
$beforeByte = '$connect = ${function:Connect-Pipe}; function Connect-Pipe($Ms) { if ($script:Pressed -and $script:Pressed.WaitOne(0) -and -not $script:IsGuard) { [Diagnostics.Process]::GetCurrentProcess().Kill() }; & $connect $Ms }'
Case 'killed between "pressed" and the connection, somebody''s new Dynamic runs: no order' 'Balanced' '' -List session-dynamic -Hook $beforeByte -Do 'if ($S.Script.HasExited -and -not (Test-On)) { Start-Session "foreign" ([DateTime]::UtcNow) }' -Guard 'did not start\. It lets go' -FanStays
Case 'killed between "pressed" and the connection, somebody''s Dynamic is starting: no order' 'Balanced' '' -List session-dynamic -Hook $beforeByte -Do 'if ($S.Script.HasExited -and -not (Test-On)) { Start-Session "foreign" ([DateTime]::UtcNow); $S.State = "Starting" }' -Guard 'did not start\. It lets go' -FanStays
Case 'Dynamic: killed: the guard ends our session' 'Balanced, Start, Stop' '' -List session-dynamic -Hook $kill -Guard "our session '[0-9a-f-]{36}'[\s\S]*was gone[\s\S]*proven[\s\S]*may still be Balanced or Silent"
Case 'Dynamic: killed, another session runs: the guard leaves it' 'Balanced, Start' '' -List session-dynamic -Hook $kill -Do 'if ($S.Script.HasExited) { $S.Session = "foreign" }' -Guard 'did not start\. It lets go' -FanStays
Case 'Dynamic: killed between start and answer: the guard ends the new session' 'Balanced, Start, Stop' '' @{ KillOn = 'Start' } -List session-dynamic -Guard "our session ''[\s\S]*proven"
Case 'Dynamic: killed between start and answer, an older session runs: it stays' 'Balanced, Start' '' @{ KillOn = 'Start' } -List session-dynamic -Do 'if ($what -eq "Start") { $S.Error = "x"; Start-Session "foreign" ([DateTime]::UtcNow.AddHours(-1)) }' -Guard 'did not start\. It lets go' -FanStays
Case 'Dynamic: killed, it still starts: the guard waits, then Stop' 'Balanced, Start, Stop' '' @{ KillOn = 'Start' } -List session-dynamic -Do 'if ($S.Killed -and $S.GuardLooks -le 3 -and (Test-On)) { $S.State = "Starting" } elseif ($S.State -eq "Starting") { $S.State = "Running" }' -Guard 'proven' -Check { param($S) $S.GuardLooks -ge 5 }
Case 'Dynamic: killed, the service is silent: the guard waits for a first answer, then Stop' '^Balanced, Start(, Stop)+$' '' @{ KillOn = 'Start' } -List session-dynamic -Do 'if ($S.Killed -and $op -eq "GetRuntimeStatus" -and (Test-On)) { $S.Silent = 2200; if (-not $S.First) { $S.First = Get-Date } }; if ($what -eq "Stop" -and -not $S.StopAt) { $S.StopAt = Get-Date }' -Guard 'proven' -Check { param($S) ($S.StopAt - $S.First).TotalSeconds -ge 2.9 }
Case 'Dynamic: hangs: the guard ends it and sends Stop' 'Balanced, Start, Stop' '' -List session-dynamic -Hook 'function Invoke-During { if ($script:Loops -eq 5) { Start-Sleep 100 }; $false }; $script:ShortGuard = 4' -Guard 'took too long[\s\S]*proven'
# Rule: next point. A guard that did not end by itself counts against the point; it looks and sends nothing.
Case 'the last word to the guard is lost: it looks and sends no order, not complete' $all 'its guard \(process \d+\) did not end' -Hook $start2.Replace('DOIT', '$script:FansBack = New-Object Threading.ManualResetEvent $false').Replace('$r }', '$r }; function Test-KeyPressed { $false }') -Guard 'proven' -Code 3
Case 'the pipeline is stopped as by Ctrl+C: finally sends Auto' $all 'ENDED: it was interrupted' -Command 'stop ON Fixed 2000 RPM, 1'
Case 'the pipeline is stopped at the second speed: Auto, and not called a full time' $allB 'ENDED: it was interrupted' -List long-look-b -Command 'stop ON Fixed 5000 RPM, 1'
Case 'the pipeline is stopped in Dynamic: finally sends Stop' $earlyD 'ENDED: it was interrupted' -List session-dynamic -Command 'stop ON Dynamic, 1'

# The checks at the end of each part. Rule: check. What does not fit, or does not come, ends the point before the next order.
# What happens between the last look of a part and its CHECK.
$atEnd = '$watch = ${function:Watch-For}; function Watch-For([double]$Seconds, $Part, $Memory) { $w = & $watch $Seconds $Part $Memory; if (-not $w -and $Seconds) { DOIT }; $w }'
$fanQuestions = { param($S, $order) $from = $S.All.IndexOf($order); @($S.All.GetRange($from, [math]::Max(1, $S.All.IndexOf('Auto') - $from)) | Where-Object { $_ -eq 'GetFanState' }).Count }
$atCheck = 'if ($op -eq "GetFanState" -and $S.Watching) '
Case 'check: the answer about the fans does not come: no second speed' $allB1 'the check after Fixed 2000 RPM DIFFERS[\s\S]*the fan state did not come' -List long-look-b -Do "$atCheck { `$S.Silent = 2300 }" -Not 'READER AFTER' -Code 3 -Check { param($S) (& $fanQuestions $S $L) -eq 1 }
Case 'check: the answer about the fans is refused: no second speed' $allB1 'DIFFERS' -List long-look-b -Do "$atCheck { `$S.Error = 'no' }" -Code 3 -Check { param($S) (& $fanQuestions $S $L) -eq 1 }
Case 'check: the status does not come: the way back at once, no question about the fans' $allB1 'at Fixed 2000 RPM: BladeControl does not answer: no answer in time' -List long-look-b -Hook ($atEnd.Replace('DOIT', '$script:Checking = $true') + '; $ask = ${function:Ask}; function Ask([string]$Operation, [string]$Payload = "null", [double]$Seconds = 3, [scriptblock]$BeforeSending) { if ($script:Checking) { $script:Checking = $false; return [pscustomobject]@{ Good = $false; Data = $null; Raw = ""; Error = "no answer in time" } }; & $ask $Operation $Payload $Seconds $BeforeSending }') -Code 3 -Check { param($S) (& $fanQuestions $S $L) -eq 0 }
Case 'check: a hot status: Auto at once, before any question about the fans' $all 'at Fixed 2000 RPM: GPU at 70' -Hook $atEnd.Replace('DOIT', '$null = Ask "TestSignal"') -Do "if (`$op -eq 'TestSignal') { `$S.Gpu = 70 }; if (`$op -eq 'GetRuntimeStatus' -and `$S.Gpu -eq 70 -and -not `$S.HotAt) { `$S.HotAt = Get-Date }; if (`$what -eq 'Auto') { `$S.AutoAt = Get-Date }; $atCheck { `$S.Silent = 1900 }" -Not 'the check after' -Code 3 -Check { param($S)
    (& $fanQuestions $S $L) -eq 0 -and ($S.AutoAt - $S.HotAt).TotalSeconds -lt 1.5 }
Case 'check: the script stands still during the last one: not complete' "Balanced, $H, Auto, $M" 'at Fixed 5000 RPM: this script stood still' -List short-look -Hook '$check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { & $check $Name $Wanted $Status $Fans; if ($Name -like "1, F*") { Start-Sleep 4 } }' -Code 3
Case 'check: one fan is not in Manual: no change of mode' $earlyF "Fans is 'Auto/Auto', not 'Manual/Manual'" -List session-fixed -Do "$atCheck { `$S.FanSays = 'Auto' }; if (`$what -eq 'Auto') { `$f = New-Object IO.FileStream(`"`$(`$S.Dir)\fan-run.txt`", 'Open', 'Read', 'ReadWrite'); `$S.Before = (New-Object IO.StreamReader(`$f)).ReadToEnd(); `$f.Dispose() }" -Code 3 -Check { param($S) $S.Before -match 'ON Fixed' -and $S.Before -notmatch 'DIFFERS|FANS, answer' }   # written only after the order
Case 'check: one odd answer about the fans: asked once more, goes on' $allB $done -List long-look-b -Do "$atCheck { `$S.Odd++; if (`$S.Odd -eq 1) { `$S.FanSays = 'Auto' } }"
Case 'check: another mode of one half: ends' $allB1 "Mode is 'Balanced/Silent'" -List long-look-b -Do 'if ($op -eq "GetFanState" -and $S.Watching) { $S.OddZone = "Silent" } else { $S.OddZone = $null }' -Code 3
Case 'check: Dynamic has given the fans away: ends' $earlyD "Fans is 'Auto/Auto'" -List session-dynamic -Do 'if ($op -eq "GetFanState" -and $S.State -eq "Running") { $S.FanSays = "Auto" }' -Code 3
Case 'check at the end: the status does not come: not complete' $all 'Check at the end: DIFFERS: [^\n]*the status did not come' -Hook '$ask = ${function:Ask}; function Ask([string]$Operation, [string]$Payload = "null", [double]$Seconds = 3, [scriptblock]$BeforeSending) { if ($script:Checking) { $script:Checking = $false; return [pscustomobject]@{ Good = $false; Data = $null; Raw = ""; Error = "no answer in time" } }; & $ask $Operation $Payload $Seconds $BeforeSending }; $check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { if ($Name -eq "at the end") { $script:Checking = $true }; & $check $Name $Wanted $Status $Fans }' -Code 3
Case 'check after the way back: another mode' "Silent, $L, Auto" "check the way back DIFFERS: Mode is" -Do 'if ($what -eq "Auto") { $S.Mode = "Balanced" }' -Code 3

# The look directly before the second order.
$before2 = 'if ($S.Rpm -eq 2000 -and $S.All.Contains("CheckDone")) '
foreach ($one2 in @{ N = 'raised'; D = '{ $S.Raised = 5000 }'; W = 'BladeControl raised' }, @{ N = 'CPU 90'; D = '{ $S.Cpu = 90 }'; W = 'CPU at 90' }, @{ N = 'not watched any more'; D = '{ $S.Watching = $false }'; W = 'nobody watches it' },
    @{ N = 'no answer'; D = '{ if ($op -eq "GetRuntimeStatus" -and $S.Watching) { $S.Silent = 1800 } }'; W = 'does not answer' }) {
    Case "the look before the second speed: $($one2.N): no second speed" $allB1 "at Fixed 2000 RPM: .*$($one2.W)" -List long-look-b -Hook $checkDone -Do ($before2 + $one2.D) -Code 3 }
Case 'the look before the second speed: Fixed is off: no second speed, no Auto' "Balanced, $L, $M" 'Fixed is not on' -List long-look-b -Hook $checkDone -Do ($before2 + '{ Stop-All }') -Code 3
Case 'the look before the second speed: other speeds: left alone' "Balanced, $L" 'at Fixed 2000 RPM: somebody chose other speeds' -List long-look-b -Hook $checkDone -Do ($before2 + '{ $S.Rpm = 3000 }') -FanStays -Code 4
Case 'the second speed: the service was restarted at the change' $allB 'at Fixed 5000 RPM: the service was restarted' -List long-look-b -Do 'if ($S.Rpm -eq 5000) { $S.Session = "x" }' -Code 3
Case 'the look before the second speed: a key: no second speed' $allB1 'at Fixed 2000 RPM: a key was pressed' -List long-look-b -Hook '$check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { & $check $Name $Wanted $Status $Fans; if ($Name -like "1, *") { $script:Key = $true } }; function Invoke-During { [bool]$script:Key }' -Code 3
Case 'the look before the second speed: a stand-still: no second speed' $allB1 'at Fixed 2000 RPM: this script stood still' -List long-look-b -Hook '$watch = ${function:Watch-For}; function Watch-For([double]$Seconds, $Part, $Memory) { if (-not $Seconds) { Start-Sleep 4 }; & $watch $Seconds $Part $Memory }' -Code 3
Case 'check: a stand-still after the first part: no second speed' $allB1 'at Fixed 2000 RPM: this script stood still' -List long-look-b -Hook '$check = ${function:Add-Check}; function Add-Check($Name, $Wanted, $Status, $Fans) { & $check $Name $Wanted $Status $Fans; if ($Name -like "1, *") { Start-Sleep 4 } }' -Code 3

# The change of mode while a point is on.
# Rule: change of mode. It waits for the service's own verdict, asks a refused change once more, and then ends the point.
$refuse = '$S.Outcome = "Refused"; $S.Words = "Too warm"'
Case 'change of mode: not allowed for a while: waits, then goes on' $allD $done -List session-dynamic -Do 'if ((Test-On) -and -not $S.All.Contains("Silent")) { $S.Allows = if ($S.Looks -lt 18) { "TooWarm" } else { "Allowed" } }' -Hook '$script:T.ChangeWait = 6' -Check { param($S, $text) $S.Looks -ge 18 -and $text -match 'CHECK 1, Dynamic [\s\S]*WAITING for mode Silent' }
Case 'change of mode: the file cannot be written while it waits: ends' $earlyF '' -List session-fixed -Hook ('$script:T.ChangeWait = 60; $switch = ${function:Switch-Mode}; function Switch-Mode($Before, $Part, $Memory) { ' + $lock + '; & $switch $Before $Part $Memory }') -Do '$S.Allows = "TooWarm"' -Code 3
foreach ($word in 'TooWarm', 'CannotTell', '') { Case "change of mode: the verdict stays '$word': ends, no change is sent" $earlyF 'did not allow the change to mode Silent in time' -List session-fixed -Do "`$S.Allows = '$word'" -Code 3 }
Case 'change of mode: refused once: asked once more, not counted' "Balanced, $G, Silent, Silent, Balanced, Auto, $M" $done -List session-fixed -Do "if (`$what -eq 'Silent' -and -not `$S.Once) { `$S.Once = `$true; $refuse }" -Check { param($S) $S.Count -eq 11 }
Case 'change of mode: refused twice: ends, the old mode is put back' "Balanced, Start, Silent, Silent, Stop, $M" 'the change to mode Silent did not work: Too warm[\s\S]*old mode is back' -List session-dynamic -Do "if (`$what -eq 'Silent') { $refuse }" -Code 3
Case 'change of mode: the way back to Balanced is refused twice: old mode back from Silent' "Balanced, $G, Silent, Balanced, Balanced, Auto, $M" 'the change to mode Balanced did not work[\s\S]*old mode is back' -List session-fixed -Do "if (`$what -eq 'Balanced' -and (Test-On)) { $refuse }" -Code 3
Case 'change of mode: heat while it waits ends the point' $earlyD 'CPU at 95 degrees or more 3' -List session-dynamic -Do 'if (Test-On) { $S.Allows = "TooWarm"; $S.Cpu = 95 }' -Hook '$script:Short = 0, 1, 1; $script:T.Warm = 9' -Code 3
Case 'change of mode: the waiting counts for all changes of a point together' "Balanced, $G, Silent, Auto, $M" 'did not allow the change to mode Balanced in time' -List session-fixed -Hook '$script:T.ChangeWait = 3; $script:T.Stall = 9' -Do 'if (Test-On) { if ($S.OnLooks -eq 9) { $S.WaitFrom = Get-Date }; $S.Allows = if ($S.All.Contains("Silent")) { if (-not $S.SilentAt) { $S.SilentAt = Get-Date }; if (((Get-Date) - $S.SilentAt).TotalSeconds -lt 3.6) { "TooWarm" } else { "Allowed" } } elseif ($S.WaitFrom -and ((Get-Date) - $S.WaitFrom).TotalSeconds -gt 2) { "Allowed" } else { "TooWarm" } }' -Code 3
Case 'change of mode: slow: goes on' $allD $done -List session-dynamic -Do 'if ($what -eq "Silent") { $S.Slow = 1800 }' -Hook '$script:T.Order = 5'
Case 'change of mode: slow, and an old time stamp after it: goes on' $allD $done -List session-dynamic -Do 'if ($what -eq "Silent") { $S.Slow = 1800; $S.StampStands = $true; $S.Then = $S.Looks + 2 }; if ($S.Looks -eq $S.Then) { $S.StampStands = $false }' -Hook '$script:T.Order = 5'
Case 'change of mode: fails: counted, ends, old mode back' "Balanced, $G, Silent, Auto, $M" 'the change to mode Silent did not work[\s\S]*old mode is back' -List session-fixed -Do 'if ($what -eq "Silent") { $S.Outcome = "Failed" }' -Check { param($S) $S.Count -eq 10 } -Code 3
Case 'change of mode: the answer is lost, done: old mode back' "Balanced, Start, Silent, Stop, $M" 'did not work: no answer[\s\S]*old mode is back' -List session-dynamic -Do 'if ($what -eq "Silent") { $S.Silent = 2500 }' -Code 3
Case 'change of mode: the answer is lost, not done: old mode back' "Balanced, Start, Silent, Stop, $M" 'did not work: no answer[\s\S]*old mode is back' -List session-dynamic -Do 'if ($what -eq "Silent") { $S.Silent = 2500; $S.Error = "x" }' -Code 3
Case 'change of mode: somebody else changes it after ours: not put back' "Balanced, $G, Silent, Auto" 'somebody changed the mode[\s\S]*NOT put back' -List session-fixed -Do 'if ($S.All.Contains("Silent") -and $S.Mode -eq "Silent") { $S.After++; if ($S.After -eq 3) { $S.Mode = "Custom"; $S.CpuLevel = "High"; $S.Count++ } }' -Code 3
Case 'the verdict is null before a point: the order goes at once' $all $done -Do '$S.Allows = $null'

# One odd answer about the mode: asked once more after a while, never more often, never an order again.
$asks = { param($text, $second) ([regex]::Matches($text, 'MODE, answer 2 ').Count -eq $second) }
$odd = { param($when, $odd, $right, $howMany = 1) "if (`$op -eq 'LookAtPerformanceState') { if ($when) { `$S.N++; if (`$S.N -le $howMany) { $odd } else { $right } } else { $right } }" }
foreach ($o in @{ N = 'one half Balanced'; O = '$S.OddZone = "Balanced"'; R = '$S.OddZone = $null' }, @{ N = '0 RPM'; O = '$S.ModeRpm = 0'; R = '$S.ModeRpm = 3500' }, @{ N = 'level Low'; O = '$S.OddLevel = $true'; R = '$S.OddLevel = $false' }) {
    Case "odd mode answer, $($o.N), after the change of mode: goes on" "$M, $V, Auto, Balanced" $done @{ Mode = 'Balanced' } -List $a3 -Do (& $odd '$S.Count -eq 8 -and -not $S.Orders.Contains("Auto")' $o.O $o.R) -Check { param($S, $text) & $asks $text 1 }
}
Case 'odd mode answer at the very first look: goes on' $all $done -Do (& $odd '$true' '$S.OddZone = "Balanced"' '$S.OddZone = $null')
Case 'a Low at the very first look that is not true: the right one is put back' "Silent, $L, Auto, Custom High/High" "before: Custom \(CPU High, GPU High\)[\s\S]*$done" @{ CpuLevel = 'High'; GpuLevel = 'High' } -Do (& $odd '$true' '$S.OddLevel = $true' '$S.OddLevel = $false')
Case 'odd mode answer directly before the press: goes on' "$M, $V, Auto, Balanced" $done @{ Mode = 'Balanced' } -List $a3 -Do ('if ($op -eq "GetTelemetrySample") { $S.Calm = $true }; ' + (& $odd '$S.Calm' '$S.OddZone = "Balanced"' '$S.OddZone = $null'))
Case 'odd mode answer when the old mode is put back: goes on, ordered once' "$M, $V, Auto, Balanced" "old mode is back: Balanced[\s\S]*$done" @{ Mode = 'Balanced' } -List $a3 -Do (& $odd '$S.Orders[-1] -eq "Balanced"' '$S.OddZone = "Custom"' '$S.OddZone = $null')
Case 'two odd mode answers after the change of mode: ends' "$M, Balanced" 'did not come on' @{ Mode = 'Balanced' } -List $a3 -Do (& $odd '$S.Count -eq 8' '$S.OddZone = "Balanced"' '$S.OddZone = $null' 2) -Not 'READER' -Code 3
Case 'two odd mode answers directly before the press: nothing is pressed' "$M, Balanced" 'could not be put back at the end' @{ Mode = 'Balanced' } -List $a3 -Do ('if ($op -eq "GetTelemetrySample") { $S.Calm = $true }; ' + (& $odd '$S.Calm' '$S.OddZone = "Balanced"' '$S.OddZone = $null' 2)) -Code 3
Case 'after a way back without the proof the mode is asked once each time' "Silent, $L" 'did not start\. It lets go' -Do 'if ($S.Looks -eq 3) { Stop-All; Start-Session "foreign" ([DateTime]::UtcNow) }; if ($S.State -eq "Running") { $S.OddZone = "Balanced" }' -FanStays -Code 4 -Check { param($S, $text) ($text -split 'ENDED:')[1] -notmatch 'MODE, answer 2' }

# The readings after a point: up to three with one clock, a further one only after good or few and only with the proof.
$reads = { param($text) [regex]::Matches($text, 'READER AFTER: made-up reading\r').Count }
Case 'readings: few, few, good: all three are taken' $all "Reading AFTER: few[\s\S]*FEWER THAN FIVE[\s\S]*$done" -Hook "`$global:WordsAfter = 'few', 'few', 'good'" -Check { param($S, $text) (& $reads $text) -eq 3 }
foreach ($word in 'failed', 'not free', 'throws', 'strange') { Case "readings: the first after it is '$word': no second one, not complete" $all "VERDICT: not complete\. Point 1: the first reading after it" -Hook "`$global:WordsAfter = '$word', 'good', 'good'" -Code 3 -Check { param($S, $text) (& $reads $text) -eq 1 } }
Case 'readings: the second failed: no third one, the point counts' $all $done -Hook "`$global:WordsAfter = 'good', 'failed', 'good'" -Check { param($S, $text) (& $reads $text) -eq 2 }
Case 'readings: the second throws: no third one, the point counts' $all $done -Hook "`$global:WordsAfter = 'good', 'throws', 'good'" -Check { param($S, $text) (& $reads $text) -eq 2 }
$after1 = '$read = ${function:Read-RealSpeed}; function Read-RealSpeed([switch]$Before) { & $read -Before:$Before; if (-not $Before -and -not $script:Told) { $script:Told = $true; $null = Ask "TestSignal" } }'
Case 'readings: a fan in Manual after the first: no second one' "Silent, $L, Auto" 'not proven any more[\s\S]*VERDICT: not proven' -Hook $after1 -Do 'if ($op -eq "TestSignal") { $S.Fan = "Manual" }' -Code 4 -FanStays -Check { param($S, $text) (& $reads $text) -eq 1 }
Case 'readings: no answer to the proof after the first: no second one' $all 'not proven any more' -Hook $after1 -Do 'if ($op -eq "TestSignal") { $S.Next = $true } elseif ($op -eq "GetRuntimeStatus" -and $S.Next) { $S.Next = $false; $S.Error = "no" }' -Check { param($S, $text) (& $reads $text) -eq 1 }
Case 'readings: another Fixed after the first: no second one' "Silent, $L, Auto" 'not proven any more[\s\S]*VERDICT: not proven' -Hook $after1 -Do 'if ($op -eq "TestSignal") { Set-Foreign 3000 }' -Code 4 -FanStays -Check { param($S, $text) (& $reads $text) -eq 1 }
Case 'readings: nothing is ordered before the last one has ended' $all $done -Hook '$read = ${function:Read-RealSpeed}; function Read-RealSpeed([switch]$Before) { $null = Ask "ReadingBegins"; & $read -Before:$Before; $null = Ask "ReadingEnds" }' -Check { param($S)
    $from = $S.All.IndexOf('Auto') + 1; $to = $S.All.LastIndexOf('ReadingEnds'); $part = $S.All.GetRange($from, $to - $from + 1)
    @($part | Where-Object { $_ -eq 'ReadingEnds' }).Count -eq 3 -and -not ($part | Where-Object { $_ -notin 'ReadingBegins', 'ReadingEnds', 'GetRuntimeStatus', 'GetFanState' }) -and ($part -join ',') -notmatch 'ReadingBegins,(?!ReadingEnds)' }
Case 'readings: 0/0 is shown, nothing is concluded' $all "s after Auto +fan 1: 0 +fan 2: 0[\s\S]*$done" -Command 'zero reader'
Case 'without a reader: complete, without the real speed' $all "The real speed of the fans is not read[\s\S]*Complete, without the real speed: it was not read\.\r\n[^\n]*$done" -NoReader -Not 'READER|Reading'

# More than one point.
$p1 = 'Fixed 3000/3000, Auto'; $p2 = 'Fixed 4500/4500'
$second = { param($what) "function Invoke-During { if (`$script:P.Point.Number -eq 2 -and `$script:Loops -gt 20) { $what }; `$false }" }
Case 'points: the second ends by heat: no third, the table shows both' "$p1, $p2, Auto" 'Point 2: at Fixed 4500 RPM: CPU at 95[\s\S]*1 +Custom[^\n]* 3 +|VERDICT: not complete' -List curves-a -Do 'if ($S.Rpm -eq 4500) { $S.Cpu = 95; $S.Raised = 4500 }' -Code 3 -Not 'POINT 3' -Check { param($S, $text)
    $text -match 'SCREEN +1 +Custom \(CPU Medium, GPU Low\) +Fixed 3000 [\d.,]+ +\d[^\n]* 2 of 2 +4700/4800 +[\d.,]+ s: 4700/4800 +[\d.,]+ s: 4700/4800 [^\n]* 65 +45 +nothing' -and $text -match 'SCREEN +2 +Custom[^\n]* 1 of 2 [^\n]* 95 +45 +at Fixed 4500' -and $text -match 'Only 2 of 5 points were begun' }
Case 'points: a lock in the second: no third, no order after it' "$p1, $p2" 'Point 2: [\s\S]*VERDICT: not proven' -List curves-a -Do 'if ($S.Rpm -eq 4500 -and $S.OnLooks -gt 3) { Stop-All; $S.State = "EmergencyHandoff"; $S.Emergency = "x" }' -Code 4 -Not 'POINT 3'
Case 'points: the first is Faulted and stopped: no second' 'Fixed 3000/3000, Stop' "BladeControl says 'Faulted'[\s\S]*$notDone" -List $two -Do 'if ($S.Looks -eq 3 -and $S.Watching) { $S.Watching = $false; $S.State = "Faulted" }' -Code 3 -Not 'POINT 2'
Case 'points: somebody else''s Fixed between two: no order' $p1 'Point 2: Fixed or Dynamic is on' -List $two -Hook '$save = ${function:Save-Events}; function Save-Events { & $save; if (-not $script:Told) { $script:Told = $true; $null = Ask "TestSignal" } }' -Do 'if ($op -eq "TestSignal") { Set-Foreign 3000 }' -FanStays -Code 4
Case 'points: a failure that the service reports after the first: no second' $p1 'Point 1: BladeControl reports a failure: slow' -List $two -Do 'if ($what -eq "Auto") { $S.Failure = "slow" }' -Code 3 -Not 'POINT 2'
Case 'points: the first reading after the first point failed: no second' $p1 "Point 1: the first reading after it: 'failed'" -List $two -Hook "`$global:WordsAfter = 'failed', 'good', 'good'" -Code 3 -Not 'POINT 2'
Case 'points: another count of mode changes after the first: no second' $p1 'another number of mode changes' -List $two -Do 'if ($what -eq "Auto") { $S.Count++ }' -Code 3 -Not 'POINT 2'
Case 'points: an event is missing after the first: no second' $p1 'Point 1: the events have a gap after number \d+' -List $two -Do 'if ($what -eq "Auto") { $S.LostEvent = $S.Total - 1 }' -Code 3 -Not 'POINT 2'
Case 'points: another build after the first: no second' $p1 "Point 1: the service is now build 'x'" -List $two -Do 'if ($what -eq "Auto") { $S.Build = "x" }' -Code 3 -Not 'POINT 2'
Case 'points: the check after the first way back differs: no second' $p1 'Point 1: check the way back DIFFERS' -List $two -Do 'if ($what -eq "Auto") { $S.OddZone = "Silent" }' -Code 3 -Not 'POINT 2'
Case 'points: not enough time left for the second' $p1 'Point 2: it could end later than 8\.6\d* minutes after the start, so it was not begun' -List $two -Hook '$script:T.RunMax = 516' -Code 3
Case 'points: a fault in the second is not covered by the first' $p1 'Point 2: nothing was pressed: fault in this script: broken|Fault in this script: broken' -List $two -Hook '$calm = ${function:Wait-Calm}; function Wait-Calm { if ($script:P.Point.Number -eq 2) { throw "broken" }; & $calm }' -Code 3 -Check { param($S, $text) $text -match 'Point 2: it was interrupted' }
Case 'points: the second is killed: its own guard sends Auto' "$p1, $p2, Auto" 'POINT 2' -List $two -Hook (& $second '[Diagnostics.Process]::GetCurrentProcess().Kill()') -Guard 'was gone[\s\S]*proven' -Check { param($S, $text, $dir) (Get-ChildItem $dir -Filter guard-*.txt).Count -eq 2 }
Case 'points: a guard that does not go: no second, and it is not ended' $p1 'Point 1: its guard \(process \d+\) did not end' -List $two -Hook '$work = ${function:Invoke-Guard}; function Invoke-Guard { & $work; Start-Sleep 12 }' -Code 3 -Not 'POINT 2'
Case 'points: a guard that ends with another code: no second' $p1 'Point 1: its guard ended with code 7' -List $two -Hook '$work = ${function:Invoke-Guard}; function Invoke-Guard { & $work; $script:ExitCode = 7 }' -Code 3 -Not 'POINT 2'
Case 'points: the old mode comes only at the end' "Silent, $L, Auto, Balanced, $L, Auto, $M" $done -List 'mode Silent|fixed 2000 for 90|mode Balanced|fixed 2000 for 90'
# A real key press in the script's own window, once while a point is on and once during the last reading of the first point.
$typeKey = @'
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class Typed {
    [StructLayout(LayoutKind.Explicit)] struct Rec { [FieldOffset(0)] public short Kind; [FieldOffset(4)] public int Down; [FieldOffset(8)] public short Count; [FieldOffset(10)] public short Key; [FieldOffset(12)] public short Scan; [FieldOffset(14)] public char Sign; [FieldOffset(16)] public int State; }
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool WriteConsoleInputW(IntPtr h, Rec[] r, int n, out int done);
    public static bool Press() { int n; return WriteConsoleInputW(GetStdHandle(-10), new[] { new Rec { Kind = 1, Down = 1, Count = 1, Key = 32, Sign = (char)32 } }, 1, out n) && n == 1; } }'
${function:Test-KeyPressed} = $realKeys
'@
Case 'a real key press during Fixed' $all "TYPED True[\s\S]*at Fixed 2000 RPM: a key was pressed" -Hook ($typeKey + "`n" + '$stop = ${function:Get-StopReason}; function Get-StopReason($Status, $Part, $Memory) { if ($script:Typed++ -eq 3) { Write-Record "TYPED $([Typed]::Press())" }; & $stop $Status $Part $Memory }') -Code 3
Case 'a real key press during the last reading of the first point: no second' $p1 "TYPED True[\s\S]*Point 2: a key was pressed" -List $two -Hook ($typeKey + "`n" + '$read = ${function:Read-RealSpeed}; function Read-RealSpeed([switch]$Before) { if (-not $Before -and $script:Typed++ -eq 2) { Write-Record "TYPED $([Typed]::Press())" }; & $read -Before:$Before }') -Code 3

# Complete only if everything agrees.
Case 'events: an old gap that the service tells of: complete' $all "EVENTS the service says GapDetected[\s\S]*$done" @{ OldGap = $true; LostEvent = 466 }
Case 'events: a new gap: not complete' $all 'the events have a gap after number 4\d\d' -Do 'if ($what -eq "Auto") { $S.LostEvent = $S.Total }' -Code 3
Case 'events: no answer: not complete' $all "VERDICT: not complete\. Point 1: the events were not all saved" -Do 'if ($op -eq "GetRuntimeEvents") { $S.Error = "no" }' -Code 3
Case 'events: announced, but none come: not complete' $all 'newer events were announced' -Do 'if ($op -eq "GetRuntimeEvents") { $p.AfterSequence = $S.Total }' -Code 3
Case 'events: the numbers went back: not complete' $all 'the numbers of the events went back' -Do 'if ($op -eq "GetRuntimeEvents") { $S.Total = 5 }' -Code 3
Case 'events: never while something is on' "Silent, $L" 'not asked for while Fixed or Dynamic may be on' -Do 'if ($S.Looks -eq 3) { $S.Rpm = 3000 }' -FanStays -Code 4 -Check { param($S) -not $S.All.Contains('GetRuntimeEvents') }
Case 'events: they begin with the first look after the yes' $all $done -Hook 'function Read-Yes { $null = Ask "TestSignal"; "yes" }' -Do 'if ($op -eq "TestSignal") { $S.Total = 900 }' -Check { param($S, $text, $dir) (([IO.File]::ReadAllText("$dir\events.jsonl") -split "`n")[0] | ConvertFrom-Json).Data.Events[0].Sequence -eq 901 }
Case 'verdict: the old mode is refused: not complete' $all "NOT put back[\s\S]*VERDICT: not complete\. The mode is 'Silent'" -Do 'if ($what -like "Custom*") { $S.Outcome = "Refused" }' -Code 3
Case 'verdict: a failure that the service reports' $all 'BladeControl reports a failure: slow' -Do 'if ($what -eq "Auto") { $S.Failure = "slow" }' -Code 3
Case 'verdict: another build at the end' $all 'the service is now build' -Do 'if ($what -like "Custom*") { $S.Build = "x" }' -Code 3
Case 'verdict: a mode change of somebody else at the end' $all 'counts another number' -Do 'if ($what -like "Custom*") { $S.Count++ }' -Code 3
Case 'verdict: a fan in Manual at the end: not proven' $all 'VERDICT: not proven' -Do 'if ($S.Orders -contains "Custom Medium/Low" -and $op -eq "GetFanState") { $S.Fan = "Manual" }' -Code 4 -FanStays
Case 'verdict: locked at the end: not proven' $all 'VERDICT: not proven' -Do 'if ($op -eq "GetRuntimeEvents") { $S.State = "EmergencyHandoff"; $S.Emergency = "x" }' -Code 4
Case 'verdict: an emergency at the end, though the state is Stopped: not proven' $all 'VERDICT: not proven' -Do 'if ($op -eq "GetRuntimeEvents") { $S.Emergency = "x" }' -Code 4
Case 'verdict: a fault inside the last steps: the code stays 4' $all 'FAULT broken\r\n$' -Hook 'function Show-Verdict { throw "broken" }' -Code 4
Case 'verdict: Ctrl+C is still a key while it is worked out' $all "CTRL-C IS A KEY True[\s\S]*$done" -Hook '$verdict = ${function:Show-Verdict}; function Show-Verdict([string]$Ended) { Write-Record "CTRL-C IS A KEY $([Console]::TreatControlCAsInput)"; & $verdict $Ended }' -Code 0
Case 'verdict: after a fault inside the last steps Ctrl+C is an interrupt again' $all 'CTRL-C IS A KEY False[\s\S]*FAULT broken\r\n$' -Hook 'function Show-Verdict { throw "broken" }; $run = ${function:Invoke-Run}; function Invoke-Run { try { & $run } finally { Write-Record "CTRL-C IS A KEY $([Console]::TreatControlCAsInput)" } }' -Code 4
Case 'verdict: a fault in the old mode''s way back: said, the rest is done' "Silent, $L, Auto" 'Not done: broken[\s\S]*VERDICT: not complete' -Hook 'function Restore-Mode { throw "broken" }' -Code 3
Case 'verdict: the last status cannot be saved: not complete' $all 'VERDICT: not complete\. Not done: disk full' -Hook 'function Save-LastStatus { throw "disk full" }' -Code 3
Case 'a fault while Fixed is on: Auto' $all 'fault in this script: broken' -Hook '$script:Hits = 0; $stop = ${function:Get-StopReason}; function Get-StopReason($Status, $Part, $Memory) { if ($script:Hits++ -eq 3) { throw "broken" }; & $stop $Status $Part $Memory }' -Code 3

# ---------- Running them ----------
function Start-Case($c, [int]$number) {
    $pipe = 'BladeControl.Tests.' + [guid]::NewGuid(); $dir = Join-Path $runFolder ('{0:000}' -f $number)
    $null = New-Item -ItemType Directory -Force -Path $dir
    [IO.File]::WriteAllText("$dir\test-hooks.ps1", "$hooks`n$($c.Hook)")
    $S = [hashtable]::Synchronized(@{ Pipe = $pipe; End = $false; Do = $c.Do; Orders = (New-Object Collections.ArrayList); All = (New-Object Collections.ArrayList); Faults = (New-Object Collections.ArrayList); Connections = 0
        Build = $testBuild; State = 'Stopped'; Emergency = $null; EmergencyField = $true; Failure = $null; Session = '11111111-2222-3333-4444-555555555555'; Start = '2026-01-01T00:00:00+00:00'; HandOver = $false; Watching = $false; Rpm = $null; Rpm2 = $null
        Raised = $null; EndedBecause = $null; Limits = @{ FullFans = 90; HandsOverIfItStays = 95; HandsOverAtOnce = $null; SlowsDownAt = 100 }; Allows = 'Allowed'; Mode = 'Custom'; CpuLevel = 'Medium'; GpuLevel = 'Low'; AtStart = @('Medium', 'Low')
        Dog = $null; Dog2 = $null; Fan = 'Auto'; FanSays = $null; OneFan = $false; KeepsManual = $false; Target = $null; Count = 7; Cpu = 65; Gpu = 45; Health = 'Healthy'; Tick = 0; Total = 466; LostEvent = 0; OldGap = $false
        StampStands = $false; ModeRpm = 3500; OddZone = $null; OddLevel = $false; Looks = 0; OnLooks = 0; GuardLooks = 0; Stops = 0; Presses = 0; Away = 0; KillOn = 'nothing at all'; Killed = $false; Words = 'made up'; Script = $null; Dir = $dir; OddAnswer = ''; LastAt = $null; Rest = 0; Second = $null })
    foreach ($k in $c.State.Keys) { $S[$k] = $c.State[$k] }
    $list = "$PSScriptRoot\lists\$($c.List).txt"
    if ($c.List -match '\|') { $list = "$dir\list.txt"; [IO.File]::WriteAllText($list, ($c.List -replace '\|', "`n")) }
    $kind, $rest = $c.Command -split ' ', 2; $script = $engine; $other = $null; $reader = "$dir\reader.ps1"
    [IO.File]::WriteAllText($reader, $madeUpReader)
    if ($c.Command -eq 'zero reader') { [IO.File]::WriteAllText($reader, $madeUpReader.Replace('4700', '0').Replace('4800', '0')) }
    if ($c.Command -eq 'no function') { [IO.File]::WriteAllText($reader, 'function Get-Other { 1 }') }
    if ($c.Command -eq 'other reader') { $reader = "$runFolder\reader.ps1"; [IO.File]::WriteAllText($reader, $madeUpReader) }
    if ($c.Command -eq 'wrong sum') { [IO.File]::WriteAllText($reader, "[IO.File]::WriteAllText('$dir\fan-run.txt', 'loaded')") }
    if ($c.Command -eq 'copied') { $script = "$dir\copy.ps1"; Copy-Item $engine $script }
    if ($c.Command -eq 'used folder') { [IO.File]::WriteAllText("$dir\fan-run.txt", '') }
    if ($c.Command -eq 'locked') { $other = New-Object Threading.Mutex($false, "Global\BladeControl.ShortLook.$pipe") }
    $sum = if ($c.Command -eq 'wrong sum') { 'ab' * 32 } else { (Get-FileHash $reader -Algorithm SHA256).Hash }
    $list = if ($c.Command -eq 'missing list') { "$dir\none.txt" } else { $list }
    $line = "-OutFolder `"$dir`" -TestPipe $pipe $($c.More)"
    if ($c.Command -ne 'no list') { $line += " -List `"$list`"" }
    if ($c.Command -ne 'no build') { $line += " -Build `"$testBuild`"" }
    if (-not $c.NoReader) { $line += " -Reader `"$reader`"" }
    if (-not $c.NoReader -and $c.Command -ne 'reader without sum') { $line += " -ReaderSha256 $sum" }
    $command = "-NoProfile -ExecutionPolicy Bypass -File `"$script`" $line"
    if ($kind -eq 'stop') {   # stops the running pipeline from outside, as Ctrl+C does
        $wrap = "`$p = [powershell]::Create(); `$null = `$p.AddScript('& ''$script'' $($line -replace '"', "''")'); `$null = `$p.BeginInvoke()
            while (-not (Test-Path '$dir\fan-run.txt') -or -not ((Get-Content '$dir\fan-run.txt') -match '$rest')) { Start-Sleep -Milliseconds 50 }; `$p.Stop()"
        [IO.File]::WriteAllText("$dir\wrap.ps1", $wrap); $command = "-NoProfile -ExecutionPolicy Bypass -File `"$dir\wrap.ps1`""
    }
    $ps = [powershell]::Create(); $null = $ps.AddScript($service.ToString()).AddArgument($S); $null = $ps.BeginInvoke()
    if ($kind -eq 'redirected') {
        $how = New-Object Diagnostics.ProcessStartInfo("$PSHOME\powershell.exe", $command); $how.UseShellExecute = $false; $how.RedirectStandardInput = $true; $how.CreateNoWindow = $true
        $process = [Diagnostics.Process]::Start($how); $process.StandardInput.Close()
    } else { $process = Start-Process "$PSHOME\powershell.exe" $command -WindowStyle Hidden -PassThru }
    $null = $process.Handle; $S.Command = $command; $S.Script = $process; $script:begun += [pscustomobject]@{ Id = $process.Id; At = $process.StartTime }
    [pscustomobject]@{ Case = $c; S = $S; Service = $ps; Process = $process; Dir = $dir; Other = $other; Guards = @(); Clock = [Diagnostics.Stopwatch]::StartNew() }
}
# The text of a file that another process may still be writing.
function Read-Text($path) {
    if (-not (Test-Path -LiteralPath $path)) { return '' }
    $file = New-Object IO.FileStream($path, 'Open', 'Read', 'ReadWrite, Delete')
    try { (New-Object IO.StreamReader($file)).ReadToEnd() } finally { $file.Dispose() }
}
function Get-GuardProcess($r) {
    $text = try { Read-Text "$($r.Dir)\fan-run.txt" } catch { '' }   # a case can lock its end
    foreach ($m in [regex]::Matches($text, '  GUARD PROCESS (\d+),')) { Get-Process -Id ([int]$m.Groups[1].Value) -ErrorAction SilentlyContinue | Where-Object { -not $_.HasExited -and $_.StartTime -gt $r.Process.StartTime } }
}
function Complete-Case($r, [bool]$late) {
    $c = $r.Case; $r.S.End = $true; $text = Read-Text "$($r.Dir)\fan-run.txt"; $orders = @($r.S.Orders) -join ', '
    $guard = Get-ChildItem $r.Dir -Filter guard-*.txt | Sort-Object Name | Select-Object -Last 1 | ForEach-Object { Read-Text $_.FullName }
    # The exit code that belongs to the last line; none is expected of a process that a test has killed or wrapped.
    $code = $c.Code; $last = @($text -split '\r?\n' | Where-Object { $_ })[-1]; $dies = $c.Guard -match 'proven|did not start|locked|Another|pressed|VISIBLE|PROVEN|may still' -or $c.Name -match '^killed' -or $c.Command -like 'stop *'
    if ($null -eq $code) { $code = if ($last -match 'SCREEN VERDICT: complete$') { 0 } elseif ($last -match 'SCREEN VERDICT: not complete') { 3 } elseif ($last -match 'SCREEN VERDICT: not proven') { 4 } }
    $wrong = @(
        if ($null -ne $code -and $c.Command -notlike 'stop *' -and $r.Process.ExitCode -ne $code) { "exit code $($r.Process.ExitCode), not $code" }
        if ($null -eq $code -and -not $dies) { 'no verdict at the end' }
        if ($code -in 0, 3, 4 -and $c.Name -notmatch 'file cannot be written|fault inside the last' -and $last -notmatch 'SCREEN VERDICT: ') { 'the verdict is not the last line' }
        if ($late) { 'did not end in time' }
        if ($c.Orders.StartsWith('^')) { if ($orders -notmatch $c.Orders) { "orders: $orders" } } elseif ($orders -cne $c.Orders) { "orders: $orders" }
        if ($c.Say -and $text -notmatch $c.Say) { "not in the file: $($c.Say)" }
        if ($c.Not -and $text -cmatch $c.Not) { "should not be in the file: $($c.Not)" }
        if ($c.Guard -and $guard -notmatch $c.Guard) { "not in the guard's file: $($c.Guard)" }
        if ($c.Check -and -not $(try { & $c.Check $r.S $text $r.Dir } catch { $false })) { "its own check. The last lines: $(@($text -split '\r?\n' | Select-Object -Last 9 | ForEach-Object { $_ -replace '^\S+ \S+ +(SCREEN )?' }) -join ' / ')" }
        if ($r.S.Faults.Count) { "the service: $($r.S.Faults[0])" }
        foreach ($file in Get-ChildItem $r.Dir | Where-Object { $_.Name -match '^(fan-run|guard-\d+)\.txt$|^(events\.jsonl|last-status\.json)$' }) { if ((Read-Text $file.FullName) -match "(?i)$([regex]::Escape($env:USERNAME))") { "a user name in $($file.Name)" } }
        if ($r.S.Fan -ne 'Auto' -and -not $c.FanStays -and $c.Name -notmatch 'before the press, a fan|before the press, somebody') { 'a fan is still in Manual' })
    if ($wrong) { $wrong += "[$($r.Dir)]" }
    Write-Result $c.Name $wrong ([int]$r.Clock.Elapsed.TotalSeconds)
    if ($r.Other) { $r.Other.Dispose() }
    $r.Service.Dispose()
}

# On GitHub there is no BladeControl, so a trap with the real name can count that nothing ever comes there.
$trap = $null
if ($env:GITHUB_ACTIONS -eq 'true') {
    $trapState = [hashtable]::Synchronized(@{ End = $false; Count = 0; Ready = $false; Error = $null }); $trap = [powershell]::Create()
    $null = $trap.AddScript({ param($t) try { while (-not $t.End) {
        $p = New-Object IO.Pipes.NamedPipeServerStream('BladeControl.Runtime.v1', 'InOut', 1, 'Byte', 'Asynchronous'); $t.Ready = $true
        try { $w = $p.WaitForConnectionAsync(); while (-not $w.Wait(100)) { if ($t.End) { return } }; $t.Count++ } finally { $p.Dispose() } } } catch { $t.Error = "$_" } }).AddArgument($trapState)
    $null = $trap.BeginInvoke()
}
$next = 0; $running = @(); $stopped = $false
while ($next -lt $cases.Count -or $running) {
    if ($StopFile -and (Test-Path -LiteralPath $StopFile)) { $stopped = $true; $next = $cases.Count }
    while ($next -lt $cases.Count -and $running.Count -lt $AtOnce) { $running += Start-Case $cases[$next] $next; $next++ }
    Start-Sleep -Milliseconds 200
    $running = @(foreach ($r in $running) {
        $guard = @(Get-GuardProcess $r); foreach ($g in $guard) { if ($g.Id -notin $script:begun.Id) { $script:begun += [pscustomobject]@{ Id = $g.Id; At = $g.StartTime } } }
        $late = $r.Clock.Elapsed.TotalSeconds -gt 300
        if (-not $late -and (-not $r.Process.HasExited -or $guard)) { $r; continue }
        if (-not $r.Process.HasExited) { $r.Process.Kill(); $r.Process.WaitForExit() }
        Complete-Case $r $late
        foreach ($g in $guard) { try { $g.Kill() } catch { } }
    })
}
if ($trap) { $trapState.End = $true; Test-That 'the trap with the real pipe name counted no connection' { if (-not $trapState.Ready -or $trapState.Error) { "the trap did not work: $($trapState.Error)" }; if ($trapState.Count) { "$($trapState.Count) connections" } } }
$left = @($script:begun | Where-Object { $b = $_; Get-Process -Id $b.Id -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -eq $b.At -and -not $_.HasExited } })
if ($left) { Write-Result 'no process is left over' "still there: $($left.Id -join ', ')" }
if ($stopped) { Write-Result 'all cases ran' 'stopped by the stop file' }
if (-not $script:count -or (-not $Only -and $script:count -lt $leastCases)) { Write-Result 'enough cases' "$($script:count) cases ran, at least $leastCases are expected" }
"$($script:count) tests, $($script:bad) wrong. Files: $runFolder"
exit $(if ($script:bad) { 1 } else { 0 })
