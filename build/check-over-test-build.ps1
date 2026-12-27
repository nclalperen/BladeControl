<#
.SYNOPSIS
    Installs one given installer, or a second one over it, and lists what is on the machine.

.DESCRIPTION
    For a throwaway GitHub machine only: it installs BladeControl. It refuses to run anywhere
    else.

    A GitHub machine has no Razer controller. The real service ends itself there, so an install
    that waits for its start cannot end well. "old" and "new" show that with the untouched
    files. "clean" and "over" use copies without that one step, StartServices.

    In "over" a stand-in without hardware runs as the service when the update begins, so the
    update has a running service to stop. It says nothing about the real service.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('old', 'new', 'clean', 'over')][string]$Try)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This script installs BladeControl. It runs only on a GitHub-hosted machine.'
}

$service = 'BladeControl.Runtime'
$folder = Join-Path $env:ProgramFiles 'BladeControl'
$program = Join-Path $folder 'Runtime\BladeControl.Service.exe'
$recordFolder = Join-Path $env:ProgramData 'BladeControl'
$artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$result = Join-Path $artifacts 'result'
New-Item -ItemType Directory -Force $result | Out-Null
$problems = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string]$Message) Write-Host "`n=== $Message ===" -ForegroundColor Cyan }

function Assert-That {
    param([bool]$Right, [string]$What)
    Write-Host "  $(if ($Right) { 'ok   ' } else { 'WRONG' }) $What"
    if (-not $Right) { $problems.Add("Not so: $What") }
}

# --- Packages -------------------------------------------------------------------------------
function Find-Checked {
    param([string]$Name, [string]$Expected)
    $found = @(Get-ChildItem -LiteralPath (Join-Path $artifacts $Name) -Recurse -File -Filter '*.msi')
    if ($found.Count -ne 1) { throw "Expected one installer in $Name, found $($found.Count)." }
    $hash = (Get-FileHash -LiteralPath $found[0].FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "  ${Name}: $($found[0].Name) $hash"
    if ($hash -cne $Expected) { throw "The $Name installer should have the checksum $Expected." }
    $found[0].FullName
}

function Invoke-Com {
    param($Target, [string]$Name, [object[]]$Arguments = @(), [string]$Kind = 'InvokeMethod')
    # COM refuses values that PowerShell has wrapped, such as the result of Join-Path.
    $plain = [object[]]@(foreach ($argument in $Arguments) { $argument.PSObject.BaseObject })
    $Target.GetType().InvokeMember($Name, $Kind, $null, $Target, $plain)
}

function New-Package {
    param([string]$Source, [string]$Name)
    $copy = Join-Path $env:RUNNER_TEMP "$Name.msi"
    Copy-Item -LiteralPath $Source -Destination $copy -Force
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = Invoke-Com $installer 'OpenDatabase' @($copy, 1)
    $view = Invoke-Com $database 'OpenView' @("DELETE FROM ``InstallExecuteSequence`` WHERE ``Action`` = 'StartServices'")
    Invoke-Com $view 'Execute' | Out-Null
    Invoke-Com $view 'Close' | Out-Null
    # A changed package needs its own package code.
    $summary = Invoke-Com $database 'SummaryInformation' @(1) 'GetProperty'
    Invoke-Com $summary 'Property' @(9, [guid]::NewGuid().ToString('B').ToUpperInvariant()) 'SetProperty' | Out-Null
    Invoke-Com $summary 'Persist' | Out-Null
    Invoke-Com $database 'Commit' | Out-Null
    foreach ($object in $view, $summary, $database, $installer) {
        [Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) | Out-Null
    }
    $copy
}

function Install-Package {
    param([string]$Msi, [string]$Name)
    $log = Join-Path $result "msiexec-$Name.log"
    $setup = Start-Process msiexec.exe -Wait -PassThru -ArgumentList '/i', "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$log`""
    Write-Host "  msiexec /i ${Name}: exit code $($setup.ExitCode)"
    Select-String -LiteralPath $log -Pattern 'Error \d{4}\.', 'Return value 3', 'Disallowing installation', 'being held in use', 'requires? a (restart|reboot)', 'MsiSystemRebootPending', 'ReplacedInUseFiles', 'Installation (success|completed|failed)' |
        Select-Object -First 40 | ForEach-Object { Write-Host "    log $($_.LineNumber): $($_.Line)" }
    Assert-That ($setup.ExitCode -eq 0) "$Name ends with 0 (got $($setup.ExitCode))"
}

# --- What is on the machine -----------------------------------------------------------------
function Get-Products {
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' |
        Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like 'BladeControl*' }
}

