# Safety and sleep: design

Status: **proposed, not approved. No product code has been changed.**
Written against `main` at 7c324d1. Scope: supervision of Fixed fan mode, suspend and resume, the
scheduler after a long gap, and performance-mode changes under a running session.

How to read the evidence labels:

| Label | Meaning |
|---|---|
| **Code** | Read in the source at 7c324d1 |
| **Test** | Reproduced with a throwaway test against the repository's fakes. Not a hardware result |
| **Docs** | Stated by Microsoft or Razer documentation, linked at the end |
| **Assumed** | Not verified. The design must stay safe if it is wrong |

Nothing here has been run on a Blade.

---

## 1. Summary

1. **Two defects should be fixed first, before any sleep work.** The GPU thermal limits are read
   once when the service starts and never again, so they can belong to the wrong performance mode.
   And a Fixed profile applied after a Dynamic session survives a service stop with the fans still
   in Manual.
2. **Fixed becomes a supervised session.** It uses the Dynamic thermal ladder and watchdog, but
   follows the user's target instead of a curve. It refuses to start without trustworthy telemetry.
3. **Fans go to firmware Auto before sleep, and nothing is held through it.** After a wake, the
   session resumes only once a person is present and every start gate has passed again.
4. **A proven sleep is not an emergency.** It does not latch. Everything that latches today without
   a sleep still latches.
5. **The scheduler drops missed time after a gap of more than 2 s** instead of replaying it.

---

## 2. What was re-checked

### 2.1 The evaluation's findings

| # | Finding | Result |
|---|---|---|
| 1 | Fixed is unsupervised | **Confirmed (Code, Test).** With the fake CPU at 101 °C and no GPU reading, Fixed 2000 RPM was accepted with zero sensor reads |
| 2 | No suspend/resume handling | **Confirmed (Code).** No power-event code in `src`, and no entry in `known-limitations.md` |
| 3 | The scheduler replays the gap | **Confirmed (Test).** 500 ms period, 376 ms cycles: 10 min asleep gave 4,838 back-to-back cycles over 30 min; 60 min gave 3.0 h; 8 h gave 24.3 h. The counter behind `Stopwatch` includes sleep and hibernate (Docs) |
| 4 | A wake can latch an emergency | **Confirmed (Test), and there is a third route**, see 2.2 C. What a real Blade does is still unknown |
| 5 | Documents disagree with code on mode changes | **Confirmed, but the code does not do what it says either**, see 2.2 A |

### 2.2 New findings

**A. GPU limits are never re-derived. Highest priority.** (Code, Test)

`WindowsTelemetrySession` calls `TryDiscoverThermalLimits` once, in its constructor, and keeps the
result in a `readonly` field. `QualifyThermalOwnership` returns that cached value. So:

- `AdoptLimitsForNewPerformanceMode` "re-derives" the limits by reading back the old ones, and logs
  that it re-derived them.
- A **new** Dynamic session is affected too. The limits belong to whatever mode the machine was in
  when the service started, not the mode the session starts in.

Reproduced with the fake NVML: opened in Balanced (87/89/92), then moved to Silent. The session
still reported 87/89/92 after one limit read; a fresh discovery returned 75/77/80.

The dangerous direction is a service started in Balanced and a machine then moved to Silent or
Custom. The first GPU rung sits at 87 °C, above the 80 °C derived hardware shutdown point, so **the
GPU ladder can never act before the hardware does**. The CPU ladder is unaffected. The runtime
tests miss this because `FakeRuntimeTelemetry` exposes its limits as a live property. The profiles chat
found and reproduced the same defect independently.

**B. A Fixed profile can survive a service stop.** (Code, Test)

`_controller` is never cleared after a Dynamic session. `StopThermalControlAsync` tests it first and
returns the finished session's result without reaching `StopStandaloneManual`. Dynamic, then Stop,
then Fixed, then service stop left both zones in Manual. Without the earlier Dynamic session the
fans returned to Auto. An upgrade or uninstall takes the same path.

