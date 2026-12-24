# Part 2 of Trial.ps1: the functions of the installed script, loaded from the very file in Program Files.
Step 'The functions, with GitHub''s answers from files'
. "$place\Allow-TestInstalls.ps1"
Set-StrictMode -Version Latest

# The only function that is replaced: it reads the answers that the workflow saved before.
$answers = @{}
$whileAsked = $null   # what happens on the computer while the script asks GitHub
function Get-GitHubAnswer {
    param([string]$Path)
    $script:asked++
    if ($whileAsked) { & $whileAsked }
    foreach ($key in $answers.Keys) { if ($Path -like $key) { return $answers[$key] } }
    throw "No saved answer for $Path"
}
function New-Answer { param([string]$Body, [int]$Status = 200) $answer = New-Object TestInstalls.Answer; $answer.Status = $Status; $answer.Body = $Body; $answer }
$asked = 0
function Use-Saved {
    # The saved answers for a run; -Change gets the run, the comparison and the list of files.
    param([string]$Run, [scriptblock]$Change, [string]$Zip)
    $about = Get-Content -Raw "$In\saved\run-$Run.json" | ConvertFrom-Json
    $compared = Get-Content -Raw "$In\saved\compare-$Run.json" | ConvertFrom-Json
    $files = Get-Content -Raw "$In\saved\artifacts-$Run.json" | ConvertFrom-Json
    if ($Zip) { ($files.artifacts | Where-Object { $_.name -eq 'installer-ci' }).digest = 'sha256:' + (Get-Sha256 $Zip) }
    if ($Change) { . $Change }
    $answers.Clear()
    $answers["actions/runs/$Run/artifacts*"] = New-Answer (ConvertTo-Json $files -Depth 20)
    $answers["actions/runs/$Run"] = New-Answer (ConvertTo-Json $about -Depth 20)
    $answers['compare/*'] = New-Answer (ConvertTo-Json $compared -Depth 20)
}

# The same beginning whatever the live install did: the older build is on, and nothing is kept.
$setup = Start-Process "$system\msiexec.exe" -Wait -PassThru -ArgumentList '/x', (Get-InstalledProduct), '/qn', '/norestart'
$again = Start-Process "$system\msiexec.exe" -Wait -PassThru -ArgumentList '/i', "`"$old`"", '/qn', '/norestart'
Write-Host "Removed ($($setup.ExitCode)), the older build installed again ($($again.ExitCode)): $(Get-Products)"
$state = Read-State; $state.on = ''; $state.before = ''; Write-State $state
$opening = New-Opening 1
[IO.File]::Delete("$request\request.txt"); Invoke-Poll $opening

function Ask {
    # Puts the request there and lets the script look twice, as its window does.
    param([string]$Text, [string]$Zip)
    $count = @(Get-Lines).Count
    $number = (Read-State).number
    $from = Get-LastRecord
    Send-Request $Text.Replace('#', [string]$number) $Zip
    Invoke-Poll $opening; Invoke-Poll $opening; Invoke-Poll $opening
    $script:now = @(Get-Starts $from (Get-LastRecord))
    $new = @(Get-Lines | Select-Object -Skip $count)
    if ($new.Count -eq 1) { $new[0] } elseif ($new.Count) { "$($new.Count) NEW LINES" } else { "no line; note: $($opening.Note)" }
}
function Refused {
    param([string]$Name, [string]$Sentence, [string]$Text, [string]$Zip)
    $line = Ask $Text $Zip
    $short = if ($line -match 'Refused: [^|]*') { $Matches[0].Trim() } else { $line }
    Case $Name "`"$Sentence`", 0 starts of msiexec" "$short; $($now.Count) starts" ($line -like "*$Sentence*" -and $line -notlike '*NEW LINES*' -and $now.Count -eq 0)
    $opening.Requests = 0
}
function Accepted {
    # The checks alone, without the install: shows that the refusal beside it has its one reason.
    param([string]$Name, [string]$Run, [string]$Zip)
    Copy-Item -LiteralPath $Zip -Destination "$request\request.zip" -Force
    try { $build = Get-CheckedPackage $Run; Assert-ComputerReady @($build.product, (Get-InstalledProduct)); $seen = "accepted: run $($build.run), $($build.version)"; $right = $true }
    catch { $seen = $_.Exception.Message; $right = $false }
    Case "control: $Name" 'accepted' $seen $right
}
$good = "$In\zips\$design.zip"
$genuine = Get-Installer $design
$name = Split-Path -Leaf $genuine

