using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Runtime.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace BladeControl.Service.Tests;

/// <summary>
/// What the service hears from Windows about sleep and the screen, in two ways: messages to the
/// service itself, and functions that Windows calls.
/// </summary>
/// <remarks>
/// A stand-in takes the place of Windows. Whether Windows sends anything to a service when a
/// laptop goes to sleep cannot be shown here.
/// </remarks>
[TestClass]
public sealed class PowerNoticeTests
{
    private const uint AccessDenied = 5;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // --- Way one: messages to the service ------------------------------------------------------

    [DataTestMethod]
    [DataRow(4, "Windows says the laptop is going to sleep (4, service message).")]
    [DataRow(18, "Windows says the laptop is awake again (18, service message).")]
    [DataRow(7, "Windows says somebody is at the laptop (7, service message).")]
    [DataRow(6, "Windows sent the power message 6 (service message).")]
    public void AMessageToTheServiceGivesOneLine(int message, string expected)
    {
        var lines = new List<string>();
        var notices = new PowerNotices();
        notices.Attach(lines.Add);
        using ServiceProvider services = ServicesWith(notices);

        SendToService(services, message);

        CollectionAssert.AreEqual(new[] { expected }, lines);
    }

    [TestMethod]
    public void BatteryAndMainsGiveNoLine()
    {
        var lines = new List<string>();
        var notices = new PowerNotices();
        notices.Attach(lines.Add);
        using ServiceProvider services = ServicesWith(notices);

        SendToService(services, 10);
        SendToService(services, 4);

        Assert.AreEqual(1, lines.Count, string.Join(Environment.NewLine, lines));
    }

    /// <summary>
    /// Windows only sends these messages to a service that says it takes them. Everything else
    /// about the service stays with the lifetime that .NET brings.
    /// </summary>
    [TestMethod]
    public void TheServiceTakesPowerMessages()
    {
        using ServiceProvider services = ServicesWith(new PowerNotices());

        IHostLifetime lifetime = services.GetRequiredService<IHostLifetime>();

        Assert.IsInstanceOfType<WindowsServiceLifetime>(lifetime);
        Assert.IsInstanceOfType<ServiceBase>(lifetime);
        Assert.IsTrue(((ServiceBase)lifetime).CanHandlePowerEvent);
        Assert.IsTrue(((ServiceBase)lifetime).CanStop);
        Assert.IsTrue(((ServiceBase)lifetime).CanShutdown);
        Assert.AreEqual(
            RuntimeServiceIdentity.ServiceName,
            ((ServiceBase)lifetime).ServiceName);
    }

    // --- Way two: functions that Windows calls -------------------------------------------------

    [DataTestMethod]
    [DataRow(4u, "Windows says the laptop is going to sleep (4, callback).")]
    [DataRow(18u, "Windows says the laptop is awake again (18, callback).")]
    [DataRow(7u, "Windows says somebody is at the laptop (7, callback).")]
    public async Task ACallAboutSleepGivesOneLine(uint message, string expected)
    {
        var windows = new StandInWindows();
        await using RunningService service = RunningService.Start(windows);

        // Whatever is not held on to is gone now.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        windows.CallAboutSleep(message);

        CollectionAssert.AreEqual(new[] { expected }, service.Lines);
    }

    [DataTestMethod]
    [DataRow(0u, "Windows says the screen is off (callback).")]
    [DataRow(1u, "Windows says the screen is on (callback).")]
    [DataRow(2u, "Windows says the screen is dimmed (callback).")]
    [DataRow(3u, "Windows sent the screen state 3 (callback).")]
    public async Task ACallAboutTheScreenGivesOneLine(uint state, string expected)
    {
        var windows = new StandInWindows();
        await using RunningService service = RunningService.Start(windows);

        windows.CallAboutScreen(state);

        CollectionAssert.AreEqual(new[] { expected }, service.Lines);
    }