**C. Sleeping during a sensor read latches an emergency.** (Test)

A sample is stamped before the slow CPU read. Sleeping inside that read makes it look minutes old,
and `Stale` requires immediate handoff. The simulated result was `EmergencyHandoff`, with restart
refused. The CPU read takes about 376 ms of each 500 ms period, so most sleeps would land in it if
the process is frozen at a random moment.

**D. A dead HID handle leaves the fans in Manual until the service restarts.** (Test)

The one Auto attempt fails, the runtime becomes `Faulted`, and it never tries again, even once HID
works. The transport opens its handle once and has no reopen path.

**E. Stopping Dynamic undoes a deliberate mode change.** (Test)

Custom at start, changed to Silent mid-session, then stopped: the machine returned to Custom. Commit
1a24a55 called this wrong in the emergency path; the normal stop still does it. Fixed followed by
Auto restores its first captured mode in the same way (Code).

### 2.3 Platform facts the design relies on

- Razer lists the Blade 16 (2023) as a **Modern Standby** model (Docs). Community posts say S3 can be
  enabled, which is unverified. `powercfg /a` on the machine settles it.
- In Modern Standby, session-0 services are throttled to **no more than one second of activity every
  30 seconds**, and from Windows 11 24H2 some may be suspended (Docs). One control cycle costs
  0.38–0.65 s, so a 500 ms control loop cannot run there.
- A service can receive power events (Docs). The pages I read do **not** say whether
  `PBT_APMSUSPEND` is sent on Modern Standby entry.
- Applications get about two seconds to handle `PBT_APMSUSPEND` (Docs). Whether that figure applies
  to service handlers is not stated.
- `PBT_APMRESUMEAUTOMATIC` is sent on every resume, except one that only goes on to hibernate.
  `PBT_APMRESUMESUSPEND` follows when user activity is detected (Docs).

---

## 3. Decisions

### D1. Fix the two defects first, as their own change

**Recommendation.** One small change, before everything else:

- `QualifyThermalOwnership` performs a fresh limit discovery every time. A failed discovery yields
  no limits and refuses, as today. The 500 ms path still does not re-read limits. NVML answers in
  about 0.1–0.2 ms, against about 376 ms for the CPU read.
- `StopThermalControlAsync` always checks for a standalone Manual profile, and a finished controller
  no longer counts as active.

**Alternative: bundle them with supervision.** It lost because A affects today's Dynamic sessions,
and both fixes are small enough to review alone.

### D2. On a mode change, the code's intent is right

**Recommendation.** Re-derive the limits and continue. Correct the documents, and make the code do
what it claims:

1. When a change is seen, immediately use the **stricter** of the old and new limits at each rung.
2. Relax to higher limits only after two matching discoveries at least 5 s apart. How quickly the
   driver's thermal target follows a mode change is unknown.
3. If the new mode does not qualify, hand back to Auto and latch, as today.
4. When the change came through BladeControl, re-derive straight away rather than at the next 5 s
   watchdog. This includes Custom level changes, which the watchdog cannot see because it compares
   only the mode.
5. Requalify on a change between battery and mains as well. Whether the limits move is unknown; the
   profiles design asks for this too.
6. A deliberate or observed change becomes the new restoration baseline, so stopping no longer
   undoes it.

**Alternative: go back to ending the session, as the documents say.** It is simpler and safe. It
lost because it reports a deliberate setting as a thermal emergency and needs a service restart. It
is the right fallback if hardware shows the driver's target is slow or unreliable to follow.

### D3. Fixed is supervised with the Dynamic ladder

**Recommendation.** Run Fixed through the same 500 ms loop, decision engine and watchdog. Replace the
curve with a constant target. One set of numbers then describes both modes.

