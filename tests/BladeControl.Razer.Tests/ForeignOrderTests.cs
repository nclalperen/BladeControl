using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// The order that gives a fan back, when its answer belongs to the request of another program. It
/// is the only order that may be sent a second time, and only after a look that shows that it did
/// not arrive.
/// </summary>
/// <remarks>Both ways of giving back: the ordinary one, and the one after a failure.</remarks>
[TestClass]
public sealed class ForeignOrderTests
{
    private const string Ordinary = "ordinary";
    private const string Emergency = "emergency";

    private static readonly TimeSpan TenMilliseconds = TimeSpan.FromMilliseconds(10);

    private static readonly string[] BothWays = [Ordinary, Emergency];

    private static readonly RazerPerformanceMode[] Modes =
    [
        RazerPerformanceMode.Balanced,
        RazerPerformanceMode.Silent,
        RazerPerformanceMode.Custom
    ];

    public static IEnumerable<object[]> WaysAndFans =>
        from way in BothWays
        from fan in new[] { 1, 2 }
        select new object[] { way, fan };

    public static IEnumerable<object[]> OtherFaults =>
        from way in BothWays
        from fan in new[] { 1, 2 }
        from fault in new[]
        {
            "busy",
            "failure",
            "another command",
            "a request number of zero",
            "a wrong checksum",
            "a foreign answer with a wrong checksum",
            "an empty report",
            "an error of Windows"
        }
        select new object[] { way, fan, fault };

    public static IEnumerable<object[]> LooksThatCannotTell =>
        from way in BothWays
        from fan in new[] { 1, 2 }
        from look in new[]
        {
            "foreign three times",
            "busy",
            "a wrong checksum",
            "an error of Windows",
            "another mode",
            "an unknown mode",
            "an unknown fan mode"
        }
        select new object[] { way, fan, look };

    // --- Without a foreign answer --------------------------------------------------------------

    [DataTestMethod]
    [DataRow(Ordinary, 14)]
    [DataRow(Emergency, 8)]
    public void AnUndisturbedHandoverIsAsBefore(string way, int exchanges)
    {
        foreach (RazerPerformanceMode mode in Modes)
        {
            using StatefulPerformanceTransport laptop = HeldLaptop(mode);
            (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

            Result result = GiveBack(client, way, mode);

            Assert.IsTrue(result.Succeeded, result.Message);
            Assert.AreEqual(exchanges, laptop.Requests.Count);
            Assert.AreEqual(0, delay.Waits.Count);
            Assert.AreEqual($"1:{mode} 2:{mode}", AutoOrders(laptop));
            Assert.AreEqual(2, result.Operations.Count);
        }
    }

    /// <summary>As before, the second fan is not tried after a fault at the first.</summary>
    [DataTestMethod]
    [DynamicData(nameof(OtherFaults))]
    public void AfterEveryOtherFaultAnOrderIsSentOnce(string way, int fan, string fault)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        using var disturbed = new DisturbedTransport(laptop, (packet, report) =>
            IsAutoOrder(packet) && packet.Arguments[1] == fan
                ? Spoil(packet, report, fault)
                : report);
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(disturbed);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(fan == 1 ? "1:Silent" : "1:Silent 2:Silent", AutoOrders(laptop));
        Assert.AreEqual((way == Ordinary ? 12 : 6) + fan, laptop.Requests.Count);
        Assert.AreEqual(0, delay.Waits.Count);
        Assert.AreEqual(fan, result.Operations.Count);
        Assert.IsFalse(result.Operations[^1].Succeeded);
    }

