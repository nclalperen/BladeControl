# GUI backend needs

This document records backend capabilities that BladeControl GUI v0.1 cannot safely
provide against the hardware-verified Runtime Core V1 IPC surface. The GUI must keep the
affected controls unavailable or clearly limited; none of these gaps may be filled with
direct hardware access, direct runtime configuration-file writes, service-shell commands,
or a second hardware owner.

## 1. Extract the shared IPC contract and endpoint

> **Status: partially satisfied.** The canonical pipe name and the privileged-owner check now
> live in `BladeControl.Ipc`, which has no hardware reference, so the GUI no longer references
> `BladeControl.Service`. The envelopes and DTOs did not move — they remain in
> `BladeControl.Runtime`, which the GUI still references. The safety property holds (the UI
> pulls in no hardware or service assembly, and a test asserts it), but the contract itself is
> still not in a dedicated shared component.

### Current V1 constraint

- Request/response envelopes, operation names, most payloads, DTOs, protocol version, and
  message limits live in `BladeControl.Runtime` beside the runtime engine.
- The canonical pipe name (`BladeControl.Runtime.v1`) and the existing named-pipe client
  live in `BladeControl.Service`, which the GUI must not reference because that project is
  also the Windows hardware host.
- The doctor response is currently created as an anonymous service-host object, so the GUI
  has to maintain a tolerant mirror of that wire shape.
- Consequently the GUI references `BladeControl.Runtime` for wire types, implements its
  own thin pipe transport, and duplicates the pipe-name constant.

### Backend need

Extract a hardware-free IPC contracts component referenced by Runtime, Service, CLI, and
UI. It should be the single owner of:

- the local pipe endpoint name;
- protocol version and message/event-batch limits;
- request and response envelopes and operation identifiers;
- every typed request and response DTO, including the doctor report and scheduler DTOs;
- the JSON enum/naming compatibility rules needed by both ends of the pipe.

The component must not reference the runtime engine, service host, Razer/HID, telemetry
providers, PawnIO, NVML, or Windows hardware assemblies. The existing V1 wire format can
remain compatible while ownership of these definitions moves. Completion means the GUI no
longer duplicates an endpoint or wire DTO and does not need a project reference to an
engine or hardware-host assembly merely to speak IPC.

## 2. Add typed save/select support for user thermal curves

### Current V1 constraint

Runtime Core has an internal `RuntimeConfigurationStore` capable of validating and
atomically storing user-curve documents, but that store is not connected to the runtime
host's IPC surface. IPC currently behaves as follows:

- `ListBuiltInCurves` returns only `default`;
- `GetThermalCurve` accepts only `default`;
- `StartThermalControl` rejects every name except `default`;
- there is no save/update operation and no operation that applies edited curve points.

The compiled `default` curve is intentionally immutable. Therefore GUI v0.1 loads it into
the editor, validates edits locally, previews them, and can copy runtime-shaped JSON, but
it never presents those edits as saved or active. Starting Dynamic Cooling always asks
Runtime Core to start its built-in `default` curve.

### Backend need

Expose a typed, versioned user-curve workflow owned entirely by Runtime Core. At minimum it
needs:

- list/get operations that distinguish immutable built-ins from mutable user curves;
- a save or update operation returning structured runtime validation results;
- a defined way to select a saved curve for `StartThermalControl`, or a separate typed
  apply/select operation with equivalent semantics;
- runtime-side enforcement of point count, strictly increasing temperatures,
  non-decreasing RPM, 100-RPM quantization, the 3000-5000 RPM dynamic range, safe naming,
  and atomic persistence.

Applying a curve must retain Runtime Core's existing lifecycle and ownership checks. The
GUI must never write files in the runtime configuration directory or send an unvalidated
raw controller definition directly to hardware.

## 3. Provide an approved runtime/service launch path, if desired

> **Status: satisfied by deployment, not by the GUI.** The MSI installs the runtime as an
> `AUTO_START` LocalSystem service with SCM restart-on-failure, so it is normally already
> running when the GUI starts, and the GUI registers its own per-user launch. The constraint
> below still holds as written: no BladeControl binary exposes service lifecycle as an
> application operation, and the GUI still does not invoke `sc.exe` or spawn a host. Nothing
> here needs to change — the need was met by installing the service rather than by teaching
> the GUI to start one.

### Current V1 constraint

