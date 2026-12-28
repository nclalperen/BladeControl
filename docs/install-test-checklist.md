# Installer validation checklist

Manual procedure for validating a BladeControl MSI.

**Status: executed on the reference machine.** Install, in-place upgrade, uninstall and
reinstall have all been run against a real Razer Blade 16 (RZ09-0483), with the service
registered, started, and exercised through live thermal sessions. Firmware was left in fan mode
Auto after uninstall, and user settings survived it. Results are recorded in
[engineering-log.md](engineering-log.md).

Cold-boot autostart has been run there too. All of these runs were made with earlier versions. The
second start in step 5 is new. It was tried there with a test version: each time only one app was open
and its window came to the front. The icons in the notification area were not counted. A run on a
clean machine that has never had BladeControl installed has not been tried. All of this is as of
29 December 2026, before the finished installer of 0.2.1 was tried on that laptop. The release page of
0.2.1 says what that try showed.

## Where to run this

**All steps: the reference laptop, a Razer Blade 16 (RZ09-0483).** A virtual machine is not enough.
It has no Razer controller, so the service ends right after its start. The installer waits for the
service, stops with error 1920 and undoes the install.

GitHub's machines have no controller either. Two scripts check there what works without one, on every
push: `build/check-startup-choice.ps1` (install and update keep the "start with Windows" choice) and
`build/check-service-restart.ps1` (what Windows does after the service fails). Both refuse to run
anywhere else.

Run steps 5, 6 and 7 after the others; steps 6 and 7 drive the fans. Several steps are only
meaningful from a clean state, so uninstall an earlier BladeControl before you start.

## Preparation

Replace `<version>` throughout with the version under test.

```powershell
Get-FileHash -Algorithm SHA256 .\BladeControl-<version>-win-x64.msi
# compare against SHA256SUMS.txt
```

Record the machine state before installing, so "clean removal" can be checked rather than
assumed:

```powershell
Get-Service BladeControl.Runtime -ErrorAction SilentlyContinue
Test-Path 'C:\Program Files\BladeControl'
Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name BladeControl -ErrorAction SilentlyContinue
Test-Path "$env:LOCALAPPDATA\BladeControl"
```

Install with logging throughout, so a failure is diagnosable:

```powershell
msiexec /i BladeControl-<version>-win-x64.msi /l*v install.log
```

---

## 1. Clean install

- [ ] Exactly **one** UAC prompt for the whole install.
- [ ] The licence page appears and shows the GNU General Public License, version 3.
- [ ] Final page reports PawnIO state — "detected" or "not detected" with the explanation.
      Without PawnIO expect **not detected**.
- [ ] Installs to `C:\Program Files\BladeControl\`, with `Runtime\` and `Diagnostics\`
      beneath it.
- [ ] `BladeControl.UI.exe` at the root; `Runtime\BladeControl.Service.exe` and
      `Diagnostics\BladeControl.Cli.exe` present.
- [ ] The diagnostic CLI is **not** on the machine-wide `PATH`: open a new shell and confirm
      `BladeControl.Cli` is not found without its full path.
- [ ] `LICENSE.txt` and `THIRD-PARTY-NOTICES.md` installed alongside.
- [ ] **No `.pdb` files** anywhere under the install directory.
- [ ] Start Menu shortcut **BladeControl** exists and launches the compact panel.
- [ ] Appears in Settings → Apps → Installed apps with publisher *BladeControl Project*,
      the version under test, and a working help link.
- [ ] `install.log` contains no `return value 3`.

```powershell
Get-Service BladeControl.Runtime | Format-List Name,DisplayName,Status,StartType
Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\BladeControl.Runtime' |
    Select-Object ImagePath,Start,DelayedAutostart,ObjectName
