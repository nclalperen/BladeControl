using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// The read of the real fan speed, 0x0D88: one shape for each fan and no other, and no answer that
/// belongs to something else.
/// </summary>
[TestClass]
public sealed class MeasuredFanSpeedTests
{
    [DataTestMethod]
    [DataRow(RazerZone.Zone1, (byte)0x01)]
    [DataRow(RazerZone.Zone2, (byte)0x02)]
    public void MeasuredFanSpeedFactoryCreatesOnlyExactAllowedShape(
        RazerZone zone,
        byte expectedZone)
    {
        RazerPacket packet = RazerCommands.CreateGetMeasuredFanSpeed(0x2A, zone);

        RazerCommands.EnsureAllowed(packet);
        Assert.AreEqual(0x2A, packet.TransactionId);
        Assert.AreEqual(0x0D, packet.CommandClass);
        Assert.AreEqual(0x88, packet.CommandId);
        Assert.AreEqual(3, packet.DataSize);
        CollectionAssert.AreEqual(
            new byte[] { 0x00, expectedZone, 0x00 },
            packet.Arguments[..3].ToArray());
        Assert.IsTrue(packet.Arguments[3..].ToArray().All(value => value == 0));
        Assert.AreEqual(0x00, packet.Status);
        Assert.AreEqual(0, packet.RemainingPackets);
        Assert.AreEqual(0x00, packet.ProtocolType);
        Assert.AreEqual(0x00, packet.Crc);
        Assert.AreEqual(0x00, packet.Reserved);
    }

