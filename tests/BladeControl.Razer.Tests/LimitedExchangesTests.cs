using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// The limit of one exchange with the laptop, how it is cut, and what is sent while one is out. The
/// clock is a pretend one, and it moves only while an exchange that hangs is waited for.
/// </summary>
[TestClass]
public sealed class LimitedExchangesTests
{
    private const int LongestTest = 60_000;
    private static readonly TimeSpan LongestRealWait = TimeSpan.FromSeconds(15);

    [TestMethod]
    [Timeout(LongestTest)]
    public void AnAnswerIsHandedOnAndNothingIsCut()
    {
        var laptop = new Laptop();
        LimitedExchanges exchanges = laptop.Limited();

        RazerTransportResponse answer = exchanges.Exchange(Question());

        Assert.AreEqual(91, answer.FeatureReport.Length);
        Assert.AreEqual(1, laptop.Received);
        Assert.AreEqual(laptop.ExchangeThread, laptop.CutterThread, "It cuts that thread only.");
        Assert.AreEqual(0, laptop.Cuts);
        Assert.IsTrue(laptop.CutterIsClosed);
        Assert.IsFalse(exchanges.HasOneOut);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task AfterTwoSecondsItIsCutEvery100MillisecondsForASecond()
    {
        var laptop = new Laptop { Hangs = true };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();

        CallNotBackException failure = await Fails(exchanges);

        Assert.AreEqual(
            "The exchange with the laptop did not come back within 2 seconds.",
            failure.Message);
        Assert.IsTrue(failure.WasStarted);
        Assert.AreEqual(10, laptop.Cuts);
        Assert.AreEqual(TimeSpan.FromSeconds(3), laptop.Now);
        Assert.IsTrue(exchanges.HasOneOut);
    }

    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(1, 2.0)]
    [DataRow(4, 2.3)]
    [DataRow(10, 2.9)]
    public async Task TheNextExchangeFollowsOneThatWasCutAtOnce(int cutByTry, double seconds)
    {
        var laptop = new Laptop { Hangs = true, IsCutByTry = cutByTry };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();

        Assert.IsTrue((await Fails(exchanges)).WasStarted, "It has failed all the same.");
        Assert.AreEqual(TimeSpan.FromSeconds(seconds), laptop.Now);
        laptop.Hangs = false;
        _ = exchanges.Exchange(Question());

        Assert.AreEqual(2, laptop.Received);
        Assert.AreEqual(TimeSpan.FromSeconds(seconds), laptop.Now, "It did not wait.");
        Assert.AreEqual(cutByTry, laptop.Cuts);
    }

    /// <summary>One wait for the one that is out, and not one for each exchange of a handover.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task WhileOneIsOutNothingIsSentAndOnlyTheFirstWaits()
    {
        var laptop = new Laptop { Hangs = true };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();
        _ = await Fails(exchanges);

        for (int again = 0; again < 5; again++)
        {
            CallNotBackException refused = await Fails(exchanges);
            Assert.AreEqual("Not sent: the exchange before it has not come back.", refused.Message);
            Assert.IsFalse(refused.WasStarted);
            Assert.AreEqual(TimeSpan.FromSeconds(4), laptop.Now);
        }

        Assert.AreEqual(1, laptop.Received);
        laptop.Hangs = false;
        laptop.LetGo();
        Assert.IsTrue(SpinWait.SpinUntil(() => !exchanges.HasOneOut, LongestRealWait));
        _ = exchanges.Exchange(Question());
        Assert.AreEqual(2, laptop.Received, "Exchanges work again.");
    }

    /// <summary>The laptop sleeps for eight hours in the middle of the exchange.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ASleepInTheMiddleUsesUpNoLimit()
    {
        var sleep = TimeSpan.FromHours(8);
        var laptop = new Laptop
        {
            Hangs = true,
            Sleep = sleep,
            ComesBackAt = sleep + TimeSpan.FromSeconds(1.9)
        };
        using LetGoAtTheEnd atTheEnd = new(laptop);

        RazerTransportResponse answer = await InTime(() => laptop.Limited().Exchange(Question()));

        Assert.AreEqual(91, answer.FeatureReport.Length);
        Assert.AreEqual(0, laptop.Cuts);
    }

