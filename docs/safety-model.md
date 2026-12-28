# BladeControl safety model

What BladeControl will and will not do to your machine's cooling, and why each rule exists.

The rules with a test beside them are the promise. If the code and one of them disagree, that is a
bug in one of the two. The rest explains the reasons and the usual course. The names in brackets are
tests in the folder `tests`. Many of them run twice, once for Dynamic and once for Fixed, in a class
whose name begins with `Fixed`. Some run a third time with the switch from *Emergency handoff* off, in
a class whose name begins with `SwitchedOff`.

---

## The short version

BladeControl borrows fan control from firmware. While **Dynamic** or **Fixed** is on, its service reads
the temperatures twice a second and regularly checks that it still has the fans. It normally tries to
give them back when that is in doubt, when the temperatures it needs stay missing, or when the laptop
gets too hot.

Before that, heat brings both fans to 5000 RPM. A **Fixed** speed is therefore the speed the fans have
while the laptop is cool enough. If heat raises them too often, Fixed ends and the laptop gets its fans
back.

Nobody watches in these cases:

- fans that Fixed or Dynamic only *may* still hold, because the laptop did not confirm the last command.
  The status says so. See *Fixed* below. After a pause BladeControl tries for a short time to give
  them back by itself.
- a Fixed that was set with the command line tool (`fan apply fixed`) while the service is stopped.
- fans that the service left in Manual, from Fixed or from Dynamic, until it starts again and tries to
  give them back. That happens after a crash, and after an orderly end whose handover failed.
- whatever is on while a sleep pauses BladeControl.

Only the first of these can be read in the status.

---

## What the software is actually controlling

BladeControl asks the Razer firmware to switch both thermal zones from **Auto** (firmware
decides fan speed) to **Manual** (BladeControl sets a target). Fixed then sets the speeds that were
chosen, and 5000 RPM for both fans while it is too hot. Dynamic decides on a target every 500 ms from
a temperature curve and writes it if it has changed, normally not more than once a second.

It does **not** modify firmware, disable any thermal protection, or reach below the documented
Razer HID command set. The CPU's own throttling and the GPU's hardware slowdown and shutdown
remain fully in force at all times and are not BladeControl's to defeat — they are the backstop
that makes everything below merely the *first* line of defence rather than the only one.

---

## Taking ownership

This part is about Dynamic; *Starting Fixed* at its end is about Fixed. A session may only begin if
every one of these holds. If one does not, the start is refused with **zero** writes to the hardware.
The runtime stays `Stopped`, and the next start may work. That also holds when the laptop does not
answer before the first write. A start that fails from the first write on ends `Faulted`, even if the
laptop has its fans back. Only a pause and a change from outside can excuse it: see *A pause of the
laptop does not lock* and *A change from outside does not lock*.
(`AnUnansweredReadBeforeTheFirstWriteOnlyRefusesTheStart`,
`ALastLookThatFindsTheZonesDifferentOnlyRefusesTheStart`,
`AStartThatFailsFromTheFirstWriteOnIsAFault`, `AStartThatOnlyWroteTheHandoverIsAFault`)

| Prerequisite | Why |
|---|---|
| CPU provider provenance is safe | PawnIO's driver is Authenticode-verified before its readings are trusted for a control decision |
| CPU package temperature present, plausible, fresh | A control loop without an authoritative CPU reading is guessing |
| GPU temperature present, plausible, fresh, from NVML | Same, and it must come from the authoritative provider rather than any fallback |
| Exactly one NVIDIA GPU selected deterministically | An ambiguous selection means the limits might belong to a different device |
| Razer HID management interface available | Without it there is no way to hand control back |
| **GPU thermal limits established** | See *GPU limits* below — there is no default threshold |
| CPU below 90 °C and GPU below 80 °C | A laptop this hot is no place to begin |
| GPU below the first limit the session would begin with | A session begins with both fans at 3000 RPM, so a GPU that already needs full fans could end it within seconds |

On the reference part the last line means below 75 °C in Silent and in every Custom level, because
the lowest known limits count there at first. In Balanced it means below 80 °C, or below 75 °C
while the driver still reports the lower limits.

### Restoration state must be stable before ownership

The state a session promises to put back is read until the machine reports the same one **twice
consecutively**, symmetric across both zones, with at most three reads of the whole state, one right
after the other.

A capture is six sequential HID GETs with no atomic firmware snapshot behind it, so it can
observe a state the machine was only passing through. Two differing captures establish that the
restoration state was not persistent across the read window. They cannot distinguish a brief
firmware transition from a read sequence that straddled one, and nothing in the code claims
they can — it refuses either way, because either way the captured state is not something to
promise to restore.

The fingerprint compared is what restoration works from: both zones' performance modes and the CPU
and GPU levels, which normally matter for Custom. Fan mode is deliberately excluded — it is never
restored, so it must not be able to destabilise an otherwise identical pair.

### The ownership gate is a fresh read

After the checks above have passed, and shortly before the first write, BladeControl reads both
zones' performance and fan mode (two GET `0x0D82` exchanges). Both zones must agree and
both must report **Auto**.

That same read also confirms the stabilised performance modes are still current, closing the
window between adopting a restoration state and taking ownership without costing another read.

The step that takes the fans reads the laptop itself before it writes, and may still refuse the start.

### Starting Fixed

A new Fixed is refused before the first write if nobody could watch it or if the laptop is too warm
for it. Nothing changes then, the runtime stays `Stopped`, and the answer gives the reason:

| Refused when | Test |
|---|---|
| the temperatures cannot be read reliably, for example without PawnIO, or are older than two seconds | `WithoutTrustworthyTemperaturesFixedIsRefused` |
| the graphics card does not name validated limits | `WithoutKnownLimitsFixedIsRefused` |
| the CPU is at 90 °C or more, or the GPU at the number from *Taking ownership* above: on the reference part 75 °C in Silent and every Custom level, and 80 °C in Balanced, or 75 °C there while the driver still reports the lower limits | `ATooWarmLaptopRefusesFixed` |

The mode that counts for this is the one the laptop is in after the temperatures were read
(`AModeThatChangesDuringTheLookIsTheOneThatCounts`). That reading is also the first one of the new
Fixed. The step that writes the speeds reads the laptop itself first, and may still refuse.

A new speed for a Fixed that is watched is not checked like this. It is always taken
(`ANewSpeedIsWrittenAtOnceWhileTheFansAreNotRaised`, `ANewSpeedWhileTheFansAreRaisedCountsLater`).

Neither takes the fans from the other. While Fixed is on, a start of Dynamic is refused, and while
Dynamic runs, Fixed and Firmware are; what was on goes on
(`DynamicOverAFixedIsRefusedAndFixedGoesOn`, `APressOverDynamicIsRefusedAndDynamicGoesOn`).

---

## GPU limits: no threshold is ever assumed

GPU thermal thresholds are derived from what the device reports about itself — NVML T.Limit
specifications anchored by the live margin — and are accepted only when they match a **validated
thermal signature**: an exact GPU identity paired with the exact limits that identity was
observed to produce on real hardware.

A GPU with no validated signature, or one whose derived limits no longer reproduce it, yields
**no limits at all**. Dynamic and Fixed then refuse to start and send zero writes.

Limits are discovered afresh at **every** qualification, because the anchor follows the
performance mode. A discovery that fails finds no limits and cannot start a session: earlier numbers
may describe a mode the machine has already left. A running session goes on without a successful
discovery twice in a row, and after that only as long as the first of them is less than five seconds
old. *The graded response* below says when, and which limits count until the next one. The watchdog's
question for the limits in Custom is not such a discovery: see *The watchdog*.

One discovery reads the driver up to three times, with a short pause (0.15 seconds) after a try that
failed, because the temperature can change between the two readings the limits are derived from. Each
attempt has to match a validated signature exactly.

