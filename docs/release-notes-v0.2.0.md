# BladeControl v0.2.0 — release notes

A new design for both windows, a clearer picture of who controls the fans, and fixes to handing the
fans back. Fan, performance and thermal control for the Razer Blade 16 (2023), as a Windows service
that owns the hardware plus a desktop app that talks to it over local IPC.

**Read [known limitations](known-limitations.md) before installing.** The short version: this works
on exactly one laptop model, BladeControl does not read how fast the fans really turn, and Dynamic and
Fixed refuse to start with a graphics card they cannot verify.

---

## What changes for you

The [changelog](../CHANGELOG.md) has the full list.

**The app**

- The first line of both windows says who controls the fans: the laptop, Dynamic or a Fixed speed. If
  the service did not confirm it, the line says so. When Dynamic or Fixed has ended by itself and
  nothing is locked, it says when and why, as soon as it is confirmed that the laptop has the fans.
- After an emergency, a fault or a lost service, the full window shows what to do, step by step. A
  Windows message tells you about an emergency or a fault when no BladeControl window is in front. For
  that the app has to be running, at least in the notification area. There is no such message when
  heat ends Fixed and the laptop confirms that it has the fans, because nothing is locked then; the
  first line says it.
- **Locked means:** BladeControl has tried to give the fans back to the laptop, and changes neither
  the fan speed nor the performance mode until you restart Windows. If the laptop did not confirm
  that it has the fans, the app says so.
- A line for the CPU and one for the GPU show how far each is from its limit.
- The full window is one sheet to scroll: Curve, Charts, Diagnostics and Settings, with the controls
  always on the right. The Dashboard and Performance pages are gone.
- The small panel has a graph of the last two minutes. "Start with Windows", the launch mode and what
  closing the panel does moved to Settings.
- A tick means "in use". A dashed edge means chosen, but not applied yet.
- When Dynamic or Fixed can't start, the app says in plain words what is missing and what to do.
- If Dynamic ends shortly after a change or its start, the app shows that as an error, unless it ended
  without a fault because the mode or a level was changed outside BladeControl.
- Opening BladeControl again brings the open app to the front, instead of starting one more.
- Settings says which version BladeControl is and whether the running service is the same one. "Copy
  diagnostics" is there too: it begins with the versions and replaces your user folder, the computer's
  name, and your user name in a path. Read it before you make it public.
- The event list in Diagnostics keeps rare events, such as a start of Dynamic or a sleep, for hours
  of Dynamic or Fixed, and every line shows its day. It still ends with the service, so a restart of
  Windows empties it.
- On a busy laptop the app and the command line get their answers sooner while Dynamic catches up.
- Both windows can be used with the keyboard and have names for screen readers.

**Fixed**

- **Fixed now watches the temperatures.** If the laptop gets too hot, both fans go to 5,000 RPM for
  at least 30 seconds, and back to your speed when it is cooler. The app says so.
- If heat that lasts about five seconds or more does that for the third time within 10 minutes,
  Fixed ends and BladeControl gives the fans back to the laptop. Nothing is locked then.
- Fixed also ends at the temperatures at which Dynamic ends: the CPU at 95 °C or more for 10 readings
  in a row, about five seconds, or the GPU temperatures in the table below. The laptop takes the fans
  back and nothing is locked. Start a new Fixed once the laptop is cool enough.
- Readings that stay missing, or other software that takes the fans, end Fixed the way they end
  Dynamic, and normally lock fan control.
- Fixed is refused, with the reason, when the laptop is already too warm, when the temperatures
  cannot be read, or when the limits of the graphics card are not known. **Without PawnIO there is
  no Fixed any more.**

**Performance**

- You can change the performance mode and the Custom levels in the app while Dynamic runs.
- **While Dynamic runs or Fixed is on, a change is refused when the laptop is too warm for it**:
  with the CPU at 90 °C or more or the GPU at 75 °C or more, for every mode and level, and also when
  the temperatures cannot be read. Nothing is changed, and Dynamic or Fixed goes on. The app says
  what is too warm and from when it works again. In a game that can be most of the time: pause the
  game, or stop Dynamic (for Fixed, choose Firmware), change, and start again once the laptop is
  cooler.