    /// <summary>
    /// Windows can run out of threads. That must not keep the fans from the laptop, so the exchange is
    /// made without a limit, as it always was.
    /// </summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public void WithoutAThreadTheExchangeIsMadeAllTheSame()
    {
        var laptop = new Laptop();
        var exchanges = new LimitedExchanges(
            laptop,
            laptop,
            new LimitedCall(laptop) { StartThread = _ => throw new OutOfMemoryException() });

        _ = exchanges.Exchange(Question());
        _ = exchanges.Exchange(Question());

        Assert.AreEqual(2, laptop.Received);
        Assert.AreEqual(Environment.CurrentManagedThreadId, laptop.ExchangeThread);
        Assert.IsFalse(exchanges.HasOneOut);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public void ACutterThatFailsDoesNotKeepTheExchangeFromBeingMade()
    {
        var laptop = new Laptop { CutterFails = true };

        _ = laptop.Limited().Exchange(Question());

        Assert.AreEqual(1, laptop.Received);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public void AnErrorOfTheExchangeComesBackAsItIsAndItIsNotMadeAgain()
    {
        var laptop = new Laptop { Fails = true };

        InvalidOperationException thrown = Assert.ThrowsException<InvalidOperationException>(
            () => laptop.Limited().Exchange(Question()));

        Assert.AreEqual("injected", thrown.Message);
        Assert.AreEqual(1, laptop.Received);
    }

    /// <summary>
    /// From then on all exchanges together have 11 seconds, and a check or a command has to leave 5 of
    /// them for giving the fans back. It begins no exchange that could not have its 2 seconds.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(true, 1, 6)]
    [DataRow(true, 10, 4)]
    [DataRow(false, 1, 2)]
    [DataRow(false, 10, 2)]
    public async Task AtTheEndOfTheServiceAllExchangesShareOneLimit(
        bool isForAHandover,
        int cutByTry,
        int received)
    {
        var laptop = new Laptop { Hangs = true, IsCutByTry = cutByTry };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();
        exchanges.BeginTheEnd();
        exchanges.BeginTheEnd();
        exchanges.IsForAHandover = isForAHandover;

        RazerTransportRequest request = isForAHandover ? Order() : Question();
        CallNotBackException failure = await Fails(exchanges, request);
        while (failure.WasStarted)
        {
            failure = await Fails(exchanges, request);
        }

        StringAssert.StartsWith(failure.Message, "Not sent: ");
        Assert.AreEqual(received, laptop.Received);
        Assert.IsTrue(
            laptop.Now <= TimeSpan.FromSeconds(isForAHandover ? 11.1 : 6),
            $"It took {laptop.Now}.");
    }

    /// <summary>The look before a handover must not use up the time for the orders of it.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task ASlowLaptopIsNotAskedForSoLongThatNoTimeIsLeftForTheOrders()
    {
        var laptop = new Laptop { Hangs = true, IsCutByTry = 1 };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();
        exchanges.BeginTheEnd();
        exchanges.IsForAHandover = true;

        while ((await Fails(exchanges)).WasStarted)
        {
        }

        Assert.AreEqual(TimeSpan.FromSeconds(7), laptop.Now);
        Assert.IsTrue((await Fails(exchanges, Order())).WasStarted);
        Assert.IsTrue((await Fails(exchanges, Order())).WasStarted);
        Assert.AreEqual(TimeSpan.FromSeconds(11), laptop.Now);
    }

    /// <summary>Nobody tries again after the end, so the handover waits as long as it can.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task AtTheEndOfTheServiceOnlyAHandoverWaitsWithAllThatIsLeft()
    {
        var laptop = new Laptop { Hangs = true };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();
        _ = await Fails(exchanges);
        _ = await Fails(exchanges);
        Assert.AreEqual(TimeSpan.FromSeconds(4), laptop.Now);
        exchanges.BeginTheEnd();

        _ = await Fails(exchanges);
        Assert.AreEqual(TimeSpan.FromSeconds(4), laptop.Now, "It is no handover.");

        exchanges.IsForAHandover = true;
        Assert.IsFalse((await Fails(exchanges)).WasStarted);
        Assert.AreEqual(TimeSpan.FromSeconds(15), laptop.Now);
        Assert.AreEqual(1, laptop.Received);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public async Task TheLaptopIsNotClosedUnderAnExchangeButRightAfterIt()
    {
        var laptop = new Laptop { Hangs = true };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        LimitedExchanges exchanges = laptop.Limited();
        _ = await Fails(exchanges);
        TimeSpan before = laptop.Now;

        await InTime(() =>
        {
            exchanges.Dispose();
            exchanges.Dispose();
            return true;
        });

        Assert.AreEqual(before, laptop.Now, "It did not wait.");
        Assert.AreEqual(0, laptop.TimesClosed);

        laptop.LetGo();
        Assert.IsTrue(SpinWait.SpinUntil(() => !exchanges.HasOneOut, LongestRealWait));
        Assert.AreEqual(1, laptop.TimesClosed);
        Assert.ThrowsException<ObjectDisposedException>(() => exchanges.Exchange(Question()));
        Assert.AreEqual(1, laptop.Received);
    }

    [TestMethod]
    [Timeout(LongestTest)]
    public void WithNothingOutTheLaptopIsClosedAtOnce()
    {
        var laptop = new Laptop();
        LimitedExchanges exchanges = laptop.Limited();

        exchanges.Dispose();
        exchanges.Dispose();

        Assert.AreEqual(1, laptop.TimesClosed);
    }

    /// <summary>What was not sent must not stand in the event list as an exchange.</summary>
    [TestMethod]
    [Timeout(LongestTest)]
    public async Task TheClientTellsOnlyOfExchangesThatWereSent()
    {
        var laptop = new Laptop { Hangs = true };
        using LetGoAtTheEnd atTheEnd = new(laptop);
        var client = new RazerClient(laptop.Limited());
        int told = 0;
        client.ExchangeCompleted += _ => told++;

        for (int again = 0; again < 3; again++)
        {
            _ = await Assert.ThrowsExceptionAsync<CallNotBackException>(
                () => InTime(() => client.GetFanRpm(RazerZone.Zone1)));
        }

        Assert.AreEqual(1, told);
        Assert.AreEqual(1, laptop.Received);
        Assert.IsTrue(client.AnExchangeIsOut);
        Assert.IsFalse(client.HandoverIsHeldUp, "There was no handover.");
    }

    private static RazerTransportRequest Question() =>
        new(RazerCommands.CreateGetFanRpm(0x01, RazerZone.Zone1));

    /// <summary>On a thread of its own, so that a missing limit fails the test only.</summary>
    private static Task<T> InTime<T>(Func<T> work) => Task.Run(work).WaitAsync(LongestRealWait);

    private static Task<CallNotBackException> Fails(
        LimitedExchanges exchanges,
        RazerTransportRequest? request = null) =>
        Assert.ThrowsExceptionAsync<CallNotBackException>(
            () => InTime(() => exchanges.Exchange(request ?? Question())));

    private static RazerTransportRequest Order() => new(RazerCommands.CreateSetPerformanceAndFanMode(
        0x01,
        RazerZone.Zone1,
        RazerPerformanceMode.Balanced,
        RazerFanMode.Auto));

    private sealed class LetGoAtTheEnd(Laptop laptop) : IDisposable
    {
        public void Dispose()
        {
            laptop.Hangs = false;
            laptop.LetGo();
        }
    }

    /// <summary>The laptop, the waiting for it and the means to cut an exchange.</summary>
    private sealed class Laptop : IRazerTransport, ICallWaiting, ICallCutter
    {
        // Not disposed, because an exchange can still be using them at the end of a test.
        private readonly ManualResetEvent _hangs = new(false);
        private readonly AutoResetEvent _comesBack = new(false);
        private int _received;
        private int _timesClosed;
        private int _tries;

        public RazerDeviceInfo DeviceInfo => throw new NotSupportedException();

        public TimeSpan Now { get; private set; }

        internal bool Hangs { get; set; }

        internal bool Fails { get; init; }

        internal bool CutterFails { get; init; }

        /// <summary>Which try cuts an exchange, or 0 when none does.</summary>
        internal int IsCutByTry { get; init; }

        internal TimeSpan? ComesBackAt { get; init; }

        /// <summary>A sleep in the first step of the waiting.</summary>
        internal TimeSpan Sleep { get; set; }

        internal int Received => Volatile.Read(ref _received);

        internal int TimesClosed => Volatile.Read(ref _timesClosed);

        internal int Cuts { get; private set; }

        internal int ExchangeThread { get; private set; }

        internal int CutterThread { get; private set; }

        internal bool CutterIsClosed { get; private set; }

        internal LimitedExchanges Limited() => new(this, this, new LimitedCall(this));

        public RazerTransportResponse Exchange(RazerTransportRequest request)
        {
            _ = Interlocked.Increment(ref _received);
            ExchangeThread = Environment.CurrentManagedThreadId;
            if (Hangs)
            {
                _tries = 0;
                _ = _hangs.Set();
                _ = _comesBack.WaitOne(TimeSpan.FromMilliseconds(LongestTest));
            }

            return Fails
                ? throw new InvalidOperationException("injected")
                : new RazerTransportResponse(new byte[91]);
        }

        public void Dispose() => Interlocked.Increment(ref _timesClosed);

        public bool Wait(WaitHandle back, TimeSpan time)
        {
            if (WaitHandle.WaitAny([back, _hangs], LongestRealWait) == 0)
            {
                return true;
            }

            TimeSpan until = Now + time + Sleep;
            Sleep = TimeSpan.Zero;
            if (ComesBackAt is { } at && at <= until)
            {
                Now = at;
                LetGo();
                return back.WaitOne(LongestRealWait);
            }

            Now = until;
            return false;
        }

        public ICuttableCall Begin()
        {
            CutterThread = Environment.CurrentManagedThreadId;
            return CutterFails
                ? throw new InvalidOperationException("no handle")
                : new CallOfThisThread(this);
        }

        internal void LetGo()
        {
            _ = _hangs.Reset();
            _ = _comesBack.Set();
        }

        private void Cut()
        {
            Cuts++;
            if (++_tries == IsCutByTry)
            {
                LetGo();
            }
        }

        private sealed class CallOfThisThread(Laptop laptop) : ICuttableCall
        {
            public void Cut() => laptop.Cut();

            public void Dispose() => laptop.CutterIsClosed = true;
        }
    }
}