function Show-Products {
    $products = @(Get-Products)
    Write-Host "  products named BladeControl: $($products.Count)"
    $products | ForEach-Object { Write-Host "    $($_.DisplayName) $($_.DisplayVersion) $($_.PSChildName)" }
    $products.Count
}

function Get-Files {
    if (-not (Test-Path -LiteralPath $folder)) { return }
    Get-ChildItem -LiteralPath $folder -Recurse -File -Force | Sort-Object FullName | ForEach-Object {
        '{0} | {1} | {2} | {3}' -f [IO.Path]::GetRelativePath($folder, $_.FullName), $_.Length,
            $_.VersionInfo.FileVersionRaw, (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

function Show-Programs {
    Get-ChildItem -LiteralPath $folder -Recurse -File |
        Where-Object { $_.Name -match '^BladeControl.*\.exe$' -or $_.Name -in 'coreclr.dll', 'PresentationCore.dll' } |
        ForEach-Object { Write-Host "  $([IO.Path]::GetRelativePath($folder, $_.FullName)): $($_.VersionInfo.FileVersion), $($_.VersionInfo.ProductVersion)" }
}

function Show-Net8 {
    $found = @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force | ForEach-Object {
        $name = [IO.Path]::GetRelativePath($folder, $_.FullName)
        $versions = "$($_.VersionInfo.FileVersion) / $($_.VersionInfo.ProductVersion)"
        if ($versions -match '(^|/ )8[.,]') { "${name}: $versions" }
        if ($_.Name -match '\.(runtimeconfig|deps)\.json$') {
            foreach ($hit in Select-String -LiteralPath $_.FullName -Pattern 'net8\.0', 'Version=v8\.0', '/8\.0\.\d+', '"version": "8\.0') {
                "${name}:$($hit.LineNumber): $($hit.Line.Trim())"
            }
        }
    })
    Write-Host "  traces of .NET 8 in versions and settings of the programs: $($found.Count)"
    $found | Select-Object -First 30 | ForEach-Object { Write-Host "    $_" }
    $found.Count
}

function Get-ServicePath {
    $registered = Get-CimInstance Win32_Service -Filter "Name='$service'"
    if ($registered) { $registered.PathName } else { 'none' }
}

# Starts the real service and says how far it comes. For the record, it decides nothing.
function Show-ServiceStart {
    $began = Get-Date
    & sc.exe start $service | Out-Null
    Write-Host "  sc.exe start: exit code $LASTEXITCODE"
    Start-Sleep -Seconds 5
    Write-Host "  after 5 seconds: $((Get-Service $service).Status), file $(Get-ServicePath)"
    Write-Host "  running now: $((Get-Service $service).Status -eq 'Running')"
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $began } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -like '*BladeControl*' -and $_.ProviderName -ne 'MsiInstaller' } | Sort-Object TimeCreated |
        ForEach-Object { Write-Host "    $($_.ProviderName) $($_.Id): $($_.Message)" }
    # No further tries by Windows while something is installed.
    Start-Sleep -Seconds 60
    Write-Host "  after 65 seconds: $((Get-Service $service).Status)"
}

function Save-Lists {
    param([string]$Suffix = '')
    $files = @(Get-Files)
    $files | Set-Content (Join-Path $result "files$Suffix.txt") -Encoding utf8
    $settings = @(foreach ($question in 'qc', 'qfailure', 'qfailureflag') { & sc.exe $question $service })
    $settings | Set-Content (Join-Path $result "service$Suffix.txt") -Encoding utf8
    Write-Host "::group::$($files.Count) files: path, size, file version, SHA-256"
    $files | Out-Host
    Write-Host '::endgroup::'
    $settings | Out-Host
}

# --- The try --------------------------------------------------------------------------------
Write-Step 'Both installers'
$oldMsi = Find-Checked 'old' $env:OLD_SHA256
$newMsi = Find-Checked 'new' $env:NEW_SHA256
if ((Test-Path -LiteralPath $folder) -or (Test-Path -LiteralPath $recordFolder) -or (Show-Products) -ne 0) {
    throw 'This machine is not clean.'
}

