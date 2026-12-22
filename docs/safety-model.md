# BladeControl safety model

What BladeControl will and will not do to your machine's cooling, and why each rule exists.

This document is normative. If the code and this file disagree, that is a bug in one of them.

---

## The one-sentence version

BladeControl borrows fan control from firmware, holds it only while it can continuously prove
it still has it, and gives it back the moment anything is uncertain.

---

## What the software is actually controlling

BladeControl asks the Razer firmware to switch both thermal zones from **Auto** (firmware
decides fan speed) to **Manual** (BladeControl sets a target), then writes fan targets on a
500 ms cadence from a temperature curve.

It does **not** modify firmware, disable any thermal protection, or reach below the documented
Razer HID command set. The CPU's own throttling and the GPU's hardware slowdown and shutdown
remain fully in force at all times and are not BladeControl's to defeat — they are the backstop
that makes everything below merely the *first* line of defence rather than the only one.

---

## Taking ownership

A session may only begin if every one of these holds. Any failure refuses the start, leaves the
runtime `Stopped`, and sends **zero** writes to the hardware.

| Prerequisite | Why |
|---|---|
| CPU provider provenance is safe | PawnIO's driver is Authenticode-verified before its readings are trusted for a control decision |
| CPU package temperature present, plausible, fresh | A control loop without an authoritative CPU reading is guessing |
| GPU temperature present, plausible, fresh, from NVML | Same, and it must come from the authoritative provider rather than any fallback |
| Exactly one NVIDIA GPU selected deterministically | An ambiguous selection means the limits might belong to a different device |
| Razer HID management interface available | Without it there is no way to hand control back |
| **GPU thermal limits established** | See *GPU limits* below — there is no default threshold |

### Restoration state must be stable before ownership

The state a session promises to put back is read until the machine reports the same one **twice
consecutively**, symmetric across both zones, with at most three reads. No sleeps, no retry
loop.

A capture is six sequential HID GETs with no atomic firmware snapshot behind it, so it can
observe a state the machine was only passing through. Two differing captures establish that the
restoration state was not persistent across the read window. They cannot distinguish a brief
firmware transition from a read sequence that straddled one, and nothing in the code claims
they can — it refuses either way, because either way the captured state is not something to
promise to restore.

The fingerprint compared is exactly what restoration writes back: both zones' performance modes
and the CPU and GPU levels. Fan mode is deliberately excluded — it is never restored, so it must
not be able to destabilise an otherwise identical pair.

### The ownership gate is a fresh read, and it is last

Immediately before the first write, and after everything else has passed, BladeControl reads
both zones' performance and fan mode (two GET `0x0D82` exchanges). Both zones must agree and
both must report **Auto**.

That same read also confirms the stabilised performance modes are still current, closing the
window between adopting a restoration state and taking ownership without costing another read.

Nothing capable of refusing the start sits between that read and the first write.

---

## GPU limits: no threshold is ever assumed

GPU thermal thresholds are derived from what the device reports about itself — NVML T.Limit
specifications anchored by the live margin — and are accepted only when they match a **validated
thermal signature**: an exact GPU identity paired with the exact limits that identity was
observed to produce on real hardware.

A GPU with no validated signature, or one whose derived limits no longer reproduce it, yields
**no limits at all**. Dynamic refuses to start and sends zero writes.

Limits are discovered afresh at **every** qualification, because the anchor follows the
performance mode. A discovery that fails leaves no limits; the previous numbers are never kept as
a substitute, since they may describe a mode the machine has already left. One discovery reads
the driver up to three times, because the temperature can change between the two readings the
limits are derived from. Each attempt has to match a validated signature exactly.

There is deliberately no generic fallback. BladeControl previously handed off at a hard-coded
80 °C; on the reference RTX 4090 Laptop GPU that turned out to be the temperature at which the
hardware *shuts itself down*. A wrong assumed threshold is worse than no threshold, because it
looks like protection.

---

## Holding ownership

### The graded response

Heat is not a single cliff. Each sensor has its own ladder, and both are advanced every cycle
so neither can be starved by the other reaching a threshold first.

| CPU | Action |
|---|---|
| ≥ 90 °C | maximum validated fan target; keep control |
| ≤ 85 °C × 3 samples | release the override |
| ≥ 95 °C × 3 samples | hand back to firmware Auto |
| ≥ 100 °C × 1 sample | hand back immediately |

The GPU ladder is **not one table**. Its thresholds are derived from the thermal target the
driver is currently enforcing, and that target follows the performance mode, so the mode in
force decides the numbers:

| Mode | keep control ≥ | release ≤ × 3 | firmware Auto ≥ × 3 | immediate handoff ≥ × 1 |
|---|---|---|---|---|
| Balanced | 87 °C | 84 °C | 89 °C | 91 °C |
| Silent / Custom | 75 °C | 72 °C | 77 °C | 79 °C |

Reading only the second row would understate every Balanced threshold by twelve degrees. A
session runs in whichever mode the machine was already in — since v0.1.1 taking fan ownership
does not move it to Balanced — and changing mode during a session changes the row:

- The limits are discovered again. At every rung the **stricter** of the old and new limits
  applies at once.
- The ladder relaxes only when a second discovery, at least five seconds later, reports the same
  limits. How quickly the driver follows a mode change has not been measured, so one reading is
  not trusted to raise a threshold.
- If the new mode does not qualify, the fans go back to firmware Auto and the emergency latch is
  set, exactly as if it had failed to qualify at the start.

