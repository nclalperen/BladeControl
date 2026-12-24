using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A question that comes while a control cycle runs gets its turn right after that cycle, also
/// when the loop is behind its schedule and goes from one cycle straight into the next.
/// </summary>
/// <remarks>
/// Each question has a thread of its own, and the cycle goes on only once that thread is known to
/// wait. So the order in which the two ask for the next turn is certain, and what is tested is
/// who gets it.
/// </remarks>
[TestClass]
public sealed class FairTurnTests
{
    private const int Cycles = 20;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [TestMethod]
    public async Task AQuestionGetsItsTurnAfterTheRunningCycle()
    {
        await using Rig rig = new();
        await rig.AssertEachQuestionGetsTheNextTurn(
            _ => Rig.CycleOf(rig.Runtime.GetTelemetrySample()));
    }

    [TestMethod]
    [DataRow(false, DisplayName = "A status")]
    [DataRow(true, DisplayName = "A change of mode")]
    public async Task AStatusAndAChangeGetTheirTurnToo(bool change)
    {
        await using Rig rig = new();
        await rig.AssertEachQuestionGetsTheNextTurn(change
            ? rig.ChangeMode
            : _ => Rig.CycleOf(rig.Runtime.GetStatus().LatestAuthoritativeTelemetry!));
    }

