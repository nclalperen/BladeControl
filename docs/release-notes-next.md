# BladeControl, next version: release notes (draft)

A new design for both windows, a clearer picture of who controls the fans, and fixes to handing the
fans back. Fan, performance and thermal control for the Razer Blade 16 (2023), as a Windows service
that owns the hardware plus a desktop app that talks to it over local IPC.

**Read [known limitations](known-limitations.md) before installing.** The short version: this works
on exactly one laptop model, physical fan RPM is not available on that hardware, and Dynamic refuses
to start with a graphics card it cannot verify.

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
- When Dynamic can't start, the app says in plain words what is missing and what to do.
- If Dynamic ends shortly after a change or its start, the app shows that as an error.
- Settings says which version BladeControl is and whether the running service is the same one. "Copy
  diagnostics" is there too: it begins with the versions and replaces your user folder, the computer's
  name, and your user name in a path. Read it before you make it public.
- The event list in Diagnostics keeps rare events, such as a start of Dynamic or a sleep, for hours of
  Dynamic, and every line shows its day. It still ends with the service, so a restart of Windows
  empties it.
- On a busy laptop the app and the command line get their answers sooner while Dynamic catches up.
- Both windows can be used with the keyboard and have names for screen readers.

**Performance**

- You can change the performance mode and the Custom levels in the app while Dynamic runs.
- **While Dynamic runs, a change is refused when the laptop is too warm for it**: with the CPU at
  90 °C or more or the GPU at 75 °C or more, for every mode and level, and also when the temperatures
  cannot be read. Nothing is changed and Dynamic goes on. The app says what is too warm and from when
  it works again. In a game that can be most of the time: pause the game, or stop Dynamic, change, and
  start it again once the laptop is cooler.
- After a change in BladeControl to Balanced, or to Custom with GPU Medium or High, the higher
  temperature limits of the GPU count at once if the GPU reports them right after the change, not only
  5 to 15 seconds later.
- A hot CPU or GPU no longer keeps Dynamic on the lower limits when the higher ones have been reported
  twice.
- Dynamic notices when another program changes the GPU level inside Custom from or to Low, and uses the
  limits of the new level.
- In Silent and Custom, Dynamic starts only while the GPU is below 75 °C, in Balanced normally below
  80 °C.
- Custom accepts every level it lists: CPU Low, Medium, High and Boost, GPU Low, Medium and High. All
  of them were set on one real laptop and their GPU limits were read, with a cool GPU and Dynamic off.
  **Dynamic with CPU High or Boost or GPU Medium or High, and these levels under load, were not tried
  on a laptop.**
- `runtime perf custom` sets the levels from the command line, and `runtime perf` says what the laptop
  is on afterwards. `thermal run` keeps trying for up to 30 seconds when the service is busy.

**Handing the fans back**

- If a handover to the laptop was not confirmed, every new Stop tries once more.
- Firmware can be applied when only one fan is still in Manual, while Dynamic is off and there is no
  fault and no lock. After a fault that Stop can end, press Stop first.
- Firmware ends Fixed once both fans were read in Auto, also when BladeControl cannot set the mode
  from before again.
- After an emergency, fan control stays locked until Windows restarts, also when the BladeControl
  service starts anew or is updated before that.
- A fault that Stop can end is not called locked. The app says which button to press: Stop Dynamic, or
  Stop Fixed after a fault that Fixed left behind.
- A sleep while Dynamic is on normally no longer locks fan control. Dynamic may be off afterwards. A
  sleep in the middle of ending Fixed no longer leaves a fault that Stop cannot end.

**The download**

- `SHA256SUMS.txt` can be checked with `sha256sum -c` as it is.

**Licence**

- The licence now permits shipping BladeControl together with six of Microsoft's .NET files. By
  installing or using a packaged build you agree to Microsoft's terms for those six files.
  [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md) names them and their terms.

## Known problems

**Changing the mode with a key or with other software while Dynamic runs can end Dynamic and lock fan
control until you restart Windows.** BladeControl cannot refuse such a change. It then tries to hand
the fans to the laptop. It happens, for example:

- with the CPU at 90 °C or more, or the GPU at 80 °C or more;
- when going from Balanced to Silent, or to Custom with GPU Low, already with the GPU at 79 °C, or at
  77 °C for three readings;