    /// <summary>Everything that is not "back to the laptop" is still sent once.</summary>
    [DataTestMethod]
    [DataRow("a speed")]
    [DataRow("a speed of Fixed")]
    [DataRow("taking a fan")]
    [DataRow("a mode")]
    [DataRow("a level")]
    [DataRow("undoing a change")]
    public void AForeignAnswerToAnyOtherOrderIsNoReasonToSendItAgain(string what)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Custom);
        bool held = what.StartsWith("a speed", StringComparison.Ordinal);
        if (!held)
        {
            laptop.Zone1FanMode = RazerFanMode.Auto;
            laptop.Zone2FanMode = RazerFanMode.Auto;
        }

        // In undoing, the first two writes are the change, and the second of them fails.
        int lostWrite = what == "undoing a change" ? 3 : 1;
        if (lostWrite == 3)
        {
            laptop.FailWriteNumbers.Add(2);
        }

        RazerPacket? lost = null;
        laptop.AfterRequest = packet =>
        {
            if (IsOrder(packet) && laptop.WriteCount + 1 == lostWrite)
            {
                lost = packet;
                laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
                laptop.IgnoreWriteNumbers.Add(lostWrite);
            }
        };
        (RazerClient client, _) = ClientFor(laptop);

        bool succeeded = what switch
        {
            "a speed" => client.ApplyThermalFanTarget(new FanRpm(3100)).Succeeded,
            "a speed of Fixed" => client.ApplyFixedFanTargets(
                new FanRpm(2600),
                new FanRpm(2700)).Succeeded,
            "taking a fan" => client.ApplyFanControlProfile(FanControlProfile.Fixed(
                new FanRpm(3100),
                new FanRpm(3100))).Succeeded,
            "a level" => client.ApplyPerformanceProfile(PerformanceProfile.Custom(
                RazerCpuPerformanceLevel.Medium,
                RazerGpuPerformanceLevel.Low)).Succeeded,
            _ => client.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded
        };

        Assert.IsFalse(succeeded);
        Assert.IsNotNull(lost);
        Assert.AreEqual(
            1,
            laptop.WriteRequests.Count(packet =>
                packet.CommandId == lost.CommandId &&
                packet.Arguments.SequenceEqual(lost.Arguments)),
            "Sent once.");
    }

    // --- After a foreign answer ----------------------------------------------------------------

    /// <summary>
    /// One more question for a fan if the order arrived, and that question and the order if not. In
    /// Balanced, "given back" reads like an empty answer, so there it is asked about twice.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary)]
    [DataRow(Emergency)]
    public void AForeignAnswerIsLookedInto(string way)
    {
        foreach (RazerPerformanceMode mode in Modes)
        {
            foreach ((bool fan1, bool fan2) in new[] { (true, false), (false, true), (true, true) })
            {
                foreach (bool arrives in new[] { true, false })
                {
                    string name = $"{mode}, fan 1 {fan1}, fan 2 {fan2}, arrives {arrives}";
                    using StatefulPerformanceTransport laptop = HeldLaptop(mode);
                    DisturbAutoOrders(laptop, fan1, fan2, arrives);
                    (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

                    Result result = GiveBack(client, way, mode);

                    int disturbed = (fan1 ? 1 : 0) + (fan2 ? 1 : 0);
                    int more = disturbed *
                        (!arrives || mode == RazerPerformanceMode.Balanced ? 2 : 1);
                    string orders = $"1:{mode} 2:{mode}";
                    if (!arrives)
                    {
                        orders += (fan1 ? $" 1:{mode}" : "") + (fan2 ? $" 2:{mode}" : "");
                    }

                    Assert.IsTrue(result.Succeeded, $"{name}: {result.Message}");
                    Assert.AreEqual(orders, AutoOrders(laptop), name);
                    Assert.AreEqual(
                        (way == Ordinary ? 14 : 8) + more,
                        laptop.Requests.Count,
                        name);
                    Assert.AreEqual(disturbed, delay.Waits.Count, name);
                    Assert.IsTrue(delay.Waits.All(wait => wait == TenMilliseconds), name);
                    AssertLaptopHasItsFans(laptop, mode);
                }
            }
        }
    }

    /// <summary>
    /// Nothing in it may still count as failed, and every order stays in the list, each with its
    /// own number.
    /// </summary>
    [TestMethod]
    public void AHandoverThatWorkedCarriesNoFailedOrder()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: true, arrives: false);
        (RazerClient client, _) = ClientFor(laptop);

        FanControlApplyResult result = client.ApplyFanControlProfile(FanControlProfile.Auto);

        Assert.AreEqual(FanControlApplyOutcome.Applied, result.Outcome);
        Assert.IsNull(result.FailedOperation);
        Assert.IsNull(result.AutoRecovery);
        Assert.AreEqual(4, result.Operations.Count);
        Assert.AreEqual(2, result.Operations.Count(item => item.Exchange!.AnswersAnotherRequest));
        Assert.AreEqual(
            4,
            result.Operations.Select(item => item.Exchange!.TransactionId).Distinct().Count());
        RazerPacket[] orders = laptop.WriteRequests.ToArray();
        CollectionAssert.AreEqual(orders[0].Arguments.ToArray(), orders[2].Arguments.ToArray());
        CollectionAssert.AreEqual(orders[1].Arguments.ToArray(), orders[3].Arguments.ToArray());
    }

    /// <summary>
    /// The way back after a failed fan write of Dynamic carries Balanced, while the laptop is still
    /// in the mode from before. That mode was read, so it is no change from outside.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, 3, DisplayName = "the mode was read before")]
    [DataRow(false, 2, DisplayName = "nothing was read before")]
    public void AnOrderWithAnotherModeIsRepeatedOnlyIfTheModeWasKnown(bool wasRead, int orders)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        (RazerClient client, _) = ClientFor(laptop);
        if (wasRead)
        {
            Assert.IsTrue(client.GetFanControlState().IsManual);
        }

        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives: false);

        FanAutoRecoveryResult result = client.AttemptEmergencyAuto();

        Assert.AreEqual(wasRead, result.Succeeded, result.Message);
        Assert.AreEqual(orders, laptop.WriteCount);
        Assert.AreEqual(
            wasRead ? RazerFanMode.Auto : RazerFanMode.Manual,
            laptop.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, laptop.Zone2FanMode);
    }

    /// <summary>
    /// An empty look reads as given back in Balanced. Here nothing was known before, as after a take
    /// that failed in Balanced, and still it is asked about once more.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary, 14)]
    [DataRow(Emergency, 8)]
    public void AnEmptyLookIsAskedAboutOnceMore(string way, int undisturbed)
    {
        foreach (RazerPerformanceMode mode in Modes)
        {
            using StatefulPerformanceTransport laptop = HeldLaptop(mode);
            DisturbAutoOrders(laptop, fan1: true, fan2: true, arrives: false);
            Action<RazerPacket> first = laptop.AfterRequest!;
            var looked = new HashSet<byte>();
            laptop.AfterRequest = packet =>
            {
                first(packet);
                if (laptop.WriteCount >= 2 && IsModeQuestion(packet) &&
                    looked.Add(packet.Arguments[1]))
                {
                    laptop.EmptyAnswerCallNumbers.Add(laptop.Requests.Count);
                }
            };
            (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

            Result result = GiveBack(client, way, mode);

            Assert.IsTrue(result.Succeeded, result.Message);
            Assert.AreEqual($"1:{mode} 2:{mode} 1:{mode} 2:{mode}", AutoOrders(laptop));
            Assert.AreEqual(undisturbed + 6, laptop.Requests.Count, "Six more is the most.");
            Assert.AreEqual(2, delay.Waits.Count);
            AssertLaptopHasItsFans(laptop, mode);
        }
    }

    // --- An empty answer to the full read ------------------------------------------------------

    /// <summary>
    /// Fan 1 is still in Manual, but the look at it brought nothing or was never made, and before it
    /// Balanced and Auto was known. One empty answer to the full read must not confirm that.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary, "busy")]
    [DataRow(Emergency, "busy")]
    [DataRow(Ordinary, "foreign three times")]
    [DataRow(Emergency, "foreign three times")]
    [DataRow(Ordinary, "no look")]
    [DataRow(Emergency, "no look")]
    public void OneEmptyAnswerDoesNotConfirmAFanThatNobodySaw(string way, string look)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Balanced);
        if (way == Ordinary)
        {
            // The read before the orders gets an empty answer too, so Auto stays the last known.
            laptop.EmptyAnswerCallNumbers.Add(3);
        }

        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives: false);
        Action<RazerPacket> first = laptop.AfterRequest!;
        int looks = look switch
        {
            "busy" => 1,
            "foreign three times" => 3,
            _ => 0
        };
        int questions = 0;
        laptop.AfterRequest = packet =>
        {
            first(packet);
            if (laptop.WriteCount < 2 || !IsModeQuestion(packet) || packet.Arguments[1] != 1)
            {
                return;
            }

            questions++;
            if (questions == looks + 1)
            {
                laptop.EmptyAnswerCallNumbers.Add(laptop.Requests.Count);
            }
            else if (questions <= looks)
            {
                (look == "busy" ? laptop.FailCallNumbers : laptop.ForeignAnswerCallNumbers)
                    .Add(laptop.Requests.Count);
            }
        };
        using var disturbed = new DisturbedTransport(laptop, (packet, report) =>
            look == "no look" && IsAutoOrder(packet) && packet.Arguments[1] == 2
                ? Spoil(packet, report, "busy")
                : report);
        (RazerClient client, _) = ClientFor(disturbed);

        Result result = GiveBack(client, way, RazerPerformanceMode.Balanced);

        Assert.IsFalse(result.Succeeded, result.Message);
        Assert.IsFalse(result.FinalIsAuto, "The full read asked fan 1 once more.");
        Assert.AreEqual(looks + 2, questions);
        Assert.AreEqual("1:Balanced 2:Balanced", AutoOrders(laptop));
        Assert.AreEqual(RazerFanMode.Manual, laptop.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, laptop.Zone2FanMode);
    }

    // --- When the look does not help -----------------------------------------------------------

    /// <summary>
    /// Another fault at fan 2 ends it at once, also if the answer for fan 1 was foreign. Both are
    /// named, and nothing says that the order for fan 1 failed.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary, "busy", true)]
    [DataRow(Emergency, "busy", true)]
    [DataRow(Ordinary, "busy", false)]
    [DataRow(Emergency, "busy", false)]
    [DataRow(Ordinary, "an error of Windows", true)]
    [DataRow(Emergency, "an error of Windows", true)]
    [DataRow(Ordinary, "an error of Windows", false)]
    [DataRow(Emergency, "an error of Windows", false)]
    public void AnotherFaultAtFanTwoLeavesNoLookAtFanOne(string way, string fault, bool arrives)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives);
        using var disturbed = new DisturbedTransport(laptop, (packet, report) =>
            IsAutoOrder(packet) && packet.Arguments[1] == 2
                ? Spoil(packet, report, fault)
                : report);
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(disturbed);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("1:Silent 2:Silent", AutoOrders(laptop));
        Assert.AreEqual(way == Ordinary ? 14 : 8, laptop.Requests.Count, "No look.");
        Assert.AreEqual(0, delay.Waits.Count);
        StringAssert.Contains(result.Message, "SET Zone 2 Silent + Auto");
        StringAssert.Contains(
            result.Message,
            fault == "busy" ? "received Busy (0x01)" : "The device is not ready.");
        StringAssert.Contains(
            result.Message,
            "The answer to SET Zone 1 Silent + Auto belonged to another request.");
    }

    /// <summary>What ended it is named beside the order that did not arrive.</summary>
    [DataTestMethod]
    [DataRow(Ordinary, "busy", "The look at fan 1 failed: ", "received Busy (0x01)")]
    [DataRow(Emergency, "busy", "The look at fan 1 failed: ", "received Busy (0x01)")]
    [DataRow(Ordinary, "an error of Windows", "The look at fan 1 failed: ", "The device is not ready.")]
    [DataRow(Emergency, "an error of Windows", "The look at fan 1 failed: ", "The device is not ready.")]
    [DataRow(Ordinary, "second order", "The second SET Zone 1 Silent + Auto failed: ", "The device is not ready.")]
    [DataRow(Emergency, "second order", "The second SET Zone 1 Silent + Auto failed: ", "The device is not ready.")]
    public void TheFaultThatEndedItIsNamedToo(string way, string what, string words, string fault)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives: false);
        if (what == "second order")
        {
            // It is lost, and Windows reports an error.
            laptop.IgnoreWriteNumbers.Add(3);
        }

        bool done = false;
        using var disturbed = new DisturbedTransport(laptop, (packet, report) =>
        {
            bool isIt = what == "second order"
                ? IsAutoOrder(packet) && laptop.WriteCount == 3
                : IsModeQuestion(packet) && laptop.WriteCount == 2;
            if (done || !isIt)
            {
                return report;
            }

            done = true;
            return Spoil(packet, report, what == "busy" ? "busy" : "an error of Windows");
        });
        (RazerClient client, _) = ClientFor(disturbed);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "SET Zone 1 Silent + Auto");
        int at = result.Message.IndexOf(words, StringComparison.Ordinal);
        Assert.IsTrue(at > 0, result.Message);
        StringAssert.Contains(result.Message[at..], fault);
    }

    /// <summary>
    /// The order for fan 1 arrived, and fan 2 is in Manual although its order was answered. The
    /// words are the ones for what was read.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary, "performance or fan mode differs between zones.")]
    [DataRow(Emergency, "readback did not confirm Balanced + Auto.")]
    public void AnOrderThatArrivedIsNotTheReason(string way, string words)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives: true);
        laptop.IgnoreWriteNumbers.Add(2);
        (RazerClient client, _) = ClientFor(laptop);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(RazerFanMode.Auto, laptop.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Manual, laptop.Zone2FanMode);
        StringAssert.EndsWith(result.Message, words);
        Assert.IsFalse(result.Message.Contains("SET Zone 1", StringComparison.Ordinal));
        Assert.IsTrue(result.Operations.All(item => item.Succeeded));
    }

    /// <summary>It is the mode from before the order, and still nobody can name it.</summary>
    [TestMethod]
    public void AnUnknownModeThatWasKnownBeforeSendsNothing()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(new RazerPerformanceMode(0x09));
        (RazerClient client, _) = ClientFor(laptop);
        Assert.IsFalse(client.GetPerformanceAndFanMode(RazerZone.Zone1).PerformanceMode.IsKnown);
        DisturbAutoOrders(laptop, fan1: true, fan2: false, arrives: false);

        FanAutoRecoveryResult result = client.AttemptEmergencyAuto();

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("1:Balanced 2:Balanced", AutoOrders(laptop));
        Assert.AreEqual(RazerFanMode.Manual, laptop.Zone1FanMode);
    }

    /// <summary>
    /// Nothing is sent on a guess. The order did not arrive, so the full read finds the fan in
    /// Manual, and the words are the ones from before.
    /// </summary>
    [DataTestMethod]
    [DynamicData(nameof(LooksThatCannotTell))]
    public void ALookThatCannotTellSendsNothing(string way, int fan, string look)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan == 1, fan == 2, arrives: false);
        DisturbTheLook(laptop, fan, look);
        bool spoiled = false;
        using var disturbed = new DisturbedTransport(laptop, (packet, report) =>
        {
            if (spoiled || look is not ("busy" or "a wrong checksum" or "an error of Windows") ||
                laptop.WriteCount != 2 || !IsModeQuestion(packet))
            {
                return report;
            }

            spoiled = true;
            return Spoil(packet, report, look);
        });
        (RazerClient client, _) = ClientFor(disturbed);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("1:Silent 2:Silent", AutoOrders(laptop));
        StringAssert.Contains(result.Message, $"SET Zone {fan} Silent + Auto");
        StringAssert.Contains(result.Message, "No retry was attempted.");
        Assert.AreNotEqual(
            RazerFanMode.Auto,
            fan == 1 ? laptop.Zone1FanMode : laptop.Zone2FanMode);
        Assert.AreEqual(
            RazerFanMode.Auto,
            fan == 1 ? laptop.Zone2FanMode : laptop.Zone1FanMode,
            "The other fan got its order.");
    }

    /// <summary>The full read decides, and here it shows both fans in Auto.</summary>
    [DataTestMethod]
    [DynamicData(nameof(WaysAndFans))]
    public void ALookThatFailsDoesNotUndoAnOrderThatArrived(string way, int fan)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan == 1, fan == 2, arrives: true);
        DisturbTheLook(laptop, fan, "foreign three times");
        (RazerClient client, _) = ClientFor(laptop);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual("1:Silent 2:Silent", AutoOrders(laptop));
        Assert.IsTrue(result.Operations.All(item => item.Succeeded));
        AssertLaptopHasItsFans(laptop, RazerPerformanceMode.Silent);
    }

    /// <summary>
    /// After a look that failed in another way than by a foreign answer, nothing more is asked or
    /// sent. After foreign ones the other fan is still looked at.
    /// </summary>
    [DataTestMethod]
    [DataRow(Ordinary, "busy", "1:Silent 2:Silent")]
    [DataRow(Emergency, "busy", "1:Silent 2:Silent")]
    [DataRow(Ordinary, "foreign three times", "1:Silent 2:Silent 2:Silent")]
    [DataRow(Emergency, "foreign three times", "1:Silent 2:Silent 2:Silent")]
    public void OnlyAForeignLookLetsTheOtherFanBeLookedAt(string way, string look, string orders)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: true, arrives: false);
        if (look == "busy")
        {
            Action<RazerPacket> first = laptop.AfterRequest!;
            bool done = false;
            laptop.AfterRequest = packet =>
            {
                first(packet);
                if (!done && laptop.WriteCount == 2 && IsModeQuestion(packet))
                {
                    done = true;
                    laptop.FailCallNumbers.Add(laptop.Requests.Count);
                }
            };
        }
        else
        {
            DisturbTheLook(laptop, fan: 1, look);
        }

        (RazerClient client, _) = ClientFor(laptop);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(orders, AutoOrders(laptop));
        Assert.AreEqual(RazerFanMode.Manual, laptop.Zone1FanMode);
    }

    /// <summary>There is no third one, whatever becomes of the second.</summary>
    [DataTestMethod]
    [DataRow(Ordinary, true, DisplayName = "ordinary, foreign again")]
    [DataRow(Emergency, true, DisplayName = "emergency, foreign again")]
    [DataRow(Ordinary, false, DisplayName = "ordinary, refused")]
    [DataRow(Emergency, false, DisplayName = "emergency, refused")]
    public void ASecondOrderThatIsLostTooIsTheLast(string way, bool foreign)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        laptop.AfterRequest = packet =>
        {
            if (!IsAutoOrder(packet))
            {
                return;
            }

            // The first two, and the second one of fan 1.
            if (foreign || laptop.WriteCount < 2)
            {
                laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
                laptop.IgnoreWriteNumbers.Add(laptop.WriteCount + 1);
            }
            else
            {
                laptop.FailWriteNumbers.Add(laptop.WriteCount + 1);
            }
        };
        (RazerClient client, _) = ClientFor(laptop);

        Result result = GiveBack(client, way, RazerPerformanceMode.Silent);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(
            foreign ? "1:Silent 2:Silent 1:Silent 2:Silent" : "1:Silent 2:Silent 1:Silent",
            AutoOrders(laptop));
        StringAssert.Contains(result.Message, "SET Zone 1 Silent + Auto");
        StringAssert.Contains(result.Message, "It was sent once more.");
        Assert.IsFalse(result.Message.Contains("No retry", StringComparison.Ordinal));
        Assert.IsFalse(
            result.RecoveryMessage.Contains("No Auto SET was repeated", StringComparison.Ordinal));
        Assert.AreEqual(RazerFanMode.Manual, laptop.Zone1FanMode);
    }

    /// <summary>
    /// The looks at the fans ask again out of the same twelve as the rest of the handover. Here
    /// they take four, the read that confirms it four, and putting the state back the last four.
    /// </summary>
    [TestMethod]
    public void TheLooksShareTheTwelveOfTheHandover()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop(RazerPerformanceMode.Silent);
        DisturbAutoOrders(laptop, fan1: true, fan2: true, arrives: false);
        Action<RazerPacket> orders = laptop.AfterRequest!;
        int foreignInARow = 0;
        int leftInARead = 0;
        laptop.AfterRequest = packet =>
        {
            orders(packet);
            if (IsOrder(packet) || laptop.WriteCount < 2)
            {
                foreignInARow = 0;
                return;
            }

            bool isLook = laptop.WriteCount < 4;
            if (!isLook && foreignInARow == 0 && leftInARead == 0 &&
                packet.CommandId == RazerCommands.GetFanRpmCommandId && packet.Arguments[1] == 1)
            {
                leftInARead = 4;
            }

            bool foreign = isLook
                ? foreignInARow < 2
                : foreignInARow == 0 && leftInARead > 0;
            if (!foreign)
            {
                foreignInARow = 0;
                return;
            }

            foreignInARow++;
            if (!isLook)
            {
                leftInARead--;
            }

            laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
        };
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

        Result result = client.HandOver(
            () => GiveBack(client, Ordinary, RazerPerformanceMode.Silent));

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(2 + 8, delay.Waits.Count, "One before each look, and eight repeats.");
        Assert.IsTrue(client.PutBack(client.GetFanControlState).IsAuto);
        Assert.AreEqual(2 + 12, delay.Waits.Count);
        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => _ = client.PutBack(client.GetFanControlState));
        StringAssert.Contains(exception.Message, "asked once");
        Assert.AreEqual(2 + 12, delay.Waits.Count);
    }

    // --- Helpers -------------------------------------------------------------------------------

    private sealed record Result(
        bool Succeeded,
        string Message,
        string RecoveryMessage,
        IReadOnlyList<FanControlOperationResult> Operations,
        bool FinalIsAuto);

    private static Result GiveBack(RazerClient client, string way, RazerPerformanceMode mode)
    {
        if (way == Emergency)
        {
            FanAutoRecoveryResult recovery = client.AttemptEmergencyAuto(mode);
            return new Result(
                recovery.Succeeded,
                recovery.Message,
                recovery.Message,
                recovery.Operations,
                recovery.FinalState?.IsKnownAuto == true);
        }

        FanControlApplyResult result = client.ApplyFanControlProfile(FanControlProfile.Auto);
        return new Result(
            result.Succeeded,
            result.Verification.Message,
            result.AutoRecovery?.Message ?? string.Empty,
            result.Operations,
            (result.AutoRecovery?.FinalState ?? result.FinalState)?.IsKnownAuto == true);
    }

    /// <summary>The first order with Auto for a fan gets a foreign answer.</summary>
    private static void DisturbAutoOrders(
        StatefulPerformanceTransport laptop,
        bool fan1,
        bool fan2,
        bool arrives)
    {
        var seen = new HashSet<byte>();
        laptop.AfterRequest = packet =>
        {
            if (!IsAutoOrder(packet) ||
                !seen.Add(packet.Arguments[1]) ||
                !(packet.Arguments[1] == 1 ? fan1 : fan2))
            {
                return;
            }

            laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
            if (!arrives)
            {
                laptop.IgnoreWriteNumbers.Add(laptop.WriteCount + 1);
            }
        };
    }

    /// <summary>What the first look at a fan finds, after both orders.</summary>
    private static void DisturbTheLook(StatefulPerformanceTransport laptop, int fan, string look)
    {
        Action<RazerPacket>? first = laptop.AfterRequest;
        int looks = 0;
        laptop.AfterRequest = packet =>
        {
            first?.Invoke(packet);
            if (laptop.WriteCount < 2 || !IsModeQuestion(packet) || packet.Arguments[1] != fan)
            {
                return;
            }

            looks++;
            if (look == "foreign three times" && looks <= 3)
            {
                laptop.ForeignAnswerCallNumbers.Add(laptop.Requests.Count);
            }

            RazerPerformanceMode? mode = look switch
            {
                "another mode" => RazerPerformanceMode.Custom,
                "an unknown mode" => new RazerPerformanceMode(0x09),
                _ => null
            };
            if (mode is { } changed)
            {
                if (fan == 1)
                {
                    laptop.Zone1Mode = changed;
                }
                else
                {
                    laptop.Zone2Mode = changed;
                }
            }

            if (look == "an unknown fan mode")
            {
                if (fan == 1)
                {
                    laptop.Zone1FanMode = new RazerFanMode(0x05);
                }
                else
                {
                    laptop.Zone2FanMode = new RazerFanMode(0x05);
                }
            }
        };
    }

    private static byte[] Spoil(RazerPacket request, byte[] report, string fault)
    {
        if (fault == "an error of Windows")
        {
            throw new IOException("The device is not ready.");
        }

        if (fault == "an empty report")
        {
            return new byte[report.Length];
        }

        RazerPacket answer = fault switch
        {
            "busy" => ScriptedRazerTransport.CreateResponse(
                request,
                status: (byte)RazerResponseStatus.Busy),
            "failure" => ScriptedRazerTransport.CreateResponse(
                request,
                status: (byte)RazerResponseStatus.Failure),
            "another command" => ScriptedRazerTransport.CreateResponse(
                request,
                commandId: RazerCommands.GetPerformanceAndFanModeCommandId),
            "a request number of zero" => ScriptedRazerTransport.CreateResponse(
                request,
                transactionId: 0x00),
            "a foreign answer with a wrong checksum" =>
                StatefulPerformanceTransport.CreateForeignResponse(request),
            _ => RazerPacketCodec.DecodeHidFeatureReport(report)
        };
        byte[] spoiled = RazerPacketCodec.EncodeHidFeatureReport(answer);
        if (fault.EndsWith("wrong checksum", StringComparison.Ordinal))
        {
            spoiled[89] ^= 0xFF;
        }

        return spoiled;
    }

    private static bool IsOrder(RazerPacket packet) => packet.CommandId is
        RazerCommands.SetFanRpmCommandId or
        RazerCommands.WriteBackPerformanceAndFanModeCommandId or
        RazerCommands.WriteBackPerformanceLevelCommandId;

    private static bool IsAutoOrder(RazerPacket packet) =>
        packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
        packet.Arguments[3] == RazerFanMode.Auto.Value;

    private static bool IsModeQuestion(RazerPacket packet) =>
        packet.CommandId == RazerCommands.GetPerformanceAndFanModeCommandId;

    /// <summary>Every order with Auto, as "zone:performance mode".</summary>
    private static string AutoOrders(StatefulPerformanceTransport laptop) => string.Join(
        " ",
        laptop.WriteRequests
            .Where(IsAutoOrder)
            .Select(packet =>
                $"{packet.Arguments[1]}:{new RazerPerformanceMode(packet.Arguments[2])}"));

    private static void AssertLaptopHasItsFans(
        StatefulPerformanceTransport laptop,
        RazerPerformanceMode mode)
    {
        Assert.AreEqual(mode, laptop.Zone1Mode);
        Assert.AreEqual(mode, laptop.Zone2Mode);
        Assert.AreEqual(RazerFanMode.Auto, laptop.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, laptop.Zone2FanMode);
    }

    private static (RazerClient Client, RecordingFanObservationDelay Delay) ClientFor(
        IRazerTransport transport)
    {
        var delay = new RecordingFanObservationDelay();
        return (new RazerClient(transport, new SequentialTransactionIdSource(), delay), delay);
    }

    /// <summary>With both fans in Manual at 3000 RPM, and the levels Low.</summary>
    private static StatefulPerformanceTransport HeldLaptop(RazerPerformanceMode mode) => new(
        mode,
        RazerCpuPerformanceLevel.Low,
        RazerGpuPerformanceLevel.Low,
        3000,
        3000)
    {
        Zone1FanMode = RazerFanMode.Manual,
        Zone2FanMode = RazerFanMode.Manual
    };

    /// <summary>A laptop whose answers are changed on their way.</summary>
    private sealed class DisturbedTransport(
        StatefulPerformanceTransport laptop,
        Func<RazerPacket, byte[], byte[]> disturb) : IRazerTransport
    {
        public RazerDeviceInfo DeviceInfo => laptop.DeviceInfo;

        public RazerTransportResponse Exchange(RazerTransportRequest request) => new(disturb(
            RazerPacketCodec.DecodeHidFeatureReport(request.FeatureReport.Span),
            laptop.Exchange(request).FeatureReport.ToArray()));

        public void Dispose()
        {
        }
    }
}