| Condition | Action |
|---|---|
| CPU ≥ 90 °C, or GPU ≥ its keep-control limit | Both fans to 5000 RPM; Fixed stays active |
| CPU ≤ 85 °C and GPU ≤ its release limit, 3 samples each | Return to the user's target |
| Third override within 10 minutes | End Fixed, return to Auto. **Not** an emergency; no latch |
| CPU ≥ 95 °C, or GPU ≥ its slowdown limit, 3 samples | Auto, latched emergency |
| CPU ≥ 100 °C, or GPU within 1 °C of shutdown, 1 sample | Auto, latched emergency |
| Two invalid samples in a row, or one stale sample | Auto, latched emergency |
| Watchdog: ownership lost or zones mismatched | As Dynamic does today |

The third-override rule is new policy. It stops the fans cycling between, say, 2000 and 5000 RPM when
the target is too low for the workload. The numbers 3 and 10 are judgement, not measurement.

Two details matter for implementation:

- The Dynamic write path rejects targets below 3000 RPM. Returning to 2000–2900 RPM, or to unequal
  fan targets, must use the existing Fixed write path. Raising to 5000 from there is an untested
  combination, so it **needs hardware validation**.
- `RuntimeState` stays `Stopped` during Fixed, because the UI and CLI read `Running` as Dynamic.
  Status gains additive fields for the owner (`None`, `Dynamic`, `Fixed`) and the supervision state.

**Alternative 1: a slower loop, for example 2 s, to save power.** It lost because the three-sample
rung would take about 6 s, and Fixed would need its own documented numbers. The cost is real: Fixed
would read sensors as often as Dynamic does, and may keep the discrete GPU awake. The checklist
measures it.

**Alternative 2: go straight to Auto when hot.** It lost because a brief CPU spike would cancel the
user's setting when more fan speed would have dealt with it.

### D4. Without trustworthy telemetry, Fixed is refused

**Recommendation.** Fixed must pass the same telemetry qualification as Dynamic: verified PawnIO,
fresh CPU and GPU readings, and known GPU limits. Otherwise nothing is written and the reason is
shown. Auto and performance modes stay available.

This removes something that works today: Fixed without PawnIO, or on a GPU with no validated
signature. That is the cost, and it needs your agreement.

**This conflicts with the hardware design, and you need to choose.** Section 3.3 of
`claude/design-hardware-community` recommends keeping Fixed on 2023 Blade 16s with other GPUs, which
probably share USB ID `029F` (inferred there, not proven). They have no validated GPU limits, so D4
would remove Fixed from them. Your own RTX 4090 machine is unaffected by this choice.

| Option | Those laptops get | Cost |
|---|---|---|
| **A. Refuse Fixed (recommended)** | Auto and performance modes | Removes a feature they may be using today |
| B. Supervise only what can be judged | Fixed with the CPU ladder, watchdog and telemetry-loss rules. Status says the GPU limits are unknown and only its own protection applies | The user can hold low fans while nothing in BladeControl reacts to a hot GPU |

A is recommended because it is the only option where "supervised" is true for both chips. B is still
safer than today, and is the reasonable choice if keeping those owners matters more. Both options
still need PawnIO and a readable CPU temperature. Neither invents a GPU threshold.

**Alternative: allow it above a minimum speed, with a warning.** It lost because no measurement
supports any particular minimum. The project has already rejected assumed thresholds because they
look like protection.

### D5. Hand the fans to Auto before sleep

**Recommendation.** On a suspend notice, for Fixed and Dynamic alike:

1. Refuse new commands and stop starting cycles.
2. Return to firmware Auto and verify it.
3. Remember, in memory, what was running. Enter a new `Suspended` phase.

The performance mode is left alone. The handler waits at most 1.5 s, because the documented budget is
about two. An estimate from known costs (up to 0.65 s for the current cycle, plus roughly 14
exchanges at about 30 ms) is 1.1 s. That is **not measured**. If time runs out the wake path finds the
fans in Manual and recovers them.

**Alternative: keep Manual through sleep.** It lost because Modern Standby throttles the loop to at
most 1 s in 30, so the fans would be held at a fixed speed with almost no supervision, possibly in a
bag.