Step 'Files'
Use-Saved $design
Accepted 'the genuine file with the saved answers' $design $good
$changed = "$In\made\changed.zip"
$bytes = [IO.File]::ReadAllBytes($good); $middle = [int]($bytes.Length / 2); $bytes[$middle] = $bytes[$middle] -bxor 1
[IO.File]::WriteAllBytes($changed, $bytes); $bytes = $null
Refused 'one byte changed' 'The checksum of request.zip is not the one' "$design #" $changed
Refused 'the zip of another run' 'The checksum of request.zip is not the one' "$design #" "$In\zips\$installed.zip"
Use-Saved $other
Refused 'a green run of another branch (merge/design-night-1)' 'The branch of the run is not one of the allowed ones' "$other #" "$In\zips\$other.zip"
$answers.Clear(); $answers["actions/runs/$red"] = New-Answer (Get-Content -Raw "$In\saved\run-$red.json")
Refused 'a red run' 'The run is not finished and green' "$red #" $good
Use-Saved $design { $about.conclusion = 'failure' }
Refused 'a red run of design/one-screen' 'The run is not finished and green' "$design #" $good
Use-Saved $design { $about.status = 'in_progress'; $about.conclusion = $null }
Refused 'a run that still goes' 'The run is not finished and green' "$design #" $good
Use-Saved $design { $about.head_repository.id = 99 }
Refused 'a run from a fork whose branch is named design/one-screen' 'It is a fork' "$design #" $good
Use-Saved $design { $about.event = 'pull_request' }
Refused 'a run from a pull request with an allowed branch name' 'The run is not ci.yml after a push' "$design #" $good
Use-Saved $design { $about.path = '.github/workflows/test-installs.yml' }
Refused 'a run of another workflow' 'The run is not ci.yml after a push' "$design #" $good
Use-Saved $design { $about.repository.id = 99 }
Refused 'a run of another repository' 'The run is not in the repository' "$design #" $good
Use-Saved $design { $about.head_branch = 'design/one-screen-2' }
Refused 'a branch that only begins like an allowed one' 'The branch of the run is not one of the allowed ones' "$design #" $good
Use-Saved $design { $compared.status = 'diverged' }
Refused 'a commit that is not in the branch today' 'not in the history of its branch' "$design #" $good
Use-Saved $design; $answers['compare/*'] = New-Answer '' 404
Refused 'a run whose branch is gone' 'GitHub no longer finds the branch of the run' "$design #" $good
Use-Saved $design { $files.artifacts = @() }
Refused 'a run without an installer' 'GitHub names no checksum' "$design #" $good
$answers.Clear(); $answers['*'] = New-Answer '' 404
Refused 'a run that GitHub does not know' 'GitHub does not know this run' "$design #" $good
$answers.Clear(); $answers['*'] = New-Answer '' 0
Refused 'GitHub does not answer' 'GitHub did not answer as expected' "$design #" $good

$zip = New-Zip 'one' @{ $name = $genuine }
Use-Saved $design $null $zip
Accepted 'a zip made here with the one genuine installer' $design $zip
$zip = New-Zip 'two' @{ $name = $genuine; 'BladeControl-9.9.9-win-x64.msi' = $genuine }
Use-Saved $design $null $zip
Refused 'two installers in the zip' 'does not hold exactly one installer' "$design #" $zip
$zip = New-Zip 'path' @{ "..\..\$name" = $genuine }
Use-Saved $design $null $zip
Refused 'an installer with ..\ in its name' 'does not have the expected name' "$design #" $zip
$foreign = New-Package $genuine 'foreign' -Upgrade '{0AAAAAAA-1111-4222-8333-444444444444}'
$zip = New-Zip 'foreign' @{ $name = $foreign }
Use-Saved $design $null $zip
Refused 'another product in the zip' 'The installer is not one of BladeControl' "$design #" $zip