    /// <summary>Windows calls with the present state while it is still being asked.</summary>
    [TestMethod]
    public async Task TheStateAtTheStartIsNotMissed()
    {
        var windows = new StandInWindows { ScreenAtTheStart = 1 };
        await using RunningService service = RunningService.Start(windows);

        CollectionAssert.AreEqual(
            new[] { "Windows says the screen is on (callback)." },
            service.Lines);
    }

    [TestMethod]
    public async Task ARefusalGivesOneLineAndTheServiceGoesOn()
    {
        var windows = new StandInWindows { SleepAnswer = AccessDenied, ScreenAnswer = 87 };
        await using RunningService service = RunningService.Start(windows);

        CollectionAssert.AreEqual(
            new[]
            {
                "Windows does not tell BladeControl about sleep by callback: error 5.",
                "Windows does not tell BladeControl about the screen by callback: error 87."
            },
            service.Lines);
        Assert.AreEqual(RuntimeHostExitCode.Success, await service.EndAsync());
        Assert.AreEqual(0, windows.Unregistered.Count, "Nothing was registered.");
    }

    [TestMethod]
    public async Task AWindowsWithoutTheFunctionsDoesNotEndTheService()
    {
        var windows = new StandInWindows { Failure = new EntryPointNotFoundException("injected") };
        await using RunningService service = RunningService.Start(windows);

        CollectionAssert.AreEqual(
            new[]
            {
                "Windows does not tell BladeControl about sleep by callback: " +
                    "error EntryPointNotFoundException.",
                "Windows does not tell BladeControl about the screen by callback: " +
                    "error EntryPointNotFoundException."
            },
            service.Lines);
        Assert.AreEqual(RuntimeHostExitCode.Success, await service.EndAsync());
    }

    [TestMethod]
    public async Task TheFansAreBackBeforeWindowsIsToldToStopCalling()
    {
        var windows = new StandInWindows();
        await using RunningService service = RunningService.Start(windows);
        service.HoldFans();
        var backWhenUnregistered = new List<bool>();
        windows.OnUnregister = () =>
        {
            backWhenUnregistered.Add(service.Hardware.ModeState.IsKnownAuto);

            // Windows may still call until it has answered.
            windows.CallAboutSleep(4);
        };

        Assert.AreEqual(RuntimeHostExitCode.Success, await service.EndAsync());

        CollectionAssert.AreEquivalent(new[] { "sleep", "screen" }, windows.Unregistered);
        CollectionAssert.AreEqual(new[] { true, true }, backWhenUnregistered);
        Assert.AreEqual(0, service.Lines.Count, string.Join(Environment.NewLine, service.Lines));
    }

    /// <summary>
    /// The stand-in does not answer until the test has looked. It gives up by itself after a
    /// while, so that nothing can keep the test run waiting.
    /// </summary>
    [TestMethod]
    public async Task TheFansGoBackWhenWindowsDoesNotAnswerAtTheEnd()
    {
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        var windows = new StandInWindows();
        await using RunningService service = RunningService.Start(windows);
        service.HoldFans();
        windows.OnUnregister = () =>
        {
            asked.Set();
            answer.Wait(Patience);
        };

        // On another thread, because the end may run on the thread that asks for it.
        Task<int> end = Task.Run(() => service.EndAsync());
        try
        {
            Assert.IsTrue(asked.Wait(Patience), "Windows was not told to stop calling.");
            Assert.IsTrue(
                service.Hardware.ModeState.IsKnownAuto,
                "The fans wait for an answer of Windows.");
            Assert.IsFalse(end.IsCompleted);
        }
        finally
        {
            answer.Set();
            _ = await end;
        }
    }

    [TestMethod]
    public async Task AnErrorWhileTheFansGoBackDoesNotKeepWindowsFromBeingTold()
    {
        var windows = new StandInWindows();
        RunningService service = RunningService.Start(windows, gate: new FailingGate());
        service.HoldFans();

        InvalidOperationException error =
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(service.EndAsync);

        Assert.AreEqual("injected", error.Message);
        CollectionAssert.AreEquivalent(new[] { "sleep", "screen" }, windows.Unregistered);
    }

