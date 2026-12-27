using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Service;

namespace BladeControl.Cli;

internal static partial class Program
{
    private static DirectHardwareOwnership? TryAcquireDirectHardwareOwnership()
    {
        var gate = new NamedSemaphoreRuntimeOwnershipGate();
        IRuntimeOwnershipLease? lease;
        try
        {
            lease = gate.TryAcquire();
        }
        catch
        {
            gate.Dispose();
            throw;
        }

        if (lease is null)
        {
            // Three refusals that mean different things. Reporting "the runtime owns the
            // hardware" for a privilege problem would send someone to stop a service that is
            // not running; reporting "run elevated" when the service genuinely holds the
            // hardware would send them to do something that will not help.
            RuntimeOwnershipGateAccess access = gate.Access;
            gate.Dispose();
            Console.Error.WriteLine(access switch
            {
                RuntimeOwnershipGateAccess.OwnedByAnotherHost =>
                    "Direct hardware write rejected: another BladeControl host owns the " +
                    "machine-wide hardware session. Stop the 'BladeControl Runtime' service " +
                    "first.",
                RuntimeOwnershipGateAccess.CannotCreate =>
                    "Direct hardware write rejected: hardware ownership cannot be established " +
                    "from this process. Run elevated — the machine-wide ownership gate has to " +
                    "be taken before any device is opened.",
                _ =>
                    "Direct hardware write rejected: BladeControl Runtime already owns the " +
                    "hardware session."
            });
            return null;
        }

        return new DirectHardwareOwnership(gate, lease);
    }

