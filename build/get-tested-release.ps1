<#
.SYNOPSIS
    Fetches the files of the release build of this commit, checks them, and writes the text of
    the draft.

.DESCRIPTION
    Used by the release workflow, for a tag and for a rehearsal alike. It builds nothing and only
    reads from GitHub. It takes the newest green run of release.yml that was started by hand on the
    commit that is checked out and that holds release files. Without one it fails.

    In Folder it leaves the files in "assets" and the text in "text.md".
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Folder,
    # The tag being released. Left out in a rehearsal, which takes the one this version would get.
    [string]$Tag
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repository = $env:GITHUB_REPOSITORY
$commit = git rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Git did not name the commit.' }

# --- Version --------------------------------------------------------------------------------
[xml]$props = Get-Content (Join-Path $PSScriptRoot '../Directory.Build.props')
$number = $props.SelectSingleNode('//BladeControlVersionPrefix').InnerText.Trim()
$suffix = $props.SelectSingleNode('//BladeControlVersionSuffix').InnerText.Trim()
$version = if ($suffix) { "$number-$suffix" } else { $number }
if (-not $Tag) { $Tag = "v$version" }
if ($Tag -cne "v$version") {
    throw "Tag $Tag does not match Directory.Build.props version $version. Refusing to release."
}
Write-Host "Commit $commit, version $version, tag $Tag."

# --- The release build of this commit -------------------------------------------------------
# A rehearsal is started by hand too, but it holds no release files.
$answer = gh api "repos/$repository/actions/workflows/release.yml/runs?event=workflow_dispatch&status=success&head_sha=$commit&per_page=100"
if ($LASTEXITCODE -ne 0) { throw 'GitHub did not list the runs.' }
$builds = @(foreach ($run in ($answer | ConvertFrom-Json).workflow_runs | Sort-Object created_at -Descending) {
    $answer = gh api "repos/$repository/actions/runs/$($run.id)/artifacts?name=release-assets"
    if ($LASTEXITCODE -ne 0) { throw "GitHub did not list the files of run $($run.id)." }
    $artifact = ($answer | ConvertFrom-Json).artifacts | Where-Object { -not $_.expired } |
        Sort-Object created_at -Descending | Select-Object -First 1
    if ($artifact) { [pscustomobject]@{ Run = $run; Artifact = $artifact } }
})
if (-not $builds.Count) {
    Write-Host "No green release build with its files was found for $commit."
    Write-Host '::error::Start the release build on this commit first.'
    exit 1
}
$run = $builds[0].Run
Write-Host "Release build: run $($run.id), started $($run.created_at), $($run.html_url)"
if ($builds.Count -gt 1) {
    Write-Host "::warning::This commit has $($builds.Count) release builds. The newest is taken, run $($run.id): compare its checksum with the file that was tested."
}

# --- Its files ------------------------------------------------------------------------------
$assets = Join-Path $Folder 'assets'
New-Item -ItemType Directory -Path $assets | Out-Null
$archive = Join-Path $Folder 'release-assets.zip'
gh api "repos/$repository/actions/artifacts/$($builds[0].Artifact.id)/zip" > $archive
if ($LASTEXITCODE -ne 0) { throw 'GitHub did not send the files.' }
Expand-Archive -LiteralPath $archive -DestinationPath $assets
Remove-Item -LiteralPath $archive

$wanted = @("BladeControl-$version-win-x64.msi", "BladeControl-$version-win-x64-portable.zip",
    "BladeControl-$version-win-x64-symbols.zip", 'SHA256SUMS.txt')
$found = @(Get-ChildItem -LiteralPath $assets -Recurse -Force | ForEach-Object Name)
if (Compare-Object $wanted $found) {
    throw "Version $version needs $($wanted -join ', '), but the run holds $($found -join ', ')."
}
& (Join-Path $PSScriptRoot 'check-checksums.ps1') -Folder $assets

# --- The text -------------------------------------------------------------------------------
$files = "https://github.com/$repository/blob/$Tag"
$notes = "docs/release-notes-v$version.md"
$changes = "[changelog]($files/CHANGELOG.md)"
if (Test-Path (Join-Path $PSScriptRoot "../$notes")) {
    $changes = "[release notes]($files/$notes) and the $changes"
} else {
    Write-Host "::warning::There is no $notes, so the text links only the changelog."
}
$text = @"
BladeControl $version

What is new: see the $changes.

BladeControl works only on the Razer Blade 16 (2023), RZ09-0483. The service accepts no other model.
BladeControl is not a Razer product.

### Install
Download the ``.msi`` and run it. One elevation prompt installs the app, registers
the **BladeControl Runtime** service, and configures sign-in launch. The portable
archive does **not** install or start the service and is for developers.

### This build is unsigned
Windows will warn about an unknown publisher. Verify your download against
``SHA256SUMS.txt`` before installing.

### PawnIO is not bundled
Fan and performance control work without it; closed-loop thermal control needs it.
See [THIRD-PARTY-NOTICES.md]($files/THIRD-PARTY-NOTICES.md) for why it is not redistributed.
"@
Set-Content -LiteralPath (Join-Path $Folder 'text.md') -Value $text
Write-Host "`nText of the draft:`n`n$text"

"version=$version" >> $env:GITHUB_OUTPUT
@"
Release build: [run $($run.id)]($($run.html_url)), commit $commit, tag $Tag

``````
$(Get-Content -LiteralPath (Join-Path $assets 'SHA256SUMS.txt') -Raw)
``````
"@ >> $env:GITHUB_STEP_SUMMARY