No BladeControl binary exposes service install, start, stop, delete, or runtime-host
auto-launch as an application operation. A named-pipe request also cannot start a server
that is not running.

> **Superseded.** This section originally added that the pipe was "restricted to the creating
> user and, on Windows, the matching elevation context". That was true of the console-hosted
> runtime, where server and client were the same account, and became wrong when the runtime
> became a LocalSystem service — `PipeOptions.CurrentUserOnly` would have asserted the server
> runs as the connecting user, which is exactly what is no longer true. The pipe is now an
> explicit privilege boundary: granted to `INTERACTIVE` rather than `Users` or `Everyone`,
> with `NETWORK` and `ANONYMOUS LOGON` denied, per-connection locality verification, and a
> client-side check that the server is genuinely privileged. See
> `BladeControl.Ipc/RuntimePipeSecurity.cs`.

GUI v0.1 consequently launches in Offline mode, offers a read-only reconnect action, and
probes conservatively for an already-running Runtime Core. It does not invoke `sc.exe`,
spawn the CLI console host, request elevation, or silently create a second runtime owner.
UI preferences under `%LocalAppData%` are not a substitute for runtime/service
configuration.

### Backend/deployment need

If "Start Runtime Core" or automatic startup is required, provide an explicit,
installation-supported lifecycle design outside the hardware client. For example, a
properly installed Windows service plus a narrowly scoped, elevation-aware launcher or
broker could return structured start state and errors. The design must define service
identity, elevation, pipe accessibility, idempotency, and single-owner behavior. It must
not give the GUI a generic shell or arbitrary service-control surface.

Until such a path exists, Offline plus Reconnect is the complete and safe GUI behavior.

## 4. Expose runtime version and build identity

> **Status: satisfied, and now surfaced.** `RuntimeStatusDto` carries `RuntimeBuild`, stamped
> from `SourceRevisionId` at build time and originating in the server process. Confirmed live:
> the installed service reported `Build 0.1.0+5b9457779b75`. Diagnostics displays it as "Runtime
> version"; it previously said the runtime could not report one, which stayed on screen for
> several commits after it stopped being true. The process-instance/event-epoch field described
> below was not added; event-stream restarts are still detected by the cursor moving behind the
> server's retained sequence.

### Current V1 constraint

The IPC response envelope identifies protocol version, and `RuntimeStatusDto` identifies
runtime state and session, but neither reports the running host's product version, build
identifier, source revision, or process-instance/event epoch. The thermal session ID is
not a stable identity for the host or its event sequence. Protocol version `1` is not a
runtime build version. The GUI therefore displays Runtime version as unavailable, must not
infer it from the UI's locally referenced assemblies, and can only detect an event-stream
restart when the server's latest retained sequence visibly moves behind its cursor.

### Backend need

Add a typed runtime-info response, either as a dedicated read-only operation or as stable
fields in status. It should report at least:

- Runtime Core product/semantic version;
- an immutable build ID or source revision;
- a runtime process-instance ID or event epoch that changes whenever event numbering
  restarts;
- the supported IPC protocol version.

The values must originate from the server process so Diagnostics can identify the host
that actually answered the pipe and can report UI/runtime mismatches accurately.

## 5. Preserve firmware fan-report semantics; add tach only if validated

> **Status: satisfied for the real speed.** The status has a typed field of its own for it, `FanSpeed`:
> the speed of each fan from the Razer `0x0D88` report, how old that reading is, and a fixed word when the
> last one failed. It is null from a service that does not read it. The app shows the number for up to 15
> seconds, counted from when it asked, and lets nothing else hang on it. The existing fields of the
> firmware's fan report keep their names and their meaning.

### Current V1 constraint

The fan values returned by `GetFanState` and related firmware snapshots ultimately come
from the Razer `0x0D81` report and are modeled internally as `FirmwareReportedRpm`. This
field is what was last asked of the firmware, not the measured speed of the fans.

GUI v0.1 therefore uses the labels **Firmware-reported fan state/value** for it, and never calls it
the real speed. It uses **Fan target** for Runtime Core's commanded effective target, and
**Fan speed, RPM** and **Real fan speed** only for `FanSpeed`.

### Backend need

Make the wire contract unambiguous in a compatible revision: rename the fields or attach
source/authority metadata that states they are firmware-reported values. Do not reinterpret
them as physical measurements: the real speed has `FanSpeed`.