    [DataTestMethod]
    [DataRow(0u, false, DisplayName = "a last call was still under way")]
    [DataRow(AccessDenied, false, DisplayName = "Windows refuses to stop calling")]
    [DataRow(0u, true, DisplayName = "Windows fails when it is told to stop calling")]
    public async Task ACallAfterTheEndIsDropped(uint answer, bool throws)
    {
        var windows = new StandInWindows { UnregisterAnswer = answer };
        await using RunningService service = RunningService.Start(windows);
        service.HoldFans();
        windows.OnUnregister = () =>
        {
            if (throws)
            {
                throw new InvalidOperationException("injected");
            }
        };
        Assert.AreEqual(RuntimeHostExitCode.Success, await service.EndAsync());
        Assert.IsTrue(service.Hardware.ModeState.IsKnownAuto, "The fans went back.");
        GC.Collect();
        GC.WaitForPendingFinalizers();

        windows.CallAboutSleep(4);
        windows.CallAboutScreen(0);

        Assert.AreEqual(2, windows.Unregistered.Count);
        Assert.AreEqual(0, service.Lines.Count, string.Join(Environment.NewLine, service.Lines));
    }

    // --- Both ways -----------------------------------------------------------------------------

    [TestMethod]
    public async Task BothWaysTogetherGiveALineEach()
    {
        var windows = new StandInWindows();
        var notices = new PowerNotices();
        using ServiceProvider services = ServicesWith(notices);
        await using RunningService service = RunningService.Start(windows, notices);

        SendToService(services, 4);
        windows.CallAboutSleep(4);

        CollectionAssert.AreEqual(
            new[]
            {
                "Windows says the laptop is going to sleep (4, service message).",
                "Windows says the laptop is going to sleep (4, callback)."
            },
            service.Lines);
    }

    [TestMethod]
    public async Task AMessageBeforeTheRuntimeExistsOrAfterItIsGoneIsDropped()
    {
        var notices = new PowerNotices();
        using ServiceProvider services = ServicesWith(notices);

        SendToService(services, 4);
        await using RunningService service = RunningService.Start(new StandInWindows(), notices);
        SendToService(services, 18);
        _ = await service.EndAsync();
        SendToService(services, 7);

        CollectionAssert.AreEqual(
            new[] { "Windows says the laptop is awake again (18, service message)." },
            service.Lines);
    }

    /// <summary>An error that leaves either of the two ends the whole service.</summary>
    [TestMethod]
    public void AnErrorInAListenerNeverReachesWindows()
    {
        int failures = 0;
        var notices = new PowerNotices();
        notices.Attach(_ =>
        {
            failures++;
            throw new InvalidOperationException("injected");
        });
        using ServiceProvider services = ServicesWith(notices);
        var windows = new StandInWindows();
        using var callbacks = new PowerCallbacks(windows, notices);

        SendToService(services, 4);
        windows.CallAboutSleep(4);
        windows.CallAboutScreen(0);

        Assert.AreEqual(3, failures);
    }

    [TestMethod]
    public async Task NoNoticeTouchesTheFansOrTheState()
    {
        var windows = new StandInWindows();
        var notices = new PowerNotices();
        using ServiceProvider services = ServicesWith(notices);
        await using RunningService service = RunningService.Start(windows, notices);
        service.HoldFans();
        int calls = service.Hardware.Operations.Count;
        RuntimeState state = service.Runtime.State;

        foreach (uint message in new uint[] { 4, 18, 7 })
        {
            SendToService(services, (int)message);
            windows.CallAboutSleep(message);
        }

        foreach (uint screen in new uint[] { 0, 1, 2 })
        {
            windows.CallAboutScreen(screen);
        }

        Assert.AreEqual(9, service.Lines.Count);
        Assert.AreEqual(calls, service.Hardware.Operations.Count);
        Assert.AreEqual(state, service.Runtime.State);
        Assert.IsTrue(service.Hardware.ModeState.IsOwnedManual, "Fixed still holds the fans.");
    }

