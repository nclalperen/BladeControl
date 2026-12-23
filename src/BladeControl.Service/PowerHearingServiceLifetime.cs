using System.ServiceProcess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BladeControl.Service;

/// <summary>
/// The lifetime of a Windows service that also takes Windows' power messages to the service.
/// </summary>
/// <remarks>
/// They are only written down. .NET has answered Windows before <see cref="OnPowerEvent"/> is
/// called, so nothing here can hold up a sleep. .NET also notes every message, those about the
/// battery included, in Windows' own Application log.
/// </remarks>
internal sealed class PowerHearingServiceLifetime : WindowsServiceLifetime
{
    private readonly PowerNotices _notices;

    public PowerHearingServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> hostOptions,
        IOptions<WindowsServiceLifetimeOptions> serviceOptions,
        PowerNotices notices)
        : base(environment, applicationLifetime, loggerFactory, hostOptions, serviceOptions)
    {
        _notices = notices;

        // Only possible here: once the service has started, this throws.
        CanHandlePowerEvent = true;
    }

    /// <summary>
    /// Takes the place of the lifetime that <c>AddWindowsService</c> registers, because the last
    /// registration counts. To be called only after it, and only in a real service.
    /// </summary>
    internal static void Register(IServiceCollection services, PowerNotices notices)
    {
        services.AddSingleton(notices);
        services.AddSingleton<IHostLifetime, PowerHearingServiceLifetime>();
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        _notices.Message((uint)powerStatus, PowerNotices.ServiceMessage);
        return true;
    }
}
