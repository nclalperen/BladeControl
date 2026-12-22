using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BladeControl.Service;

/// <summary>
/// Adapts the existing runtime host body to the generic-host lifetime used by
/// <c>UseWindowsService</c>.
/// </summary>
/// <remarks>
/// <para>This wrapper owns no hardware and reimplements no controller logic. It does exactly
/// three things: take the machine-wide host singleton before anything opens a device, run the
/// unchanged <see cref="RuntimeWindowsHost.RunAsync"/> body, and translate an SCM stop into
/// the cancellation that body already treats as "begin safe shutdown".</para>
///
/// <para>The safe shutdown path is the one that was hardware validated: cancelling the token
/// unwinds <c>RunAsync</c>, whose <c>finally</c> disposes the IPC dispatcher and then the
/// runtime, which is what performs the bounded final event drain, the single
/// StopThermalControl and the firmware restoration. Nothing here shortcuts that.</para>
/// </remarks>
public sealed class RuntimeBackgroundService : BackgroundService
{
    private readonly Func<CancellationToken, Task<int>> _run;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<RuntimeBackgroundService> _logger;
    private readonly Func<RuntimeHostSingleton> _singletonFactory;
    private readonly Action<int>? _reportFailure;

    /// <param name="reportFailure">
    /// Tells Windows the code this service ends with after a failure of its own. The result of
    /// the process does not reach the recovery settings; only the code in the service's own
    /// stopped report does.
    /// </param>
    public RuntimeBackgroundService(
        IHostApplicationLifetime lifetime,
        ILogger<RuntimeBackgroundService> logger,
        Func<CancellationToken, Task<int>>? run = null,
        Func<RuntimeHostSingleton>? singletonFactory = null,
        Action<int>? reportFailure = null)
    {
        _lifetime = lifetime ?? throw new ArgumentNullException(nameof(lifetime));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _run = run ?? (token => RuntimeWindowsHost.RunAsync(token, verbose: false, _logger));
        _singletonFactory = singletonFactory ?? RuntimeHostSingleton.Acquire;
        _reportFailure = reportFailure;
    }

    /// <summary>Exit code the host body produced, for the service's reported status.</summary>
    public int ExitCode { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using RuntimeHostSingleton singleton = _singletonFactory();
            if (!singleton.IsOwner)
            {
                // Another host already owns the hardware. Ending with a failure is deliberate:
                // it lets the SCM recovery policy retry, because the usual cause is an old host
                // still shutting down during an upgrade.
                _logger.LogError(
                    "Another BladeControl Runtime host already owns the hardware ({Scope}). " +
                    "This process will not open any device.",
                    singleton.Scope);
                ExitCode = RuntimeHostExitCode.HardwareAlreadyOwned;
                return;
            }

            ExitCode = await _run(stoppingToken).ConfigureAwait(false);
            if (ExitCode != 0)
            {
                _logger.LogError(
                    "BladeControl Runtime host exited with code {ExitCode}.",
                    ExitCode);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal SCM stop.
            ExitCode = RuntimeHostExitCode.Success;
        }
        catch (Exception)
        {
            // The host logs it. Without a code here, Windows would be told all is well.
            ExitCode = RuntimeHostExitCode.HostFailure;
            throw;
        }
        finally
        {
            if (!stoppingToken.IsCancellationRequested)
            {
                // The body returned on its own (initialisation refused, for example) rather
                // than because we were asked to stop. Tell the host so the service reports
                // Stopped instead of sitting there doing nothing. The code goes first, because
                // it travels with that report. A stop that somebody asked for never carries
                // one: Windows would start the service again behind their back.
                if (ExitCode != RuntimeHostExitCode.Success &&
                    !_lifetime.ApplicationStopping.IsCancellationRequested)
                {
                    _reportFailure?.Invoke(ExitCode);
                }

                _lifetime.StopApplication();
            }
        }
    }
}
