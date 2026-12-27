using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// An "Auto" with a foreign answer in a handover that an exchange holds up, and in what finishes such
/// a handover. However the two meet, a fan gets at most two, and the second one only after a look that
/// showed that the first did not arrive.
/// </summary>
/// <remarks>
/// Each "Auto" has a fate, in the order in which a fan is sent one. "foreign" and "hangs" do not
/// arrive, "arrives" has a foreign answer too, and "refused" was never sent.
/// </remarks>
[TestClass]
public sealed class ForeignAnswerInAHeldUpHandoverTests
{
    private const string NotRepeated = "No Auto SET was repeated.";
    private const string Repeated = "An Auto SET was sent once more.";

    /// <summary>The look has proven that the first one did not arrive, so it does not count.</summary>
    [TestMethod]
    public void ASecondOrderThatWasNeverSentIsSentLater()
    {
        using var laptop = new PlannedLaptop("foreign refused", "");
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.AreEqual("1 2", laptop.Orders);

        FanAutoRecoveryResult finished = client.FinishHandOver();

        Assert.IsTrue(finished.Succeeded, finished.Message);
        Assert.AreEqual("1 2 1", laptop.Orders);
        Assert.IsTrue(laptop.FansAreInAuto);
    }

    /// <summary>The words do not say that it was sent.</summary>
    [TestMethod]
    public void ASecondOrderThatWasNeverSentIsNotCalledSent()
    {
        using var laptop = new PlannedLaptop("foreign refused", "");

        FanControlApplyResult result =
            laptop.CreateClient().ApplyFanControlProfile(FanControlProfile.Auto);

        Assert.AreEqual("1 2", laptop.Orders);
        Assert.IsFalse(result.Verification.Message.Contains(
            "sent once more",
            StringComparison.Ordinal));
        StringAssert.EndsWith(
            result.Verification.Message,
            "The second SET Zone 1 Silent + Auto failed: Not sent.");
        StringAssert.EndsWith(result.AutoRecovery!.Message, NotRepeated);
    }

    /// <summary>What was sent later is the second one, whatever becomes of it.</summary>
    [DataTestMethod]
    [DataRow("foreign")]
    [DataRow("hangs")]
    [DataRow("busy")]
    public void ThereIsNoThirdOne(string second)
    {
        using var laptop = new PlannedLaptop($"foreign refused {second}", "");
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);

        FanAutoRecoveryResult finished = client.FinishHandOver();

        Assert.IsFalse(finished.Succeeded);
        Assert.AreEqual("1 2 1", laptop.Orders);
        StringAssert.EndsWith(finished.Message, Repeated);
        FanAutoRecoveryResult again = client.FinishHandOver();
        Assert.IsFalse(again.Succeeded);
        Assert.AreEqual("1 2 1", laptop.Orders);
        StringAssert.EndsWith(again.Message, Repeated);

