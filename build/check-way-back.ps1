<#
.SYNOPSIS
    Installs a release, a test build over it, and goes back to the release.

.DESCRIPTION
    For a throwaway GitHub machine only: it installs BladeControl. It refuses to run anywhere
    else.

    The way back is: remove the test build, then install the release. Afterwards the release has to
    lie there as after its first install: the same files, byte for byte, and the same service.

    A GitHub machine has no Razer controller, so the service ends itself at once and an install
    that waits for its start fails with error 1920. So the installers are used as copies without
    the step StartServices. The service therefore never runs while something is installed or
    removed. The last step starts it, only to show what happens.
#>
[CmdletBinding()]
param(
    # The MSI of the public release, and the build its programs name.
    [Parameter(Mandatory)][string]$ReleasedMsi,
    [Parameter(Mandatory)][string]$ReleasedBuild,
    # The MSI of the test build, and the build its programs name.
    [Parameter(Mandatory)][string]$TestMsi,
    [Parameter(Mandatory)][string]$TestBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This script installs BladeControl. It runs only on a GitHub-hosted machine.'
}

$service = 'BladeControl.Runtime'
$serviceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
$folder = Join-Path $env:ProgramFiles 'BladeControl'
$program = Join-Path $folder 'Runtime\BladeControl.Service.exe'
$recordFolder = Join-Path $env:ProgramData 'BladeControl'
$startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\BladeControl'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$problems = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string]$Message) Write-Host "`n=== $Message ===" -ForegroundColor Cyan }

function Assert-That {
    param([bool]$Right, [string]$What)
    Write-Host "  $(if ($Right) { 'ok   ' } else { 'WRONG' }) $What"
    if (-not $Right) { $problems.Add("Not so: $What") }
}

# --- Packages -------------------------------------------------------------------------------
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
    Write-Host "  $Name.msi: a copy of $(Split-Path -Leaf $Source) without StartServices"
    $copy
}

function Invoke-Setup {
    param([string]$Action, [string]$Target)
    $script:log = Join-Path $env:RUNNER_TEMP ('way-back-{0:HHmmssfff}.log' -f (Get-Date))
    $setup = Start-Process msiexec.exe -Wait -PassThru -ArgumentList $Action, "`"$Target`"", '/qn', '/norestart', '/l*v', "`"$log`""
    Write-Host "  msiexec $Action $(Split-Path -Leaf $Target): exit code $($setup.ExitCode)"
    $setup.ExitCode
}

# 3010, a restart is needed, counts as not good.
function Assert-Setup {
    param([string]$Action, [string]$Target, [string]$What)
    $code = Invoke-Setup $Action $Target
    Assert-That ($code -eq 0) "$What ends with 0"
    if ($code -ne 0) { Get-Content $log -Tail 80 | Out-Host }
}

# --- What is on the machine -----------------------------------------------------------------
function Get-Products {
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' |
        Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -eq 'BladeControl' } |
        ForEach-Object { [pscustomobject]@{ Version = $_.DisplayVersion; Code = $_.PSChildName } }
}

function Get-Files {
    if (-not (Test-Path -LiteralPath $folder)) { return }
    Get-ChildItem -LiteralPath $folder -Recurse -File -Force | ForEach-Object {
        '{0} | {1} | {2}' -f [IO.Path]::GetRelativePath($folder, $_.FullName),
            (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),
            $_.VersionInfo.ProductVersion
    }
}

function Get-Folders {
    if (-not (Test-Path -LiteralPath $folder)) { return }
    Get-ChildItem -LiteralPath $folder -Recurse -Directory -Force |
        ForEach-Object { [IO.Path]::GetRelativePath($folder, $_.FullName) }
}

function Get-ServiceSettings {
    foreach ($question in 'qc', 'qfailure', 'qfailureflag') { & sc.exe $question $service }
    if (Test-Path -LiteralPath $serviceKey) {
        $key = Get-Item -LiteralPath $serviceKey
        foreach ($name in $key.GetValueNames() | Sort-Object) { "registry: $name = $($key.GetValue($name) -join ' ')" }
    }
}