    [TestMethod]
    public void MeasuredFanSpeedOfAnotherZoneIsRejectedBeforeTransport()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(
            () => RazerCommands.CreateGetMeasuredFanSpeed(1, (RazerZone)0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(
            () => RazerCommands.CreateGetMeasuredFanSpeed(1, (RazerZone)3));
    }

    [DataTestMethod]
    [DataRow((byte)0x0D, (byte)0x88, (byte)0, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "size 0")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)2, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "size 2")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)4, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "size 4")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)3, (byte)0x00, (byte)0x00, (byte)0x00, (byte)0x00, DisplayName = "zone 0")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)3, (byte)0x00, (byte)0x03, (byte)0x00, (byte)0x00, DisplayName = "zone 3")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)3, (byte)0x01, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "first byte set")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)3, (byte)0x00, (byte)0x01, (byte)0x14, (byte)0x00, DisplayName = "third byte set")]
    [DataRow((byte)0x0D, (byte)0x88, (byte)3, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x01, DisplayName = "a byte after them set")]
    [DataRow((byte)0x0D, (byte)0x08, (byte)3, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "the write of the same number")]
    [DataRow((byte)0x0C, (byte)0x88, (byte)3, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00, DisplayName = "another class")]
    public void NoOtherFormOfTheMeasuredFanSpeedCommandCanBeSent(
        byte commandClass,
        byte commandId,
        byte dataSize,
        byte first,
        byte zone,
        byte third,
        byte trailing)
    {
        RazerPacket packet = Request(
            commandClass,
            commandId,
            dataSize,
            [first, zone, third, trailing]);

        Assert.ThrowsException<InvalidOperationException>(
            () => RazerCommands.EnsureAllowed(packet));
        Assert.ThrowsException<InvalidOperationException>(
            () => RazerCommands.EnsureProtocolShape(packet));
    }

    /// <summary>
    /// Every command there could be, in the shape of the new one. Beside it only the two older
    /// reads of that shape pass, and the write that sets the CPU level to Low.
    /// </summary>
    [TestMethod]
    public void TheListHasExactlyOneNewCommandOfThisShape()
    {
        byte[] allowed = Enumerable.Range(0, 256)
            .Select(commandId => (byte)commandId)
            .Where(commandId => IsAllowed(Request(0x0D, commandId, 3, [0x00, 0x01, 0x00])))
            .ToArray();

        CollectionAssert.AreEqual(new byte[] { 0x07, 0x81, 0x87, 0x88 }, allowed);
    }

    [DataTestMethod]
    [DataRow(RazerZone.Zone1, (byte)38, 3800)]
    [DataRow(RazerZone.Zone2, (byte)0, 0)]
    public void OneExchangeGivesTheSpeedOfOneFan(RazerZone zone, byte answered, int rpm)
    {
        using var transport = new ScriptedRazerTransport(
            (_, request) => Answer(request, rpm: answered));

        Assert.AreEqual(rpm, CreateClient(transport).ReadMeasuredFanSpeed(zone));

        RazerPacket sent = RazerPacketCodec.DecodeHidFeatureReport(transport.Requests.Single());
        Assert.AreEqual(0x0D88, sent.CombinedCommand);
        Assert.AreEqual((byte)zone, sent.Arguments[1]);
    }

    [DataTestMethod]
    [DataRow("number", "transaction ID")]
    [DataRow("command", "command ID")]
    [DataRow("class", "command class")]
    [DataRow("zone", "returned zone")]
    [DataRow("status", "Failure")]
    [DataRow("size", "data size")]
    [DataRow("checksum", "checksum mismatch")]
    public void AWrongAnswerToTheMeasuredFanSpeedIsRefused(string wrong, string expected)
    {
        using var transport = new ScriptedRazerTransport((_, request) => wrong switch
        {
            "number" => Answer(request, transactionId: 0x7F),
            "command" => Answer(request, commandId: 0x81),
            "class" => Answer(request, commandClass: 0x0E),
            "zone" => Answer(request, zone: 0x02),
            "status" => Answer(request, status: (byte)RazerResponseStatus.Failure),
            "size" => Answer(request, dataSize: 2),
            _ => Answer(request)
        })
        {
            CorruptResponseChecksum = wrong == "checksum"
        };

        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => CreateClient(transport).ReadMeasuredFanSpeed(RazerZone.Zone1));

        StringAssert.Contains(exception.Message, expected);
        Assert.AreEqual(1, transport.CallCount, "It is not asked again.");
    }

    /// <summary>Other questions are asked again after it. Nothing depends on this one.</summary>
    [TestMethod]
    public void AForeignAnswerIsRefusedAfterOneQuestionWithoutAWait()
    {
        using var transport = new ScriptedRazerTransport(
            (_, request) => StatefulPerformanceTransport.CreateForeignResponse(request));
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(transport, new SequentialTransactionIdSource(), delay);

        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => client.ReadMeasuredFanSpeed(RazerZone.Zone1));

        StringAssert.Contains(exception.Message, "answer to another request, asked once");
        Assert.AreEqual(1, transport.CallCount);
        Assert.AreEqual(0, delay.Waits.Count);
    }

    /// <summary>Also right after a real speed. Who shows it has to doubt the 0.</summary>
    [TestMethod]
    public void AnEmptyAnswerIsZeroAfterOneQuestion()
    {
        using var transport = new ScriptedRazerTransport((call, request) => call == 1
            ? Answer(request)
            : ScriptedRazerTransport.CreateResponse(request));
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(transport, new SequentialTransactionIdSource(), delay);
        Assert.AreEqual(3800, client.ReadMeasuredFanSpeed(RazerZone.Zone1));

        Assert.AreEqual(0, client.ReadMeasuredFanSpeed(RazerZone.Zone1));

        Assert.AreEqual(2, transport.CallCount);
        Assert.AreEqual(0, delay.Waits.Count);
    }

    private static RazerPacket Answer(
        RazerPacket request,
        byte status = (byte)RazerResponseStatus.Success,
        byte? transactionId = null,
        byte? commandClass = null,
        byte? commandId = null,
        byte? dataSize = null,
        byte? zone = null,
        byte rpm = 38)
    {
        byte[] arguments = request.Arguments.ToArray();
        arguments[1] = zone ?? arguments[1];
        arguments[2] = rpm;
        return ScriptedRazerTransport.CreateResponse(
            request,
            status,
            transactionId,
            commandClass: commandClass,
            commandId: commandId,
            dataSize: dataSize,
            arguments: arguments);
    }

    private static RazerPacket Request(
        byte commandClass,
        byte commandId,
        byte dataSize,
        byte[] firstArguments)
    {
        var arguments = new byte[RazerPacketCodec.ArgumentLength];
        firstArguments.CopyTo(arguments, 0);
        return new RazerPacket(
            status: 0,
            transactionId: 1,
            remainingPackets: 0,
            protocolType: 0,
            dataSize,
            commandClass,
            commandId,
            arguments,
            crc: 0,
            reserved: 0);
    }

    private static bool IsAllowed(RazerPacket packet)
    {
        try
        {
            RazerCommands.EnsureAllowed(packet);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static RazerClient CreateClient(ScriptedRazerTransport transport) =>
        new(transport, new SequenceTransactionIdSource(0x2A));
}