There is deliberately no generic fallback. BladeControl previously handed off at a hard-coded
80 °C; on the reference RTX 4090 Laptop GPU that turned out to be the temperature at which the
hardware *shuts itself down*. A wrong assumed threshold is worse than no threshold, because it
looks like protection.

---

## Holding ownership

This part holds for Dynamic and for a Fixed that is watched. "The session" is whichever of the two is
on. What Fixed does differently stands in *Fixed* below.

### The graded response

Heat is not a single cliff. Each sensor has its own ladder, and a cycle with valid readings advances
both, so neither can be starved by the other reaching a threshold first. To hand back is a try, as
described in *Giving ownership back*.

| CPU | Action |
|---|---|
| ≥ 90 °C | maximum validated fan target; keep control |
| ≤ 85 °C × 3 samples | release the override |
| ≥ 95 °C × 10 samples in a row | hand back to firmware Auto |

Ten samples are normally about five seconds. This CPU jumps to its limit under ordinary work and is often
cool again with the next sample. Such a short jump raises the fans and ends nothing
(`ARecordedLoadWithShortJumpsRaisesTheFansAndEndsNothing`). It can also stay there longer, even with little
of the processor in use: see *The CPU can stay at 95 °C or more* in [known
limitations](known-limitations.md). One good sample below 95 °C starts the count again
(`OneCoolerReadingStartsTheCountAgain`). At 100 °C the CPU slows itself down. BladeControl has no rule of
its own there: such a sample counts like one at 95 °C (`OnlyTenHotReadingsInARowGiveTheFansBack`). Waiting
costs little, because full speed is asked for from 90 °C on, with the first sample. The GPU does not jump
like that and keeps its shorter counts.

The GPU ladder is **not one table**. Its thresholds are derived from the thermal target the
driver is currently enforcing, and that target follows the performance mode, so the mode in
force decides the numbers:

| Mode | keep control ≥ | release ≤ × 3 | firmware Auto ≥ × 3 | immediate handoff ≥ × 1 |
|---|---|---|---|---|
| Balanced, or Custom with the GPU on Medium or High | 87 °C | 84 °C | 89 °C | 91 °C |
| Silent, or Custom with the GPU on Low | 75 °C | 72 °C | 77 °C | 79 °C |

In Custom only the GPU level decides, not the CPU level. Reading only the second row would
understate every Balanced threshold by twelve degrees. A session runs in whichever mode the machine
was already in — since v0.1.1 taking fan ownership does not move it to Balanced — and changing mode
during a session changes the row:

- The limits are discovered again. Once that has succeeded, the **stricter** of the old and new
  limits applies at each rung. After a change from outside, the discovery may come up to about five
  seconds later.
- The ladder relaxes only when a second discovery, at least five seconds later, reports the same
  limits. The first one may still describe the mode that was left, so one reading is not trusted to
  raise a threshold. Heat does not hold the second one back, because the tables above already answer
  it. If it names limits but a temperature is missing or too old, nothing is relaxed, and the discovery
  is repeated at least five seconds later (`AfterAStartTheSecondAnswerCountsWhileTheCpuIsHot`,
  `ALookThatCannotBeTrustedLoosensNothing`).
- One case is different: BladeControl itself wrote a change to Balanced, or to Custom with the GPU on
  Medium or High, and read it back. Then the limits the driver reports count at once, also when they
  are higher. No other mode or level has higher limits, so what the driver may still report from
  before can be too low, but not too high. The second discovery still comes, and lower limits in it
  count at once, in Custom in the two steps of the last point. If that first discovery does not name
  the high limits, the next one that names them is enough, at least five seconds later: the change
  itself, written and read back, is the other half of the proof. If the next one names other limits,
  two in a row have to agree, as after any other change. Until then nothing is raised
  (`AWarmGpuGoesOnWhenTheHighLimitsAreNamedOnlyAtTheNextLook`,
  `UntilTheHighLimitsAreNamedTheLowOnesEndTheSession`,
  `AfterASlipOnAnyOtherChangeOneGoodAnswerRaisesNothing`).
- If the new mode does not qualify for any reason but the two below, BladeControl tries to give the
  fans back to firmware Auto and sets the emergency latch. After a change made through BladeControl, a
  single temperature that is too high or missing in that first discovery is not enough for that: the
  ladder answers heat that lasts. After a change from outside it is enough to end the session, but
  nothing is locked unless it is real heat: see *A change from outside does not lock*.
- If a discovery finds good temperatures but no limits, the session goes on and asks again with one
  of the next regular checks, which come every five seconds. The two readings behind the limits can
  be one degree apart, and then they match no signature. Such an answer is never used. After a
  change to Silent or Custom the lowest known limits count meanwhile, also when BladeControl itself
  set the GPU to Medium or High, there until the driver names the high ones. After a change to
  Balanced the limits in force stay, because no mode has higher ones. That needs the full state to
  have been read and to show Balanced; otherwise the lowest known limits count there too. The limits
  in force also stay while limits are being confirmed, except in Silent, where only the lowest are
  right.
- Good temperatures means present, plausible and fresh, however hot, because the tables above already
  answer the heat. Only right after a change from outside it means what a start asks for: CPU below
  90 °C and GPU below 80 °C.
- The GPU temperature is read twice: once as a reading of its own, and again, up to three times, for
  the discovery. If both fail, no limits are found. The first time, the session goes on and the
  discovery is repeated at least five seconds later. Until then the lowest known limits count if it
  was the first discovery after a change. If it was one that should have confirmed limits, those in
  force stay as they are. A second time ends the session, unless limits were found in between. After
  a change from outside, the first time already does.
- Both kinds count together: the third discovery in a row without limits ends the session, whatever
  the reasons were, if the first began at least five seconds before. Several quick changes can ask
  more often than that during one slip, and then the session goes on until the next discovery
  (`ThreeQuickChangesDuringOneSlipDoNotEndTheSession`,
  `TheThirdSlipEndsTheSessionOnlyFiveSecondsAfterTheFirst`,
  `AfterThreeSlipsOnQuickChangesTheNextRegularOneEndsTheSession`). Limits that are found start the
  count anew. Limits that are missing for a part without a validated signature, or, with a good GPU
  temperature, together with a missing CPU temperature, end it at once.
- If another program changes the GPU level inside Custom, the mode stays the same, and only the driver
  shows the change: it names other limits. The watchdog asks it for them. The first time it names
  others, *keep control* moves at once if the new one is lower, so both fans are at full before the
  session can end. When it names them again at the next check, about five seconds later, all
  temperatures move, higher ones only if at least five seconds have passed. This way neither the change
  itself nor one wrong answer ends the session
  (`AtEightyDynamicGoesOnUntilTheDriverHasNamedTheLowLimitsTwice`,
  `OneWrongAnswerAtEightyFiveDoesNotEndDynamic`). A GPU that is still too hot for the new limits then
  ends it by the table, without a lock unless it is real heat: see *A change from outside does not
  lock*. If the second discovery after a start or another change finds other limits than the first one
  in Custom, they take the same two steps.

A session that has just started treats its first reading the same way, since the mode may have been
changed a moment earlier. Outside Balanced it uses the lower row until a second reading confirms
the limits. In Balanced it uses what was reported at once: no other mode has higher limits, so
nothing left over from one can be too high. If that second reading finds no limits, the rules above
apply as for limits that are being confirmed.

See [known limitations](known-limitations.md).

In both rows the numbers mean the same things: keep-control is the device's max operating
temperature, firmware-Auto handoff is its hardware slowdown point, and immediate handoff is one
degree below its hardware shutdown point.

The 1 °C pre-shutdown margin and the 3 °C recovery hysteresis are **BladeControl policy, not
device specifications**. NVML reports the shutdown temperature; it does not report where we
choose to act relative to it.

Maximum cooling is held while *either* sensor is critical, and released only when **both** have
independently recovered. One sensor cooling down never withdraws cooling the other still needs.

