# Runtime Core V1

Runtime Core V1 turns the hardware-verified thermal controller into one long-running
hardware owner. The control loop consumes `ThermalTelemetrySample` through
`IControlTelemetryProvider`; that interface has no Razer dependency and cannot perform
HID requests. Full `TelemetrySnapshot` acquisition remains an explicit diagnostic path.

The scheduler uses monotonic absolute deadlines at 500 ms. Work time is subtracted from
the wait to the next deadline. An overrun never creates another concurrent cycle: the
next cycle starts immediately and the lateness/overrun metrics are recorded. The Razer
watchdog reads only `0x0D82` for zones 1 and 2 every five seconds. In Custom it also asks NVML for the
GPU thermal limits, and reads the whole state from the laptop only when they have changed.

The runtime publishes typed, bounded events and observes every exchange at the single
`RazerClient` boundary. Its named pipe accepts strict, versioned JSON requests for the
documented typed operations only. The pipe has an explicit access list (described in
[ipc-security.md](ipc-security.md)), one server instance, a 64-KiB message limit, and a
fail-closed client-computer check that rejects remote named-pipe connections. There is no
network/HTTP listener and no raw HID, packet, PawnIO, NVML, file-command,
shell, or arbitrary execution operation.

The event list holds at most 2,048 events. Six kinds are routine, because the running control
loop writes them all the time: `TelemetrySample`, `ThermalDecision`, `FanTargetChanged`,
`RazerWatchdogCheck`, `ProtocolExchange`, and `SchedulerOverrun`. Every other kind is rare, for
example a sleep, a start, or confirmed limits. Nothing goes before the list is full, so while
the control loop is not running, rare events may use every place. When the list is full, the
oldest routine event goes, and the rare ones stay for hours. Only when more than one eighth of
the places, 256, hold rare events, the oldest event of the rare kind with the most events goes
instead. So each of the eight rare kinds keeps at least its newest 32, and routine events get
their places back one by one. An event's number is its place among all events since the
service started, and the newest event is always in the list, but numbers can be missing between
older ones. A client gets old rare events first, in answers of their own, and then the part in
which nothing is missing. `GapDetected` is true when events after the client's place are gone and
the event at that place is gone too. The list is only in memory and ends with the service.

## Development console host

```powershell
dotnet run --project .\src\BladeControl.Cli\BladeControl.Cli.csproj -- service console [--verbose]
```

The console host and Windows Service path share the same shutdown sequence: stop new
cycles, establish and verify firmware Auto, restore captured performance state, close
telemetry, and release ownership. (Written as "Balanced + Auto" originally; taking fan
ownership stopped moving the machine to Balanced in v0.1.1, so the mode restored is the one
the session began in.)

`runtime status`, `runtime doctor`, and `service console` accept `--verbose`. The option
changes diagnostics/rendering only and never changes hardware behavior. Runtime doctor
performs a fresh authoritative sensor qualification; thermal ownership is ready only
when PawnIO provenance, CPU Package temperature, NVML GPU temperature, deterministic GPU
selection, and Razer HID availability all pass. `StartThermalControl` repeats this
qualification immediately before any Manual-mode operation and does not trust an older
doctor result.

PawnIO diagnostics distinguish Windows catalog/file trust from the signer embedded in
the PE image. A WHCP catalog signer and a different embedded signer can therefore both
be reported without ambiguity. Thermal ownership uses the Windows trust result; the
embedded signer is diagnostic and cannot make an untrusted driver safe.

## Thermal IPC client

`thermal run --curve default [--verbose]` is an IPC client for the already-running
`BladeControl.Runtime.v1` host. It never opens Razer HID, PawnIO, NVML, or the named
hardware-ownership semaphore and never falls back to a standalone controller. If the
host is unavailable, the command tells the user to start `BladeControl.Cli service
console` and exits.

The client sends one typed `StartThermalControl` request, then follows cursor-based event
batches from the runtime's bounded event log. Verbose rendering includes structured
telemetry, decisions, watchdog checks, ownership/emergency events, and complete protocol
exchange reports. Ctrl+C sends exactly one typed `StopThermalControl` request and waits
for the runtime's safe Auto handoff and performance restoration. After that response,
the client drains bounded 16-event batches for up to five seconds, stopping only when
the target `SessionStopped` event (or stopped Runtime state) is observed and the cursor
has caught the retained log. When the service is too busy to take a connection, nothing was
sent, and the client tries again: for up to 30 seconds while it asks for events or sends the
stop, and within the five seconds for the last events. It gives up at once after every other
error, because the request may have arrived. It never sends a second stop request. When it
gives up on the events or the stop, it says that Dynamic may still be running. Ctrl+C sends the
stop even if the request for events that is under way fails. If the session has ended meanwhile
and more events are open than one answer holds, the client fetches them before it ends, within the
same five seconds. It does not when the retained log has a gap or the service has restarted.
Retention gaps,
cursor resets, session transitions, timeouts, and disconnects are reported explicitly;
the client does not accumulate an unbounded event history.

The completion summary uses only the already-returned Runtime status and streamed IPC
events. When Runtime state is `Stopped`, telemetry health, watchdog mode, and scheduler
statistics are labeled as last-session history rather than current hardware state. No
extra hardware read is performed for presentation. Stopping a thermal session does not
stop the service host; Ctrl+C in the service-console terminal remains the separate
host-shutdown action.

## Windows Service

The MSI installer registers the service, starts it, and removes it on uninstall. The service is
named `BladeControl.Runtime`, runs as LocalSystem, starts automatically with a delay, and has
Windows recovery set to restart it 20 seconds after the first and second failure. A failure is a
process that dies, or a service that ends itself because it cannot start or go on. A service that
ends itself gives back the fans it holds first. If opening the controller fails, it
ends without touching the fans, so fans that an earlier crash left in Manual stay there. After the
third failure within a day, and after a stop that somebody asked for, it stays stopped. The GitHub run installs the MSI and counts this on every change. Do not
register it by hand: a second service under another name would compete with the installed one for the same hardware.

The interface runs as the signed-in user, without elevation. The pipe's access list lets
interactive users connect to the LocalSystem service; [ipc-security.md](ipc-security.md)
explains how.

No install, start, stop, or delete API exists in the BladeControl binaries.

## Configuration

Runtime preferences, user curves, and user profiles use small version-1 JSON documents.
Writes use a same-directory temporary file, flush-to-disk, and atomic replacement. The
built-in default curve is generated from the immutable compiled definition and is never
overwritten. Invalid configuration is rejected before Manual mode can be entered.
