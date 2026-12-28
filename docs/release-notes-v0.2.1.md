# BladeControl v0.2.1 — release notes

The app now shows how fast the fans really turn, it has a stress test, the service can write a
record, and BladeControl uses .NET 10. It also repairs a fault of 0.2.0 in the menu of the icon by
the clock. Fan, performance and thermal control for the Razer Blade 16 (2023), as a Windows service
that owns the hardware plus a desktop app that talks to it over local IPC.

**Read [known limitations](known-limitations.md) before installing.** The short version: this works
on exactly one laptop model, Dynamic and Fixed refuse to start with a graphics card they cannot
verify, and what is new was tried on one laptop only, mostly in short sessions, and some of it not
on a laptop at all.

---

## What changes for you

The [changelog](../CHANGELOG.md) has the full list.

**The real fan speed**

- Both windows show how fast each fan really turns, in RPM. While Dynamic or Fixed is on, the speed
  that was asked for stands small below it.
- The number is only shown. Nothing in the cooling depends on it: if a fan does not follow,
  BladeControl does not notice.
- It was normally about 5 or 6 seconds old while Dynamic or Fixed was on. A number older than 15
  seconds is not shown; then there is a dash. Diagnostics says why. While other programs use most of
  the processor, the number can be missing for more than a minute.