function Get-State {
    [pscustomobject]@{
        Products = @(Get-Products | ForEach-Object { "$($_.Version) $($_.Code)" })
        Files    = @(Get-Files)
        Folders  = @(Get-Folders)
        Service  = @(Get-ServiceSettings)
    }
}

function Assert-Same {
    param([string[]]$Expected, [string[]]$Found, [string]$What)
    $missing = @($Expected | Where-Object { $_ -cnotin $Found })
    $extra = @($Found | Where-Object { $_ -cnotin $Expected })
    Assert-That (-not ($missing.Count + $extra.Count) -and $Expected.Count -eq $Found.Count) "$What ($($Found.Count) now, $($Expected.Count) then)"
    $missing | ForEach-Object { Write-Host "        missing: $_" }
    $extra | ForEach-Object { Write-Host "        extra:   $_" }
}

function Assert-Installed {
    param([string]$Build)
    $products = @(Get-Products)
    Write-Host "  installed: $(($products | ForEach-Object { "$($_.Version) $($_.Code)" }) -join ', ')"
    Assert-That ($products.Count -eq 1) 'exactly one BladeControl is installed'
    $own = @(if (Test-Path -LiteralPath $folder) {
        Get-ChildItem -LiteralPath $folder -Recurse -File -Force | Where-Object { $_.Name -match '^BladeControl.*\.(exe|dll)$' }
    })
    foreach ($file in $own | Where-Object Extension -eq '.exe') {
        Write-Host ('  {0}: product version {1}, file version {2}' -f [IO.Path]::GetRelativePath($folder, $file.FullName),
            $file.VersionInfo.ProductVersion, $file.VersionInfo.FileVersion)
    }
    $wrong = @($own | Where-Object { $_.VersionInfo.ProductVersion -cne $Build })
    $wrong | ForEach-Object { Write-Host "        $($_.FullName): $($_.VersionInfo.ProductVersion)" }
    Assert-That ($own.Count -gt 0 -and -not $wrong.Count) "all $($own.Count) programs and libraries of BladeControl name $Build"

    $registered = Get-CimInstance Win32_Service -Filter "Name='$service'"
    $path = if ($registered) { $registered.PathName } else { 'none' }
    Write-Host "  service: $path"
    Assert-That ($path -eq "`"$program`"" -and (Test-Path -LiteralPath $program)) 'the service is registered and points to a file that is there'
    if (Test-Path -LiteralPath $program) {
        Assert-That ((Get-Item -LiteralPath $program).VersionInfo.ProductVersion -ceq $Build) "the program of the service names $Build"
    }
}

function Get-RunEntry { if (Test-Path $runKey) { (Get-Item $runKey).GetValue('BladeControl') } }

function Assert-Nothing {
    Assert-That (-not @(Get-Products).Count) 'no BladeControl is installed'
    Assert-That (-not (Test-Path -LiteralPath $folder)) "$folder is not there"
    & sc.exe query $service | Out-Host
    Assert-That ($LASTEXITCODE -eq 1060) "Windows does not know the service (sc.exe query gave $LASTEXITCODE, 1060 is right)"
    Assert-That (-not (Test-Path -LiteralPath $serviceKey)) 'the service has no registry key'
    Assert-That (-not (Test-Path -LiteralPath $startMenu)) 'the Start menu has no BladeControl'
    Assert-That ($null -eq (Get-RunEntry)) 'nothing starts BladeControl at sign-in'
}

# --- The try --------------------------------------------------------------------------------
Write-Step 'Before'
$released = New-Package $ReleasedMsi 'released'
$test = New-Package $TestMsi 'test'
Assert-Nothing
if (Test-Path -LiteralPath $recordFolder) { throw "$recordFolder is there before the try." }

Write-Step 'a. The release, first'
Assert-Setup '/i' $released 'Installing the release'
Assert-Installed $ReleasedBuild
$plain = Get-State
$plain.Service | Out-Host
Write-Host "::group::$($plain.Files.Count) files: path, SHA-256, product version"
$plain.Files | Out-Host
Write-Host '::endgroup::'

Write-Step 'b. The test build over it'
Assert-Setup '/i' $test 'Installing the test build over the release'
Assert-Installed $TestBuild
$tested = Get-State
Write-Host "  $($tested.Files.Count) files"

Write-Step 'c. The release over the test build'
$code = Invoke-Setup '/i' $released
$message = 'A newer version of BladeControl is already installed.'
Get-Content $log | Where-Object { $_ -like "*$message*" } | ForEach-Object { Write-Host "  log: $_" }
Assert-That ($code -ne 0) "it is refused (exit code $code)"
Assert-That ([bool](Select-String -LiteralPath $log -SimpleMatch $message -Quiet)) 'the reason is that a newer version is installed'
Assert-Installed $TestBuild
$after = Get-State
Assert-Same $tested.Products $after.Products 'the installed product is the same'
Assert-Same $tested.Files $after.Files 'the files of the test build are the same'
Assert-Same $tested.Folders $after.Folders 'its folders are the same'
Assert-Same $tested.Service $after.Service 'the settings of its service are the same'

Write-Step 'd. The test build is removed'
$record = Join-Path $recordFolder 'record of the try.txt'
New-Item -ItemType Directory -Path $recordFolder | Out-Null
Set-Content -LiteralPath $record -Value 'A line that has to stay.' -Encoding utf8
$recordHash = (Get-FileHash -LiteralPath $record -Algorithm SHA256).Hash
function Assert-Record {
    $same = (Test-Path -LiteralPath $record) -and (Get-FileHash -LiteralPath $record -Algorithm SHA256).Hash -eq $recordHash
    Assert-That $same "$record is still there, unchanged"
}
# By its product code, as Windows does it from the list of installed apps.
$installed = @(Get-Products)
if ($installed.Count -ne 1) { throw "Expected one installed BladeControl, found $($installed.Count)." }
Assert-Setup '/x' $installed[0].Code 'Removing the test build'
Assert-Nothing
Assert-Record

Write-Step 'e. The release again'
Assert-Setup '/i' $released 'Installing the release again'
Assert-Installed $ReleasedBuild
$back = Get-State
$back.Service | Out-Host
Assert-Same $plain.Products $back.Products 'the installed product is the one of step a'
Assert-Same $plain.Files $back.Files 'the files are those of step a: path, SHA-256, product version'
Assert-Same $plain.Folders $back.Folders 'the folders are those of step a'
Assert-Same $plain.Service $back.Service 'the settings of the service are those of step a'
Assert-Record

# Nothing here counts for or against the way back.
Write-Step 'f. The service of the release is started, only to see what happens'
$began = Get-Date
& sc.exe start $service | Out-Host
Write-Host "  sc.exe start: exit code $LASTEXITCODE"
$last = ''
while ((Get-Date) -lt $began.AddSeconds(75)) {
    $now = [string](Get-Service $service).Status
    if ($now -ne $last) { Write-Host ('  {0:HH:mm:ss.f}  {1}' -f (Get-Date), $now); $last = $now }
    Start-Sleep -Milliseconds 100
}
& sc.exe queryex $service | Out-Host
$events = @(
    Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $began } -ErrorAction SilentlyContinue
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $began } -ErrorAction SilentlyContinue)
$events | Where-Object { $_.Message -like '*BladeControl*' -and $_.ProviderName -ne 'MsiInstaller' } | Sort-Object TimeCreated |
    ForEach-Object { Write-Host ('  {0:HH:mm:ss.f}  {1} {2}  {3}' -f $_.TimeCreated, $_.ProviderName, $_.Id, $_.Message) }
Write-Host '  This is no proof that the service runs: this machine has no Razer controller.'

Write-Step 'Result'
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "::error::$_" }
    exit 1
}
Write-Host 'The release is refused over the test build. After removing the test build it installs as the first time.'
exit 0