### D6. Detect sleep three ways

No single signal is known to be reliable on this machine, so any one is enough to **hand back**:

1. **Power events** through the service: suspend, automatic resume, user-present resume.
2. **Proof from two clocks.** Compare the counter that includes sleep with
   `QueryUnbiasedInterruptTime`, which excludes it. A difference above 1 s proves a sleep.
3. **An unexplained gap** of more than 2 s between cycles. This covers throttling with no event.

| Evidence | Fans | Label | Latch |
|---|---|---|---|
| Power event, or clock proof | Auto | Suspended | No |
| Gap, no proof, sample still fresh | Auto | Interrupted; the user starts again | No |
| Gap, no proof, sample stale | Auto | Emergency, as today | Yes |

The gap check runs **before** the sample is judged, which removes finding C. In every row the fans go
to Auto at least as soon as today. The second row is stricter than today, which carries on.

Console display-off is deliberately not a trigger. It can also happen during a long job with the
screen off, where the user still wants their curve.

**Alternative: rely on power events only.** It lost because delivery on Modern Standby entry is not
documented in anything I found.

### D7. Resume automatically, but only through the full start gates

**Recommendation.** After any wake:

1. **Get to verified Auto first.** Read the mode:

   | Found on wake | Action |
   |---|---|
   | Auto | Benign. Continue |
   | Manual in both zones | Our own leftover. One return to Auto |
   | Zones disagree | Read again once, then one return to Auto |
   | HID error | Close and reopen the handle, up to 5 tries over 10 s, then read again |
   | Still not verified Auto | `Faulted`, stating that fan ownership could not be confirmed |

2. **Wait for a person**: a user-present resume, or the console display turning on. A background wake
   leaves the fans in Auto.
3. **Requalify from nothing**: fresh telemetry and GPU limits, stable state read twice, both zones in
   Auto, temperatures below the normal start limits.
4. **Start a new session** with a new ID, in the mode the machine is in now. No counters or fan target
   carry over from before the sleep, except that Fixed returns to the user's target.

Up to three attempts within 60 s of the user-present signal. After that the fans stay in Auto and the
user is told why. A failed attempt is a refusal, not an emergency.

**Benign wake versus emergency.** While suspended, BladeControl does not own the fans, so an odd
reading can only refuse a resume. An emergency still needs one of: a hot reading while owning the
fans, telemetry or ownership lost with no proven sleep, or Auto that cannot be verified. A latch set
before sleep survives sleep and hibernate, and blocks resuming.

The safety model says the runtime "will not resume on its own". That rule concerns emergencies and
stays. This adds a separate rule for sleep.

**Alternative 1: never resume; stay in Auto.** This is the safest and simplest option. It lost
because every lid close would silently drop the user's setting. It is a good first release if you
want to see wake behaviour before trusting automatic resume.

**Alternative 2: resume at once.** It lost because it skips checks at the moment the hardware state is
least certain.

### D8. Modern Standby, S3 and hibernate share one path

| Case | Difference |
|---|---|
| Modern Standby | Events may not arrive. The gap check catches the first throttled cycle, so Manual could last up to about 30 s after entry. Brief maintenance wakes stay in Auto |
| S3 | Suspend and resume events expected |
| Hibernate | Memory, including any latch, is restored. Firmware has lost power, so Auto is likely (Assumed) |
| Shutdown with Fast Startup | Windows hibernates the system session (Docs, cited in the profiles design), so the service probably wakes instead of starting (Assumed). Treated as hibernate; see section 6 |
| Battery dies asleep | A normal boot. Existing startup recovery applies |

**Alternative: a separate path for each.** It lost because the safe action is the same in all of them,
and code that could tell them apart would depend on the least certain facts.

### D9. The scheduler drops long gaps

**Recommendation.** If a cycle ends and the next deadline is already more than 2 s in the past, set the
next deadline to one period from now. Count what was dropped in `SkippedDeadlines`, today always
zero. Below 2 s, nothing changes.

