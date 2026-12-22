<#
.SYNOPSIS
    Installs the MSI, lets the service end itself, and counts what Windows does then.

.DESCRIPTION
    For a throwaway GitHub machine only: it installs BladeControl. It refuses to run anywhere
    else.

    A GitHub machine has no Razer controller, so the real service cannot start its work there
    and ends itself with result 1. That is the failure being measured.

    The installer's own start of the service is left out, so that the first start is made and
    counted here. Everything else, the recovery settings included, is what a user gets.

    For the normal stop a stand-in takes the place of the real program: the same service host
    without the hardware, so that there is a running service to stop. This comes first, because
    Windows counts failures for a day and does nothing after the third: a wrong restart would
    not show any more later on.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This script installs BladeControl. It runs only on a GitHub-hosted machine.'
}

$service = 'BladeControl.Runtime'
$artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$began = Get-Date
$problems = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string]$Message) Write-Host "`n=== $Message ===" -ForegroundColor Cyan }

function Invoke-ComMethod {
    param($Target, [string]$Name, [object[]]$Arguments)
    # COM refuses values that PowerShell has wrapped, such as the result of Join-Path.
    $plain = [object[]]@(foreach ($argument in $Arguments) { $argument.PSObject.BaseObject })
    $Target.GetType().InvokeMember($Name, 'InvokeMethod', $null, $Target, $plain)
}

# --- Counting starts ------------------------------------------------------------------------
# Windows reports every process it creates, so a service that lives for a moment is counted too.
# The name in that report can be cut to 14 characters.
Register-CimIndicationEvent -Query 'SELECT * FROM Win32_ProcessStartTrace' -SourceIdentifier ServiceStarts
function Get-ServiceStarts {
    Get-Event -SourceIdentifier ServiceStarts -ErrorAction SilentlyContinue |
        Where-Object { $_.SourceEventArgs.NewEvent.ProcessName -like 'BladeControl.S*' }
}

function Get-StartCount { @(Get-ServiceStarts).Count }

function Watch-Service {
    param([int]$Seconds, [int]$StartsBefore)
    $until = (Get-Date).AddSeconds($Seconds)
    $last = ''
    while ((Get-Date) -lt $until) {
        $now = '{0}, starts: {1}' -f (Get-Service $service).Status, ((Get-StartCount) - $StartsBefore)
        if ($now -ne $last) { Write-Host ('  {0:HH:mm:ss.f}  {1}' -f (Get-Date), $now); $last = $now }
        Start-Sleep -Milliseconds 250
    }
}

# --- Install --------------------------------------------------------------------------------
Write-Step 'Installing'
$msi = Get-ChildItem -File -Filter '*.msi' $artifacts | Select-Object -First 1
if (-not $msi) { throw "No MSI in $artifacts." }
$copy = Join-Path $env:RUNNER_TEMP 'restart-check.msi'
Copy-Item -LiteralPath $msi.FullName -Destination $copy -Force
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = Invoke-ComMethod $installer 'OpenDatabase' @($copy, 1)
$view = Invoke-ComMethod $database 'OpenView' @("DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'StartServices'")
Invoke-ComMethod $view 'Execute' @() | Out-Null
Invoke-ComMethod $view 'Close' @() | Out-Null
Invoke-ComMethod $database 'Commit' @() | Out-Null
foreach ($object in $view, $database, $installer) {
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) | Out-Null
}
$log = Join-Path $env:RUNNER_TEMP 'restart-check.log'
$setup = Start-Process msiexec.exe -Wait -PassThru -ArgumentList '/i', "`"$copy`"", '/qn', '/norestart', '/l*v', "`"$log`""
if ($setup.ExitCode -ne 0) {
    Get-Content $log -Tail 80
    throw "msiexec ended with $($setup.ExitCode)."
}
& sc.exe qc $service
& sc.exe qfailure $service
& sc.exe qfailureflag $service

# --- A normal stop --------------------------------------------------------------------------
function Set-ServiceProgram {
    param([string]$CommandLine)
    $answer = Get-CimInstance Win32_Service -Filter "Name='$service'" |
        Invoke-CimMethod -MethodName Change -Arguments @{ PathName = $CommandLine }
    if ($answer.ReturnValue -ne 0) { throw "Could not change the service's program ($($answer.ReturnValue))." }
}

$installed = (Get-CimInstance Win32_Service -Filter "Name='$service'").PathName
$standIn = Join-Path $artifacts 'stand-in'
& dotnet publish (Join-Path $PSScriptRoot '../tests/BladeControl.Service.StandIn') -c Release -o $standIn --nologo
if ($LASTEXITCODE -ne 0) { throw 'Stand-in publish failed.' }
foreach ($case in @(
    @{ Title = 'a normal stop'; Argument = '' },
    @{ Title = 'a normal stop during which something fails'; Argument = ' fail-while-stopping' })) {
    Write-Step "The service gets $($case.Title)"
    Set-ServiceProgram "`"$standIn\BladeControl.StandIn.exe`"$($case.Argument)"
    $before = (Get-StartCount)
    Start-Service $service
    Watch-Service -Seconds 5 -StartsBefore $before
    if ((Get-Service $service).Status -ne 'Running') { throw 'The stand-in is not running.' }
    Stop-Service $service
    Watch-Service -Seconds 35 -StartsBefore $before
    $starts = (Get-StartCount) - $before
    & sc.exe queryex $service
    if ($starts -ne 1 -or (Get-Service $service).Status -ne 'Stopped') {
        $problems.Add("The service did not stay stopped after $($case.Title) ($starts starts).")
    }
}
Set-ServiceProgram $installed

# --- A service that keeps failing -----------------------------------------------------------
Write-Step 'The service ends itself because of a failure'
$before = (Get-StartCount)
& sc.exe start $service
# Two restarts are due about 20 and 40 seconds after the first end. The rest of the time shows
# that no third one follows.
Watch-Service -Seconds 100 -StartsBefore $before
$starts = (Get-StartCount) - $before
& sc.exe queryex $service
if ($starts -lt 2) { $problems.Add("Windows did not start the service again after a failure ($starts start).") }
elseif ($starts -ne 3) { $problems.Add("Expected the first start and two restarts, counted $starts starts.") }
if ((Get-Service $service).Status -ne 'Stopped') { $problems.Add('The failing service was not left stopped.') }

# --- What Windows wrote down ----------------------------------------------------------------
Write-Step 'Starts'
Get-ServiceStarts | ForEach-Object { '  {0:HH:mm:ss.f}  {1}' -f $_.TimeGenerated, $_.SourceEventArgs.NewEvent.ProcessName }
Write-Step 'Windows event log'
Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $began } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -like '*BladeControl*' } | Sort-Object TimeCreated |
    ForEach-Object { '  {0:HH:mm:ss.f}  {1}  {2}' -f $_.TimeCreated, $_.Id, $_.Message }
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $began } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -like '*BladeControl*' -and $_.ProviderName -ne 'MsiInstaller' } | Sort-Object TimeCreated |
    ForEach-Object { '  {0:HH:mm:ss.f}  {1}  {2}' -f $_.TimeCreated, $_.ProviderName, $_.Message }

Unregister-Event -SourceIdentifier ServiceStarts
Write-Step 'Result'
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "::error::$_" }
    exit 1
}
Write-Host 'It stays stopped after a normal stop. After a failure Windows restarts it twice, then leaves it stopped.'
exit 0
