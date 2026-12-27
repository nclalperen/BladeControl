using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// An answer that belongs to the request of another program says nothing about our question, so it
/// is asked again: at most twice, with a limit for each operation. Orders are not.
/// </summary>
[TestClass]
public sealed class OddAnswerTests
{
    private static readonly TimeSpan[] BothWaits =
    [
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(40)
    ];

    [DataTestMethod]
    [DataRow(1, DisplayName = "once")]
    [DataRow(2, DisplayName = "twice")]
    public void AForeignAnswerIsAskedAboutAgain(int foreignAnswers)
    {
        using var transport = new ScriptedRazerTransport((call, request) => call <= foreignAnswers
            ? StatefulPerformanceTransport.CreateForeignResponse(request)
            : ScriptedRazerTransport.CreateSuccessfulResponse(request));
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(
            transport,
            new SequenceTransactionIdSource(0x11, 0x12, 0x13),
            delay);
        var exchanges = new List<RazerExchangeTrace>();
        client.ExchangeCompleted += exchanges.Add;

        RazerFanReading reading = client.GetFanRpm(RazerZone.Zone1);

        Assert.AreEqual(2300, reading.FirmwareReportedRpm);
        Assert.AreEqual(foreignAnswers + 1, transport.CallCount);
        CollectionAssert.AreEqual(BothWaits.Take(foreignAnswers).ToArray(), delay.Waits);
        CollectionAssert.AreEqual(
            new byte[] { 0x11, 0x12, 0x13 }.Take(foreignAnswers + 1).ToArray(),
            exchanges.Select(exchange => exchange.TransactionId).ToArray(),
            "Every try has its own number and its own line.");
        Assert.AreSame(exchanges[^1], reading.Exchange);
    }

    [TestMethod]
    public void TheThirdForeignAnswerIsRefused()
    {
        using var transport = new ScriptedRazerTransport(
            (_, request) => StatefulPerformanceTransport.CreateForeignResponse(request));
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(
            transport,
            new SequenceTransactionIdSource(0x11, 0x12, 0x13, 0x14),
            delay);

        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => client.GetPerformanceAndFanMode(RazerZone.Zone2));

