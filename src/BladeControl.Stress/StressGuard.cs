namespace BladeControl.Stress;

/// <summary>Starts a test, watches it and ends it. Lives in the same process as the load.</summary>
/// <remarks>
/// <para>The guard looks at everything twenty times a second, on the thread that calls
/// <see cref="Run"/>, and renews the load's permission each time its judgement is good. It never
/// waits for the service or the owner: an answer that takes long changes nothing until the rules
/// say that it takes too long.</para>
/// <para>If the guard itself hangs, nobody renews the permission, and the load is at 0 after one
/// second.</para>
/// </remarks>
public sealed class StressGuard
{
    internal static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(50);

    /// <summary>So often the owner hears how the test stands, also when nothing changes.</summary>
    internal static readonly TimeSpan LongestQuiet = TimeSpan.FromSeconds(1);

    /// <summary>For so long a load may need to be gone. Then its process ends.</summary>
    internal static readonly TimeSpan GoneWithin = TimeSpan.FromSeconds(1);

    private readonly StressSurroundings _around;

    public StressGuard(StressSurroundings surroundings)
    {
        _around = surroundings;
    }

    /// <summary>Runs one test from the order to its end, and returns when the load is gone.</summary>
    /// <remarks>The loads belong to the guard from here on. It disposes them.</remarks>
    /// <param name="request">What was asked for.</param>
    /// <param name="cpu">The load on the processor, or null when none was asked for.</param>
    /// <param name="gpu">The load on the graphics card, or null when none was asked for.</param>
    public StressResult Run(StressRequest request, IStressLoad? cpu, IStressLoad? gpu)
    {
        if (request.IncludesCpu != cpu is not null || request.IncludesGpu != gpu is not null)
        {
            throw new ArgumentException("The loads are not those of the request.", nameof(request));
        }

        return new Test(_around, request, cpu, gpu).Run();
    }

    /// <summary>One test. All its times count from the order.</summary>
    private sealed class Test
    {
        private readonly StressSurroundings _around;
        private readonly StressRequest _request;
        private readonly IStressLoad? _cpu;
        private readonly IStressLoad? _gpu;
        private readonly IStressLoad[] _loads;
        private readonly WorkWatch[] _work;
        private readonly long _orderedAt;
        private readonly ServiceWatch _watch = new();
        private StressRules? _rules;
        private long _beats;
        private TimeSpan _lastBeatAt;
        private TimeSpan _lastLookAt;
        private StressState? _said;
        private TimeSpan _saidAt;

        internal Test(
            StressSurroundings around,
            StressRequest request,
            IStressLoad? cpu,
            IStressLoad? gpu)
        {
            _around = around;
            _request = request;
            _cpu = cpu;
            _gpu = gpu;
            _loads = [.. new[] { cpu, gpu }.OfType<IStressLoad>()];
            _work = [.. _loads.Select(_ => new WorkWatch())];
            _orderedAt = around.Clock.GetTimestamp();
        }

        private TimeSpan Now => _around.Clock.GetElapsedTime(_orderedAt);

        private double? GpuOwnReading => _around.GpuThermometer?.Celsius;

        internal StressResult Run()
        {
            using IDisposable? turn = _around.OneTest.TryTake();
            if (turn is null)
            {
                DisposeLoads();
                return Refused(new StressRefused(StressRefusal.AlreadyRunning));
            }

            using var questions = new ServiceQuestions(_around.Service);
            StressEndReason reason;
            string? detail = null;
            bool endsByItself = false;
            try
            {
                StressResult? early = Check(questions);
                if (early is not null)
                {
                    DisposeLoads();
                    return early;
                }

                (reason, detail) = Watch(questions);

                // The deadline or the end of the permission. Neither needs an order to stop.
                endsByItself = reason is StressEndReason.TimeOver or StressEndReason.GuardLate;
            }
            catch (LoadFailedException exception)
            {
                (reason, detail) = (StressEndReason.LoadFault, exception.Message);
            }
            catch (Exception exception)
            {
                // Whatever it was, the guard can no longer watch.
                (reason, detail) = (StressEndReason.GuardLate, exception.Message);
            }

            return new StressResult(null, Stop(reason, detail, endsByItself));
        }