The critical override bypasses the curve, the hysteresis, the downward-ramp qualification and
the write-coalescing interval. Those exist to keep ordinary fan behaviour calm; none of them may
delay an upward response to a hot part.

### Fixed

Readings, limits, both tables, the regular check and the handover are those of Dynamic. What is
different:

- **Up.** At the *keep control* temperature of the CPU, 90 °C, or 3 °C below that of the GPU, both fans
  go to 5000 RPM with that reading, and stay there for at least 30 seconds
  (`HeatBringsBothFansToFullSpeedWithThatReading`). On the reference part that is a GPU of 84 °C in
  Balanced and in Custom with the GPU on Medium or High, and of 72 °C in Silent and in Custom with the
  GPU on Low. The 3 °C are BladeControl policy, not a number of the device: a Fixed speed can be low,
  and slow fans need time before the temperatures that hand the fans back. In one run in Balanced, 30
  seconds after 5,000 RPM was asked for, fans that had been set to 2,000 RPM were at about 3,100 and
  3,200 RPM. The temperatures that hand the fans back are the same as for
  Dynamic (`TheGraphicsCardMovesFixedThreeDegreesEarlierThanDynamic`), and so is the start. In Silent
  and Custom a Fixed can therefore start with the GPU at 72 to 74 °C, and its first cycle then raises
  the fans (`AWarmLaptopStillStartsFixed`). In Balanced a start is refused from 80 °C, so that cannot
  happen there, except while the driver still reports the lower limits. After a
  start in Custom with the GPU on Medium or High it is 72 °C at first, until the driver has named the
  higher limits a second time. That normally takes about five seconds, however hot the CPU is. Until
  then the lower row of the GPU table also decides when the fans are handed back
  (`RightAfterTheStartTheLowestLimitRaisesTheFans`, `AHotProcessorDoesNotHoldBackTheHigherLimits`).
- **Back.** After three cool readings in a row they return to the chosen speeds in one step
  (`CoolerFansGoBackToTheChosenSpeedsInOneStep`, `ItTakesThreeCoolReadingsInARow`). Cool means the CPU
  at 85 °C or less and the GPU 3 °C below its *release* temperature or less: on the reference part
  81 °C where full fans begin at 84 °C, and 69 °C where they begin at 72 °C.
- **Too often.** The third time within 10 minutes ends Fixed: its speed is too low for the work. That
  is a stop like one from the user and no emergency. The laptop gets its fans, nothing is locked, and
  Fixed can be chosen again (`TheThirdTimeEndsFixedWithoutALock`). A time counts if the fans really had
  to be raised, and if a reading five seconds or more after its first hot one is hot again; a pause
  starts the five seconds anew. So a single jump or a sleep never counts, and a load that jumps again
  and again does (`SingleJumpsNeverEndFixed`, `HeatOnBothSidesOfAPauseDoesNotCount`,
  `ALoadThatJumpsEveryTenSecondsEndsFixed`). A Fixed of 5000 RPM on both fans cannot be raised and never
  ends this way (`HeatNeverEndsAFixedOfFullSpeed`).
- **An emergency for temperature** hands the fans over at the same temperatures and in the same cycle as
  in Dynamic, but it locks nothing and saves nothing (`HeatLocksDynamicAndNotFixed`). The state is
  `Stopped`, and the status says why with the word `Emergency`. Once the laptop is cool enough, Fixed,
  Firmware and Dynamic can be chosen again. A fixed speed can simply be too low for the work, and that
  says nothing against a new one. If the laptop did not confirm that it has the fans, the state is
  `Faulted`, and Stop tries again (`HeatWithoutAConfirmedHandoverIsAFaultUntilAStopWorks`). Missing
  readings, a laptop that does not answer and BladeControl's own errors lock Fixed like Dynamic. So
  wherever this document says that heat alone locks, it means Dynamic, with the switch from *Emergency
  handoff* as it is.
- **A new speed** starts that count anew. While heat holds the fans up nothing is written for it; it
  counts as soon as the laptop is cooler (`ANewSpeedStartsTheCountAnew`,
  `ANewSpeedWhileTheFansAreRaisedCountsLater`).
- **The status** says `Stopped` while Fixed is on, because `Running` means Dynamic. Its field
  `FixedProtection` says whether Fixed is watched, which speeds were chosen, whether heat holds the fans
  up and because of which chip, and when and why BladeControl ended Fixed without a lock: heat that
  raised the fans too often (`Heat`), heat that made the laptop take over (`Emergency`), a pause or a
  change from outside (`EveryStatusSaysWhatIsDoneForFixed`). `runtime status` shows the same.

There is one control loop at a time, for Dynamic or for Fixed. Each press of Fixed or Firmware waits
for the cycle that is running, ends the loop, does its work, and starts the loop again if Fixed is on
then, also when the press failed (`EveryPressWorksInTurnWithoutWaiting`,
`APressDuringTheCycleThatEndsFixedAfterAPauseWorks`, `AFirmwareThatFailsLeavesFixedWithALoop`). No
temperature is judged during such a press, which can take a few seconds.

**A Fixed that only may be on is not watched.** That is how it ends when the laptop confirmed neither a
new speed nor the way back to Auto, and when a handover was not confirmed. BladeControl does not know
then who has the fans, and writes nothing until somebody asks: a Stop tries again, and so does Firmware
unless the service is `Faulted`. Only after a pause it tries by itself for a short time (rule 5). The
status says that nobody watches
(`AFixedThatCouldNotBeTakenBackIsNotWatched`, `AFirmwareThatGivesBackOnlyOneFanEndsTheWatch`,
`AnEndByHeatThatIsNotConfirmedLetsEveryStopTryAgain`). A Fixed that is chosen there is a new one, with
the checks of a start (`FixedChosenAgainThereIsANewFixed`).

### A change that could end the session is refused

While Dynamic runs or Fixed is watched, a change of mode or Custom levels through BladeControl is
refused before the first write if it could end the session. Nothing on the laptop changes, the session
goes on, nothing is locked, and the answer gives the reason. That covers the app, the command line and
everything else that asks the service.

| Refused when | Until |
|---|---|
| the CPU is at 90 °C or more | all its readings of the last five seconds were below 90 °C |
| the GPU is at the *keep control* temperature of the lowest limits known for the part or more: 75 °C on the reference part, in every mode | all its readings of the last five seconds were below that |
| a temperature is missing, implausible or older than two seconds | the next good reading |

The GPU number is the same for every target. After a change to the lower row it leaves 2 °C before
the session hands back, and after any change the lower row can count for as long as the driver still
reports it. What the session already knows as in use may be asked for again at any temperature. A level
that other software has set and the session does not know yet is judged like a change. The runtime
status carries the same verdict at every moment. Without a session no mode and no level is refused for
heat (`WithDynamicOffAWarmLaptopTakesEveryChange`).

This does not cover everything: see *Changing performance mode during a session* in
[known limitations](known-limitations.md).

### The watchdog

Every five seconds BladeControl re-reads both zones and confirms two things: that it still holds
Manual in both, and that the performance mode is still the one the limits were derived for. If
firmware or another application has taken both fans back, the session ends and nothing is written. If
only **one** fan is found in Auto, that is an emergency: BladeControl tries to give both back, and the
lock stays until Windows restarts. After a pause of the laptop neither locks, and neither does it if the
same read shows another mode: see *A pause of the laptop does not lock* and *A change from outside does
not lock* below.

What happens after an odd answer stands in *One odd answer is not enough* below.

The mode check is there because the GPU thermal limits are derived from the mode's thermal
target — 87/89/92 in Balanced, 75/77/80 in Silent, one or the other in Custom. A mode change from
outside leaves the fan mode untouched, so ownership would look intact while the ladder used limits
that no longer describe the machine. The limits are therefore derived again, as described above, and
the session normally continues. It ends if the new mode does not qualify, and it may also end if the
laptop or its limits cannot be read after the change. After a change from outside that normally locks
nothing. A change made through BladeControl, including one to the CPU or GPU level inside Custom, does
not wait for the watchdog: the limits are derived again before the change is reported as applied.