    private static int RunRuntimeCommand(string[] args)
    {
        // stop-thermal ends a running session through the same IPC operation the GUI uses,
        // which performs the safe firmware-Auto handoff and restores the captured performance
        // state. Without a command-line surface the only way to end a session was the GUI, so
        // a headless machine could be diagnosed but not returned to firmware control.
        if (args.Length >= 1 && args[0].Equals("stop-thermal", StringComparison.OrdinalIgnoreCase))
        {
            return RunThermalStopAsync(
                    new NamedPipeRuntimeIpcClient(),
                    Console.Out,
                    Console.Error)
                .GetAwaiter().GetResult();
        }

        // perf goes through the same IPC operation the interface uses, so a performance mode can
        // be changed while a thermal session is running. "perf apply" cannot: it takes the
        // hardware directly, and the service holds it whenever the runtime is up. Without this
        // there was no command-line way to exercise the one interaction most worth exercising -
        // changing a power ceiling without giving up cooling.
        if (args.Length >= 2 && args[0].Equals("perf", StringComparison.OrdinalIgnoreCase))
        {
            return RunRuntimePerformanceAsync(
                    args.Skip(1).ToArray(),
                    new NamedPipeRuntimeIpcClient(),
                    Console.Out,
                    Console.Error)
                .GetAwaiter().GetResult();
        }

        bool verbose = args.Length == 2 &&
            args[1].Equals("--verbose", StringComparison.OrdinalIgnoreCase);
        if ((args.Length != 1 && !verbose) ||
            (!args[0].Equals("status", StringComparison.OrdinalIgnoreCase) &&
             !args[0].Equals("doctor", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine(
                "Expected: runtime status [--verbose] OR runtime doctor [--verbose] " +
                $"OR runtime stop-thermal OR {RuntimePerformanceUsage}");
            return 2;
        }

        RuntimeIpcOperation operation = args[0].Equals(
            "status",
            StringComparison.OrdinalIgnoreCase)
            ? RuntimeIpcOperation.GetRuntimeStatus
            : RuntimeIpcOperation.GetRuntimeDoctor;
        try
        {
            RuntimeIpcResponse response = RuntimePipeClient.SendAsync(operation)
                .GetAwaiter().GetResult();
            if (!response.Succeeded)
            {
                Console.Error.WriteLine($"Runtime request failed: {response.Error}");
                return 1;
            }

            bool statusCommand = args[0].Equals(
                "status",
                StringComparison.OrdinalIgnoreCase);
            Console.WriteLine(statusCommand
                ? "BladeControl runtime status"
                : "BladeControl runtime doctor");
            if (verbose)
            {
                Console.WriteLine(
                    $"IPC protocol {response.Version}; request {response.RequestId}; " +
                    "verbose rendering does not alter runtime behavior.");
            }

            if (statusCommand)
            {
                PrintRuntimeStatus(ReadRuntimeData<RuntimeStatusDto>(response), verbose, Console.Out);
            }
            else
            {
                Console.WriteLine(JsonSerializer.Serialize(response.Data, new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
            }

            return 0;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            Console.Error.WriteLine(
                $"BladeControl runtime service is unavailable: {exception.Message}");
            return 1;
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            Console.Error.WriteLine(
                $"BladeControl Runtime returned an invalid response: {exception.Message}");
            return 1;
        }
    }

    /// <summary>Applies a performance mode over IPC, session running or not.</summary>
    internal static async Task<int> RunRuntimePerformanceAsync(
        string[] args,
        IRuntimeIpcClient ipc,
        TextWriter output,
        TextWriter error)
    {
        if (!TryParsePerformanceProfile(args, out PerformanceProfile? profile, out _))
        {
            error.WriteLine($"Expected: {RuntimePerformanceUsage}");
            return 2;
        }

        string mode = profile!.PerformanceMode.ToString();
        try
        {
            // Only so that it can be told afterwards whether Dynamic or Fixed ended.
            RuntimeStatusDto? before = await ReadStatusAsync().ConfigureAwait(false);
            RuntimeIpcResponse applied = await ipc.SendAsync(
                RuntimeIpcOperation.ApplyPerformanceProfile,
                new ApplyPerformanceProfileRequest(
                    mode,
                    profile.CpuLevel?.ToString(),
                    profile.GpuLevel?.ToString())).ConfigureAwait(false);

            // The request succeeding only means the service answered. Whether the firmware took
            // the change is in the answer.
            RuntimePerformanceResult? result = applied.Succeeded
                ? ReadRuntimeData<RuntimePerformanceResult>(applied)
                : null;
            string? failure = result is not null
                ? DescribeFailure(result)
                : applied.Error ?? "The service gave no reason.";
            if (failure is not null)
            {
                error.WriteLine(result?.Outcome is "Refused"
                    ? $"Performance change refused: {failure}"
                    : $"Performance apply failed: {failure}");
            }

            // A change made while Dynamic runs or Fixed is watched can be taken and still end it,
            // when the GPU's limits in the new state are not known.
            RuntimeStatusDto? status = await ReadStatusAsync().ConfigureAwait(false);
            bool stopped = status?.State is "EmergencyHandoff" or "Faulted";
            if (stopped)
            {
                if (failure is null)
                {
                    error.WriteLine("The service applied the change, and then stopped for safety.");
                }

                bool laptopHasTheFans = status!.State is "EmergencyHandoff" &&
                    await LaptopHasTheFansAsync(ipc).ConfigureAwait(false);
                error.WriteLine(laptopHasTheFans
                    ? "The laptop now controls the fans."
                    : "The service cannot confirm who controls the fans.");
                error.WriteLine($"Reason: {status.EmergencyStatus ?? status.LastFailureReason}");
                if (laptopHasTheFans)
                {
                    // Only the lock is left.
                    error.WriteLine(RestartWindows);
                }
                else
                {
                    NameWhatHelps(status, afterAStop: false, error);
                }
            }

            // After a pause of the laptop either of them can end without a lock.
            string? ended = null;
            if (status?.State is "Stopped")
            {
                ended = before switch
                {
                    { State: "Running" } => "Dynamic",
                    { FixedProtection.IsWatching: true } when
                        status is { FixedProtection.IsWatching: false, StopWouldHandOver: false } =>
                        "Fixed",
                    _ => null
                };
            }

            if (ended is not null)
            {
                bool laptopHasTheFans = await LaptopHasTheFansAsync(ipc).ConfigureAwait(false);
                error.WriteLine(
                    (failure is null ? "The service applied the change, but " : string.Empty) +
                    $"{ended} ended. " +
                    (laptopHasTheFans
                        ? "The laptop has the fans. "
                        : "The service cannot confirm who controls the fans. ") +
                    "Nothing is locked.");
                if (!laptopHasTheFans)
                {
                    NameWhatHelps(status, afterAStop: false, error);
                }
            }

            PerformanceStateDto? state = status?.PerformanceAfterEmergency;
            if (state is null)
            {
                RuntimeIpcResponse read = await ipc.SendAsync(
                    RuntimeIpcOperation.GetPerformanceState).ConfigureAwait(false);
                if (!read.Succeeded)
                {
                    error.WriteLine(
                        $"What the laptop is on now could not be read: {read.Error}");
                    return 1;
                }

                state = ReadRuntimeData<PerformanceStateDto>(read);
            }

            output.WriteLine($"Read back: {DescribePerformance(state)}");
            if (failure is not null || stopped || ended is not null)
            {
                return 1;
            }

            string zone1 = state.Mode.Zone1PerformanceMode;
            string zone2 = state.Mode.Zone2PerformanceMode;
            bool matches = zone1 == mode && zone2 == mode &&
                (!profile.IsCustom ||
                 (state.CpuLevel == profile.CpuLevel.ToString() &&
                  state.GpuLevel == profile.GpuLevel.ToString()));
            if (!matches)
            {
                error.WriteLine("That is not what was asked for.");
                return 1;
            }

            return 0;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            error.WriteLine(
                $"BladeControl runtime service is unavailable: {exception.Message}");
            return 1;
        }

        async Task<RuntimeStatusDto?> ReadStatusAsync()
        {
            RuntimeIpcResponse answer = await ipc.SendAsync(
                RuntimeIpcOperation.GetRuntimeStatus).ConfigureAwait(false);
            return answer.Succeeded ? ReadRuntimeData<RuntimeStatusDto>(answer) : null;
        }
    }

    /// <summary>Null when the change was taken.</summary>
    private static string? DescribeFailure(RuntimePerformanceResult result) =>
        result.Succeeded
            ? null
            : result.Outcome switch
            {
                "Restored" => $"{result.Message} The state from before was put back.",
                "RestorationFailed" =>
                    $"{result.Message} The state from before could not be put back.",
                _ => result.Message ?? "The service gave no reason."
            };

    /// <summary>
    /// Names the levels only in Custom. Outside it they are left over from the last time it was
    /// used, and say nothing about the laptop.
    /// </summary>
    private static string DescribePerformance(PerformanceStateDto state)
    {
        string zone1 = state.Mode.Zone1PerformanceMode;
        string zone2 = state.Mode.Zone2PerformanceMode;
        string mode = zone1 == zone2 ? zone1 : $"{zone1}/{zone2} (zones differ)";
        return zone1 is "Custom" || zone2 is "Custom"
            ? $"{mode}, CPU {state.CpuLevel}, GPU {state.GpuLevel}"
            : mode;
    }

    private static string RuntimePerformanceUsage =>
        "runtime perf balanced|silent OR runtime perf custom " +
        $"--cpu {Choices(PerformanceLevelPolicy.CpuLevels)} " +
        $"--gpu {Choices(PerformanceLevelPolicy.GpuLevels)}";

    private sealed record RuntimePerformanceResult(
        bool Succeeded,
        string? Outcome,
        string? Message);

    /// <summary>
    /// Ends whatever holds the fans, and says who has them afterwards.
    /// </summary>
    /// <remarks>
    /// The same operation the interface issues. The service answering proves nothing about the
    /// fans: there may have been nothing to stop, the stop may have failed, or other software may
    /// have taken a fan since. The laptop is named only after a fresh read.
    /// </remarks>
    internal static async Task<int> RunThermalStopAsync(
        IRuntimeIpcClient ipc,
        TextWriter output,
        TextWriter error)
    {
        try
        {
            RuntimeIpcResponse response = await ipc.SendAsync(
                RuntimeIpcOperation.StopThermalControl).ConfigureAwait(false);
            StopThermalControlResultDto? result = response.Succeeded
                ? ReadRuntimeData<StopThermalControlResultDto>(response)
                : null;
            if (result is null)
            {
                error.WriteLine($"Stop request failed: {response.Error}");
            }
            else
            {
                (result.Succeeded ? output : error).WriteLine(result.Message);
            }

            if (!await LaptopHasTheFansAsync(ipc).ConfigureAwait(false))
            {
                error.WriteLine("The service did not confirm that the laptop controls the fans.");
                NameWhatHelps(result?.FinalStatus, afterAStop: true, error);
                return 1;
            }

            output.WriteLine("The laptop controls the fans.");
            if (result?.FinalStatus.State is "EmergencyHandoff")
            {
                output.WriteLine(FanControlIsLocked);
            }

            return result?.Succeeded == true ? 0 : 1;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            error.WriteLine(
                $"BladeControl runtime service is unavailable: {exception.Message}");
            return 1;
        }
    }

    private const string RestartWindows = "Restart Windows. Choose Restart, not Shut down.";

    private const string FanControlIsLocked =
        "Fan control stays locked until you restart Windows. Choose Restart, not Shut down.";

    /// <summary>
    /// Names what can help when it is not known that the laptop has the fans. One place for every
    /// command, so that they cannot differ.
    /// </summary>
    /// <param name="status">What the service said last, or null if it said nothing.</param>
    /// <param name="afterAStop">Whether the command has just sent a Stop itself.</param>
    private static void NameWhatHelps(RuntimeStatusDto? status, bool afterAStop, TextWriter error)
    {
        const string OrRestartWindows =
            "If that does not help, restart Windows. Choose Restart, not Shut down.";
        bool emergency = status?.State is "EmergencyHandoff" ||
            !string.IsNullOrWhiteSpace(status?.EmergencyStatus);
        if (status is { StopWouldHandOver: true })
        {
            error.WriteLine(afterAStop
                ? "Try again: runtime stop-thermal"
                : "Stop tries again to give the laptop the fans: runtime stop-thermal");
            if (emergency)
            {
                // The laptop may get its fans back now, but the lock stays.
                error.WriteLine(afterAStop
                    ? "If that does not help, restart Windows. Fan control stays locked until " +
                        "then. Choose Restart, not Shut down."
                    : FanControlIsLocked);
            }
            else if (afterAStop)
            {
                error.WriteLine(OrRestartWindows);
            }

            return;
        }

        if (!emergency && status?.State is "Stopped")
        {
            // Nothing is locked, so the app can give even a single fan back to the laptop.
            error.WriteLine(
                "Choose Firmware in the BladeControl app. It asks the laptop to take both fans.");
            error.WriteLine(OrRestartWindows);
            return;
        }

        error.WriteLine(RestartWindows);
        if (!emergency && status?.State is "Faulted")
        {
            // Without an emergency nothing is saved, so a new start of the service is open.
            error.WriteLine(
                "Restarting only the Windows service \"BladeControl Runtime\" can be enough.");
        }
    }

    /// <summary>
    /// Has the service look at the laptop, and says whether both fans were in Auto just now.
    /// </summary>
    /// <remarks>
    /// Everything but that answer is a no: a refusal, a service that is too busy, or a broken
    /// connection. None of them may keep the caller from saying the rest.
    /// </remarks>
    private static async Task<bool> LaptopHasTheFansAsync(IRuntimeIpcClient ipc)
    {
        try
        {
            RuntimeIpcResponse read = await ipc.SendAsync(
                RuntimeIpcOperation.GetFanState).ConfigureAwait(false);
            return read.Succeeded &&
                ReadRuntimeData<FanStateDto>(read) is
                { Mode: { Zone1FanMode: "Auto", Zone2FanMode: "Auto" } };
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or
            OperationCanceledException or UnauthorizedAccessException or
            JsonException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Human-readable age, coarse enough not to imply false precision.</summary>
    private static string FormatAge(TimeSpan age) => age switch
    {
        { TotalSeconds: < 1 } => "under a second",
        { TotalMinutes: < 1 } => $"{age.TotalSeconds:F0} s",
        { TotalHours: < 1 } => $"{age.TotalMinutes:F0} min",
        _ => $"{age.TotalHours:F1} h"
    };

    /// <summary>Renders one bounded statistic, or says plainly that it was not reported.</summary>
    private static string Describe(DurationStatistics? statistics) =>
        statistics is null
            ? "not reported by this runtime"
            : $"latest {statistics.Latest.TotalMilliseconds:F1} ms, " +
                $"p95 {statistics.P95.TotalMilliseconds:F1} ms, " +
                $"p99 {statistics.P99.TotalMilliseconds:F1} ms, " +
                $"max {statistics.Maximum.TotalMilliseconds:F1} ms " +
                $"({statistics.SampleCount} samples)";

    /// <summary>How fast the fans really turn, never the speed they were told to have.</summary>
    /// <remarks>
    /// The numbers are those of the last good reading, however old. So their age stands beside
    /// them, and also that the last try gave no better ones. A word that is not known here is
    /// left out.
    /// </remarks>
    private static string Describe(FanSpeed? speed) => speed switch
    {
        null => "not reported by this service",
        { Fan1Rpm: { } fan1, Fan2Rpm: { } fan2, AgeSeconds: { } age } =>
            $"fan 1 {fan1} RPM, fan 2 {fan2} RPM ({FormatAge(TimeSpan.FromSeconds(age))} ago)" +
            speed.WhyNot switch
            {
                FanSpeed.ReadFailed => "; the last try failed",
                FanSpeed.OddValue => "; the last value was refused",
                FanSpeed.TooSlow => "; the last answer took too long",
                _ => ""
            },
        { WhyNot: var whyNot } => "not available" + whyNot switch
        {
            FanSpeed.NotReadYet => " (not read yet)",
            FanSpeed.ReadFailed => " (the last try failed)",
            FanSpeed.OddValue => " (the last value was refused)",
            FanSpeed.TooSlow => " (the last answer took too long)",
            _ => ""
        }
    };

    internal static void PrintRuntimeStatus(
        RuntimeStatusDto status,
        bool verbose,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(output);
        // Only a session with a loop produces current readings: Dynamic, whose state is Running,
        // or a Fixed that is watched, whose state is Stopped. Everything else is showing what was
        // last observed, however long ago.
        //
        // Testing for Stopped alone was actively misleading after an emergency handoff: the
        // runtime had returned the fans to firmware Auto, and the report still announced
        // "Current watchdog observation: Balanced + Manual", which reads as BladeControl
        // still owning the fans. The most important moment to be truthful about ownership is
        // the moment ownership has just changed.
        bool fixedIsWatched = status.FixedProtection is { IsWatching: true };
        bool live = fixedIsWatched ||
            status.State.Equals(nameof(RuntimeState.Running), StringComparison.Ordinal);
        string sessionPrefix = live ? "Current session" : "Last session";
        bool stopped = !live;

        output.WriteLine();
        output.WriteLine("Runtime state");
        output.WriteLine($"  Build                  {status.RuntimeBuild ?? "not reported"}");
        output.WriteLine($"  State                  {status.State}");

        // Only Dynamic has one. With Fixed it is still that of the last Dynamic.
        string? session = fixedIsWatched ? null : status.SessionId?.ToString();
        output.WriteLine($"  Session ID             {session ?? "<none>"}");
        output.WriteLine($"  Profile                {status.CurrentProfile ?? "<none>"}");

        output.WriteLine();
        PrintFixedProtection(status, output);
        PrintDynamicEnding(status, output);

        output.WriteLine();
        output.WriteLine(stopped
            ? "Last session telemetry (historical; not a current hardware read)"
            : "Current session telemetry");
        output.WriteLine(
            $"  Health                 " +
            $"{status.TelemetryHealth?.Kind ?? "<unavailable>"}");
        if (verbose && !string.IsNullOrWhiteSpace(status.TelemetryHealth?.Reason))
        {
            output.WriteLine($"  Health reason          {status.TelemetryHealth.Reason}");
        }

        output.WriteLine(
            $"  Last acquisition       " +
            $"{status.LastTelemetryAcquisitionDuration.TotalMilliseconds:F1} ms");
        if (status.LatestAuthoritativeTelemetry is not null)
        {
            output.WriteLine(
                $"  Sample timestamp       {status.LatestAuthoritativeTelemetry.Timestamp:O}");
        }

        output.WriteLine();
        output.WriteLine(stopped
            ? "Last watchdog observation (historical; not current firmware state)"
            : "Current watchdog observation");

        // An ownership observation without a time is an assertion about the present made from
        // an unknown moment. Printing the age lets a reader judge it instead of trusting it.
        if (status.LastRazerWatchdogObservedAt is { } observedAt)
        {
            TimeSpan age = DateTimeOffset.UtcNow - observedAt;
            output.WriteLine(
                $"  Observed               {observedAt.ToLocalTime():HH:mm:ss} " +
                $"({FormatAge(age)} ago)");
        }

        if (status.LastRazerWatchdogState is null)
        {
            output.WriteLine("  Observation            <unavailable>");
        }
        else
        {
            output.WriteLine(
                $"  Zone 1                 " +
                $"{status.LastRazerWatchdogState.Zone1PerformanceMode} + " +
                $"{status.LastRazerWatchdogState.Zone1FanMode}");
            output.WriteLine(
                $"  Zone 2                 " +
                $"{status.LastRazerWatchdogState.Zone2PerformanceMode} + " +
                $"{status.LastRazerWatchdogState.Zone2FanMode}");
        }

        output.WriteLine();
        PrintSchedulerStatistics(status, sessionPrefix, output);

        if (!verbose)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine("Fans");
        output.WriteLine($"  Measured fan speed     {Describe(status.FanSpeed)}");

        // Deliberately outside PrintSchedulerStatistics. These fields describe the runtime's
        // whole lifetime, not one session's scheduler, and they used to be rendered inside
        // that section — behind two early returns that fire when no session has run. A
        // process that crashed, was restarted by the SCM, and recovered orphaned Manual mode
        // has run no session by definition, so the one moment "Last failure" decides whether
        // the machine is safe was the one moment it was hidden. Scheduler history and runtime
        // diagnostics are different subjects; the absence of the first says nothing about the
        // second.
        output.WriteLine();
        output.WriteLine(stopped ? "Last session diagnostics" : "Current session diagnostics");
        output.WriteLine($"  Total events           {status.TotalEventCount}");
        output.WriteLine(
            $"  Retained decisions     {status.RetainedThermalDecisionCount}");
        output.WriteLine($"  Retained trace entries {status.RetainedThermalTraceCount}");
        output.WriteLine($"  Last failure           {status.LastFailureReason ?? "<none>"}");
        output.WriteLine($"  Emergency status       {status.EmergencyStatus ?? "<none>"}");
    }

    /// <summary>Says whether the temperatures are watched while Fixed is on.</summary>
    private static void PrintFixedProtection(RuntimeStatusDto status, TextWriter output)
    {
        output.WriteLine("Fixed");
        if (status.FixedProtection is not { } protection)
        {
            output.WriteLine("  Heat protection        not reported by this runtime");
            return;
        }

        if (protection.IsWatching)
        {
            string chip = protection.RaisedBecause is FixedProtection.Both
                ? "CPU and the GPU"
                : protection.RaisedBecause ?? "heat";
            output.WriteLine("  Heat protection        on");
            output.WriteLine(
                $"  Chosen speeds          fan 1 {protection.ChosenFan1Rpm} RPM, " +
                $"fan 2 {protection.ChosenFan2Rpm} RPM");
            output.WriteLine(protection.RaisedToRpm is { } raised
                ? $"  Raised by heat         both fans to {raised} RPM, because of the {chip}"
                : "  Raised by heat         no");
            return;
        }

        // After a write or a handover that the laptop did not confirm, nobody looks any more. If a
        // stop has nothing to hand over, there is nothing to warn about. A fault does not always
        // show whether the fans were Fixed's or Dynamic's, so its words fit both.
        output.WriteLine("  Heat protection        " + status switch
        {
            { State: "Faulted", StopWouldHandOver: true } =>
                "off. The laptop did not confirm that it has the fans, and nobody watches the " +
                "temperatures. Try again: runtime stop-thermal",
            { State: "Stopped", StopWouldHandOver: true, CurrentProfile: "Fan/Fixed" } =>
                "off. Fixed may still be on, and nobody watches the temperatures. " +
                "Give the fans back: runtime stop-thermal",
            { State: "Stopped" or "Running" } => "off (Fixed is not on)",
            _ => "off"
        });
        if (protection.EndedAt is { } endedAt)
        {
            PrintEnding(endedAt, protection.EndedBecause, output);
        }
    }

    /// <summary>Only when BladeControl ended Dynamic by itself and without an emergency.</summary>
    private static void PrintDynamicEnding(RuntimeStatusDto status, TextWriter output)
    {
        if (status.DynamicEnding is { } ending)
        {
            output.WriteLine("Dynamic");
            PrintEnding(ending.EndedAt, ending.EndedBecause, output);
        }
    }

    private static void PrintEnding(DateTimeOffset endedAt, string? because, TextWriter output) =>
        output.WriteLine(
            $"  Last ended             {endedAt.ToLocalTime():HH:mm:ss} " +
            $"({FormatAge(DateTimeOffset.UtcNow - endedAt)} ago), because " +
            because switch
            {
                FixedProtection.Heat => "it got too hot three times within 10 minutes",
                FixedProtection.Emergency =>
                    "the CPU or the GPU got so hot that the laptop had to take over",
                FixedProtection.OutsideChange =>
                    "the mode or a level was changed outside BladeControl",
                _ => "BladeControl was interrupted"
            });

    /// <summary>
    /// Renders the scheduler block, which is present only once a session has produced cycles.
    /// </summary>
    /// <remarks>
    /// Returning early here ends the scheduler block only. Nothing that describes the runtime
    /// itself may be rendered from inside this method.
    /// </remarks>
    private static void PrintSchedulerStatistics(
        RuntimeStatusDto status,
        string sessionPrefix,
        TextWriter output)
    {
        // A runtime that has never run a session has no scheduler history, and a table of
        // zeros under a "Healthy" heading is absence dressed as measurement — the same defect
        // as rendering an unreported metric as zero. Say there is nothing yet instead.
        if (status.Scheduler.CompletedCycles == 0)
        {
            output.WriteLine("Scheduler statistics");
            output.WriteLine("  No session has run since the runtime started.");
            return;
        }

        output.WriteLine($"{sessionPrefix} scheduler statistics");
        output.WriteLine($"  Health                 {status.SchedulerHealth}");
        output.WriteLine($"  Completed cycles       {status.Scheduler.CompletedCycles}");
        output.WriteLine(
            $"  Latest start-to-start  " +
            $"{status.Scheduler.LatestStartToStart.TotalMilliseconds:F1} ms");
        // A runtime older than these fields sends none of them, and a plain long deserialises
        // to zero. Printing "Slow cycles 0" for a runtime that just reported hundreds of
        // overruns would present an absence as a measurement, so the block is withheld
        // entirely. The nullable statistics object is the marker that distinguishes "none"
        // from "not sent"; a long cannot.
        if (status.Scheduler.CycleExecution is not { } cycleExecution)
        {
            output.WriteLine(
                "  Cycle timing           not reported by this runtime (older than these metrics)");
            return;
        }

        output.WriteLine(
            $"  Cycle execution        " +
            $"latest {status.Scheduler.LatestCycleExecutionDuration.TotalMilliseconds:F1} ms, " +
            $"p95 {cycleExecution.P95.TotalMilliseconds:F1} ms, " +
            $"p99 {cycleExecution.P99.TotalMilliseconds:F1} ms, " +
            $"max {status.Scheduler.MaximumCycleExecutionDuration.TotalMilliseconds:F1} ms");

        // Slow cycles are causes; catch-up cycles are the recovery tail one slow cycle leaves
        // behind. Reported separately because a single counter made a handful of events look
        // like a hundred faults.
        output.WriteLine($"  Slow cycles            {status.Scheduler.SlowCycleCount}");
        output.WriteLine($"  Catch-up cycles        {status.Scheduler.CatchUpCycleCount}");
        output.WriteLine($"  Missed periods         {status.Scheduler.MissedDeadlinePeriods}");
        output.WriteLine(
            $"  Maximum lateness       " +
            $"{status.Scheduler.MaximumDeadlineLateness.TotalMilliseconds:F1} ms");
        output.WriteLine(
            $"  Skipped deadlines      {status.Scheduler.SkippedDeadlines} " +
            "(dropped after falling more than two seconds behind)");
        output.WriteLine($"  Telemetry acquisition  {Describe(status.TelemetryAcquisition)}");
        output.WriteLine($"  Actuator duration      {Describe(status.ActuatorDuration)}");
        // Split the acquisition figure by provider. The aggregate says the cycle is tight; only
        // this says which read to go after, which is the question the scheduler limitation in
        // docs/known-limitations.md has been waiting on.
        output.WriteLine($"    of which CPU read    {Describe(status.CpuAcquisition)}");
        output.WriteLine($"    of which GPU read    {Describe(status.GpuAcquisition)}");
        output.WriteLine($"  Watchdog coalesced     {status.WatchdogCoalescedCount}");
    }

    private static T ReadRuntimeData<T>(RuntimeIpcResponse response)
    {
        if (response.Data is T typed)
        {
            return typed;
        }

        if (response.Data is JsonElement element)
        {
            return element.Deserialize<T>() ??
                throw new FormatException($"Runtime IPC data for {typeof(T).Name} was empty.");
        }

        throw new FormatException($"Runtime IPC data was not a {typeof(T).Name} value.");
    }

    private static int RunServiceCommand(string[] args)
    {
        bool verbose = args.Length == 2 &&
            args[1].Equals("--verbose", StringComparison.OrdinalIgnoreCase);
        if ((args.Length != 1 && !verbose) ||
            !args[0].Equals("console", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Expected: service console [--verbose]");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return RuntimeWindowsHost.RunAsync(cancellation.Token, verbose)
                .GetAwaiter().GetResult();
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private sealed class DirectHardwareOwnership : IDisposable
    {
        private IRuntimeOwnershipGate? _gate;
        private IRuntimeOwnershipLease? _lease;

        internal DirectHardwareOwnership(
            IRuntimeOwnershipGate gate,
            IRuntimeOwnershipLease lease)
        {
            _gate = gate;
            _lease = lease;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _lease, null)?.Dispose();
            Interlocked.Exchange(ref _gate, null)?.Dispose();
        }
    }
}
