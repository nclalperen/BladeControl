# BladeControl, next version: release notes (draft)

A new design for both windows, a clearer picture of who controls the fans, and fixes to handing the
fans back. Fan, performance and thermal control for the Razer Blade 16, as a Windows service that owns
the hardware plus a desktop app that talks to it over local IPC.

**Read [known limitations](known-limitations.md) before installing.** The short version: this is
validated on exactly one laptop model, physical fan RPM is not available on that hardware, and
Dynamic refuses to start on hardware it cannot verify.

---

## What changes for you

The [changelog](../CHANGELOG.md) has the full list.

**The app**

- The first line of both windows says who controls the fans: the laptop, Dynamic or a Fixed speed. If
  the service did not confirm it, the line says so.
- After an emergency, a fault or a lost service, the full window shows what to do, step by step. A
  Windows message tells you about an emergency or a fault when no BladeControl window is in front. For
  that the app has to be running, at least in the notification area.
- A line for the CPU and one for the GPU show how far each is from its limit.
- The full window is one sheet to scroll: Curve, Charts, Diagnostics and Settings, with the controls
  always on the right. The Dashboard and Performance pages are gone.
- The small panel has a graph of the last two minutes. "Start with Windows", the launch mode and what
  closing the panel does moved to Settings.
- A tick means "in use". A dashed edge means chosen, but not applied yet.
- Both windows can be used with the keyboard and have names for screen readers.

**Performance**

- You can change the performance mode and the Custom levels in the app while Dynamic runs. Read the
  first known problem below.
- Custom accepts every level it lists: CPU Low, Medium, High and Boost, GPU Low, Medium and High.
  **CPU High and Boost and GPU Medium and High were never tried on a real laptop.**
- `runtime perf custom` sets the levels from the command line, and `runtime perf` says what the laptop
  is on afterwards.

**Handing the fans back**

- If a handover to the laptop was not confirmed, every new Stop tries once more.
- Firmware can be applied when only one fan is still in Manual, unless fan control is locked.
- Firmware ends Fixed once both fans were read in Auto, also when BladeControl cannot set the mode
  from before again.

**Licence**

- The licence now permits shipping BladeControl together with six of Microsoft's .NET files. By
  installing or using a packaged build you agree to Microsoft's terms for those six files.
  [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md) names them and their terms.

## Known problems

**Changing the mode or the levels while Dynamic runs can end Dynamic and lock fan control until you
restart Windows.** BladeControl then tries to hand the fans to the laptop. It happens:

- with the CPU at 90 °C or more, or the GPU at 80 °C or more;
- when going from Balanced to Silent or Custom, already with the GPU at 79 °C, or at 77 °C for three
  readings;
- when the GPU does not report limits that BladeControl knows. That is possible with CPU High or
  Boost and GPU Medium or High.

To be safe, stop Dynamic before you change the mode on a hot laptop or try one of those levels.

**Sleep while Dynamic is on can look like an emergency and lock fan control.** This was found by
reading the code and has not been tried on a real laptop. It can happen when the laptop falls asleep
in the middle of a temperature reading. Stop Dynamic before the laptop sleeps, for example before
closing the lid.

**Fixed does not watch temperature.** The app says so for as long as Fixed is on.

After an emergency, restart Windows, and choose Restart, not Shut down. Stopping Dynamic or closing
the app does not open the lock.

## How this was tested

The changes are covered by automated tests on Windows machines at GitHub, against a simulated laptop.
Pictures of both windows were made there with sample data. **None of that shows how a real Blade
behaves.** The GPU limits have never been reached on one, the levels named above were never tried on
one, and nobody has listened to the app with a real screen reader yet.

---

## What it does

- **Performance modes**: Balanced, Silent, and Custom with a level each for CPU and GPU.
- **Fan control**: the laptop's own control (Firmware), or fixed targets from 2000 to 5000 RPM in
  100 RPM steps.
- **Dynamic**: sets the fans from a temperature curve every 500 ms, with safety steps for both CPU
  and GPU. The curve cannot be changed.
- **Diagnostics**: where readings come from, how the control loop keeps time, and who controls the
  fans.

## Safety model in one paragraph

Dynamic borrows fan control from the firmware, holds it only while it can keep proving it still has
it, and tries to give it back when it no longer can. Fixed holds a speed and does not watch temperature.
BladeControl never modifies firmware and never disables a thermal protection. The CPU's own
throttling and the GPU's hardware slowdown and shutdown remain in force throughout. Full detail in
[the safety model](safety-model.md).

## Requirements

| | |
|---|---|
| OS | Windows 11 x64 |
| Hardware | Razer Blade 16 (RZ09-0483); see limitations for other models |
| Dependency | **PawnIO**, installed separately. Not bundled. |
| Privileges | Administrator, for installing and for controlling the service |

Dynamic needs PawnIO, whose driver signature is checked before its readings are trusted. Without
it, Dynamic does not start; Fixed and the performance modes still work.

## Temperature steps in Dynamic

| CPU | Action |
|---|---|
| ≥ 90 °C | highest fan target, keep control |
| ≤ 85 °C, 3 readings in a row | back to the curve |
| ≥ 95 °C, 3 readings in a row | hand the fans back to the laptop |
| ≥ 100 °C, 1 reading | hand the fans back at once |

The GPU steps depend on the performance mode (RTX 4090 Laptop). For Custom they were read with CPU
Low and GPU Low:

| Mode | highest fan target ≥ | back to the curve ≤, 3 readings | hand back ≥, 3 readings | hand back at once ≥ |
|---|---|---|---|---|
| Balanced | 87 °C | 84 °C | 89 °C | 91 °C |
| Silent / Custom | 75 °C | 72 °C | 77 °C | 79 °C |

The GPU numbers come from limits the GPU reports about itself, and are accepted only when they match
values seen on the validated laptop. For any other GPU, or any other values, Dynamic refuses to
start.

## Known behaviour worth expecting

- **While Dynamic runs, a mode changed outside BladeControl is noticed within about five seconds, not
  at once.** A change of only the CPU or GPU level inside Custom, made outside BladeControl, is not
  noticed.
- While Dynamic is off, the app reads the fans and the mode every ten seconds, but only with one of
  its windows open.
- After an emergency, fan control and performance changes stay locked. The app tells you to restart
  Windows.
- Actual fan speed is not available on this laptop. The app shows targets, and says so.
- Uninstalling keeps your settings.

## Licence

GPL-3.0-or-later, with an additional permission for six of Microsoft's .NET files. See
[LICENSE](../LICENSE) and [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md). The installer and the
portable archive both carry the full text.

---

## Pictures to add before publishing

From `Last look - whole app`:

- `01 full-dynamic-fans.png`
- `08 full-emergency-heat-fans.png`
- `13 compact-dynamic.png`
- `14 compact-emergency-heat.png`
- `16 compact-fixed.png`