Two seconds is four periods, well above the measured worst lateness of 136 ms, and equals the existing
limit for a stale sample. A prototype cut the replay after 10 min, 60 min and 8 h to a single cycle.
All other Runtime tests gave the same result as before; the one failure is the known Windows-only one.

This changes scheduler semantics, which `CONTRIBUTING.md` lists as validated, so it **needs hardware
re-validation**.

**Alternative: always restart the schedule from now.** It lost because it changes ordinary catch-up,
which has been measured on hardware and works.

### D10. Leave the emergency latch as it is

**Recommendation.** Clearing it still needs a service restart. Once benign wakes stop latching, the
latch means a real problem again.

**Alternative: an "acknowledge" button in the interface.** The interface cannot restart the service, so
this is a genuine gap. It lost for now because it loosens an existing gate, and should be judged
separately once D6 and D7 have been seen working.

---

## 4. States

```
            start gates pass               suspend / proven sleep
  Auto  ───────────────────▶ Dynamic or ─────────────────────────▶ Suspended
   ▲                          Fixed                                    │ wake
   │                            │                                      ▼
   │  stop, refused resume,     │ hot, telemetry or              Recovering
   │  repeated override         │ ownership lost               (verify Auto, reopen HID)
   │◀───────────────────────────┤                                      │
   │                            ▼                                      ▼
   │                     Emergency (latched)                    Waiting for a person
   │                                                                   │
   └──────────── start gates refuse ◀──────────────────────────────────┤
                 start gates pass ──▶ new Dynamic or Fixed session ◀───┘
```

`Recovering` that cannot verify Auto goes to `Faulted`.

The runtime makes every safety transition itself while holding the operation gate: handing back, waking
and recovering. Starting a session is separate, and belongs to the `SessionCoordinator` in the profiles
design. The service only forwards power events; neither it nor automation writes to hardware.

---

## 5. What the user is told

The interface chat owns placement and style. The meaning should be:

| Situation | Message |
|---|---|
| Fixed active | "Fixed 3,000 RPM. BladeControl raises the fans if the CPU or GPU gets too hot." |
| Override active | "Fans raised to maximum: CPU 91 °C. Your 3,000 RPM setting returns when it cools." |
| Repeated override | "Fixed was turned off because 2,000 RPM was too low for this workload. Firmware is controlling the fans." |
| Fixed refused | "Fixed needs temperature readings, and PawnIO is not available. Firmware is controlling the fans." |
| After wake, waiting | "Woke from sleep. Firmware is controlling the fans until checks finish." |
| Resumed | "Dynamic resumed after sleep." |
| Not resumed | "Dynamic did not resume after sleep: *reason*. Start it again when ready." |
| Auto not confirmed | "BladeControl could not confirm who controls the fans after wake. Restart the BladeControl service or the computer." |

---

## 6. Contract with profiles and automation

Reconciled with `docs/design/profiles-and-automation.md` on `claude/design-profiles-automation`
(commit eb3ea5d). Both are proposals.

**Principle, taken from that design:** safety decides whether control is allowed; automation decides
what the user wants. Handing back to Auto never waits for the coordinator.

### Agreed

| Matter | Owner |
|---|---|
| Latch, ladder, watchdog, qualification, current GPU limits | Safety |
| Handing back before sleep; verifying Auto at startup and on wake | Safety |
| Saying when hardware is ready: `Ready`, `NotReady` or `Blocked(reason)` | Safety |
| **Starting any session**, at startup, on wake or by hand | `SessionCoordinator` only |
| Which profile is wanted | Automation |
| Windows power events | One shared source; whoever ships first builds it |

- **Startup:** safety verifies Auto and signals `Ready`; the coordinator checks its guard, then applies
  the startup setting through the full start gates.
- **Wake:** safety verifies Auto and signals `Ready`. If the power source changed and automation is on,
  its profile applies. Otherwise the paused session resumes. A manual request made meanwhile wins.
