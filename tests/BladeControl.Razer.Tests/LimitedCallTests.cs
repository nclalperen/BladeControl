using BladeControl.Razer;

namespace BladeControl.Razer.Tests;

/// <summary>
/// A call that may never return is waited for only so long. The clock is a pretend one, and it moves
/// only while a call that is known to hang is waited for.
/// </summary>
[TestClass]
public sealed class LimitedCallTests
{
    private const int LongestTest = 60_000;
    private static readonly TimeSpan TwoSeconds = TimeSpan.FromSeconds(2);

    [TestMethod]
    [Timeout(LongestTest)]
    public void AnAnswerComesBackFromAThreadOfItsOwn()
    {
        var calls = new LimitedCall();
        int here = Environment.CurrentManagedThreadId;

        (int thread, bool isBackground) = calls.Run(
            "test call",
            () => (Environment.CurrentManagedThreadId, Thread.CurrentThread.IsBackground),
            new CallLimit(TwoSeconds));

        Assert.AreNotEqual(here, thread);
        Assert.IsTrue(isBackground, "It must not keep the process alive.");
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public void AnErrorOfTheCallComesBackAsItIsAndTheNextCallWorks()
    {
        var calls = new LimitedCall();

        EntryPointNotFoundException thrown = Assert.ThrowsException<EntryPointNotFoundException>(
            () => calls.Run<int>(
                "test call",
                () => throw new EntryPointNotFoundException("injected"),
                new CallLimit(TwoSeconds)));

        Assert.AreEqual("injected", thrown.Message);
        Assert.AreEqual(7, calls.Run("test call", () => 7, new CallLimit(TwoSeconds)));
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ACallThatNeverComesBackIsGivenUpAfterItsLimit()
    {
        using var rig = new Rig();

        CallNotBackException failure = await rig.Fails(new CallLimit(TwoSeconds));

        Assert.AreEqual("The test call did not come back within 2 seconds.", failure.Message);
        Assert.IsTrue(failure.WasStarted);
        Assert.AreEqual(TwoSeconds, rig.Time.Now);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task WhileACallIsOutANewOneIsRefusedAfterASecondAndNotStarted()
    {
        using var rig = new Rig();
        _ = await rig.Fails(new CallLimit(TwoSeconds));
        int started = 0;
        var limit = new CallLimit(TwoSeconds);

        CallNotBackException refused = Assert.ThrowsException<CallNotBackException>(
            () => rig.Calls.Run("next call", () => ++started, limit));

        Assert.AreEqual(
            "The next call was not started: the test call before it has not come back.",
            refused.Message);
        Assert.IsFalse(refused.WasStarted);
        Assert.AreEqual(0, started);
        Assert.AreEqual(TimeSpan.FromSeconds(3), rig.Time.Now);
        Assert.AreEqual(TimeSpan.FromSeconds(1), limit.Left, "The waiting counts.");
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ANewCallWaitsForAnOlderOneAndStartsWithWhatIsLeft()
    {
        using var rig = new Rig();
        rig.Time.ComesBackAt = TimeSpan.FromSeconds(2.5);
        _ = await rig.Fails(new CallLimit(TwoSeconds));
        var limit = new CallLimit(TwoSeconds);
        bool oldOneIsBack = false;

        int answer = rig.Calls.Run(
            "next call",
            () =>
            {
                oldOneIsBack = rig.HasAnswered;
                return 8;
            },
            limit);

        Assert.AreEqual(8, answer);
        Assert.IsTrue(oldOneIsBack, "Never both at once.");
        Assert.AreEqual(TimeSpan.FromSeconds(2.5), rig.Time.Now);
        Assert.AreEqual(TimeSpan.FromSeconds(1.5), limit.Left);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task WithLessThanASecondLeftANewCallWaitsOnlyThatLong()
    {
        using var rig = new Rig();
        _ = await rig.Fails(new CallLimit(TwoSeconds));

        CallNotBackException refused = Assert.ThrowsException<CallNotBackException>(
            () => rig.Calls.Run("next call", () => 1, new CallLimit(TimeSpan.FromSeconds(0.4))));

        Assert.IsFalse(refused.WasStarted);
        Assert.AreEqual(TimeSpan.FromSeconds(2.4), rig.Time.Now);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ACallThatHasNoTimeForAnOlderOneIsRefusedAtOnce()
    {
        using var rig = new Rig();
        _ = await rig.Fails(new CallLimit(TwoSeconds));

        CallNotBackException refused = Assert.ThrowsException<CallNotBackException>(
            () => rig.Calls.Run(
                "next call",
                () => 1,
                new CallLimit(TwoSeconds),
                waitsForAnOlderCall: false));

        Assert.IsFalse(refused.WasStarted);
        Assert.AreEqual(TwoSeconds, rig.Time.Now);
    }

    /// <summary>
    /// With the real clock and the real waiting. The call can only come back once this test lets it,
    /// so a slow computer makes the test longer and never wrong.
    /// </summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task TheRealWaitingGivesUpToo()
    {
        var calls = new LimitedCall();

        // Not disposed, because the call can still be using it at the end.
        var letGo = new ManualResetEvent(false);
        try
        {
            CallNotBackException failure =
                await Assert.ThrowsExceptionAsync<CallNotBackException>(() => Task.Run(() =>
                    calls.Run(
                        "test call",
                        () => letGo.WaitOne(LongestTest),
                        new CallLimit(TimeSpan.FromSeconds(0.3))))
                    .WaitAsync(TimeSpan.FromSeconds(30)));

            Assert.AreEqual("The test call did not come back within 0.3 seconds.", failure.Message);
            Assert.IsTrue(failure.WasStarted);
        }
        finally
        {
            _ = letGo.Set();
        }
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ALateAnswerIsThrownAwayAndThenCallsWorkAgain()
    {
        using var rig = new Rig();
        int late = 0;
        using var closed = new ManualResetEvent(false);
        _ = await rig.Fails(
            new CallLimit(TwoSeconds),
            answer =>
            {
                late = answer;
                _ = closed.Set();
            });

        rig.Time.ComeBack();

        Assert.IsTrue(closed.WaitOne(TimeSpan.FromSeconds(30)));
        Assert.AreEqual(Rig.Answer, late, "It is only handed on to be closed.");
        Assert.AreEqual(8, await rig.RunOnceTheOldOneIsBack(() => 8));
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task AnAnswerAfterAlmostTheWholeLimitCounts()
    {
        using var rig = new Rig();
        rig.Time.ComesBackAt = TimeSpan.FromSeconds(1.9);
        var limit = new CallLimit(TwoSeconds);

        Assert.AreEqual(Rig.Answer, await rig.Run(limit));

        Assert.AreEqual(TimeSpan.FromSeconds(0.1), limit.Left);
    }

    /// <summary>
    /// The laptop sleeps for eight hours in the middle of the call. Then the call has as much time
    /// left as before, whether it comes back or not.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(true, DisplayName = "it comes back")]
    [DataRow(false, DisplayName = "it never comes back")]
    public async Task ASleepInTheMiddleOfACallUsesUpNoLimit(bool comesBack)
    {
        using var rig = new Rig();
        TimeSpan sleep = TimeSpan.FromHours(8);
        rig.Time.SleepsAt = TimeSpan.FromSeconds(1);
        rig.Time.Sleep = sleep;
        if (comesBack)
        {
            rig.Time.ComesBackAt = sleep + TimeSpan.FromSeconds(1.9);
            Assert.AreEqual(Rig.Answer, await rig.Run(new CallLimit(TwoSeconds)));
        }
        else
        {
            _ = await rig.Fails(new CallLimit(TwoSeconds));
            Assert.AreEqual(sleep + TwoSeconds, rig.Time.Now);
        }
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task CallsThatShareALimitHaveItTogether()
    {
        using var rig = new Rig();
        var limit = new CallLimit(TwoSeconds);
        rig.Time.ComesBackAt = TimeSpan.FromSeconds(1.5);
        _ = await rig.Run(limit);
        rig.Time.ComesBackAt = null;

        _ = await rig.Fails(limit);
        Assert.AreEqual(TwoSeconds, rig.Time.Now);

        CallNotBackException refused = Assert.ThrowsException<CallNotBackException>(
            () => new LimitedCall().Run("next call", () => 1, limit));
        Assert.AreEqual(
            "The next call was not started: the 2 seconds were used up before it.",
            refused.Message);
        Assert.IsFalse(refused.WasStarted);
    }

    /// <summary>A call that hangs until the test lets it go, at the latest at its end.</summary>
    private sealed class Rig : IDisposable
    {
        internal const int Answer = 42;

        internal Rig()
        {
            Calls = new LimitedCall(Time);
        }

        internal PretendTime Time { get; } = new();

        internal LimitedCall Calls { get; }

        internal bool HasAnswered { get; private set; }

        /// <summary>On a thread of its own, so that a missing limit fails the test only.</summary>
        internal Task<int> Run(CallLimit limit, Action<int>? late = null) =>
            Task.Run(() => Calls.Run("test call", Hang, limit, late))
                .WaitAsync(TimeSpan.FromSeconds(20));

        internal Task<CallNotBackException> Fails(CallLimit limit, Action<int>? late = null) =>
            Assert.ThrowsExceptionAsync<CallNotBackException>(() => Run(limit, late));

        internal async Task<int> RunOnceTheOldOneIsBack(Func<int> call)
        {
            for (int look = 0; look < 1000; look++)
            {
                try
                {
                    return Calls.Run("next call", call, new CallLimit(TwoSeconds));
                }
                catch (CallNotBackException)
                {
                    await Task.Delay(10);
                }
            }

            throw new AssertFailedException("Calls stay refused.");
        }

        public void Dispose() => Time.ComeBack();

        private int Hang()
        {
            Time.HangUntilItComesBack();
            HasAnswered = true;
            return Answer;
        }
    }

    private sealed class PretendTime : ICallWaiting
    {
        private static readonly TimeSpan LongestRealWait = TimeSpan.FromSeconds(30);

        // Not disposed, because a call can still be using them at the end of a test.
        private readonly ManualResetEvent _hangs = new(false);
        private readonly AutoResetEvent _comesBack = new(false);

        public TimeSpan Now { get; private set; }

        internal TimeSpan? ComesBackAt { get; set; }

        internal TimeSpan? SleepsAt { get; set; }

        internal TimeSpan Sleep { get; set; }

        public bool Wait(WaitHandle back, TimeSpan time)
        {
            if (WaitHandle.WaitAny([back, _hangs], LongestRealWait) == 0)
            {
                return true;
            }

            TimeSpan until = Now + time;
            if (SleepsAt is { } sleepsAt && sleepsAt < until)
            {
                until += Sleep;
                SleepsAt = null;
            }

            if (ComesBackAt is { } comesBackAt && comesBackAt <= until)
            {
                Now = comesBackAt;
                ComeBack();
                return back.WaitOne(LongestRealWait);
            }

            Now = until;
            return false;
        }

        internal void HangUntilItComesBack()
        {
            _ = _hangs.Set();
            _ = _comesBack.WaitOne(LongestRealWait);
            _ = _hangs.Reset();
        }

        internal void ComeBack() => _comesBack.Set();
    }
}
