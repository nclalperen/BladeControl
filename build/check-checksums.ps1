<#
.SYNOPSIS
    Compares the release files in a folder with their SHA256SUMS.txt and prints the checksums.

.DESCRIPTION
    Fails when a file differs, is missing, or is not in the list, and when the list has Windows
    line ends, because 'sha256sum -c' cannot read those. The release workflow runs this
    wherever it takes the files, so the same checksum can be read in the log of every job.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Folder)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$list = Join-Path $Folder 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $list)) { throw "No SHA256SUMS.txt in $Folder." }
if ((Get-Content -LiteralPath $list -Raw) -match '\r') {
    throw "SHA256SUMS.txt has Windows line ends, so 'sha256sum -c' cannot check the files with it."
}
$expected = @{}
foreach ($line in Get-Content -LiteralPath $list) {
    if ($line -notmatch '^([0-9a-f]{64})  (\S+)$') { throw "SHA256SUMS.txt holds a line that is not a checksum: $line" }
    $expected[$Matches[2]] = $Matches[1]
}
if (-not $expected.Count) { throw 'SHA256SUMS.txt is empty.' }

$files = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name)
$missing = @($expected.Keys | Where-Object { $_ -notin $files.Name })
if ($missing.Count) { throw "In SHA256SUMS.txt but not there: $($missing -join ', ')." }
foreach ($file in $files) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    if (-not $expected.ContainsKey($file.Name)) { throw "$($file.Name) is not in SHA256SUMS.txt." }
    if ($hash -ne $expected[$file.Name]) {
        throw "$($file.Name) has the checksum $hash, but SHA256SUMS.txt says $($expected[$file.Name])."
    }
    Write-Host "$hash  $($file.Name)"
}
Write-Host 'Every file matches SHA256SUMS.txt.'