sc.exe qfailure BladeControl.Runtime
sc.exe qfailureflag BladeControl.Runtime
```

- [ ] Service name `BladeControl.Runtime`, display name `BladeControl Runtime`.
- [ ] `ObjectName` = `LocalSystem`; `Start` = 2; `DelayedAutostart` = 1.
- [ ] `ImagePath` is **quoted** and points into `Runtime\`.
- [ ] `qfailure` shows restart / restart / none, 20 s delay, 1-day reset.
- [ ] `qfailureflag` shows `FAILURE_ACTIONS_ON_NONCRASH_FAILURES: TRUE`.
- [ ] Service is **Running** after install.

## 2. Reboot

- [ ] Reboot completes normally; no crash, no service-failure balloon.
- [ ] No Event Log error from `BladeControl Runtime`.

## 3. Service auto-start

- [ ] `Get-Service BladeControl.Runtime` reports **Running** after reboot without intervention.
- [ ] It started *later* than the boot-critical services — confirming delayed start rather than
      contending with the boot storm.

## 4. Sign-in auto-start

- [ ] BladeControl appears after sign-in without being launched.
- [ ] The **compact** panel opens — not the full window.
- [ ] It is at the bottom-right of the monitor under the cursor, ~400 px wide.
- [ ] **No UAC prompt.** The interface must never elevate.
- [ ] Task Manager → Startup apps lists BladeControl and can disable it.
- [ ] `Escape` hides the panel; the tray icon reopens it.

## 5. GUI ↔ service connection

- [ ] If the panel opens before the service is ready it shows
      **Connecting to the BladeControl service.** in its first line — not a red failure.
- [ ] It connects on its own within ~4 min, with no user action and no aggressive spinning.
- [ ] The bottom line of the panel shows **Online**; CPU and GPU temperatures populate.
- [ ] Diagnostics reports the runtime as reachable and shows the PawnIO provenance report.
- [ ] Start `BladeControl.UI.exe` again while the panel is open, and once more while it is hidden:
      each time the new start ends by itself and the panel is in front. There is still one icon in
      the notification area, and **no** second runtime.

Verify the pipe ACL from a standard (non-administrator) account:

- [ ] A standard user's panel connects and can change settings.
- [ ] From another machine, `Test-Path \\<target>\pipe\BladeControl.Runtime.v1` fails —
      network access denied.

## 6. Dynamic cooling — **reference machine only**

This step needs the real controller; nothing can stand in for it.

- [ ] Fixed mode: dragging sliders produces **no** audible fan change until Apply.
- [ ] Apply changes fan speed once, audibly.
- [ ] Without PawnIO neither Dynamic nor Fixed can be started, and the panel says why.
- [ ] With PawnIO present and verified, Dynamic Start enters Manual and tracks the curve.
- [ ] Runtime state reads **Running**; telemetry stays live.

## 7. Safe stop — **reference machine only**

- [ ] Dynamic Stop returns fans to firmware Auto.
- [ ] Runtime state reads **Stopped**.
- [ ] In Diagnostics the watchdog, telemetry and scheduler rows are called **Last watchdog fan mode**,
      **Last session telemetry** and **Last session scheduler** and are muted — no permanent scary
      warning after a successful stop.
- [ ] `Stop-Service BladeControl.Runtime` while Dynamic is running also restores firmware Auto
      (safe shutdown on SCM stop), and the service reaches Stopped without timing out.
- [ ] Closing or exiting the interface while Dynamic is running does **not** stop thermal control.
- [ ] An MSI upgrade while Dynamic is running also restores firmware Auto — the old product's
      service stop runs the same safe shutdown. Note that reinstalling the *identical* package is
      a repair rather than an upgrade: MSI leaves the service alone, the session keeps running,
      and the fans stay in Manual. That is correct, and it looks like the upgrade case failing.
- [ ] The same upgrade while Fixed is on, with a package of another commit and on a cool laptop:
      afterwards `Diagnostics\BladeControl.Cli.exe status` reports fan mode **Auto**.

### The shipped CLI must refuse hardware writes while the service owns them

The diagnostic CLI ships with commands that write to hardware, so its refusal is a safety
property rather than a convenience.

- [ ] With the service **running**, `Diagnostics\BladeControl.Cli.exe fan apply auto` is refused,
      naming the runtime as the owner, and exits non-zero.
- [ ] With the service **stopped**, the same command from an elevated shell reaches the device.
- [ ] Run non-elevated with the service stopped, it refuses with the *ownership cannot be
      established* message rather than the *another host owns it* one — the two causes must not
      be conflated, or the message sends someone to stop a service that is not running.

## 8. Upgrade

Build a second MSI with a bumped `BladeControlVersionPrefix`, then install it over the first.

- [ ] One UAC prompt.
- [ ] Old service stopped and removed; **exactly one** `BladeControl.Runtime` service afterwards.
- [ ] Binaries replaced; no duplicate install directory, no orphaned files.
- [ ] Service running again after upgrade, still delayed-auto, recovery actions intact.
- [ ] `%LocalAppData%\BladeControl\ui-settings.json` **preserved** — size and place of the full window, launch mode,
      close behaviour and the start-with-Windows preference all survive.
- [ ] Sign-in registration as it was: still present and pointing at the new path, or still absent if
      it was switched off.
- [ ] Installed apps shows only the new version.

## 9. Uninstall

```powershell
msiexec /x BladeControl-<version>-win-x64.msi /l*v uninstall.log
```

- [ ] On the reference machine with Dynamic running, uninstall stops the runtime through its
      safe shutdown path — fans return to firmware Auto, not left at a manual target.
- [ ] Service stopped and deleted: `Get-Service BladeControl.Runtime` reports not found.
- [ ] `C:\Program Files\BladeControl\` removed entirely.
- [ ] Start Menu shortcut removed.
- [ ] `HKCU\...\Run\BladeControl` removed for the uninstalling user.
- [ ] Gone from Installed apps.
- [ ] **`%LocalAppData%\BladeControl\` preserved** — this is intended, documented behaviour.
- [ ] **`C:\ProgramData\BladeControl\` preserved** if the service wrote a record, and not there if it
      never did. This is intended too.
- [ ] `HKLM\SOFTWARE\BladeControl`, value `Record`, is still there if the record was ever switched on or
      off. This is intended.
- [ ] **PawnIO still installed and running** if it was before. BladeControl must never remove it.
- [ ] NVIDIA driver untouched.
- [ ] `uninstall.log` has no `return value 3`.

## 10. Reboot and confirm clean removal

- [ ] Reboot completes normally.
- [ ] No BladeControl service, no start-up entry, no Event Log errors.
- [ ] Nothing attempts to launch at sign-in.

---

## Known limitation to verify, not to fix

Sign-in registration is per-user, and a per-machine MSI can only reach the installing user's
`HKCU`. If a **second** user ran BladeControl, their Run entry survives uninstall and points at
a missing executable. Windows ignores it; the user can remove it from Task Manager.

- [ ] Confirm this is the only leftover besides the settings, the record and its switch of section 9,
      and that it is harmless.

## How a release is made

What people download is the file that was tested here, not a new build of it. The order:

1. On the release commit the number stands in `Directory.Build.props` without a suffix, and
   `CHANGELOG.md` and `docs/release-notes-v<version>.md` are finished. Push it and wait for the
   ordinary run to be green. Push nothing more to that branch until step 5 is done.
2. On GitHub: Actions → Release → Run workflow, choose the branch, mode **build**. It tests, packs,
   and tries the installer on throwaway machines.
3. When the whole run is green, download `release-assets` from its page and go through this
   checklist with the MSI in it. Compare its SHA-256 with the one in the run's log.
4. Run workflow again on the same branch, mode **rehearsal**. It makes nothing. It has to name the
   run of step 2 and show the checksum of the file you tested.
5. Make the empty draft first, because the tag's run looks for it half a minute after the push:

   ```
   gh release create v<version> -R nclalperen/BladeControl --draft --title "BladeControl <version>" --notes "to be filled"
   ```

   Then put the tag `v<version>` on exactly that commit and push the tag. A merge makes another commit,
   which has no release build. The tag's run builds nothing: it fills your draft with the files of step 2.
6. Read the draft, compare the checksum once more, finish the text, and publish by hand.
7. Give the work branch the next number in `Directory.Build.props`: the release's number, last place
   one up, with the suffix `test`. If its number is already higher, leave it.

If anything has to change, begin again at step 1. Start **build** only once per commit: a tag takes the
newest green one. The files are kept for 90 days.

**Do not re-run a green build** ("Re-run all jobs"). That makes a new installer under the same run,
and nothing warns about it: what is published would then not be what you tested.

**"Start the release build on this commit first."** means that step 2 is missing for this commit, is
still running, was not green, or is older than 90 days. If it is still running, wait for it and do not
start another.

**If the tag's run is red**, nothing is public and your draft stays. If only its last step, "Fill
the draft", is red, re-run the run: it fills the same draft again. Do not move the tag. If the run
shows the sentence above, get the build of that commit green, starting it as in step 2 if there is
none (if the branch has moved on, choose the tag instead of the branch). Test its file as in step 3,
then re-run the tag's run.

## Recording results

Note the Windows build, whether the machine was a VM or the reference laptop, PawnIO
presence/version, and the MSI's SHA-256. Attach `install.log` and `uninstall.log` for any
failure. A failed step is more useful reported than worked around.
