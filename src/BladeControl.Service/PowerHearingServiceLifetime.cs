using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BladeControl.Service;

/// <summary>The lifetime of a Windows service that also hears the messages about sleep.</summary>
internal sealed class PowerHearingServiceLifetime : WindowsServiceLifetime
{
    public PowerHearingServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> hostOptions,
        IOptions<WindowsServiceLifetimeOptions> serviceOptions)
        : base(environment, applicationLifetime, loggerFactory, hostOptions, serviceOptions)
    {
    }

    internal static void Register(IServiceCollection services, PowerNotices notices)
    {
        services.AddSingleton(notices);
        services.AddSingleton<IHostLifetime, PowerHearingServiceLifetime>();
    }
}
