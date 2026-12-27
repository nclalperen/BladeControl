# Runs a short list of steps with the fans of the laptop: a mode, a Fixed speed or Dynamic for some time, and the fans
# back to the laptop. It writes down everything it sees. README.md says how to start it and what the risk is.
# Windows PowerShell 5.1.
#
# SENDS to BladeControl's pipe, only after a yes: ApplyPerformanceProfile, ApplyFanProfile (Fixed, Auto),
#   StartThermalControl and StopThermalControl. The rest are questions. It never talks to a device itself.
# GUARD: for each point a second process of this same file (-GuardOf). It gives the fans back if this one dies or
#   takes too long. It never sends Fixed, Start or a mode.
# EXIT CODE: 0 complete. 1 a fault, or a refused list, before any order. 2 nothing was sent. 3 not complete, but the
#   laptop has the fans (proven). 4 not proven that the laptop has them, or fan control is locked.
# -TestPipe is for fan-run.tests.ps1 only.
param(
    [string]$List,      # a file of lists\
    [string]$Build,     # the build of the service this run is meant for; without it only the plan is shown
    [string]$OutFolder,
    [string]$YesFrom,   # for a start from another program: the yes that a person gave before, with the name and the time
    [string]$Reader,    # a script that reads the real speed of the fans; it is not part of this repository
    [string]$ReaderSha256,
    [string]$TestPipe,
    [string]$GuardOf
)
$ErrorActionPreference = 'Stop'
# ALL NUMBERS. Times are seconds, speeds RPM, temperatures degrees Celsius.
$script:T = @{
    # What a list may ask for. Below RpmWeak the fans move little air, so other rules hold there.
    RpmMin = 2000; RpmMax = 5000; RpmStep = 100; RpmWeak = 3500
    PartMin = 10; WeakMax = 120; WeakPointMax = 150; PointMax = 300; ModeChangesMax = 2
    RunMax = 2700; BesidesUsual = 135; BesidesLongest = 510   # what a point takes besides its own seconds
    # Before the press.
    Settle = 20; Calm = 60; CalmCpu = 85; CalmGpu = 60; CalmHalfBelow = 75; CalmCount = 20; CalmMax = 300; CalmGap = 4; CalmLook = 0.8; CalmOld = 45
    # What ends a point while it is on.
    Gpu = 70; WeakCpuOnce = 90; WeakCpuThrice = 85; CpuThrice = 95; Thrice = 3
    CpuAsleep = 90; Twice = 2                                  # hot, and BladeControl does not raise the fans
    CpuWarm = 90; Warm = 10                                    # Dynamic only
    Fresh = 3; FreshAtStart = 5; Answer = 3; Stall = 5; OtherMode = 12; WeakClock = 130
    LookFixed = 1; LookDynamic = 0.5; ChangeWait = 60
    # Questions and orders.
    Ask = 3; AskShort = 2; AskAgain = 1; Order = 8; StartOrder = 15
    # The way back and the guard.
    NextPhase = 10; StopEvery = 2; Again = 1; StuckLooks = 3; Proofs = 2
    GuardStart = 20; GuardMore = 90; GuardMoreForModes = 60; GuardEnd = 5
    # Afterwards.
    Readings = 3; EventBatch = 16; EventRequests = 200; EventAnswer = 10; EventPause = 0.1
}
$script:IsTest = $PSBoundParameters.ContainsKey('TestPipe')
$script:IsGuard = [bool]$GuardOf
$script:PipeName = if ($script:IsTest) { $TestPipe } else { 'BladeControl.Runtime.v1' }
$script:Build = $Build
function Get-DefaultFolder([string]$List) {
    $name = if ($List) { [IO.Path]::GetFileNameWithoutExtension($List) } else { 'no list' }
    Join-Path ([Environment]::GetFolderPath('MyDocuments')) "BladeControl fan runs\$name $(Get-Date -Format 'yyyy-MM-dd HH-mm-ss')"
}
if (-not $OutFolder) { $OutFolder = Get-DefaultFolder $List }
$script:OutFolder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFolder).TrimEnd('\')
$script:OwnSha = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
$script:ExitCode = 1
$script:Out = $null; $script:Held = @(); $script:FileFault = $false; $script:LastStatusRaw = ''; $script:ReadFans = $null
$script:Points = @(); $script:Done = @(); $script:P = $null; $script:NotDone = @(); $script:AtTheEnd = 'not reached'
# The mode and the count of changes that are right now. Two of each while a change had no clear answer.
$script:Found = $null; $script:Modes = @(); $script:Counts = @()
$script:Look = $null; $script:EventsFrom = $null; $script:CalmEnded = $null; $script:Stamp = ''; $script:SinceNew = $null
# The point that is on. The guard gets the same from its command line.
$script:Dynamic = $false; $script:Speeds = @(); $script:SessionBefore = ''; $script:Session = ''
$script:NotSent = [DateTime]::MaxValue; $script:SentAt = $script:NotSent   # when our Start went out
$script:Guard = $null; $script:Pressed = $null; $script:FansBack = $null; $script:Shared = $null

# ---------- File, screen, keys ----------

function Open-Record([string]$Name) {
    $null = New-Item -ItemType Directory -Force -Path $script:OutFolder
    $file = New-Object IO.FileStream((Join-Path $script:OutFolder $Name), 'CreateNew', 'Write', 'Read')
    $script:Out = New-Object IO.StreamWriter($file, (New-Object Text.UTF8Encoding($false)))
    $script:Out.AutoFlush = $true
}
function Hide-Person([string]$Text) {
    foreach ($word in $env:USERPROFILE, $env:USERNAME) { if ($word) { $Text = $Text -replace [regex]::Escape($word), '<user>' } }
    $Text
}
# Never throws: no fault of the file may stop the way back. A line with -Later waits for the next one, so that no
# writing stands between a warning and the order.
function Write-Record([string]$Text, [switch]$Later) {
    $script:Held += (Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff') + '  ' + (Hide-Person $Text)
    if ($Later) { return }
    try { foreach ($line in $script:Held) { $script:Out.WriteLine($line) } } catch { $script:FileFault = $true }
    $script:Held = @()
}
function Say([string]$Text, [string]$Color = 'Gray') {
    Write-Record "SCREEN $Text"
    try { Write-Host $Text -ForegroundColor $Color } catch { }
}
function Read-Yes { Read-Host 'Type yes to start, anything else to leave' }
function Test-KeyPressed {
    try { if ([Console]::KeyAvailable) { $null = [Console]::ReadKey($true); return $true }; $false } catch { $true }
}
function Get-PowerLine {
    Add-Type -AssemblyName System.Windows.Forms
    [string][Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus
}
function Test-Charger { (Get-PowerLine) -ceq 'Online' }
function Wait-Seconds([double]$Seconds) { Start-Sleep -Milliseconds ([int]($Seconds * 1000)) }
# True as soon as a key is pressed.
function Wait-OrKey([double]$Seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (Test-KeyPressed) { return $true }
        $left = $Seconds * 1000 - $clock.ElapsedMilliseconds
        if ($left -gt 0) { Start-Sleep -Milliseconds ([int][math]::Min(100, $left)) }
    } while ($left -gt 0)
    $false
}

# ---------- The list ----------

function Get-ModeText($Mode) { if ($Mode.Mode -ceq 'Custom') { "Custom (CPU $($Mode.Cpu), GPU $($Mode.Gpu))" } else { [string]$Mode.Mode } }
# The points of a list, or an error that names the line. The list is only text here and is never run.
function Read-List([string]$Text) {
    $T = $script:T; $mode = $null; $points = @(); $number = 0
    foreach ($raw in $Text -split '\r\n|\r|\n') {
        $number++; $line = ($raw -replace '#.*').Trim() -replace '\s+', ' '
        if (-not $line) { continue }
        $no = { param($why) throw "Line $number of the list is refused: $why. Nothing was sent." }
        if ($line -cmatch '^mode (?:(Balanced|Silent)|Custom (Low|Medium|High) (Low|Medium|High))$') {
            $mode = [pscustomobject]$(if ($matches[1]) { @{ Mode = $matches[1] } } else { @{ Mode = 'Custom'; Cpu = $matches[2]; Gpu = $matches[3] } }); continue
        }
        if ($line -cnotmatch '^(fixed [0-9]{1,5} for [0-9]{1,5}( then [0-9]{1,5} for [0-9]{1,5})*|dynamic for [0-9]{1,5})( then mode (Balanced|Silent) for [0-9]{1,5})*$') { & $no 'it is not one of the three kinds of line' }
        if (-not $mode) { & $no 'there is no mode above it' }
        $dynamic = $line -clike 'dynamic*'; $now = $mode; $rpm = 0; $changes = 0
        $parts = @(foreach ($piece in $line -split ' then ') {
            $front, $seconds = $piece -split ' for '
            if ($front -clike 'mode *') { $changes++; $now = [pscustomobject]@{ Mode = $front.Substring(5) } } elseif (-not $dynamic) { $rpm = [int]($front -replace 'fixed ') }
            [pscustomobject]@{ Rpm = $rpm; Mode = $now; Seconds = [int]$seconds; Kind = $(if ($front -clike 'mode *') { 'mode' } else { 'fans' })
                Text = $(if ($front -clike 'mode *') { $front } elseif ($dynamic) { 'Dynamic' } else { "Fixed $rpm RPM" }) } })
        $speeds = @(if (-not $dynamic) { $parts.Rpm | Select-Object -Unique }); $sum = ($parts | Measure-Object Seconds -Sum).Sum
        $weak = [int](($parts | Where-Object { -not $dynamic -and $_.Rpm -lt $T.RpmWeak } | Measure-Object Seconds -Sum).Sum)
        $more = if ($changes) { $T.GuardMoreForModes } else { 0 }
        if (@($speeds | Where-Object { $_ -lt $T.RpmMin -or $_ -gt $T.RpmMax -or $_ % $T.RpmStep }).Count) { & $no "a speed has to be from $($T.RpmMin) to $($T.RpmMax) RPM in steps of $($T.RpmStep)" }
        if ($parts | Where-Object { $_.Seconds -lt $T.PartMin }) { & $no "each part has to last $($T.PartMin) seconds or more" }
        if ($sum -gt $T.PointMax) { & $no "it lasts longer than $($T.PointMax) seconds" }
        if ($weak -gt $T.WeakMax) { & $no "more than $($T.WeakMax) seconds are below $($T.RpmWeak) RPM" }
        # So the guard of such a point always acts after 240 seconds at the latest.
        if ($weak -and $sum + $more -gt $T.WeakPointMax) { & $no "a line with a speed below $($T.RpmWeak) RPM may last $($T.WeakPointMax - $more) seconds in all" }
        if ($changes -gt $T.ModeChangesMax) { & $no "it changes the mode more than $($T.ModeChangesMax) times" }
        if ($dynamic -and $mode.Mode -ceq 'Custom') { & $no 'Dynamic is only for Balanced and Silent' }
        if ($changes -and -not $dynamic -and $rpm -lt $T.RpmWeak) { & $no "the mode is changed below $($T.RpmWeak) RPM" }
        $points += [pscustomobject]@{ Number = $points.Count + 1; Mode = $mode; Dynamic = $dynamic; Parts = $parts; Speeds = $speeds; Seconds = $sum; Guard = $sum + $T.GuardMore + $more
            Modes = @(@($mode) + $parts.Mode | ForEach-Object { Get-ModeText $_ } | Select-Object -Unique); Text = ($parts | ForEach-Object { "$($_.Text) for $($_.Seconds) seconds" }) -join ', then ' }
    }
    if (-not $points) { throw 'The list has no line with fixed or dynamic. Nothing was sent.' }
    if (($points | Measure-Object Seconds -Sum).Sum + $T.BesidesUsual * $points.Count -gt $T.RunMax) { throw "The list takes longer than $($T.RunMax / 60) minutes. Nothing was sent." }
    $points
}

# ---------- The service's pipe ----------

# As RuntimePipeSecurity.VerifyServerIsPrivileged: LocalSystem or Administrators.
function Test-OwnerSid($Owner) {
    if ($null -eq $Owner) { return $false }
    if ($script:IsTest -and $Owner -eq [Security.Principal.WindowsIdentity]::GetCurrent().User) { return $true }
    $Owner.IsWellKnown([Security.Principal.WellKnownSidType]::LocalSystemSid) -or $Owner.IsWellKnown([Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid)
}
# The only place that opens a pipe.
function Connect-Pipe([int]$Milliseconds) {
    if ($script:IsTest -and $script:PipeName -notmatch '^BladeControl\.Tests\.[\w-]+\z') { throw 'not a test pipe; nothing sent to it' }
    $pipe = New-Object IO.Pipes.NamedPipeClientStream('.', $script:PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect($Milliseconds)
        if (-not (Test-OwnerSid $pipe.GetAccessControl().GetOwner([Security.Principal.SecurityIdentifier]))) { throw 'the pipe does not belong to the service; nothing sent to it' }
        $pipe
    } catch { $pipe.Dispose(); throw }
}
# One connection, one line out, one line in. Never throws. Sent stays false if no connection was made.
function Ask([string]$Operation, [string]$Payload = 'null', [double]$Seconds = $script:T.Ask, [scriptblock]$BeforeSending) {
    $r = [pscustomobject]@{ Sent = $false; Good = $false; Refused = $false; Data = $null; Raw = ''; Error = ''; Since = $null }
    $clock = [Diagnostics.Stopwatch]::StartNew(); $ms = [int]($Seconds * 1000); $pipe = $null
    try {
        $id = [guid]::NewGuid().ToString()
        $pipe = Connect-Pipe $ms
        $bytes = [Text.Encoding]::UTF8.GetBytes('{"Version":1,"RequestId":"' + $id + '","Operation":"' + $Operation + '","Payload":' + $Payload + '}' + "`n")
        if ($BeforeSending) { & $BeforeSending }
        $r.Sent = $true
        $pipe.Write($bytes, 0, $bytes.Length)
        $reader = New-Object IO.StreamReader($pipe, (New-Object Text.UTF8Encoding($false, $true)), $false, 4096, $true)
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait([int][math]::Max(100, $ms - $clock.ElapsedMilliseconds))) { throw 'no answer in time' }
        $r.Since = [Diagnostics.Stopwatch]::StartNew()
        $r.Raw = [string]$line.Result
        $answer = $r.Raw | ConvertFrom-Json
        if ($null -eq $answer) { throw 'empty answer' }
        if ($answer.Succeeded -isnot [bool] -or $answer.Version -ne 1 -or $answer.RequestId -ne $id) { throw 'not a clear answer to this request' }
        if (-not $answer.Succeeded) { $r.Refused = $true; throw "refused: $($answer.Error)" }
        if ($null -eq $answer.Data) { throw 'not a clear answer to this request' }
        $r.Data = $answer.Data; $r.Good = $true
        if ($Operation -ceq 'GetRuntimeStatus') { $script:LastStatusRaw = $r.Raw }
    } catch { $r.Error = $_.Exception.Message }
    finally { if ($pipe) { $pipe.Dispose() } }
    $r
}
# An order worked only if Succeeded is true in the answer and in its Data. From the first one on only the verdict can
# say that the laptop has the fans.
function Send-Order([string]$Operation, [string]$Payload, [double]$Seconds = $script:T.Order, [scriptblock]$BeforeSending) {
    $script:ExitCode = 4
    $r = Ask $Operation $Payload $Seconds $BeforeSending
    $r | Add-Member Worked ($r.Good -and $r.Data.Succeeded -is [bool] -and $r.Data.Succeeded)
    $r | Add-Member Text $(if ($r.Good) { [string]$r.Data.Message } else { $r.Error })
    Write-Record "ORDER $Operation $Payload | $(if ($Operation -cne 'StartThermalControl') { "worked: $($r.Worked) " })| $($r.Error) $($r.Raw)"
    $r
}
function Send-Fans([string]$Mode, [string]$Speed) {
    Send-Order 'ApplyFanProfile' ('{"Mode":"' + $Mode + '","Fan1Rpm":' + $Speed + ',"Fan2Rpm":' + $Speed + '}')
}
function Send-Mode($Mode) {
    $levels = if ($Mode.Mode -ceq 'Custom') { '"CpuLevel":"' + $Mode.Cpu + '","GpuLevel":"' + $Mode.Gpu + '"' } else { '"CpuLevel":null,"GpuLevel":null' }
    $oldModes = $script:Modes; $oldCounts = $script:Counts; $next = $oldCounts[-1] + 1
    $script:Modes = $oldModes + (Get-ModeText $Mode); $script:Counts = $oldCounts + $next
    $r = Send-Order 'ApplyPerformanceProfile' ('{"Mode":"' + $Mode.Mode + '",' + $levels + '}')
    # A refused change is not counted. A failed one is, but which mode is on then is not certain.
    if ($r.Worked) { $script:Modes = @(Get-ModeText $Mode); $script:Counts = @($next) }
    elseif ($r.Good -and $r.Data.Outcome -ceq 'Refused') { $script:Modes = $oldModes; $script:Counts = $oldCounts }
    elseif ($r.Good) { $script:Counts = @($next) }
    $r
}
# Tells the guard when our Start went out and, once it is known, its number.
function Send-ToGuard {
    $script:Shared.BaseStream.Position = 0
    $script:Shared.Write([long]$script:SentAt.Ticks); $script:Shared.Write([string]$script:Session)
}
# The time is set when the connection stands, before the first byte, so a Dynamic that somebody else started before
# is never taken for ours. The answer is the status and has no Succeeded in its Data.
function Start-Dynamic {
    $r = Send-Order 'StartThermalControl' '{"Curve":"default"}' $script:T.StartOrder { $script:SentAt = [DateTime]::UtcNow; Send-ToGuard }
    $id = [string]$r.Data.SessionId
    $isNew = $r.Good -and $id -and $id -cne $script:SessionBefore
    if ($isNew) { $script:Session = $id } elseif ($r.Refused) { $script:SentAt = $script:NotSent }
    Send-ToGuard
    $r.Worked = $isNew -and $r.Data.State -ceq 'Running'
    if ($r.Good) { $r.Text = "state $($r.Data.State) $($r.Data.LastFailureReason)" }
    $r
}

# ---------- Reading the answers ----------

function Test-False($Value) { $Value -is [bool] -and -not $Value }
function Test-FansFree($Status) {
    $Status.State -ceq 'Stopped' -and (Test-False $Status.FixedProtection.IsWatching) -and (Test-False $Status.StopWouldHandOver)
}
function Test-BothAuto($Answer) {
    $Answer.Good -and $Answer.Data.Mode.Zone1FanMode -ceq 'Auto' -and $Answer.Data.Mode.Zone2FanMode -ceq 'Auto'
}
# The proof: the laptop has both fans in two answers, a while apart. An empty answer of the controller reads as Auto.
function Test-Proven {
    for ($i = 1; ; $i++) {
        $a = Ask 'GetRuntimeStatus'
        if (-not ($a.Good -and -not $a.Data.EmergencyStatus -and (Test-FansFree $a.Data) -and (Test-BothAuto (Ask 'GetFanState')))) { return $false }
        if ($i -ge $script:T.Proofs) { return $true }
        Wait-Seconds $script:T.AskAgain
    }
}
# The controller sometimes answers without values (two halves that differ, 0 RPM, a level Low). So an answer that does
# not fit is asked for once more, and only the second one counts. Never after a way back without the proof.
function Read-Mode {
    foreach ($try in 1, 2) {
        $a = Ask 'LookAtPerformanceState'; $mode = $null
        Write-Record "MODE, answer $try $($a.Error) $($a.Raw)"
        if ($a.Good -and $a.Data.Mode.Zone1PerformanceMode -and $a.Data.Mode.Zone1PerformanceMode -ceq $a.Data.Mode.Zone2PerformanceMode) {
            $mode = [pscustomobject]@{ Mode = $a.Data.Mode.Zone1PerformanceMode; Cpu = $a.Data.CpuLevel; Gpu = $a.Data.GpuLevel }
        }
        # At the very first look nothing is known yet, so every Low is asked twice.
        $fits = if ($script:Modes) { (Get-ModeText $mode) -cin $script:Modes } else { $mode -and ($mode.Mode -cne 'Custom' -or 'Low' -notin $mode.Cpu, $mode.Gpu) }
        if ($try -eq 2 -or ($fits -and 0 -notin $a.Data.Fan1Rpm, $a.Data.Fan2Rpm) -or ($script:P.Back -and -not $script:P.Back.Proven)) { return $mode }
        Wait-Seconds $script:T.AskAgain
    }
}
# CPU and GPU of a sample. Good is false if one is missing or not valid.
function Get-Temperatures($Sample) {
    $cpu = $Sample.CpuPackageTemperatureCelsius; $gpu = $Sample.GpuTemperatureCelsius
    [pscustomobject]@{ Cpu = $cpu.Value; Gpu = $gpu.Value; Stamp = [string]$Sample.Timestamp
        Good = [bool]($Sample.Timestamp -and $cpu.IsValid -and $cpu.HasValue -and $gpu.IsValid -and $gpu.HasValue) }
}
# Whether a Dynamic that starts or runs is the one this point started: by its number, or, if that never came, by its
# time. Nothing is ours before our Start went out or after it was refused.
function Test-OurDynamic($Status) {
    if (-not $script:Dynamic) { return $false }
    if ($script:Session) { return [string]$Status.SessionId -ceq $script:Session }
    try { [DateTimeOffset]::Parse($Status.StartTimestamp, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime -ge $script:SentAt } catch { $false }
}

# ---------- The CHECK lines ----------

# Compares real answers with what is wanted and returns the difference, or ''. A fan answer that does not fit is asked
# for once more, and the second one counts. A missing answer counts as different and is not asked for again.
function Add-Check($Name, $Wanted, $Status, $Fans) {
    if (-not $Status) { $Status = Ask 'GetRuntimeStatus' 'null' $script:T.AskShort }
    $s = $Status.Data; $fixed = $s.FixedProtection
    $seen = @{ State = [string]$s.State; Session = [string]$s.SessionId; Emergency = [string]$s.EmergencyStatus
        Fixed = $(if ($fixed.IsWatching) { "$($fixed.ChosenFan1Rpm)/$($fixed.ChosenFan2Rpm)" } elseif (Test-False $fixed.IsWatching) { 'off' } else { '?' })
        Raised = $(if ($fixed.RaisedToRpm -and "$($fixed.RaisedToRpm)/$($fixed.RaisedToRpm)" -cne $Wanted.Fixed) { [string]$fixed.RaisedToRpm } else { 'no' }) }
    foreach ($try in 1, 2) {
        if (-not $Fans) { $Fans = Ask 'GetFanState' 'null' $script:T.AskShort }
        $m = $Fans.Data.Mode; $seen.Fans = "$($m.Zone1FanMode)/$($m.Zone2FanMode)"; $seen.Mode = "$($m.Zone1PerformanceMode)/$($m.Zone2PerformanceMode)"
        if ($try -eq 2 -or -not $Fans.Good -or ($seen.Fans -ceq $Wanted.Fans -and $seen.Mode -ceq $Wanted.Mode)) { break }
        Write-Record "FANS, answer 1 $($Fans.Raw)" -Later
        $Fans = $null; Wait-Seconds $script:T.AskAgain
    }
    $differs = @(foreach ($key in $Wanted.Keys) { if ($seen[$key] -cne $Wanted[$key]) { "$key is '$($seen[$key])', not '$($Wanted[$key])'" } })
    if (-not $Status.Good) { $differs += "the status did not come: $($Status.Error)" }
    if (-not $Fans.Good) { $differs += "the fan state did not come: $($Fans.Error)" }
    $word = if ($differs) { 'DIFFERS: ' + ($differs -join '; ') } else { 'as it should be' }
    Write-Record "CHECK $Name | $word | $(($Wanted.Keys | ForEach-Object { "$_ '$($seen[$_])'" }) -join ', ') | STATUS $($Status.Raw) | FANS $($Fans.Raw)" -Later
    $word
}
# The controller names only the mode here, for Custom not its levels.
function Get-WantedIdle([string]$ModeText) {
    $name = ($ModeText -split ' ')[0]
    [ordered]@{ State = 'Stopped'; Emergency = ''; Fixed = 'off'; Fans = 'Auto/Auto'; Mode = "$name/$name" }
}
function Get-WantedOn($Part) {
    $w = [ordered]@{ State = 'Stopped'; Emergency = ''; Fixed = "$($Part.Rpm)/$($Part.Rpm)"; Raised = 'no'; Fans = 'Manual/Manual'; Mode = "$($Part.Mode.Mode)/$($Part.Mode.Mode)" }
    if (-not $Part.Rpm) { $w.State = 'Running'; $w.Session = $script:Session; $w.Fixed = 'off' }
    $w
}
$script:Fits = 'as it should be'

# ---------- Before the press ----------

# One sentence that says what is wrong, or '' if everything is as it has to be. Only questions.
function Find-Obstacle {
    $a = Ask 'GetRuntimeStatus'; $s = $script:Look = $a.Data
    Write-Record "STATUS $($a.Error) $($a.Raw)"
    if (-not $a.Good) { return "BladeControl does not answer: $($a.Error)." }
    if ($s.RuntimeBuild -cne $script:Build) { return "The service is build '$($s.RuntimeBuild)', not '$($script:Build)'." }
    $limits = $s.CpuLimits
    if ($null -eq $limits -or $null -eq $limits.PSObject.Properties['HandsOverAtOnce'] -or $null -ne $limits.HandsOverAtOnce -or
        $null -eq $s.PSObject.Properties['EmergencyStatus']) { return 'This service is too old: one hot reading can lock its fan control. Update BladeControl to 0.2.0 or later.' }
    if ($null -ne $s.EmergencyStatus) { return "BladeControl reports an emergency: $($s.EmergencyStatus)." }
    if (-not (Test-FansFree $s)) { return "Fixed or Dynamic is on, or the laptop does not have the fans for certain (state $($s.State))." }
    if (-not (Test-BothAuto (Ask 'GetFanState'))) { return 'It is not certain that the laptop controls both fans.' }
    $mode = Read-Mode
    $canWrite = $mode -and ($mode.Mode -cin 'Balanced', 'Silent' -or ($mode.Mode -ceq 'Custom' -and
        $mode.Cpu -cin 'Low', 'Medium', 'High', 'Boost' -and $mode.Gpu -cin 'Low', 'Medium', 'High'))
    if (-not $canWrite) { return "The mode that is on ($(Get-ModeText $mode)) could not be put back at the end." }
    if (-not (Test-Charger)) { return 'The charger is not plugged in.' }
    if ($script:FileFault) { return 'The file cannot be written.' }
    if (-not $script:Found) { $script:Found = $mode; $script:Counts = @($s.PerformanceApplyCount); $script:Modes = @(Get-ModeText $mode) }
    if ($s.PerformanceApplyCount -notin $script:Counts) { return 'Somebody else changed the mode in BladeControl.' }
    if ((Get-ModeText $mode) -cnotin $script:Modes) { return "The mode is $(Get-ModeText $mode), not $($script:Modes -join ' or ')." }
    ''
}
function Show-Plan {
    $T = $script:T; $count = $script:Points.Count
    $minutes = [math]::Ceiling((($script:Points | Measure-Object Seconds -Sum).Sum + $T.BesidesUsual * $count) / 60)
    Say "FAN RUN, $count point(s), about $minutes minutes, $($T.RunMax / 60) at most" 'Cyan'
    foreach ($p in $script:Points) { Say " $($p.Number). Mode $(Get-ModeText $p.Mode): $($p.Text)." 'White' }
    Say "Each point: the mode, $($T.Settle) seconds of rest, $($T.Calm) calm seconds (waited for up to $($T.CalmMax / 60) minutes), then the line above,"
    Say "and the laptop gets the fans back. $(if ($script:ReadFans) { 'The real speed of the fans is read before and after it.' } else { 'The real speed of the fans is not read.' })"
    Say "At the end the mode comes back that was on before$(if ($script:Found) { ": $(Get-ModeText $script:Found)" })."
    Say 'RISK: this can overheat the laptop or lock fan control. 2000 RPM is little air: a sudden load can heat the laptop' 'Yellow'
    Say "faster than the fans gain speed. A point ends at GPU $($T.Gpu); below $($T.RpmWeak) RPM at one CPU reading of $($T.WeakCpuOnce) degrees or $($T.Thrice) in a row" 'Yellow'
    Say "of $($T.WeakCpuThrice); otherwise at $($T.Thrice) in a row of $($T.CpuThrice). A Fixed also ends when BladeControl raises the fans to another speed, and" 'Yellow'
    Say "from $($T.RpmWeak) RPM to below $($T.RpmMax) RPM at $($T.Twice) in a row of $($T.CpuAsleep) without a raise; Dynamic also at $($T.CpuWarm) for $($T.Warm) seconds. Every point ends" 'Yellow'
    Say "when a key is pressed, the charger is out, there is no new temperature for $($T.Fresh) seconds or no answer for $($T.Answer), this" 'Yellow'
    Say "script stood still for $($T.Stall) or lost its guard or its file, it was below $($T.RpmWeak) RPM for $($T.WeakClock), another service" 'Yellow'
    Say "answers, a check does not fit, a mode change is not allowed for $($T.ChangeWait) seconds, or somebody else changes the speeds or the" 'Yellow'
    Say "mode. A point is not begun at CPU $($T.CalmCpu) or GPU $($T.CalmGpu), and at CPU $($T.WeakCpuThrice) it ends before a step down to less than $($T.RpmWeak) RPM." 'Yellow'
    Say 'All that can come too late.' 'Yellow'
    Say 'In Dynamic, heat that lasts about five seconds locks fan control. Two missing temperature readings in a row, or' 'Yellow'
    Say 'a lost connection to the fans, lock it in Fixed and in Dynamic, before this script can do anything. Then only a' 'Yellow'
    Say 'restart of Windows opens it. SAVE YOUR OPEN WORK FIRST.' 'Yellow'
    Say 'Close every BladeControl window, also beside the clock, and leave it closed. Do not use the laptop, but stay here.' 'White'
    Say 'Any key stops everything and gives the fans back. Do not click into this window.' 'White'
    Say 'If this window stands still or closes: open BladeControl and press Firmware.' 'White'
    Say 'After the run, listen: if the fans stay at one speed, press Firmware; if that shows a fault, restart Windows.' 'White'
}
# '' after a calm time, otherwise why not. A break in the readings or a hot one begins the time again.
function Wait-Calm {
    $T = $script:T; $whole = [Diagnostics.Stopwatch]::StartNew(); $script:SinceNew = [Diagnostics.Stopwatch]::StartNew()
    $calmSince = 0.0; $script:Stamp = ''; $readings = @()
    while ($whole.Elapsed.TotalSeconds -lt $T.CalmMax) {
        if (Wait-OrKey $T.CalmLook) { return 'a key was pressed' }
        $a = Ask 'GetTelemetrySample'; $t1 = Get-Temperatures $a.Data; $now = $whole.Elapsed.TotalSeconds
        if ($t1.Good -and $t1.Stamp -cne $script:Stamp) {
            $script:Stamp = $t1.Stamp; $script:SinceNew.Restart()
            Write-Record "CALM? CPU $($t1.Cpu) GPU $($t1.Gpu) at $($t1.Stamp)"
            if ($t1.Cpu -ge $T.CalmCpu -or $t1.Gpu -ge $T.CalmGpu) { $readings = @(); $calmSince = $now; continue }
            $readings = @($readings | Where-Object { $_.At -ge $now - $T.Calm }) + [pscustomobject]@{ At = $now; Cpu = $t1.Cpu }
        }
        if ($script:SinceNew.Elapsed.TotalSeconds -gt $T.CalmGap) { $readings = @(); $calmSince = $now; continue }
        $cool = @($readings | Where-Object { $_.Cpu -lt $T.CalmHalfBelow }).Count
        if ($now - $calmSince -ge $T.Calm -and $readings.Count -ge $T.CalmCount -and $cool * 2 -ge $readings.Count) { return '' }
    }
    'the laptop is too busy or gives no readings. Close other programs and try again'
}

# ---------- The way back ----------

function Show-Red {
    if ($script:IsGuard) { try { Show-GuardWindow } catch { } }
    Say 'IT IS NOT CERTAIN THAT THE LAPTOP HAS THE FANS. Press Stop or Firmware in BladeControl. If neither helps, restart Windows.' 'Red'
}
# Gives the fans back and goes on until it is proven. Used by every ending after the press, and by the guard. The order
# comes before file and screen. Ends only our own Dynamic or a Fixed with a speed of this point. Clean only if one
# order was enough and no red words came.
function Give-FansBack {
    $T = $script:T; $whole = [Diagnostics.Stopwatch]::StartNew(); $stopping = $null
    $failed = $red = $sent = $answered = $seen = $false; $stuck = $proofs = 0
    $r = [pscustomobject]@{ Proven = $false; Clean = $true; Since = $null; Words = ''; Status = $null; Fans = $null }
    while ($true) {
        $look = Ask 'GetRuntimeStatus' 'null' $T.AskShort; $s = $look.Data; $fixed = $s.FixedProtection; $r.Status = $look
        if ($look.Good) { $seen = $true }
        # A Dynamic of our own that still starts has no time yet, so it is waited for.
        $mayBeOurs = $s.State -ceq 'Starting' -and $script:Dynamic -and $script:SentAt -ne $script:NotSent
        if ($s.State -cin 'Starting', 'Running' -and -not $mayBeOurs -and -not (Test-OurDynamic $s)) {
            $r.Words = 'A Dynamic is on that this script did not start. It lets go and sends no order any more.'; return $r
        }
        if ($s.State -ceq 'EmergencyHandoff') {
            $back = Test-BothAuto (Ask 'GetFanState')
            $r.Words = "$(if ($back) { 'The laptop has the fans back, but BladeControl has locked fan control.' }
                else { 'BladeControl has locked fan control, and it is NOT CERTAIN that the laptop has the fans.' }) No order is sent any more. Restart Windows to open the lock."
            return $r
        }
        if ($fixed.IsWatching -and ($script:Dynamic -or $fixed.ChosenFan1Rpm -notin $script:Speeds -or $fixed.ChosenFan2Rpm -ne $fixed.ChosenFan1Rpm)) {
            $r.Words = 'Another Fixed is on. Somebody chose it in BladeControl, so it stays.'; return $r
        }
        if ($s.State -ceq 'Faulted') { $r.Clean = $false }
        $free = $look.Good -and (Test-FansFree $s); $manual = $false
        if ($free) {
            $r.Fans = Ask 'GetFanState' 'null' $T.AskShort
            if (Test-BothAuto $r.Fans) {
                $proofs++
                if ($proofs -ge $T.Proofs) { $r.Proven = $true; $r.Words = 'The laptop has the fans back (proven).'; return $r }
                Wait-Seconds $T.AskAgain; continue
            }
            # One such answer is enough, because an empty one never reads as Manual. A Stop would write nothing here.
            $manual = 'Manual' -cin $r.Fans.Data.Mode.Zone1FanMode, $r.Fans.Data.Mode.Zone2FanMode
        }
        $proofs = 0
        # Faulted, and a Stop has nothing left to hand over: more of them change nothing, so this ends without the proof.
        if ($answered -and $look.Good -and $s.State -ceq 'Faulted' -and (Test-False $s.StopWouldHandOver)) { $stuck++ } else { $stuck = 0 }
        if ($stuck -ge $T.StuckLooks) {
            if (-not $red) { Show-Red }
            $r.Words = 'NOT PROVEN: BladeControl stays Faulted, and a Stop has nothing left to do. No order is sent any more. ' +
                $(if ($s.EmergencyStatus) { 'Restart Windows.' } else { 'A restart of the Windows service "BladeControl Runtime" can be enough, otherwise restart Windows.' })
            return $r
        }
        $order = $null; $late = $whole.Elapsed.TotalSeconds -ge $T.NextPhase
        if ($s.State -ceq 'Starting' -or ($script:IsGuard -and $script:Dynamic -and -not $seen -and -not $late)) {
            $pause = $T.LookDynamic   # not known yet whose Dynamic it is, or whether there is one
        } elseif ($s.State -ceq 'Faulted' -or $failed -or (-not $manual -and ($script:Dynamic -or $stopping -or $late))) {
            if (-not $stopping) { $stopping = [Diagnostics.Stopwatch]::StartNew() }
            if ($failed -or -not $script:Dynamic) { $r.Clean = $false }
            $order = Send-Order 'StopThermalControl' 'null'; $pause = $T.StopEvery
            if ($order.Since) { $answered = $true }
        } else { $order = Send-Fans 'Auto' 'null'; $pause = $T.Again }
        if ($order -and $sent) { $r.Clean = $false }
        if ($order.Sent) { $sent = $true; $failed = -not $order.Worked } elseif ($order) { $pause = $T.Again }
        if ($order.Worked -and -not $r.Since) { $r.Since = $order.Since; $pause = 0.1 }   # the first one counts
        Write-Record "BEFORE THAT state $($s.State), session $($s.SessionId), watched $($fixed.IsWatching), stop would hand over $($s.StopWouldHandOver), a fan in Manual $manual $($look.Error)"
        if (-not $red -and (($stopping -and $stopping.Elapsed.TotalSeconds -ge $T.NextPhase) -or $whole.Elapsed.TotalSeconds -ge 2 * $T.NextPhase)) { $red = $true; $r.Clean = $false; Show-Red }
        Wait-Seconds $pause
    }
}

# ---------- While a point is on ----------

# Why it has to end now, or ''. $Memory keeps what the looks before have shown.
function Get-StopReason($Status, $Part, $Memory) {
    $T = $script:T; $fixed = $Status.FixedProtection; $now = Get-Temperatures $Status.LatestAuthoritativeTelemetry
    $script:P.MaxCpu = [math]::Max([double]$script:P.MaxCpu, [double]$now.Cpu); $script:P.MaxGpu = [math]::Max([double]$script:P.MaxGpu, [double]$now.Gpu)
    $Memory.Allowed = $Status.PerformanceChange.Verdict -ceq 'Allowed'
    if ($Status.RuntimeBuild -cne $script:Build) { return 'another build of the service answers' }
    if (-not $Part.Rpm) {
        if ($Status.State -cnotin 'Starting', 'Running') { return "Dynamic is not on any more, BladeControl says '$($Status.State)' $($Status.LastFailureReason)" }
        if ([string]$Status.SessionId -cne $script:Session) { return 'another Dynamic is on' }
        $script:P.Target = $Status.CurrentEffectiveFanTargetRpm
    } else {
        if ($Status.State -cne 'Stopped') { return "BladeControl says '$($Status.State)'" }
        if ([string]$Status.SessionId -cne $script:SessionBefore) { return 'the service was restarted' }
        if ($fixed.EndedBecause) { return "BladeControl ended Fixed by itself ($($fixed.EndedBecause))" }
        if ($fixed.IsWatching -isnot [bool] -or -not $fixed.IsWatching) { return 'Fixed is not on, or nobody watches it' }
        if ($fixed.ChosenFan1Rpm -ne $Part.Rpm -or $fixed.ChosenFan2Rpm -ne $Part.Rpm) { return 'somebody chose other speeds' }
    }
    if ($Status.PerformanceApplyCount -notin $script:Counts) { return 'somebody changed the mode in BladeControl' }
    if ($Status.TotalEventCount -lt $Memory.Events) { return 'the service was restarted' }
    $Memory.Events = $Status.TotalEventCount
    if ($now.Gpu -ge $T.Gpu) { return "GPU at $($now.Gpu) degrees" }
    $weak = $Part.Rpm -and $Part.Rpm -lt $T.RpmWeak
    if ($weak -and $now.Cpu -ge $T.WeakCpuOnce) { return "CPU at $($now.Cpu) degrees" }
    # A raise to the speed that is ordered anyway changes nothing.
    if ($Part.Rpm -and $fixed.RaisedToRpm -and $fixed.RaisedToRpm -ne $Part.Rpm) {
        return "BladeControl raised the fans to $($fixed.RaisedToRpm) because of '$($fixed.RaisedBecause)' (CPU $($now.Cpu), GPU $($now.Gpu))"
    }
    if ($Memory.Weak.Elapsed.TotalSeconds -ge $T.WeakClock) { return "$($T.WeakClock) seconds below $($T.RpmWeak) RPM by the clock" }
    # The service reads the mode itself every 5 seconds, so it may be behind for a while. It names Custom without its
    # levels; those stand only in what Fixed found at its start.
    $dog = $Status.LastRazerWatchdogState; $same = $dog.Zone1PerformanceMode -ceq $Part.Mode.Mode -and $dog.Zone2PerformanceMode -ceq $Part.Mode.Mode
    if ($Part.Rpm -and $Part.Mode.Mode -ceq 'Custom') {
        $atStart = $Status.CapturedOriginalPerformanceState; $same = $same -and $atStart.CpuLevel -ceq $Part.Mode.Cpu -and $atStart.GpuLevel -ceq $Part.Mode.Gpu
    }
    if ($same) { $Memory.OtherMode = $null }
    elseif (-not $Memory.OtherMode) { $Memory.OtherMode = [Diagnostics.Stopwatch]::StartNew() }
    elseif ($Memory.OtherMode.Elapsed.TotalSeconds -ge $T.OtherMode) { return 'the mode was changed outside BladeControl' }
    # Only a reading with a new time stamp counts. Critical only means hot; the reading itself is good.
    if ($now.Good -and $Status.TelemetryHealth.Kind -cin 'Healthy', 'Critical' -and $now.Stamp -cne $Memory.Stamp) {
        $Memory.Stamp = $now.Stamp; $Memory.Cpu = $now.Cpu; $Memory.Fresh.Restart()
        $hot = if ($weak) { $T.WeakCpuThrice } else { $T.CpuThrice }
        if ($now.Cpu -ge $hot) { $Memory.Hot++ } else { $Memory.Hot = 0 }
        if ($Memory.Hot -ge $T.Thrice) { return "CPU at $hot degrees or more $($T.Thrice) times in a row ($($now.Cpu))" }
        if ($Part.Rpm -and -not $weak -and $Part.Rpm -lt $T.RpmMax -and $now.Cpu -ge $T.CpuAsleep -and $null -eq $fixed.RaisedToRpm) { $Memory.NotRaised++ } else { $Memory.NotRaised = 0 }
        if ($Memory.NotRaised -ge $T.Twice) { return "CPU at $($now.Cpu) degrees and the fans were NOT raised: the protection of Fixed does not work" }
        if ($Part.Rpm -or $now.Cpu -lt $T.CpuWarm) { $Memory.Warm = $null }
        elseif (-not $Memory.Warm) { $Memory.Warm = [Diagnostics.Stopwatch]::StartNew() }
        elseif ($Memory.Warm.Elapsed.TotalSeconds -ge $T.Warm) { return "CPU at $($T.CpuWarm) degrees or more for $($T.Warm) seconds" }
    }
    $limit = if ($Memory.Stamp) { $T.Fresh } else { $T.FreshAtStart }
    if ($Memory.Fresh.Elapsed.TotalSeconds -ge $limit) { return "no good new temperature for $limit seconds" }
    ''
}
# '' after this time, otherwise why it has to end. Always ends with a good look and a look at the keys; 0 seconds is one
# look. Writes and prints nothing between a warning, or that last look, and the next order.
function Watch-For([double]$Seconds, $Part, $Memory) {
    $T = $script:T; $whole = [Diagnostics.Stopwatch]::StartNew(); $silent = $null
    while ($true) {
        $turn = [Diagnostics.Stopwatch]::StartNew()
        if ($script:Guard.HasExited) { return 'the guard is gone' }
        if ($script:FileFault) { return 'the file cannot be written' }
        if (-not (Test-Charger)) { return 'the charger was unplugged' }
        if (-not $silent) { $silent = [Diagnostics.Stopwatch]::StartNew() }
        $a = Ask 'GetRuntimeStatus' 'null' ([math]::Max(0.2, $T.Answer - $silent.Elapsed.TotalSeconds))
        if ($a.Good) {
            $silent = $null
            $why = Get-StopReason $a.Data $Part $Memory
            if ($why) { return $why }
        } elseif ($silent.Elapsed.TotalSeconds -ge $T.Answer) { return "BladeControl does not answer: $($a.Error)" }
        # Before the end is judged, so that a long stand-still is not taken for a full, good time.
        if ($Memory.Lap.Elapsed.TotalSeconds -ge $T.Stall) { return "this script stood still for $([int]$Memory.Lap.Elapsed.TotalSeconds) seconds" }
        $Memory.Lap.Restart()
        if ($a.Good) {
            if ($whole.Elapsed.TotalSeconds -ge $Seconds) { return $(if (Test-KeyPressed) { 'a key was pressed' } else { '' }) }
            $t1 = Get-Temperatures $a.Data.LatestAuthoritativeTelemetry; $left = [int]($Seconds - $whole.Elapsed.TotalSeconds)
            Write-Record "ON $($Part.Text), $left s left, CPU $($t1.Cpu) GPU $($t1.Gpu) at $($t1.Stamp), target $($a.Data.CurrentEffectiveFanTargetRpm), raised to '$($a.Data.FixedProtection.RaisedToRpm)' because '$($a.Data.FixedProtection.RaisedBecause)'"
            try { Write-Host "`r  $($Part.Text), $left seconds left, CPU $($t1.Cpu), GPU $($t1.Gpu)        " -NoNewline } catch { }
        }
        $look = if ($Part.Rpm) { $T.LookFixed } else { $T.LookDynamic }
        if (Wait-OrKey $(if ($a.Good) { $look - $turn.Elapsed.TotalSeconds } else { 0.2 })) { return 'a key was pressed' }
    }
}
# The clocks begin anew with each part: an order can take seconds, and the service reads nothing meanwhile.
function Reset-Clocks($Memory) { $Memory.Fresh.Restart(); $Memory.Lap.Restart(); $Memory.OtherMode = $null }
# Changes the mode while the point is on. '' if that went well, otherwise why the point has to end. Heat can make the
# service refuse, so its own verdict is waited for. A refused change wrote and counted nothing and is asked once more.
function Switch-Mode($Before, $Part, $Memory) {
    $refused = $false; $Memory.ChangeWait.Start()
    while ($true) {
        $why = Watch-For 0 $Before $Memory   # the look directly before the order
        if ($why) { return $why }
        if ($Memory.ChangeWait.Elapsed.TotalSeconds -ge $script:T.ChangeWait) { return "BladeControl did not allow the change to $($Part.Text) in time" }
        if ($Memory.Allowed) {
            $order = Send-Mode $Part.Mode
            Reset-Clocks $Memory
            if ($order.Worked) { $Memory.ChangeWait.Stop(); return '' }
            if ($refused -or -not ($order.Good -and $order.Data.Outcome -ceq 'Refused')) { return "the change to $($Part.Text) did not work: $($order.Text)" }
            $refused = $true
        } else { Write-Record "WAITING for $($Part.Text), BladeControl does not allow it yet" }   # also writes the held lines
        if (Wait-OrKey $(if ($Part.Rpm) { $script:T.LookFixed } else { $script:T.LookDynamic })) { return 'a key was pressed' }
    }
}
# '' after the whole point, otherwise why it ended.
function Watch-Point($Point) {
    $memory = @{ Events = $script:Look.TotalEventCount; Stamp = ''; Cpu = $null; Hot = 0; NotRaised = 0; Warm = $null; OtherMode = $null; Allowed = $false; Weak = (New-Object Diagnostics.Stopwatch)
        ChangeWait = (New-Object Diagnostics.Stopwatch); Fresh = [Diagnostics.Stopwatch]::StartNew(); Lap = [Diagnostics.Stopwatch]::StartNew() }
    $before = $null
    foreach ($part in $Point.Parts) {
        if ($part.Kind -ceq 'mode') { $why = Switch-Mode $before $part $memory; if ($why) { return $why } }
        else {
            if ($before) {
                $why = Watch-For 0 $before $memory
                if ($why) { return "at $($before.Text): $why" }
                # Less air is not ordered with a reading in hand that is hot there.
                if ($part.Rpm -lt $before.Rpm -and $part.Rpm -lt $script:T.RpmWeak -and $memory.Cpu -ge $script:T.WeakCpuThrice) { return "at $($before.Text): CPU at $($memory.Cpu) degrees, too hot for $($part.Text)" }
            }
            $order = if ($Point.Dynamic) { Start-Dynamic } else { Send-Fans 'Fixed' $part.Rpm }
            if (-not $order.Worked) { return "$($part.Text) did not start: $($order.Text)" }
            Reset-Clocks $memory; $memory.Stamp = ''; $memory.Hot = 0; $memory.NotRaised = 0
            if ($part.Rpm -and $part.Rpm -lt $script:T.RpmWeak) { $memory.Weak.Start() } else { $memory.Weak.Stop() }
        }
        $script:P.Clocks += [Diagnostics.Stopwatch]::StartNew()
        $before = $part
        $why = Watch-For $part.Seconds $part $memory
        if ($why) { return "at $($part.Text): $why" }
        # The CHECK. Its status is judged first, because the questions about the fans take time.
        $status = Ask 'GetRuntimeStatus' 'null' $script:T.AskShort
        $why = if ($status.Good) { Get-StopReason $status.Data $part $memory } else { "BladeControl does not answer: $($status.Error)" }
        if ($why) { return "at $($part.Text): $why" }
        $name = "$($script:P.Checks.Count + 1), $($part.Text)"
        $script:P.Checks[$name] = Add-Check $name (Get-WantedOn $part) $status
        if ($memory.Lap.Elapsed.TotalSeconds -ge $script:T.Stall) { return "at $($part.Text): this script stood still for $([int]$memory.Lap.Elapsed.TotalSeconds) seconds" }
        if ($script:P.Checks[$name] -cne $script:Fits) { return "the check after $($part.Text) $($script:P.Checks[$name])" }
    }
    ''
}
function Start-Guard($Point) {
    if ((Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash -cne $script:OwnSha) { return 'the file of this script was changed' }
    $name = 'Local\BladeControl.FanRun.' + [guid]::NewGuid() + ".$($Point.Number)"
    $ready, $script:Pressed, $script:FansBack = foreach ($what in 'ready', 'pressed', 'back') {
        New-Object Threading.EventWaitHandle($false, [Threading.EventResetMode]::ManualReset, "$name.$what")
    }
    # Memory that the guard can read also after this process is gone.
    $script:Memory = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew("$name.memory", 128)
    $script:Shared = New-Object IO.BinaryWriter($script:Memory.CreateViewStream())
    Send-ToGuard
    $me = [Diagnostics.Process]::GetCurrentProcess()
    $of = $me.Id, $me.StartTime.ToUniversalTime().Ticks, $name, $Point.Guard, $(if ($Point.Dynamic) { 'Dynamic' } else { 'Fixed' }), ($Point.Speeds -join ','), ($Point.Modes -join ' or ')
    $line = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -OutFolder `"$($script:OutFolder)`" -GuardOf `"$($of -join '|')`""
    if ($script:IsTest) { $line += " -TestPipe $($script:PipeName)" }
    # Hidden, so that it does not take the keys away from this window. It shows itself when it has acted.
    $script:Guard = Start-Process "$PSHOME\powershell.exe" $line -WindowStyle Hidden -PassThru
    $null = $script:Guard.Handle
    Write-Record "GUARD PROCESS $($script:Guard.Id), acts $($Point.Guard) s after the press at the latest"
    if ($ready.WaitOne([int]($script:T.GuardStart * 1000))) { '' } else { 'the guard did not start' }
}
# '' after the whole point, otherwise what happened. $script:P.Back holds the way back if there was a press.
function Invoke-Press($Point) {
    $why = 'it was interrupted'; $mayBeOn = $false
    try {
        $why = Start-Guard $Point
        if ($why) { return }
        # The guard's start takes a moment, so everything is looked at again. From here to the order nothing is printed.
        $why = Find-Obstacle
        if ($why) { return }
        # A load can have begun since the calm time, so one more reading by its rules. For a moment the service gives the
        # same reading again; as in the calm time that is fine until no new one has come for CalmGap.
        $t1 = Get-Temperatures (Ask 'GetTelemetrySample' 'null' $script:T.AskShort).Data
        Write-Record "READING before the press CPU $($t1.Cpu) GPU $($t1.Gpu) at $($t1.Stamp)" -Later
        $why = if (-not $t1.Good) { 'no good temperature' }
            elseif ($t1.Stamp -ceq $script:Stamp -and $script:SinceNew.Elapsed.TotalSeconds -gt $script:T.CalmGap) { "no new temperature for $($script:T.CalmGap) seconds" }
            elseif ($t1.Cpu -ge $script:T.CalmCpu) { "CPU at $($t1.Cpu) degrees" }
            elseif ($t1.Gpu -ge $script:T.CalmGpu) { "GPU at $($t1.Gpu) degrees" }
        if ($why) { $why += ' in the last reading before the press'; return }
        if (Test-KeyPressed) { $why = 'a key was pressed'; return }
        if ($script:CalmEnded.Elapsed.TotalSeconds -gt $script:T.CalmOld) { $why = 'the calm time was too long ago'; return }
        if ($script:Guard.HasExited) { $why = 'the guard was gone'; return }
        $why = 'it was interrupted'
        $script:SessionBefore = [string]$script:Look.SessionId
        $mayBeOn = $true
        $null = $script:Pressed.Set()
        $why = Watch-Point $Point
    } catch { $why = "fault in this script: $($_.Exception.Message)" }
    finally {
        if ($mayBeOn) { $script:P.Back = Give-FansBack }
        if ($script:FansBack) { $null = $script:FansBack.Set() }
        try { Write-Host '' } catch { }
        $script:P.Why = if ($mayBeOn -or -not $why) { $why } else { "nothing was pressed: $why" }
        Write-Record "ENDED: $(if ($why) { $why } else { 'full time' }). HIGHEST CPU $($script:P.MaxCpu) GPU $($script:P.MaxGpu)"
    }
}

# ---------- One point ----------

# Reads the real speed of both fans. Before the press there is no Auto or Stop to count from.
function Read-RealSpeed([switch]$Before) {
    $script:Which = if ($Before) { 'BEFORE' } else { 'AFTER' }
    Say ''
    Say "The real speed $($script:Which) the point is read:" 'White'
    Say '    ############################################' 'Yellow'
    Say '    #   P R E S S   N O T H I N G   N O W      #' 'Yellow'
    Say '    ############################################' 'Yellow'
    # Only $script: names in the block, because it runs while the reader's own names are in use.
    $since = if (-not $Before) { $script:P.Back.Since }
    $reading = try { & $script:ReadFans -SinceAuto $since -OnLine { param($text) Write-Record "READER $($script:Which): $text" } } catch { [pscustomobject]@{ Word = 'failed'; Reason = $_.Exception.Message; Pairs = @() } }
    foreach ($pair in $reading.Pairs) {
        Say ("  {0,-24} fan 1: {1,-6} fan 2: {2}" -f $(if ($Before) { 'before' } else { "$($pair.SecondsSinceAuto) s after $(if ($script:Dynamic) { 'Stop' } else { 'Auto' })" }), $pair.Fan1, $pair.Fan2) 'White'
        $text = "$($pair.Fan1)/$($pair.Fan2)"; if ($Before) { $script:P.SpeedBefore = $text } else { $script:P.SpeedAfter += "$($pair.SecondsSinceAuto) s: $text" }
    }
    $word = if ($reading.Word -cin 'good', 'few', 'not free') { $reading.Word } else { 'failed' }
    Say "Reading $($script:Which): $word. $($reading.Reason)" 'White'
    if ($word -ceq 'few') { Say 'FEWER THAN FIVE GOOD PAIRS.' 'Yellow' }
    if (-not $Before -and $script:Dynamic) { Say "The last speed Dynamic asked for before the Stop: $($script:P.Target) RPM." }
    $word
}
# '' after a full point, otherwise what happened.
function Invoke-Point($Point, $Whole) {
    $script:Dynamic = $Point.Dynamic; $script:Speeds = $Point.Speeds; $script:Session = ''; $script:SentAt = $script:NotSent
    if (Test-KeyPressed) { return 'a key was pressed' }
    if ($Whole.Elapsed.TotalSeconds + $Point.Seconds + $script:T.BesidesLongest -gt $script:T.RunMax) { return "it could end later than $($script:T.RunMax / 60) minutes after the start, so it was not begun" }
    $no = Find-Obstacle
    if ($no) { return $no }
    if ($null -eq $script:EventsFrom) { $script:EventsFrom = [long]$script:Look.TotalEventCount }
    $wanted = Get-ModeText $Point.Mode
    if ($script:Modes[0] -cne $wanted) {
        Say "Mode $wanted ..."
        $order = Send-Mode $Point.Mode
        if (-not $order.Worked) { return "$wanted did not work: $($order.Text)" }
        if ((Get-ModeText (Read-Mode)) -cne $wanted) { return "$wanted did not come on" }
    }
    Say "$($script:T.Settle) seconds of rest ..."
    if (Wait-OrKey $script:T.Settle) { return 'a key was pressed' }
    $no = Find-Obstacle
    if ($no) { return $no }
    if ($script:ReadFans -and (Read-RealSpeed -Before) -cnotin 'good', 'few') { return 'without a good reading before it nothing was pressed' }
    Say 'Waiting for a calm minute ...'
    $no = Wait-Calm
    $script:CalmEnded = [Diagnostics.Stopwatch]::StartNew()
    if (-not $no) { $no = Find-Obstacle }
    if ($no) { return $no }
    Say "$($Point.Text). Any key stops it."
    $null = Invoke-Press $Point
    $back = $script:P.Back
    if (-not $back) { return $script:P.Why }
    if ($back.Proven -and $back.Clean -and $back.Since -and -not $script:P.Why -and $script:ReadFans) {
        # Several readings with the same clock show the way down. The first one alone decides whether the point counts.
        for ($i = 1; $i -le $script:T.Readings; $i++) {
            if ($i -gt 1 -and -not (Test-Proven)) { Say 'It is not proven any more that the laptop has the fans. No further reading.' 'Yellow'; break }
            $word = Read-RealSpeed
            if ($i -eq 1) { $script:P.Reading = $word }
            if ($word -cnotin 'good', 'few') { break }
        }
    }
    Say $back.Words 'White'
    # From the answers that were the proof, so that nothing was asked before the reading.
    if ($back.Proven) { $script:P.Checks['the way back'] = Add-Check "$($Point.Number), the way back" (Get-WantedIdle $script:Modes[0]) $back.Status $back.Fans }
    if (-not $script:Guard.WaitForExit([int]($script:T.GuardEnd * 1000))) { $script:P.Guard = "its guard (process $($script:Guard.Id)) did not end" }
    elseif ($script:Guard.ExitCode -ne 0) { $script:P.Guard = "its guard ended with code $($script:Guard.ExitCode)" }
    $script:P.Why
}
# Fetches the service's events since the last time. Never while something is on.
function Save-Events {
    if ($null -eq $script:EventsFrom) { return }
    $T = $script:T; $script:P.Events = 'the events were not all saved'; $missing = ''
    $a = Ask 'GetRuntimeStatus'
    if (-not $a.Good -or $a.Data.State -cin 'Starting', 'Running', 'Stopping' -or -not (Test-False $a.Data.FixedProtection.IsWatching)) { throw 'the events are not asked for while Fixed or Dynamic may be on' }
    $file = Join-Path $script:OutFolder 'events.jsonl'
    for ($i = 1; $i -le $T.EventRequests; $i++) {
        $a = Ask 'GetRuntimeEvents' ('{"AfterSequence":' + $script:EventsFrom + ',"MaximumEvents":' + $T.EventBatch + '}') $T.EventAnswer
        [IO.File]::AppendAllText($file, (Hide-Person $a.Raw) + "`n")   # before it is judged, so a strange answer is kept too
        if (-not $a.Good) { throw "the events were not all saved: $($a.Error)" }
        if ($a.Data.GapDetected) { Write-Record 'EVENTS the service says GapDetected' }
        $events = @($a.Data.Events)
        if ([long]$a.Data.LatestAvailableSequence -lt $script:EventsFrom) { throw 'the numbers of the events went back' }
        if ($events.Count -eq 0) {
            if ([long]$a.Data.LatestAvailableSequence -gt $script:EventsFrom) { throw 'newer events were announced, but none came' }
            $script:P.Events = $missing; Write-Record "EVENTS saved up to $($script:EventsFrom). $missing"; return
        }
        foreach ($e in $events) {
            $n = [long]$e.Sequence
            if ($n -le $script:EventsFrom) { throw "event $n came after event $($script:EventsFrom)" }
            if ($n -ne $script:EventsFrom + 1 -and -not $missing) { $missing = "the events have a gap after number $($script:EventsFrom)" }
            $script:EventsFrom = $n
        }
        Wait-Seconds $T.EventPause
    }
    throw 'there are more events than were asked for'
}
# Everything that speaks against a point. The next one starts only if this is empty.
function Get-Against($Of, $Point) {
    $a = Ask 'GetRuntimeStatus'; $s = $a.Data
    if ($Of.Why) { $Of.Why }
    foreach ($name in $Of.Checks.Keys) { if ($Of.Checks[$name] -cne $script:Fits -and -not ($Of.Why -clike '*DIFFERS*' -and $name -cne 'the way back')) { "check $name $($Of.Checks[$name])" } }
    $missing = $Point.Parts.Count + 1 - $Of.Checks.Count; if ($missing) { "$missing check(s) not reached" }
    if ($Of.Back) {
        if (-not $Of.Back.Proven) { $Of.Back.Words } elseif (-not $Of.Back.Clean) { 'the fans did not come back in the normal way' } elseif (-not $Of.Back.Since) { 'no Auto or Stop of this script was answered' }
    }
    if ($script:ReadFans -and -not $Of.Why -and $Of.Reading -cnotin 'good', 'few') { "the first reading after it: '$($Of.Reading)'" }
    if ($Of.Events) { $Of.Events }
    if ($Of.Guard) { $Of.Guard }
    if (-not $a.Good) { "the service does not answer: $($a.Error)" }
    elseif ($s.RuntimeBuild -cne $script:Build) { "the service is now build '$($s.RuntimeBuild)'" }
    if ($s.LastFailureReason) { "BladeControl reports a failure: $($s.LastFailureReason)" }
    if ($s.EmergencyStatus) { "BladeControl reports an emergency: $($s.EmergencyStatus)" }
    if ($a.Good -and $s.PerformanceApplyCount -notin $script:Counts) { 'BladeControl counts another number of mode changes than this script' }
    if ($script:FileFault) { 'not everything could be written into the file' }
}
# Goes through the points until one has something against it. The last one is judged after the old mode is back.
function Invoke-Points {
    $whole = [Diagnostics.Stopwatch]::StartNew()
    foreach ($point in $script:Points) {
        # New for each point, so nothing of the one before can speak for it.
        $script:P = [pscustomobject]@{ Point = $point; Why = 'it was interrupted'; Checks = [ordered]@{}; Back = $null; MaxCpu = $null; MaxGpu = $null; Target = $null
            SpeedBefore = ''; SpeedAfter = @(); Reading = 'none'; Events = 'its events were not saved'; Guard = ''; Clocks = @(); Against = $null }
        $script:Done += $script:P
        Say ''
        Say "POINT $($point.Number) of $($script:Points.Count): mode $(Get-ModeText $point.Mode), $($point.Text)" 'Cyan'
        $script:P.Why = Invoke-Point $point $whole
        if ($script:P.Why) { Say "Point $($point.Number): $($script:P.Why.TrimEnd('.'))." 'Yellow'; return }
        if ($point.Number -eq $script:Points.Count) { return }
        try { Save-Events } catch { $script:P.Events = $_.Exception.Message }
        $script:P.Against = @(Get-Against $script:P $point)
        if ($script:P.Against) { return }
    }
}

# ---------- The end of the run ----------

# Puts the old mode back, unless there was a lock or a fault, or the mode is not one that this script left.
function Restore-Mode {
    if (-not $script:Found) { return }
    $old = Get-ModeText $script:Found; $no = ''; $back = $script:P.Back
    if ($script:Modes.Count -eq 1 -and $script:Modes[0] -ceq $old) { return }
    $proven = Test-Proven; $s = (Ask 'GetRuntimeStatus').Data; $mode = Read-Mode
    if ((Get-ModeText $mode) -ceq $old) { Say "The old mode is still on: $old."; return }
    if ($back -and -not ($back.Proven -and $back.Clean)) { $no = 'the fans did not come back in the normal way' }
    elseif (-not $proven) { $no = 'it is not proven that the laptop has the fans' }
    elseif ($s.PerformanceApplyCount -notin $script:Counts) { $no = 'somebody else changed the mode' }
    elseif ((Get-ModeText $mode) -cnotin $script:Modes) { $no = "the mode is $(Get-ModeText $mode), which this script did not leave" }
    if (-not $no) {
        $order = Send-Mode $script:Found
        if ((Get-ModeText (Read-Mode)) -ceq $old -and $order.Worked) { Say "The old mode is back: $old."; return }
        $no = "BladeControl did not confirm it. $($order.Text)"
    }
    Say "The old mode ($old) was NOT put back: $no. Choose it in BladeControl if you want it." 'Yellow'
}
function Save-LastStatus {
    $null = Ask 'GetRuntimeStatus'
    [IO.File]::WriteAllText((Join-Path $script:OutFolder 'last-status.json'), (Hide-Person $script:LastStatusRaw))
}
function Show-Table {
    $rows = foreach ($d in $script:Done) {
        # How long each part was really on: until the answer to the next order.
        $real = for ($i = 0; $i -lt $d.Clocks.Count; $i++) {
            $next = if ($i + 1 -lt $d.Clocks.Count) { $d.Clocks[$i + 1] } else { $d.Back.Since }
            if ($next) { [math]::Round(($d.Clocks[$i].Elapsed - $next.Elapsed).TotalSeconds, 1) } else { '?' }
        }
        $checks = @($d.Checks.Values); $good = @($checks | Where-Object { $_ -ceq $script:Fits }).Count
        [pscustomobject]@{ Point = $d.Point.Number; Mode = Get-ModeText $d.Point.Mode
            Set = ($d.Point.Parts | ForEach-Object { "$($_.Text -replace ' RPM') $($_.Seconds)" }) -join ', '; 'Real s' = $real -join ', '
            Checks = "$good of $($d.Point.Parts.Count + 1)"; Before = $d.SpeedBefore; 'First after' = $(if ($d.SpeedAfter) { $d.SpeedAfter[0] }); 'Last after' = $(if ($d.SpeedAfter) { $d.SpeedAfter[-1] })
            Target = $d.Target; CPU = $d.MaxCpu; GPU = $d.MaxGpu; Against = $(if ($d.Against) { $d.Against -join '; ' } else { 'nothing' }) }
    }
    foreach ($line in ($rows | Format-Table -Property * -AutoSize | Out-String -Width 1000) -split '\r?\n') { if ($line.Trim()) { Say $line.TrimEnd() 'White' } }
}
# The last line of the file, and the exit code. "complete" only if every one of these agrees.
function Show-Verdict([string]$Ended) {
    $proven = Test-Proven; $mode = Get-ModeText (Read-Mode)
    $against = @(
        if ($Ended) { $Ended }
        foreach ($d in $script:Done) { foreach ($text in $d.Against) { "Point $($d.Point.Number): $($text.TrimEnd('.'))." } }
        if (-not $script:Done -or $script:Done.Count -lt $script:Points.Count) { "Only $($script:Done.Count) of $($script:Points.Count) points were begun." }
        if (-not $proven) { 'It is not proven that the laptop has the fans.' }
        if ($mode -cne (Get-ModeText $script:Found)) { "The mode is '$mode', not the old one." }
        if ($script:AtTheEnd -cne $script:Fits) { "Check at the end: $($script:AtTheEnd)." }
        if ($script:NotDone) { "Not done: $($script:NotDone -join '; ')." }
        if ($script:FileFault) { 'Not everything could be written into the file.' })
    $sent = $script:ExitCode -eq 4
    if (-not $against -and -not $script:ReadFans) { Say 'Complete, without the real speed: it was not read.' 'White' }
    if ($against) { Say "VERDICT: not $(if ($proven) { 'complete' } else { 'proven' }). $(if (-not $sent) { 'No order was sent. ' })$($against -join ' ')" 'Yellow' } else { Say 'VERDICT: complete' 'Green' }
    $script:ExitCode = if (-not $sent) { 2 } elseif (-not $proven) { 4 } elseif ($against -or $script:FileFault) { 3 } else { 0 }
}

# ---------- The guard ----------

# Twice: in a process that was started hidden, Windows ignores the value of the first call.
function Show-GuardWindow { foreach ($call in 1, 2) { $null = [GuardNative]::ShowWindow([GuardNative]::GetConsoleWindow(), 5) } }
function Wait-ForReader { $null = Read-Host 'Press Enter to close this window' }
# Everything it needs stands in -GuardOf. It never opens the list.
function Invoke-Guard {
    $T = $script:T; $of = $GuardOf -split '\|'
    if ($of.Count -ne 7 -or $of[0] -notmatch '^\d+$' -or $of[1] -notmatch '^\d+$' -or $of[2] -notmatch '^Local\\[\w.-]+\.\d+$' -or $of[3] -notmatch '^\d{1,3}$' -or
        -not (($of[4] -ceq 'Fixed' -and $of[5] -match '^\d{4}(,\d{4})*$') -or ($of[4] -ceq 'Dynamic' -and $of[5] -ceq '')) -or -not $of[6]) { return }
    $name = $of[2]; $script:Dynamic = $of[4] -ceq 'Dynamic'; $script:Speeds = @($of[5] -split ',' | Where-Object { $_ } | ForEach-Object { [int]$_ })
    # GetTickCount64 goes on while the laptop sleeps.
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class GuardNative {
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr w, int how); }'
    $watched = [Diagnostics.Process]::GetProcessById([int]$of[0])
    $null = $watched.Handle
    if ($watched.StartTime.ToUniversalTime().Ticks -ne [long]$of[1]) { return }
    $ready, $pressed, $back = foreach ($what in 'ready', 'pressed', 'back') { [Threading.EventWaitHandle]::OpenExisting("$name.$what") }
    $memory = New-Object IO.BinaryReader([IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting("$name.memory").CreateViewStream())
    try { Open-Record "guard-$(($name -split '\.')[-1]).txt" } catch { }
    Write-Record "GUARD process $PID watches process $($of[0]) for $($of[3]) s from the press"
    $null = $ready.Set()
    $end = $null
    while (-not $watched.HasExited) {
        if ($back.WaitOne(200)) { Write-Record 'GUARD the script has ended the way back itself; nothing to do'; $script:ExitCode = 0; return }
        if (-not $end -and $pressed.WaitOne(0)) { $end = [GuardNative]::GetTickCount64() + [uint64]([int]$of[3] * 1000) }
        if ($end -and [GuardNative]::GetTickCount64() -ge $end) { break }
    }
    if ($back.WaitOne(0)) { $script:ExitCode = 0; return }
    # First the end of the script, then the order: so it cannot send Fixed after it.
    $late = -not $watched.HasExited
    for ($i = 0; $i -lt 10 -and -not $watched.HasExited; $i++) { try { $watched.Kill() } catch { }; $null = $watched.WaitForExit(500) }
    if ($pressed.WaitOne(0)) {
        $script:SentAt = New-Object DateTime($memory.ReadInt64(), [DateTimeKind]::Utc)
        $id = try { $memory.ReadString() } catch { '' }
        if ($id -match '^[0-9a-f-]{36}$') { $script:Session = $id }
        $words = (Give-FansBack).Words
    } else { $words = 'Nothing had been pressed, so no order was sent.' }
    Write-Record "GUARD acted. Start sent at $($script:SentAt.ToString('o')), our session '$($script:Session)'"
    $script:RunLock.Dispose()
    Show-GuardWindow
    Say "The script $(if ($late) { 'took too long and was ended' } else { 'was gone' }) before the fans were back. This guard did the rest:" 'Yellow'
    Say $words 'White'
    Say "The mode may still be $($of[6]). Choose yours in BladeControl." 'White'
    Wait-ForReader
}

# ---------- The whole run ----------

# The reader's bytes are read once; exactly what was compared is run, in a module of its own.
function Import-Reader {
    if (-not $Reader -and -not $ReaderSha256) { return }
    if (-not ($Reader -and $ReaderSha256)) { throw '-Reader and -ReaderSha256 belong together. Nothing was sent.' }
    $path = (Resolve-Path -LiteralPath $Reader).ProviderPath
    if ($script:IsTest -and (Split-Path $path) -ne $script:OutFolder) { throw 'A test uses only a reader in its own folder. Nothing was sent.' }
    $bytes = [IO.File]::ReadAllBytes($path)
    if (((New-Object Security.Cryptography.SHA256Managed).ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join '' -ne $ReaderSha256) { throw 'The reader is not the checked file. Nothing was sent.' }
    $code = (New-Object IO.StreamReader((New-Object IO.MemoryStream(, $bytes)))).ReadToEnd()
    $script:ReadFans = (New-Module -ScriptBlock ([scriptblock]::Create($code)) -Function 'Invoke-FanReading').ExportedFunctions['Invoke-FanReading']
    if (-not $script:ReadFans) { throw 'The reader has no Invoke-FanReading. Nothing was sent.' }
}
function Invoke-Run {
    if ([Console]::IsInputRedirected) { throw 'Start it in a normal PowerShell window. Nothing was sent.' }
    if (-not $List) { throw 'Name a list: -List <file>. Nothing was sent.' }
    $path = (Resolve-Path -LiteralPath $List).ProviderPath; $bytes = [IO.File]::ReadAllBytes($path)
    $text = (New-Object IO.StreamReader((New-Object IO.MemoryStream(, $bytes)))).ReadToEnd()
    $script:Points = @(Read-List $text)
    Import-Reader
    try { Open-Record 'fan-run.txt' } catch { Write-Host "No file can be written there, so nothing was sent. $($_.Exception.Message)"; $script:ExitCode = 2; return }
    $sha = (Get-FileHash -InputStream (New-Object IO.MemoryStream(, $bytes)) -Algorithm SHA256).Hash
    Write-Record "ENGINE SHA-256 $($script:OwnSha). LIST $(Split-Path $path -Leaf), SHA-256 ${sha}:`r`n$text"
    if (-not $script:Build) {
        $a = Ask 'GetRuntimeStatus'
        Show-Plan
        if (-not $a.Good) { Say "BladeControl does not answer: $($a.Error)." 'Yellow' }
        else {
            $more = if ($Reader) { " -Reader `"$Reader`" -ReaderSha256 $ReaderSha256" }
            Say "No -Build was given, so nothing is sent. The service is build '$($a.Data.RuntimeBuild)'. If you want this run on it:" 'White'
            Say "powershell -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -List `"$path`" -Build `"$($a.Data.RuntimeBuild)`"$more" 'White'
        }
        $script:ExitCode = 2; return
    }
    $no = Find-Obstacle
    if ($no) { Say "$no No order was sent."; $script:ExitCode = 2; return }
    Show-Plan
    if (-not [string]::IsNullOrWhiteSpace($YesFrom)) { Say "A yes was handed over: $YesFrom" 'Cyan' }
    elseif ((Read-Yes) -cne 'yes') { Say 'No yes. No order was sent.'; $script:ExitCode = 2; return }
    $ended = 'The run was interrupted.'
    try {
        try { [Console]::TreatControlCAsInput = $true } catch { }   # Ctrl+C is then a key like any other
        Invoke-Points
        $ended = ''
    } catch { $ended = "Fault in this script: $($_.Exception.Message)." }
    finally {
        if ($ended) { Say $ended 'Yellow' }
        foreach ($last in { Restore-Mode }, { $script:AtTheEnd = Add-Check 'at the end' (Get-WantedIdle (Get-ModeText $script:Found)) }, { Save-Events }, { Save-LastStatus },
            { if ($script:P -and $null -eq $script:P.Against) { $script:P.Against = @(Get-Against $script:P $script:P.Point) } }, { Show-Table }) {
            try { & $last } catch { $script:NotDone += $_.Exception.Message; Say "Not done: $($_.Exception.Message)" 'Yellow' }
        }
        Say "Files: $($script:OutFolder)"
        # Ctrl+C stays a key until the verdict stands: an interrupt before it would end with the code 0.
        try { Show-Verdict $ended } finally { try { [Console]::TreatControlCAsInput = $false } catch { } }
    }
}

if ($script:IsTest) { . (Join-Path $script:OutFolder 'test-hooks.ps1') }
# Only one run at a time. The lock lives as long as the script or its guard holds it.
$isFirst = $false
$script:RunLock = New-Object Threading.Mutex($false, "Global\BladeControl.ShortLook.$($script:PipeName)", [ref]$isFirst)
try {
    if ($script:IsGuard) { Invoke-Guard }
    elseif (-not $isFirst) { Write-Host 'Another run or its guard is still working. Nothing was sent.' -ForegroundColor Yellow; $script:ExitCode = 2 }
    else { Invoke-Run }
} catch { Write-Host $_.Exception.Message -ForegroundColor Red; Write-Record "FAULT $($_.Exception.Message)" }
finally {
    $script:RunLock.Dispose()
    # A full disk can throw here too. That must not change the code into 1, which means that nothing was sent.
    if ($script:Out) { try { $script:Out.Dispose() } catch { if ($script:ExitCode -eq 0) { $script:ExitCode = 3 } } }
}
exit $script:ExitCode