Use-Saved $design
[IO.File]::Delete("$request\request.zip")
Refused 'no file' 'There is no request.zip' "$design #"
$secret = "$trap\elsewhere.zip"; Copy-Item $good $secret
& $env:ComSpec /c mklink "$request\request.zip" $secret | Out-Null
Case 'trap: the link works for a normal look' 'the bytes from elsewhere' "$((Get-FileHash "$request\request.zip").Hash -eq (Get-FileHash $secret).Hash)" ((Get-FileHash "$request\request.zip").Hash -eq (Get-FileHash $secret).Hash)
Refused 'a link as request.zip' 'is a link, or lies in another place' "$design #"
[IO.File]::Delete("$request\request.zip")
& $env:ComSpec /c mklink /H "$request\request.zip" $secret | Out-Null
Case 'trap: the hard link works for a normal look' 'the bytes from elsewhere' "$(Test-Path "$request\request.zip")" (Test-Path "$request\request.zip")
Refused 'a second name (hard link) as request.zip' 'is a link, or lies in another place' "$design #"
[IO.File]::Delete("$request\request.zip"); [IO.File]::Delete("$request\request.txt"); Invoke-Poll $opening
[IO.Directory]::Delete($request, $true)
$real = "$In\made\folder"; New-Item -ItemType Directory -Force $real | Out-Null
& $env:ComSpec /c mklink /J $request $real | Out-Null
Copy-Item $good "$real\request.zip"
Case 'trap: the folder link works for a normal look' 'the bytes from elsewhere' "$(Test-Path "$request\request.zip")" (Test-Path "$request\request.zip")
Refused 'a link as the folder' 'is a link, or lies in another place' "$design #"
[IO.Directory]::Delete($request); Invoke-Poll $opening
$stream = $null
New-Item -ItemType Directory -Force $request | Out-Null
Copy-Item $good "$request\request.zip"
$stream = [IO.File]::Open("$request\request.zip", 'Open', 'ReadWrite', 'ReadWrite')
Refused 'request.zip is open for writing in another program' 'still open in another program' "$design #"
$stream.Dispose()

Step 'Requests'
$bad = 'request.txt does not hold a run and a number'
Refused 'a path' $bad 'C:\Windows\notepad.exe #' $good
Refused 'an option' $bad "$design REBOOT=Force #"
Refused 'other text' $bad 'install it please'
Refused 'very long digits' $bad "$('1' * 5000) #"
Refused 'two lines' $bad "$design #`r`n$design #"
$text = 'no line; note: The number in request.txt is not the next one'
Refused 'a number that is used up' $text "$design $((Read-State).number - 1)"
Refused 'a number further on' $text "$design $((Read-State).number + 5)"
$until = $opening.Until; $opening.Until = [DateTime]::UtcNow.AddSeconds(-1)
Refused 'time over' 'The time for new builds is over' "$design #" $good
$opening.Until = $until
$opening.Requests = 20
Refused 'more than 20 requests' 'This opening takes no more, only the way back' "$design #" $good
$answers.Clear(); $answers['*'] = New-Answer '' 403; $answers['*'].Remaining = '0'; $answers['*'].Reset = [string][DateTimeOffset]::UtcNow.AddMinutes(30).ToUnixTimeSeconds()
$line = Ask "$design #" $good
Case 'GitHub allows no more questions' 'its own sentence, not counted among the 20' "$line; counted $($opening.Requests)" ($line -match 'GitHub allows no more questions until \d\d:\d\d' -and $opening.Requests -eq 0 -and $now.Count -eq 0)

