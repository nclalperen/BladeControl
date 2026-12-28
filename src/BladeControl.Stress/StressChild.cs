using System.Diagnostics;
using System.Globalization;
using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>The process that the load lives in, from its first word to its last.</summary>
/// <remarks>
/// Without a valid order from its owner it makes no load. It ends when the test is over, when the
/// owner says so, and when the line to the owner closes.
/// </remarks>
public sealed class StressChild
{
    private static readonly StressLoadKind[] Parts = [StressLoadKind.Cpu, StressLoadKind.Gpu];

    private readonly IStressService _service;
    private readonly IMachineSignals _machine;
    private readonly IOneStressTest _oneTest;
    private readonly IStressLoads _loads;
    private readonly Action _endProcess;

    internal StressChild(
        IStressService service,
        IMachineSignals machine,
        IOneStressTest oneTest,
        IStressLoads loads,
        Action endProcess)
    {
        _service = service;
        _machine = machine;
        _oneTest = oneTest;
        _loads = loads;
        _endProcess = endProcess;
    }

    /// <summary>The guard's time. A test has its own, and so no machine is too slow for it.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Lets time pass between two looks of the guard.</summary>
    internal Action<TimeSpan> Wait { get; init; } = Thread.Sleep;

    /// <summary>The last line is short, and the owner reads all the time.</summary>
    internal TimeSpan LastWordWithin { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <inheritdoc cref="OwnerLine.EndsWithin"/>
    internal TimeSpan EndsWithin { get; init; } = OwnerLine.EndsWithin;

    /// <summary>
    /// Runs the child in this process, on its standard input and output, until its end.
    /// </summary>
    /// <param name="client">The way to the service.</param>
    public static void RunInThisProcess(IRuntimeIpcClient client)
    {
        var graphics = new GraphicsJoin();
        using WindowsMachineSignals machine =
            WindowsMachineSignals.Start(GraphicsJoin.IsOff(graphics.Rescue));
        var child = new StressChild(
            new StressService(client, TimeProvider.System),
            machine,
            new OneStressTest(),
            new StressLoads(graphics),
            EndThisProcess);
        child.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());
    }

    /// <summary>Without any clearing up, which could hang like the load that did not stop.</summary>
    internal static void EndThisProcess()
    {
        using Process self = Process.GetCurrentProcess();
        self.Kill();
    }

    internal void Run(Stream input, Stream output)
    {
        using var owner = new OwnerLine(input, output, _endProcess, EndsWithin);
        var never = new Dictionary<StressLoadKind, StressRefused>();
        foreach (StressLoadKind part in Parts)
        {
            if (_loads.WhyNever(part) is { } whyNever)
            {
                never.Add(part, whyNever);
            }
        }

        owner.Say(StressLines.Hello(new StressHello(
            StressVersion.Own,
            [.. never.Select(item => new StressNever(item.Key, item.Value.Reason))])));

        if (owner.WaitForOrder() is not { } order)
        {
            if (StressRules.JudgeOwner(owner.Read(), TimeSpan.Zero) is { } reason)
            {
                var end = new StressEnded(
                    reason, TimeSpan.Zero, 0, null, null, null, LoadGone: true);
                owner.Finish(StressLines.Ended(end), LastWordWithin);
            }

            return;
        }

        StressRequest request = order.Request;

        // Before everything else, and for a dry run too: there is no such test in this version.
        if (request.IncludesGpu &&
            never.TryGetValue(StressLoadKind.Gpu, out StressRefused? off) &&
            off.Reason == StressRefusal.GraphicsLoadOff)
        {
            owner.Finish(StressLines.Refused(off), LastWordWithin);
            return;
        }

        foreach (StressLoadKind part in Parts)
        {
            // A dry run opens no graphics card and puts no load on it, so nothing about the card
            // speaks against it. Before the hello the cards may have been listed, and the owner has
            // heard there what would speak against a real test.
            bool isAskedFor = part == StressLoadKind.Cpu
                ? request.IncludesCpu
                : request.IncludesGpu && !order.DryRun;
            if (isAskedFor && never.TryGetValue(part, out StressRefused? refused))
            {
                owner.Finish(StressLines.Refused(refused), LastWordWithin);
                return;
            }
        }

        RunTest(owner, request, order.DryRun);
    }

    private void RunTest(OwnerLine owner, StressRequest request, bool dryRun)
    {
        var service = new MeasuredService(_service);
        var process = new ThisProcess(end =>
        {
            owner.Finish(StressLines.Ended(service.AddTo(end)), LastWordWithin);
            _endProcess();
        });
        var guard = new StressGuard(new StressSurroundings(
            service,
            owner,
            dryRun ? new WithoutTheRescue(_machine) : _machine,
            _oneTest,
            process,
            Clock,
            Wait)
        {
            GpuThermometer = request.IncludesGpu && !dryRun ? _loads.CreateGpuThermometer() : null
        });
        StressResult result = guard.Run(
            request,
            request.IncludesCpu ? _loads.Create(StressLoadKind.Cpu, dryRun) : null,
            request.IncludesGpu ? _loads.Create(StressLoadKind.Gpu, dryRun) : null);
        owner.Finish(
            result.Refused is { } refused
                ? StressLines.Refused(refused)
                : StressLines.Ended(service.AddTo(result.Ended!)),
            LastWordWithin);
    }

    private sealed class ThisProcess(Action<StressEnded> end) : IStressProcess
    {
        public void EndNow(StressEnded ended) => end(ended);
    }

    /// <summary>
    /// For a dry run only: without load no graphics card can hang, so its rescue is not needed.
    /// </summary>
    private sealed class WithoutTheRescue(IMachineSignals machine) : IMachineSignals
    {
        public MachineSignals Read() => machine.Read() with { GraphicsRescueOff = false };
    }

    /// <summary>
    /// Remembers the slowest reading, a number that a trial on the laptop is after.
    /// </summary>
    private sealed class MeasuredService(IStressService service) : IStressService
    {
        private long _slowest;

        public async Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken)
        {
            ServiceAnswer answer = await service.AskAsync(cancellationToken).ConfigureAwait(false);

            // One question at a time, so nobody else writes meanwhile.
            long took = answer.Reading?.Took.Ticks ?? 0;
            if (took > Interlocked.Read(ref _slowest))
            {
                _ = Interlocked.Exchange(ref _slowest, took);
            }

            return answer;
        }

        public Task<PerformanceInForce?> LookAtPerformanceAsync(
            CancellationToken cancellationToken) =>
            service.LookAtPerformanceAsync(cancellationToken);

        public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken) =>
            service.AskGpuLimitsAsync(cancellationToken);

        internal StressEnded AddTo(StressEnded end)
        {
            long ticks = Interlocked.Read(ref _slowest);
            if (ticks == 0)
            {
                return end;
            }

            string slowest = string.Create(
                CultureInfo.InvariantCulture,
                $"Slowest temperature reading: {TimeSpan.FromTicks(ticks).TotalSeconds:0.00} s.");
            return end with { Detail = end.Detail is null ? slowest : $"{slowest} {end.Detail}" };
        }
    }
}
