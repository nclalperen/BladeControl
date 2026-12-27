using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Runtime;

namespace BladeControl.Service.Tests;

/// <summary>
/// An "Auto" gets an answer that belongs to another program, and in the same handover an exchange
/// hangs. Without a press a fan never gets more than two, and the second one only after a look that
/// showed it still in Manual.
/// </summary>
public sealed partial class StuckExchangeTests
{
    private const string LookAtFan1 = "a question for the mode of fan 1";

    /// <summary>
    /// Then nobody has looked at fan 1, so its order counts as sent. If it was lost, the rest is up to a
    /// press.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, true, true)]
    [DataRow(Dynamic, true, false)]
    [DataRow(Dynamic, false, true)]
    [DataRow(Dynamic, false, false)]
    [DataRow(Fixed, true, true)]
    [DataRow(Fixed, true, false)]
    [DataRow(Fixed, false, true)]
    [DataRow(Fixed, false, false)]
    public async Task AfterAForeignAnswerForFan1TheOrderForFan2Hangs(
        string on,
        bool isCut,
        bool isLost)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = isCut ? 1 : 0;
        rig.Laptop.LosesForeignOrders = isLost;
        await rig.Begin(on);
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.HangAt = Auto2;

        await StopsAndComesBack(rig, isCut);