Step 'The computer'
Use-Saved $design
$lock = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\BladeControl.EmergencyLock', [Microsoft.Win32.RegistryKeyPermissionCheck]::Default, [Microsoft.Win32.RegistryOptions]::Volatile)
Refused 'an emergency has locked fan control' 'Fan control is locked by an emergency' "$design #" $good
Refused 'the way back under that lock' 'Fan control is locked by an emergency' 'back #'
$lock.Dispose(); [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey('SOFTWARE\BladeControl.EmergencyLock')
Accepted 'the lock is gone' $design $good
Refused 'back with nothing kept before' 'No installer of a build before is kept' 'back #'

$onNow = Get-InstalledProduct
foreach ($kind in 'our upgrade code', 'the product code of the asked package') {
    $product, $upgrade = if ($kind -like 'our*') { [guid]::NewGuid().ToString('B').ToUpper(), $UpgradeCode } else { [TestInstalls.Msi]::Property($genuine, 'ProductCode'), [guid]::NewGuid().ToString('B').ToUpper() }
    $mark = if ($kind -like 'our*') { 'A' } else { 'B' }
    & wix build "$PSScriptRoot\OneUser.wxs" -d "Product=$product" -d "Upgrade=$upgrade" -d "Mark=$mark" -o "$In\made\oneuser$mark.msi" | Out-Host
    $setup = Start-Process "$system\msiexec.exe" -Wait -PassThru -ArgumentList '/i', "`"$In\made\oneuser$mark.msi`"", '/qn', '/norestart'
    $contexts = @([TestInstalls.Msi]::Everywhere($product) | ForEach-Object { $_.Context })
    Case "trap: a package with $kind for one user only" 'installed (0), context 2, one user' "$($setup.ExitCode), context $($contexts -join ',')" ($setup.ExitCode -eq 0 -and 2 -in $contexts -and 4 -notin $contexts)
    Refused "a package with $kind is installed for one user only" 'is installed for one user only' "$design #" $good
    if ($mark -eq 'A') { Refused 'the way back beside such a package' 'is installed for one user only' 'back #' }
    $setup = Start-Process "$system\msiexec.exe" -Wait -PassThru -ArgumentList '/x', $product, '/qn', '/norestart'
    Accepted "that package is gone ($($setup.ExitCode))" $design $good
}
Case 'the installed BladeControl during all this' $onNow (Get-InstalledProduct) ($onNow -eq (Get-InstalledProduct))
[IO.File]::Delete("$request\request.txt"); Invoke-Poll $opening

Step 'Installs with copies whose service is not started'
function Put {
    # The install function gets the build directly. The rest is what Invoke-Request does.
    param([string]$File, [string]$Run)
    $count = @(Get-Lines).Count
    $from = Get-LastRecord
    $build = New-Build $File $Run 'design/one-screen' ('0' * 40) ('0' * 64)
    $number = Step-Number
    try { $result = Invoke-CheckedBuild $opening $build $number } catch { $result = "Refused: $($_.Exception.Message)" }
    Write-Answer $number "run $Run" $build $result
    if ($result -like 'Not installed*') {
        $text = [IO.File]::ReadAllLines("$LogFolder\install-$Run-$number.log")
        $text | Select-String -SimpleMatch 'Return value 3' -Context 4, 0 | Select-Object -First 1 | ForEach-Object { $_.Context.PreContext } | ForEach-Object { Write-Host "    log: $_" }
    }
    $script:now = @(Get-Starts $from (Get-LastRecord))
    $script:lines = @(Get-Lines).Count - $count
    $script:put = $build.product
    @(Get-Lines)[-1]
}
# Looks every quarter of a second whether an msiexec shows a window.
$watch = Start-Process $ps -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', "while (`$true) { Get-Process msiexec -ErrorAction SilentlyContinue | ForEach-Object { `$_.MainWindowHandle.ToString() } | Add-Content '$In\windows.txt'; Start-Sleep -Milliseconds 250 }"
$put = ''
$line = Put (New-Package $genuine 'copy0' '0.90.0') '900'
Case 'a new build before the installed one is kept' 'refused, 0 starts' "$line; $($now.Count) starts" ($line -like '*is not kept yet. Ask for its run first*' -and $now.Count -eq 0)
$line = Put (Get-Installer $installed) $installed
Case 'the installed build is kept' 'Kept, 0 starts' "$line; $($now.Count) starts" ($line -like '*Kept: this very build is installed*' -and $now.Count -eq 0)
# The kept file becomes the copy without the start step, as everywhere in this part.
$state = Read-State
Copy-Item $old "$place\kept\$onNow.msi" -Force
($state.builds | Where-Object { $_.product -eq $onNow }).fileSha256 = Get-Sha256 "$place\kept\$onNow.msi"; Write-State $state

$until = $opening.Until
$whileAsked = { $opening.Until = [DateTime]::UtcNow.AddSeconds(-1) }
Refused 'the time ends while the checks go on' 'The time for new builds is over' "$design #" $good
$whileAsked = $null; $opening.Until = $until
$kept = @([IO.Directory]::GetFiles("$place\kept", '*.msi'))
Case 'the build on the computer and the kept ones after that' "$onNow, 1 kept" "$(Get-InstalledProduct), $($kept.Count) kept" ((Get-InstalledProduct) -eq $onNow -and $kept.Count -eq 1)
if ((Get-InstalledProduct) -ne $onNow) {
    # Only without the check above: the same beginning again for what follows.
    if (Get-InstalledProduct) { Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/x', (Get-InstalledProduct), '/qn', '/norestart' }
    Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/i', "`"$old`"", '/qn', '/norestart'
    $state = Read-State; $state.on = ''; $state.before = ''; Write-State $state
    Put $old $installed | Out-Null
}
$opening.Installs = 0

function Test-MissingAfterInstall {
    # Windows' own rule "no undo" stands in for an undo that fails: the older build is removed, then
    # the new one stops. "back" must put on the one that was there last.
    param([string]$Name, [string]$Version, [string]$Last)
    $rule = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Installer'
    New-Item $rule -Force | Out-Null; Set-ItemProperty $rule DisableRollback 1 -Type DWord
    $line = Put (New-Package $genuine "stops$Version" $Version -Stops) '700'
    Remove-ItemProperty $rule DisableRollback
    Case "$Name, a new build fails and the old one does not come back" 'Not installed (1603), missing' "$line; [$(Get-InstalledProduct)]" ($line -like '*Not installed (1603*BladeControl is missing.*' -and -not (Get-InstalledProduct))
    $line = Ask 'back #'
    Case "$Name, the way back after that" "Back (0), the last good one $Last, no use counted" "$line; $(Get-Products); counted $($opening.Backs)" ($line -like '*Back: the kept build is installed (0)*' -and (Get-InstalledProduct) -eq $Last -and $opening.Backs -eq 0)
    $opening.Backs = 0
    if (-not (Get-InstalledProduct)) { Start-Process "$system\msiexec.exe" -Wait -ArgumentList '/i', "`"$old`"", '/qn', '/norestart' }
}
Test-MissingAfterInstall 'nothing kept before' '0.90.0' $onNow
$codes = @{}
foreach ($n in 1..5) {
    $msi = New-Package $genuine "copy$n" "0.90.$n"
    $line = Put $msi "90$n"
    $codes[$n] = $put
    Case "a newer package over an older one, number $n (0.90.$n)" 'Installed (0), 1 start, 1 new line, this product on' "$line; $(@($now | Where-Object { $_ -match ' /i ' }).Count) start, $lines line, $(Get-Products)" `
        ($line -like '*| Installed (0).*' -and @($now | Where-Object { $_ -match ' /i ' }).Count -eq 1 -and $lines -eq 1 -and (Get-InstalledProduct) -eq $put -and @(Get-Products).Count -eq 1)
    if ($n -eq 2) {
        $before = Get-Picture
        $line = Put (New-Package $genuine 'broken' '0.90.3' -Fails) '903'
        Case 'a newer build whose service does not start' 'Not installed (1603, Error 1920), not counted among the five' "$line; counted $($opening.Installs)" ($line -like '*Not installed (1603, Error 1920). The build before is there again.*' -and $opening.Installs -eq 2)
        $after = Get-Picture
        Case 'the version before is there again' "$($before.Count) files the same, the service registered the same" "$($after.Count) files, same: $($after.Text -ceq $before.Text), $($after.Service), $(Get-Products)" ($before.Count -gt 100 -and $after.Text -ceq $before.Text -and $after.Service -ceq $before.Service -and (Get-InstalledProduct) -eq $codes[2])
        $line = Put (New-Package $genuine 'lower' '0.80.0') '800'
        Case 'a lower number as a new build' 'refused, 0 starts' "$line; $($now.Count) starts" ($line -like '*lower than that of the installed one*' -and $now.Count -eq 0)
        Test-MissingAfterInstall 'an older one kept before' '0.90.3' $codes[2]
    }
}
$watch.Kill()
$seen = @(Get-Content "$In\windows.txt" -ErrorAction SilentlyContinue)
Case 'no window during these installs' 'msiexec seen, never with a window' "$($seen.Count) looks at a running msiexec, $(@($seen | Where-Object { $_ -ne '0' }).Count) with a window" ($seen.Count -gt 0 -and -not @($seen | Where-Object { $_ -ne '0' }).Count)
$line = Put (New-Package $genuine 'copy6' '0.90.6') '906'
Case 'five used' 'refused, 0 starts' "$line; $($now.Count) starts" ($line -like '*5 new builds were installed. This opening takes no more*' -and $now.Count -eq 0)

Step 'The way back'
$kept = @([IO.Directory]::GetFiles("$place\kept", '*.msi'))
Case 'two installers are kept' '2' "$($kept.Count)" ($kept.Count -eq 2)
$line = Ask 'back #'
Case 'back after five installs, to a lower number (0.90.5 to 0.90.4)' 'Back (0): 1 removal, 1 install' "$line; $($now -join ' ; '); $(Get-Products)" ($line -like '*Back: the kept build is installed (0)*' -and (Get-InstalledProduct) -eq $codes[4] -and @(Get-Products).Count -eq 1)

# The kept build before gets a service that cannot start: the second half of "back" fails.
$state = Read-State
$entry = $state.builds | Where-Object { $_.product -eq $state.before }
$file = "$place\kept\$($entry.product).msi"
$goodCopy = "$In\made\good.msi"; Copy-Item $file $goodCopy
Copy-Item (New-Package $genuine 'fails' '0.90.5' $entry.product -Fails) $file -Force
Refused 'a kept installer that was changed' 'No installer of a build before is kept' 'back #'
# The number has gone up since this copy was read. It must never go down again.
$entry.fileSha256 = Get-Sha256 $file; $state.number = (Read-State).number; Write-State $state
$opening.Backs = 2
$line = Ask 'back #'
Case 'the third back, whose second half fails' 'removed, 1603, Error 1920, missing' "$line; $(Get-Products)" ($line -like '*Removed, but the kept build was not installed (1603, Error 1920). BladeControl is missing. Ask for back again.*' -and -not (Get-InstalledProduct))
$state = Read-State
Copy-Item $goodCopy $file -Force
($state.builds | Where-Object { $_.product -eq $entry.product }).fileSha256 = Get-Sha256 $file; Write-State $state
$line = Ask 'back #'
Case 'asked for back again after the third' 'not refused: the kept build is on, no start with /x, still 3 uses' "$line; $(Get-Products); counted $($opening.Backs)" ($opening.Backs -eq 3 -and $line -like '*Back: the kept build is installed (0)*' -and (Get-InstalledProduct) -eq $codes[5] -and -not @($now | Where-Object { $_ -match ' /x ' }).Count)
if (-not (Get-InstalledProduct)) { $opening.Backs = 0; Ask 'back #' | Out-Null; $opening.Backs = 3 }
Refused 'back a fourth time' 'The way back was used 3 times' 'back #'

Step 'Work for the next start of Windows'
$opening.Backs = 0; $opening.Installs = 0
$session = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager'
$pending = [string[]]@((Get-Item $session).GetValue('PendingFileRenameOperations', [string[]]@()))
function Set-Pending { param([string[]]$Entries) if ($Entries.Count) { Set-ItemProperty $session PendingFileRenameOperations $Entries -Type MultiString } elseif (Test-WorkForNextStart) { Remove-ItemProperty $session PendingFileRenameOperations } }
$ourWork = [string[]]($pending + '\??\C:\Program Files\BladeControl\Runtime\x.dll' + '')
$line = Put (New-Package $genuine 'copy7' '0.90.7' -WantsRestart) '907'
Case 'a package that needs a restart' 'Installed (3010), Windows is not restarted' "$line; $(Get-Products)" ($line -like '*Installed (3010). Windows wants a restart; that waits for the owner.*' -and (Get-InstalledProduct) -eq $put)
$line = Put (New-Package $genuine 'copy8' '0.90.8') '908'
Case 'a new build after 3010' 'refused, 0 starts' "$line; $($now.Count) starts" ($line -like '*Windows wants a restart. No new build*' -and $now.Count -eq 0)
Set-Pending $ourWork
Refused 'back after 3010 while Windows has work in the folder' 'Windows still has work for its next start' 'back #'
Set-Pending $pending
$line = Ask 'back #'
Case 'back after 3010 without such work' 'Back (0)' "$line; $(Get-Products)" ($line -like '*Back: the kept build is installed (0)*' -and (Get-InstalledProduct) -eq $codes[5])

Step 'What happens between the two halves of back'
function Start-WhileRemoving {
    # A program of its own that waits for the removal and then does this.
    param([string]$Do)
    $code = "while (-not (Get-CimInstance Win32_Process -Filter `"Name='msiexec.exe'`" | Where-Object { `$_.CommandLine -like '* /x *' })) { Start-Sleep -Milliseconds 100 }; $Do"
    Start-Process $ps -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code)))
    Start-Sleep 5
}
$sentence = 'BladeControl is missing. The owner must restart Windows and open the window again; then ask for back.'
$opening.Backs = 0
$helper = Start-WhileRemoving "`$key = Get-Item '$session'; Set-ItemProperty '$session' PendingFileRenameOperations ([string[]](@(`$key.GetValue('PendingFileRenameOperations', [string[]]@())) + '\??\C:\Program Files\BladeControl\Runtime\x.dll' + '')) -Type MultiString"
$line = Ask 'back #'
Case 'Windows gets work in the folder during the removal' 'removed, nothing installed, says what the owner must do' "$line; $($now -join ' ; '); work: $(Test-WorkForNextStart)" ($line -like "*Removed, but Windows has work for its next start in the folder. $sentence*" -and -not (Get-InstalledProduct) -and (Test-WorkForNextStart) -and -not @($now | Where-Object { $_ -match ' /i ' }).Count)
if (-not $helper.HasExited) { $helper.Kill() }
Set-Pending $pending
# What a restart and a new window change: the list is empty and the opening is new.
$opening = New-Opening 1
$line = Ask 'back #'
Case 'back in a new opening after that' 'the kept build is on' "$line; $(Get-Products)" ($line -like '*Back: the kept build is installed (*' -and (Get-InstalledProduct))