In Custom the watchdog also asks the driver for its GPU limits, once those from the start or the last
change are confirmed. It does not read the levels for that, so it costs no exchange with the laptop, and
it takes no temperature that is judged. If the limits differ from the last answer, the levels are read
from the laptop once, so that a stop leaves the ones that are on. Neither can end the session
(`ADriverThatDoesNotAnswerWellEndsAndMovesNothing`, `LevelsThatCannotBeReadEndNothingAndAreReadAgain`):
without an answer of the driver nothing moves, and the next check asks again; if the levels cannot be
read, each further check tries again. The event list has a line for each step. A change that moves no
limits, of the CPU level alone or between GPU Medium and High, is not noticed.

When a fan write has *just* read that same state, its observation may answer the deadline
instead of issuing a second identical pair — but only if its measured age is within one control
period. Ownership is never inferred from a write having succeeded, the pre-write observation does
not count, and the observation is discarded every cycle.

### A new fan target is verified

A fan write of the control loop that succeeds normally issues eight HID exchanges:

```
0x0D82 ×2   ownership still Manual, zones agree, mode known
0x0D01 ×2   the write, echo-validated
0x0D81 ×2   firmware-reported fan state equals the commanded target
0x0D82 ×2   ownership still held, zones still agree
```

What happens after an odd answer to one of these reads stands in *One odd answer is not enough* below.

If one of these checks fails, BladeControl tries in the same cycle to give the fans back to firmware
Auto. One case is different: if the first two reads find both fans in Auto, in one known performance
mode, something else has them already. Nothing is written then, and the session ends as it does when the
regular check finds that (`FansFoundInAutoBeforeTheWriteAreLeftAlone`).

A new speed that the user chooses while Fixed is on is not such a write. BladeControl reads the whole
state of the laptop before and after it, which takes more exchanges. If it finds both fans in Auto, it
takes them again, because that is what was asked for, and goes on watching
(`ANewSpeedTakesFansBackThatOtherSoftwareHasTaken`). While heat holds the fans up it only reads.

### One odd answer is not enough

The laptop answers one question at a time, for every program. Two kinds of answer say nothing about the
fans, so BladeControl asks again before it acts on them. An order is never sent twice, whatever its
answer is (`AForeignAnswerToAnOrderIsRefusedAtOnce`).

The real fan speed is the exception: it is only shown, so it is asked once. While Dynamic or Fixed is
on, one fan is asked after a control cycle that leaves time for it, at most every 2 seconds. Otherwise
both are asked right after the performance state was read for the app or the command line. Then too it is
at most every 2 seconds. An answer that took longer than 60 ms, or three failed questions in a row, stop
the asking for 30 seconds (`OneSlowExchangePausesTheReading`,
`ThreeFailuresInARowPauseTheReadingForThirtySeconds`). After a sleep or another standstill nothing is
asked for 15 seconds, and a speed from before a sleep is forgotten. An error with this number never ends
Dynamic or Fixed. A question that hangs holds up the control loop like any other question to the laptop.
After a foreign answer the last good speed stays, with its age. An empty answer reads as 0 RPM. That is
shown only when both fans read 0 twice in a row, 2 to 60 seconds apart
(`TwoReadingsOfZeroMustLieTwoToSixtySecondsApart`).

- **A foreign answer** belongs to another request, normally of another program: its checksum is right,
  but it carries another transaction ID. The question is asked again after 10 ms and then after 40 ms,
  each time with a new number. The third foreign answer counts as a failed read. There are limits for the extra questions
  of one operation: 4 in a fan write, 4 in one reading of the whole state, and 12 in a handover together
  with the performance state that is put back. Every other fault, such as *busy* with our own number, a
  wrong checksum or an error of Windows, is a failed read at once
  (`AForeignAnswerIsAskedAboutAgain`, `EveryOtherFaultIsRefusedAfterOneRequest`,
  `AFanWriteAsksAgainFourTimesInAll`, `AHandoverAsksAgainTwelveTimesInAll`).
- **An empty answer** is our own question, marked as a success, without values. It passes every check
  and reads as Balanced and Auto, as the level Low or as 0 RPM. In the regular check and in a fan write,
  a pair of answers that would end the session is asked for once more. Everywhere else, an empty answer
  about a mode or a level is asked about once more if BladeControl last knew something else there. The
  second answer counts. If the second question fails, the read has failed; in the regular check the
  fans are then handed over, and that normally locks. After a fan write the first answer counts then.

So one odd answer to a question normally ends nothing, refuses nothing and locks nothing
(`OneOddAnswerAnywhereChangesNothing`). Two things stay:

- A foreign answer to an order counts as a failed order. In a fan write that ends the session, and that
  normally locks.
- An empty answer is believed where Balanced and Auto, or Low, was what BladeControl last knew. If the
  laptop has moved on since, a change of the mode can be refused because of it; nothing is written then
  (`AnEmptyAnswerIsBelievedWhereItFitsWhatWasKnown`).

The event list has a line for every question, and it says when an answer was foreign. Questions of the
app's regular look and questions for the real fan speed have no lines.

---

## Giving ownership back

A handover is the try to give both fans back to firmware **Auto**. Besides the cases in rule 1, one may
come when Fixed or Dynamic fails while taking the fans, when **Firmware** is chosen, and when the
service finds a fan in Manual at its start.

"Stop" below means the request to the service that Stop in the app and the command `stop-thermal` both
send. The app offers Stop only while the service says `Running`, `Faulted` or `EmergencyHandoff`. While
Fixed is on, and after a Fixed that failed and left a fan in Manual, the service normally says
`Stopped`. The app then offers **Firmware** and no Stop; a Stop can be sent with `stop-thermal`.
(`EveryNonStoppedStateGatesStaticWrites`, `DynamicCannotBeStartedWhileFixedIsInForce`,
`AFixedThatFailsInManualIsRememberedAndFirmwareEndsIt`. Read in the code, not shown by a test: the app
offers no Stop in `Stopped`.)

### The rules

1. **BladeControl tries to give the fans back.** While Dynamic or Fixed holds the fans, a Stop and an
   orderly end of the service each try to give them back. That also holds for a Fixed that follows a
   finished Dynamic. With Fixed on, the app normally offers **Firmware** and no Stop: Firmware tries it
   too, and so does `stop-thermal`. An emergency of Dynamic or Fixed tries it too, and so does the end
   of a Fixed that was raised too often.
   (Stop: `NormalStopReturnsAutoBeforeRestoringPerformance`,
   `StandaloneFixedFanProfileIsRecoveredOnRuntimeShutdown`,
   `FixedAfterAFinishedSessionIsReturnedToAutoOnStop`. End of the service:
   `TheEndOfTheServiceTriesOnceInAll`, `FixedAfterAFinishedSessionIsReturnedToAutoOnDispose`.
   Firmware: `DynamicCannotBeStartedWhileFixedIsInForce` for the app,
   `FirmwareGivesBackASingleFanAndOpensTheRestAgain` for the service. Raised too often:
   `TheThirdTimeEndsFixedWithoutALock`. Emergency:
   `TwoMissingSensorSamplesCauseOneEmergencyHandoff`,
   `LastingHeatAtTjunctionCausesAnEmergencyHandoff`, `AFailedWatchdogReadStillWritesAuto`.)
