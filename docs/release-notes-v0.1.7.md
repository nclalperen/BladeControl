# BladeControl v0.1.7 — release notes

Fixes to cooling, to handing the fans back, and to what the app tells you. Fan, performance and
thermal control for the Razer Blade 16, as a Windows service that owns the hardware plus a desktop
panel that talks to it over local IPC.

**Read [known limitations](known-limitations.md) before installing.** The short version: this is
validated on exactly one laptop model, physical fan RPM is not available on that hardware, and
Dynamic refuses to start on hardware it cannot verify.

---

## The two known problems of 0.1.6

- **Fixed: GPU thermal limits now follow the performance mode.** 0.1.6 read them once, when the
  service started. After a change of mode, Dynamic could keep working with the previous mode's
  limits, up to 12 °C too high. They are now read again every time Dynamic starts and when the mode
  changes while it runs. If no usable limits come out, for example because the answer is one degree
  off, a start is refused; starting again worked when we saw it. While Dynamic runs and the
  temperatures are good, BladeControl asks again, under limits it already trusts. If it
  has asked three times in a row without getting usable limits, Dynamic ends and BladeControl tries
  to hand the fans back.
- **Not fixed: Custom does not accept every level.** Only CPU Low or Medium together with GPU Low can
  be applied. The app still lists CPU High and Boost and GPU Medium and High, but the service refuses
  them before anything is written, and the app shows the refusal.

## Known problem: sleep while Dynamic is on

**If the laptop goes to sleep while Dynamic is on, BladeControl may take it for an emergency and lock
fan control. Until this is repaired, stop Dynamic before the laptop sleeps, for example before
closing the lid.** This was found by reading the code and has not been tried on a real laptop. 0.1.6
has the same code.

It can happen when the laptop falls asleep in the middle of a temperature reading. After waking, that
reading looks too old, and BladeControl treats an old reading as an emergency at once. It then tries
to hand the fans back to the laptop. The lock ends only when the BladeControl service starts anew:
restart Windows, and choose Restart, not Shut down. Stopping Dynamic or closing the app does not end
it.

## Other changes you may notice

The [changelog](../CHANGELOG.md) has the full list.

**Dynamic**

- When the performance mode changes while it runs, it uses the stricter of the old and new GPU limits
  until a second reading confirms the new ones. It already kept running after such a change; the
  fresh limits and this rule are new. The app itself still asks you to stop Dynamic before you change
  the mode.
- **Changing the mode while the laptop is hot can end Dynamic and lock fan control until you restart
  Windows.** That happens with the CPU at 90 °C or more or the GPU at 80 °C or more, and when going
  from Balanced to Silent or Custom already with the GPU at 79 °C, or at 77 °C for three readings.
  BladeControl then tries to hand the fans back to the laptop, as it does for any mode that does not
  qualify.
- Stopping Dynamic or Fixed keeps a performance change made through BladeControl while it was
  running. Dynamic also keeps a mode changed by a keyboard shortcut or other software, if it noticed
  the change and BladeControl can set that mode and its levels. Any other change is undone when you
  stop.
- After sleep, it drops the cycles it missed instead of running them all at once. See also the
  known problem above.

**Handing the fans back**

- Stopping the service also tries to return a Fixed speed to the laptop's own control after an
  earlier Dynamic session. Before, the fans could stay at the last fixed speed.
- A stop or an emergency now tries to hand the fans back even when the laptop cannot be read first
  or its two fans disagree.
- When the service starts and finds one fan still in Manual, it tries to give it back. Such a fan
  could keep the service from starting.
- `runtime stop-thermal` says that the laptop controls the fans only when that is confirmed.

**The app**

- It says that Fixed does not watch temperature.
- After an emergency it says what happened and to restart Windows. It no longer advises starting
  Dynamic again, which the service refuses.
- A change that fails is shown in red where you made it, with the reason.
- While Dynamic runs, it shows a performance mode that a keyboard shortcut or other software changed.

**Installing and updating**

- An update keeps "start with Windows" as you left it. Every install used to switch it on again.
- Windows starts the service again when it ends itself after a failure, twice at most and 20 seconds
  later each time. The count starts again after a day without a failure.

## How this was tested

The changes to Dynamic, to handing the fans back and to sleep are covered by automated tests
against a simulated laptop. The restart after a failure and the "start with Windows" choice were
checked with real installs on a Windows machine at GitHub, which has no Razer hardware. **None of
that shows how a real Blade behaves**, and the GPU limits have never been reached on one.

---

## What it does

- **Performance modes** — Balanced, Silent, and Custom with CPU Low or Medium and GPU Low.
- **Fan control** — the laptop's own control (Firmware), or fixed targets from 2000–5000 RPM in
  100 RPM steps.
- **Dynamic** — sets the fans from a temperature curve every 500 ms, with safety steps for both
  CPU and GPU.
- **Diagnostics** — where readings come from, how the control loop keeps time, and who controls
  the fans.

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
| Hardware | Razer Blade 16 (RZ09-0483) — see limitations for other models |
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

The GPU steps depend on the performance mode (RTX 4090 Laptop):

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
  noticed. While Dynamic is not running, nothing watches for such changes, and the app can keep
  showing the old mode.
- A cycle that writes a fan target takes about 125 ms longer than the 500 ms period. A new critical
  temperature for which one reading is enough is normally acted on within about 1.1–1.25 seconds.
  That is worked out from measurements in earlier sessions, and it can take longer: on the validated
  laptop one reading alone took up to 0.77 seconds, and once two readings were 1.4 seconds apart.
  Documented rather than fixed.
- After an emergency, fan control and performance changes stay locked until the service starts anew.
  The app tells you to restart Windows.
- Actual fan speed is not available on this laptop. The app shows targets, and says so.
- Uninstalling keeps your settings.

## Licence

GPL-3.0-or-later. See [LICENSE](../LICENSE). The installer and the portable archive both carry the
full text.