- On a cool laptop the fans can really stand still in Balanced. 0 is then the right number.
- No other instrument has checked the number. [More about
  it](known-limitations.md#the-real-fan-speed-is-only-shown).

**The stress test**

- In the full window, **Stress test** puts load on the processor for 2, 5 or 10 minutes, so that you
  can see how warm it gets and hear what the fans do. It makes heat on purpose.
- It begins only when you press **Start test**, and needs the charger and the running service. It
  does not start with the CPU at 80 °C or more or the GPU at 70 °C or more; with Fixed on, the GPU
  limit can be 67 °C. A test on the processor does not start with the CPU on Boost.
- The load grows step by step. From a CPU temperature of 85 °C it grows no more, from 88 °C it goes
  down, and one reading of 93 °C ends the test. The GPU has limits of its own, which follow the
  performance mode.
- **Stop test** is in both windows. The test also ends when the time is over, when temperatures are
  missing or late, on battery, on a sleep, when Windows is locked, when you change the mode or the
  kind of cooling, when no BladeControl window is on the screen, and when the app is closed or
  crashes.
- It changes no fan speed and no mode. It can still bring Dynamic or Fixed to their heat limits, and
  in Dynamic lasting heat locks fan control as always.
- A test that goes well does not show that the heat protection works, or that the cooling is enough
  for every program.
- **There is no load on the graphics card in this version.** On one laptop it also heated the CPU to
  88 °C again and again. It needs stricter limits first.

**The record**

- The service can write down what it does, as plain text: readings, commands to the laptop,
  decisions and trouble. It is meant for finding out later what happened. It is off until you tick
  **Write a record to disk** in the full window, under Settings, RECORD.
- It is in `C:\ProgramData\BladeControl` and never takes more than 50 MB. Every user of the PC can
  read it. An uninstall leaves it there.
- **Save the record** puts the last trouble and the last ten minutes into one file. Read it before
  you share it. [What the record holds](runtime-core-v1.md#the-record).

**Repaired**

- **A press on "Stop Dynamic Cooling" in the menu of the icon by the clock can no longer start
  Dynamic.** Version 0.2.0 has this fault: if Dynamic ends by itself while that menu is open, the
  entry turns from "Stop" into "Start", and the press starts Dynamic again. It was found in the
  code; nobody has seen it happen, and the repair was not tried on a laptop.
- An odd answer of the laptop, or one that belongs to another program's question, is now asked for
  again in more places, see *Known problems*. Tested with a simulated laptop only.
- The app no longer shows a wrong mode for about ten seconds after such an answer, and the tick at
  the performance mode no longer goes away for a moment after a change. Tested with a simulated
  laptop only.

**Smaller things**

- Beside **Apply Fixed** the app says that the fans need time. In Custom, below 3,800 RPM, it also
  says that the fans may stay near 3,800 RPM and that Firmware can be quieter.
- When a write to the fans fails and that ends Dynamic or Fixed, the reason now says what went
  wrong.
- `runtime status --verbose` shows the real fan speed too, and the command `stress cpu` runs the
  stress test from the command line, for 1 to 15 minutes.

**.NET 10**

- BladeControl now brings its own copy of .NET 10. Version 0.2.0 has .NET 8, which Microsoft stopped
  supporting on 10 November 2026. You have nothing to install. Updating .NET on your computer does
  not change BladeControl's copy; only a newer version of BladeControl does.

The temperatures at which BladeControl raises the fans or hands them back are the same as in 0.2.0.

## Known problems

**Changing the mode with a key or with other software can end Dynamic or Fixed on a warm laptop.
This is as in 0.2.0.** BladeControl cannot refuse such a change. It then tries to hand the fans to
the laptop, and both windows say why. Normally nothing is locked: start Dynamic or Fixed again once
the laptop is cool enough. Fan control is still locked until you restart Windows if Dynamic ends at
real heat, or if something else fails at the same time, such as a sensor. To avoid this, change the
mode in BladeControl, or stop Dynamic or Fixed first.

**A change made in BladeControl can still end Dynamic or Fixed and lock fan control. This is as in
0.2.0 too.** It happens, for example, when the GPU does not report limits that BladeControl knows,
three times in a row. At a start this only means that Dynamic or Fixed is refused. On 27 December
2026 version 0.2.0 refused a start of Fixed for that reason, on a cool laptop; the next try worked.

**An odd answer of the laptop ends Dynamic or Fixed less often than in 0.2.0, but it still can.**

- The laptop sometimes answers a question without values. 0.2.0 asked once more only in the regular
  check and around a fan write. Now BladeControl also does so at a start, at a change of the mode
  and when the fans are given back, if it last knew something else there.
- If an answer belongs to another program's question, BladeControl asks up to two more times. 0.2.0
  did not ask again.
- An order is still sent only once. If such an answer comes to an order for the fans, Dynamic or
  Fixed ends, and that normally locks fan control until you restart Windows. The same goes if the
  repeated question fails in the regular check.
- One rare case stays: if three answers without values come in one and the same check, BladeControl
  can take it that the laptop already has its fans. They can then stay at their last speed, and
  nothing reacts to heat until you choose Firmware or, if BladeControl shows a fault, restart
  Windows. The processor and the graphics card still slow themselves down when they get too hot.

All of this was tested with a simulated laptop only.

**After a sleep Dynamic or Fixed may be off.** Normally nothing is locked then, and you can start it
again. If the laptop does not answer right after waking, BladeControl tries for about 15 seconds by
itself to give the fans back. If that fails, the fans may stay at their last speed, and BladeControl
does not react to heat until a Stop has worked. All of this was tested with a simulated laptop only.
On a real one Dynamic was on during two short standbys, the longer one 3 minutes 20 seconds and on
battery: BladeControl was not paused, and the fans went on turning, which uses the battery. If you
do not want that, stop Dynamic before the laptop sleeps, or choose Firmware if Fixed is on.

**After a short hot moment Dynamic can stay loud for hours. This is as in 0.2.0.** Each step down of
100 RPM needs another 3 °C of cooling. On one laptop a single CPU reading of 96 °C raised the fans
to 5,000 RPM; more than two and a half hours later, at about 46 °C, Dynamic still asked for 4,200
RPM, where its curve asks for 3,000. The fans are then louder than needed, never too slow. Pressing
Stop and then starting Dynamic again starts it from the beginning.

**One reading of the temperatures that takes more than 2 seconds ends Dynamic or Fixed. This is as
in 0.2.0.** It normally locks fan control until you restart Windows. That was never seen: the
slowest reading took about 1.2 seconds. A very busy laptop makes readings slower.

**The CPU can stay at 95 °C or more for longer than five seconds, even when little of it is in
use.** On one laptop, in Balanced and with the laptop in control of its fans, that happened 29 times
in one evening, mostly with less than 20 % of the processor in use, once for about half a minute.
The temperature was read only about every 1.7 seconds there, so it may have been lower in between.
Dynamic ends when ten readings in a row, about five seconds, are at 95 °C or more, and then fan
control is locked until you restart Windows. Fixed ends too, but locks nothing. Dynamic asks for
full fans from 90 °C on; whether that is enough in such moments was not tried. The rule is as in
0.2.0.

**The fans speed up slowly, so a low Fixed speed can end by heat.** In Balanced they gained roughly
35 to 55 RPM a second; from 2,000 to 5,000 RPM can take more than a minute. Heat asks for 5,000 RPM
at once, but that hardly helps against a sudden load. Nothing is locked when Fixed ends that way. In
Dynamic the fans are just as slow, and there CPU readings of 95 °C or more that last about five
seconds lock fan control.

**In Custom a low Fixed speed is not quieter.** With CPU Medium and GPU Low, the fans stayed near
3,800 RPM when 2,000 to 3,500 was chosen, and also when Dynamic asked for 3,100.

**Two clicks on Stop in the small panel did nothing once.** That was on 27 December 2026, with a
test version, while Dynamic ran. The clicks were made by a program, not by hand, and the service got
no order. Stop in the full window worked. The cause was not found; in an automated test none of 500
clicks was lost. On 28 December one such click worked, with a newer test version. Shortly before,
Dynamic was thought to be stopped there, but it ran on, and no order had reached the service;
whether the button was hit is not known. After Stop, wait a few seconds and read the first line. If
it still says "Dynamic controls the fans.", use Stop in the full window. Closing the small panel
does not stop Dynamic.

**If the stress test says in red that it cannot confirm that the load is gone,** save your work and
restart Windows.

After an emergency, restart Windows, and choose Restart, not Shut down. After that the app may say
"Connecting to the BladeControl service." for up to about four minutes. That is no fault.

## How this was tested

**Test versions of 0.2.1 were tried on one real Razer Blade 16 (RZ09-0483) from 27 to 29 December
2026,** mostly in short sessions, and mostly on a laptop that was cool at the start. Except where it
says otherwise, this was the last one, with .NET 10.

- **Installing.** An earlier test version with .NET 8 went over 0.2.0, and the last one went over
  that. Windows asked for no restart. The update straight from 0.2.0 to .NET 10 was tried only on
  GitHub's machines. They have no Razer hardware, so the real service cannot run there.
- **Fixed** at 3,500 RPM for about a minute and a half, and **Dynamic** for about five minutes, both
  in Balanced with a change to Silent and back. The CPU was at most 63 °C and the GPU at most 49 °C.
  The laptop had its fans back each time. About one second later both fans were at about 3,400 RPM;
  Dynamic had last asked for 3,200. The orders came from a script.
- **Dynamic for 2 hours and 41 minutes in one piece,** started from the app, without load. The CPU
  was at about 46 °C, with one single reading of 96 °C. Once it ran a little more than half a second
  late, and it caught up. The laptop had its fans back afterwards. The fans stayed louder than
  needed, see *Known problems*.
- **Dynamic for 38 minutes, at first on a busy laptop.** In the first seven minutes the CPU was
  mostly at about 70 to 75 °C, with nine readings of 90 °C or more, never more than two in a row,
  the highest 97 °C; later it was at about 45 to 50 °C. The GPU was at 61 °C at most. The control
  ran up to 2 seconds late, but it caught up and left out no reading. It was half a second or more
  late nearly only in those seven minutes. It did not end and locked nothing.
- **Two sleeps with the laptop in control of its fans,** of about 45 seconds and about 17 minutes.
  The service went on by itself, gave the laptop no order, and showed a new fan speed about 25
  seconds after waking.
- **The real fan speed** was there each of the 120 times that a script looked, in four minutes of
  Dynamic from the app, with the earlier test version.
- **The stress test with load on the processor, in Balanced, with the laptop in control of the
  fans.** From the app it ran the whole 2 minutes three times. The CPU was at about 75 °C at full
  strength, at most 79 °C in single readings. With the earlier test version the command line held
  full strength for a little over two minutes in one run; in another, load ran for almost four
  minutes, but its strength was not recorded. Our own test script ended both too early, because of
  faults in the script. The GPU was at most 64 °C. Load on the graphics card was tried once, on 29
  December, and is switched off in this version.
- **The stress test with Fixed at 5,000 RPM,** on the processor, in Balanced: load for 84 seconds,
  the last 16 of them at full strength. The CPU was at about 54 °C, at most 65 °C in single
  readings. A new speed for Fixed, 4,500 RPM, did not end the test. A change to Silent ended it: the
  load was gone within 0.1 seconds, and Fixed went on.
- **Ends of the stress test** that worked with load on: the time was over, Stop test in the small
  panel, both windows closed, Windows locked, the charger pulled out, and the app ended by force.
  After the app was ended by force at full strength, the load was gone in less than 0.2 seconds.
  Freezing the app and Exit ended the test too, but before the load had begun. With the earlier test
  version, the command line program that had started the test was frozen at 10 % strength: the load
  was gone after 2.8 seconds.
- **The record**, with the earlier test version: it grew by about 1.5 MB an hour while Dynamic or
  Fixed was on. With the last one it was on for more than six hours and took about 5 MB, and **Save
  the record** made a file with the last ten minutes.
- **A restart of Windows.** On 29 December 2026 Windows was restarted with the record on and the
  laptop in control of its fans. The old file went on until the service ended, and a new one began
  by itself. The service was ready about two and a half minutes after Windows had started; until
  then the app cannot reach it. No fault was reported. Afterwards the laptop was in Custom, although
  Balanced had been on: the service found it so at its first question and had not changed it. Look
  at the mode after a restart.

The changes are covered by automated tests on Windows machines at GitHub, against a simulated
laptop. **That does not show how a real Blade behaves.**

**Not tried on a real laptop with 0.2.1:**

- Fixed for longer than about three minutes in one piece, and Dynamic or Fixed on a laptop that
  stays hot.
- A longer sleep with Dynamic on, one that pauses BladeControl, and any sleep with Fixed on.
- A restart of Windows with Dynamic or Fixed on, and a crash or an emergency while the record is on.
- The stress test with Dynamic on, with a Fixed slower than 4,500 RPM, in Silent or in Custom, for 5
  or 10 whole minutes at full strength, a test that ends by heat, by a sleep, by missing
  temperatures or by a change of the cooling, and a frozen app or Exit while there is load.
- Dynamic and Fixed on .NET 10 in Custom.
- An update straight from 0.2.0 or from 0.1.7, and a first install.
- The repaired entry in the menu of the icon by the clock.

**Not tried with any version:** that lasting heat ends Dynamic or Fixed under the rule that came
with 0.2.0, heat of the graphics card at its limits, a mode changed with a key or other software
while Dynamic or Fixed is on, and other software that takes the fans. The [known
limitations](known-limitations.md) have the full list.

These notes were closed before the finished installer was tried on the laptop. The release page says
what that try showed.

---

## What it does

- **Performance modes**: Balanced, Silent, and Custom with a level each for CPU and GPU.
- **Fan control**: the laptop's own control (Firmware), or fixed targets from 2,000 to 5,000 RPM in
  100 RPM steps, which go to 5,000 RPM while the laptop is too hot.
- **Dynamic**: sets the fans from a temperature curve every 500 ms, with safety steps for both CPU
  and GPU. The curve cannot be changed.
- **Stress test**: puts load on the processor for a few minutes and ends by itself.
- **Diagnostics**: where readings come from, how the control loop keeps time, and who controls the
  fans.

## Safety model in one paragraph

Dynamic and Fixed borrow fan control from the firmware, hold it only while they can keep proving
they still have it, and try to give it back when they no longer can. Both watch the temperatures:
Dynamic follows them, and Fixed holds your speed until the laptop gets too hot. BladeControl never
modifies firmware and never disables a thermal protection. The CPU's own throttling and the GPU's
hardware slowdown and shutdown remain in force throughout. Full detail in [the safety
model](safety-model.md); the temperatures of each step are in tables in [the notes of
0.2.0](release-notes-v0.2.0.md#temperature-steps-in-dynamic-and-fixed) and have not changed.

## Requirements

| | |
|---|---|
| OS | Windows 11 x64 |
| Hardware | Only the Razer Blade 16 (2023), RZ09-0483; the service accepts no other model |
| Dependency | **PawnIO**, installed separately. Not bundled. |
| Privileges | Administrator, for installing and for controlling the service |

Dynamic and Fixed need PawnIO, whose driver signature is checked before its readings are trusted.
Without it, neither of them starts; Firmware and the performance modes still work. The stress test
needs both temperatures, so it does not start without PawnIO either.

## Licence

GPL-3.0-or-later, with an additional permission for six of Microsoft's .NET files. By installing or
using a packaged build you agree to Microsoft's terms for those six files. See [LICENSE](../LICENSE)
and [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md). The installer and the portable archive both
carry the full text.