2. **The fans come first.** The step that puts the performance state back runs only after both fans
   were read in Auto. If that step still finds both in Auto and then has to undo its own write, the
   undoing never puts a fan into Manual, also if other software has taken one in that moment. If it
   writes the mode again, each of these writes carries Auto for its fan. If only levels are undone,
   nothing is written to the fans.
   (Dynamic: `AutoRecoveryFailurePreventsAllFurtherWrites`. Fixed:
   `FailedStandaloneAutoShutdownIsTriedOnceMoreDuringDispose`. Firmware:
   `FirmwareThatFailsForASingleFanCanBeChosenAgain`. The undoing:
   `TheUndoingOfAFailedChangeNeverTakesAFan`,
   `AnUndoingThatWritesNoModeDoesNotCallTakenFansRestored`, `AnEndNeverPutsAFanIntoManual`,
   `AnEmergencyLeavesTheFansWithTheLaptop`, `FirmwareNeverPutsAFanIntoManual`,
   `AnEndByHeatNeverPutsAFanIntoManual`, and with nothing running
   `AChangeWithNothingRunningNeverPutsAFanIntoManual`.)
3. **Completed means confirmed.** A handover is reported as completed only after both fans were read
   in Auto. It may be reported as failed although they are in Auto.
   (Dynamic: `FailedAutoHandoffEndsInFaulted`, `StoppingDynamicWithAFailingHandoverEndsFaulted`.
   Fixed: `StoppingFixedWithAFailingHandoverEndsFaulted`. Firmware:
   `FirmwareThatFailsForASingleFanCanBeChosenAgain`. Start of the service:
   `AStartThatCannotGiveASingleFanBackEndsFaulted`.)
4. **One request is one try.** A failed write that was to give a fan back is not repeated in it. If
   that was the write for the first fan, the second fan is not tried. Another try comes only with a
   new request such as Stop or Firmware, at the end of the service, or at its next start. The one
   exception is a pause of the laptop, see rule 5. After a Stop
   whose handover failed the service is `Faulted`. The new try there is another Stop, which the app
   offers in that state.
   (`EachNewStopTriesAFailedHandoverOnceMore`, `AHandoverThatFailsInTheLoopEndsFaultedAndLocked`,
   `FailedAutoRecoveryStopsAfterFirstFailedRecoveryWrite`,
   `FirmwareThatFailsForASingleFanCanBeChosenAgain`, `TheEndOfTheServiceTriesOnceInAll`,
   `AStartThatCannotGiveASingleFanBackEndsFaulted`, `AStartGivesBackASingleFanAndKeepsTheMode`. For the
   app: `EveryNonStoppedStateGatesStaticWrites`. Read in the code, not shown by a test: in `Faulted` the
   app does not offer Firmware, and the service refuses it.)
5. **A new Stop is a new try.** After a handover of Fixed or Dynamic that was not confirmed, each new
   Stop tries once more, and so does an orderly end of the service, once in all. If a Stop of Fixed got
   Auto confirmed and only restoring the performance state failed, a new Stop writes nothing. A Stop of
   a session that has nothing to hand over keeps the reason that the status already gives, and does not
   report a failed handover. One exception: if the performance state from before was not put back and a
   later read did not confirm Auto, the status says after the Stop that Auto was not confirmed.
   After a pause ended Dynamic or Fixed, a new Stop goes on trying until the last answer of the laptop
   is both fans in Auto and both zones in one mode. That also covers a performance state that was put
   back in one zone only.
   After a pause BladeControl also repeats that Stop by itself, every 2 seconds, until the laptop has
   the fans or until 15 seconds after the ending or the last pause, whichever is later. Tries that
   have run out do not begin again after a later pause. Such a try puts back what a Stop puts back, so
   also the performance mode from before, over a change that was made in those seconds. It never does
   so after an emergency, after an end by heat or after a change of the clock, and it never starts
   Dynamic or Fixed again. See *A pause of the laptop does not lock*.
   After a change from outside ended Dynamic or Fixed, each new Stop goes on trying in the same way, but
   BladeControl does not try by itself (`WithoutAnAnswerEveryStopTriesAgainAndNobodyByItself`).
   (`EachNewStopTriesAFailedHandoverOnceMore`, `AStopTriesAgainAfterADynamicThatFailedToStart`,
   `TheEndOfTheServiceTriesOnceInAll`, `AFailedRestoreAfterAConfirmedHandoverIsNotTriedAgain`,
   `AStopAfterAStartThatGaveTheFansBackKeepsTheReason`,
   `AStopKeepsInTheStatusThatALaterReadDidNotConfirmAuto`,
   `AHandoverThatFailsInAStartWithoutOwnWritesIsTriedAgain`,
   `WithoutAnAnswerAfterAPauseEveryStopTriesAgain`, `AModeThatWasPutBackHalfwayIsRepairedByStop`,
   `EveryStopTriesAgainUntilTheLaptopHasTheFans`)
6. **Neither Dynamic nor Fixed fights for the fans.** If the regular check, or the read before a fan
   write of the control loop, finds both fans in Auto, in one known performance mode, the session ends
   without a handover, and a later Stop writes nothing. The status goes on naming the real reason, and
   the Stop says that nothing was handed over. If that read also shows another mode than the session's,
   the session ends the same way, and it is no fault. Only a new speed that the user chooses takes
   them again, if it comes before the loop has noticed: see *A new fan target is verified*.
   (`ExternalManualToAutoChangeStopsWithoutFightingController`,
   `AStopWritesNothingOnceOtherSoftwareHasTakenTheFans`,
   `AStopAfterOtherSoftwareTookTheFansKeepsTheReason`,
   `FansThatOtherSoftwareTookAreAFaultUntilTheServiceStartsAnew`,
   `AnotherModeAndBothFansInAutoIsNoFault`)
7. **A Stop does not open the lock.** That also holds for a Stop that works after an emergency. A Fixed
   speed that was asked for earlier and had to wait for its turn is refused as well, and nothing is
   written, if the runtime was locked or has failed meanwhile, or if Dynamic has started.
   (`AStopThatWorksAfterAnEmergencyKeepsTheLock`,
   `AFixedThatWaitedWhileTheRuntimeWasLockedIsNotWrittenAnyMore`,
   `AFixedThatWaitedForItsTurnIsNotWrittenAnyMore`)
8. **Firmware takes a single fan too.** That one fan is in Manual and the other in Auto is no reason to
   refuse it, as long as both performance modes are known and the service says `Stopped` (no Dynamic,
   no fault, no lock). With an unknown mode it writes nothing. Once both fans were read in Auto,
   Firmware ends Fixed even if BladeControl cannot write the CPU level from before Fixed. Fixed is not
   called over if a reading right after that finds one fan in Manual again. After a pause that is a
   fault, and Stop tries again (rule 5).
   (`FirmwareGivesBackASingleFanAndOpensTheRestAgain`, `AutoIsAcceptedWhenTheFansDiffer`,
   `UnsafeCurrentModeCombinationStopsBeforeSet`,
   `AutoIsStillRefusedWithoutAWriteInAnyOtherDifferingState`,
   `FirmwareEndsAFixedWhoseOldLevelCannotBeWritten`,
   `FirmwareDoesNotEndAFixedWhenAFanIsFoundInManualAgain`,
   `ALaterAnswerThatTakesTheConfirmationBackLetsStopTryAgain`)
9. **The start of the service clears up.** A service that finds a fan in Manual at its start tries once
   to give both back. It looks twice before it believes that there is none. If one of these looks fails,
   it does not start. The performance mode is normally kept, or becomes Balanced if the two zones report
   different ones. If it finds an unknown performance mode there, it writes nothing and does not start.
   (`AStartGivesBackASingleFanAndKeepsTheMode`, `AStartGivesFansBackInBalancedWhenTheModesDiffer`,
   `AStartThatCannotGiveASingleFanBackEndsFaulted`,
   `AStartInAnyOtherStateIsRefusedWithoutAWrite`, `AnUnknownModeInOneOfTwoLooksRefusesTheStart`)

### The usual course

