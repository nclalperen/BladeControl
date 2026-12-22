# BladeControl GUI v0.1

BladeControl GUI v0.1 is a Windows-only .NET 8 WPF application for observing and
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
launch mode may use synthetic data for development preview; production never falls back to it.

The GUI does not open HID, EC, PawnIO, LibreHardwareMonitor, or NVML; acquire the runtime
ownership semaphore; instantiate `BladeRuntime`; send raw Razer packets; or reproduce
interpolation, hysteresis, rate limiting, watchdog, emergency handoff, or performance
restoration logic. Runtime Core remains the sole hardware owner and validates every
state-changing request again.

The client uses the typed V1 operations for status, provider-only fast telemetry, full
diagnostic snapshots, doctor, performance, fan state, cursor-based events, built-in
curves, performance/fan applies, and thermal-session start/stop. Diagnostics is read-only
and there is no raw, force, unsafe, or debug-console surface.

The GUI presents two surfaces over one shell. The compact daily-use control panel is the
default; the sidebar application described below is the full window. Both
share a single `ShellViewModel`, a single `RuntimeConnection`, and therefore a single
polling loop — see [Compact control panel](#compact-control-panel).

The full window uses a persistent sidebar for Dashboard, Performance, Fans & Thermal,
Monitoring, Diagnostics, and Settings. Its near-black/charcoal theme uses restrained green
accents, rounded cards, and distinct good, warning, danger, selected, pending, and disabled
states. The window opens at 1400 x 940 the first time, or as large as the
free part of its screen, and after that at the size and place it had last. It resizes down to
1000 x 692, or to the free part of a screen with less room. If its place is on no screen any more, it
opens in the middle of the main one. `FullWindowPlacement` works this out.

## Connection lifecycle and freshness

The UI is usable when Runtime Core is absent:

- Startup begins in Connecting and attempts a bounded, read-only status request.
- While online, one cancellable polling loop starts a cycle at approximately 500-ms
  cadence. Status and provider-only telemetry are refreshed each cycle and events
  approximately every second. Performance/fan state and doctor qualification are read
  after connection or reconnection, after relevant commands, or by an explicit page
  refresh; performance/fan state also when the runtime reports a performance change or a
  session ends.
- While the small panel or the full window is open on the screen and the runtime is
  Stopped, the UI also looks who has the fans and which mode is on: at once when the window
  opens, then every ten seconds. A look only reads and is kept out of the event log. It is
  not made for the notification-area icon alone, nor in any other runtime state. After 25
  seconds without an answer the state counts as not known.
- The GPU limits while Stopped come from the doctor report and count only when the looks
  before and after it show the same mode and levels.
- While a thermal session is Running, graphs use the authoritative telemetry embedded in
  runtime status and do not trigger a second provider acquisition. Otherwise telemetry
  comes from Runtime Core's `GetTelemetrySample` operation, which reads only the shared
  CPU/GPU control providers. The full diagnostic snapshot, including firmware state, is
  reserved for an explicit Diagnostics refresh. The UI never acquires sensors itself.
- A transport failure changes the UI to Offline, disables state-changing actions, and
  retains last-known values only with stale/offline presentation. Telemetry more than
  three seconds old is marked stale.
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
| Apply Balanced, Silent, Custom, Firmware Auto, or Fixed fan targets | Online, no command pending, state exactly `Stopped` |
| Start Dynamic Cooling | Online, no command pending, state exactly `Stopped`, no Fixed profile in force, and the latest doctor report says `ThermalOwnershipReady` |
| Stop Dynamic Cooling | Online, no command pending, state `Running`, `Faulted`, or `EmergencyHandoff` |
| Reconnect | Read-only; available while Offline |
| Exit UI | No runtime command is sent |

Runtime Core rejects fan-profile applies unless its state is `Stopped`, and performance applies
unless it is `Stopped` or `Running`. The UI is stricter: it offers neither during `Starting`,
`Running`, `Stopping`, `EmergencyHandoff`, or `Faulted`, so a performance change made in the app
needs Dynamic stopped first. Thermal readiness in the GUI is only an early gate;
Runtime Core performs the authoritative qualification again before entering Manual mode.
Fault and emergency status, stale sensors, blocked reasons, and backend errors remain
visible rather than being hidden.

### What the messages promise

- **The first line of both windows says who controls the fans.** It is above every page and never
  scrolls away. It names an owner only when the service confirmed one and the last look at the fans
  is not too old; otherwise it says that this is not known. While Dynamic runs it has a Stop
  button. An emergency, a fault, or a lost service fills it with color, with Stop Dynamic or
  Reconnect. A screen reader and the Windows notification use the same words.
- **Fixed ignores temperature.** While Fixed is chosen, the compact panel and Fans & Thermal say
  that it does not watch temperature and that the laptop's own slowdown and shutdown protection
  still works. While it is in force, or may be, the first line says so.
- **After an emergency, the only advice is to restart Windows.** The runtime refuses fan and
  performance changes until its service restarts. The message says "Too hot" only when the runtime
  reported heat; lost readings and other safety stops are named as such. When the runtime could not
  verify the return to firmware Auto, the message says BladeControl cannot confirm who controls the
  fans.
- **A failed command says what did not happen, what the laptop is on, and the runtime's reason word
  for word.** It is red on every page. The cooling choice returns to what the runtime reports. The
  small panel leaves the reason out; its "Why?" opens the page that has it.
- **A message that only says something worked goes away by itself** after about eight seconds, in
  both windows. A failed command's message stays until the next command, and a warning, an
  emergency, a fault or a lost service for as long as it is so.
- **A dashed edge means "chosen, not applied"** and nothing else. A locked button is written thin
  and has no frame.
- **Without a connection, BladeControl says it cannot tell who controls the fans.**

## Pages

### Dashboard

The Dashboard is the at-a-glance operating view. It presents only data supplied over IPC:

- CPU package temperature, package power, and utilization when available;
- GPU temperature, power, and utilization when available;
- connection, runtime state, session ID, telemetry freshness/health, scheduler health,
  and thermal-session state;
- Runtime Core's effective fan target, firmware Auto/Manual state, and separately labelled
  firmware-reported fan values;
- current performance mode and CPU/GPU levels.

Quick actions apply Balanced, Silent, or the Custom selection from the Performance page,
and start or stop Dynamic Cooling. Every action uses the shared safety gates. A fault or an
emergency handoff is in the first line, above every page.

While Runtime State is Stopped, the watchdog, telemetry, and scheduler tiles describe the
finished session rather than a current fault: they are relabelled "Last watchdog
observation", "Last session telemetry", and "Last session scheduler" and shown muted, so a
Balanced+Manual watchdog reading, stale thermal telemetry, or a degraded scheduler count
left over from a successful stop is not mistaken for a live problem. This matches the
wording the CLI already uses. Provider-only GUI monitoring telemetry is a separate,
genuinely live reading and stays presented as such.

### Performance

The page shows current and pending policy, initializes pending state from the first actual
Runtime report, and supports explicit refresh and restore-from-current. Synchronization is
read-only and never applies a profile. A mode or level changed by a shortcut or other
software while Dynamic runs is read again, and the selection follows it unless a choice is
waiting to be applied. A change made by another client, such as the command line, is read
again whether or not Dynamic runs. A read that fails is tried again on the next poll. After an
emergency, when the runtime refuses reads, the page shows the state the handoff read back. After
a fault it refuses them too and names no state, so both windows show the mode and levels as
unknown and tick none.

What the page offers and what Runtime Core accepts are the same list, `PerformanceLevelPolicy`:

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
chooses a listed mode and levels. Apply is available only while Runtime Core is `Stopped`.

### Fans & Thermal

The page separates three cooling concepts:

- **Firmware Auto** sends the typed Auto fan profile while the runtime is stopped.
- **Fixed** sends explicit Fan 1 and Fan 2 targets from 2000 through 5000 RPM in 100-RPM
  increments. Linking both controls is a UI convenience; both values remain explicit in
  the typed request. The sliders start from the speeds in force, if any.
- **Dynamic Curve** starts and stops Runtime Core's closed-loop controller and displays
  session state, active curve, effective target, and telemetry health.

The curve editor loads Runtime Core's immutable `default` CPU/GPU document and supports
local point editing, add/remove, validation, preview, reload, and JSON copy. Each CPU and
GPU curve requires at least two points, temperatures strictly increase and remain above
0 C and below 120 C, RPM never decreases, and dynamic targets are 3000-5000 RPM in
100-RPM increments.

Runtime Core V1 exposes no user-curve save/apply IPC and rejects every start name except
`default`. Accordingly the editor clearly marks Apply unavailable: edits are not saved or
sent, and Start Dynamic Cooling always starts the backend's immutable `default` curve.
See [GUI backend needs](gui-backend-needs.md#2-add-typed-saveselect-support-for-user-thermal-curves).

`0x0D81` is shown only as firmware-reported fan state/value. It is not called Actual RPM,
Physical fan RPM, or Tachometer. Runtime Core's commanded value is labelled Fan Target.

### Monitoring

Monitoring renders lightweight real-time charts from IPC samples only:

- CPU package and GPU temperature;
- effective fan target;
- CPU package and GPU power when supported;
- CPU and GPU utilization when supported.

History is an in-memory fixed-capacity ring sized for approximately two samples per
second and at most 120 seconds. The user can select a 60- or 120-second window and clear
the history. The compact panel keeps 120 seconds of its own whatever is selected here, and Clear
empties both. Duplicate or out-of-order timestamps are ignored, unavailable metrics become
gaps, and the page identifies authoritative thermal-session, provider-only, and explicit
diagnostic-snapshot sources. Nothing is written to disk, no history grows without bound,
and offline/stale data pauses with an explicit label.

### Diagnostics

Diagnostics is a read-only health and provenance surface with these groups:

- **Runtime:** connection, pipe, state, session, active profile, protocol, event count,
  failure, emergency status, and the runtime version, as the runtime itself reports it.
- **Razer:** HID availability, watchdog zones, zone agreement, known Auto/Manual state,
  and explicitly qualified firmware-reported fan values.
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
kind, and bounded to 500 entries in the UI. Cursor gaps and runtime restarts are indicated;
structured decision, watchdog, exchange, timing, result, and session detail can be
expanded. **Refresh diagnostics** explicitly runs fresh provider qualification and the
full firmware diagnostic snapshot; ordinary monitoring never runs that heavyweight read.
Copy Diagnostics creates a text snapshot. There is no hardware-write console.

## Compact control panel

The compact panel is the default launch surface: a 400-px wide, 692-px high, borderless
rounded window placed at the bottom-right of the work area of the monitor under the cursor. It
keeps that height in every state. On a screen with less room it is lower and its middle part
scrolls; the first line, the row that applies something and the bottom line stay in view.
Placement is computed in physical pixels from the per-monitor effective DPI, so
it is DPI- and multi-monitor-aware. It is hidden from the taskbar, Escape hides it, and the
header is drag-movable.

It shows the BladeControl identity, Runtime Online/Offline, temperature, power and load of CPU
and GPU, and the fan target that was asked for. Readings that are too old are grey, with the time
they are from; for a missing one it says when the last one was.

Below them is one line for each chip, from 40 to 100 °C, with a white mark. While Dynamic runs the
mark is where the laptop takes over if the chip stays that hot, and the line is yellow from where
the fans run at full speed. In every other state it is where the chip slows itself down, and nothing
is yellow. The numbers are the ones Runtime Core reports as in force; the app has none of its own.
Without a number there is no mark but "not known", and without the service no line at all. While
stopped, the GPU's number counts only once it belongs to the mode that is on, which takes about ten
seconds after the panel was opened or the mode was changed.

The last two minutes of both temperatures fill what room is left. When it gets tight the graph goes
first, then the lines, for which one row of words stands in, and then the space around the dividing
lines. A message takes the graph's place only if there is no room for both.

Only one part is open at a time: the Custom levels, the Fixed speed, or Dynamic. The one asked for
last opens, and the other becomes one line with a button that opens it. The newest result, the
warning about a Fixed that is only chosen, and the button that applies the open part have their own
place below the part that scrolls, so nothing can cover them.

Performance offers Balanced, Silent, and Custom. Balanced and Silent apply immediately
through one typed request; Custom shows the same CPU and GPU levels as the
[Performance page](#performance), of which Runtime Core accepts the same few, and requires an
explicit Apply. Undo takes back a Custom that was not applied. Every apply is single-flight,
permitted only while Runtime State is Stopped, never retried automatically, followed by an authoritative refresh, and — on failure — reverted to the
state Runtime Core actually reports.

Cooling offers Firmware, Fixed, and Dynamic. Fixed has one slider for both fans, over
2000–5000 RPM in 100-RPM increments, or one for each fan while they have different speeds;
dragging it performs no hardware write and the explicit Apply sends exactly one typed request.
Dynamic exposes readiness-gated Start; Stop is in the first line. The GUI runs no thermal algorithm of its own.

Settings, Diagnostics and Full window at the bottom open the full window there. The full window
is created lazily on first request, so there is never a second `MainWindow`, `RuntimeConnection`, or polling loop. While the advanced surface is hidden, the Monitoring
charts stop repainting but telemetry history keeps recording, so switching surfaces loses
no samples. The panel's own graph does not depend on it. Hiding or exiting the GUI never stops Runtime thermal control.

## Notification area behavior

The notification-area menu is deliberately small — the daily controls live in the compact
panel, not the tray:

- Open BladeControl;
- Firmware Auto;
- Start/Stop Dynamic Cooling (one entry reflecting the current session);
- Exit.

The state-changing tray entries use the same gates and commands as the pages. With
**Close to notification area** enabled (the default), closing the full window hides it
and returns to the compact panel while the runtime continues independently. When disabled,
closing the window exits the UI. Closing the compact panel follows `CompactCloseBehavior`.
**Exit** always terminates only the GUI process: it does not stop an active thermal
session, return the fans to Auto, or stop Runtime Core.

After an emergency or a fault with no BladeControl window in front, the icon shows one Windows
message in the app's own words; a click opens the compact panel. Windows removes it after a few
seconds, so it waits while something fills the screen, while the PC is locked, and while there
was no key or mouse for a minute. The same trouble is told once, until the service reports
Stopped or Running again. With Do not disturb on, Windows may not show it. To see one without an
emergency, start the preview with `--design --emergency`, close the panel and wait ten seconds.

## UI settings

UI-only preferences are stored as version-2 JSON at:

```text
%LocalAppData%\BladeControl\ui-settings.json
```

The file contains the full window's width, height, place and maximized state, selected page, close-to-tray
preference, the 60/120-second monitoring range, `LaunchMode` (Compact or Full), and
`CompactCloseBehavior` (Hide or Exit). The Settings page of the full window changes the last two,
the close-to-tray preference and the start with Windows. Defaults are 1400 x 940, Dashboard, close to tray
enabled, a 120-second graph window, `LaunchMode = Compact`, and
`CompactCloseBehavior = Hide`. A size saved before file version 4 is dropped once, so that it does
not hold back the larger window; everything else in such a file stays.
Values are sanitized when loaded, and a missing, corrupt, or unwritable preference file
falls back safely without preventing startup. No performance profile, fan target, thermal
curve, hardware ownership state, or runtime configuration is duplicated in UI storage.

## Pictures of the interface

`tests/BladeControl.UI.Screenshots` opens the real compact panel and the full window on sample data and
saves a PNG of each state: every cooling mode, the emergencies, a refused command, and no
connection. It uses the in-memory client, so it needs no service and cannot reach hardware.

CI runs it on every push and keeps the result for 14 days as the `interface-pictures` artifact.
Nothing compares the pictures. The job fails if a window does not draw, if the small panel is not
692 high, if its middle part has to scroll at that height, or if a warning, a message or the button
that applies something is not whole and in view, in every mix of choices and refusals. It also fails
if the panel says anything about a limit that the state does not allow. The same artifact has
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

Two remain, and the interface still degrades around them: only the immutable default curve is
usable, because the runtime serves `GetThermalCurve` but has no typed save or select; and
firmware fan reports are not proven physical tachometer data. Exact backend requirements and
current UI behavior are recorded in [GUI backend needs](gui-backend-needs.md).