- when going from Silent, or from Custom with GPU Low, to Balanced, and the GPU warms up to 79 °C, or to
  77 °C for three readings, within the next seconds. The lower limits count until the GPU has reported
  the higher ones twice.

Choosing GPU Low inside Custom with other software is milder: Dynamic gives the GPU about five seconds to
cool down before the lower limits can end it.

To be safe, change the mode in BladeControl, or stop Dynamic first.

**A change made in BladeControl can still end Dynamic and lock fan control**, for example:

- when the GPU does not report limits that BladeControl knows, three times in a row. Once is not enough
  while Dynamic runs, but it is enough to refuse a start. That was seen once, in a build before the final
  0.1.7, on a cool laptop; the next try worked;
- when the GPU gets warm right after a change to more power and still reports the lower limits of the
  old mode. On a cool laptop with Dynamic off it reported the new ones within 0.2 seconds.

**After a sleep Dynamic may be off.** If the sleep cut a temperature reading or a command in two,
Dynamic ends and nothing is locked. Start it again. If the laptop does not answer right after waking,
the fans may stay at their last speed, and BladeControl does not react to heat until a Stop has worked.
BladeControl tries again by itself for about 15 seconds, and the app says that it is giving the fans
back; after that it shows a fault and says to press Stop Dynamic. Too much heat still locks. None of this was
tried across a real sleep.

**Fixed does not watch temperature.** The app says so for as long as Fixed is on.

After an emergency, restart Windows, and choose Restart, not Shut down. Stopping Dynamic, closing the
app or restarting the service does not open the lock. There is one exception: if the lock could not be
saved or read, a new start of the service may be open. The event list in Diagnostics says so.

## How this was tested

The changes are covered by automated tests on Windows machines at GitHub, against a simulated laptop.
Pictures of both windows were made there with sample data. **None of that shows how a real Blade
behaves.**

On one real Blade 16, with a cool GPU and only from the command line, earlier versions were tried for a
few minutes: every mode and level was set and read back with its GPU limits, and Dynamic kept running
through changes from Balanced to Silent and, in 0.1.7, back.

Not tried on a real laptop: the new windows, the refusal of a change on a warm laptop, a sleep while
Dynamic or Fixed is on, a mode or level changed by other software while Dynamic runs, the lock across
a restart of the service or of Windows, and Dynamic with CPU High or Boost or GPU Medium or High. The
GPU limits have never been reached on one, and nobody has listened to the app with a real screen
reader yet.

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
| Hardware | Only the Razer Blade 16 (2023), RZ09-0483; the service accepts no other model |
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

The GPU steps depend on the performance mode (RTX 4090 Laptop). In Custom only the GPU level decides.
The limits behind them were read for every mode and level, on a cool GPU:

| Mode | highest fan target ≥ | back to the curve ≤, 3 readings | hand back ≥, 3 readings | hand back at once ≥ |
|---|---|---|---|---|
| Balanced, or Custom with GPU Medium or High | 87 °C | 84 °C | 89 °C | 91 °C |
| Silent, or Custom with GPU Low | 75 °C | 72 °C | 77 °C | 79 °C |

The GPU numbers come from limits the GPU reports about itself, and are accepted only when they match
values seen on the validated laptop. For any other GPU, or any other values, Dynamic refuses to
start.

## Known behaviour worth expecting

- **While Dynamic runs, a mode changed outside BladeControl is noticed within about five seconds, not
  at once.** Inside Custom, a GPU level changed there from or to Low is normally noticed as fast. A
  change of only the CPU level, or between GPU Medium and High, is not noticed.
- While Dynamic is off, the app reads the fans and the mode every ten seconds, but only with one of
  its windows open.
- After an emergency, fan control and performance changes stay locked until Windows restarts, also
  when the service starts anew. The app tells you to restart Windows.
- While Dynamic runs on a warm laptop, the modes and Apply are locked, with the reason beside them.
- After a sleep Dynamic may be off. The app then says when it ended, and that BladeControl was
  interrupted. The event list in Diagnostics also says what Windows told the service about sleep and the screen; nothing acts
  on that.
- If other software gives both fans back to the laptop while Dynamic runs, Dynamic ends, and fan control
  stays locked until the service starts anew, which restarting Windows does.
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
