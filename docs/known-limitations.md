# Known limitations

Stated plainly, because a limitation you find in the code is worse than one you were told.

What this page says about tries on a real laptop is as of 29 December 2026, before the finished installer
of 0.2.1 was tried there. The release page of 0.2.1 says what that try showed. The newest build before that
try is a test version of 0.2.1, build `91ee59e47302`. One session of Dynamic lasted 2 hours and 41 minutes
there, and another 38 minutes; everything else was short. Most of the tries were made with earlier versions.

---

## Hardware scope

Everything in this project is validated on exactly **one** machine:

| | |
|---|---|
| Model | Razer Blade 16, RZ09-0483 |
| CPU | Intel Core i9-13950HX |
| GPU | NVIDIA GeForce RTX 4090 Laptop GPU |
| GPU driver | 610.88 |
| Motherboard ID | SO690 |

**BladeControl works only on the Razer Blade 16 (2023), RZ09-0483; the service accepts no other
model.** It looks for that model's controller (USB 1532:029F) when it starts, and ends if it does not
find it. No claim is made about any other GPU or any other firmware revision.

The GPU thermal thresholds are gated on a validated signature — an exact GPU identity paired
with the exact limits it was observed to produce. A GPU that is not on that list gets no
thresholds, and Dynamic and Fixed refuse to start rather than guessing. That refusal is the
designed behaviour with an unvalidated GPU, not a defect.

The Razer write families used are the ones already validated on this machine. Nothing probes or
fuzzes undocumented commands.

---

## The real fan speed is only shown

The service reads how fast both fans really turn with the Razer command `0x0D88`. It is a question only
and changes nothing on the laptop. The laptop answers in steps of 100 RPM. **The number is only shown.
Nothing in the cooling depends on it:** no fan speed, no warning, no lock.

**When it is read**

- While Dynamic or Fixed is on, one fan about every 2 seconds, and only when the control has time left.
- Otherwise both fans, right after the app or the command line has asked for the performance mode. An open
  window does that about every ten seconds, and a running stress test about every five. With the app closed
  and no command running nobody asks.
- Not in an emergency, a fault, a start or a stop.
- After an answer that took more than 60 milliseconds, or three failed ones in a row, the service does not
  ask for 30 seconds.

**How old it can be.** On one laptop, with Dynamic or Fixed on, the number was normally about 5 or 6 seconds
old. While other programs used most of the processor, it was up to 79 seconds old. The app shows none that
is older than 15 seconds; up to then Diagnostics says how old it is. `runtime status --verbose` shows older
ones too, with their age.

**When a dash stands there.** Then the app has no number younger than 15 seconds: right after the start,
after a sleep, in an emergency or a fault, when the laptop gave no usable answer, or when the laptop is so
busy that the control has no time left to ask. One answer of "both fans stand still" does not count either;
it takes two in a row. On a cool laptop the fans can really stand still in Balanced, and 0 is then the right
number.

**What was measured,** on one cool laptop, on 27 December 2026:

- In Balanced, the fans were at 4,900 RPM after 75 seconds of Fixed at 5,000, and at 1,900 RPM after two
  minutes of Fixed at 2,000.
- In Balanced, the fans gained and lost roughly 35 to 55 RPM a second. From standing still to 3,300 RPM took
  about 65 seconds.

**What is not known**

- Whether the number is right: no other instrument has measured the fans.
- Which of the two is the left fan and which the right one.
- How the fans follow on a hot laptop.
- What the app shows in the first seconds after a sleep. After two sleeps the service had a new number about
  25 seconds after waking. That an old one is dropped until then was tested with a simulated laptop only.

`0x0D81`, which BladeControl also reads, returns the **commanded target echoed back**. It is not a
tachometer, and the product does not present it as one — it is labelled *firmware-reported fan state*
everywhere it appears. Presenting it as the real speed was specifically rejected: it equals the commanded
target by construction, so it would agree with itself whatever the fans were physically doing, including not
spinning at all.

These four sources were examined on the same laptop, and none of them gives the real speed:

| Source | Result |
|---|---|
| LibreHardwareMonitor Fan / Control / Flow sensors | zero sensors, elevated and non-elevated |
| NVML / `nvidia-smi` `fan.speed` | `[N/A]` — the GPU fan is EC-controlled, not driver-controlled |
| WMI `Win32_Fan` | two cooling devices present, speed fields empty |
| Razer HID `0x0D81` | the commanded target |

---

## Scheduler: write cycles exceed the control period

Measured on the reference machine over a live session, 500 ms requested period:

| | latest | p95 | p99 | max |
|---|---|---|---|---|
| Telemetry acquisition | 374.4 | 389.8 | 398.9 | 400.5 ms |
| Actuator (8-exchange write) | 0.0 | 243.5 | 244.5 | 244.9 ms |
| Whole cycle | 374.5 | 621.4 | 624.2 | 625.5 ms |

Maximum lateness 136.4 ms, **zero** whole periods lost, 10 slow cycles in 128.

The arithmetic is the limitation: acquisition alone consumes roughly 390 ms of the 500 ms
period, so **any cycle that also writes a fan target overruns**, by roughly 125 ms. Reducing the
write from sixteen HID exchanges to eight halved that cost — it did not eliminate it, because
about 30 ms per HID exchange times eight is still ~244 ms and eight is already the minimum that
can be verified.

Consequences, measured rather than assumed:

- The schedule self-corrects. Deadlines advance absolutely, and a late loop runs its cycles without a
  pause until it catches up. A question from the app or the command line that waits meanwhile gets its
  turn between two of them; that turn was tested with a simulated laptop only. No period was skipped
  in the session above.
