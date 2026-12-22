using BladeControl.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// With "fail-while-stopping" the body reports a failure once it has been asked to stop.
int result = args.Contains("fail-while-stopping")
    ? RuntimeHostExitCode.HostFailure
    : RuntimeHostExitCode.Success;

using IHost host = RuntimeHostBuilder.BuildServiceHost(run: async stopping =>
{
    var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using CancellationTokenRegistration registration = stopping.Register(asked.SetResult);
    await asked.Task;
    return result;
});
RuntimeBackgroundService runtime = host.Services.GetRequiredService<RuntimeBackgroundService>();
host.Run();
return runtime.ExitCode;