A session that has just started treats its first reading the same way, since the mode may have been
changed a moment earlier. Outside Balanced it uses the lower row until a second reading confirms
the limits. In Balanced it uses what was reported at once: no other mode has higher limits, so
nothing left over from one can be too high.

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

### The watchdog

Every five seconds BladeControl re-reads both zones and confirms two things: that it still holds
Manual in both, and that the performance mode is still the one the limits were derived for. If
firmware or another application has taken the fans back, the session ends.

The mode check is there because the GPU thermal limits are derived from the mode's thermal
target — 87/89/92 in Balanced, 75/77/80 in Silent and Custom. A mode change from outside leaves
the fan mode untouched, so ownership would look intact while the ladder used limits that no
longer describe the machine. The limits are therefore derived again, as described above, and the
session continues; it ends only if the new mode does not qualify. A change made through
BladeControl, including one to the CPU or GPU level inside Custom, does not wait for the
watchdog: the limits are derived again before the change is reported as applied.

When a fan write has *just* read that same state, its observation may answer the deadline
instead of issuing a second identical pair — but only if its measured age is within one control
period. Ownership is never inferred from a write having succeeded, the pre-write observation is
never reused, and the observation is discarded every cycle.

### Every write is verified

A fan-target change issues exactly eight HID exchanges:

```
0x0D82 ×2   ownership still Manual, zones agree, mode known
0x0D01 ×2   the write, echo-validated
0x0D81 ×2   firmware-reported fan state equals the commanded target
0x0D82 ×2   ownership still held, zones still agree
```

If any check fails, the fans go back to firmware Auto immediately.

---

## Giving ownership back

Whether a session ends normally, by emergency, or because the service is stopping, the order is
always the same:

1. establish firmware **Auto** — cooling belongs to firmware again
2. restore the performance state
3. only then report the session finished

A **Fixed** fan profile holds Manual too, and stopping the service returns it the same way,
whatever ran before it.

The performance state restored is the one captured at the start, unless it was changed during the
session. A change is treated as the new choice, and stopping keeps it. That holds for an
emergency handoff too, including one caused by the change itself. If the new state is one
BladeControl cannot write back, the earlier state is restored and the event log says why.

**One handover is one try.** Inside it no write is repeated, and after a failed write to the first
fan nothing is written to the second. The service never tries again by itself. Only a new request
does: after a handover of Fixed or Dynamic that was not confirmed, each press of Stop and each
`stop-thermal` tries once more, and so does the end of the service, once in all. A handover that
fails at the start of the service gets no new try from a stop or from the end of that service; the
next start tries again.

Once such a new try has read Auto back, it also restores the performance state described above: the
mode and, for Custom, the CPU and GPU levels. If Auto was confirmed before and only that restore
failed, a new stop writes nothing.

After a handover that was not confirmed, nothing watches the fans any more. The new try cannot tell
whether other software has set them since. If that software put them in Manual, the new try writes
Auto over it. If it chose another performance mode, the restore writes the old one over it. Only
when a running Dynamic itself finds that other software has put both fans in Auto does a later stop
write nothing.

**Firmware** also works when only one fan is still in Manual, as a failed Fixed can leave it. It
gives both fans back. For that it writes the performance mode both zones report, or Balanced if they
report different ones. If the service still remembers a Fixed, it then restores the performance
state from before that Fixed, or the one chosen in BladeControl since. If a mode is unknown, nothing
is written.

The captured *fan mode* is never restored. If a session began while the machine happened to be
in Manual, it does not put it back into Manual — it leaves firmware in control.

A service that starts and finds a fan still in Manual, one or both, tries once to give both back
before it does anything else. The performance mode is kept if both zones report the same one;
otherwise the laptop goes to Balanced. If a mode is unknown, nothing is written and the start is
refused.

### Emergency handoff is success, not failure

A handoff that reached verified firmware Auto is reported as `EmergencyHandoff`, distinct from
`Faulted`. The protection working is not the same event as the protection being unable to run,
and conflating them made a correct safety action look like a broken runtime.
If the laptop cannot be read first, Auto is still written once, and only a read afterwards counts
as success.

The runtime latches in that state and will not resume on its own. The lock stays until the service
starts anew, which normally needs a person. A later Stop that gets the fans back to the laptop
turns `Faulted` into `EmergencyHandoff`, but does not open the lock. If the service itself fails
after an emergency, Windows starts it again without the lock; Dynamic then stays off until someone
starts it.

---

## What the software will not claim

- **`0x0D81` is not a tachometer.** It returns the commanded target echoed back. Actual physical
  fan RPM is not available on the validated hardware through any read-only source examined, and
  the product reports it as unavailable rather than presenting a number that would agree with
  itself whatever the fans were doing.
- **Only a running session reports current readings.** Stopped, Faulted and EmergencyHandoff all
  present the last thing observed, labelled as history.
- **Absence is not zero.** A metric a runtime did not report is shown as not reported.

---

## Known limitations

- **Acquisition and actuation share a thread.** A newly observed critical temperature can wait
  behind an in-flight fan write. Measured worst case on the reference machine is roughly one
  control period; for the three-sample emergency ladders this is comfortable, and for the
  single-sample immediate handoffs it means up to about a second of detection delay. Firmware
  slowdown and shutdown remain the backstop.
- **One validated machine.** See the hardware scope in the README. Everything above is validated
  on a single Razer Blade 16 (RZ09-0483).
