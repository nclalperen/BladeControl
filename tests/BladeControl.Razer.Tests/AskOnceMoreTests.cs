using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>
/// An empty answer, as the laptop gave it on 26 December 2026 at 22:51:10 UTC: the question about
/// zone 1 came back as a success, without values. The reads around a fan write ask once more.
/// </summary>
/// <remarks>
/// The four reports are kept byte for byte. The transaction ID is not part of the checksum, and
/// the tests give the questions the recorded ones, so nothing in them is adapted.
/// </remarks>
[TestClass]
public sealed class AskOnceMoreTests
{
    private const byte RecordedId1 = 0x05;
    private const byte RecordedId2 = 0x06;

    private static readonly byte[] Question1 = Report("000005000000040D820001", "8A00");
    private static readonly byte[] EmptyAnswer1 = Report("000205000000040D820001", "8A00");
    private static readonly byte[] Question2 = Report("000006000000040D820002", "8900");
    private static readonly byte[] GoodAnswer2 = Report("000206000000040D82000204", "8D00");

    [TestMethod]
    public void TheRecordedEmptyAnswerPassesEveryCheckAsBalancedAndAuto()
    {
        using var transport = new RecordedTransport(firstRecordedCall: 1);
        var client = new RazerClient(
            transport,
            new SequenceTransactionIdSource(RecordedId1, RecordedId2));

        RazerModeReading zone1 = client.GetPerformanceAndFanMode(RazerZone.Zone1);
        RazerModeReading zone2 = client.GetPerformanceAndFanMode(RazerZone.Zone2);

        Assert.AreEqual(RazerPerformanceMode.Balanced, zone1.PerformanceMode);
        Assert.AreEqual(RazerFanMode.Auto, zone1.FanMode);
        Assert.AreEqual(RazerPerformanceMode.Custom, zone2.PerformanceMode);
        Assert.AreEqual(RazerFanMode.Auto, zone2.FanMode);
        Assert.AreEqual(2, transport.RecordedAnswersGiven);
    }

    /// <summary>The write starts at call 3, or at call 5 after a second question.</summary>
    [DataTestMethod]
    [DataRow(1, DisplayName = "before the write")]
    [DataRow(7, DisplayName = "after the write")]
    public void AFanWriteAsksAgainAfterTheRecordedAnswersAndGoesOn(int firstRecordedCall)
    {
        using var transport = new RecordedTransport(firstRecordedCall);
        byte[] ids = Enumerable.Range(0x20, 30).Select(id => (byte)id).ToArray();
        ids[firstRecordedCall - 1] = RecordedId1;
        ids[firstRecordedCall] = RecordedId2;
        var client = new RazerClient(transport, new SequenceTransactionIdSource(ids));

        ThermalFanTargetResult result =
            client.ApplyFixedFanTargets(new FanRpm(3100), new FanRpm(3100));

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsFalse(result.AutoRecoveryAttempted);
        Assert.IsTrue(result.OwnershipAfterWrite!.IsOwnedManual);
        Assert.AreEqual(RazerPerformanceMode.Custom, result.OwnershipAfterWrite.Zone1PerformanceMode);
        Assert.AreEqual(2, transport.RecordedAnswersGiven);
        CollectionAssert.AreEqual(
            firstRecordedCall == 1
                ? new[] { 0x82, 0x82, 0x82, 0x82, 0x01, 0x01, 0x81, 0x81, 0x82, 0x82 }
                : new[] { 0x82, 0x82, 0x01, 0x01, 0x81, 0x81, 0x82, 0x82, 0x82, 0x82 },
            transport.Laptop.Requests.Select(packet => (int)packet.CommandId).ToArray());
        Assert.AreEqual(10, result.Exchanges.Count);
    }

    /// <summary>The mode is read as another one once, and then as the one before the write.</summary>
    [TestMethod]
    public void AnotherModeReadOnceAfterAWriteIsAskedAgain()
    {
        using StatefulPerformanceTransport laptop = HeldLaptop();
        laptop.AfterRequest = _ =>
        {
            RazerPerformanceMode mode = laptop.Requests.Count is 7 or 8
                ? RazerPerformanceMode.Silent
                : RazerPerformanceMode.Custom;
            laptop.Zone1Mode = mode;
            laptop.Zone2Mode = mode;
        };
        var client = new RazerClient(laptop);

        ThermalFanTargetResult result = client.ApplyThermalFanTarget(new FanRpm(3100));

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(10, laptop.Requests.Count);
        Assert.AreEqual(2, laptop.WriteCount);
    }

    /// <summary>The report is 91 bytes long, and between the two parts there are only zeros.</summary>
    private static byte[] Report(string beginning, string end) =>
        Convert.FromHexString(beginning + new string('0', 182 - beginning.Length - end.Length) + end);

    /// <summary>In Custom, with both fans in Manual at 3000 RPM.</summary>
    private static StatefulPerformanceTransport HeldLaptop() => new(
        RazerPerformanceMode.Custom,
        RazerCpuPerformanceLevel.Low,
        RazerGpuPerformanceLevel.Low,
        3000,
        3000)
    {
        Zone1FanMode = RazerFanMode.Manual,
        Zone2FanMode = RazerFanMode.Manual
    };

    /// <summary>
    /// A laptop that BladeControl holds. Two of its answers are the recorded ones, and the
    /// questions have to be the recorded ones too.
    /// </summary>
    private sealed class RecordedTransport(int firstRecordedCall) : IRazerTransport
    {
        internal StatefulPerformanceTransport Laptop { get; } = HeldLaptop();

        internal int RecordedAnswersGiven { get; private set; }

        public RazerDeviceInfo DeviceInfo => Laptop.DeviceInfo;

        public RazerTransportResponse Exchange(RazerTransportRequest request)
        {
            RazerTransportResponse answer = Laptop.Exchange(request);
            int call = Laptop.Requests.Count - firstRecordedCall;
            if (call is not (0 or 1))
            {
                return answer;
            }

            CollectionAssert.AreEqual(
                call == 0 ? Question1 : Question2,
                request.FeatureReport.ToArray());
            RecordedAnswersGiven++;
            return new RazerTransportResponse(call == 0 ? EmptyAnswer1 : GoodAnswer2);
        }

        public void Dispose() => Laptop.Dispose();
    }
}