Normally the performance state from the start returns, or the one chosen in BladeControl since: the
mode and, for Custom, the CPU and GPU levels. A session normally also keeps a mode chosen elsewhere,
once its regular check has seen it, and levels set elsewhere inside Custom, once other GPU limits have
shown them and they were read (`TheEndKeepsWhatIsReallyOn`, `AModeFromOutsideThatWasTakenInIsKept`).
Levels that BladeControl cannot write are not kept; the event list says so. Restoring can fail or be
left out, and the laptop may then stay in another mode, for example Balanced. After a handover that
was not confirmed the fans may stay at their last speed, and BladeControl may not notice what other
software does with them. A new try may then write over what that software has set, both the fan mode
and the performance mode. So may the undoing in rule 2. After a crash the fans may stay in Manual until
the service starts again and tries.

### Emergency handoff is success, not failure

An emergency handoff of Dynamic or Fixed that reached verified firmware Auto is reported as
`EmergencyHandoff`, distinct from `Faulted`
(`SuccessfulAutoHandoffEndsInEmergencyHandoffNotFaulted`). The one exception is heat that ends Fixed: that
is no lock, and everything below does not hold for it (see *Fixed*). The protection working is not the same
event as the protection being unable to run, and conflating them made a correct safety action look
like a broken runtime.

If the laptop cannot be read first, Auto is normally still written once, and a read afterwards decides
(`AFailedWatchdogReadStillWritesAuto`).

The runtime latches in that state and will not resume on its own
(`HeatDoesNotAutomaticallyRestartThermalControl`). The lock stays until Windows restarts.
If the emergency handoff itself was not confirmed, the state is `Faulted`. A later Stop that works
turns that into `EmergencyHandoff`, and the lock stays (`AStopThatWorksAfterAnEmergencyKeepsTheLock`).

In `EmergencyHandoff` the service still says who has the fans, and writes nothing for it
(`AfterAnEmergencyTheServiceStillTellsWhoHasTheFans`,
`AfterAStartThatFoundTheLockTheServiceTellsWhoHasTheFans`). The performance state and the full
diagnostic reading stay refused, and the temperatures are read as before. In `Faulted` the question who
has the fans is refused too (`AFaultStillRefusesToReadTheFans`). `runtime stop-thermal` and `runtime perf`
ask it before they say that the laptop controls the fans, because other software may have taken one
since (`TheLaptopIsNamedOnlyWhenConfirmed`, `AfterAnEmergencyPerfNamesTheLaptopOnlyAfterALook`).

A new start of the service is locked again for the same reason, whether the service failed, was
restarted by hand or was updated (`ANewStartAfterAnEmergencyIsLockedForTheSameReason`). It first gives
back a fan it finds in Manual. If it cannot read the laptop or give the fans back, it is `Faulted`,
with the lock (`AStartThatFailsKeepsTheLockAsWell`). If the service itself fails, Windows normally
starts it again, but may leave it stopped if it keeps failing.

The service remembers the lock in a registry key that Windows keeps only in memory and drops when it
restarts (`TheKeyIsOneThatARestartOfWindowsRemoves` shows the kind of key; on 27 December 2026 a restart
of Windows ended the lock of a real emergency on the reference laptop, with a test version). Nothing else
is stored about the lock. [The record](runtime-core-v1.md#the-record), if it is switched on, may tell of
the emergency, but the service never reads it to decide anything. The fans are handed over before the
key is written
(`TheFansAreHandedOverBeforeAnythingIsSaved`). If it cannot be written or read, the handover and the
start work all the same, and the event list says so. After a failed write the next start may be open;
after a failed read this one is (`AKeyThatCannotBeWrittenChangesNothingButTheEventList`,
`AKeyThatCannotBeReadLeavesTheStartAsItIsToday`).

A fault without an emergency locks only the running service. That is how it ends when other software
has taken both fans, whether the regular check or the read before a fan write of the control loop finds
it: nothing is saved, and a new start is open (`ANewStartAfterAnythingElseIsOpen`,
`FansThatOtherSoftwareTookAreAFaultUntilTheServiceStartsAnew`). It is an emergency instead, and the
lock stays until Windows restarts, if one of the two finds only one fan in Auto, or if the fans are
taken in the middle of such a write, so that the check after it fails. If the same read shows another
mode, it is neither a fault nor an emergency: see *A change from outside does not lock*.

Whether heat locks Dynamic is one switch in the code: the constant `HeatLocksDynamicByDefault` in
`BladeRuntime`. It is on, so heat locks Dynamic, and this document describes that
(`WithoutTheParameterHeatLocksDynamic`). There is no setting for it, and only tests turn it off. With the
switch off:

- Heat ends Dynamic in the same cycle and with the same writes
  (`HeatHandsOverWithTheSameCallsAsWithTheLock`), but nothing is locked and nothing is saved. The state
  is `Stopped`, and `DynamicEnding` says `Emergency`. Dynamic, Fixed and Firmware can be chosen again
  (`HeatLocksDynamicAndNotFixed`), and a start still needs a laptop that is cool enough
  (`ALaptopThatIsStillHotRefusesTheNextStart`).
- If the laptop did not confirm that it has the fans, the state is `Faulted`, and each new Stop tries
  again (`HeatWithoutAConfirmedHandoverIsAFaultUntilAStopWorks`).
- Heat no longer stands in the way when a pause or a change of the clock excuses something else, as in
  Fixed (`HeatRightAfterAPauseIsNotExcused`, `AClockThatWasChangedExcusesNothingElse`).
- Missing readings, a laptop that does not answer, a single fan in Auto and BladeControl's own errors
  lock as before, and a lock that was saved still locks the next start
  (`ASavedLockStillLocksTheNextStart`).

### A pause of the laptop does not lock

A sleep can cut a reading or a command in two, and a laptop that has just woken may not answer yet.
What comes back then looks like a failure and is none. Dynamic or Fixed still ends, and the fans are
handed over at the same moment and in the same way as without a pause
(`TheHandoverIsTheSameWithAndWithoutAPause`). But nothing is locked, nothing is saved, and it can be
started again (`AReadingThatIsCutInTwoDoesNotLock`,
`ASensorThatFailsRightAfterWakingDoesNotLock`, `ARegularCheckThatIsCutDoesNotLock`,
`AFanWriteThatIsCutDoesNotLock`, `ALookAfterAChangeFromOutsideDoesNotLockAfterAPause`,
`ASecondLookAtTheLimitsDoesNotLockAfterAPause`). A start that is cut is refused, and can be tried again
(`AStartThatIsCutIsRefused`).

BladeControl knows a pause from itself. A thread of its own beats every 0.25 seconds from the start of
the service to its end. More than 0.5 seconds without a beat is a pause, whether the laptop slept or was
too busy to let BladeControl run. A sensor or a driver that is slow does not stop the beat, so it locks
as ever (`ASensorThatFailsWhileBladeControlRunsLocks`). A pause counts if it ended no more than 15
seconds before the trouble began, or later, up to the moment the cause is found. The trouble begins with
the cycle, the command or the start it falls into, and with the first of two failures where it takes two.
A pause that comes only during the handover excuses nothing. One case is different: a fan write that
fails, also at a start, hands the fans over in the same step, and there a pause anywhere in that step
counts.

A pause excuses none of these:

- **Heat in Dynamic.** An emergency for temperature, and any trouble while a chip is hot. The GPU is hot
  with one value at the hardware slowdown limit in force, and the CPU only with the tenth reading in a
  row at 95 °C or more. The newest value has to be no older than two seconds
  (`HeatRightAfterAPauseIsNotExcused`, `ACpuThatStaysHotCountsAgainstAPauseInDynamic`). A CPU that jumps
  there for a moment right after waking does not count (`AHotMomentOfTheCpuDoesNotCountAgainstAPause`).
- **BladeControl's own errors**, in Dynamic and in Fixed (`ABrokenRuleRightAfterAPauseLocks`,
  `AnUnexpectedErrorRightAfterAPauseLocks`).

These lock. In Fixed heat locks nothing, so it does not stand in the way either: a reading or a command
that the pause has cut is excused there however hot the laptop is. One more exception in Dynamic: if the
mode or a level was also changed from outside, that can still excuse heat below what counts as real heat
there (`HeatAfterASleepAndAChangeDoesNotLock`). See *A change from outside does not lock*.