- After a change in BladeControl to Balanced, or to Custom with GPU Medium or High, the higher
  temperature limits of the GPU count the first time the GPU reports them. That is normally right
  after the change, no longer 5 to 15 seconds later.
- A hot CPU or GPU no longer keeps the lower limits in force when the higher ones have been reported
  twice.
- Dynamic and Fixed notice when another program changes the GPU level inside Custom from or to Low,
  and use the limits of the new level.
- In Silent and Custom, Dynamic and Fixed start only while the GPU is below 75 °C, in Balanced
  normally below 80 °C.
- Custom accepts every level it lists: CPU Low, Medium, High and Boost, GPU Low, Medium and High. All
  of them were set on one real laptop and their GPU limits were read, with a cool GPU and Dynamic off.
  A test version ran Dynamic there for about 30 seconds each at CPU Medium with GPU Low, CPU Low with
  GPU Medium, and CPU High with GPU High. **Not tried on a laptop: Dynamic at the other pairs with
  CPU High or Boost or GPU Medium or High, and any pair with one of these levels under load.**
- `runtime perf custom` sets the levels from the command line, and `runtime perf` says what the
  laptop is on afterwards. `thermal run` keeps trying for up to 30 seconds when the service is busy.
  `runtime status` shows whether the temperatures are watched for Fixed.

**Handing the fans back**

- **One hot moment of the processor no longer ends Dynamic, and it no longer locks fan control.** In
  version 0.1.7 one reading of 100 °C was enough, or three in a row of 95 °C or more. Now it takes 10
  readings in a row of 95 °C or more, about five seconds. Dynamic still locks fan control then, Fixed
  does not. The new rule was not tried on a real laptop yet, see *How this was tested*.
- If a handover to the laptop was not confirmed, every new Stop tries once more.
- Firmware can be applied when only one fan is still in Manual, while Dynamic is off and there is no
  fault and no lock. After a fault that Stop can end, press Stop first.
- Firmware ends Fixed once both fans were read in Auto, also when BladeControl cannot set the mode
  from before again.
- After an emergency, fan control stays locked until Windows restarts, also when the BladeControl
  service starts anew or is updated before that. Version 0.1.7 and older did not save this lock. If
  one of them reported an emergency, restart Windows before you update.
- A fault that Stop can end is not called locked. The app says which button to press: Stop Dynamic, or
  Stop Fixed after a fault that Fixed left behind.
- A sleep while Dynamic or Fixed is on normally does not lock fan control, but it may be off
  afterwards. If the laptop is slow to answer after waking, BladeControl tries for about 15 seconds
  by itself to give the fans back. A sleep in the middle of ending Fixed no longer leaves a fault
  that Stop cannot end.
- A change of the mode or a level made with a key or by other software normally no longer locks fan
  control. It can still end Dynamic or Fixed on a warm laptop, see below.

**The download**

- `SHA256SUMS.txt` can be checked with `sha256sum -c` as it is. If you downloaded only one file, use
  `sha256sum --ignore-missing -c SHA256SUMS.txt`.

**Licence**

- The licence now permits shipping BladeControl together with six of Microsoft's .NET files. By
  installing or using a packaged build you agree to Microsoft's terms for those six files.
  [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md) names them and their terms.

## Known problems

**Changing the mode with a key or with other software can end Dynamic or Fixed on a warm laptop.**
BladeControl cannot refuse such a change. It then tries to hand the fans to the laptop, and once the
laptop has them, both windows say why. Nothing is locked: start Dynamic or Fixed again once the
laptop is cool enough. If the laptop does not confirm that it has the fans, BladeControl shows a
fault, and every Stop tries again. It happens, for example:

- with the CPU at 90 °C or more, or the GPU at 80 °C or more;
- when going from Balanced to Silent, or to Custom with GPU Low, with the GPU already at 79 °C, or
  at 77 °C for three readings;