        await AssertItEnded(rig, worked: !isLost, toFan1: 1);
        Assert.IsTrue(rig.Laptop.FanIsInAuto(2));
        if (isLost)
        {
            await APressGivesBothBack(rig);
        }
    }

    /// <summary>The look has shown fan 1 in Manual, and the second order for it hangs.</summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, true, true)]
    [DataRow(Dynamic, true, false)]
    [DataRow(Dynamic, false, true)]
    [DataRow(Dynamic, false, false)]
    [DataRow(Fixed, true, true)]
    [DataRow(Fixed, true, false)]
    [DataRow(Fixed, false, true)]
    [DataRow(Fixed, false, false)]
    public async Task ASecondOrderThatHangsIsTheLastOne(string on, bool isCut, bool isLost)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = isCut ? 1 : 0;
        rig.Laptop.TakesHungOrders = !isLost;
        await rig.Begin(on);
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.AnswersSomebodyElse = () => rig.Laptop.HangAt = Auto1;

        await StopsAndComesBack(rig, isCut);

        await AssertItEnded(rig, worked: !isLost, toFan1: 2);
        if (isLost)
        {
            await APressGivesBothBack(rig);
        }
    }

    /// <summary>
    /// What BladeControl sends by itself, once the exchange is back, gets foreign answers too. A lock
    /// stays a lock, and the mode that somebody chose meanwhile stays as well.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Check, Any, true)]
    [DataRow(Dynamic, Check, Any, false)]
    [DataRow(Fixed, Check, Any, true)]
    [DataRow(Fixed, Check, Any, false)]
    [DataRow(Dynamic, Stop, Look, true)]
    [DataRow(Dynamic, Stop, Look, false)]
    [DataRow(Fixed, Stop, Look, true)]
    [DataRow(Fixed, Stop, Look, false)]
    public async Task AForeignAnswerToWhatItSendsByItselfIsLookedInto(
        string on,
        string trigger,
        string what,
        bool isLost)
    {
        await using var rig = new Rig();
        rig.Laptop.LosesForeignOrders = isLost;
        await rig.Begin(on);
        rig.Laptop.HangAt = what;
        if (rig.Do(trigger) is { } press)
        {
            _ = await press;
        }

        await Until(() => rig.Runtime.State == RuntimeState.Faulted);
        rig.Laptop.SetMode(RazerPerformanceMode.Silent);
        rig.Laptop.ForgetWhatWasReceived();
        rig.Laptop.ForeignAt.AddRange([Auto1, Auto2]);
        rig.Laptop.LetGo();
        await Until(() => rig.Events.Any(IsATryByItself));

        int each = isLost ? 2 : 1;
        rig.Laptop.AssertAutoWasSent(each, each);
        rig.Laptop.AssertFansAreInAuto();
        RuntimeState ends = trigger == Check
            ? RuntimeState.EmergencyHandoff
            : RuntimeState.Stopped;
        await Until(() => rig.Runtime.State == ends);
        Assert.AreEqual(trigger == Check, rig.Lock.Saved is not null, "It ends no lock.");
        Assert.IsTrue(rig.Laptop.IsIn(RazerPerformanceMode.Silent));
        Assert.AreEqual(
            2 * each,
            rig.Laptop.Received.Count(PretendLaptop.IsAnOrder),
            "It sends nothing but Auto.");
        Assert.IsFalse(rig.Laptop.Overlapped);
    }

    /// <summary>
    /// The look at fan 1 hangs in what BladeControl does by itself. Fan 2 has had its order by then, and
    /// the one for fan 1 counts as sent.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task ALookThatHangsKeepsNoOrderFromTheOtherFan(string on)
    {
        await using var rig = new Rig();
        await rig.Begin(on);
        int hung = 0;
        rig.Laptop.Hangs = () => hung++;
        rig.Laptop.HangAt = Look;
        _ = await rig.Do(Stop)!;
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.AnswersSomebodyElse = () => rig.Laptop.HangAt = LookAtFan1;
        rig.Laptop.LetGo();

        await Until(() => Volatile.Read(ref hung) == 2 && rig.Events.Any(IsATryByItself));
        Assert.IsTrue(rig.Laptop.FanIsInAuto(2));
        rig.Laptop.LetGo();
        await Until(() => rig.Events.Count(IsATryByItself) == 2);

        await AssertItEnded(rig, worked: false, toFan1: 1);
        await APressGivesBothBack(rig);
    }

    // --- The end of the service ----------------------------------------------------------------

    /// <summary>
    /// Every exchange takes 1.9 seconds, from the look or from the first order on. The second order and
    /// the look before it have to fit into what is left, and fan 2 gets its own first.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, true)]
    [DataRow(Dynamic, false)]
    [DataRow(Fixed, true)]
    [DataRow(Fixed, false)]
    public async Task AtTheEndAForeignAnswerOfASlowLaptopNeverCostsFan2ItsOrder(
        string on,
        bool isSlowFromTheLookOn)
    {
        await using var rig = new Rig();
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(1.9);
        await rig.Begin(on);
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.Hangs = () => rig.Laptop.HangEvery = true;

        // Not "the first one": the loop could make that before the end begins.
        rig.Laptop.HangAt = isSlowFromTheLookOn ? Look : Auto1;

        await InTime(Task.Run(rig.EndTheService));

        rig.Laptop.AssertAutoWasSent(isSlowFromTheLookOn ? 1 : 2, 1);
        Assert.AreEqual(!isSlowFromTheLookOn, rig.Laptop.FanIsInAuto(1));
        AssertItWasInTime(rig, TimeSpan.FromSeconds(11.3));
    }

    /// <summary>
    /// Every exchange takes that long from one kind on, and the orders with a foreign answer are lost. A
    /// second one goes out wherever it and the look before it still fit into the 11 seconds.
    /// </summary>
    /// <param name="from">
    /// A reading of a speed is the first of the six questions before the orders, and the look is the
    /// fifth. The regular check makes neither, but a fan write reads the speeds.
    /// </param>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, SpeedReading, 0.6, true, true, 2, 2)]
    [DataRow(Dynamic, SpeedReading, 1.0, true, false, 2, 1)]
    [DataRow(Dynamic, SpeedReading, 1.0, false, true, 1, 2)]
    [DataRow(Dynamic, SpeedReading, 1.0, true, true, 2, 1)]
    [DataRow(Dynamic, SpeedReading, 1.5, true, false, 1, 1)]
    [DataRow(Dynamic, Look, 1.5, true, false, 2, 1)]
    [DataRow(Dynamic, Auto1, 1.5, true, true, 2, 2)]
    [DataRow(Dynamic, Auto1, 1.9, true, true, 2, 1)]
    [DataRow(Fixed, SpeedReading, 0.6, true, true, 2, 2)]
    [DataRow(Fixed, SpeedReading, 1.0, true, false, 2, 1)]
    [DataRow(Fixed, SpeedReading, 1.0, false, true, 1, 2)]
    [DataRow(Fixed, SpeedReading, 1.0, true, true, 2, 1)]
    [DataRow(Fixed, SpeedReading, 1.5, true, false, 1, 1)]
    [DataRow(Fixed, Look, 1.5, true, false, 2, 1)]
    [DataRow(Fixed, Auto1, 1.5, true, true, 2, 2)]
    [DataRow(Fixed, Auto1, 1.9, true, true, 2, 1)]
    public async Task AtTheEndASlowLaptopGetsASecondOrderWhereThereIsTime(
        string on,
        string from,
        double seconds,
        bool fan1IsLost,
        bool fan2IsLost,
        int toFan1,
        int toFan2)
    {
        await using var rig = new Rig();
        rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(seconds);
        await rig.Begin(on);

        // The loop may still write right after the start, and could then make the first slow exchange.
        await Until(() => rig.Laptop.Received.Count > 20 && !rig.Laptop.Received.TakeLast(20).Any(
            packet => packet.CommandId == RazerCommands.GetFanRpmCommandId));
        if (fan1IsLost)
        {
            rig.Laptop.ForeignAt.Add(Auto1);
        }

        if (fan2IsLost)
        {
            rig.Laptop.ForeignAt.Add(Auto2);
        }

        rig.Laptop.Hangs = () => rig.Laptop.HangEvery = true;
        rig.Laptop.HangAt = from;

        await InTime(Task.Run(rig.EndTheService));

        rig.Laptop.AssertAutoWasSent(toFan1, toFan2);
        Assert.AreEqual(!fan1IsLost || toFan1 == 2, rig.Laptop.FanIsInAuto(1));
        Assert.AreEqual(!fan2IsLost || toFan2 == 2, rig.Laptop.FanIsInAuto(2));
        AssertItWasInTime(rig, TimeSpan.FromSeconds(11.3));
    }

    /// <summary>
    /// The end waits for an exchange that comes back after 5 seconds, or after 4 more if it was given up
    /// before, and what it sends then gets a foreign answer.
    /// </summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, false, false)]
    [DataRow(Dynamic, false, true)]
    [DataRow(Dynamic, true, false)]
    [DataRow(Dynamic, true, true)]
    [DataRow(Fixed, false, false)]
    [DataRow(Fixed, false, true)]
    [DataRow(Fixed, true, false)]
    [DataRow(Fixed, true, true)]
    public async Task TheEndLooksIntoAForeignAnswerAlsoAfterItHadToWait(
        string on,
        bool wasGivenUpBefore,
        bool isSlowThen)
    {
        await using var rig = new Rig();
        await rig.Begin(on);
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.AnswersSomebodyElse = () =>
        {
            if (isSlowThen)
            {
                rig.Laptop.ComesBackAfter = TimeSpan.FromSeconds(1.9);
                rig.Laptop.HangEvery = true;
            }
        };
        Task ending;
        if (wasGivenUpBefore)
        {
            rig.Laptop.HangAt = Any;
            await Until(() => rig.Runtime.State == RuntimeState.Faulted);
            rig.Laptop.LetGoOnceWaitedFor = rig.Laptop.WaitedFor + TimeSpan.FromSeconds(4);
            ending = Task.Run(rig.EndTheService);
        }
        else
        {
            rig.Laptop.LetGoOnceWaitedFor = TimeSpan.FromSeconds(5);
            ending = rig.EndsWhenItHangs();
            rig.Laptop.HangAt = Any;
        }

        await InTime(ending);

        Assert.AreEqual(1, rig.Laptop.TimesSent(Auto2));
        Assert.IsTrue(rig.Laptop.TimesSent(Auto1) <= 2);
        if (!isSlowThen)
        {
            rig.Laptop.AssertAutoWasSent(2, 1);
            rig.Laptop.AssertFansAreInAuto();
        }

        AssertItWasInTime(rig, TimeSpan.FromSeconds(3 + 11 + 0.3));
    }

    /// <summary>The order that hangs after the foreign answer is cut by Windows.</summary>
    [DataTestMethod]
    [Timeout(LongestTest)]
    [DataRow(Dynamic, Auto2, 1)]
    [DataRow(Dynamic, Auto1, 2)]
    [DataRow(Fixed, Auto2, 1)]
    [DataRow(Fixed, Auto1, 2)]
    public async Task AtTheEndAnOrderHangsAfterAForeignAnswer(string on, string what, int toFan1)
    {
        await using var rig = new Rig();
        rig.Laptop.IsCutByTry = 1;
        await rig.Begin(on);
        rig.Laptop.ForeignAt.Add(Auto1);
        rig.Laptop.AnswersSomebodyElse = () => rig.Laptop.HangAt = what;

        await InTime(Task.Run(rig.EndTheService));

        rig.Laptop.AssertAutoWasSent(toFan1, 1);
        Assert.IsTrue(rig.Laptop.FanIsInAuto(2));
        Assert.AreEqual(toFan1 == 2, rig.Laptop.FanIsInAuto(1));
        AssertItWasInTime(rig, TimeSpan.FromSeconds(11.3));
    }

    // --- What they share -----------------------------------------------------------------------

    /// <summary>A press of Stop in which an order hangs. If nobody can cut it, it comes back later.</summary>
    private static async Task StopsAndComesBack(Rig rig, bool isCut)
    {
        _ = await rig.Do(Stop)!;
        Assert.IsNotNull(rig.Laptop.HangsSince);
        if (!isCut)
        {
            Assert.IsTrue(rig.Laptop.IsHanging);
            Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
            rig.Laptop.LetGo();
        }
    }

    private static async Task AssertItEnded(Rig rig, bool worked, int toFan1)
    {
        if (worked)
        {
            await Until(() => rig.Runtime.State == RuntimeState.Stopped);
        }
        else
        {
            await Until(() => rig.Events.Any(IsATryByItself));
            Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        }

        rig.Laptop.AssertAutoWasSent(toFan1, 1);
        Assert.AreEqual(worked, rig.Laptop.FanIsInAuto(1));
        Assert.IsNull(rig.Lock.Saved, "Nothing was locked.");
        Assert.IsFalse(rig.Laptop.Overlapped);

        // Nothing goes on by itself: a question comes back, and no order was sent before it.
        int orders = rig.Laptop.Received.Count(PretendLaptop.IsAnOrder);
        _ = Answered(await rig.Ask(RuntimeIpcOperation.GetRuntimeStatus));
        Assert.AreEqual(orders, rig.Laptop.Received.Count(PretendLaptop.IsAnOrder));
    }

    private static async Task APressGivesBothBack(Rig rig)
    {
        Assert.IsTrue(((StopThermalControlResultDto)Answered(
            await rig.Ask(RuntimeIpcOperation.StopThermalControl))).Succeeded);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        rig.Laptop.AssertFansAreInAuto();
    }

    private static void AssertItWasInTime(Rig rig, TimeSpan atMost)
    {
        Assert.IsTrue(rig.Laptop.WaitedFor <= atMost, $"It took {rig.Laptop.WaitedFor}.");
        Assert.IsFalse(rig.Laptop.Overlapped);
    }
}