How it ends depends on the last answer of the laptop. If that is both fans in Auto and both zones in
one mode, the state is `Stopped`, also when the performance state could not be put back; the event
list then names it (`AModeThatCouldNotBePutBackIsNamedAndIsNoFault`). If not, the state is `Faulted`,
without a lock, and each new Stop tries again (rule 5). BladeControl tries by itself too: every 2
seconds, and no longer than 15 seconds after the ending or the end of the last pause. While the
laptop only wakes for a second now and then, BladeControl goes on trying in such slices. Tries that have
run out do not begin again after a later pause
(`ALaptopThatAnswersLateGetsItsFansBackWithoutAPress`,
`ALaptopThatNeverAnswersEndsTheTriesAndALaterStopTriesAgain`,
`AwakeForOneSecondInThirtyTheTriesGoOnInEachSlice`,
`TriesThatHaveRunOutDoNotBeginAgainAfterALaterPause`). Meanwhile the state stays `Faulted`, and a try
of its own that fails does not change the reason. A Stop is one more try, and Dynamic, Fixed and
Firmware are refused as in every fault
(`APressBetweenTwoTriesIsRefusedAndTheTriesGoOn`,
`AStopBetweenTwoTriesTriesAtOnceAndTheOthersGoOn`). The end of the service ends the tries with one more
(`TheEndOfTheServiceIsOneMoreTryAndStartsNoLoop`). After real trouble nobody tries by itself
(`AfterHeatNobodyTriesByItself`, `AfterAnEndByHeatNobodyTriesByItself`,
`AfterAChangeOfTheClockNobodyTriesByItself`). The event list says how long BladeControl was
interrupted, and the status says in `DynamicEnding` when and why BladeControl ended Dynamic by itself
(`EveryStatusSaysWhenAndWhyAPauseEndedDynamic`). The same holds for a Stop of Dynamic that a pause cuts
(`AStopThatIsCutLeavesNoFaultThatStopCannotClear`), for a Stop of Fixed, for Firmware once both
fans were read in Auto, and for a press of Fixed or Firmware that a pause cuts at or after its first
write, if neither the press nor the way back to Auto was confirmed and nobody watches Fixed any more
(`APressThatAPauseCutsIsTriedAgain`, `ACutSpeedThatLeavesBothFansInManualIsTriedAgain`). A Firmware
that is cut before its first write, or that leaves both fans of a watched Fixed in Manual, leaves it on
and watched, and Firmware or a Stop can be sent again
(`AFirmwareThatAPauseCutsAndThatLeavesBothFansLeavesFixedWatched`,
`APauseInAnyExchangeLeavesTheFansBackOrAStopThatTriesAgain`,
`HoweverLongTheLaptopIsSilentAStopEndsFixed`). If a pause cuts only the read before Firmware puts the
performance state back, the event list names a state that was not put back, but not the interruption.
Without a pause, a Stop of Fixed or a Firmware that cannot put the performance state back can still
end in a fault that lasts until the service starts anew (`AFailureLongerAfterAPauseEndsAsEver`).

If both fans are found in Auto after a pause, the laptop may have taken them while it slept. Nothing is
written, and the state is `Stopped` (`FansThatTheLaptopHasAfterWakingAreNoFault`).

A change of the computer's clock can make a new reading look older than two seconds. If it took less by
the running clock and has both values, that does not lock either, and the event list names the clock. In
Dynamic it locks all the same while a chip is hot, as described above for a pause. The change of the
clock excuses nothing else (`AClockThatIsSetForwardInsideAReadingDoesNotLock`,
`AClockThatWasChangedExcusesNothingElse`).

All this was tested with a simulated clock, simulated sensors and a simulated laptop.

With the laptop in control of its fans, BladeControl was observed on one laptop across two real sleeps, of
about 45 seconds and about 17 minutes. The service went on by itself, gave the laptop no order, and showed a
new fan speed about 25 seconds after waking. With Dynamic on, Windows went into standby twice by chance, for
3 minutes 20 seconds, on battery, and for 28 seconds. BladeControl was not paused in it: Dynamic read the
temperatures at least every 1.1 seconds and kept control of the fans, so they went on turning in standby.
**A longer sleep with Dynamic on, one that pauses BladeControl, and any sleep with Fixed on were not
tried.** That was tested with a simulated laptop only.

### A change from outside does not lock

Where heat locks here, it locks Dynamic. It ends Fixed without a lock, with the word `Emergency` in the
status instead of `OutsideChange`.

A keyboard shortcut or another program can change the mode, or a level inside Custom, while Dynamic or
Fixed holds the fans. On a warm laptop that can end the session. The fans are then handed over at the
same moment and in the same way as ever (`TheHandoverIsTheSameAsBeforeTheRule`), but nothing is locked,
nothing is saved, and it can be started again once the laptop is cool enough. That holds when all three
of these are true:

1. **Something outside changed the mode or a level.** The session knows of such a change that is not over
   yet, or a read that belongs to the ending shows it: both zones in known modes, and at least one not in
   the mode of the session, or in Custom another GPU level. In such a read another CPU level alone does
   not count: it moves no GPU limit, no check notices it by itself, and it may be hours old
   (`HeatLongAfterAChangeOfTheCpuLevelCountsAsHeat`). It does count once BladeControl takes it in: when a press
   in BladeControl asks for just that level, or when the levels are read because the driver named other
   limits. What the fans say does not matter. While it is not certain what a change made in BladeControl
   has done, nothing counts as one from outside. A press that got no answer to its first read has written
   nothing and does not stand in the way (`AChangeBeforeAPressWithoutAnAnswerDoesNotLock`).
2. **The ending comes from it.** That is heat in a cycle (`LowerLimitsOfTheNewModeDoNotLock`,
   `ALevelInsideCustomDoesNotLock`), a look at the limits because of the change
   (`TheLookRightAfterTheChangeDoesNotLock`, `ALookThatConfirmsTheChangeDoesNotLock`), a state that could
   not be read right after it (`AStateThatCannotBeReadRightAfterTheChangeDoesNotLock`), or the read that
   shows it (`ACheckThatFallsIntoTheChangeDoesNotLock`, `AFanWriteThatTheChangeFallsIntoDoesNotLock`).
   For a fan write that is also so if only the speeds made it fail
   (`AnotherModeAndOtherSpeedsInAFanWriteDoNotLock`).
3. **It is not real heat, and a reading of that cycle was good for both chips.** That can be the reading of
   the cycle itself or the one of its look at the limits
   (`AGoodLookAfterACycleWithoutAGpuValueDoesNotLock`). Real heat is the CPU at
   95 °C or more for the tenth reading in a row, or the GPU at 89 °C or more, whatever the mode
   (`RealHeatStillCountsAsHeat`, `ASensorThatFailsInTheCycleAndInTheLookLocks`). A reading that was not
   good for both chips does not start that count of ten anew
   (`ABadReadingBetweenHotOnesDoesNotMakeThemHarmless`).

A change is over with the first good reading that has the GPU below the emergency point in force, 77 °C or
89 °C, once no limits wait to be confirmed. Heat after that locks as ever (`HeatLongAfterTheChangeCountsAsHeat`).
It is also over once BladeControl itself has written a change, whatever came of that one
(`HeatAfterAChangeMadeHereOnTopOfOneFromOutsideCountsAsHeat`, `AChangeMadeHereThatFailsLocks`), and with the end
of the session (`ANewSessionForgetsTheChange`).

A change to a mode with more power can heat the GPU before the regular check has seen it. The first read
of the handover shows it then, and that counts too (`HeatBeforeTheCheckHasSeenAChangeUpwardsDoesNotLock`).
If that read fails, nothing shows the change, and it locks
(`HeatCountsAsHeatWhenTheFirstReadOfTheHandoverFails`). The handover then puts back the mode that the session
knew. The event list names the mode that is on afterwards.