        /// <summary>
        /// Everything before the load. Returns null when the test may start.
        /// </summary>
        private StressResult? Check(ServiceQuestions questions)
        {
            if (RefuseByTheMachine(_around.Machine.Read()) is { } atOnce)
            {
                return Refused(atOnce);
            }

            if (_cpu is not null && OfLoad(_cpu, load => load.WhyNotPossible()) is { } whyNotCpu)
            {
                return Refused(new StressRefused(StressRefusal.NoSuitableProcessor, whyNotCpu));
            }

            if (_gpu is not null && OfLoad(_gpu, load => load.WhyNotPossible()) is { } whyNotGpu)
            {
                return Refused(new StressRefused(StressRefusal.NoSuitableGraphicsCard, whyNotGpu));
            }

            // Now and not at the order: looking for a graphics card may take a moment.
            TimeSpan began = Now;
            _lastLookAt = began;
            _lastBeatAt = began;
            var check = new StartCheck(_request, _watch, began);
            while (true)
            {
                TimeSpan now = Now;
                if (now - _lastLookAt > StressRules.LongestStandstill)
                {
                    return Refused(new StressRefused(StressRefusal.Sleep));
                }

                _lastLookAt = now;
                if (JudgeOwner(now) is { } reason)
                {
                    return new StressResult(null, EndWithoutLoad(reason));
                }

                if (RefuseByTheMachine(_around.Machine.Read()) is { } refusal)
                {
                    return Refused(refusal);
                }

                bool hadTheMode = _watch.Performance is not null;
                _ = TakeWhatHasCome(questions, now);
                if (hadTheMode && _watch.Performance is null)
                {
                    // Something was changed through BladeControl meanwhile.
                    questions.ForgetGpuLimits();
                }

                bool waitsForLimits = NeedsGpuLimits && !questions.LimitsAreAnswered;
                double? own = GpuOwnReading;
                if (check.Refuse(now, own, questions.GpuLimits, waitsForLimits) is { } no)
                {
                    return Refused(no with { Detail = no.Detail ?? questions.LastError });
                }

                if (check.IsReady(own, questions.GpuLimits, waitsForLimits))
                {
                    return null;
                }

                questions.AskNext(
                    now,
                    waitsForLimits,
                    needsTheMode: _watch.Last is not null && _watch.Performance is null,
                    newReadingTook: null,
                    mayForceALook: false);
                _around.Wait(BetweenLooks);
            }
        }

        /// <summary>Takes in the answers and says whether they brought a new reading.</summary>
        private bool TakeWhatHasCome(ServiceQuestions questions, TimeSpan now)
        {
            (ServiceAnswer? answer, PerformanceInForce? performance) = questions.Collect(now);
            if (performance is not null)
            {
                _watch.TakePerformance(performance);
            }

            return answer is not null && _watch.Take(answer, now);
        }

        /// <summary>
        /// The status has the limits of the graphics card only while Dynamic or Fixed runs.
        /// </summary>
        private bool NeedsGpuLimits =>
            _watch.Cooling == CoolingKind.Firmware && _watch.Last!.Status.GpuLimits is null;

        /// <summary>Starts the load and stays with it until something speaks against it.</summary>
        private (StressEndReason Reason, string? Detail) Watch(ServiceQuestions questions)
        {
            _rules = new StressRules(_request, _watch, questions.GpuLimits);
            if (Now >= _request.Duration)
            {
                return (StressEndReason.TimeOver, null);
            }

            foreach (IStressLoad load in _loads)
            {
                _ = OfLoad(load, item =>
                {
                    item.Start(_request.Duration - Now);
                    return true;
                });
            }

            TimeSpan allowedAt = Now;
            while (true)
            {
                // Everything is judged by the time at which the look began.
                TimeSpan now = Now;
                (StressEndReason Reason, string? Detail)? end = Look(questions, now, allowedAt);

                // Once more, right before the new permission: the look itself may have hung, or the
                // laptop slept in it, and then its judgement is an old one. What the look itself
                // found came first and stays the reason.
                if (end is null && StressRules.JudgeStandstill(Now - allowedAt) is { } standstill)
                {
                    end = (standstill, null);
                }

                if (end is not null)
                {
                    return end.Value;
                }

                allowedAt = now;
                Allow(_cpu, _rules.CpuStrength);
                Allow(_gpu, _rules.GpuStrength);
                Say(_rules.Phase, now);
                _around.Wait(BetweenLooks);
            }
        }