- **Its four questions:** yes to one readiness signal, yes to the coordinator being the only thing that
  starts sessions, yes to resuming after sleep, and the limits fix should be one change (below).
- **Its crash guard replaces my emergency marker.** Blocking automation after every unclean end is
  stricter and simpler. Automation can never clear the latch.
- **The guard must be marked clean after a verified handoff before sleep.** Otherwise a battery that
  dies asleep looks like a crash. If Auto was not verified it stays "active", which correctly blocks.
- **Supervised Fixed targets** get the same rules whether set by hand or by a profile.

### Differences for you to settle

| Point | Profiles design | This design | My recommendation |
|---|---|---|---|
| When to resume after wake | `Ready` plus 5 s | `Ready`, 5 s, **and** a person present | Wait for a person. Modern Standby can wake a closed laptop in a bag |
| Fixed in startup and battery slots | Never, because it is unsupervised | Supervision removes that reason | Keep it out at first; revisit after supervision is proven |
| Who fixes the GPU limits | Its step 1a | D1 | One pull request, made here, with the Fixed stop defect. It is a prerequisite for both |

**Fast Startup.** The profiles design wants the *startup* setting to apply here, because the user
thinks of it as switching the laptop on. I agree, but safety may not be able to tell it from an
ordinary hibernate. Until the checklist shows otherwise, it is treated as a wake.

### Hardware support

On a laptop model that is not cleared for fan control, wake and startup recovery **read and report
only, and write nothing**, as the hardware design proposes. An unknown model gets no reads either.

---

## 7. Corrections to documents and comments

To be made with the matching code change, not before it:

| Where | Correction |
|---|---|
| `safety-model.md`, "The graded response" and "The watchdog" | A mode change re-derives limits and continues; it ends the session only if the new mode does not qualify |
| `safety-model.md`, new sections | Fixed supervision; sleep and wake; which gaps are not emergencies |
| `safety-model.md`, "Giving ownership back" | The restoration baseline follows deliberate mode changes |
| `known-limitations.md`, "Changing performance mode ends a running session" and its section title | Same correction |
| `known-limitations.md`, "Not yet done" | "Mid-session handoff" becomes "mid-session re-derivation", still unproven on hardware |
| `CHANGELOG.md` | Add entries under `[Unreleased]`. Leave released entries as history |
| `release-notes-v0.1.6.md` | Leave the text; add a dated correction note |
| `RunWatchdog` comment | Remove "Handing back to firmware is correct"; the code below it does the opposite |
| `GpuThermalLimits` and `WindowsTelemetrySession` comments | Remove "effectively immutable" and "per-device constants". Only the offsets are |
| Status and trace text saying "Balanced + Auto" or "Balanced + Manual" | Name the actual mode |

Until D1 ships, `known-limitations.md` should say plainly that GPU limits are read at service start,
and that **restarting the service after changing performance mode** is the workaround. It should also
say that Fixed is unsupervised and sleep is unhandled. That correction can go in now if you agree.

---

## 8. Tests that need no hardware

The fakes must first stop hiding the problems: the telemetry fake needs to stamp samples before the
read, and limits must be cached or discovered the way production does it.

| Area | Tests |
|---|---|
| GPU limits | Real `WindowsTelemetrySession` over fake NVML: change the anchor, requalify, expect new limits; failed discovery refuses; stricter limits apply at once; relaxing needs two matches |
| Stop | Dynamic, Stop, Fixed, dispose ends in Auto; also after a refused start and after an emergency |
| Restoration | A mode change is kept after stop, for Fixed and Dynamic |
| Fixed ladder | Every row of the D3 table, for CPU and GPU; targets below 3000 and unequal targets restored; third override ends in Auto without a latch |
| Fixed gates | No PawnIO, no GPU limits, stale or hot start: zero writes |
| Suspend | Handoff from each point in a cycle; the 1.5 s limit; commands refused while suspended |
| Wake | Each row of the D7 table; HID reopens on try 1, on try 5 and never; no user-present signal; hot on wake; a latch set before sleep |
| Gap rules | Each row of the D6 table, including sleep inside a sensor read |
| Scheduler | 10 min, 60 min and 8 h gaps; lateness just below and above 2 s; existing catch-up unchanged |
| Contract | Nothing starts before `Ready`; the guard is clean only after a verified handoff; a manual request beats a resume; uncleared models get no recovery write |