If the read after the writes of a start shows only half of the change, or also other speeds or a fan in
Auto, Dynamic does not start and Fixed is taken back (`AStartThatTheChangeFallsIntoIsRefused`,
`AFixedThatTheChangeFallsIntoIsTakenBack`). If the whole change falls into a start, the start is refused
before its first write, or its writes put the old mode back, or it works. When it works, each read of the
start is compared with the mode and the levels that the session begins with. If one of them shows another
mode or another GPU level, the change counts as not over from the beginning, so heat from it does not lock
(`NoCallOfAStartLetsAChangeLock`, `HeatAfterAStartThatAWholeChangeFellIntoDoesNotLock`). Real heat locks,
and so does heat after the change is over (`RealHeatAfterAStartThatShowsAChangeCountsAsHeat`,
`HeatLongAfterAStartThatShowsAChangeCountsAsHeat`).

A change before the first read of the mode or the level leaves no read that shows it, so the start is
simply judged in the new state. If that has lower limits, a GPU too warm for them is refused. If it has
higher limits and the driver still named the low ones, those count for about ten seconds, and heat in
that time can lock. A change that is taken back between two reads of the start is not seen either, and
heat from it can lock.

After a pause the rule of the pause is asked first, and then this one (`ASleepIsAskedFirst`,
`HeatAfterASleepAndAChangeDoesNotLock`).

These still lock: a look that finds an unsafe driver, an unclear card or no connection, or that throws
(`ALookThatFindsSomethingElseWrongLocks`, `AnUnsafeDriverInTheConfirmingLookLocks`), a sensor that fails
twice in the control loop, a regular check or a fan write without an answer
(`NoAnswerLocksAlsoWhileAChangeIsOpen`), and one fan in Auto or other speeds in the session's own mode
(`OneFanInAutoInTheSessionsOwnModeLocks`, `OtherSpeedsInAFanWriteInTheSessionsOwnModeLock`). A change that
is taken back before the next check leaves nothing that shows it, so heat from it locks. A Stop, a Fixed
and a Firmware never ask this rule.

If the laptop does not confirm that it has the fans, the state is `Faulted`, without a lock. Each new Stop
tries again, and BladeControl does not try by itself. The status says `OutsideChange` as the reason, in
`DynamicEnding` or for Fixed.

All this was tested with a simulated laptop, not on a warm one.

---

## The stress test

The stress test makes heat on purpose. It is not part of fan control: it only asks the service for its
state, the temperatures and the mode. It never writes to the fans, a mode or a level, and everything
above goes on as without it.

- **Who starts it.** Only a person, with Start test in the app or with the command `stress`. It does
  not start on battery, with Windows locked, without the service, in a fault or an emergency, with a
  Fixed that nobody watches, without both temperatures, or with the CPU at 80 °C or the GPU at 70 °C or
  more. The load on the processor does not start with CPU Boost either. While Fixed is on, the GPU has
  to be below 67 °C in Silent, in Custom with the GPU on Low, and when its own limits are not known.
- **Where the load lives.** In a program of its own, never in the service. Its threads have the lowest
  priority. The load needs a new permission at least once a second; without one it stops by itself. When
  the app or the command that started it ends, whatever the reason, Windows ends the load with it.
- **What heat does.** The load grows step by step. From 85 °C on the CPU it grows no more, from 88 °C it
  goes down, and one reading of 93 °C ends the test. That is 5 and 2 °C below the temperature where
  Dynamic and Fixed go to 5000 RPM, and 2 °C below the one that hands the fans back if it stays. The
  same distances count for the GPU, from its own limits.
- **What else ends it.** Its time is over, someone stops it, the laptop goes to battery, sleeps or is
  locked, the user signs out, the mode, the levels or the kind of fan control change (a new speed for a
  Fixed that is on does not), Dynamic or Fixed ends, a fault or an emergency, a missing temperature, a
  reading that took more than 1.5 seconds, or 2 seconds without an answer of the service. It also ends
  when the app has not been heard for 3 seconds, or none of its windows is on the screen for some
  seconds.

**It is no promise.** A chip can heat up faster than the next reading comes, so a test can still bring
Dynamic or Fixed to its limits, and in Dynamic such an emergency locks as always. Full strength is one
thread for each core. It is not the hottest load that is possible, and a good test does not prove that
the cooling is enough for every program.

**What was tried.** On one Blade 16 with an i9-13950HX, on mains, in Balanced, with the laptop in control of
its fans: load on the processor only, 2 minutes. The CPU was at about 75 °C, at most 79 °C in single
readings. After the app was ended at full strength the load was gone within 0.2 seconds; after the command
line tool that had started it was frozen at 10 % strength, after 2.8 seconds; that one was measured with a
test build on .NET 8. With Fixed at 5,000 RPM, also in Balanced: load on the processor for 84 seconds, the
last 16 of them at full strength. The CPU was at about 54 °C, at most 65 °C in single readings. A new speed
for Fixed, 4,500 RPM, did not end the test. A change to Silent ended it: the load was gone within 0.1
seconds, and Silent was on within 0.7 seconds. Fixed went on. **Not tried on a laptop:** the load with
Dynamic on, with a Fixed slower than 4,500 RPM, in Silent and in Custom, a test that heat or missing
temperatures end, a change of the cooling during a test, a sleep during a test, and an app that stands
still, or Exit, while there is load. Those rules were tested with a simulated laptop only.

**There is no load on the graphics card in this version, for no laptop.** It was tried on 29 December 2026
on the same laptop, with a test version, in Balanced, with the laptop in control of its fans. Alone it ran
for 4 minutes and ended on command. But the card heats the processor too: the CPU stood at 85 to 88 °C for a
long time, and the load had to be lowered again and again. Together with the load on the processor, one
reading showed the CPU at 98 °C after about a minute, and our own test script ended the test before the
program could. That single reading is above the 93 °C at which a test ends. This load needs stricter limits
first.

---

## What the software will not claim

- **`0x0D81` is not a tachometer.** It returns the commanded target echoed back. Where the product shows
  it, it calls it the reported fan state, never the real speed. The real speed comes from another
  question, `0x0D88`. It is only shown: no rule of Dynamic, Fixed or the watchdog uses it. So if the
  laptop accepts a speed and a fan does not follow, none of them notices. The temperatures still count:
  heat raises the fans and hands them back as described above.
- **The status report labels history as history**
  (`StoppedRuntimeStatusLabelsDiagnosticValuesAsHistorical`). While neither Dynamic runs nor Fixed is
  watched, it normally presents the last thing observed. The app's windows may show fresh temperatures
  then. A Fixed that is watched has current readings (`AWatchedFixedIsShownAsCurrent`).
- **Absence is not zero.** A metric a runtime did not report is shown as not reported.

---

## Known limitations

- **Acquisition and actuation share a thread.** A newly observed critical temperature can wait behind an
  in-flight fan write, and a reading takes time itself. On the reference machine one reading took up to
  about 1.2 seconds; sometimes most of it was for the CPU, sometimes more than half for the GPU. In two runs
  two readings were 1.4 and 1.5 seconds apart, both times while the mode was being changed. When Dynamic
  starts, its first two readings were also up to 1.4 seconds apart. At all other times it was up to about
  1.3 seconds. So where a single critical reading hands the fans back, it can come 1.5 seconds after the one
  before it. These are the longest times that were seen, not an upper limit. A handoff that needs several
  readings takes longer still. Three more things hold up a reading: a question from the app or the command
  line, a change of the mode or the Custom levels, and, while Fixed is on, a press of Fixed or Firmware,
  which can take a few seconds (see *Fixed* above). For the questions see *Scheduler* in [known
  limitations](known-limitations.md). Firmware slowdown and shutdown remain the backstop.
- **One validated machine.** See the hardware scope in the README. Everything above is validated
  on a single Razer Blade 16 (RZ09-0483).