- **A loop more than two seconds behind does not catch up.** It drops the missed deadlines, counts
  them as skipped, and runs its next cycle one period later. This is meant for sleep, where the
  loop used to replay every missed cycle on waking. Slow cycles, and questions answered between them,
  that add up to more than two seconds are treated the same way, so a few skipped deadlines do not
  prove a sleep. Tested against a simulated clock only. What was seen of real sleeps is
  [below](#bladecontrol-does-nothing-before-a-sleep).
- **Dynamic or Fixed may be off after a sleep.** If the sleep cut a reading or a command in two, it
  ends and nothing is locked, unless Dynamic was on and the laptop is too hot and stays so. If the
  laptop does not answer at that moment, BladeControl tries for about 15 seconds by itself to give the
  fans back. During these tries it may write over a fan mode that other software has set, and it puts
  back the performance mode from before, over a change made in those seconds. Tries that have run out
  do not begin again after a later sleep. The fans may then stay at their last speed, and BladeControl
  does not react to heat until a Stop has worked or the service has started anew: press Stop, and if
  that does not help, restart the service. A driver that hangs across the sleep while BladeControl
  itself runs on still locks. Tested with a simulated laptop only.
- **Worst-case detection delay for a newly critical temperature is roughly one control period plus one cycle
  execution.** With the numbers above that is about 1.1 s, and it can be longer: in later sessions on the
  same laptop one reading alone took up to 1.2 seconds, and two readings lay up to 1.5 s apart, around a
  mode change while Dynamic ran. For the steps that need several readings in a row this is comfortable:
  three for the GPU, and ten of 95 °C or more for the CPU, which is about five seconds. No single CPU
  reading is an emergency any more; the CPU slows itself down at 100 °C. Apart from a change of the mode or
  a level made outside BladeControl, only one step hands the fans back because of the heat in a single
  reading: the GPU's own hardware-shutdown-minus-one-degree point, which is 79 °C in Silent and in Custom
  with the GPU on Low, and 91 °C in Balanced and in Custom with the GPU on Medium or High (see
  [mode-dependent GPU limits](#thermal-control-runs-in-the-mode-you-chose-and-follows-it) below). There it
  can mean more than a second of delay against 1 °C of margin below the hardware shutdown point, in
  whichever mode the session is running. A single reading that takes more than 2 seconds also ends Dynamic
  or Fixed, see below.
- **A question to the service can delay the next reading**, of Dynamic or of a watched Fixed, by as
  long as its answer takes. The service answers one at a time, so a reading that is due waits for
  one at most. Since a waiting question no longer has to let a late loop catch up first, this can
  happen before every cycle. What needs several hot readings can then come later by as many
  questions, one before each reading: up to three for the GPU and up to ten for the CPU. What needs
  one reading can come later by one question. If the loop falls more than two seconds behind this way,
  one more period is added. A reading does not get older by waiting: it is taken after the answer. The
  turn between two cycles was tested with a simulated laptop only, and the added delays are worked out
  from the code, not measured on a laptop.
- The GPU's own slowdown and shutdown (77 °C and 80 °C, or 89 °C and 92 °C where the higher limits
  apply) remain in force throughout and are not BladeControl's to defeat. They are the backstop; the ladder above is the first line, not the
  only one.

**This is accepted for v0.2.1 and documented rather than fixed.** What follows is the
distribution data this paragraph used to promise and could not deliver: the per-provider split
was measured inside the Windows session from the start and discarded every cycle, so only the
aggregate was ever visible. It is now recorded and surfaced. Over 86 consecutive control cycles
of a live session on the reference machine:

| | latest | p95 | p99 | max |
|---|---|---|---|---|
| Telemetry acquisition | 375.7 | 385.7 | 407.1 | 407.1 ms |
| **of which the CPU read** | **375.6** | **385.6** | **407.1** | **407.1 ms** |
| **of which the GPU read** | **0.1** | **0.1** | **0.2** | **0.2 ms** |
| Actuator | 0.0 | 0.4 | 239.5 | 239.5 ms |

**Acquisition is the CPU read, essentially in full.** NVML answers in a fifth of a millisecond;
LibreHardwareMonitor's CPU update takes three thousand times longer. It costs that because
`IHardware.Update()` is the finest granularity its API offers — it sweeps every sensor on a
24-core part through ring-0 MSR reads — and BladeControl needs one value out of that sweep, the
package temperature. There is no per-sensor update to ask for, and the cheaper routes to a CPU
temperature were rejected earlier as not authoritative.

**And the remedy this paragraph proposed does not do what it implies.** Separating acquisition
from actuation would end the overruns — a write cycle would cost 239 ms against a 500 ms period
instead of 646 ms — but it does not shorten the worst case that matters. Arithmetic from the
numbers above:

| | worst-case detection to action |
|---|---|
| Today: wait a period, acquire, write | 500 + 407 + 239 = **1146 ms** |
| Threaded: sample already up to one acquisition old, wait a period, write | 407 + 500 + 239 = **1146 ms** |

The same, because the cost is dominated by the control period and the eight-exchange write, not
by the coupling. Threading is what would *permit* a shorter control period, which is where an
actual improvement would come from; on its own it buys schedule regularity and nothing for
latency. Note also that these two paths are independent devices — acquisition is
LibreHardwareMonitor and NVML, actuation and the watchdog are Razer HID — so the
sole-HID-ownership concern this paragraph raised does not apply between them.

**The floor.** Even a perfect scheduler cannot detect and act faster than one sample age plus
one write: 407 + 239 ≈ **650 ms** on this hardware. Going below it means a cheaper authoritative
CPU temperature or fewer than eight HID exchanges per write, and eight is already the minimum
that can be verified.

Telemetry acquisition is **variable, not constant**: observed between roughly 160 ms and 1.2 seconds across
sessions on the same machine. The sums above use 407 ms, so they are not an upper limit: with 1.2 seconds
the first one is about 1.9 s. In one earlier reading of 909 ms more than half of the time went to the GPU
read, not to the CPU read as in the table above. Any future redesign should rest on a distribution, not on a
single snapshot.

**On a busy laptop, and in Windows' standby, reading the temperatures can take longer.** With other programs
using most of the processor the slowest reading took 0.88 seconds, on a calm laptop with Windows locked 0.84
seconds, and in standby just under one second. On average BladeControl still looked at the temperatures
twice a second, but less evenly: in standby up to 1.1 seconds lay between two readings. The real fan speed
can be missing for more than a minute. A single reading of more than 2 seconds ends Dynamic or Fixed and
normally locks fan control until Windows restarts. If BladeControl itself was paused at that time, by a
sleep or a very busy laptop, it normally locks nothing. A reading that slow was never seen.

---

## BladeControl does nothing before a sleep

The service does not hand the fans back before the laptop sleeps. BladeControl's last command is then the
speed that was set, or 5,000 RPM if heat held the fans up. Whether the laptop keeps to it during a longer
sleep is not known; it may take the fans itself. If the sleep pauses BladeControl, it only notices that
afterwards. A reading or a command that the sleep cut then ends Dynamic or Fixed without a lock; *Dynamic or
Fixed may be off after a sleep* above says what can go wrong. In Dynamic, real heat after waking (the CPU at
95 °C or more for 10 readings in a row, or the GPU at its limit) normally still locks fan control until
Windows restarts; in Fixed it does not. The exception is under *A change of the mode or a level made outside
BladeControl* below. If you want to be sure who controls the fans during a sleep, stop Dynamic or Fixed
first, for example before closing the lid.

**What was seen.** With the laptop in control of its fans, BladeControl was observed on one laptop across
two real sleeps, of about 45 seconds and about 17 minutes. The service went on by itself, gave the laptop no
order, and showed a new fan speed about 25 seconds after waking. With Dynamic on, Windows went into standby
twice by chance, for 3 minutes 20 seconds, on battery, and for 28 seconds. BladeControl was not paused in
it: Dynamic read the temperatures at least every 1.1 seconds and kept control of the fans, so they went on
turning in standby. **A longer sleep with Dynamic on, one that pauses BladeControl, and any sleep with Fixed
on were not tried.** That was tested with a simulated laptop only.

The event list writes down what Windows tells the service about sleep and the screen, and when the service
did not run for two seconds or more. Nothing acts on these lines. The routine lines of Dynamic and Fixed do
not push them out, but [the list has limits](#diagnostics). In the two sleeps and two standbys above,
Windows told the service nothing about the sleep itself, only about the screen and, around the first
standby, about the charger. The event list leaves out messages about the battery and the charger.
BladeControl noticed the two sleeps because it had not run for a while. Windows' Application log gets an
entry for every power message to the service, battery changes included.

---

## GPU power and utilization are intermittent, and power is occasionally absurd

The GPU sometimes has a temperature but no power and load: the panel then leaves them out, and
Diagnostics shows `—`. Both metrics come and go; neither is permanently unavailable, and the dash
means "not right now", not "never".

**Both are intermittent, and it is not a privilege or session-0 restriction.** Two rounds of
measurement, on the same build and the same machine:

| Condition | Samples | Power | Utilization |
|---|---|---|---|
| Machine idle, no client polling continuously | ~10 across two sessions | `NVML_ERROR_UNKNOWN` (999) | mostly 999, occasionally valid |
| Under continuous polling (one read every 1.5–5 s) | **38 consecutive** | **all valid** | **all valid** |

Under the second condition the service's readings tracked `nvidia-smi` to within rounding —
20.1 vs 20.08 W, 10.3 vs 10.32 W, 9.9 vs 9.88 W — across observed performance states P0, P5
and P8. So the LocalSystem service can read both metrics perfectly well; an earlier revision of
this section claimed it never could, on the strength of two data points, and that was wrong.

The pattern is consistent with the discrete GPU's power state: the counters are unavailable
while the part is in a deep power-saving state and answer once it is active, and a client that
polls frequently keeps it active. Temperature and clocks answer in both conditions. **That
mechanism is a hypothesis** — it explains every observation to date and nothing has been done
to prove it.

**Power additionally returns a physically impossible value from time to time.** Three
consecutive reads through `BladeControl.Cli` gave **593.5 W**, 30.1 W, 30.1 W, and
`nvidia-smi --query-gpu=power.draw` independently reported **593.51 W** in the same period. The
RTX 4090 Laptop GPU here has a total graphics power near 150 W. This is the driver, not our
marshalling, and it is rare — 38 later samples were all plausible — which is precisely the
dangerous shape: a metric that is usually right and occasionally absurd.

That is the same judgement already reached about the
[fan speed that the firmware reports](#the-real-fan-speed-is-only-shown):
a number that looks like a measurement and is not one is worse than an honest dash. A
plausibility gate now reads NVML's current power-management limit once when the provider opens
and marks a successful sample above that limit plus a 25% transient margin as invalid. The raw
sample is retained with a diagnostic naming both values; it is not clamped or displayed. A
refused limit query fails open and leaves power samples unchanged, while a refused power sample
continues to carry NVML's own return code.

The 25% allowance is deliberately broad, not a measured transient envelope. Instantaneous draw
can legitimately cross a sustained management boundary, while the observed 593.5 W outlier is
still separated comfortably from the roughly 150 W device limit. Tightening the margin needs
correlated peak-load samples. The policy is verified against fake NVML responses; it has not yet
been exercised against a captured legitimate transient on hardware.

**Nothing in the control path depends on either metric.** The thermal ladders run on
temperature, which is reliable in every condition observed. This costs display detail and no
capability. Diagnostics reports the metric as unavailable and carries NVML's own return code.

---

## Diagnostics

- Only a running Dynamic and a watched Fixed report current readings. Otherwise Stopped, Faulted and
  EmergencyHandoff present the last thing observed, labelled as history.
- A metric an older runtime did not send is shown as *not reported*, never as zero.
- A runtime that has not yet run a session says so ("No session has run since the runtime
  started") instead of printing a table of zeros under a "Healthy" heading.
- Runtime diagnostics — total events, last failure, emergency status — are reported
  independently of scheduler history. They describe the process lifetime, not one session, and
  a crashed-and-restarted runtime has the former without the latter.
- **The event list is not a complete record.** The service keeps its newest 2,048 events and, from
  before them, only the newest 256 of each rare kind. All lines about sleep, the screen and a
  standstill are one kind, so a night with very many of them loses the first ones. The app shows up to
  500 lines, and when they are full, the oldest of the most frequent kind normally goes first.
- **The event list ends with the service.** It is only in memory, so a restart of Windows or of the
  service empties it. To keep it, use "Copy diagnostics" before you restart.
- **The service's record, if it is switched on, is on the disk and outlives a restart**, but it has gaps
  too. When the power goes, the last seconds can be missing. Some faults make no
  event, and with the app closed they get their file only when something asks the service for its status
  again.
  [The record](runtime-core-v1.md#the-record) says what is in it, who can read it and how to delete it.

---

## Thermal control runs in the mode you chose, and follows it

BladeControl takes fan ownership in whatever performance mode the machine is already in and
leaves it there. Silent stays Silent, Custom stays Custom. It no longer moves the machine to
Balanced to take control of the fans, and it no longer moves it to Balanced to give them back.

This matters beyond preference, because the GPU thermal limits are mode-dependent. The anchor
the derivation rests on is the thermal target the driver is currently enforcing, and it follows
the performance mode:

| Mode | Anchor | Qualified limits |
|---|---|---|
| Balanced | 87 | 87 / 89 / 92 |
| Silent | 75 | 75 / 77 / 80 |
| Custom with the GPU on Low, any CPU level | 75 | 75 / 77 / 80 |
| Custom with the GPU on Medium or High, any CPU level | 87 | 87 / 89 / 92 |

Each mode therefore qualifies against the limits that are actually correct for it. Fan mode does
not affect the anchor (verified at 87 with the fan mode read back as `Manual`), nor does
temperature within a mode, nor elapsed time.

### Changing performance mode during a session

The session, Dynamic or Fixed, continues with limits derived again for the new mode, using the
stricter of old and new until a second discovery confirms them. After a change through BladeControl
to Balanced, or to Custom with the GPU on Medium or High, the higher limits count the first time the
driver names them. If a discovery finds good temperatures but no usable limits, the session goes on
under limits it already trusts and asks again; the third time in a row ends it, if the first was at
least five seconds earlier. Inside Custom, limits that differ from the last answer without a change
of the mode first move only the point for full fans, and only down; the points at which the session
ends follow when the driver names the new limits again. The [safety model](safety-model.md)
describes the rules. What it does not cover:

- **A change made outside BladeControl is noticed within about five seconds, not at once.** That
  is the watchdog's period. Balanced to Silent is the direction that matters: until then the
  ladder still holds 87-based thresholds against a real target of 75.
- **A change of the levels inside Custom, made outside BladeControl, is noticed only when it changes
  the GPU limits,** so from or to GPU Low, and normally within about five seconds; right after a
  start or another change it can take longer. After a change to Low the fans go to full at once,
  with Dynamic from 75 °C and with Fixed from 72 °C. The points at which the session ends follow
  about five seconds later, so for that time they can be 12 °C too high. A change of the CPU level
  alone, or between GPU Medium and High, is not noticed: the app shows the old level while Dynamic
  runs, and Stop puts it back. Tested with a simulated laptop only.
- **How long the driver takes to move its thermal target is measured only on a cool laptop:** at most
  0.2 seconds in four mode changes with no session running. In five changes tried during a session
  the first look already found the new limits. In another one, to Silent, it found limits one degree
  beside them, which do not count, and about seven seconds later the new ones were confirmed. If it
  ever took longer than the five seconds between the two discoveries, both would report the old limits
  and the session would settle on them. The same applies to a session started immediately after a mode
  change.
- **On a warm laptop a change through BladeControl is refused while Dynamic runs or Fixed is on:**
  from CPU 90 °C or GPU 75 °C, in every mode and for every target, so also for changes that would
  probably be safe. In a game that can be most of the time. Pause the game, or stop Dynamic (for
  Fixed, choose Firmware), change, and start again once the laptop is cool enough for a start.
- **A GPU that warms up after a change to higher limits can still end the session if the driver is
  late.** After a change from Silent, or from Custom with the GPU on Low, to Balanced or to Custom
  with the GPU on Medium or High, the GPU gets more power at once. The higher limits count as soon
  as the driver names them: normally in the look right after the change, otherwise in the next one,
  about 6 to 12 seconds after the change, or later if that one brings no answer or still the old
  limits. After a change made outside BladeControl the driver has to name them twice, which takes
  about 5 to 15 seconds and sometimes longer. Until then the session ends at 77 °C for three
  readings or 79 °C for one. After a change made in BladeControl that locks fan control if
  Dynamic ran; with Fixed nothing is locked. After a change from outside Dynamic does not lock either,
  as long as the GPU stays below 89 °C and nothing else fails. That the driver reports the higher
  limits on a GPU of 75 °C or more has not been tried on the laptop.
- **A change of the mode or a level made outside BladeControl cannot be refused, and can end Dynamic
  or Fixed.** The new mode has to qualify as soon as the change is noticed, which includes the CPU
  being below 90 °C and the GPU below 80 °C. A change to lower limits can end the session by itself:
  a GPU at 79 °C is ordinary in Balanced and is the immediate-handoff point in Silent. BladeControl
  then tries to hand the fans to the laptop, says why, and locks nothing; it can be started again
  once the laptop is cool enough. If the laptop does not confirm it, that is a fault, and every Stop
  tries again. If BladeControl had not yet taken the change in, the mode or level from before it
  comes back; the event list names the mode. Dynamic still locks at real heat (CPU 95 °C or more for
  10 readings in a row, or GPU 89 °C or more), and if the first read of the handover fails before
  anything has shown the change. Dynamic and Fixed still lock if a sensor fails as well, if the driver
  or the connection to the laptop is not as it should be, and if a check or a fan write gets no answer.
  A change that is taken back before the next check, up to five seconds later, cannot be seen, and heat
  from it can lock in Dynamic.
  The same goes for a change to higher limits in the half second before a start of Dynamic or Fixed
  reads the mode: the old limits can then count for about ten seconds, and a GPU that reaches 77 °C
  in that time ends Dynamic or Fixed, and with Dynamic it can lock. With good temperatures but no
  usable GPU limits the session goes on and asks again, as above. Tested with a simulated laptop only.

### An unrecognised anchor fails closed

Qualification pins the T.Limit offsets, which are static device properties, and matches the
anchor against the values observed on that part. An anchor that is neither 75 nor 87 is refused
even if it looks entirely reasonable — a margin measured against the wrong reference yields
77/79/82, which is correctly ordered, plausible, under the hardware shutdown temperature, and
two degrees too permissive. A mode or driver policy producing a new anchor is refused until it
has been checked, which may mean a legitimate configuration is turned away.

**A start of Dynamic or Fixed can be refused once although nothing is wrong.** For Fixed the message
says that the graphics card did not name its temperature limits just now. For Dynamic it names a
thermal anchor one degree beside the known ones, for example 74 °C instead of 75 °C. If the app meets
it before the press, it says that BladeControl does not know the card's heat limits, and looks again
after about ten seconds. The anchor is worked out from two readings, and they can be one degree
apart. Such a refusal was seen once on the validated laptop, on 23 December 2026 in Silent, with the
CPU at 43 °C and the GPU at 33 °C. Nothing is written to the laptop when a start is refused this way.
Start again; that worked there. How long such a slip lasts has not been measured. What happens when one
comes while one of them is on is in the [safety model](safety-model.md).

---

## After a short hot moment Dynamic can stay loud for hours

Each step down of 100 RPM needs another 3 °C of cooling. On one laptop a single CPU reading of 96 °C raised
the fans to 5,000 RPM; more than two and a half hours later, at about 46 °C, Dynamic still asked for 4,200
RPM, where its curve asks for 3,000. The fans are then louder than needed, never too slow. Pressing Stop and
then starting Dynamic again starts it from the beginning.

Version 0.2.0 does the same. It is not repaired in 0.2.1.

---

## The CPU can stay at 95 °C or more for longer than five seconds, even when little of it is in use

On one laptop, in Balanced and with the laptop in control of its fans, that happened 29 times in one
evening, mostly with less than 20 % of the processor in use, once for about half a minute. The temperature
was read only about every 1.7 seconds there, so it may have been lower in between. Dynamic ends when ten
readings in a row, about five seconds, are at 95 °C or more, and then fan control is locked until you
restart Windows. Fixed ends too, but locks nothing. Dynamic asks for full fans from 90 °C on; whether that
is enough in such moments was not tried.

Version 0.2.0 has the same rule. It is not changed in 0.2.1.

---

## Fixed watches the temperatures, within limits

Fixed reads the same temperatures as Dynamic and hands the fans back at the same ones. The graphics
card raises a Fixed speed 3 °C earlier than Dynamic goes to full fans, so that slow fans have more
time, and it has to be 3 °C cooler than in Dynamic before they go back. On a real Razer Blade 16 a
test version held 3,500 RPM for about 5 minutes with the heat protection on; in the first three
minutes the CPU reached at most about 60 °C and the GPU about 35 °C. A later test version held it for
about 4 minutes, with a change to Silent and back. On 27 December 2026 a test version raised a Fixed
speed of 2,000 RPM to 5,000 because of heat, on a real laptop. About 20 seconds later one single CPU
reading of 100 °C ended Fixed and locked fan control. Since then such a moment no longer counts as an
emergency. The new rule itself was tested with a simulated laptop only.

- **Fixed needs trustworthy temperatures.** Without PawnIO, or with a graphics card whose limits
  BladeControl does not know, Fixed is refused. Firmware and the performance modes still work.
- **A low Fixed speed can end by heat.** Heat raises both fans to 5,000 RPM first, but for the
  graphics card only 5 °C lie between that and the temperature that ends Fixed, and for the processor
  10 readings in a row of 95 °C or more, about five seconds, are enough. BladeControl asks for 5,000 RPM
  at once and does not check whether the fans get there: it reads
  [their real speed](#the-real-fan-speed-is-only-shown) only to show it. The fans need time. On one laptop,
  in Balanced, they were at about 3,100 and 3,200 RPM 30 seconds after they had been told to go from 2,000
  to 5,000 RPM. A sudden load can heat a chip faster than any fan speeds up. Nothing is locked then, and
  Fixed can be chosen again once the laptop is cool enough.
- **In Custom the fans can stay faster than a low Fixed speed.** On one laptop, in Custom with CPU Medium
  and GPU Low, speeds of 2,000, 2,500, 3,000 and 3,500 RPM all ended near 3,800 RPM. Dynamic has no say in
  that either: while it asked for 3,100 RPM there, the fans stayed at 3,800. Firmware can be quieter. The
  other levels of Custom were not measured.
- **Right after Fixed is chosen in Custom with the GPU on Medium or High, the lowest graphics limits
  count,** normally for about five seconds, until the driver has named the higher ones a second
  time. Until then the fans go to 5,000 RPM at GPU 72 °C, and three readings of 77 °C or one of
  79 °C end Fixed, although these temperatures are ordinary there. Nothing is locked then.
  Choose Fixed before a game starts, not in the middle of it.
- In Silent, and in Custom with the GPU on Low, a Fixed speed goes to 5,000 RPM from GPU 72 °C and
  comes back only when the GPU is at 69 °C or less and the CPU is cool too. In a game it may stay at
  5,000 RPM most of the time.
- **Fixed can end by itself.** If heat that lasts about five seconds or more has to raise the fans
  for the third time within 10 minutes, if the laptop reaches the temperatures at which Dynamic ends,
  or if a sleep or another interruption cuts a reading or a command, BladeControl gives the fans back
  to the laptop. Nothing is locked then, and Fixed has to be chosen again. If the laptop does not
  confirm that it has the fans, the app shows a fault and Stop tries again. After a sleep or another
  interruption BladeControl first tries by itself for about 15 seconds, and the app normally shows the
  fault only after that.
- **Nobody watches fans of which the laptop did not confirm the last command.** BladeControl does
  not know then who has them. After a sleep or another interruption it tries for about 15 seconds by
  itself to give them back; otherwise it writes nothing until somebody asks. The status says so, and
  Stop tries again. Where the app offers no Stop, press Firmware; that tries again too.
- **The command line tool's own Fixed is not watched.** `fan apply fixed` works only while the
  service is stopped. It sets the speeds and ends, and then nobody looks at the temperatures.
- **Fixed keeps reading the sensors.** Two readings a second can keep the graphics card awake and
  use more battery. This has not been measured.

---

## The stress test has been tried only in part

The stress test puts load on the laptop on purpose. It begins only when somebody presses **Start test** in
the full window or types `stress cpu` in the command line tool. It needs the running service and the
charger, and it changes no fan speed and no mode.

**What ends it:** the chosen time, **Stop test** or Ctrl+C, and by itself:

- heat: one CPU reading of 93 °C or more. Before that, from 85 °C the load grows no more, and from 88 °C it
  goes down. For the graphics card the limits follow the performance mode, for example 82, 85 and 87 °C in
  Balanced without Fixed;
- temperatures that are missing or come too slowly, and a service that does not answer;
- a change of the performance mode, the levels or the cooling, an emergency or a fault. A new speed for a
  Fixed that is on does not end it;
- battery, a sleep, a locked Windows or a sign-out;
- no BladeControl window on the screen for about five seconds, or an app that is closed, crashes or
  stands still.

It does not start with the CPU at 80 °C or more or the graphics card at 70 °C or more. While Fixed is on,
the graphics card has to be below 67 °C in Silent, in Custom with the GPU on Low, and when its own limits are
not known. The load on the processor does not start with the CPU on Boost. If BladeControl cannot confirm that
the load is gone, it says so in red: save your work and restart Windows then.

**What was tried,** on one laptop, on 27 and 28 December 2026, with test versions, always in Balanced, with
the laptop in control of the fans where it does not say otherwise, and only with load on the processor:

- From the command line, two runs that were to go up to full strength. In the second, full strength came
  after about 75 seconds and was held for a little over two minutes. In the first, load ran for almost four
  minutes, but its strength was not recorded. Our own test script ended both too early, because of faults in
  the script. The CPU was at 78 °C at most, the GPU at 64 °C.
- From the app, on .NET 10, the whole 2 minutes three times. The CPU was at about 75 °C at full strength, at
  most 79 °C in single readings.
- With Fixed at 5,000 RPM, on .NET 10, load for 84 seconds, the last 16 of them at full strength. The CPU was
  at about 54 °C, at most 65 °C in single readings. A new speed for Fixed, 4,500 RPM, did not end the test. A
  change to Silent ended it: the load was gone within 0.1 seconds, and Fixed went on.
- These ended the load as they should: the time, Stop test in the small panel, both windows closed, a locked
  Windows, the charger pulled out, and the app ended by force. After the app was ended by force at full
  strength, the load was gone in less than 0.2 seconds.
- When the command line tool that had started the test was made to stand still at a tenth of the full
  strength, the load was gone after 2.8 seconds. That was on .NET 8. In the app, standing still and Exit
  ended the test too, but both came before the load had begun.
- One CPU reading of 88 °C, at a tenth of the full strength, took the load away for a moment, and then the
  test went on.

**There is no load on the graphics card in this version, for no laptop.** It was tried on 29 December 2026
on the same laptop, with a test version, in Balanced, with the laptop in control of its fans. Alone it ran
for 4 minutes and ended on command. But the card heats the processor too: the CPU stood at 85 to 88 °C for a
long time, and the load had to be lowered again and again. Together with the load on the processor, one
reading showed the CPU at 98 °C after about a minute, and our own test script ended the test before the
program could. That single reading is above the 93 °C at which a test ends. This load needs stricter limits
first.

**What was not tried on a laptop:**

- An end by heat, by missing temperatures or by a sleep.
- An app that stands still, and Exit, while there is load.
- A change of the cooling during a test.
- The load of the test with Dynamic on, with a Fixed slower than 4,500 RPM, or in Silent or Custom. With
  Dynamic there was only a dry run, which checks everything and makes no load.
- A whole test of 5 or 10 minutes at full strength.

**About three quarters of processor use at full strength is meant so.** The load puts one thread on each
core. The processor of the laptop above has 24 cores and 32 logical processors, so Windows shows about
76 %. Another processor shows another number.

**A test that goes well does not show that the heat protection works.** At full strength the CPU
stayed below the temperatures at which BladeControl's heat protection acts.

**While Dynamic or Fixed is on and every reading takes 0.8 seconds or more, the test does not notice a change
of the mode or the levels made outside BladeControl.** The limits for heat still count then.

---

## Crash recovery leaves a window where nothing owns the fans

A hard-killed runtime — `TerminateProcess`, a power event, a service crash — runs no managed
cleanup, so the fans stay at the last speed the session commanded, in Manual, with nothing
driving them. The Service Control Manager restarts the service, and host initialisation performs
a one-time recovery back to firmware Auto before it will serve anything. That also covers a single
fan left in Manual, which a handover that failed halfway leaves behind.

The same goes for an orderly end of the service whose handover failed. Until the service starts
again and tries to give the fans back, nobody watches them, whether they are from Fixed or from
Dynamic.

Re-measured on v0.1.4 by killing the service process mid-session, in Custom mode:

| Step | Observed |
|---|---|
| Service process killed | fans held at last commanded speed, **Custom + Manual** |
| Machine-wide ownership gate | **released by the kernel on process death** — the restarted host reacquires it |
| SCM restart | **20 s** (configured `RESTART -- Delay = 20000 ms`) |
| Firmware state after restart | **Custom + Auto** — recovery succeeded, and the mode was preserved |

The earlier measurement of this recorded Balanced in both rows. That was correct at the time and
is not any more: taking fan ownership used to move the machine to Balanced, and since v0.1.1 it
does not. Performance mode is preserved across the crash and the recovery, so the mode you are
in is the mode you come back to.

The gate row matters because the ownership gate became machine-wide in v0.1.4, and a lock that
outlived the process holding it would turn a crash into a permanent outage — the restarted host
could never acquire it. It does not: the semaphore was observed free within four seconds of the
kill, and held again once the service was back.

A clean stop is a different path and does not have this window, unless its handover fails, as above.
Verified separately on v0.1.4: with a session running and the fans in Manual, `net stop` returned
the machine to firmware Auto before the service exited.

**An upgrade takes that same path, and a repair deliberately does not.** Verified on v0.1.5 with
a session running and the fans in Manual: installing a package with a new ProductCode performed
a major upgrade, which stopped the service, ended the session and left the machine in firmware
Auto. That was Dynamic; with Fixed on it has not been tried. Reinstalling the *identical* package is
a repair rather than an upgrade — MSI does not stop the service, the session keeps running, and the
fans stay in Manual because a session still owns them. That is correct in both cases, and the
distinction is worth stating because the second one looks like the first failing.

So the exposure is roughly **20–25 seconds during which BladeControl does not own cooling**.
The direction of that failure matters: the fans are stuck at a *commanded* speed, which under
a rising load is under-cooled relative to what the curve would have asked for, and under a
falling load is over-cooled. Firmware slowdown and hardware shutdown remain in force for the
whole window and are never disabled, so the machine is protected by the same thresholds that
protect it with BladeControl uninstalled.

If the recovery itself fails, the runtime faults and refuses to serve rather than pretending it
owns hardware it does not, and the service ends itself. Windows starts it again after the first
and the second such end, 20 seconds later, and each start tries the recovery once. After the third
the service stays stopped and the fans remain in Manual until a person intervenes. The reason is
in the event log, under `BladeControl Runtime`.

---

## The control channel can be occupied by a determined local user

The runtime's named pipe is created with a single server instance and serviced by one serial
loop, so a connection that is being waited on **is** the channel. The pipe's DACL grants every
locally signed-in user read and write, deliberately, because the desktop panel is an ordinary
application that has to reach it.

Until v0.1.5 that meant one connection which never sent anything made the runtime unreachable
for as long as it was held, while the service went on reporting itself Running. A two-second
deadline on delivering a request now takes the channel back. **That bounds one connection; it
does not stop the next one.**

Measured against the deployed build, three loops opening a silent connection every 300 ms,
against a normal client polling every 500 ms:

| | Median latency | Worst | Failures |
|---|---|---|---|
| No attacker | 1 ms | 3 ms | none |
| Sustained occupation, 5 s deadline | 6998 ms | 6998 ms | yes |
| Sustained occupation, **2 s deadline as shipped** | **1527 ms** | 5509 ms | yes |

Tightening the deadline from five seconds to two, on the evidence that a whole exchange takes at
most 142 ms, cut the median cost by more than four times. It did not remove it. A local user who
wants the control channel degraded can still have it, at the cost of three loops on a timer, and
some requests fail outright. The service stays up, cooling stays with firmware, and no hardware
is touched — the damage is that BladeControl cannot be reached reliably while it continues.

**This is accepted rather than deferred, and the reasoning changed on inspection.** An earlier
revision of this section called concurrent connection servicing "the real fix". Examined
properly, it is not one.

Serving *N* connections at once would defeat the attacker measured above, who held three. It
would not defeat an attacker who opens *N+1* loops instead of three, and that costs them
nothing — the attacker's effort scales linearly with *N* while the server's complexity does not.
A defence that raises a trivial cost to a slightly larger trivial cost is not worth putting
concurrency into the request path of a service that owns cooling.

And it would buy nothing for ordinary use, which is the other half of the argument. One server
instance already handles real contention comfortably: eight concurrent clients running fifteen
exchanges each completed 120 of 120, worst wait 69 ms. The interface and the diagnostic CLI
polling together are nowhere near that.

The deeper reason it is not solvable here is that **the attacker and the legitimate client are
the same user**. The pipe's DACL grants signed-in users access deliberately, because the desktop
panel is an ordinary application that must reach the runtime; there is no identity to
discriminate on, and rate-limiting by process would be defeated by starting another one. A user
who wants to interfere with software running in their own session has simpler options than this
one, up to and including stopping the service if they can elevate.

What is worth doing has been done: one idle connection no longer holds the channel indefinitely,
the deadline is set from measurement, and the residual cost is written down above instead of
implied away.

---

## A second runtime opens hardware before it learns it is not allowed to run

`RuntimeWindowsHost` opens the Razer HID session and the telemetry session first, and acquires
the ownership lease afterwards, inside `InitializeHost`. Starting a second host while one is
already running therefore opens a read-only HID handle and initialises LibreHardwareMonitor
before the gate refuses it and the process exits.

This is a layering flaw, not a safety hole. The refused host performs no writes, the gate
serialises all control, and the refusal message is accurate and actionable ("Stop the
'BladeControl Runtime' service before running a console host"). Observed directly: the portable
runtime, started while the installed service was live, got as far as both hardware sessions and
then exited at the gate.

**That observation predates the gate actually being machine-wide, and could not have shown
what it was read as showing.** Until v0.1.4 the semaphore was named `Local\…`, which is scoped
to one Windows session; the service runs in session 0 and a console host or CLI runs in the
signed-in user's session, so the two held different kernel objects. Whatever refused the
portable runtime that day, it was not cross-session exclusion, because there was none. The
sentence "the gate serialises all control" is true now and was not true when it was written.
Re-established since, on the corrected gate: with the service running, an elevated
`BladeControl.Cli fan apply` is refused with "another BladeControl host owns the machine-wide
hardware session"; with the service stopped, the same command reaches the device.

Acquiring the lease before touching hardware is the better order. It is deliberately not being
changed here, because it means moving lease acquisition out of `InitializeHost` - the same path
that performs orphaned-Manual crash recovery - and that is not a change worth making late in a
release cycle for a layering improvement with no safety consequence.

---

## Operational

- **PawnIO is required and is not bundled.** It is an external dependency, installed separately, and
  its driver is Authenticode-verified before its readings are trusted. Removing it disables Dynamic
  and Fixed; Firmware and the performance modes still work.
- **Elevation is required** for service control and installation, as for any Windows service.
- **An emergency handoff locks fan control and performance changes until Windows restarts.** This is
  intentional — an automatic retry after a thermal emergency is how you get a loop. Heat that ends
  Fixed is no such emergency and locks nothing. Restarting the service or updating BladeControl does
  not end the lock, and neither does "Shut down" while Windows' fast startup is on. The exception: if
  the lock could not be saved or read, which the event list then says, or if the service dies before
  saving it, a new start of the service may be open. Version 0.1.7 and older did not save this lock. If
  one of them reported an emergency, restart Windows before you update. Neither Dynamic nor Fixed
  resumes on its own; someone has to start it. "Restart" ended the lock of a real emergency on the
  reference laptop on 27 December 2026, in a test version. That "Shut down", an update and a restart of
  only the service keep it follows from how Windows treats such a registry key; that has not been tried
  here.
- The MSI installs the service, GUI and diagnostic CLI. The portable archive also carries the
  CLI under `Diagnostics\`; neither package adds it to the machine-wide `PATH`. The shipped
  command surface is not read-only: it includes direct hardware writes and self-tests as well
  as status and diagnostic commands.
- **Two clicks on Stop in the small panel did nothing.** That was on 27 December 2026, in a test version,
  while Dynamic ran. The clicks were made by a program, not by hand, and the service got no order. Stop in
  the full window worked. The cause was not found. On 28 December 2026 one such click worked, with a newer
  test version. Shortly before, Dynamic was thought to be stopped there, but it ran on, and no order had
  reached the service; whether the button was hit is not known. After Stop, wait a few seconds and read the
  first line. If it still says "Dynamic controls the fans.", use Stop in the full window. Closing the small
  panel does not stop Dynamic.
- **BladeControl brings its own copy of .NET 10.** Updating .NET on your computer does not change it.
  Faults that Microsoft repairs in .NET later are repaired here only by a newer version of
  BladeControl. BladeControl itself never goes online.
- **On .NET 10 BladeControl has been tried only on one laptop, on 28 and 29 December 2026.** The other tries
  on a real laptop that this page names were made with .NET 8. What was tried on .NET 10, with a test
  version of 0.2.1:
  - It was installed over a test version with .NET 8. Windows asked for no restart, and the service ran.
  - Fixed at 3,500 RPM for about a minute and a half, and Dynamic for about five minutes, both in Balanced
    with a change to Silent and back. The laptop had its fans back afterwards each time. The CPU was
    at 63 °C at most.
  - Dynamic ran for 2 hours and 41 minutes in one session, on a cool laptop without load (the CPU at about
    46 °C, one single reading of 96 °C). Once it ran a little more than half a second late, and it caught
    up. The laptop had its fans back afterwards.
  - Dynamic for 38 minutes in one session. At first other programs used most of the processor. In the first
    seven minutes the CPU was mostly at about 70 to 75 °C, with nine readings of 90 °C or more, never more
    than two in a row, the highest 97 °C; later it was at about 45 to 50 °C. The GPU was at 61 °C at most.
    The control ran up to 2 seconds late, but it caught up and left out no reading. It was half a second or
    more late nearly only in those seven minutes. It did not end and locked nothing.
  - Fixed at 5,000 and 4,500 RPM for about three minutes, half of that with load on the processor.
  - Two sleeps with the laptop in control of its fans, and two short standbys with Dynamic on, see
    [above](#bladecontrol-does-nothing-before-a-sleep).
  - A restart of Windows with the laptop in control of its fans, see *The service's record* below.
  - The stress test on the processor, several times for up to 2 minutes, see
    [above](#the-stress-test-has-been-tried-only-in-part).
  - Load on the graphics card, on 29 December 2026. It is switched off in this version, see
    [above](#the-stress-test-has-been-tried-only-in-part).

  Not tried on .NET 10: a sleep that pauses BladeControl while Dynamic is on, and any sleep with Fixed on;
  Fixed for more than about three minutes, a restart of Windows with Dynamic or Fixed on, an emergency,
  Dynamic or Fixed on a laptop that stays hot, a session in Custom, a change of the mode made outside
  BladeControl, an update from 0.2.0 on a laptop, and an uninstall there.

---

## Not yet done

- **CPU High and Boost, and GPU Medium and High, are validated only in part.** Measured on the
  reference machine, with Dynamic off and the GPU below 50 °C: all twelve pairs of Custom levels
  were written and read back, and ten seconds later the GPU reported 75 / 77 / 80 with the GPU on
  Low and 87 / 89 / 92 on Medium and High, at any CPU level. Both sets are validated for this GPU.
  A test version ran Dynamic for about 30 seconds each at CPU Medium with GPU Low, CPU Low with GPU
  Medium, and CPU High with GPU High (at most about 71 °C CPU and 39 °C GPU). Not tried: Dynamic at the
  other pairs with one of these levels, a watched Fixed at any of them, any of them under load, and
  what a hot GPU reports there. If the GPU reports other limits, Dynamic and Fixed refuse to start. A
  running session asks again after a start or a change; the third time in a row it tries to hand the
  fans back to firmware. After a start or a change made in BladeControl that normally locks fan
  control; after a change from outside it normally does not.
- The GPU thermal ladders have never been exercised live. The GPU stayed at or below 61 °C throughout every
  session run here, and at 79 °C or less in the tries with the stress test. Manufacturing a thermal
  emergency to reach the ladders is deliberately out of scope. The CPU ladder has been exercised with its
  old last step, one reading of 100 °C. The new last step, 10 readings in a row of 95 °C or more, and the
  GPU ladders are tested only against synthetic samples.
- **Deriving the GPU limits again during a session has been seen only on a cool laptop**, with the GPU at 57
  °C or less, in earlier builds and test versions, and only for changes made through BladeControl: with
  Dynamic, Balanced to Silent five times and Silent to Balanced three times, and with Fixed once each. The
  session went on each time. On 27 and 28 December 2026 test versions of 0.2.1 made both changes again, more
  than once with Dynamic and with Fixed, also on .NET 10, and the session went on there too. With Fixed also
  once from Custom to Balanced, on 27 December 2026: the new limits were there at once, and three seconds
  later the CPU ended that Fixed, under the old rule for heat. At one of these changes to Silent the first
  discovery had no usable limits; about seven seconds later the limits were confirmed. A change from
  outside, a hot GPU, and several discoveries in a row without usable limits are tested only against a
  simulated controller and simulated limits.
- **The service's record has been tried on one laptop.** On 27 December 2026 a test version wrote it during
  two short sessions of Dynamic, about five minutes each, and one of Fixed of about a minute and a half. It
  grew by about 1.5 MB an hour while one of them was on, so 30 MB would be about 20 hours. With the record
  switched off, nothing was written. **Save the record** was tried twice, once with four seconds in it and
  once with ten minutes. On 28 December 2026, on .NET 10, the record was on for more than six hours, through
  two sleeps, and took about 5 MB. On 29 December 2026 Windows was restarted with the record on and the
  laptop in control of its fans. The old file went on until the service ended, and a new one began by
  itself. The service was ready about two and a half minutes after Windows had started; until then the app
  cannot reach it. No fault was reported. Afterwards the laptop was in Custom, although Balanced had been
  on: the service found it so at its first question and had not changed it. Look at the mode after a
  restart. Not tried: whether the last lines are there after a crash. Also not tried: the file that an
  emergency or other trouble gets. When the service ends, for example at a restart of Windows, the record
  can say twice "Thermal session stopped; firmware Auto was established before the performance state was
  restored to ...", although Dynamic had ended hours before. It is only a repeated sentence: it tells once
  more how that earlier session ended, with the mode of that time. The laptop got no order.
- The portable zip's UI and runtime executables have been launched, but only on a machine that
  already had the MSI installed. The newly added CLI has had its `--help` path exercised from
  the publish tree, not from an unpacked archive on a clean machine. Nothing here proves any of
  the three applications is free of a dependency the installed product happened to satisfy.
