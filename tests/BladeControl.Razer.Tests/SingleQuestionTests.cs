using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

/// <summary>A reading that nothing depends on can be asked for without any further tries.</summary>
[TestClass]
public sealed class SingleQuestionTests
{
    [TestMethod]
    public void WithoutMoreTriesAForeignAnswerIsRefusedAfterOneRequest()
    {
        using var transport = new ScriptedRazerTransport(
            (_, request) => StatefulPerformanceTransport.CreateForeignResponse(request));
        var delay = new RecordingFanObservationDelay();
        var client = new RazerClient(transport, new SequentialTransactionIdSource(), delay);

        RazerProtocolException exception = Assert.ThrowsException<RazerProtocolException>(
            () => client.Ask(
                id => RazerCommands.CreateGetFanRpm(id, RazerZone.Zone1),
                (byte)RazerZone.Zone1,
                "zone",
                minimumResponseDataSize: 3,
                moreTries: 0));

        StringAssert.Contains(exception.Message, "answer to another request, asked once");
        Assert.AreEqual(1, transport.CallCount);
        Assert.AreEqual(0, delay.Waits.Count);
        Assert.IsTrue(exception.Exchanges.Single().AnswersAnotherRequest);
    }
}
