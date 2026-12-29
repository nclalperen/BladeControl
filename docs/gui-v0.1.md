# BladeControl GUI v0.1

BladeControl GUI v0.1 is a Windows-only .NET 10 WPF application for observing and
controlling an already-running BladeControl Runtime Core. It is a thin IPC client, not a
hardware controller. This document describes the GUI contract against the Runtime Core V1
surface; it assumes no newer backend capability.

## Architecture and ownership

```text
BladeControl.UI
    -> IRuntimeUiClient
    -> versioned JSON over the local named pipe BladeControl.Runtime.v1
    -> BladeControl Runtime Core
    -> validated telemetry, thermal-control, and Razer hardware layers
```

Production startup always selects `NamedPipeRuntimeUiClient`. The client connects only to
the local machine, refuses a pipe that was not published by a privileged account (see
[ipc-security.md](ipc-security.md)), validates protocol version and request ID, enforces
the 64-KiB response limit, and serializes all exchanges because the V1 server exposes one
pipe instance and handles one request per connection. The explicit `--design`
launch mode may use synthetic data for development preview, with a made-up [stress test](#stress-test)
instead of the real one; production never falls back to it.

The GUI does not open HID, EC, PawnIO, LibreHardwareMonitor, or NVML; acquire the runtime
ownership semaphore; instantiate `BladeRuntime`; send raw Razer packets; or reproduce
interpolation, hysteresis, rate limiting, watchdog, emergency handoff, or performance
restoration logic. Runtime Core remains the sole hardware owner and validates every
state-changing request again. The GUI starts one program, `Diagnostics\BladeControl.Cli.exe` beside it, and
only when someone presses Start test.

The client uses the typed V1 operations for status, provider-only fast telemetry, full
diagnostic snapshots, doctor, performance, fan state, cursor-based events, built-in
curves, performance/fan applies, thermal-session start/stop, and the switch of the service's own
record ([Record](#record)). The files of that record are not asked for over the pipe: the app only reads
their folder. Diagnostics is read-only
and there is no raw, force, unsafe, or debug-console surface.

The GUI presents two surfaces over one shell. The compact daily-use control panel is the
default; the application with the sheet described below is the full window. Both
share a single `ShellViewModel`, a single `RuntimeConnection`, and therefore a single
polling loop — see [Compact control panel](#compact-control-panel).

The full window is one long sheet that scrolls, with five places under each other: Curve, Charts,
[Stress test](#stress-test), Diagnostics, and Settings. Their names are at the
top; each brings its place into view. On the right side is the same control panel as in the small window. The names, the first line and the panel never
scroll away. Every control for the fans, the modes and the levels is there and nowhere else. The
theme is a very dark teal with rounded cards in a lighter one. What is in use is filled in warm white
with a tick, what is chosen and not applied yet has a dashed edge, and good, warning, danger and
disabled states are distinct. The window opens at 1400 x 940 the first time, or as large as the
free part of its screen, and after that at the size and place it had last. It resizes down to
1000 x 692, or to the free part of a screen with less room. If its place is on no screen any more, it
opens in the middle of the main one. `FullWindowPlacement` works this out.

## Connection lifecycle and freshness

The UI is usable when Runtime Core is absent:

- Startup begins in Connecting and attempts a bounded, read-only status request.
- While online, one cancellable polling loop starts a cycle at approximately 500-ms
  cadence. Status and provider-only telemetry are refreshed each cycle and events
  approximately every second. Performance/fan state and doctor qualification are read
  after connection or reconnection, after relevant commands, or by an explicit
  refresh; performance/fan state also when the runtime reports a performance change, when a
  session ends, or when one was started elsewhere and the last reading is more than 25 seconds old.
- Events are fetched in their order, 16 at a time. While older ones are still being fetched during a
  session, the newest are looked through as well, so that a performance change shows at once.
- While the small panel or the full window is open on the screen and the runtime is
  Stopped, the UI also looks who has the fans and which mode is on: at once when the window
  opens, then every ten seconds. A look only reads and is kept out of the event log. It is
  not made for the notification-area icon alone, nor in any other runtime state. After 25
  seconds without an answer the state counts as not known.
- The laptop sometimes answers a question without values, and that looks like Balanced, Auto or the
  level Low. So in every reading of mode, levels and fans the first answer counts at once only if it
  equals the last one that counted. Otherwise the first answer that comes twice counts, among three at
  most. From the second question on the last one that counted has no say: an odd answer can look just
  like the state before a change. Three different answers count as no answer. The speeds are not
  compared. After a command or a reported change nothing counts as known, so the new state is asked for
  at least twice.
- The GPU limits while Stopped come from the doctor report and count only when the looks
  before and after it show the same mode and levels. While a Fixed is watched they come from the
  status, as while Dynamic runs.
- While a thermal session is Running, graphs use the authoritative telemetry embedded in
  runtime status and do not trigger a second provider acquisition. Otherwise telemetry
  comes from Runtime Core's `GetTelemetrySample` operation, which reads only the shared
  CPU/GPU control providers. The full diagnostic snapshot, including firmware state, is
  reserved for an explicit Diagnostics refresh. The UI never acquires sensors itself.
- A transport failure changes the UI to Offline, disables state-changing actions, and
  retains last-known values only with stale/offline presentation. Telemetry more than
  three seconds old is marked stale. A status counts from when it was asked for, not from when it
  arrived. If it names an end of Dynamic or Fixed that came after that, it counts from then.
- **After a pause of the app itself, such as a sleep, nothing old counts as new, and nothing is called
  lost at once.** The UI notices by a clock that nobody can set that it did not run for more than three
  seconds. The service then has ten seconds to answer. Until its first new answer a failed question is
  asked again after half a second instead of moving the connection offline. When the last status is too old to
  count, the first line, the header, the fan tile and the icon near the clock say meanwhile that the fans are being
  read, without yellow. An emergency or a fault keeps its words, but if the service was still giving the fans back before the
  pause, that was no fault yet, and does not become one before the service has answered. After the ten seconds it is as at any other time: offline,
  or not known, and in an emergency a screen reader says so then, once. With a service that sends no `FixedProtection` none of this applies.
- Until the service has answered for the first time, it counts as starting: every text says so, and none says
  offline. That holds until 90 seconds after the start of the app or 4 minutes after the start of Windows,
  whichever is later, because Windows starts the service late.
- Offline mode performs one conservative read-only reconnect probe every five seconds.
  Reconnect also permits an immediate manual probe. The single poll gate prevents
  duplicate loops and overlapping status requests.
- Backend rejections and protocol errors are surfaced without pretending that the pipe
  disconnected. A transport error is what moves the connection offline.

State-changing commands are globally limited to one in flight. Buttons are disabled
while that command is pending, backend messages are shown to the user, and a failed
command is never retried automatically.

## Safety gating

The GUI applies these preconditions before sending a request:

| Action | Required Runtime Core state and health |
| --- | --- |
| Apply Balanced, Silent, or Custom | Online, no command pending, state `Stopped` or `Running`. While Dynamic runs or a Fixed is watched, which is `Stopped` too, the service must also answer, its readings must be at most three seconds old, and its status must say that it would take a change. Custom also needs another level than the ones known to be on, and one the service lists as allowed |
| Apply Firmware fan control | Online, no command pending, state exactly `Stopped` |
| Apply Fixed fan targets | As Firmware. A new Fixed also needs a doctor report in which nothing is missing but a cooler laptop; without a report it is open. A new speed for a Fixed that may be on, and a Runtime Core that does not watch Fixed, need no report |
| Start Dynamic Cooling | Online, no command pending, state exactly `Stopped`, no Fixed profile in force, and the latest doctor report says `ThermalOwnershipReady` |
| Stop Dynamic Cooling | Online, no command pending, state `Running`, `Faulted`, or `EmergencyHandoff`. After a Fixed the same action is called **Stop Fixed**, and **Stop fan control** after an emergency that the app did not see begin |
| Reconnect | Read-only; available while Offline |
| Exit UI | No runtime command is sent. A running [stress test](#stress-test) ends |

A Fixed that Runtime Core watches has the state `Stopped` too, with the profile `Fan/Fixed` and
`FixedProtection.IsWatching`. `Running` is only Dynamic.

Runtime Core rejects fan-profile applies unless its state is `Stopped`, and performance applies
unless it is `Stopped` or `Running`. The UI offers each in the same states, so the mode and the
levels can be changed while Dynamic runs, and the fans only once it is stopped.

While Dynamic runs or a watched Fixed is on, a change of the mode can leave the laptop too hot for it and
end it, and with Dynamic that normally locks fan control. So Runtime Core refuses one when the laptop is
too warm for it, and says in every status (`PerformanceChange`) whether it would. The UI follows that
answer and has no limit of its own:

- **Too warm:** the three modes and Apply are locked, and a sentence names the chip, its temperature,
  from when on it works, and the way out: Stop for Dynamic, Firmware for Fixed. It stands under the modes, or beside Apply while the levels
  are open, and is the help text of what it locks. Levels that are open stay as chosen.
- **Cannot tell:** they are locked too when the service cannot tell, when it is one that does not say,
  when it says something this version does not know, and when the UI's own readings are older than
  three seconds or missing.
- **Levels that the service does not list** can be chosen but not applied. Today it lists every pair.

Without an answer nothing is locked while neither runs. The last answer counts until the next
one, half a second later. If the service refuses after all, the message says that the mode was not
applied and why.

While Dynamic is chosen and the doctor report keeps it from starting, two sentences above the locked
button say what is missing and what to do, in both windows, and the button reads both out. The first
line that fits counts:

| Doctor report | What is said |
| --- | --- |
| None yet | It is still being checked |
| `RazerHidAvailable` is no | The laptop's fan control can't be reached; restart Windows |
| PawnIO is not installed | Dynamic needs it; install it from its maker, then restart Windows |
| PawnIO is not safe for thermal ownership | Windows does not confirm that it is genuine; install it again |
| A reason says that a chip's temperature "reached" a number | Too warm now, with the chip and its temperature; start once the laptop is cooler |
| CPU temperature is not healthy | It can't be read right now; wait, then restart Windows |
| GPU is not chosen, or its temperature is not healthy | The same for the graphics card |
| `GpuThermalLimitsKnown` is no | The heat limits are not known; Firmware works without them |
| Anything else | Dynamic can't start right now; Diagnostics has the reason |

The same two sentences stand there while Fixed is chosen and can't start, in the place of the words about
what Fixed does with heat. "Apply Fixed" is locked then and reads them out. The lines are the same, but
the ones about PawnIO and "anything else" name Fixed, and two things lock nothing: a chip whose
temperature was read and is only too warm, and a report that is not there yet. Runtime Core looks again
at the press and names what is too warm. Each chip counts by itself: the processor can be unreadable
while the graphics card is only warm. A report that says no is asked for again every ten seconds.

Only when the service confirmed it, the advice for a laptop that is too warm says "Firmware is on"
too, and the one for unknown heat limits says so instead of "Choose Firmware". Runtime Core's own
reasons are on Diagnostics only. A start that Runtime Core refuses after it was pressed shows its
reason as it is.

Thermal readiness in the GUI is only an early gate;
Runtime Core performs the authoritative qualification again before entering Manual mode.
Fault and emergency status, stale sensors, blocked reasons, and backend errors remain
visible rather than being hidden.

### What the messages promise

- **The first line of both windows says who controls the fans.** It is on top of the panel and never
  scrolls away. It names an owner only when the service confirmed one and the last look at the fans
  is not too old; otherwise it says that this is not known. While Dynamic runs it has a Stop
  button. An emergency, a fault, or a lost service fills it with color, with Stop Dynamic,
  Stop Fixed, Stop fan control or Reconnect. A screen reader and the Windows notification use the same words.
- **"Not known" stands beside the choices only when it really is not known.** While a command runs, the
  words beside "Performance" and "Cooling" say "Changing…". While the laptop is read again after it,
  after the app or a window was opened and after a sleep, they say "Reading…", as does the row "Performance" in
  Diagnostics, and the fan tile says "reading" unless it can name the target. That ends with the answer.
  "Not known" stands there when the reading failed or is too old, when the service is silent or lost, and
  when the answer does not fit: the two halves of the laptop disagree, or a fan is in Manual that nobody
  set. What is locked, and what is chosen but not applied, is said instead of any of these.
- **Fixed keeps one speed until the laptop gets too hot.** Runtime Core checks the temperatures
  while a Fixed holds the fans, speeds both up when it gets too hot, and goes back to the chosen speeds
  once it is cooler. While Fixed is chosen, the panel says that both speed up if it gets too hot; while
  it is on, the first line says so. With both fans at 5000 RPM nothing can speed up: both places then say that
  this is the highest speed, and that the laptop takes over and Fixed ends if it gets too hot and stays so. That they go back, it says only once heat has raised them. While
  heat holds the fans up, the first line, the header and the fan tile are yellow and name the higher
  speed; the sliders and the flat line keep the chosen ones. At 5000 RPM on both fans nothing can speed
  up, so the header and the tile name the chosen speed, in yellow, and the first line says that the
  laptop takes over and Fixed ends if it gets hotter and stays so.
- **Only after Dynamic does heat lock fan control, and there "normally".** The one exception is heat that
  comes from a change of the mode or a level outside BladeControl, as long as it is not real heat; a
  pause such as a sleep is none (see [safety-model.md](safety-model.md)). While a Fixed is watched, the
  sentence under the white marks says that Fixed ends. Missing readings, lost fans and BladeControl's own
  errors still lock after a Fixed too.
- **When Dynamic or Fixed ended by itself without a lock, the first line says when and why,** and what
  to do, until the next Dynamic, Fixed or Firmware that worked: an interruption such as a sleep, a
  change of the mode or a level outside BladeControl, a graphics card that did not name its temperature
  limits, or for Fixed heat that lasted, or too hot again and again. After heat that lasted it says that nothing is locked and to choose Fixed again once it is cooler.
  The service calls that `Emergency`; for the UI it is none: no message of Windows, no mark on the charts,
  no advice to restart. It does so only once the fans were read in Auto. For any other reason it points to the event list. The time is
  when the service noticed it, which after a sleep is about when the laptop woke. No text says that the
  laptop slept: a very busy moment looks the same to the service.
- **While the service still gives the fans back by itself, that is no fault yet.** After an
  interruption it tries for about 15 seconds. As long as it certainly does, the first line, the header
  and the fan tile are yellow and say so, the choices wait, and there is no "What to do", no message of Windows and
  nothing spoken by itself. Stop stays. If the laptop has not confirmed it after that, the fault comes with everything that belongs
  to it. After a changed clock, a change from outside, missing limits of the graphics card or heat that ended a Fixed it is a fault at once, and after a press that
  was cut it can be one at once. A new speed for a watched Fixed that a pause cut shows yellow first.
- **A protection that nobody confirms is not promised.** When the service falls silent or is lost while
  a Fixed was on, the first line says that it is not known if anything watches the temperature. In a
  fault, and after a change of the fans that failed, nobody watches, and it says that. It says nothing
  about Fixed in a fault in which BladeControl had found the fans in Auto. A service from before Fixed was
  watched sends no `FixedProtection`: with it both windows warn, as they always did, that Fixed does not
  watch temperature.
- **In an emergency, a fault or with the service lost, "What to do" stands beside the first line** of
  the full window, in the same color and height, with the steps to take. It names Stop only
  after a fault in which the service would try the handover again. It does not scroll away.
- **In a fault the button names what failed.** It is called "Stop Fixed" when a Fixed was on last, and
  "Stop Dynamic" otherwise. An app that did not see what was on goes by the service: Fixed, when it has
  run no Dynamic since it started, or when a Fixed ended after the last Dynamic began. Every text that
  names the button uses the same name. The action is the same: the service tries the handover again.
- **After an emergency it names what the app saw on last:** "Stop Dynamic" or "Stop Fixed". The service does not
  say which of the two it was. So an app that was started after the emergency calls it "Stop fan
  control". With a service that does not watch Fixed it is always "Stop Dynamic": such a Fixed has no emergency.
- **After an emergency, the only advice is to restart Windows.** The runtime refuses fan and
  performance changes until then, also after a new start of its service. The message says "Too hot"
  only when the runtime reported heat; lost readings and other safety stops are named as such. When
  the runtime could not verify the return to firmware Auto, the message says BladeControl cannot
  confirm who controls the fans.
- **A fault that Stop can end is not called a lock.** A fault without an emergency lasts until a Stop
  that works or a new start of the service. While the service would try the handover again, both
  windows say "Press Stop Dynamic first", or "Press Stop Fixed first" after Fixed, and "Thermal ownership ready" on Diagnostics says "Not now",
  in red. While the service still gives the fans back by itself, it says "Not now" in yellow, and to wait a moment. Once the service falls silent in such a fault, both windows say "Not known" and that the
  service does not answer right now. The first line then advises to restart Windows. Every other fault,
  and every emergency, is called "Locked", also while the service is silent.
- **While the service does not answer, or nobody knows who controls the fans, nothing looks calm.** The
  first line and the header are yellow then, and nothing on Diagnostics is called healthy. While the
  service is silent or lost, nothing there has the good color either. After a
  fault the header keeps the fault's words and its red dot, also while the service does not answer.
  While the fans are being read again they only say so, without yellow.
- **A change says whether it changed anything.** "Silent was applied." stands for a change, and "Silent
  was already on. Nothing was changed." for none. The same goes for Firmware and Fixed. These are the
  app's own words, the same in both windows and for a screen reader.
- **Stop does not claim to have stopped what was over.** After an emergency it says "Fan control had
  already ended. Nothing was changed.", and when the laptop takes the fans after a fault it says that.
  Such news is neither a success nor an error, and goes away like a success. In a fault in which
  BladeControl had found the fans in Auto there is nothing to stop: it says "Nothing was changed." and why.
  If Dynamic or Fixed was over before the press, and the UI had not heard of it yet, it says "Dynamic had
  already ended. Nothing was changed.", or the same with "Fixed".
- **A new speed for a Fixed that heat holds up counts later.** The message says "Fixed was applied. The
  new speed counts as soon as the laptop is cooler.", and is no success either.
- **A failed command says what did not happen, what the laptop is on, and the runtime's reason word
  for word.** It is red, and stays above the sheet. The cooling choice returns to what the runtime reports. The
  small panel leaves the reason out; its "Why?" opens the full window, which has it.
- **A change that ends Dynamic is an error too, although it was applied.** The service refuses one
  that it knows to be too warm. But the new mode has to qualify like a new session, so if the laptop
  does not qualify in it after all, the service has taken the change, hands the fans back and locks. That can also come a second later, when the laptop is above the new mode's
  limits. The message then says that Dynamic ended, with the service's reason, and the mode shown is
  the one the service says it left. The service may ask three times for the GPU's limits, five
  seconds apart, before it gives up. So this holds for 20 seconds after the change, although the
  message that it was applied goes after eight: the error then appears anew. Three times without limits
  lock only when BladeControl sees heat or something else fails too. A Stop, another command or
  a newer message in between ends the link. After a change that changed nothing, a later end of Dynamic is not put down to it.
- **Dynamic can also end without a lock.** Such an end is put down to a change only while the change's
  message stands. If the laptop has just been paused, by a sleep for example,
  or the mode or a level was changed outside BladeControl, the service ends Dynamic and locks nothing. After
  a pause the message of the change says "Silent was applied, but Dynamic ended." and then why, in the
  words of the first line. The advice to start Dynamic again comes once the laptop has the fans, and
  goes once Dynamic or Fixed is on. After a change from outside the message goes without an error: the change here did
  not end Dynamic, and the first line says what did. If the graphics card did not name its temperature
  limits three times, and BladeControl sees no heat and nothing else fails, the end comes about 10
  seconds after a change or 15 after a start. The message is gone by then, so normally only the first
  line says why. If the third time comes right at a quick change, the message of that change says it too. If it is still not confirmed that the laptop has the fans when the
  service stops trying, that is a fault that Stop can end. When a change failed and Dynamic ended
  without a lock, its message says "Dynamic ended." too, but not after a change from outside. A Stop
  is never put down to a change, whether pressed in either window or sent by the command line. A service that does not say
  why Dynamic ended gets the older words: that nothing is locked, that Dynamic can be started again,
  and that Diagnostics has the reason in its event list.
- **A start that ends at once is an error, not a success.** While "Dynamic was started." stands, and for
  an end with a lock within 20 seconds of the start, an end makes it "Dynamic was started, but ended again.", with the same words after it as for a change
  of the mode. If the mode was changed since the start, the end is put down to that change.
- **An emergency or a fault leaves no older success on the panel.** Any other message that something
  worked goes with it.
- **A message that only says something worked goes away by itself** after about eight seconds, in
  both windows. A failed command's message stays until the next command, and a warning, an
  emergency, a fault or a lost service for as long as it is so.
- **A dashed edge means "chosen, not applied"** and nothing else. A locked button is written thin
  and has no frame.
- **Without a connection, BladeControl says it cannot tell who controls the fans.**

## The sheet and the panel

The sheet shows; the panel beside it changes. Start test in the place of the [stress test](#stress-test) is
on the sheet too, and changes no fan, mode or level. The whole text of a result that the panel shows in a
few words is above the sheet.

A name at the top, or Diagnostics or Settings in the panel, brings its place into view, with the
mouse and the keyboard. The marked name follows the scrolling. At 1400 x 940 the curve and all four
charts are in view without scrolling, unless a message is above them. In an emergency, a fault or with the service lost, the charts
come first and the curve after them.

A chart out of view does not draw, and shows the newest readings once it is back. Diagnostics is shown
afresh when it comes into view. The mouse wheel scrolls the sheet also over a closed drop-down, which
it never changes, and over a list that is at its end.

An older settings file can name a page that is gone, such as Dashboard; the window then opens on
Curve.

### Performance

The panel initializes its selection from the first actual Runtime report. **Refresh**, in the full
window only, reads the mode and the fans again. Synchronization is read-only and never applies a
profile. A mode or level changed by a shortcut or other
software while Dynamic runs is read again, and the selection follows it unless a choice is
waiting to be applied. A change made by another client, such as the command line, is read
again whether or not Dynamic runs. A read that fails is tried again on the next poll. After an
emergency, when the runtime refuses reads, the panel shows the state the handoff read back. After
a fault it refuses them too and names no state, so both windows show the mode and levels as
unknown and tick none.

What the panel offers and what Runtime Core accepts are the same list, `PerformanceLevelPolicy`:

| Choice | Selectable and accepted |
| --- | --- |
| Mode | Balanced, Silent, Custom |
| Custom CPU level | Low, Medium, High, Boost |
| Custom GPU level | Low, Medium, High |

A level that list leaves out is shown disabled as **Locked**, and any other level is refused
before anything is written. Dynamic also refuses to start while the laptop is in Custom with a
level outside the list.

Overclock is not listed. If Runtime Core reports it, or the two zones disagree, the actual state
is shown without substituting Balanced and Apply remains blocked until the user deliberately
chooses a listed mode and levels. Apply is available while Runtime Core is `Stopped` or `Running`.
While the zones disagree, or the mode is one BladeControl does not know, Runtime Core refuses every
change of the mode before anything is written, so the sentence beside the choices promises none.

While Dynamic runs, a change leaves it running, and is locked while the service would refuse it (see
Safety gating). From the request until the app has read the laptop
again, no mode has a tick and the GPU's limit is "not known". After it the mark is the limit Runtime
Core uses. After a change made here to Balanced, or to Custom with the GPU on Medium or High, the limits
the driver reports count at once. After any other change, and one from outside, it is the stricter of
old and new until higher ones are confirmed. If the driver names no limits after a change, the lowest
known ones count until it does, also after a change made here. After a change to Balanced the limits in
force stay instead, if the laptop's full state was read. If another program changes the GPU level inside
Custom to one with lower limits, only the point from which both fans run at full moves at first; the
others follow when the driver names the new limits again, about five seconds later. Higher limits count
only then (see [safety-model.md](safety-model.md)).

### Cooling

The panel separates three cooling concepts:

- **Firmware** sends the typed Auto fan profile while the runtime is stopped.
- **Fixed** sends explicit Fan 1 and Fan 2 targets from 2000 through 5000 RPM in 100-RPM
  increments. **Link fans**, in the full window only, keeps both on one speed or sets them apart;
  both values remain explicit in the typed request. The sliders start from the speeds in force, if
  any. While Custom is in use and the slider, or the lower one of two, is below 3,800 RPM, a sentence
  under it says "In Custom, Fixed may stay near 3,800 RPM. Firmware can be quieter." It follows the slider,
  also before Apply Fixed.
- **Dynamic** starts and stops Runtime Core's closed-loop controller.

### Curve

It draws the CPU and GPU curves as the service gave them, never the local edits, and says
whether they are in use. While Dynamic runs the lines are thick, two rows say from where on the fans
run at full speed and where the laptop takes over, and a dot marks what is asked for now. The speed,
the dot and the sentence come from the service's latest `ThermalDecision` event; without one that is
less than three seconds old there is no dot. In every other state the lines are thin and the rows are
gone, but for a watched Fixed, which ends at the same points. With Fixed in use a flat line shows the chosen speed, which holds until the laptop gets too hot, or
two lines when the fans have two speeds. The sentence above it, the target under the real fan speed in the
panel, the chart of the fan target and Diagnostics then name both. While heat holds the fans up, the panel
says "raised to" and that one speed; the line stays at the chosen one.

**Curve points** opens the table, also after an emergency and without the service. The editor in it
loads Runtime Core's immutable `default` CPU/GPU document as soon as the service answers, whatever
is in view, and supports local point editing, add/remove, validation, reload, and JSON copy. Each
CPU and GPU curve requires at least two points, temperatures strictly increase and remain above
0 C and below 120 C, RPM never decreases, and dynamic targets are 3000-5000 RPM in
100-RPM increments.

Runtime Core V1 exposes no user-curve save/apply IPC and rejects every start name except
`default`. Accordingly the editor clearly marks Apply unavailable: edits are not saved or
sent, and Start Dynamic Cooling always starts the backend's immutable `default` curve.
See [GUI backend needs](gui-backend-needs.md#2-add-typed-saveselect-support-for-user-thermal-curves).

The real speed of both fans comes from Razer `0x0D88` through the service. It is only shown: no colour,
warning, sentence or lock hangs on it. `0x0D81` is what was last asked of the firmware. It is shown only as
firmware-reported fan state and never as the real speed. Runtime Core's commanded value is called the target.

### Charts

Charts renders lightweight real-time charts from IPC samples only:

- CPU package and GPU temperature;
- effective fan target;
- CPU package and GPU power when supported;
- CPU and GPU utilization when supported.

The app keeps the samples of the charts in an in-memory fixed-capacity ring sized for approximately
two samples per second and at most 120 seconds, and a line above the charts counts them ("241 samples
in these charts"). The user can select a 60- or 120-second window. The compact panel keeps 120 seconds
of its own whatever is selected here, and **Clear charts** empties both. Duplicate or
out-of-order timestamps are ignored, unavailable metrics become gaps, and a line above the charts says where the latest sample comes from: read by Dynamic, read while
Fixed is on, read while Dynamic is off, or read for Diagnostics. A line marks the moment of an emergency while it is still on the
charts. The app itself writes none of these samples to disk, its charts do not grow without bound,
and offline/stale data pauses with an explicit label.

### Diagnostics

Diagnostics is a read-only health and provenance surface with these groups:

- **Readings:** temperature, power and utilization of CPU and GPU, how fresh they are, and the
  telemetry health of the thermal session.
- **Cooling and performance:** thermal session, fan target, the real speed of both fans with its age, or
  why there is none, the firmware's fan mode and reported fan state, the last watchdog observation, the
  mode in use with its levels in Custom, and the mode as it was last read.
- **Runtime:** connection, pipe, state, session, active profile, protocol, event count,
  failure, emergency status, the version of this app, from its own file, and the runtime version, as the
  runtime itself reports it. The latter is yellow when the two differ. The last row, "Record", says whether
  the service writes its own record, in the words of the table in [Record](#record).
- **Razer:** HID availability, watchdog zones, zone agreement, known Auto/Manual state,
  and the firmware-reported fan values, which are what was last asked for and not the real speed.
- **Telemetry:** CPU Package health/provenance, GPU/NVML health, deterministic GPU
  selection, selected GPU and PCI ID, LibreHardwareMonitor version, ACPI availability,
  and thermal-ownership readiness.
- **PawnIO:** installed/file version, service state, driver path, Authenticode status,
  Windows trusted signer, embedded and timestamp signers, SHA256, diagnostics, and whether
  provenance is safe for thermal ownership.
- **Scheduler:** requested and actual cadence, execution/lateness, completed cycles,
  overruns, maximum overrun, skipped deadlines, scheduler health, and last acquisition
  duration.

Runtime events are consumed with a sequence cursor, shown newest first, filterable by
kind, and bounded to 500 entries in the UI ("240 events kept in the app (500 at most)"). **Clear all
events here** empties this list, also of the kinds that the filter hides. When the list is full,
the oldest event of the kind that has the most goes first. So the routine events of Dynamic make room, and a sleep, a fault or a
changed mode stays far longer. The last 30 seconds of the routine events are kept whole too, unless
they alone would fill the list. Each line has its day before its time, because it can stay for days;
the copied text has the whole date with the year. Both are the local ones. The
list, and so the copied text, can also say when the laptop slept and when its screen was on or off
(`PowerNotice`). After a cursor gap or a restart of the runtime a message above the list says
"Events are missing from this list, or the service started anew." Structured decision, watchdog, exchange, timing, result, and session detail can be
expanded. No event has the good color, not even one the service reports as a success: a look that found
no GPU limits is reported that way too. **Refresh diagnostics** explicitly runs fresh provider qualification and the
full firmware diagnostic snapshot; ordinary monitoring never runs that heavyweight read.
**Copy diagnostics** creates a text snapshot. It works without a service too, and begins with the versions
of the app, the service and Windows. It is meant for a report on a public page, so the path of the user's
folder, the computer's name, and the user name in a path (after `\` or `/`) or in `computer\user` are
replaced by a mark such as `[computer]`. Everything else stays as it is, and so do the three versions at
the top. If a [stress test](#stress-test) was started since the app was opened, the copy has one line about
the last one, with the reason of its end or why it did not start. A saved record ([Record](#record)) is
another file, and the app cleans nothing in it: the service has done that before it wrote a line. There is
no hardware-write console. A number and its unit
stay on one line there; the copy has ordinary spaces.

The service's watchdog looks when the service starts and every five seconds while Dynamic runs or a Fixed
is watched, and at no other time. While Dynamic runs it has to see both fans in Manual, so "Known Auto: No" is no bad news then. The same holds
for a watched Fixed. No time says when that began, so there a look older than 15 seconds counts as past.
Later, "Last watchdog known Auto: No" says that it did not confirm both fans in Auto when it last looked.
What it saw before the session, or before the service fell silent, is called "Last watchdog fan mode" and
says when that was.

A watched Fixed has the state Stopped, but its rows are those of something that runs: "Fixed, watching the
temperature", "Live", "Healthy", and "Scheduler" without "Last". While heat holds the fans up, "Fan target"
names that speed, the chip that caused it and the speed that was chosen. "Real fan speed" stands below it
and is what the fans really do. Only the session ID stays "Last
session ID", because it is Dynamic's. When the last look at the fans speaks against that Fixed, nobody
knows who controls them, and none of these rows says "Live" or "Healthy". Readings that are too old are
called "Stale" in either case, never "Stopped".

The rows for the temperature of each chip say "Too warm", in yellow, when the report says no to it only
because of that. "No" is left for a temperature that could not be read.

In every other case while Runtime State is Stopped, the watchdog, telemetry, and scheduler rows describe the finished
session rather than a current fault: they are called "Last watchdog fan mode", "Last session
telemetry", and "Last session scheduler" and shown muted, so a Balanced+Manual watchdog reading,
stale thermal telemetry, or a degraded scheduler count left over from a successful stop is not
mistaken for a live problem. The telemetry row says "Healthy" only while Dynamic starts, runs or
stops or Fixed is watched, the service answers and the readings are at most three seconds old. Otherwise it says "Old
readings", "Not known" (the service does not answer) or "Session over". Scheduler health says
"Healthy" only while Dynamic runs or Fixed is watched, under the same conditions, and otherwise keeps what was counted
without the word. Any other word of the service, such as "Stale", stays. In an emergency or a fault
"Thermal ownership ready" says "Locked", whatever the sensors allow, "Not now" in a fault that Stop can
end, and "Not known" while the service does not answer, unless that is a lock. While the service is silent
or lost, the group is called "Last reported thermal ownership qualification", or only "Thermal ownership
qualification" when the app has no report, as after a loss. While the service is silent, "Connection"
still says "Online", with "The service does not answer." under it. Provider-only GUI
monitoring telemetry is a separate, genuinely live reading and is called "Monitoring".

## Compact control panel

The compact panel is the default launch surface: a 400-px wide, 692-px high, borderless
rounded window placed at the bottom-right of the work area of the monitor under the cursor. It
keeps that height in every state. On a screen with less room it is lower and its middle part
scrolls; the first line, the row that applies something and the bottom line stay in view.
Placement is computed in physical pixels from the per-monitor effective DPI, so
it is DPI- and multi-monitor-aware. It is hidden from the taskbar, Escape hides it, and the
header is drag-movable.

Under the name, as at the top right of the full window, stands who controls the fans: "Firmware · the
laptop decides", "Fixed · 3,500 RPM" (or both speeds), "Fixed · raised to 5,000 RPM" while heat holds the
fans above the chosen speed, "Fixed may still be on", "Reading who controls the
fans", or "Not known who controls the fans". The last is also said
whenever the service does not answer. While Dynamic runs, starts or stops, and after an emergency or a
fault, the panel names the state in a few words and the full window by its name. When the service is lost,
the panel says "Runtime offline" and the full window what was reported last, such as "Last reported · Fixed"
after a watched Fixed.

It shows the BladeControl identity, Runtime Online/Offline, temperature, power and load of CPU
and GPU, and how fast both fans really turn, such as "3,100 / 3,200", with "target 5,000" small under it.
Without a Fixed or Dynamic "the laptop decides" stands there. A fan speed older than 15 seconds, counted
from when the app asked, becomes "—", and nothing else changes with it; Diagnostics says why. A service
that does not read the real speed has the tile from before: "Fan target", the number and "RPM, asked for".
Readings of the chips that are too old are grey, with the time they are from; for a missing one it says when
the last one was.

Below them is one line for each chip, from 40 to 100 °C, with a white mark. While Dynamic runs or a watched Fixed is on the
mark is where the laptop takes over if the chip stays that hot (the CPU for about five seconds, the GPU
for about one; a second, higher limit of the GPU counts at once), and the line is yellow from where
the fans run at full speed. In every other state it is where the chip slows itself down, and nothing
is yellow. The numbers are the ones Runtime Core reports as in force; the app has none of its own.
Without a number there is no mark but "not known", and without the service no line at all. While
stopped, the GPU's number counts only once it belongs to the mode that is on, which takes about ten
seconds after the panel was opened or the mode was changed. Until then it says "GPU: reading". That
becomes "not known" when a look or a report fails, when the driver names no limits, or after 25 seconds
without a number.

The last two minutes of both temperatures fill what room is left. When it gets tight the graph goes
first, then the lines, for which one row of words stands in, and then the space around the dividing
lines. The graph is never lower than 56 units, and a message takes its place only if there is no room for
both. While a watched Fixed is on, the sentence about the white marks stands there too. The graph is a little
lower then, and stays while both fans have one speed, also when heat has raised them. With 5,000 RPM on both
fans it is lower still, because the sentence at the top is longer then. It goes with two speeds, because the
second slider takes the room, and while a sentence under the modes says why they are locked, as on a laptop
too warm for a change. While Custom is in use and Fixed is open there is no graph in the small panel and none in
the smallest full window: the line with the levels and the sentence under the slider take the room. The strip of a
[stress test](#stress-test) takes room too: while one runs, and while its end still stands there, the graph can
go with one speed as well.

Only one part is open at a time: the Custom levels, the Fixed speed, or Dynamic. The one asked for
last opens, and the other becomes one line with a button that opens it. A running [stress test](#stress-test)
with its Stop test, the newest result, the
words about a Fixed that is only chosen or what it is missing, and the button that applies the open part have their own
place below the part that scrolls, so nothing can cover them.

Performance offers Balanced, Silent, and Custom. Balanced and Silent apply immediately
through one typed request; Custom shows the CPU and GPU levels that
[Runtime Core accepts](#performance) and requires an explicit Apply, which is locked while these levels are already on. Undo takes back a Custom that was not applied. Every apply is single-flight,
permitted while Runtime State is Stopped or Running, never retried automatically, followed by an authoritative refresh, and — on failure — reverted to the
state Runtime Core actually reports.

Cooling offers Firmware, Fixed, and Dynamic. Fixed has one slider for both fans, over
2000–5000 RPM in 100-RPM increments, or one for each fan while they have different speeds or are not linked;
dragging it performs no hardware write and the explicit Apply sends exactly one typed request.
Beside Apply Fixed stands, in every mode, "The fans need time: from 2,000 to 5,000 RPM can take more than a
minute.", unless there is a reason why Fixed cannot be applied. In Custom, below 3,800 RPM, the
sentence under the slider says that [Fixed may stay near that speed](#cooling) and that Firmware can be quieter; its place stays when the
speed is higher, so nothing moves.
Dynamic exposes readiness-gated Start; Stop is in the first line. The GUI runs no thermal algorithm of its own.

Settings, Diagnostics and Full window at the bottom open the full window there; in the full window the
last one is Small panel and leads back. The full window
is created lazily on first request, so there is never a second `MainWindow`, `RuntimeConnection`, or polling loop. While it is hidden, its
charts stop repainting but the app goes on collecting samples for them, so switching surfaces loses
no samples. The panel's own graph does not depend on it. Hiding or exiting the GUI never stops Runtime thermal control.

## Stress test

The load is made by a program of its own, `Diagnostics\BladeControl.Cli.exe` in the folder of the app. It has
to be of the same version; a missing one, one that does not start and another version give one sentence.
Nothing starts it before someone presses Start test. After that it can take some seconds until the load begins,
because the program first asks the service. It does not look for the graphics card. In the design preview the
test is made up, and nothing puts a load on the laptop.

Its place on the sheet, between Charts and Diagnostics, has the choice of CPU, GPU or both, of 2, 5 or 10
minutes, and Start test. This version tests only the CPU: load on the graphics card is switched off. So GPU and
"CPU and GPU" are grey from the start, without a connection and before any press too. One sentence under the
choices says why, and it is also the hint of both. While a test cannot start, one sentence above the button
says why. All choices are locked while a test runs. That a processor does not suit is known only after the first
press; from then on CPU is grey too until the app closes, and says why. Below them stands how the last test
ended.

While a test runs, a strip in the panel of both windows says how much time is left, how strong the load is,
and what holds it back, with Stop test beside it. Start test takes an older message out of the panel, as any
new command does. The strip never scrolls away, and nothing locks Stop test. Afterwards it
says how the test ended: for eight seconds if the time was over or someone stopped it, otherwise until the next command.
In an emergency or a fault only the place on the sheet says it.

- Balanced, Silent, Apply, a new Fixed and Start Dynamic end the test first, and go out once the load is gone or
  after three seconds.
- Stop and Firmware end it too, and do not wait for it. A new speed for a Fixed that is on leaves it running.
- If a mode is locked because a chip is too warm, the reason names the test as what to stop.
- If nobody can confirm that the load is gone, both windows say so in red, and no other test starts.

When the app is closed, crashes or is ended in Task Manager, Windows ends the program and its load at once. When
the app hangs, the program ends the load after three seconds and itself two seconds later at the latest.

## Notification area behavior

The notification-area menu is deliberately small — the daily controls live in the compact
panel, not the tray:

- Open BladeControl;
- Firmware Auto;
- Start/Stop Dynamic Cooling (one entry reflecting the current session; "Stop Fixed" in a fault or an
  emergency after Fixed, "Stop fan control" after an emergency that the app did not see begin). While
  the menu is open the entry never turns from Stop into Start or back; it is grey when what it says
  is not possible, and follows the session again once the menu is closed;
- Exit.

The state-changing tray entries use the same gates and commands as the panel. With
**Close to notification area** enabled (the default), closing the full window hides it
and returns to the compact panel while the runtime continues independently. When disabled,
closing the window exits the UI, and the service runs on. Settings says both. Closing the compact panel follows `CompactCloseBehavior`.
**Exit** always terminates only the GUI process: it does not stop an active thermal
session, return the fans to Auto, or stop Runtime Core. A running [stress test](#stress-test) ends with it.

The icon's text names the state of the service, for example Running, Fixed or Stopped. Once the last
answer of the service is too old to count, the text and the colour are those of the header in the
windows: "Not known who controls the fans", or "Fixed may still be on". A fault keeps its text and
its red icon.

After an emergency or a fault with no BladeControl window in front, the icon shows one Windows
message in the app's own words; a click opens the compact panel. Windows removes it after a few
seconds, so it waits while something fills the screen, while the PC is locked, and while there
was no key or mouse for a minute. The same trouble is told once, until the service reports
Stopped or Running again. With Do not disturb on, Windows may not show it. To see one without an
emergency, start the preview with `--design --emergency`, close the panel and wait ten seconds.

## Opening it again

There is one app for each signed-in user. Opening BladeControl while it is open, from the Start menu or
in any other way, starts no second one. The new start asks the open app to come to the front and ends; it
reads no settings, asks the service nothing and makes no icon.

- The window that is open comes to the front, also a minimised one. The small panel stays where it was put.
- With no window open it is the one that `LaunchMode` names.
- If Windows does not give the window the keyboard, it only lies above the others.

When in doubt BladeControl opens, because it has the Stop button. If the open app does not answer within
3 seconds, the new one opens beside it. If it is just closing, says no or may not be reached, the new one
opens at once. No app closes another one. An app that opened beside another takes over once that one is gone.

There can still be two:

- one with administrator rights and one without;
- two builds, so that the new one opens after an update; the old one stays until **Exit** or signing out;
- another user, or another session of the same user;
- the preview with `--design`, which neither asks nor answers.

`Services/OneApp.cs` does this with a named pipe that only the same user with the same rights can use.
Whoever holds it is the open app.

## UI settings

UI-only preferences are stored as JSON, file version 4, at:

```text
%LocalAppData%\BladeControl\ui-settings.json
```

The file contains the full window's width, height, place and maximized state, selected place, close-to-tray
preference, the 60/120-second monitoring range, `LaunchMode` (Compact or Full), and
`CompactCloseBehavior` (Hide or Exit). Settings in the full window changes the last two,
the close-to-tray preference and the start with Windows. Defaults are 1400 x 940, Curve, close to tray
enabled, a 120-second graph window, `LaunchMode = Compact`, and
`CompactCloseBehavior = Hide`. A size saved before file version 4 is dropped once, so that it does
not hold back the larger window; everything else in such a file stays.
Values are sanitized when loaded, and a missing, corrupt, or unwritable preference file
falls back safely without preventing startup. No performance profile, fan target, thermal
curve, hardware ownership state, or runtime configuration is duplicated in UI storage. What is chosen for a
[stress test](#stress-test) and how the last one ended are not saved either. The switch of the
service's record is not in it: the service keeps it.

Beside that file, in `records`, are the saved records ([Record](#record)).

### Record

The card RECORD of Settings, before ABOUT, has the switch of the service's own record: the tick box
"Write a record to disk", the state under it, and what a record holds and where it is. The box shows what
the service reports and never what was pressed. It has a tick only while something is really written, and
a dash while nobody knows or while the record is wanted and not written. `RecordState` makes the
words of the card and of the row on Diagnostics. The first line that fits counts:

| When | Box | The card | "Record" on Diagnostics |
| --- | --- | --- | --- |
| The app connects, or the laptop has just woken | dash, locked | Not known yet. | Not known yet |
| No connection, or the last answer is older than 25 seconds | dash, locked | Not known: the service does not answer. | Not known |
| The service writes no record | empty, locked | This service can't write a record. | Not available |
| It writes | tick | On since 17 Aug, 03:00. Last written 17 Aug, 03:08. | On |
| It should write and says why it does not | dash | Not recording: *reason*. | Not recording |
| It should write, and nothing is on the disk yet | dash | Turning on… | Turning on… |
| It should not write any more and still does | empty | Turning off… | Turning off… |
| None of these | empty | Off. | Off |

"Not recording" is yellow. A service of another build that writes no record adds "ABOUT says what to do."
The reasons are `RecordStatus.WhyNot` in words:

| The service says | Reason |
| --- | --- |
| `DiskFull` | less than 500 MB are free on the disk |
| `ForeignFolder` | the folder C:\ProgramData\BladeControl belongs to somebody else |
| `Link` | the folder C:\ProgramData\BladeControl is a link to another place |
| `OthersMayWrite` | others may write in the folder C:\ProgramData\BladeControl |
| `CannotDelete` | old files of the record can't be deleted |
| `DiskSilent` | the disk does not answer |
| `Refused` | Windows refuses it |
| Any other word | the service names a reason that this app does not know |

Diagnostics also has the type of the error in brackets, and the service's own word where the app has none
for it.

A press on an empty box turns the record on, and one on a tick or a dash turns it off. While the record is
wanted and not written, **Try again** turns it on once more. The order locks no other button, also not
Stop. But the app sends one request at a time: behind an order that hangs a pressed Stop waits, as it does
behind every other request. While the order is on its way the card says "Turning on…" or "Turning off…". A
refusal stays under the state in yellow until the next press. Without an answer within 25 seconds it is
given up.

A screen reader hears how the app's own press ended, once the record is really on or off, and a record
that was on and fails by itself. A switch pressed by somebody else is only shown.

**Save the record**, under the switch, writes the last trouble and the last ten minutes into one file that
can be given away. The words beside it come from the names of the files in `C:\ProgramData\BladeControl`,
never from the pipe, so the button works with the switch off and with a stopped or older service:

| In the folder | Button | Beside it |
| --- | --- | --- |
| Not looked yet | locked | Looking for a record… |
| No folder, or no file with a name of the service | locked | Nothing recorded yet. |
| Record files, no event file | open | No trouble in the record. The file gets up to the last 10 minutes. |
| An event file | open | Last trouble: emergency, 17 Aug, 03:00. |
| The same, less than 5 minutes after that time | open | … The 5 minutes after it are not over yet. |
| Not readable | locked | The record can't be read: *reason*. |
| While it saves | locked | Saving… |

An `ended` file says "Fixed or Dynamic ended by itself" instead of "emergency", a `fault` file "a fault", and
one with a word that the app does not know only the time. The reasons are: the folder does not belong to the
service (its owner is neither LocalSystem nor Administrators, or it is a link), Windows refuses it, the disk
does not answer (10 seconds to look, 30 to save), or a file of it can't be read. Only after a press on the
button: the record is gone, so nothing of it was in the folder any more, there is no room on the disk, or the
copy can't be written.

The app looks when Settings comes into view in the full window, when that window comes back, after a save,
and every 10 seconds while both can be seen. A look reads names only. No look and no save runs on the
window's thread, and while one hangs no second one is started.

The result stands under the button until the next press: "Saved" with the path under it, or "Not saved" with
the reason in yellow. A screen reader hears the result without the path. The path normally is on the
clipboard too, and the words say if it is not. Within the 5 minutes they say when to save again.

The file goes to `%LocalAppData%\BladeControl\records`, for example
`BladeControl record 2026-08-17 031000.txt`. While it is written it ends in `.part`. The newest five of these
stay, and no other file is touched. In the service's folder the app writes and deletes nothing. A saved file holds, in
this order:

1. When it was saved, by which version of the app, and what follows: whether the event file is whole, still
   growing or cut off, from when to when the ten minutes up to the last line of the record are, from when to
   when the lines from the record files really are, the gaps in that time, and the names of older event files.
2. The newest event file, letter for letter.
3. From the record files the ten minutes up to the last line of the record, not up to now, without the lines
   that stand in 2. If the event file ends before its 5 minutes are over, the lines of those minutes too.
   Each file has its own header, and a mark stands where lines were left out. With more than 2 MB the oldest
   lines go.
4. `########## end ##########`, so that a cut copy can be told.

A gap is the time before a line "host    recording", which the service writes each time the record begins. It
is named with its whole length, also when it began before the ten minutes, and with its reason:

| The lines before it | What the file says |
| --- | --- |
| The last order was "record off", not counting one that was answered "not taken" | nothing recorded from … to …: the record was off |
| Otherwise, the last line is "host    service ended" | … the service had ended |
| Anything else, as after a crash or a power cut | … the record breaks off there |

Of more than five only the newest five are named, and how many older ones there are. Not named are a gap
shorter than a second or turned round by a changed clock, and one whose last line before it is not known
because a file is gone or can't be read.

It is UTF-8 with Windows line ends. The service has cleaned every line before it wrote it, and the app
changes none.

### About

The last card of Settings names the version of the app and says whether the running service is the same
build. The app reads its version from its own built file, the service sends its own.

| The service | What Settings says |
| --- | --- |
| Same build | The service is the same version. |
| Another build | The service is another version: 0.1.7. Restart Windows. If this stays, install BladeControl again. |
| Reports no version | The service is older and does not say its version. Install BladeControl again. |
| Not connected, or no answer yet | The service's version is not known. |

The second and the third are yellow. The versions are shown without the commit, unless only the commit
differs. **Copy diagnostics** beside it is the same as on Diagnostics, and says there how it went. There is
no Windows message and nothing in the small panel: this is not an alarm.

## Pictures of the interface

`tests/BladeControl.UI.Screenshots` opens the real compact panel and the full window on sample data and
saves a PNG of each state: every cooling mode, the emergencies, a refused command, the service's
record on, turning on, failing, refused, not there, saved, not saved and not readable, no connection, and
a made-up stress test. Each is drawn as the compact panel and as the full window at 1400 x 940 and at 1000 x 692,
and a few of them at 150 and 200 % scaling as well. It uses the in-memory client, so it needs no service and cannot reach hardware.

CI runs it on every push and keeps the result for 14 days as the `interface-pictures` artifact.
Nothing compares the pictures. The job fails if a window does not draw, if the small panel is not
692 high, if its middle part has to scroll at that height, or if a warning, a message or the button
that applies something is not whole and in view, also in 13 mixes of choices and refusals. It also fails
if the panel says anything about a limit that the state does not allow. It fails too
if an edge of a button or a frame is cut off, which half a pixel can do at 150 %, or if Stop test is not whole,
open and in view while a stress test runs. In eleven states it goes through
both windows with the Tab and arrow keys, and fails if a control is not reached, if the mark around it
is missing or out of view, or if a key alone sends Runtime Core anything. The same artifact has
`names.md`, which lists every control a screen reader would announce with no name, a bare symbol,
or an internal type name.

To run it on a Windows PC:

```text
dotnet run --project tests/BladeControl.UI.Screenshots -c Release -- artifacts/interface-pictures
```

## Known backend limits

Two of the five limits GUI v0.1 was designed to degrade around have since been closed: the
service is installed `AUTO_START` and the GUI registers its own per-user launch, and the runtime
reports a version and build identifier over IPC, which the interface displays.

A third is half closed. The pipe endpoint and its security check moved to `BladeControl.Ipc`,
so the GUI no longer needs a reference to `BladeControl.Service` — the project that is also the
hardware host. The wire DTOs did not move: they still live in `BladeControl.Runtime`, which the
GUI still references. That reference is hardware-free and asserted to stay so, but the shared
contract component the constraint asked for exists only for the endpoint, not the contract.

A fourth is closed with a service that reads it: the status has the real speed of both fans, with its age.
The firmware's fan report is still only what was asked for.

One remains, and the interface still degrades around it: only the immutable default curve is
usable, because the runtime serves `GetThermalCurve` but has no typed save or select. Exact backend
requirements and current UI behavior are recorded in [GUI backend needs](gui-backend-needs.md).
