# Profiles and automation — design

**Status: proposal, awaiting approval. No product code has changed.**
Written against `main` at `7c324d1` (v0.1.6).

Evidence labels: **[verified]** means read in the code *and* reproduced by a throwaway test, or
unambiguous in the code. **[code]** means read, not run. **[assumed]** means not established; it
needs the reference machine or a Windows check, and is listed in
[section 11](#11-verified-assumed-and-what-needs-hardware).

---

## 1. Summary

1. Two defects must be fixed before any automation exists. The performance-level bug is present in
   **four** places, not one. Separately, the service **never refreshes the GPU thermal limits**
   after it starts, so a session can run on thresholds 12 °C too high.
2. The service stores curves, profiles and automation settings in one validated file in a folder
   only the service and administrators can write. Clients use new typed IPC operations.
3. A profile is a performance setting plus a cooling setting. It is applied by ending any session,
   setting performance, then starting cooling through the ordinary qualified start.
4. Restoring at startup is **opt-in**, names an explicit profile, and is refused after a crash or
   an emergency until a person starts cooling control again.
5. Battery/mains switching uses two profile slots, a 5 s settle time, and "a manual change wins
   until the power source next changes".

---

## 2. What was found

### 2.1 Performance levels are blocked in four places [verified]

The interface offers CPU Low/Medium/High/Boost and GPU Low/Medium/High. Correcting only the IPC
parser would replace one error message with another.

| Layer | Place | Behaviour today |
|---|---|---|
| IPC | `ParseCpuLevel` / `ParseGpuLevel`, `RuntimeIpc.cs` | CPU Low/Medium, GPU Low only |
| Razer client | `ValidateProfilePolicy`, `PerformanceControl.cs` | Same limit; throws "not yet hardware-validated" with zero writes |
| Thermal restoration | `TryCreateRestorationProfile`, `ThermalControlDevice.cs` | Same limit, so **Dynamic would refuse to start** in Custom High |
| CLI | `TryParseCpuLevel` / `TryParseGpuLevel`, `Program.cs` | Same limit, although its own help text advertises `low\|medium\|high\|boost` |

The packet policy (`HasPolicyAllowedLevelWriteArguments`) and the performance restoration path were
opened; these four were missed. It is likely, but **[assumed]**, that High, Boost and GPU
Medium/High have never been sent to the reference machine by this product, because every route
to them is blocked.

### 2.2 GPU thermal limits are read once, when the service starts [verified]

`WindowsTelemetrySession._gpuThermalLimits` is `readonly` and set in the constructor.
`QualifyThermalOwnership()` returns that stored value. The limits depend on the performance mode
(87/89/92 in Balanced, 75/77/80 in Silent and Custom Low/Low), so they go stale when the mode does.

Reproduced with the real session class over a fake NVML: opened at the Balanced anchor, moved to
the Silent anchor, requalified. It still reported 87/89/92 while a fresh discovery gave 75/77/80.

| Service started in | Session runs in | Limits used | Effect |
|---|---|---|---|
| Silent/Custom | Balanced | 75-based | Acts about 12 °C early; conservative |
| **Balanced** | **Silent/Custom** | **87-based** | **Every GPU step is about 12 °C late.** The first is above the 80 °C shutdown figure |

`AdoptLimitsForNewPerformanceMode`, added to handle mid-session changes, calls the same method and
so adopts the same stale numbers. It went unnoticed because the test fake can change its limits,
and `telemetry doctor` opens a new session each time and is therefore always right. The GPU's own
slowdown and shutdown are unaffected. CPU limits are fixed and unaffected.

The safety chat found the same defect independently (its finding A). It is a present-day defect that any user can reach. Automated mode switching would make it
routine, so **no automation may ship before it is fixed**.

### 2.3 Two related gaps

- **Level changes inside Custom do not trigger requalification [verified].** The watchdog compares
  only the mode. The anchor has been measured only for Custom Low/Low; whether GPU Medium/High
  moves it is **[assumed unknown]**. Opening the levels makes this gap reachable.
- **A power-source change does not trigger requalification [code].** Whether the anchor moves on
  battery is **[assumed unknown]**; the engineering log already names it as a possibility.

### 2.4 Behaviour the design must respect

- **Stopping a session undoes a mid-session mode change [verified].** Stop restores the state
  captured at start: Custom, then Silent chosen mid-session, then Stop, gives Custom.
- **The emergency latch lives in memory [code].** A service restart clears it. That is right while
  only a person restarts and starts things, and wrong once something resumes automatically.
- **Fixed fan targets have no supervision [code].** No telemetry loop, thermal ladder or watchdog
  runs behind them.
- **`RuntimeConfigurationStore` is not ready to be exposed [verified].** It accepts a user curve
  named `default`, a 5000-point curve (337 KB, above the 64 KiB message limit) and a profile whose
  fields are nonsense. A `null` curve point escapes as `NullReferenceException`.
- **No battery or mains awareness exists in `src` [verified by search].**

---

## 3. Storage

### Decision: one document, owned by the service

`%ProgramData%\BladeControl\Runtime\configuration.json` holds curves, profiles and automation
settings together, with a format version and a revision number that increases on every save. A
separate small file, `automation-guard.json`, holds the crash/emergency record (section 6).

*Main alternative: one file per curve and profile, as the current store does.* It lost because
references cross files (deleting a curve that a profile uses needs a multi-file update that can
half-finish), and because names become file names, bringing in reserved names and upper/lower-case
collisions. The cost of one document is that corruption affects everything; keeping the previous
version as a backup covers that. Nothing in production uses the existing store, so there is no
migration. Its atomic-write code is kept.

### Who may write

**Decision: only the service writes the files. Any signed-in user may ask it to, over the
existing pipe. Settings are per machine.**

- The hardware is shared and the service starts before anyone signs in, so per-user settings would
  have no owner at boot. *Alternative: per-user settings by caller identity.* It lost for that reason.
- *Alternative: require administrator approval to save.* It lost because the interface is
  deliberately unelevated and any user may already make the same change live.
- **What this newly allows:** one user's saved choice can outlast their session and affect another
  user after a reboot. It is bounded because only validated profiles can be stored, and every
  applied one passes the normal gates. Document it in `ipc-security.md`.

### Folder protection

Ordinary users can create folders under `%ProgramData%` by default, so someone could create ours
first or plant a link that makes LocalSystem write elsewhere. This class of attack is well
documented ([Troopers 2019](https://troopers.de/downloads/troopers19/TROOPERS19_AD_Abusing_privileged_file_operations.pdf)).

- The installer creates the folder with inheritance off: full control for LocalSystem and
  Administrators, nothing for anyone else. Clients read through IPC, so they need no file access.
- At start the service checks the owner and permissions and refuses a link at any level it owns.
  If the check fails it runs with built-ins only, automation off, and says why.
- Never fall back to a different folder. The portable console host uses the same rules.
- Uninstall leaves the file, matching how UI preferences are treated.

### Damaged files

Try the backup. If that also fails, run with built-ins, automation **off**, and report it. Set the
damaged file aside on the next save; never silently overwrite it. An unknown newer format version
is read as "unsupported", not guessed at.

### Validation, always in the service

| Item | Rule |
|---|---|
| Curve | Existing rules: strictly rising temperature, non-falling RPM, 3000–5000, steps of 100, above 0 and below 120 °C |
| Points | 2–16 per sensor, none null (new) |
| Names | 1–64 characters after trimming, no control characters, unique ignoring case, `default` reserved. Spaces and non-English letters allowed, since names are no longer file names |
| Counts | At most 32 curves and 32 profiles |
| References | A profile's curve must exist; automation slots must name existing profiles |

A curve that stays low is legal, because the critical-temperature override ignores curves.
Instead of adding a gate, saving returns a **warning** when a curve does not reach 5000 RPM by
the CPU's 90 °C step or the lowest known GPU step (75 °C). The built-in curve itself reaches
5000 RPM at 78 °C on the GPU side, so this must stay a warning.

Do **not** expose `RuntimePreferencesDocument`. It would let a client slow the control period to
5 s and the watchdog to 60 s, which loosens a safety property.

---

## 4. IPC

### Decision: stay on protocol version 1 and only add

Both ends require an exact version match, so raising it would break every old/new pairing,
including read-only status. *That alternative* lost because nothing existing changes meaning.

Compatibility facts [verified]:

- Old clients ignore extra **response** members, so responses may grow.
- Old servers reject extra **request** members, so existing requests must not grow.
- An old server answers an unknown operation with an empty request ID, which clients report as a
  confusing "mismatched response envelope".

Therefore `RuntimeStatusDto` gains an optional `IpcFeatures` list, for example
`["curves.v1", "profiles.v1", "automation.v1"]`. A client must not send a new operation unless its
feature is listed. A missing list means an older service. This is separate from the *hardware*
capabilities proposed in `claude/design-hardware-community`.

### Operations

| Operation | Purpose |
|---|---|
| `ListThermalCurves` | Name, built-in flag, which profiles use it, document revision |
| `GetThermalCurve` *(existing)* | Now also returns user curves |
| `SaveThermalCurve` | Create or replace, given `ExpectedRevision` |
| `DeleteThermalCurve` | Refused for built-ins, for a curve in use by a profile, and for the running curve |
| `StartThermalControl` *(existing)* | Now accepts any stored curve name; same payload |
| `ListProfiles`, `GetProfile`, `SaveProfile`, `DeleteProfile` | As for curves; deletion is refused while an automation slot uses it |
| `ApplyProfile` | Apply by name, by hand |
| `GetAutomation`, `SetAutomation` | Settings and live state. Neither can clear a block |

`ListBuiltInCurves` stays unchanged for old clients. Add enum members only at the end.

Saves return structured results: accepted or not, new revision, errors and warnings with sensor,
point index, code and message. `ExpectedRevision` stops the CLI and the interface silently
overwriting each other; a mismatch is refused and the client reloads. No operation deletes in
cascade: refusing and naming the users is safer and easy to explain.

Editing the curve of a running session changes nothing until the next start. Starting takes an
immutable copy. Replacing it live is a possible later convenience.

---

## 5. Profiles

```text
Profile
  Name
  Performance   Balanced | Silent | Custom (CPU level, GPU level)
  Cooling       Firmware | Dynamic (curve name) | Fixed (one RPM)
```

- Levels are present exactly when the mode is Custom. Overclock is never valid.
- There is no "leave as it is" option: a profile that depends on the previous state gives
  different results from the same click. *Alternative: optional fields*; lost for that reason.
- **Until Fixed is supervised, it is allowed only when a person applies the profile, not in a
  startup or power slot.** Nothing watches a fixed target today, so pinning fans unattended at boot
  is not acceptable. The safety design adds that supervision (D3); once it ships, lift this limit.
  *Alternative: allow it above a minimum RPM*; lost because no fixed speed is known to be enough.
- No refresh rate, lighting, or Windows power plan.

### Applying one

One component, `SessionCoordinator`, owns starting and stopping. That logic is inside
`RuntimeIpcDispatcher` today, where automation could not reach it. IPC and automation both call the
coordinator, which runs one change at a time.

1. Validate the whole profile and its curve. Nothing has been touched if this fails.
2. End the running session, or return a Fixed target to firmware Auto.
3. Confirm the fans are in firmware Auto. If not, stop here and report it.
4. Apply performance; it is verified by read-back as today.
5. If cooling is Dynamic, call the ordinary start with full, fresh qualification.

Doing it in this order means the session captures the *profile's* performance state as the one to
restore, so stopping it later does not jump back to an older mode, and the limits are derived for
the mode in force. The cost is a brief spell under firmware control and a restart from 3000 RPM.
*Alternative: change mode inside the running session*; lost because today stopping
would then undo the profile (section 2.4) and limits could be stale for up to 5 s. The safety design
fixes both, so this can return later as an optimisation.

Partial failure is reported, never hidden or rolled forward. If performance fails, cooling stays
with firmware. If Dynamic is refused, performance stays applied, firmware cools, and the result
says which half succeeded. The previous profile is not automatically reapplied.

---

## 6. Restoring at startup

### Decision: opt-in, and it names a profile

`Startup` is one of:

- `Nothing` — the default, and what every existing install gets on upgrade.
- `Profile` — apply a named profile.
- `PowerSource` — apply the battery or mains profile (section 7).

*Alternative: on by default.* It lost because the cold-boot acceptance test explicitly checks that
Dynamic does not resume, and an upgrade should not start controlling fans uninvited.
*Alternative: "restore whatever was last active".* It lost because experiments would become
permanent and the user could not see in advance what will happen.

### Sequence

1. The host initialises as today, including the one orphaned-Manual recovery. The pipe opens
   without waiting for restoration.
2. If the guard is not clean, stop: automation is blocked, with the reason.
3. Apply the profile through the coordinator, with full qualification.
4. If Dynamic is **refused with no write sent**, retry at about 15, 45 and 120 s, then stop and
   report. Sensors can be late at boot. Never retry after a fault, a failed write or an emergency.
   Retries repeat only the refused start; the performance setting is not written again.
5. Any manual command cancels pending retries.

A provider that failed to open when the service started will not be fixed by retrying, because
providers are opened once. The refusal then names the cause; reopening providers is out of scope.

### After a crash or an emergency

| What happened | Fans | Automation at next start |
|---|---|---|
| Clean stop, upgrade, normal reboot | Firmware Auto | Runs |
| Service crash during a session | Existing recovery to Auto | **Blocked** until a person starts cooling control |
| Power loss, blue screen or thermal shutdown during a session | Existing recovery if needed | **Blocked** |
| Emergency handoff | Firmware Auto, latched as today | **Blocked**, including after restart or reboot |
| Guard missing or unreadable while automation is on | Unchanged | **Blocked** |

Blocking after *every* unclean end is deliberate: a hardware thermal shutdown looks exactly like a
power cut. *Alternative: resume after a crash but not an emergency*; lost because that
distinction cannot be made reliably, and a crash loop would repeat for as long as the SCM restarts
the service.

**The guard.** Before any session's first write, save "active" to disk. After verified firmware
Auto, save "clean". On an emergency or fault, save "blocked" with the reason. An "active" record
found at startup is treated as unclean. If the record cannot be written, an *automatic* start is
refused; a *manual* start works as it does today, with a warning. The remaining gap is that a
crash in that particular manual session might not be recorded.

**Clearing the block.** A successful start made by a person, by hand or by applying a profile that
uses Dynamic, clears it. Saving settings does not. It never clears the runtime's own emergency
latch: after an emergency a person must still restart the runtime first. Manual starts are not made
stricter by the guard.

---

## 7. Battery and mains

### Settings

`Automation: off (default) | on`, with `MainsProfile` and `BatteryProfile`. Either may be empty,
meaning "change nothing". An empty slot does not stop a running session.

### Detection

**Decision: in the service.** Windows power events trigger a fresh read of the system power status;
a 30 s check catches a missed event. *Alternative: detect in the interface*; lost because it would
stop working when nobody is signed in or the app is closed, and would give the interface policy.

`ServiceBase` exposes these events through `OnPowerEvent`, which needs `CanHandlePowerEvent`
([Microsoft](https://learn.microsoft.com/dotnet/api/system.serviceprocess.servicebase.onpowerevent)).
The current host does not subscribe to them. An unknown power status means take no action.

### Debounce

- Act only when the new source has been stable for **5 s**; any change restarts the wait.
- Leave at least **30 s** between automatic changes. After that, use the *current* source, not a
  queue of old ones.
- If the desired profile is already the one applied, do nothing.
- After a refusal, use the same limited retry rule as startup.

The numbers are engineering judgement, not measurements. 5 s covers a loose plug or dock
renegotiation while feeling prompt.

### Manual changes

**Decision: a manual change wins until the power source next changes.** Any manual performance,
fan, start, stop or profile command counts. Status then reads "Manual until power source changes".

*Alternatives:* automation reasserts itself at once, which fights the user; or a manual change turns
automation off, which people forget and then think is broken. A manual change is not remembered
across a service restart; the startup setting applies.

One consequence to accept knowingly: if you stop Dynamic by hand and later unplug, a battery
profile that includes Dynamic will start it. Turning automation off is the way to prevent that.

### Safety on a power-source change

A running session must requalify when the source changes, **whether or not automation is on**,
because the GPU limits may move (section 2.3). If it does not qualify, the fans return to firmware.
This is a safety behaviour, not an automation feature.

---

## 8. Contract with safety and sleep

Reconciled with `docs/design/safety-and-sleep.md` on `claude/design-safety-sleep` as pushed on
2026-12-21. References such as D7 are to that document. It was written before this one was pushed,
so its section 6 has not been updated in return.

**Principle, shared by both: safety decides whether control is allowed; automation says what the
user wants; one coordinator inside the runtime makes every transition.**

### Agreed

| Matter | Rule |
|---|---|
| Who restores fan state at startup and on wake | The runtime's coordinator only (their section 6.1). Automation gives it a desired state and never applies one itself. This is the `SessionCoordinator` of section 5: **one component, not two** |
| Order at startup | Recover to verified Auto, accept the desired state, run the full start gates |
| Before sleep | Hand fans to Auto, remember in memory what was running, cancel pending automation (D5) |
| On wake | Verified Auto, **wait for a person**, requalify from nothing, start a new session (D7). Adopted here |
| Requests during sleep or recovery | Held, newest only |
| Emergencies | Automation never clears a latch. An emergency is recorded on disk so a restart or reboot does not resume automation |
| GPU limits | Re-derived at every qualification and after our own mode or level change (D1, D2) |
| Stopping after a mode change | The restoration baseline follows deliberate changes (D2.5) |
| Fixed | The same supervision and refusals whether set by hand or by profile (D3, D4) |
| Windows power events | One source in the service host, shared by sleep handling and battery/mains |

### Which state wins on wake

Their rule is: newest user action, then a matching automation rule, then what ran before sleep. It
needs one clarification to fit section 7: **a user action stops counting once the power source has
changed since it was made.** So a manual choice survives a sleep on the same power source, and the
battery profile applies if the laptop was unplugged while asleep.

### Differences for the owner to settle

| # | This design | Safety design | Recommendation |
|---|---|---|---|
| A | **Any** unclean end blocks automation: crash, power loss or emergency | Only an emergency does | This one. A thermal shutdown leaves the same trace as a power cut, so an emergency-only record can miss the case that matters most |
| B | A person clears the block with a separate "re-enable" action | A person clears it by starting a mode themselves | **Theirs.** It is one fewer thing to explain, and the start still passes every gate. The rest of this document assumes it |
| C | After Shut down with Fast Startup, the *startup* setting should apply | Treated as hibernate, so the previous session resumes | **Theirs for now**, if it can't be told apart reliably. Consequence: with startup set to `Nothing`, Dynamic may still resume after Shut down and power on. Say so in the interface |

A smaller point: they allow three attempts in 60 s after a wake; section 6 allows three retries
over two minutes at boot, when sensors start more slowly. Both are limited and retry only refusals
that sent no write.

### Requests to the safety design

1. Requalify a running session when the **power source** changes. D2 covers modes and levels only.
2. Record an "active session" marker, not just an emergency marker, if difference A is accepted.
3. Fix finding B (a Fixed profile after Dynamic survives a service stop) before step 4 here.
   Applying profiles makes that sequence routine.

**Fast Startup** hibernates the system session instead of ending it
([Microsoft](https://learn.microsoft.com/en-us/troubleshoot/windows-client/setup-upgrade-and-drivers/fast-startup-causes-system-hibernation-shutdown-fail)),
so the service probably sees a wake, not a start **[assumed]**.

### Contract with hardware support

`claude/design-hardware-community` exists and was read. The two designs fit, with three points:

- **Per-model capabilities apply to profiles.** Validate a profile against what this model may do,
  both when saved and when applied. A slot that is no longer permitted is refused with a reason.
- **The folder name may change.** That design recommends a distinct name for our settings folder,
  because another product is also called BladeControl. Settle it **before step 3**: renaming a
  protected folder later needs a migration.
- **Battery charge limit** is not part of a profile. If it ships and needs reapplying after a
  restart, that is a separate setting run by the coordinator.

---

## 9. What the interface must be given

Presentation belongs to `claude/design-interface`. The service must expose:

- IPC features, so unsupported controls are hidden or explained.
- Curves and profiles with built-in, in-use and running markers, and the document revision.
- Save results with per-point errors and warnings.
- The active profile, and whether current state still matches it.
- Automation: on or off, slots, startup choice, current power source, and one state among
  `Off`, `Idle`, `Waiting`, `Applying`, `ManualOverride`, `Refused` and `Blocked`, with a plain
  reason and last result.
- For every start: who asked (`Manual`, `Startup`, `PowerSource`, `Wake`), in status and events.
- Storage health, including "using backup" and "settings unavailable".

Four things users must be able to tell apart: automation is off; it is overridden by hand; it tried
and was refused; it is blocked and needs a person.

---

## 10. Plan

Each step is shippable alone and is one pull request unless noted. Each updates the documents it
makes stale and the changelog.

| Step | Content | Gate before release |
|---|---|---|
| **1a. Current GPU limits** *(built by the safety work, D1 and D2)* | Re-derive limits at every qualification. Requalify when mode **or level** changes, straight after our own change instead of waiting for the watchdog. Failed discovery means no limits, never the old ones | Reference machine: start the service in Balanced, switch to Silent, confirm 75/77/80 |
| **1b. Performance levels** | One shared level policy used by all four places. CLI and `runtime perf custom` included | Reference machine: each new level applied and read back; anchor recorded per level |
| **2. Coordinator** *(shared with the safety work; whichever needs it first)* | Move session start/stop out of the IPC dispatcher into the runtime. No behaviour change | Existing lifecycle tests unchanged |
| **3. User curves** | Protected folder, document store, IPC features, curve operations, start by name | Windows CI for permissions; one saved curve run live |
| **4. Profiles** | Profile operations and manual apply | Apply Silent + Dynamic, then stop; mode stays Silent |
| **5. Startup** | Guard, startup setting, limited retries, clearing a block by a manual start | Cold boot, killed service, Fast Startup on and off |
| **6. Battery and mains** | Power events, debounce, override, requalify on source change | Section 11 battery measurements |
| **7. Resume after sleep** | Built with the safety work | Owned by that design's tests |

The brief asked for the level fix to be first. I recommend 1a merges just before it and both ship
in the same release: 1b widens the exact situations in which 1a's defect bites. 1b is still an
independent change.

**Power-source requalification** moves into 1a if measurement shows the anchor changes on
battery, since that would be a defect today without any automation.

### Tests that stop step 1b recurring

1. **One source of truth.** The shared policy lists sendable levels. Parsers, client policy,
   restoration, packet policy, interface options and CLI help derive from or are checked against it.
2. **Whole-path test.** Every advertised CPU × GPU pair goes through the real dispatcher and the
   real `RazerClient` over the fake transport; the expected bytes must arrive. The present IPC test
   stops at a fake controller, which is why the second barrier was invisible.
3. **Interface contract test.** Every enabled option in `PerformanceViewModel` is sent through the
   real dispatcher.
4. **An honest fake.** `FakeRuntimeUiClient` runs requests through the same parsing as the service
   and rejects what it rejects.
5. **Dynamic starts from every sendable level**, and stop restores it.
6. **Overclock is still refused** in every layer and still readable.
7. For 1a: tests use the real `WindowsTelemetrySession` over a fake NVML whose anchor moves.

### Later, deliberately

- **Per-app profiles.** They need foreground detection in the user's session, a trusted way to
  report it, and priority rules over power automation. Wait until step 6 has proved itself.
- **Hotkeys.** An interface feature that can call `ApplyProfile` once step 4 exists. Low risk.
- **Live curve replacement, import/export, schedules, temperature-triggered profiles.**

---

## 11. Verified, assumed, and what needs hardware

**Verified by throwaway tests** at `7c324d1`: the four level barriers; frozen GPU limits; no
requalification on a level change; stop undoing a mid-session mode change; protocol behaviour with
unknown operations and extra members; the store's accepted bad inputs. The unmodified Runtime suite
gave 163 of 164 on Linux, the one failure being the known Windows-only semaphore test.

**Needs the reference machine**

| Question | Why it matters |
|---|---|
| Does firmware accept High, Boost, GPU Medium and High? | Step 1b |
| What is the GPU anchor at each level? | A new value makes Dynamic refuse, correctly, until validated |
| Does the anchor change on battery, and how soon after a mode or source change? | Steps 1a and 6 |
| Which modes and levels does firmware accept or change by itself on battery? | Step 6 |
| Are GPU temperature and margin readable on battery with the GPU idle? | Dynamic may be refused on battery |
| How long does applying a whole profile take? The pipe serves one request at a time | Step 4 |

**Needs a Windows check**

- `OnPowerEvent` delivers mains/battery changes to this host.
- With Fast Startup the service resumes instead of starting.
- Windows allows enough time at shutdown to record a clean ending. If not, automation is
  wrongly blocked at the next boot: the safe direction, but irritating.
- The installer's folder permissions survive upgrade and repair.

**Stale documentation to correct in step 1a.** `known-limitations.md` and `safety-model.md` say a
mode change ends a running session; the code now continues it. The safety model is normative, so
that disagreement is itself a defect.

---

## 12. Decisions needed

| # | Decision | Recommendation |
|---|---|---|
| 1 | Ship the GPU-limits fix ahead of the level fix, same release? | Yes |
| 2 | Startup restore opt-in, off after upgrade? | Yes |
| 3 | Block automation after **any** unclean ending, not only an emergency? (difference A) | Yes |
| 4 | Manual change wins until the power source next changes? | Yes |
| 5 | Keep Fixed out of startup and power slots until it is supervised? | Yes |
| 6 | One set of profiles per machine, editable by any signed-in user? | Yes |
| 7 | Resume a paused session after sleep by default? | Yes, once a person is present; both designs agree |
| 8 | After Shut down with Fast Startup, treat power-on as a wake? (difference C) | Yes for now, and say so in the interface |