        StringAssert.Contains(exception.Message, "0x0D82");
        StringAssert.Contains(exception.Message, "answer to another request, asked 3 times");
        Assert.AreEqual(3, transport.CallCount);
        Assert.AreEqual(3, exception.Exchanges.Count);
        CollectionAssert.AreEqual(BothWaits, delay.Waits);
    }

    [DataTestMethod]
    [DataRow("busy")]
    [DataRow("failure")]
    [DataRow("another command")]
    [DataRow("a request number of zero")]
    [DataRow("a wrong checksum")]
    [DataRow("a foreign answer with a wrong checksum")]
    [DataRow("an empty report")]
    [DataRow("an error of Windows")]
    public void EveryOtherFaultIsRefusedAfterOneRequest(string fault)
    {
        int requests = 0;
        using var transport = new AnsweringTransport(request =>
        {
            requests++;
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
                "an error of Windows" => throw new IOException("The device is not ready."),
                _ => ScriptedRazerTransport.CreateSuccessfulResponse(request)
            };
            byte[] report = RazerPacketCodec.EncodeHidFeatureReport(answer);
            if (fault.EndsWith("wrong checksum", StringComparison.Ordinal))
            {
                report[89] ^= 0xFF;
            }

            return fault == "an empty report" ? new byte[report.Length] : report;
        });
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(transport, new SequentialTransactionIdSource(), delay);

        Exception? exception = null;
        try
        {
            _ = client.GetFanRpm(RazerZone.Zone1);
        }
        catch (Exception caught) when (caught is RazerProtocolException or IOException)
        {
            exception = caught;
        }

        Assert.IsNotNull(exception);
        Assert.AreEqual(1, requests);
        Assert.AreEqual(0, delay.Waits.Count);
    }

    [TestMethod]
    public void AnUndisturbedFanWriteIsEightExchangesWithoutAWait()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop();
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

        ThermalFanTargetResult result = client.ApplyThermalFanTarget(new FanRpm(3100));

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(8, laptop.Requests.Count);
        Assert.AreEqual(0, delay.Waits.Count);
    }

    /// <summary>Six questions, and the first answer to each is foreign, up to a point.</summary>
    [DataTestMethod]
    [DataRow(new[] { 1, 3, 7, 9 }, true, DisplayName = "four times")]
    [DataRow(new[] { 1, 3, 7, 9, 11 }, false, DisplayName = "not a fifth time")]
    public void AFanWriteAsksAgainFourTimesInAll(int[] foreignCalls, bool succeeds)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop();
        laptop.ForeignAnswerCallNumbers.UnionWith(foreignCalls);
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

        ThermalFanTargetResult result = client.ApplyThermalFanTarget(new FanRpm(3100));

        Assert.AreEqual(succeeds, result.Succeeded, result.Message);
        Assert.AreEqual(!succeeds, result.AutoRecoveryAttempted);
        Assert.AreEqual(4, delay.Waits.Count);
        Assert.AreEqual(2, SpeedOrders(laptop), "Each order was sent once.");
        if (succeeds)
        {
            Assert.AreEqual(12, laptop.Requests.Count);
        }
        else
        {
            StringAssert.Contains(result.Message, "answer to another request, asked once");
            Assert.IsTrue(result.AutoActive, "The laptop got its fans back.");
        }
    }

    [DataTestMethod]
    [DataRow(new[] { 1, 3, 5, 7 }, true, DisplayName = "four times")]
    [DataRow(new[] { 1, 2, 4, 5, 7 }, false, DisplayName = "not a fifth time")]
    public void ALookAtTheWholeStateAsksAgainFourTimesInAll(int[] foreignCalls, bool succeeds)
    {
        using StatefulPerformanceTransport laptop = HeldLaptop();
        laptop.ForeignAnswerCallNumbers.UnionWith(foreignCalls);
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

        if (succeeds)
        {
            Assert.IsTrue(client.GetFanControlState().IsManual);
            Assert.AreEqual(10, laptop.Requests.Count);
        }
        else
        {
            RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
                () => _ = client.GetFanControlState());
            StringAssert.Contains(exception.Message, "answer to another request, asked once");
            Assert.AreEqual(7, laptop.Requests.Count);
        }

        Assert.AreEqual(4, delay.Waits.Count);
    }

    /// <summary>What a foreign answer to an order does is not changed here.</summary>
    [TestMethod]
    public void AForeignAnswerToAnOrderIsRefusedAtOnce()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop();
        laptop.ForeignAnswerCallNumbers.Add(3);
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(laptop);

        ThermalFanTargetResult result = client.ApplyThermalFanTarget(new FanRpm(3100));

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.AutoRecoveryAttempted);
        Assert.AreEqual(1, SpeedOrders(laptop));
        Assert.AreEqual(0, delay.Waits.Count);
        StringAssert.Contains(result.Message, "No retry was attempted.");
    }

    /// <summary>The question was asked before, so nothing may say that there was no retry.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "refused by the laptop")]
    [DataRow(true, DisplayName = "a wrong checksum")]
    public void AFaultAfterAForeignAnswerNamesEveryExchange(bool wrongChecksum)
    {
        using var transport = new ScriptedRazerTransport((call, request) => call == 1
            ? StatefulPerformanceTransport.CreateForeignResponse(request)
            : ScriptedRazerTransport.CreateResponse(
                request,
                status: (byte)RazerResponseStatus.Failure))
        {
            CorruptResponseChecksumOnCall = wrongChecksum ? 2 : null
        };
        (RazerClient client, RecordingFanObservationDelay delay) = ClientFor(transport);

        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => client.GetFanRpm(RazerZone.Zone1));

        Assert.AreEqual(2, transport.CallCount);
        Assert.AreEqual(1, delay.Waits.Count);
        CollectionAssert.AreEqual(
            new byte[] { 1, 2 },
            exception.Exchanges.Select(exchange => exchange.TransactionId).ToArray());
        StringAssert.Contains(exception.Message, wrongChecksum ? "checksum" : "response status");
        Assert.IsFalse(exception.Message.Contains("retry", StringComparison.Ordinal));
    }

    private static int SpeedOrders(StatefulPerformanceTransport laptop) =>
        laptop.WriteRequests.Count(packet => packet.CommandId == RazerCommands.SetFanRpmCommandId);

    private static (RazerClient Client, RecordingFanObservationDelay Delay) ClientFor(
        IRazerTransport transport)
    {
        var delay = new RecordingFanObservationDelay();
        return (new RazerClient(transport, new SequentialTransactionIdSource(), delay), delay);
    }

    /// <summary>In Silent, with both fans in Manual at 3000 RPM.</summary>
    private static StatefulPerformanceTransport HeldLaptop() => new(
        RazerPerformanceMode.Silent,
        RazerCpuPerformanceLevel.Low,
        RazerGpuPerformanceLevel.Low,
        3000,
        3000)
    {
        Zone1FanMode = RazerFanMode.Manual,
        Zone2FanMode = RazerFanMode.Manual
    };

    private sealed class AnsweringTransport(Func<RazerPacket, byte[]> answer) : IRazerTransport
    {
        public RazerDeviceInfo DeviceInfo { get; } =
            new(@"\\?\hid#answering-test", 0x1532, 0x029F, 0x0001, 0x0002, 91);

        public RazerTransportResponse Exchange(RazerTransportRequest request) => new(
            answer(RazerPacketCodec.DecodeHidFeatureReport(request.FeatureReport.Span)));

        public void Dispose()
        {
        }
    }
}