        private (StressEndReason Reason, string? Detail)? Look(
            ServiceQuestions questions,
            TimeSpan now,
            TimeSpan allowedAt)
        {
            // Before anything that came in meanwhile: after a sleep the rest is only its result.
            if (StressRules.JudgeStandstill(now - allowedAt) is { } standstill)
            {
                return (standstill, null);
            }

            if ((JudgeOwner(now) ?? StressRules.JudgeMachine(_around.Machine.Read())) is { } signal)
            {
                return (signal, null);
            }

            for (int index = 0; index < _loads.Length; index++)
            {
                StressLoadReport report = OfLoad(_loads[index], load => load.Report);
                int strength = (_loads[index] == _cpu ? _rules!.CpuStrength : _rules!.GpuStrength) ?? 0;
                if (report.Fault is not null)
                {
                    return (StressEndReason.LoadFault, report.Fault);
                }

                if (_work[index].StandsStill(report.WorkDone, strength, now))
                {
                    return (StressEndReason.LoadFault, "The load does nothing.");
                }
            }

            double? own = GpuOwnReading;
            bool isNew = TakeWhatHasCome(questions, now);
            if (isNew)
            {
                _rules!.Regulate(now, own);
            }

            if (_rules!.JudgeService(now, own) is { } service)
            {
                return (
                    service,
                    service == StressEndReason.NoContact ? questions.LastError : null);
            }

            if (StressRules.JudgeLooks(questions.FailedLooks) is { } unknownMode)
            {
                return (unknownMode, questions.LastError);
            }

            if (now >= _request.Duration)
            {
                return (StressEndReason.TimeOver, null);
            }

            questions.AskNext(
                now,
                needsGpuLimits: false,
                needsTheMode: false,
                newReadingTook: isNew ? _watch.ReadingTook : null,
                mayForceALook: _watch.Cooling == CoolingKind.Firmware);
            return null;
        }

        private StressEndReason? JudgeOwner(TimeSpan now)
        {
            OwnerSignals owner = _around.Owner.Read();
            if (owner.Beats != _beats)
            {
                _beats = owner.Beats;
                _lastBeatAt = now;
            }

            return StressRules.JudgeOwner(owner, now - _lastBeatAt);
        }

        private StressRefused? RefuseByTheMachine(MachineSignals machine) => machine switch
        {
            { Sleeps: true } => new StressRefused(StressRefusal.Sleep),
            { Locked: true } or { SigningOut: true } => new StressRefused(StressRefusal.Locked),
            { OnBattery: true } => new StressRefused(StressRefusal.OnBattery),
            { GraphicsRescueOff: not false } when _request.IncludesGpu =>
                new StressRefused(StressRefusal.GraphicsRescueOff),
            _ => null
        };