$opening = New-Opening 1
$helper = Start-WhileRemoving "[Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\BladeControl.EmergencyLock', [Microsoft.Win32.RegistryKeyPermissionCheck]::Default, [Microsoft.Win32.RegistryOptions]::Volatile).Dispose()"
$line = Ask 'back #'
Case 'an emergency locks fan control during the removal' 'removed, nothing installed, says what the owner must do' "$line; $($now -join ' ; '); locked: $(Test-EmergencyLock)" ($line -like "*Removed, but an emergency has locked fan control meanwhile. $sentence*" -and -not (Get-InstalledProduct) -and (Test-EmergencyLock) -and -not @($now | Where-Object { $_ -match ' /i ' }).Count)
if (-not $helper.HasExited) { $helper.Kill() }
Refused 'back again under that lock' 'Fan control is locked by an emergency' 'back #'
if (Test-EmergencyLock) { [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey('SOFTWARE\BladeControl.EmergencyLock') }
$opening = New-Opening 1
$line = Ask 'back #'
Case 'back in a new opening after that lock' 'the kept build is on' "$line; $(Get-Products)" ($line -like '*Back: the kept build is installed (*' -and (Get-InstalledProduct))

Step 'The rest'
$opening.Until = [DateTime]::UtcNow.AddSeconds(-1); $opening.BackUntil = [DateTime]::UtcNow.AddSeconds(5)
$clock = [Diagnostics.Stopwatch]::StartNew(); Invoke-Window $opening
Case 'the window ends by itself at its time' 'after about 5 seconds, state closed' "$([int]$clock.Elapsed.TotalSeconds) s, state $(Get-Status state)" ($clock.Elapsed.TotalSeconds -lt 12 -and (Get-Status state) -eq 'closed')

# An issuer that only the user trusts. It is made in the computer's list and moved, because Windows asks before it adds one for the user.
$root = New-Object Security.Cryptography.X509Certificates.CertificateRequest 'CN=Trial issuer', (New-Object Security.Cryptography.RSACng 2048), ([Security.Cryptography.HashAlgorithmName]::SHA256), ([Security.Cryptography.RSASignaturePadding]::Pkcs1)
$root.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509BasicConstraintsExtension $true, $false, 0, $true))
$certificate = $root.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-1), [DateTimeOffset]::UtcNow.AddDays(1))
$plain = New-Object Security.Cryptography.X509Certificates.X509Certificate2 (, $certificate.Export('Cert'))
$store = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
$store.Open('ReadWrite'); $store.Add($plain)
$none = New-Object Security.Cryptography.X509Certificates.X509Certificate2Collection
$inMachine = [TestInstalls.GitHub]::HoldsForComputer($plain, $none)
$store.Remove($plain); $store.Close()
# For the user alone Windows asks in a window. The trial answers it, as a careless user would.
[IO.File]::WriteAllBytes("$trap\issuer.cer", $plain.RawData)
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class Dialog { [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowW(string c, string t); [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr w, uint m, IntPtr a, IntPtr b); }'
$adder = Start-Process "$system\certutil.exe" -PassThru -WindowStyle Hidden -ArgumentList '-user', '-addstore', 'Root', "$trap\issuer.cer"
Wait-For { $dialog = [Dialog]::FindWindowW('#32770', 'Security Warning'); if ($dialog -ne [IntPtr]::Zero) { [Dialog]::PostMessageW($dialog, 0x111, [IntPtr]6, [IntPtr]0) | Out-Null }; $adder.HasExited } 60 | Out-Null
$chain = New-Object Security.Cryptography.X509Certificates.X509Chain $false; $chain.ChainPolicy.RevocationMode = 'NoCheck'
$forUser = $chain.Build($plain)
$forComputer = [TestInstalls.GitHub]::HoldsForComputer($plain, $none)
Case 'an issuer that only the user trusts' 'the usual check says yes, ours no; in the computer''s list ours says yes' "usual $forUser, ours $forComputer, in the computer's list $inMachine" ($forUser -and -not $forComputer -and $inMachine)

$fault = Get-OwnFolderFault
Case 'the own folder is as it should be' 'no fault' "[$fault]" (-not $fault)
Set-Content "$place\more.txt" 'x'
$fault = Get-OwnFolderFault; Remove-Item "$place\more.txt"
Case 'one file too many in the own folder' 'the start is refused' $fault ($fault -like '*does not belong there*')
& "$system\icacls.exe" "$place\Start.cmd" /setowner $env:USERNAME | Out-Null
$fault = Get-OwnFolderFault; & "$system\icacls.exe" "$place\Start.cmd" /setowner '*S-1-5-32-544' | Out-Null
Case 'a file that belongs to the user' 'the start is refused' ($fault -replace [regex]::Escape($place), '...') ($fault -like '*belongs to somebody else*')
& "$system\icacls.exe" "$place\Start.cmd" /grant '*S-1-5-32-545:(M)' | Out-Null
$fault = Get-OwnFolderFault; & "$system\icacls.exe" "$place\Start.cmd" /remove:g '*S-1-5-32-545' | Out-Null
Case 'a file that users may change' 'the start is refused' ($fault -replace [regex]::Escape($place), '...') ($fault -like '*may be changed by somebody else*')
& "$system\icacls.exe" "$place\log" "$place\work" "$place\kept"

Step 'The way back in the real window'
[IO.File]::Delete("$request\request.txt"); Remove-Item "$place\log\status.txt"
Start-Process -FilePath "$place\Allow test installs.lnk"
Wait-For { Get-WindowProcess } 30 | Out-Null
Start-Sleep 8
$window = Get-WindowProcess
if (-not $window) { throw 'The window did not open.' }
Use-Console $window.ProcessId '1' | Out-Null
Wait-For { Test-Path "$place\log\status.txt" } 30 | Out-Null
Start-Sleep 5
$line = Ask-Window 'back' ''
Case 'live: back' 'Back: the kept build is installed' "$line; $(Get-Products)" ($line -like '*Back: the kept build is installed (*')
foreach ($half in 'removing', 'installing') {
    $look = "$($during[$half])"
    Case "live: the window during back, $half" 'its text and its title say INSTALLING' $look ($look -clike '*INSTALLING the kept build*|title: *INSTALLING*Do not close this window*')
}
Use-Console $window.ProcessId 'CLOSE' | Out-Null
Wait-For { -not (Get-WindowProcess) } 30 | Out-Null
Set-StrictMode -Off
Step 'installs.txt'
Get-Lines
