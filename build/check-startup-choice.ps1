<#
.SYNOPSIS
    Installs BladeControl versions over each other and checks that "start with Windows" keeps
    what the user chose.

.DESCRIPTION
    For a throwaway GitHub machine only: it installs BladeControl. It refuses to run anywhere
    else.

    The choice is the BladeControl value in the user's Run key. The app adds that value when the
    setting is switched on and deletes it when it is switched off; this script does the same.

    Two updates are checked: from the released 0.1.6 to this version, and from this version to a
    later one. The later one is this MSI with another product code and version number.
#>
[CmdletBinding()]
param(
    # The MSI of release 0.1.6.
    [Parameter(Mandatory)][string]$ReleasedMsi,
    # The MSI built from this commit.
    [Parameter(Mandatory)][string]$NewMsi
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This script installs BladeControl. It runs only on a GitHub-hosted machine.'
}

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$app = Join-Path $env:ProgramFiles 'BladeControl\BladeControl.UI.exe'
$problems = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string]$Message) Write-Host "`n=== $Message ===" -ForegroundColor Cyan }

function Invoke-Com {
    param($Target, [string]$Name, [object[]]$Arguments = @(), [string]$Kind = 'InvokeMethod')
    # COM refuses values that PowerShell has wrapped, such as the result of Join-Path.
    $plain = [object[]]@(foreach ($argument in $Arguments) { $argument.PSObject.BaseObject })
    $Target.GetType().InvokeMember($Name, $Kind, $null, $Target, $plain)
}

# --- Packages -------------------------------------------------------------------------------
# Without a Razer controller the service ends itself at once, and an install that waits for it to
# start would fail. So the copies leave that one step out; the rest is what a user gets.
function New-Package {
    param([string]$Source, [string]$Name, [string]$Version)
    $copy = Join-Path $env:RUNNER_TEMP "$Name.msi"
    Copy-Item -LiteralPath $Source -Destination $copy -Force
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = Invoke-Com $installer 'OpenDatabase' @($copy, 1)
    $changes = @("DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'StartServices'")
    if ($Version) {
        $code = [guid]::NewGuid().ToString('B').ToUpperInvariant()
        $changes += "UPDATE ``Property`` SET ``Value`` = '$code' WHERE ``Property`` = 'ProductCode'"
        $changes += "UPDATE ``Property`` SET ``Value`` = '$Version' WHERE ``Property`` = 'ProductVersion'"
    }
    foreach ($change in $changes) {
        $view = Invoke-Com $database 'OpenView' @($change)
        Invoke-Com $view 'Execute' | Out-Null
        Invoke-Com $view 'Close' | Out-Null
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) | Out-Null
    }
    # Every package needs its own package code, or Windows takes it for the one already installed.
    $summary = Invoke-Com $database 'SummaryInformation' @(1) 'GetProperty'
    Invoke-Com $summary 'Property' @(9, [guid]::NewGuid().ToString('B').ToUpperInvariant()) 'SetProperty' | Out-Null
    Invoke-Com $summary 'Persist' | Out-Null
    Invoke-Com $database 'Commit' | Out-Null
    foreach ($object in $summary, $database, $installer) {
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) | Out-Null
    }
    $copy
}

function Invoke-Setup {
    param([string]$Action, [string]$Msi)
    $script:log = Join-Path $env:RUNNER_TEMP ('startup-{0:HHmmssfff}.log' -f (Get-Date))
    $setup = Start-Process msiexec.exe -Wait -PassThru -ArgumentList $Action, "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$log`""
    Write-Host ('  msiexec {0} {1}: {2}' -f $Action, (Split-Path -Leaf $Msi), $setup.ExitCode)
    $setup.ExitCode
}

function Install-Package {
    param([string]$Msi)
    if ((Invoke-Setup '/i' $Msi) -ne 0) { Get-Content $log -Tail 80 | Out-Host; throw "Installing $Msi failed." }
    $products = @(Get-InstalledVersions)
    Write-Host "  installed now: $($products -join ', ')"
    if ($products.Count -ne 1) { throw "Expected one installed BladeControl, found $($products.Count)." }
}

function Uninstall-Package {
    param([string]$Msi)
    if ((Invoke-Setup '/x' $Msi) -ne 0) { Get-Content $log -Tail 80 | Out-Host; throw "Removing $Msi failed." }
    if (@(Get-InstalledVersions).Count) { throw 'BladeControl is still installed.' }
}

function Get-InstalledVersions {
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' |
        Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -eq 'BladeControl' } |
        ForEach-Object { $_.DisplayVersion }
}

# --- The choice -----------------------------------------------------------------------------
function Get-Startup { (Get-Item $runKey).GetValue('BladeControl') }

function Set-Startup {
    param([bool]$On)
    if ($On) { Set-ItemProperty $runKey -Name BladeControl -Value "`"$app`"" }
    else { Remove-ItemProperty $runKey -Name BladeControl }
    Write-Host "  user switches it $(if ($On) { 'on' } else { 'off' })"
}

function Assert-Startup {
    param([bool]$On, [string]$When)
    $value = Get-Startup
    $right = if ($On) { $value -eq "`"$app`"" } else { $null -eq $value }
    $shown = if ($null -eq $value) { 'off' } else { "on: $value" }
    Write-Host "  $(if ($right) { 'ok   ' } else { 'WRONG' }) $When -> $shown"
    if (-not $right) { $problems.Add("$When it should be $(if ($On) { 'on' } else { 'off' }), but it is $shown.") }
}

if (-not (Test-Path $runKey)) { New-Item $runKey -Force | Out-Null }
$released = New-Package $ReleasedMsi 'released'
$new = New-Package $NewMsi 'new'
$later = New-Package $NewMsi 'later' '0.99.0'

Write-Step 'Does the untouched installer finish here?'
if ((Invoke-Setup '/i' $ReleasedMsi) -eq 0) { Uninstall-Package $ReleasedMsi }
else { Select-String -Path $log -Pattern 'Error 19\d\d|Return value 3' | ForEach-Object { "  $($_.Line)" } | Out-Host }
Assert-Startup $false 'Before the first install'

Write-Step 'First install'
Install-Package $new
Assert-Startup $true 'After a first install'

Write-Step 'On, then an update to a later version'
Install-Package $later
Assert-Startup $true 'On before an update from this version, after it'
Uninstall-Package $later
Assert-Startup $false 'After removing BladeControl'

Write-Step 'Off, then an update to a later version'
Install-Package $new
Set-Startup $false
Install-Package $later
Assert-Startup $false 'Off before an update from this version, after it'

Write-Step 'Switched on again after that update, then removed'
Set-Startup $true
Uninstall-Package $later
Assert-Startup $false 'After switching it on again and removing BladeControl'

Write-Step 'On in 0.1.6, then an update to this version'
Install-Package $released
Assert-Startup $true 'After a first install of 0.1.6'
Install-Package $new
Assert-Startup $true 'On before an update from 0.1.6, after it'
Uninstall-Package $new

Write-Step 'Off in 0.1.6, then an update to this version'
Install-Package $released
Set-Startup $false
Install-Package $new
Assert-Startup $false 'Off before an update from 0.1.6, after it'
Uninstall-Package $new

Write-Step 'Result'
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "::error::$_" }
    exit 1
}
Write-Host 'A first install switches it on. An update keeps the choice. Removing BladeControl removes it.'
exit 0