These need three small seams: a clock that reports both kinds of time, a power-event source, and a
transport that can be reopened. All three can be faked, and the state logic runs on Linux.

---

## 9. Acceptance checklist for the real Blade

Do not create heat to reach the thresholds. Stop if the fans or temperatures behave unexpectedly, and
return to Auto.

**Before any code change** (about 10 minutes)

1. Run `powercfg /a` and note the sleep states listed.
2. Start the service in Balanced, then switch to Silent. Compare the limits in Diagnostics with a
   fresh `BladeControl.Cli telemetry gpu-thermal-probe`. Finding A predicts 87/89/92 against 75/77/80.

**After D1 and D2**

3. Repeat step 2. Both should now say 75/77/80.
4. Change mode during Dynamic, in both directions. The session continues, the event log shows the new
   limits, and Stop keeps the new mode. Note how long the limits take to change.
5. Dynamic, Stop, Fixed 3000, then stop the service. The CLI should report Auto.

**After D3 and D4**

6. Fixed 2000 at idle for 10 minutes. Compare battery drain and GPU power state with today's build.
7. In a test build with a lowered first rung, confirm the fans go to 5000 and return to 2000.

**After D5 to D9**

8. For Fixed and Dynamic: sleep for 2 minutes, then for 30 or more. Note which power events were
   logged, how long the handoff took, what mode was found on wake, and whether HID had to reopen.
9. Repeat with hibernate, and with shutdown and power on with Fast Startup enabled.
10. After each wake: no burst of cycles, no emergency, and a resume or a clear reason.
11. Close the lid in Dynamic and confirm the fans do not stay at a fixed speed.

---

## 10. Suggested order

1. D1, then D2, with their document corrections.
2. D9, plus **logging only** for power events and wake state. This answers most open questions without
   changing control.
3. D5, D6 and the "get to verified Auto" part of D7, with no automatic resume.
4. D3 and D4.
5. Automatic resume, once step 3 has been seen working on the Blade.

Each step is a separate pull request and is useful alone.

## 11. Still unknown

- Which power events a service receives on this machine in Modern Standby.
- Whether firmware changes fan mode across sleep or hibernate.
- Whether the HID handle, PawnIO and NVML keep working after wake. Only HID has a reopen path in this
  design; if the others fail, resume is refused and the fans stay in Auto.
- How quickly the driver's thermal target follows a mode change.
- Whether handoff reliably finishes within 1.5 s.
- What supervised Fixed costs in battery life.

## Sources

- [Service control handler and power events](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nc-winsvc-lphandler_function_ex)
- [PBT_APMSUSPEND](https://learn.microsoft.com/en-us/windows/win32/power/pbt-apmsuspend) and [PBT_APMRESUMEAUTOMATIC](https://learn.microsoft.com/en-us/windows/win32/power/pbt-apmresumeautomatic)
- [Prepare software for Modern Standby](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/prepare-software-for-modern-standby)
- [Power setting GUIDs](https://learn.microsoft.com/en-us/windows/win32/power/power-setting-guids)
- [High-resolution time stamps](https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps) and [QueryUnbiasedInterruptTime](https://learn.microsoft.com/en-us/windows/win32/api/realtimeapiset/nf-realtimeapiset-queryunbiasedinterrupttime)
- [Modern Standby in Razer laptops](https://mysupport.razer.com/app/answers/detail/a_id/9726/~/modern-standby-in-razer-laptops)