    /// <summary>
    /// The only test that asks the real Windows, and only on GitHub's machines: that it knows the
    /// four functions the way they are declared here. What it calls is only printed.
    /// </summary>
    [TestMethod]
    public void TheRealWindowsTakesBothRegistrations()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("Asks the real Windows, and does so only on GitHub.");
        }

        var lines = new List<string>();
        var notices = new PowerNotices();
        notices.Attach(line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        });
        var windows = new RecordingWindows();

        using (new PowerCallbacks(windows, notices))
        {
            Thread.Sleep(TimeSpan.FromSeconds(2));
        }

        Console.WriteLine($"Answers: {string.Join(", ", windows.Answers)}");
        lock (lines)
        {
            Console.WriteLine($"Lines: {string.Join(" ", lines)}");
        }

        CollectionAssert.AreEqual(new uint[] { 0, 0, 0, 0 }, windows.Answers);
    }

    /// <summary>What the host resolves when it is a real service, which a test is not.</summary>
    private static ServiceProvider ServicesWith(PowerNotices notices)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new StandInEnvironment());
        services.AddSingleton<IHostApplicationLifetime>(new StandInLifetime());
        services.Configure<WindowsServiceLifetimeOptions>(options =>
            options.ServiceName = RuntimeServiceIdentity.ServiceName);
        services.AddSingleton<IHostLifetime, WindowsServiceLifetime>();
        PowerHearingServiceLifetime.Register(services, notices);
        return services.BuildServiceProvider();
    }

    /// <summary>Calls what .NET calls when Windows sends the service a power message.</summary>
    private static void SendToService(IServiceProvider services, int message)
    {
        MethodInfo handler = typeof(ServiceBase).GetMethod(
            "OnPowerEvent",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        _ = handler.Invoke(
            services.GetRequiredService<IHostLifetime>(),
            [(PowerBroadcastStatus)message]);
    }

    /// <summary>The real serving code on a pipe of its own, with the hardware as a fake.</summary>
    private sealed class RunningService : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly List<string> _lines = [];
        private Task<int> _serving = Task.FromResult(RuntimeHostExitCode.Success);

        private RunningService(IRuntimeOwnershipGate gate)
        {
            var clock = new VirtualRuntimeClock();
            var telemetry = new FakeRuntimeTelemetry(clock);
            Runtime = new BladeRuntime(
                telemetry,
                telemetry,
                Hardware,
                gate,
                clock);
            Runtime.EventPublished += item =>
            {
                if (item is PowerNoticeEvent)
                {
                    _lines.Add(item.Message);
                }
            };
        }

        internal FakeRuntimeHardware Hardware { get; } = new();

        internal BladeRuntime Runtime { get; }

        internal List<string> Lines => _lines;

        /// <summary>Everything up to the first wait for a client is done when this returns.</summary>
        internal static RunningService Start(
            StandInWindows windows,
            PowerNotices? notices = null,
            IRuntimeOwnershipGate? gate = null)
        {
            var service = new RunningService(gate ?? new InProcessRuntimeOwnershipGate());
            service._serving = RuntimeWindowsHost.ServeAsync(
                service.Runtime,
                new RuntimeIpcDispatcher(service.Runtime),
                service._stop.Token,
                pipeName: $"BladeControl.Tests.{Guid.NewGuid():N}",
                notices: notices,
                power: windows);
            Assert.IsFalse(service._serving.IsCompleted, "The service has ended.");
            return service;
        }

        internal void HoldFans()
        {
            Assert.IsTrue(Runtime.ApplyFanProfile(
                FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000))).Succeeded);
            Assert.IsTrue(Hardware.ModeState.IsOwnedManual, "Fixed holds the fans.");
        }

        internal async Task<int> EndAsync()
        {
            Assert.IsFalse(_serving.IsCompleted, "The service ended by itself.");
            _stop.Cancel();
            return await _serving.WaitAsync(Patience);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _ = await _serving.WaitAsync(Patience);
            _stop.Dispose();
        }
    }

    /// <summary>Lets the end of the runtime fail.</summary>
    private sealed class FailingGate : IRuntimeOwnershipGate
    {
        private readonly InProcessRuntimeOwnershipGate _gate = new();

        public IRuntimeOwnershipLease? TryAcquire() => _gate.TryAcquire();

        public void Dispose()
        {
            _gate.Dispose();
            throw new InvalidOperationException("injected");
        }
    }

    /// <summary>
    /// Takes the registrations the way Windows does: a pointer to the function and to its
    /// context, which it calls until it is told to stop.
    /// </summary>
    private sealed class StandInWindows : IPowerRegistration
    {
        private const uint PowerSettingChange = 0x8013;

        private static readonly Guid ConsoleDisplayState =
            new("6fe69556-704a-47a0-8f24-c28d936fda47");

        private nint _sleep;
        private nint _screen;

        internal uint SleepAnswer { get; init; }

        internal uint ScreenAnswer { get; init; }

        internal uint UnregisterAnswer { get; init; }

        internal Exception? Failure { get; init; }

        internal uint? ScreenAtTheStart { get; init; }

        internal Action? OnUnregister { get; set; }

        internal List<string> Unregistered { get; } = [];

        public uint RegisterSleep(nint recipient, out nint handle)
        {
            handle = 1;
            return Take(recipient, SleepAnswer, ref _sleep);
        }

        public uint RegisterScreen(nint recipient, out nint handle)
        {
            handle = 2;
            uint answer = Take(recipient, ScreenAnswer, ref _screen);
            if (answer == 0 && ScreenAtTheStart is { } state)
            {
                CallAboutScreen(state);
            }

            return answer;
        }

        public uint UnregisterSleep(nint handle)
        {
            Assert.AreEqual((nint)1, handle);
            return Drop("sleep");
        }

        public uint UnregisterScreen(nint handle)
        {
            Assert.AreEqual((nint)2, handle);
            return Drop("screen");
        }

        internal void CallAboutSleep(uint message) => Call(_sleep, message, 0);

        internal void CallAboutScreen(uint state)
        {
            nint setting = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.StructureToPtr(ConsoleDisplayState, setting, fDeleteOld: false);
                Marshal.WriteInt32(setting, 16, sizeof(uint));
                Marshal.WriteInt32(setting, 20, (int)state);
                Call(_screen, PowerSettingChange, setting);
            }
            finally
            {
                Marshal.FreeHGlobal(setting);
            }
        }

        private static void Call(nint recipient, uint type, nint setting)
        {
            Assert.AreNotEqual((nint)0, recipient, "BladeControl has not asked to be called.");
            PowerCallbacks.NotifyCallback callback =
                Marshal.GetDelegateForFunctionPointer<PowerCallbacks.NotifyCallback>(
                    Marshal.ReadIntPtr(recipient));
            nint context = Marshal.ReadIntPtr(recipient, nint.Size);
            Assert.AreEqual(0u, callback(context, type, setting));
        }

        private uint Take(nint recipient, uint answer, ref nint kept)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            if (answer == 0)
            {
                kept = recipient;
            }

            return answer;
        }

        private uint Drop(string what)
        {
            Unregistered.Add(what);
            OnUnregister?.Invoke();
            return UnregisterAnswer;
        }
    }

    /// <summary>The real functions, with a note of what they answered.</summary>
    private sealed class RecordingWindows : IPowerRegistration
    {
        private readonly WindowsPowerRegistration _windows = new();

        internal List<uint> Answers { get; } = [];

        public uint RegisterSleep(nint recipient, out nint handle) =>
            Note(_windows.RegisterSleep(recipient, out handle));

        public uint UnregisterSleep(nint handle) => Note(_windows.UnregisterSleep(handle));

        public uint RegisterScreen(nint recipient, out nint handle) =>
            Note(_windows.RegisterScreen(recipient, out handle));

        public uint UnregisterScreen(nint handle) => Note(_windows.UnregisterScreen(handle));

        private uint Note(uint answer)
        {
            Answers.Add(answer);
            return answer;
        }
    }

    private sealed class StandInEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "Test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StandInLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
