using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>What both sides of the pipe say about the record, also when one of them is older.</summary>
[TestClass]
public sealed class RecordContractTests
{
    /// <summary>How the app reads an answer.</summary>
    private static readonly JsonSerializerOptions AppOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly RecordStatus Example = new(
        Wanted: true,
        Writing: false,
        LastWritten: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        WhyNot: RecordStatus.DiskFull,
        WhyNotDetail: "IOException");

    [TestMethod]
    public async Task AServiceWithoutARecordSaysSoAndRefusesTheSwitch()
    {
        await using var rig = new Rig();

        Assert.IsNull((await rig.StatusAsync()).Record);
        foreach (bool on in new[] { true, false })
        {
            RuntimeIpcResponse answer = await rig.SendAsync(
                RuntimeIpcOperation.SetRecord,
                new SetRecordRequest(on));
            Assert.IsFalse(answer.Succeeded);
            Assert.IsNull(answer.Data);
            Assert.AreEqual("This service does not write a record.", answer.Error);
        }
    }

    [TestMethod]
    public async Task EveryStatusThatIsSentHoldsTheRecord()
    {
        await using var rig = new Rig(new MadeUpRecord());

        var statuses = new List<RuntimeStatusDto> { await rig.StatusAsync() };
        async Task AskAsync(RuntimeIpcOperation operation, object? payload = null)
        {
            RuntimeIpcResponse answer = await rig.SendAsync(operation, payload);
            Assert.IsTrue(answer.Succeeded, answer.Error);
            statuses.Add(answer.Data switch
            {
                StopThermalControlResultDto stopped => stopped.FinalStatus,
                RuntimeEventBatchDto batch => batch.Status,
                _ => (RuntimeStatusDto)answer.Data!
            });
        }

        await AskAsync(RuntimeIpcOperation.StopThermalControl);
        await AskAsync(RuntimeIpcOperation.StartThermalControl, new StartThermalControlRequest("default"));
        await AskAsync(RuntimeIpcOperation.StopThermalControl);
        await AskAsync(RuntimeIpcOperation.GetRuntimeEvents, new GetRuntimeEventsRequest(0));

        Assert.AreEqual(5, statuses.Count);
        foreach (RuntimeStatusDto status in statuses)
        {
            Assert.AreEqual(Example, status.Record);
        }
    }

    [TestMethod]
    public async Task TheSwitchReachesTheRecordAndTheAnswerIsItsStatus()
    {
        var record = new MadeUpRecord();
        await using var rig = new Rig(record);

        RuntimeIpcResponse off =
            await rig.SendAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(false));
        Assert.IsTrue(off.Succeeded);
        Assert.AreEqual(new RecordStatus(false, false), off.Data);

        record.Refuses = true;
        RuntimeIpcResponse on =
            await rig.SendAsync(RuntimeIpcOperation.SetRecord, new SetRecordRequest(true));
        Assert.IsFalse(on.Succeeded);
        Assert.AreEqual("not stored", on.Error);
        Assert.AreEqual(new RecordStatus(false, false), (await rig.StatusAsync()).Record);
    }

    /// <summary>These have a type now. What is sent stays as it was.</summary>
    [TestMethod]
    public void TheResultOfAProfileIsSentAsBefore() => Assert.AreEqual(
        "{\"Succeeded\":true,\"Outcome\":\"Applied\",\"Message\":\"ok\"}",
        JsonSerializer.Serialize<object>(new ApplyProfileResultDto(true, "Applied", "ok")));

    [TestMethod]
    public async Task ASwitchWithoutOnOrOffIsRefused()
    {
        await using var rig = new Rig();

        RuntimeIpcResponse answer = await rig.SendAsync(RuntimeIpcOperation.SetRecord, new { });

        Assert.IsFalse(answer.Succeeded);
        Assert.AreEqual("SetRecord needs On, true or false.", answer.Error);
    }

    [TestMethod]
    public async Task TheStatusOfAnOlderServiceHasNoRecord()
    {
        await using var rig = new Rig();
        JsonObject older = Json(await rig.StatusAsync());
        Assert.IsTrue(older.Remove("Record"));

        Assert.IsNull(older.Deserialize<RuntimeStatusDto>(AppOptions)!.Record);
    }

    [TestMethod]
    public async Task AnOlderAppSkipsTheRecord()
    {
        await using var rig = new Rig();
        JsonObject status = Json((await rig.StatusAsync()) with { Record = Example });

        Assert.AreEqual("Stopped", status.Deserialize<OlderStatus>(AppOptions)!.State);
    }

    [TestMethod]
    public async Task ARecordFromANewerServiceIsReadWithWhatIsKnownOfIt()
    {
        await using var rig = new Rig();
        JsonObject status = Json((await rig.StatusAsync()) with { Record = Example });
        Assert.AreEqual(Example, status.Deserialize<RuntimeStatusDto>(AppOptions)!.Record);

        status["Record"]!["WhyNot"] = "AWordFromLater";
        status["Record"]!["AFieldFromLater"] = 1;

        Assert.AreEqual(
            Example with { WhyNot = "AWordFromLater" },
            status.Deserialize<RuntimeStatusDto>(AppOptions)!.Record);
    }

    /// <summary>This is what a service from before the switch does with it.</summary>
    [TestMethod]
    public void AnOperationTheServiceDoesNotKnowIsRefusedAsMalformed()
    {
        const string json =
            "{\"Version\":1,\"RequestId\":\"11111111-1111-1111-1111-111111111111\"," +
            "\"Operation\":\"AnOperationFromLater\",\"Payload\":{\"On\":true}}";

        Assert.ThrowsException<FormatException>(() => RuntimeIpcDispatcher.ParseRequest(json));
        Assert.AreEqual(
            RuntimeIpcOperation.SetRecord,
            RuntimeIpcDispatcher.ParseRequest(
                json.Replace("AnOperationFromLater", "SetRecord", StringComparison.Ordinal))
                .Operation);
    }

    private static JsonObject Json(RuntimeStatusDto status) =>
        JsonSerializer.SerializeToNode(status, AppOptions)!.AsObject();

    /// <summary>The status as a program knows it that is older than the record.</summary>
    private sealed record OlderStatus(string State);

    private sealed class MadeUpRecord : IRuntimeRecord
    {
        internal bool Refuses { get; set; }

        public RecordStatus Status { get; private set; } = Example;

        public RecordStatus Set(bool on) => Refuses
            ? throw new InvalidOperationException("not stored")
            : Status = new RecordStatus(on, Writing: false);
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly BladeRuntime _runtime = new RuntimeLifecycleTests.RuntimeRig().CreateRuntime();
        private readonly RuntimeIpcDispatcher _dispatcher;

        internal Rig(IRuntimeRecord? record = null) =>
            _dispatcher = new RuntimeIpcDispatcher(_runtime, record: record);

        internal async Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null) =>
            await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                RuntimeIpcDispatcher.ProtocolVersion,
                Guid.NewGuid(),
                operation,
                payload is null ? null : JsonSerializer.SerializeToElement(payload)));

        internal async Task<RuntimeStatusDto> StatusAsync() =>
            (RuntimeStatusDto)(await SendAsync(RuntimeIpcOperation.GetRuntimeStatus)).Data!;

        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await _runtime.DisposeAsync();
        }
    }
}