    /// <summary>Taking turns works both ways: the loop is not kept out either.</summary>
    [TestMethod]
    public async Task QuestionsWithoutAPauseDoNotHoldTheLoopUp()
    {
        await using Rig rig = new();
        bool enough = false;
        Exception? failure = null;
        var asks = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref enough))
                {
                    _ = rig.Runtime.GetTelemetrySample();
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            IsBackground = true
        };
        int cyclesWithAQuestion = 0;
        rig.DuringCycle = _ =>
        {
            if (WaitsForItsTurn(asks))
            {
                cyclesWithAQuestion++;
            }
        };
        asks.Start();
        try
        {
            await rig.RunBehind();
        }
        finally
        {
            Volatile.Write(ref enough, true);
        }

        Assert.IsTrue(asks.Join(Limit), "The questions end.");
        Assert.IsNull(failure, failure?.ToString());
        Assert.AreEqual(Cycles, cyclesWithAQuestion, "A question waited in every cycle.");
    }

    /// <summary>Waits until this thread stands at the gate that the running cycle holds.</summary>
    private static bool WaitsForItsTurn(Thread thread) => SpinWait.SpinUntil(
        () => thread.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
        Limit);

    /// <summary>A running session whose every cycle takes longer than the period.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private const double TemperatureBeforeTheFirstCycle = 40;

        /// <summary>
        /// Too long to ever catch up, and too short to fall two seconds behind in these cycles,
        /// which is when the loop would drop deadlines and wait again.
        /// </summary>
        private static readonly TimeSpan ReadingTakes = TimeSpan.FromMilliseconds(590);

        private readonly VirtualRuntimeClock _clock = new();
        private readonly StatefulPerformanceTransport _transport = new(
            RazerPerformanceMode.Balanced,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);
        private readonly FakeRuntimeTelemetry _telemetry;
        private readonly ThreadLocal<int> _lastExchangeAfterCycle = new();
        private int _cycle;
        private int _looks;

        internal Rig()
        {
            _telemetry = new FakeRuntimeTelemetry(_clock)
            {
                GpuThermalLimits = FakeRuntimeTelemetry.BalancedGpuLimits,
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                FixedCpuTemperature = TemperatureBeforeTheFirstCycle,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                _telemetry,
                _telemetry,
                new RazerRuntimeHardwareController(new RazerClient(_transport)),
                new SharedTestOwnershipGate(),
                _clock,
                watchdogInterval: TimeSpan.FromHours(1));
            Runtime.StartThermalControl();
            _looks = _telemetry.QualificationReads;
            _telemetry.DuringRead = _ => OnReading();
            _transport.AfterRequest = _ => _lastExchangeAfterCycle.Value = _cycle;
        }

        internal BladeRuntime Runtime { get; }

        /// <summary>Runs in every cycle, while it reads the sensors.</summary>
        internal Action<int>? DuringCycle { get; set; }

        /// <summary>Every cycle reads another temperature, so a reading names its cycle.</summary>
        internal static int CycleOf(ThermalTelemetrySample sample) =>
            (int)(sample.CpuPackageTemperatureCelsius.Value!.Value -
                TemperatureBeforeTheFirstCycle);

        /// <summary>Changes the mode, and says after which cycle that was done.</summary>
        internal int ChangeMode(int number)
        {
            PerformanceApplyResult result = Runtime.ApplyPerformanceProfile(
                number % 2 == 0 ? PerformanceProfile.Balanced : PerformanceProfile.Silent);
            return result.Succeeded
                ? _lastExchangeAfterCycle.Value
                : throw new InvalidOperationException($"The change: {result.Outcome}.");
        }

        /// <param name="ask">
        /// Asks once, given the number of the question, and says after which cycle it was answered.
        /// </param>
        internal async Task AssertEachQuestionGetsTheNextTurn(Func<int, int> ask)
        {
            // Once before, so that a later question waits for nothing but its turn.
            Assert.AreEqual(0, ask(0));

            var answeredAfter = new int[Cycles + 1];
            var failures = new Exception?[Cycles + 1];
            var questions = new List<Thread>();
            int waited = 0;
            DuringCycle = cycle =>
            {
                // Whoever asked before is answered and gone, or still waits.
                if (questions.LastOrDefault() is { } before)
                {
                    _ = SpinWait.SpinUntil(
                        () => !before.IsAlive ||
                            before.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                        Limit);
                }

                var question = new Thread(() =>
                {
                    try
                    {
                        answeredAfter[cycle] = ask(cycle);
                    }
                    catch (Exception exception)
                    {
                        failures[cycle] = exception;
                    }
                })
                {
                    IsBackground = true
                };
                questions.Add(question);
                question.Start();
                if (WaitsForItsTurn(question))
                {
                    waited++;
                }
            };
            await RunBehind();

            foreach (Thread question in questions)
            {
                Assert.IsTrue(question.Join(Limit), "Every question is answered.");
            }

            Assert.AreEqual(Cycles, waited, "Every question waited during its cycle.");
            Assert.IsNull(
                failures.FirstOrDefault(failure => failure is not null),
                string.Join(Environment.NewLine, failures.Where(failure => failure is not null)));
            string[] late = Enumerable.Range(1, Cycles)
                .Where(cycle => answeredAfter[cycle] != cycle)
                .Select(cycle => $"{cycle} after {answeredAfter[cycle]}")
                .ToArray();
            Assert.AreEqual(
                0,
                late.Length,
                $"Asked during a cycle, answered after a later one: {string.Join(", ", late)}.");
        }

        /// <summary>Runs all cycles back to back, as a loop does that is behind.</summary>
        internal async Task RunBehind()
        {
            await Task.Run(() => Runtime.RunScheduledAsync(
                CancellationToken.None,
                maximumCycles: Cycles).AsTask()).WaitAsync(Limit * 2);

            Assert.AreEqual(RuntimeState.Running, Runtime.State);
            Assert.AreEqual(Cycles, _cycle, "Every cycle read the sensors once.");
            Assert.AreEqual(0, _clock.Delays.Count, "The loop was behind all the time.");
        }

        public async ValueTask DisposeAsync()
        {
            _telemetry.DuringRead = null;
            _transport.AfterRequest = null;
            await Runtime.DisposeAsync();
        }

        private void OnReading()
        {
            if (_telemetry.QualificationReads != _looks)
            {
                // A look at the limits, which belongs to a change of mode.
                _looks = _telemetry.QualificationReads;
                _telemetry.WorkDuration = TimeSpan.Zero;
                return;
            }

            _telemetry.WorkDuration = ReadingTakes;
            _telemetry.FixedCpuTemperature = TemperatureBeforeTheFirstCycle + ++_cycle;
            DuringCycle?.Invoke(_cycle);
        }
    }
}