- when going from Silent, or from Custom with GPU Low, to Balanced, and the GPU warms up like that
  within the next seconds.

The laptop can then be back in the mode from before the change; the event list names the mode.

Fan control is still locked until you restart Windows if Dynamic ends at real heat (the CPU at 95 °C
or more for 10 readings in a row, or the GPU at 89 °C or more). It is also locked, with Dynamic and
with Fixed, if something else fails at the same time, such as a sensor or the connection to the
laptop.

To avoid the interruption, change the mode in BladeControl, or stop Dynamic or Fixed first.

**A change made in BladeControl can still end Dynamic or Fixed and lock fan control**, for example:

- when the GPU does not report limits that BladeControl knows, three times in a row. Once is not
  enough while one of them is on, but it is enough to refuse a start. That was seen once, in a build
  before the final 0.1.7, on a cool laptop; the next try worked;
- when the GPU gets warm right after a change to more power and still reports the lower limits of the
  old mode. This locks fan control only with Dynamic. On a cool laptop with Dynamic off the GPU
  reported the new ones within 0.2 seconds.

**After a sleep Dynamic or Fixed may be off.** If the sleep cut a temperature reading or a command
in two, it ends and nothing is locked. Start it again. If the laptop does not answer right after
waking, BladeControl tries for about 15 seconds by itself to give the fans back. The app says so in
yellow and normally shows a fault only after that; if the sleep cut a command, the fault can be there
at once. If these tries fail, the fans may stay at their last speed, and BladeControl does not
react to heat until a Stop has worked. In Dynamic, real heat normally still locks: the CPU at 95 °C or
more for 10 readings in a row, or the GPU at its limit; the exception is a change of the mode with a
key or other software, see above. None of this was tried across a real sleep.

**A low Fixed speed can end by heat.** Heat raises both fans to 5,000 RPM first, but the fans need
time to get there, and a sudden load can heat a chip faster than any fan speeds up. BladeControl does
not measure how fast the fans really turn. Nothing is locked when Fixed ends that way, but you have to
choose it again. Right after Fixed is chosen in Custom with GPU Medium or High, the lowest GPU limits
count, normally for about five seconds. So choose Fixed before a game starts, not in the middle of
it.

**A Fixed speed can go to 5,000 RPM often in a game.** In Silent, and in Custom with the GPU on Low,
a Fixed speed goes to 5,000 RPM from GPU 72 °C and comes back only when the GPU is at 69 °C or less
and the CPU is cool too. In a game it may stay at 5,000 RPM most of the time.

**This version still contains .NET 8, which Microsoft stopped supporting on 10 November 2026.**
BladeControl brings its own copy, 8.0.34, the last one there is. Faults that Microsoft finds in .NET
after that day are not repaired in it, and updating .NET on your computer does not change it.
BladeControl itself never goes online. A later version is planned with .NET 10.

After an emergency, restart Windows, and choose Restart, not Shut down. Pressing Stop, closing the
app or restarting the service does not open the lock. There is one exception: if the lock could not be
saved or read, a new start of the service may be open. The event list in Diagnostics says so. After a
restart of Windows the app may say "Connecting to the BladeControl service." for up to about four
minutes. That is no fault.

## How this was tested

The changes are covered by automated tests on Windows machines at GitHub, against a simulated laptop.
Pictures of both windows were made there with sample data. **None of that shows how a real Blade
behaves.**

On one real Razer Blade 16, earlier versions and three test versions of this one were tried for some
minutes each, with a GPU at 60 °C or less whenever Dynamic ran or Fixed was on:

- From the command line, every mode and level was set and read back with its GPU limits, and Dynamic
  kept running through changes from Balanced to Silent and, in 0.1.7, back.
- From the new small panel, the first test version ran Dynamic for 11 minutes, with a change from
  Balanced to Silent on the way (at most about 75 °C CPU and 41 °C GPU). It also ran Dynamic for about
  30 seconds each at CPU Medium with GPU Low, CPU Low with GPU Medium, and CPU High with GPU High (at
  most about 71 °C CPU and 39 °C GPU).
