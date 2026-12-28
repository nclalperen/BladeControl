# BladeControl

![BladeControl](assets/readme-header.png)

BladeControl is a Windows app for one laptop, the Razer Blade 16 of 2023. With it you choose the
performance mode and who controls the fans. A service in the background does the work, and a small
panel shows the temperatures and what is on.

> **BladeControl is not a Razer product.** It is an independent, unofficial project, not
> produced, endorsed, sponsored or supported by Razer Inc. "Razer" and "Razer Blade" are
> trademarks of Razer Inc., used here only to identify the hardware this software targets.

**It controls the cooling of your laptop, and it comes without any warranty.** Read the
[warning](#warning) first.

There are three ways to run the fans, and three performance modes:

- **Firmware**: the laptop decides, as it does without BladeControl.
- **Fixed**: one speed that you choose, from 2,000 to 5,000 RPM. If the laptop gets too hot, both
  fans go to 5,000 RPM until it is cooler. If heat that lasts does that again and again, or if the
  laptop gets hotter still and stays so, Fixed ends and BladeControl gives the fans back to the
  laptop. Nothing is locked then.
- **Dynamic**: the speed follows the temperature. If the laptop gets too hot and stays so, or the
  temperatures stay missing, BladeControl tries to hand the fans back to it and normally locks fan
  control. The same goes for Fixed if the temperatures stay missing.
- **Performance profiles** — Balanced, Silent, and Custom with a CPU level of Low, Medium, High
  or Boost and a GPU level of Low, Medium or High. Applied through the firmware, one typed request
  at a time, never retried automatically. The higher levels
  [have not been tried under load, and only in part with Dynamic](#performance-levels).

## Is it for my laptop?

**Only if it is a Razer Blade 16 of 2023, model RZ09-0483.** The service accepts no other laptop,
and no other Blade either. It was tried on one such laptop, with an RTX 4090 and 64-bit Windows 11.
The installer also accepts Windows 10, but nobody has tried that.

- **Where to look.** The model number is on the bottom of the laptop. Windows shows it too: press
  the Windows key + R, type `msinfo32`, press Enter and look for "System Model". It should contain
  `RZ09-0483`.
- **On any other laptop** expect the installer to stop with "Error 1920. Service 'BladeControl
  Runtime' failed to start" and to undo what it did. That was seen on a computer without Razer's
  controller; nobody has tried it on another Blade. Its advice about privileges does not help.
- **With another graphics card** than the RTX 4090 Laptop GPU, neither Dynamic nor Fixed starts. The
  rest should work, but nobody has tried it.
- **Together with Razer Synapse?** Nobody has tried that. Both can set the fans and the mode.
  BladeControl may not notice a speed that other software sets. If that software gives both fans
  back to the laptop while Dynamic or Fixed is on, Dynamic or Fixed ends, and fan control is locked
  until BladeControl's service starts anew. Restarting Windows does that. Normally nothing is locked
  if that software changes the mode at the same moment, before BladeControl has noticed the new mode,
  or if BladeControl finds the fans taken within about 15 seconds after a sleep.

## Install

1. **For Dynamic and Fixed: install PawnIO first.** It is a separate driver that lets BladeControl
   read the processor's temperature. Without it neither of them starts; Firmware and the
   performance modes work. Get the normal, signed edition from <https://pawnio.eu>, not the
   "Unrestricted" one. BladeControl looks for it only when its service starts, so if you install
   PawnIO later, restart Windows afterwards. BladeControl does not bring it along;
   [the notices](THIRD-PARTY-NOTICES.md) say why.
2. **Download the `.msi` file** from the
   [newest release](https://github.com/nclalperen/BladeControl/releases/latest). The two `.zip`
   files are for developers ([about the portable one](docs/portable-build.md)).
3. **Check the download.** Get `SHA256SUMS.txt` from the same page. Open PowerShell in the download
   folder and run `Get-FileHash .\BladeControl-<version>-win-x64.msi`, with the real file name. The
   long number has to be the one beside that name in `SHA256SUMS.txt`; capital or small letters do
   not matter. This proves that the file arrived as it is on the release page. It does not prove who
   made it.
4. **Run it.** The build [is not signed](docs/code-signing.md), so Windows is expected to warn you:
   first "Windows protected your PC", where you choose **More info** and then **Run anyway**, then
   one question for administrator rights that names an unknown publisher. If Smart App Control is
   on, Windows may refuse the file with no way past it; that was not tried.
5. **Open BladeControl from the Start menu**, because nothing opens by itself after the install. The
   box at the top should say "The laptop controls the fans."

From then on BladeControl opens when you sign in to Windows; the switch for that is in Settings.
Each time its service starts, it tries to give the fans back to the laptop if they stand at a fixed
speed, also one that another program has set. Otherwise it leaves the fans and the mode alone until
you choose something.

## Update, go back, remove

- **Back to the laptop's own control:** choose **Firmware**. While Dynamic runs, press **Stop**
  in the box at the top instead.
- **Update:** If version 0.1.7 or older has reported an emergency since Windows last started, restart
  Windows before you update. Run the newer `.msi`. Your settings stay. An update ends Dynamic and
  Fixed, and BladeControl tries to give the fans back to the laptop. Afterwards, if BladeControl is
  still open, right-click its icon by the clock and choose Exit. Open it from the Start menu, check
  that it says "The laptop controls the fans.", then choose Dynamic or Fixed again. BladeControl
  never goes online, so it does not tell you about new versions.
- **Back to an older version:** uninstall first, because the installer refuses to replace a newer
  version with an older one. Afterwards BladeControl opens with Windows again, even if you had
  switched that off.
- **Remove:** in Windows' Settings under Apps, Installed apps. As the service stops, it tries to give
  the fans back to the laptop. Your settings stay in `%LocalAppData%\BladeControl`, with the copies of
  the record that you saved, and PawnIO stays installed. If the service wrote a record, it stays too, in
  `C:\ProgramData\BladeControl`: at most 50 MB, which every user of the PC can read.
  [The record](docs/runtime-core-v1.md#the-record) says what is in it and how to delete it.

## If something is wrong

- **Fan control is locked:** restart Windows. Choose Restart, not Shut down.
- **The app says "Press Stop Dynamic" or "Press Stop Fixed":** press that button. It asks the laptop once
  more to take the fans. If the red stays, restart Windows.
- **To see later what happened:** tick **Write a record to disk** in the full window, under Settings,
  RECORD. The service then writes down what it does.
  [The record](docs/runtime-core-v1.md#the-record) says what.
- **A bug:** [fill in the form](https://github.com/nclalperen/BladeControl/issues/new/choose).
- **A security problem:** report it privately, as [SECURITY.md](SECURITY.md) says, never as a public
  issue.

## The compact panel

The compact panel is the normal daily-use surface: 400 px wide, placed at the bottom-right of
the monitor under the cursor, DPI- and multi-monitor-aware, hidden from the taskbar, dismissed
with `Escape`.

```
┌──────────────────────────────────────┐
│ BladeControl                       × │
│ ● Firmware · the laptop decides      │
│ ┌──────────────────────────────────┐ │
│ │ The laptop controls the fans.    │ │
│ └──────────────────────────────────┘ │
│  CPU        GPU       Fan speed, RPM │
│  61.5 °C    52.0 °C   2,000 / 1,800  │
│  34.2 W,    21.7 W,   the laptop     │
│  13 % busy  4 % busy  decides        │
│ CPU ────●─────────┃slows down at 100 │
│ GPU ──◆─────────┃  slows down at 89  │
│ ──────────────────────────────────── │
│ Performance                          │
│ [✓ Balanced ] Silent    Custom       │
│ ──────────────────────────────────── │
│ Cooling                              │
│ [✓ Firmware ] Fixed    Dynamic       │
│ ──────────────────────────────────── │
│ Last 2 minutes                       │
│ ⌁ CPU and GPU temperature            │
│ ● Online  Diagnostics Settings  Full │
└──────────────────────────────────────┘
```

It is always 692 px high; on a screen with less room its middle part scrolls. The white mark on each
line is where the chip slows itself down or, while Dynamic runs or Fixed is on, where the laptop takes
the fans over if the chip stays there. The numbers come from the service, and without one the panel can
say "not known" or, for the GPU, "reading" while the answer is on its way.

**The fan speed is how fast the two fans really turn**, as the laptop reports it, in steps of 100 RPM.
Under Fixed and Dynamic the speed that was asked for stands small below it, as "target". The two differ
while the fans gain or lose speed, which can take more than a minute, and in Custom the fans can stay
faster than a low target. When there is no number younger than 15 seconds, a dash stands there. The
number is only shown: nothing in the cooling depends on it.
[The known limitations](docs/known-limitations.md#the-real-fan-speed-is-only-shown) say where it comes
from and what is not known about it.

One fan control is offered, not two, unless the fans were given different speeds. Only the full
window has **Link fans** to set them apart. The machine has
two fans and the runtime addresses and verifies each zone separately, but setting them independently is a decision with no basis and an
easy way to desynchronise them.

The **full window** has the same panel on its right side, and beside it one sheet with Curve, Charts,
Stress test, Diagnostics and Settings below each other — same shell, same connection, created only when
asked for. Both share one runtime connection and one polling loop.

**The stress test** puts load on the laptop for 2, 5 or 10 minutes, so that you can see how warm it gets and
hear what the fans do. It begins only when somebody presses **Start test**, or types `stress` in the command
line tool. The load grows step by step, holds back when the laptop gets hot, and ends by itself. **Stop
test** is in both windows. The load on the processor was tried on one laptop, for 2 minutes, in Balanced
with the laptop in control of the fans. The CPU was at about 75 °C, at most 79 °C in single readings. With
Fixed at 5,000 RPM it ran for 84 seconds. The load on the graphics card has never run on a real laptop. [The
known limitations](docs/known-limitations.md#the-stress-test-has-been-tried-only-in-part) say more.

### Performance levels

Choosing Custom shows a row of CPU levels (Low, Medium, High, Boost) and one of GPU levels (Low,
Medium, High). All of them can be applied: every pair was set and read back on one laptop, with its
GPU limits, on a cool GPU and with Dynamic off. A test version also ran Dynamic on a cool laptop, for
about 30 seconds each at CPU Medium with GPU Low, CPU Low with GPU Medium, and CPU High with GPU High.
**Not tried on a laptop: Dynamic at the other pairs with CPU High or Boost or GPU Medium or High, and
any pair with one of these levels under load.** If the GPU's thermal limits at a level are not
recognised, Dynamic and Fixed refuse to start there. A running session asks again; after the third
time in a row it tries to hand the fans back to firmware. That normally locks fan control; right
after a change made outside BladeControl it normally does not.

While Dynamic runs or Fixed is on, BladeControl refuses a change of the mode or the levels when the
laptop is too warm for it: with the CPU at 90 °C or more or the GPU at 75 °C or more.

Overclock is not listed, so that BladeControl cannot interfere with tuning done in XTU. A machine
already sitting in a level BladeControl will not set is still read and reported accurately.

## Safety architecture

The design principle is that the runtime is the only component that touches hardware, and it
refuses to act when it cannot prove the preconditions hold.

- **Single hardware owner.** The runtime service owns Razer HID, the embedded controller, and
  the telemetry providers. A machine-wide singleton is taken during host initialisation, before
  the runtime will serve any request or perform any write, so a second runtime host cannot run
  alongside the service. It is *not* taken before the device handles are opened: a second host
  opens a read-only HID handle and starts the telemetry providers, then exits at the gate having
  written nothing. That ordering is a layering flaw and is
  [documented as one](docs/known-limitations.md); the exclusion itself holds.
- **The GUI has no hardware path.** `BladeControl.UI` references neither the hardware provider
  assembly nor the service host, and this is enforced by a test rather than by convention.
- **Qualification before Fixed and Dynamic.** Starting either requires a fresh authoritative
  qualification: CPU package temperature present and provenance-safe, GPU telemetry healthy,
  deterministic GPU selection, Razer HID available. Any failure refuses the start. For Dynamic the
  answer names the check that failed; for Fixed it says whether the laptop is too warm, the
  temperatures cannot be read reliably, or the graphics card did not name its limits.
- **Provenance, not assumption.** PawnIO's driver image is verified by Authenticode or Windows
  catalog trust, with publisher subject and file hash recorded. Failed verification disables
  authoritative CPU telemetry and therefore thermal control.
- **Emergency handoff.** On a fault or loss of telemetry the runtime tries to return the fans to
  firmware Auto rather than holding a stale target. It is a try, and it can fail.
- **Safe shutdown.** A clean SCM stop, `Ctrl+C`, uninstall or an upgrade all run the same path:
  try to restore firmware fan mode, drain the event stream within a bound, stop any thermal session
  exactly once. Hiding or exiting the user interface never stops thermal control.
- **A hardware-control channel with a real ACL.** The IPC pipe grants access to locally
  logged-on users, denies network and anonymous callers, and refuses to let unprivileged
  processes impersonate the runtime. See [docs/ipc-security.md](docs/ipc-security.md).

## Diagnostic limitations

Stated plainly, because the alternative is implying precision that does not exist:

- **Firmware-reported fan values (`0x0D81`) are not claimed to be physical tachometer RPM.**
  They are reported as *firmware-reported fan state and value*, labelled as such throughout the
  interface, and never presented as "actual RPM". They are the speed that was commanded, echoed back
  by the laptop, and not a measurement. The real speed can differ, for example in Custom, where the
  fans can stay faster than a low Fixed speed. See
  [docs/protocol/max-fan-research.md](docs/protocol/max-fan-research.md). The real speed that the app
  shows comes from another read command, `0x0D88`; see
  [the known limitations](docs/known-limitations.md#the-real-fan-speed-is-only-shown).
- **After a thermal session stops**, watchdog, telemetry-health and scheduler readings describe
  the finished session, not current firmware state. The interface relabels them as last-session
  observations and mutes them, so a successfully stopped session does not read as a live fault.
- **Custom curves cannot be saved.** The runtime serves `GetThermalCurve` but has no typed
  save or select operation, so the default curve is the only one available.

Further known backend limits are recorded in [docs/gui-backend-needs.md](docs/gui-backend-needs.md).

## Building from source

Requires Microsoft's .NET 10 SDK on Windows x64, in the version `global.json` names or a later
patch of it. For the installer, the WiX 5 CLI:

```bash
dotnet tool install --global wix --version 5.0.2
```

Build and test:

```bash
dotnet test BladeControl.sln -c Release
```

Produce every release artifact — publish trees, MSI, portable archive, symbols and hashes:

```powershell
powershell -ExecutionPolicy Bypass -File build/pack.ps1
```

`pack.ps1` runs the test and formatting gates first and refuses to package if either fails. It
never installs the MSI, registers a service, or touches hardware.

Run the runtime in the foreground for development (elevated prompt required):

```bash
BladeControl.Service.exe console --verbose
```

Stop the installed service first — only one host may own the hardware.

### Repository layout

| Project | Role |
|---|---|
| `BladeControl.Razer` | Razer HID protocol: command IDs, encodings, verification |
| `BladeControl.Telemetry` | Telemetry contracts and models |
| `BladeControl.Thermal` | Curve interpolation, hysteresis, rate limiting |
| `BladeControl.Runtime` | Runtime core, state machine, typed IPC contracts |
| `BladeControl.Hardware.Windows` | Windows providers (LibreHardwareMonitor, NVML, HID) |
| `BladeControl.Ipc` | Pipe endpoint identity and access-control policy |
| `BladeControl.Service` | Windows service host — the sole hardware owner |
| `BladeControl.UI` | WPF compact panel and full window |
| `BladeControl.Stress` | The load of the stress test, and the guard that ends it |
| `BladeControl.Cli` | Diagnostics and development command line; also runs the stress test for the app |
| `installer/` | WiX 5 MSI |

## Documentation

| Document | Contents |
|---|---|
| [CHANGELOG.md](CHANGELOG.md) | What changed in each version |
| [docs/safety-model.md](docs/safety-model.md) | What the software will and will not do to your cooling, and why |
| [docs/known-limitations.md](docs/known-limitations.md) | Measured limits, unavailable data, and what is not yet done |
| [docs/engineering-log.md](docs/engineering-log.md) | Chronological record of changes, evidence and rejected hypotheses |
| [docs/runtime-core-v1.md](docs/runtime-core-v1.md) | Runtime state machine and IPC contract |
| [docs/thermal-control-v1.md](docs/thermal-control-v1.md) | Curve, hysteresis and scheduler semantics |
| [docs/gui-v0.1.md](docs/gui-v0.1.md) | Interface contract, both surfaces |
| [docs/ipc-security.md](docs/ipc-security.md) | Pipe threat model and ACL |
| [docs/install-test-checklist.md](docs/install-test-checklist.md) | Manual installer validation on a reference machine |
| [docs/code-signing.md](docs/code-signing.md) | Where Authenticode signing belongs |
| [docs/license-recommendation.md](docs/license-recommendation.md) | Historical: the licence analysis from before GPL-3.0 was chosen |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Dependency and licence audit |
| [SECURITY.md](SECURITY.md) | Reporting a vulnerability |

## Licence

**GNU General Public License v3.0 or later** (`GPL-3.0-or-later`), with an
[additional permission](THIRD-PARTY-NOTICES.md#additional-permission-under-gnu-gpl-version-3-section-7)
under section 7 to ship it together with six of Microsoft's .NET runtime files. See
[LICENSE](LICENSE).

Per-file headers are deliberately not used. The project has a single copyright holder and ships
`LICENSE` with every artifact — the MSI installs it, the portable zip carries it, and the
installer presents the GPL text — which is what sections 4 through 6 require. Headers would help
most if code were copied out of the project file by file; that is worth revisiting if the project
gains contributors, and is recorded here so the omission is a choice rather than an oversight.

BladeControl is free software: you may redistribute and modify it under the terms of the GPL as
published by the Free Software Foundation, either version 3 or (at your option) any later
version. It is distributed in the hope that it will be useful, but **without any warranty** —
see the [warning](#warning) below and sections 15 and 16 of the licence.

The shipped dependencies are under MPL-2.0 (LibreHardwareMonitorLib and friends), Apache-2.0
(HidSharp, one-way compatible with GPL-3.0) and MIT (.NET, `Microsoft.Extensions.*`), except for
six native Windows files inside .NET that carry Microsoft's own licences: the .NET Library License
and the Windows SDK License. By installing or using a packaged build you agree to those terms for
those six files.
See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the audit
and [docs/license-recommendation.md](docs/license-recommendation.md) for why GPL-3.0 was chosen
over the alternatives.

PawnIO is GPL-2.0-or-later and is **not** redistributed — it remains an external dependency the
user installs separately.

## Warning

This software controls cooling hardware. It is provided without warranty of any kind. A defect,
an unvalidated hardware model, or a misconfiguration can lead to sustained high temperatures.
The authors accept no liability for hardware damage, data loss or any other harm.
