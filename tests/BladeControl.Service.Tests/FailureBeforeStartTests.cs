using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BladeControl.Service.Tests;

/// <summary>
/// A failure before the service waits for anything. Taking the host lock is the first thing it
/// does, so this is the earliest failure possible, and it must end like any later one.
/// </summary>
[TestClass]
public sealed class FailureBeforeStartTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task AFailureTakingTheHostLockEndsTheServiceWithAFailureCode()
    {
        var failure = new InvalidOperationException("lock failure");
        bool runtimeRan = false;
        using var log = new RecordingLoggerProvider();
        using IHost host = RuntimeHostBuilder.BuildServiceHost(
            run: _ =>
            {
                runtimeRan = true;
                return Task.FromResult(RuntimeHostExitCode.Success);
            },
            singletonFactory: () => throw failure);
        host.Services.GetRequiredService<ILoggerFactory>().AddProvider(log);
        RuntimeBackgroundService service =
            host.Services.GetRequiredService<RuntimeBackgroundService>();

        // As the service entry point does it: Run, then the exit code.
        Exception? thrown = await Task.Run(() => RunAndCatch(host)).WaitAsync(Limit);

        Assert.IsNull(thrown, $"The host must return, so that its exit code counts: {thrown}");
        Assert.AreEqual(RuntimeHostExitCode.HostFailure, service.ExitCode);
        Assert.IsFalse(runtimeRan, "Nothing may be opened without the host lock.");
        Assert.AreSame(failure, await log.FirstCritical.WaitAsync(Limit));
    }

    private static Exception? RunAndCatch(IHost host)
    {
        try
        {
            host.Run();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource<Exception?> _firstCritical =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The exception that came with the first critical entry.</summary>
        internal Task<Exception?> FirstCritical => _firstCritical.Task;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Critical)
            {
                _firstCritical.TrySetResult(exception);
            }
        }

        public void Dispose()
        {
        }
    }
}