- The second test version held Fixed at 3,500 RPM for about 5 minutes while it watched the
  temperatures. Heat never raised the fans (at most about 60 °C CPU and 35 °C GPU in the first three
  minutes).
- In the second test version, opening BladeControl again brought the open app to the front.
- The third test version ran Dynamic from the app for about 5 minutes, with a change from Balanced
  to Silent and back. Then it held Fixed at 3,500 RPM for about 4 minutes, with the same two
  changes, until Firmware ended it. Before that Fixed was set to 2,000 and to 5,000 RPM, for about
  20 seconds at a time. Heat did not raise the fans of Fixed in any of this (at most about 83 °C
  CPU, for a moment, and 57 °C GPU).
- On 27 December 2026 the same third test version showed that its rule for heat was too strict. Fixed
  was set to 2,000 RPM in Custom. After about 40 seconds one CPU reading of 93 °C raised it to 5,000
  RPM. About 20 seconds later, and three seconds after a change from Custom to Balanced, one single CPU
  reading of 100 °C ended Fixed and locked fan control. The reading before it was 70 °C. The laptop
  confirmed that it had its fans again, the small panel said what had happened, and after a restart of
  Windows nothing was locked any more. How fast the fans really turned was not measured.

**Because of that the rule for heat was changed, and the new rule was not tried on a real laptop
yet.** Now it takes 10 CPU readings in a row of 95 °C or more, and heat that ends Fixed locks nothing.
In this version the graphics card also raises a Fixed speed 3 °C earlier than in the second and third
test versions.

Not tried on a real laptop when these notes were closed:

- **The new rule for heat:** that Dynamic and Fixed go on when the CPU is very hot only for a moment,
  that they end when it stays hot, and that nothing is locked after Fixed.
- A change to or from Custom, or of a Custom level, while Dynamic runs. With Fixed on, only the one
  change named above was tried.
- What else heat does to Fixed: the way back to your speed when the laptop is cooler, an end after the
  third time within 10 minutes, and heat of the graphics card, which now raises it 3 °C earlier.
- The refusal of a change on a warm laptop, and the refusal of Fixed, for example when the laptop is
  too warm or PawnIO is missing.
- Fixed with the temperatures watched for longer than about 5 minutes, and for more than a short time at
  any other speed than 3,500 RPM or in any other mode than Balanced.
- A sleep while Dynamic or Fixed is on.
- Whether Windows tells the service about sleep at all.
- What the new windows show after a fault, when the service is lost or when heat has ended Fixed, and
  the Windows message about an emergency or a fault. In an emergency only the small panel and a part
  of the full window were seen.
- How the app of this version behaves after a real restart of Windows, for example how long it waits
  for the service.
- Using the two windows with the keyboard only.
- An update while Fixed is on.
- A mode or level changed with a key or by other software while Dynamic runs or Fixed is on.
- What BladeControl does when the laptop does not confirm that it has the fans, or when other
  software takes the fans or gives them back to the laptop.
- The lock across a new start of only the service, an update or Shut down. A restart of Windows was
  tried once, see above.
- Dynamic at the other pairs with CPU High or Boost or GPU Medium or High, and any pair with one of
  these levels under load.

The GPU limits have never been reached on one, and nobody has listened to the app with a real screen
reader yet.

These notes were closed before the finished installer was tried on the laptop. The release page says
what that try showed.

---

## What it does

- **Performance modes**: Balanced, Silent, and Custom with a level each for CPU and GPU.
- **Fan control**: the laptop's own control (Firmware), or fixed targets from 2,000 to 5,000 RPM in
  100 RPM steps, which go to 5,000 RPM while the laptop is too hot.
- **Dynamic**: sets the fans from a temperature curve every 500 ms, with safety steps for both CPU
  and GPU. The curve cannot be changed.
- **Diagnostics**: where readings come from, how the control loop keeps time, and who controls the
  fans.

## Safety model in one paragraph