        /// <summary>
        /// Ends the load, and this process when the load does not end. Nothing here may throw.
        /// </summary>
        /// <param name="reason">What ended the test. It stays the reason, also when the load does
        /// not confirm its end.</param>
        /// <param name="detail">More about it, or null.</param>
        /// <param name="endsByItself">
        /// Whether the load should have ended without an order, and nothing else ended the test.
        /// Only then is a load that goes on the reason itself.
        /// </param>
        private StressEnded Stop(StressEndReason reason, string? detail, bool endsByItself)
        {
            // The order to stop comes before every word about it.
            foreach (IStressLoad load in _loads)
            {
                _ = Try(() => load.RequestStop());
            }

            TimeSpan orderedAt = Now;
            _ = Try(() => Say(StressPhase.Stopping, orderedAt));
            bool gone = true;
            foreach (IStressLoad load in _loads)
            {
                TimeSpan left = GoneWithin - (Now - orderedAt);
                bool thisOneIsGone = false;
                _ = Try(() => thisOneIsGone =
                    load.WaitUntilGone(left > TimeSpan.Zero ? left : TimeSpan.Zero));
                gone &= thisOneIsGone;
            }

            if (gone)
            {
                DisposeLoads();
                return Describe(reason, loadGone: true, detail);
            }

            // Not disposed: something of it still works.
            StressEnded stuck = Describe(
                endsByItself ? StressEndReason.LoadStuck : reason,
                loadGone: false,
                detail ?? (endsByItself ? $"After {reason}." : null));
            _around.Process.EndNow(stuck);
            return stuck;
        }

        private StressEnded EndWithoutLoad(StressEndReason reason) =>
            Describe(reason, loadGone: true, detail: null);

        private StressEnded Describe(StressEndReason reason, bool loadGone, string? detail) => new(
            reason,
            Now,
            _rules?.HighestStrength ?? 0,
            _rules?.CpuHighest,
            _rules?.GpuHighest,
            _rules?.LimitReached,
            loadGone,
            detail);

        private void Say(StressPhase phase, TimeSpan now)
        {
            if (_rules is null)
            {
                return;
            }

            bool stops = phase == StressPhase.Stopping;
            var state = new StressState(
                phase,
                stops ? 0 : _rules.Strength,
                stops && _cpu is not null ? 0 : _rules.CpuStrength,
                stops && _gpu is not null ? 0 : _rules.GpuStrength,
                _request.Strength,
                (int)Math.Ceiling(Math.Max(0, (_request.Duration - now).TotalSeconds)),
                phase == StressPhase.HeldBack ? _rules.HeldBackBy : null,
                _watch.CpuCelsius,
                _watch.GpuCelsius);

            // The seconds alone are no change: they come with the next word at the latest.
            bool isNew = _said is null || state != _said with { SecondsLeft = state.SecondsLeft };
            if (isNew || now - _saidAt >= LongestQuiet)
            {
                _said = state;
                _saidAt = now;
                _around.Owner.Say(state);
            }
        }

        private static void Allow(IStressLoad? load, int? strength)
        {
            if (load is not null)
            {
                _ = OfLoad(load, item =>
                {
                    item.Allow(strength ?? 0);
                    return true;
                });
            }
        }

        private void DisposeLoads()
        {
            foreach (IStressLoad load in _loads)
            {
                _ = Try(load.Dispose);
            }
        }

        private static StressResult Refused(StressRefused refused) => new(refused, null);

        /// <summary>Asks a load, and tells its failure from one of the guard.</summary>
        private static T OfLoad<T>(IStressLoad load, Func<IStressLoad, T> question)
        {
            try
            {
                return question(load);
            }
            catch (Exception exception)
            {
                throw new LoadFailedException(exception);
            }
        }

        private static bool Try(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private sealed class LoadFailedException(Exception cause) : Exception(cause.Message, cause);
}

/// <summary>Notices a load that is allowed and does nothing.</summary>
internal sealed class WorkWatch
{
    /// <summary>
    /// Long, because other programs come before the load: its threads have the lowest priority,
    /// and Windows gives such a thread a turn after about four seconds at the latest.
    /// </summary>
    internal static readonly TimeSpan LongestWithoutWork = TimeSpan.FromSeconds(6);

    private long _workDone;
    private TimeSpan? _since;

    /// <param name="workDone">What the load has done so far.</param>
    /// <param name="strength">What it is allowed at the moment.</param>
    internal bool StandsStill(long workDone, int strength, TimeSpan now)
    {
        if (strength == 0 || workDone != _workDone || _since is null)
        {
            _workDone = workDone;
            _since = now;
        }

        return now - _since >= LongestWithoutWork;
    }
}
