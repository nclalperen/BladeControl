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

When a pause of the laptop ended Dynamic or Fixed and the laptop did not confirm that it has the fans,
the task of the control loop goes on after its last cycle and repeats the stop, 2 seconds after the try
before, for about 15 seconds. It also starts only for that, after a Stop, a start of Dynamic, a Fixed
or a Firmware that the pause cut. There is still never more than one such task. Every press that may write
ends it first or is refused, and the end of the service ends it. The rules are in
[safety-model.md](safety-model.md).

`RuntimeStatus` and its IPC form carry `DynamicEnding`, with `EndedAt` and `EndedBecause`, when a pause,
a change of the computer's clock or a change of the mode or a level outside BladeControl ended a running
Dynamic without a lock. The words are `Pause`, which stands for the first two, and `OutsideChange`. Fixed
uses the same words in `FixedProtection`, and two more: `Heat`, when heat raised the fans too often, and
`Emergency`, when it got so hot that the laptop had to take over. `DynamicEnding` can say `Emergency` too,
but only with the switch `HeatLocksDynamicByDefault` in `BladeRuntime` off. It is on, and then that heat
locks Dynamic instead (see [safety-model.md](safety-model.md)). `DynamicEnding` is null when the user or
anything else ended Dynamic, and again after the next Dynamic or Firmware that worked and after any Fixed
that got as far as writing.

The runtime publishes typed, bounded events and observes every exchange at the single
`RazerClient` boundary. Its named pipe accepts strict, versioned JSON requests for the
documented typed operations only. The pipe has an explicit access list (described in
[ipc-security.md](ipc-security.md)), one server instance, a 64-KiB message limit, and a
fail-closed client-computer check that rejects remote named-pipe connections. There is no
network/HTTP listener and no raw HID, packet, PawnIO, NVML, file-command,
shell, or arbitrary execution operation.

The service keeps its newest 2,048 events, whatever they are. When one of them has to make room and
is rare, it goes into a second list, which holds the newest 256 of each rare kind. So a rare event
goes only when 256 newer ones of its own kind have left the newest 2,048 as well. Six kinds are
routine, because they can come many times a minute while a control loop runs: `TelemetrySample`,
`ThermalDecision`, `FanTargetChanged`, `RazerWatchdogCheck`, `ProtocolExchange`, and
`SchedulerOverrun`. Every other kind is rare, for example a sleep, a start, or confirmed limits. An
event's number is its place among all events since the service started. No number is missing among
the newest 2,048; before them there are only rare events. A client gets those first, in answers of
their own. `GapDetected` is true when events after the client's place are gone and the event at
that place is gone too. A client that asks from the beginning (0) is never told about a gap. Both
lists are only in memory and end with the service.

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
hardware-ownership semaphore and never falls back to a standalone controller. If it gets no
connection, it says that it did not start Dynamic, that the service may be busy or not running, and
what to do then, and exits. If the contact breaks after that, the start may have arrived, so it says
that Dynamic may be running. It never sends the start a second time.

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
After the answer to a stop, the client asks once more who has the fans. The summary calls the handoff
completed only if the stop succeeded and both are in Auto then. If they are not, the client says so and
names what helps, unless a new session has begun, and the exit code is 1. If the session ended in
`EmergencyHandoff`, it says that fan control stays locked. If it ended in `Faulted` without a stop, the
client says that the service cannot confirm who has the fans, and names what helps. Retention gaps,
cursor resets, session transitions, timeouts, and disconnects are reported explicitly;
the client does not accumulate an unbounded event history.

Apart from that one question who has the fans, the completion summary uses only the
already-returned Runtime status and streamed IPC events. When Runtime state is `Stopped`,
telemetry health, watchdog mode, and scheduler statistics are labeled as last-session history
rather than current hardware state. Stopping a thermal session does not stop the service host; Ctrl+C in the service-console terminal remains the separate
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
