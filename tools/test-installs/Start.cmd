@echo off
rem Starts Allow-TestInstalls.ps1 with a clean set of variables. Every path is written out, and
rem no line starts a second cmd: "for /f" over a command and pipes would do that.
if /i not "%~dp0"=="C:\Program Files\BladeControl test installs\" goto place
cd /d C:\Windows\System32 || goto place

rem A window that is open holds this file. Otherwise what the last one left in "work" goes first.
del /f /q "C:\Program Files\BladeControl test installs\work\window.lock" >nul 2>&1
if exist "C:\Program Files\BladeControl test installs\work\window.lock" goto open
rmdir /s /q "C:\Program Files\BladeControl test installs\work" >nul 2>&1
if not exist "C:\Program Files\BladeControl test installs\work\" mkdir "C:\Program Files\BladeControl test installs\work" 2>nul
C:\Windows\System32\icacls.exe "C:\Program Files\BladeControl test installs\work" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" >nul 2>&1 || goto rights
if not exist "C:\Program Files\BladeControl test installs\work\temp\" mkdir "C:\Program Files\BladeControl test installs\work\temp" || goto rights

rem Nothing is taken over: every variable goes, then the few that are needed get fixed values.
set > "C:\Program Files\BladeControl test installs\work\names.txt" || goto rights
for /f "usebackq eol== delims==" %%v in ("C:\Program Files\BladeControl test installs\work\names.txt") do set "%%v="
set "SystemDrive=C:"
set "SystemRoot=C:\Windows"
set "windir=C:\Windows"
set "ComSpec=C:\Windows\System32\cmd.exe"
set "PATH=C:\Windows\System32;C:\Windows;C:\Windows\System32\Wbem;C:\Windows\System32\WindowsPowerShell\v1.0"
set "PATHEXT=.COM;.EXE;.BAT;.CMD"
set "PSModulePath=C:\Windows\System32\WindowsPowerShell\v1.0\Modules"
set "TEMP=C:\Program Files\BladeControl test installs\work\temp"
set "TMP=C:\Program Files\BladeControl test installs\work\temp"
set "ProgramData=C:\ProgramData"
set "ProgramFiles=C:\Program Files"
set "ProgramFiles(x86)=C:\Program Files (x86)"
set "ProgramW6432=C:\Program Files"
set "CommonProgramFiles=C:\Program Files\Common Files"
set "CommonProgramFiles(x86)=C:\Program Files (x86)\Common Files"
set "CommonProgramW6432=C:\Program Files\Common Files"
set "OS=Windows_NT"
set "PROCESSOR_ARCHITECTURE=AMD64"

rem Look again. findstr also sees lines that are too long for the loop above.
set > "C:\Program Files\BladeControl test installs\work\names.txt" || goto rights
C:\Windows\System32\findstr.exe /v /b /i /c:"SystemDrive=" /c:"SystemRoot=" /c:"windir=" /c:"ComSpec=" /c:"PATH=" /c:"PATHEXT=" /c:"PSModulePath=" /c:"TEMP=" /c:"TMP=" /c:"ProgramData=" /c:"ProgramFiles=" /c:"ProgramFiles(x86)=" /c:"ProgramW6432=" /c:"CommonProgramFiles=" /c:"CommonProgramFiles(x86)=" /c:"CommonProgramW6432=" /c:"OS=" /c:"PROCESSOR_ARCHITECTURE=" "C:\Program Files\BladeControl test installs\work\names.txt" >nul 2>&1
if errorlevel 2 goto left
if not errorlevel 1 goto left
del "C:\Program Files\BladeControl test installs\work\names.txt"

C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "C:\Program Files\BladeControl test installs\Allow-TestInstalls.ps1"
if errorlevel 1 pause
exit

:place
echo This works only from C:\Program Files\BladeControl test installs. Nothing was started.
pause
exit 1

:rights
echo Start it with the shortcut "Allow test installs" and answer Yes. Nothing was started.
pause
exit 1

:open
echo Such a window is open already.
pause
exit 1

:left
echo A variable could not be removed. Nothing was started.
pause
exit 1