        // A press is a new handover.
        Assert.IsTrue(HandOver(client).Succeeded);
        Assert.AreEqual("1 2 1 1 2", laptop.Orders);
    }

    /// <summary>Refused twice, it is still the second one that is missing.</summary>
    [TestMethod]
    public void HoweverOftenItIsRefusedItIsSentOnce()
    {
        using var laptop = new PlannedLaptop("foreign refused refused foreign", "");
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.IsFalse(client.FinishHandOver().Succeeded);
        Assert.AreEqual("1 2", laptop.Orders);

        Assert.IsFalse(client.FinishHandOver().Succeeded);
        Assert.IsFalse(client.FinishHandOver().Succeeded);

        Assert.AreEqual("1 2 1", laptop.Orders);
    }

    /// <summary>
    /// It may have arrived, so nothing follows it. The words are about the whole handover, and so about
    /// the second order that went out before the finish.
    /// </summary>
    [TestMethod]
    public void ASecondOrderThatHungCountsAsSent()
    {
        using var laptop = new PlannedLaptop("foreign hangs", "");
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.IsTrue(client.HandoverIsHeldUp);

        FanAutoRecoveryResult finished = client.FinishHandOver();

        Assert.IsFalse(finished.Succeeded);
        Assert.AreEqual("1 2 1", laptop.Orders);
        StringAssert.EndsWith(finished.Message, Repeated);
    }

    /// <summary>Nobody has seen then whether the first one arrived.</summary>
    [TestMethod]
    public void AfterALookThatHungTheFirstOrderCountsAsSent()
    {
        using var laptop = new PlannedLaptop("foreign", "") { TheFirstLookHangs = true };
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.IsTrue(client.HandoverIsHeldUp);

        Assert.IsFalse(client.FinishHandOver().Succeeded);

        Assert.AreEqual("1 2", laptop.Orders);
        Assert.IsTrue(HandOver(client).Succeeded, "A press sends it again.");
    }

    /// <summary>
    /// Nothing was sent before, so both fans get their first order here. Those come before the looks,
    /// and whatever fails for one fan changes nothing for the other.
    /// </summary>
    [DataTestMethod]
    [DataRow("foreign", "", "1 2 1", true)]
    [DataRow("", "foreign", "1 2 2", true)]
    [DataRow("foreign", "foreign", "1 2 1 2", true)]
    [DataRow("arrives", "arrives", "1 2", true)]
    [DataRow("foreign foreign", "", "1 2 1", false)]
    [DataRow("foreign hangs", "foreign", "1 2 1 2", false)]
    [DataRow("busy", "foreign", "1 2 2", false)]
    [DataRow("hangs", "foreign", "1 2 2", false)]
    [DataRow("foreign", "busy", "1 2 1", false)]
    [DataRow("busy", "busy", "1 2", false)]
    public void FinishingLooksIntoAForeignAnswerToo(
        string fan1,
        string fan2,
        string orders,
        bool works)
    {
        using var laptop = new PlannedLaptop($"refused {fan1}", fan2);
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.AreEqual("", laptop.Orders);

        FanAutoRecoveryResult finished = client.FinishHandOver();

        Assert.AreEqual(orders, laptop.Orders);
        Assert.AreEqual(works, finished.Succeeded, finished.Message);
        Assert.AreEqual(works, laptop.FansAreInAuto);
        if (works)
        {
            Assert.IsTrue(finished.Operations.All(order => order.Succeeded));
        }
        else
        {
            StringAssert.EndsWith(finished.Message, orders == "1 2" ? NotRepeated : Repeated);
        }

        _ = client.FinishHandOver();
        Assert.AreEqual(orders, laptop.Orders, "Nothing more without a press.");
    }

    /// <summary>Fan 2 is looked at all the same, and gets its second order.</summary>
    [TestMethod]
    public void InTheFinishALookThatHungKeepsNoLookFromTheOtherFan()
    {
        using var laptop = new PlannedLaptop("refused foreign", "foreign")
        {
            TheFirstLookHangs = true
        };
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.AreEqual("", laptop.Orders);

        FanAutoRecoveryResult finished = client.FinishHandOver();

        Assert.IsFalse(laptop.TheFirstLookHangs);
        Assert.AreEqual("1 2 2", laptop.Orders);
        Assert.IsTrue(laptop.Fan2IsInAuto);
        Assert.IsFalse(finished.Succeeded, "Nobody knows where fan 1 is.");
        StringAssert.EndsWith(finished.Message, Repeated);
    }

    /// <summary>
    /// At the end of the service a look may use the time that is kept for first orders, but only once no
    /// fan still waits for one.
    /// </summary>
    [DataTestMethod]
    [DataRow("refused foreign", "foreign", "1 2 1 2", "1 2")]
    [DataRow("refused refused", "foreign", "2 2", "")]
    public void ALookUsesNoTimeOfAFanThatWaitsForItsFirstOrder(
        string fan1,
        string fan2,
        string orders,
        string looksWithThatTime)
    {
        using var laptop = new PlannedLaptop(fan1, fan2);
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);

        _ = client.FinishHandOver();

        Assert.AreEqual(orders, laptop.Orders);
        Assert.AreEqual(looksWithThatTime, string.Join(" ", laptop.AskedBeforeASecondAuto));
        Assert.IsFalse(laptop.IsBeforeASecondAuto);
    }

    /// <summary>The second order of the finish is refused, and a later finish sends it.</summary>
    [TestMethod]
    public void ASecondOrderThatTheFinishCouldNotSendIsSentLater()
    {
        using var laptop = new PlannedLaptop("refused foreign refused", "");
        RazerClient client = laptop.CreateClient();
        Assert.IsFalse(HandOver(client).Succeeded);
        Assert.IsFalse(client.FinishHandOver().Succeeded);
        Assert.AreEqual("1 2", laptop.Orders);

        Assert.IsTrue(client.FinishHandOver().Succeeded);

        Assert.AreEqual("1 2 1", laptop.Orders);
    }

    /// <summary>The order has an odd answer, and then the read that would have decided fails.</summary>
    [DataTestMethod]
    [DataRow("arrives")]
    [DataRow("foreign foreign")]
    public void AFullReadThatFailsIsNamedBesideTheForeignAnswer(string fan1)
    {
        using var laptop = new PlannedLaptop(fan1, "") { TheFullReadFails = true };

        FanControlApplyResult result =
            laptop.CreateClient().ApplyFanControlProfile(FanControlProfile.Auto);

        string message = result.Verification.Message;
        int order = message.IndexOf("SET Zone 1 Silent + Auto failed: ", StringComparison.Ordinal);
        int read = message.IndexOf(
            ". Post-apply state read failed: Response validation failed",
            StringComparison.Ordinal);
        Assert.IsTrue(order >= 0 && read > order, message);
    }

    // --- Helpers -------------------------------------------------------------------------------

    private static FanAutoRecoveryResult HandOver(RazerClient client) =>
        client.HandOver(() => client.AttemptEmergencyAuto(RazerPerformanceMode.Silent));

    /// <summary>With both fans in Manual, and a plan for every "Auto". After it all goes well.</summary>
    private sealed class PlannedLaptop(string fan1, string fan2) : IRazerTransport
    {
        private readonly StatefulPerformanceTransport _laptop = new(
            RazerPerformanceMode.Silent,
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low,
            3000,
            3000)
        {
            Zone1FanMode = RazerFanMode.Manual,
            Zone2FanMode = RazerFanMode.Manual
        };

        private readonly Queue<string> _fan1 = new(FatesIn(fan1));
        private readonly Queue<string> _fan2 = new(FatesIn(fan2));

        public RazerDeviceInfo DeviceInfo => _laptop.DeviceInfo;

        public bool IsBeforeASecondAuto { get; set; }

        /// <summary>The fan of every question that was asked while that was set.</summary>
        internal List<byte> AskedBeforeASecondAuto { get; } = [];

        internal bool TheFirstLookHangs { get; set; }

        internal bool TheFullReadFails { get; set; }

        /// <summary>The fan of every "Auto" that was sent.</summary>
        internal string Orders => string.Join(
            " ",
            _laptop.WriteRequests.Select(packet => $"{packet.Arguments[1]}"));

        internal bool FansAreInAuto => _laptop.Zone1FanMode == RazerFanMode.Auto && Fan2IsInAuto;

        internal bool Fan2IsInAuto => _laptop.Zone2FanMode == RazerFanMode.Auto;

        public RazerTransportResponse Exchange(RazerTransportRequest request)
        {
            RazerPacket packet = RazerPacketCodec.DecodeHidFeatureReport(request.FeatureReport.Span);
            if (packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId)
            {
                Queue<string> fates = packet.Arguments[1] == 1 ? _fan1 : _fan2;
                return CarryOut(request, fates.Count == 0 ? "fine" : fates.Dequeue());
            }

            if (IsBeforeASecondAuto)
            {
                AskedBeforeASecondAuto.Add(packet.Arguments[1]);
            }

            if (_laptop.WriteCount >= 2)
            {
                if (TheFirstLookHangs &&
                    packet.CommandId == RazerCommands.GetPerformanceAndFanModeCommandId)
                {
                    TheFirstLookHangs = false;
                    throw NotBack();
                }

                // No look asks for a speed.
                if (TheFullReadFails && packet.CommandId == RazerCommands.GetFanRpmCommandId)
                {
                    TheFullReadFails = false;
                    _ = _laptop.FailCallNumbers.Add(_laptop.Requests.Count + 1);
                }
            }

            return _laptop.Exchange(request);
        }

        public void Dispose()
        {
        }

        internal RazerClient CreateClient() => new(
            this,
            new SequentialTransactionIdSource(),
            new RecordingFanObservationDelay());

        private static string[] FatesIn(string plan) =>
            plan.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        private static CallNotBackException NotBack() => new("It did not come back.", wasStarted: true);

        private RazerTransportResponse CarryOut(RazerTransportRequest request, string fate)
        {
            int call = _laptop.Requests.Count + 1;
            int write = _laptop.WriteCount + 1;
            switch (fate)
            {
                case "refused":
                    throw new CallNotBackException("Not sent.", wasStarted: false);
                case "foreign":
                    _ = _laptop.IgnoreWriteNumbers.Add(write);
                    _ = _laptop.ForeignAnswerCallNumbers.Add(call);
                    break;
                case "arrives":
                    _ = _laptop.ForeignAnswerCallNumbers.Add(call);
                    break;
                case "busy":
                    _ = _laptop.FailWriteNumbers.Add(write);
                    break;
                case "hangs":
                    _ = _laptop.IgnoreWriteNumbers.Add(write);
                    _ = _laptop.Exchange(request);
                    throw NotBack();
            }

            return _laptop.Exchange(request);
        }
    }
}