Dynamic and Fixed borrow fan control from the firmware, hold it only while they can keep proving
they still have it, and try to give it back when they no longer can. Both watch the temperatures:
Dynamic follows them, and Fixed holds your speed until the laptop gets too hot. BladeControl never
modifies firmware and never disables a thermal protection. The CPU's own throttling and the GPU's
hardware slowdown and shutdown remain in force throughout. Full detail in [the safety
model](safety-model.md).

## Requirements

| | |
|---|---|
| OS | Windows 11 x64 |
| Hardware | Only the Razer Blade 16 (2023), RZ09-0483; the service accepts no other model |
| Dependency | **PawnIO**, installed separately. Not bundled. |
| Privileges | Administrator, for installing and for controlling the service |

Dynamic and Fixed need PawnIO, whose driver signature is checked before its readings are trusted.
Without it, neither of them starts; Firmware and the performance modes still work.

## Temperature steps in Dynamic and Fixed

The highest fan target is 5,000 RPM. Where Dynamic goes back to the curve, Fixed goes back to your
speed, after 30 seconds at the earliest. For the GPU, Fixed raises the fans and goes back 3 °C below
the numbers in the table; the steps that hand the fans back are the same. After such a step Dynamic
normally locks fan control until Windows restarts. After Fixed nothing is locked.

| CPU | Action |
|---|---|
| ≥ 90 °C | highest fan target, keep control |
| ≤ 85 °C, 3 readings in a row | back to the curve |
| ≥ 95 °C, 10 readings in a row (about 5 seconds) | hand the fans back to the laptop |

A single reading of 100 °C counts like one of 95 °C. The CPU slows itself down there.

The GPU steps depend on the performance mode (RTX 4090 Laptop). In Custom only the GPU level decides.
The limits behind them were read for every mode and level, on a cool GPU:

| Mode | highest fan target ≥ | back to the curve ≤, 3 readings | hand back ≥, 3 readings | hand back at once ≥ |
|---|---|---|---|---|
| Balanced, or Custom with GPU Medium or High | 87 °C | 84 °C | 89 °C | 91 °C |
| Silent, or Custom with GPU Low | 75 °C | 72 °C | 77 °C | 79 °C |

The GPU numbers come from limits the GPU reports about itself, and are accepted only when they match
values seen on the validated laptop. For any other GPU, or any other values, Dynamic and Fixed
refuse to start.

## Known behaviour worth expecting

- **While Dynamic runs or Fixed is on, a mode changed outside BladeControl is noticed within about
  five seconds, not at once.** Inside Custom, a GPU level changed there from or to Low is normally
  noticed as fast. A change of only the CPU level, or between GPU Medium and High, is not noticed.
- While Dynamic is off, the app reads the fans and the mode every ten seconds, but only with one of
  its windows open.
- After an emergency, fan control and performance changes stay locked until Windows restarts, also
  when the service starts anew. The app tells you to restart Windows. Heat that ends Fixed is no such
  emergency and locks nothing.
- While Dynamic runs or Fixed is on, and the laptop is warm, the modes and Apply are locked, with
  the reason beside them.
- After a sleep Dynamic or Fixed may be off. If nothing is locked and the laptop has the fans, the
  first line normally says that BladeControl was interrupted, and when it noticed that. The event
  list in Diagnostics also says what Windows told the service about sleep and the screen; nothing
  acts on that.
- If other software gives both fans back to the laptop while Dynamic runs or Fixed is on, Dynamic or
  Fixed ends, and fan control stays locked until the service starts anew, which restarting Windows
  does. Normally nothing is locked if that software changes the mode at the same moment, before
  BladeControl has noticed the new mode, or if BladeControl finds the fans taken within about 15
  seconds after a sleep.
- BladeControl does not read the actual fan speed. The app shows targets, and says so.
- Uninstalling keeps your settings.

## Licence

GPL-3.0-or-later, with an additional permission for six of Microsoft's .NET files. See
[LICENSE](../LICENSE) and [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md). The installer and the
portable archive both carry the full text.
