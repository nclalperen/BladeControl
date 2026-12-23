# Makes the shortcut "Allow test installs". It runs in the workflow, not on the laptop.
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$file = Join-Path $Folder 'Allow test installs.lnk'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($file)
# conhost.exe in front keeps the plain old window: Windows Terminal reads settings that a normal
# program can change. /d /e:on /v:off win over what cmd would read from the user's registry.
$link.TargetPath = 'C:\Windows\System32\conhost.exe'
$link.Arguments = 'C:\Windows\System32\cmd.exe /d /e:on /v:off /c "C:\Program Files\BladeControl test installs\Start.cmd"'
$link.WorkingDirectory = 'C:\Windows\System32'
$link.IconLocation = 'C:\Windows\System32\msiexec.exe,0'
$link.Description = 'Allows test builds of BladeControl until a time you set'
$link.Save()
# "Run as administrator" is the bit 0x20 of the byte at 0x15.
$bytes = [IO.File]::ReadAllBytes($file)
$bytes[0x15] = $bytes[0x15] -bor 0x20
[IO.File]::WriteAllBytes($file, $bytes)