if ($Try -in 'old', 'new') {
    Write-Step "The untouched $Try installer"
    Install-Package $(if ($Try -eq 'old') { $oldMsi } else { $newMsi }) $Try
    Show-Products | Out-Null
    Write-Host "  service: $(Get-ServicePath)"
    $status = (Get-Service $service -ErrorAction SilentlyContinue)
    Assert-That ($null -ne $status -and $status.Status -eq 'Running') 'the service runs'
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'BladeControl Runtime' } -ErrorAction SilentlyContinue |
        Sort-Object TimeCreated | ForEach-Object { Write-Host "    $($_.Message)" }
}

if ($Try -eq 'over') {
    Write-Step 'The test build'
    Install-Package (New-Package $oldMsi 'old') 'old'
    Show-Programs
    Show-Products | Out-Null
    Show-Net8 | Out-Null
    Save-Lists '-before'
    Write-Step 'Its real service, with the record switched on'
    [Microsoft.Win32.Registry]::SetValue('HKEY_LOCAL_MACHINE\SOFTWARE\BladeControl', 'Record', 1, 'DWord')
    Show-ServiceStart

    Write-Step 'Settings that have to stay'
    $settingsFile = Join-Path $env:LOCALAPPDATA 'BladeControl\ui-settings.json'
    New-Item -ItemType Directory -Force (Split-Path -Parent $settingsFile) | Out-Null
    Set-Content -LiteralPath $settingsFile -Value '{ "Marker": "stays" }' -Encoding utf8
    Assert-That (Test-Path -LiteralPath $recordFolder) "the service made $recordFolder"
    $kept = @($settingsFile) + @(Get-ChildItem -LiteralPath $recordFolder -File -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $before = @{}
    foreach ($file in $kept) { $before[$file] = (Get-FileHash -LiteralPath $file).Hash; Write-Host "  $file" }

    Write-Step 'A stand-in runs as the service'
    $standIn = Join-Path $artifacts 'stand-in'
    & dotnet publish (Join-Path $PSScriptRoot '../tests/BladeControl.Service.StandIn') -c Release -o $standIn --nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Stand-in publish failed.' }
    $answer = Get-CimInstance Win32_Service -Filter "Name='$service'" |
        Invoke-CimMethod -MethodName Change -Arguments @{ PathName = "`"$standIn\BladeControl.StandIn.exe`"" }
    if ($answer.ReturnValue -ne 0) { throw "Could not change the program of the service ($($answer.ReturnValue))." }
    Start-Service $service
    Start-Sleep -Seconds 5
    $running = Get-CimInstance Win32_Service -Filter "Name='$service'"
    Write-Host "  $($running.State), process $($running.ProcessId), $($running.PathName)"
    if ($running.State -ne 'Running') { throw 'The stand-in does not run.' }
}

if ($Try -in 'clean', 'over') {
    Write-Step 'The new installer'
    Install-Package (New-Package $newMsi 'new') 'new'
    Show-Programs
    if ($Try -eq 'over') {
        Assert-That (-not (Get-Process -Id $running.ProcessId -ErrorAction SilentlyContinue)) 'the update has stopped the service that ran'
    }
    Assert-That ((Show-Products) -eq 1) 'exactly one BladeControl is installed'
    Assert-That ((Show-Net8) -eq 0) 'nothing of .NET 8 is left'
    Assert-That ((Get-ServicePath) -eq "`"$program`"" -and (Test-Path -LiteralPath $program)) "the service points to $program"
    Save-Lists
    if ($Try -eq 'over') {
        Write-Step 'What had to stay'
        foreach ($file in $kept) {
            Assert-That ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $before[$file]) "$file is unchanged"
        }
        $switch = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\BladeControl', 'Record', $null)
        Assert-That ($switch -eq 1) 'the record is still switched on'
    }
    Write-Step 'The real service of the new version'
    Show-ServiceStart
}

Write-Step 'Result'
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "::error::$_" }
    exit 1
}
Write-Host 'Everything that was checked is right. This is no proof that the real service runs.'
exit 0
