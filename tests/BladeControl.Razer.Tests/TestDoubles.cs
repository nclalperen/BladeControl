using BladeControl.Razer.Protocol;

namespace BladeControl.Razer.Tests;

internal sealed class SequenceTransactionIdSource : ITransactionIdSource
{
    private readonly Queue<byte> _values;

    internal SequenceTransactionIdSource(params byte[] values)
    {
        _values = new Queue<byte>(values);
    }

    public byte NextTransactionId()
    {
        return _values.Count > 0
            ? _values.Dequeue()
            : throw new InvalidOperationException("No test transaction ID remains.");
    }
}

internal sealed class ScriptedRazerTransport : IRazerTransport
{
    private readonly Func<int, RazerPacket, RazerPacket>? _responseFactory;

    internal ScriptedRazerTransport(
        Func<int, RazerPacket, RazerPacket>? responseFactory = null)
    {
        _responseFactory = responseFactory;
    }

    public RazerDeviceInfo DeviceInfo { get; } = new(
        @"\\?\hid#test",
        0x1532,
        0x029F,
        0x0001,
        0x0002,
        91);

    internal List<byte[]> Requests { get; } = [];

    internal int CallCount => Requests.Count;

    internal bool CorruptResponseChecksum { get; init; }

    internal int? CorruptResponseChecksumOnCall { get; init; }

    public RazerTransportResponse Exchange(RazerTransportRequest request)
    {
        byte[] report = request.FeatureReport.ToArray();
        Requests.Add(report);
        RazerPacket requestPacket = RazerPacketCodec.DecodeHidFeatureReport(report);
        RazerPacket response = _responseFactory?.Invoke(CallCount, requestPacket) ??
            CreateSuccessfulResponse(requestPacket);

        byte[] responseReport = RazerPacketCodec.EncodeHidFeatureReport(response);
        if (CorruptResponseChecksum || CorruptResponseChecksumOnCall == CallCount)
        {
            responseReport[89] = 0x00;
        }

        return new RazerTransportResponse(responseReport);
    }

    public void Dispose()
    {
    }

    internal static RazerPacket CreateSuccessfulResponse(RazerPacket request)
    {
        byte[] arguments = request.Arguments.ToArray();
        if (request.CommandId == RazerCommands.GetFanRpmCommandId)
        {
            arguments[2] = arguments[1] == (byte)RazerZone.Zone1
                ? (byte)23
                : (byte)24;
        }
        else if (request.CommandId == RazerCommands.GetPerformanceAndFanModeCommandId)
        {
            arguments[2] = 0x00;
            arguments[3] = 0x00;
        }
        else if (request.CommandId == RazerCommands.GetPerformanceBoostLevelCommandId)
        {
            arguments[2] = arguments[1] == (byte)RazerPerformanceCluster.Cpu
                ? (byte)0x03
                : (byte)0x02;
        }

        return CreateResponse(request, arguments: arguments);
    }

    internal static RazerPacket CreateResponse(
        RazerPacket request,
        byte status = (byte)RazerResponseStatus.Success,
        byte? transactionId = null,
        ushort? remainingPackets = null,
        byte? commandClass = null,
        byte? commandId = null,
        byte? dataSize = null,
        byte[]? arguments = null)
    {
        return new RazerPacket(
            status,
            transactionId ?? request.TransactionId,
            remainingPackets ?? request.RemainingPackets,
            request.ProtocolType,
            dataSize ?? request.DataSize,
            commandClass ?? request.CommandClass,
            commandId ?? request.CommandId,
            arguments ?? request.Arguments.ToArray(),
            crc: 0,
            reserved: 0);
    }
}

internal sealed class StatefulPerformanceTransport : IRazerTransport
{
    private int _writeCount;

    internal StatefulPerformanceTransport(
        RazerPerformanceMode mode,
        RazerCpuPerformanceLevel cpu,
        RazerGpuPerformanceLevel gpu,
        int fan1Rpm = 2000,
        int fan2Rpm = 2000)
    {
        Zone1Mode = mode;
        Zone2Mode = mode;
        CpuLevel = cpu;
        GpuLevel = gpu;
        Fan1Rpm = fan1Rpm;
        Fan2Rpm = fan2Rpm;
    }

    public RazerDeviceInfo DeviceInfo { get; } = new(
        @"\\?\hid#stateful-test",
        0x1532,
        0x029F,
        0x0001,
        0x0002,
        91);

    internal RazerPerformanceMode Zone1Mode { get; set; }

    internal RazerPerformanceMode Zone2Mode { get; set; }

    internal RazerFanMode Zone1FanMode { get; set; } = RazerFanMode.Auto;

    internal RazerFanMode Zone2FanMode { get; set; } = RazerFanMode.Auto;

    internal RazerCpuPerformanceLevel CpuLevel { get; set; }

    internal RazerGpuPerformanceLevel GpuLevel { get; set; }

    internal int Fan1Rpm { get; set; }

    internal int Fan2Rpm { get; set; }

    internal Queue<int> Fan1ReadSequence { get; } = [];

    internal Queue<int> Fan2ReadSequence { get; } = [];

    internal HashSet<int> FailWriteNumbers { get; } = [];

    internal HashSet<int> FailCallNumbers { get; } = [];

    /// <summary>
    /// Calls whose answer is empty: the question comes back as a success, without values.
    /// </summary>
    internal HashSet<int> EmptyAnswerCallNumbers { get; } = [];

    /// <summary>
    /// Calls whose answer belongs to a request of another program. An order still arrives.
    /// </summary>
    internal HashSet<int> ForeignAnswerCallNumbers { get; } = [];

    /// <summary>
    /// The answer to an earlier question that nobody waited for any more. The next call, other than
    /// one for the real fan speed, gets it in place of its own.
    /// </summary>
    internal byte[]? LateAnswer { get; set; }

    internal HashSet<int> CorruptWriteResponseNumbers { get; } = [];

    internal HashSet<int> IgnoreWriteNumbers { get; } = [];

    internal HashSet<int> WrongEchoWriteNumbers { get; } = [];

    internal HashSet<int> WrongZoneWriteNumbers { get; } = [];

    internal HashSet<int> WrongCommandWriteNumbers { get; } = [];

    internal HashSet<int> WrongTransactionWriteNumbers { get; } = [];

    internal HashSet<int> ShortWriteResponseNumbers { get; } = [];

    internal List<RazerPacket> Requests { get; } = [];

    /// <summary>
    /// The questions for the real fan speed. They stand in a list of their own, and
    /// <see cref="AfterRequest"/> does not see them: the service asks them when it has time, and
    /// many tests count the other requests.
    /// </summary>
    internal List<RazerPacket> FanSpeedRequests { get; } = [];

    /// <summary>What the fans really do, whatever they were told.</summary>
    internal int MeasuredFan1Rpm { get; set; } = 3800;

    internal int MeasuredFan2Rpm { get; set; } = 3700;

    /// <summary>Takes the place of the answer to such a question. It may throw.</summary>
    internal Func<RazerPacket, byte[]>? AnswerFanSpeed { get; set; }

    /// <summary>
    /// Invoked after each request is recorded, so a test can model the machine changing
    /// underneath an operation.
    /// </summary>
    internal Action<RazerPacket>? AfterRequest { get; set; }

    /// <summary>
    /// Another program holds fans in one fan mode, from the exchange after our first write of a
    /// performance mode until the first write that undoes it.
    /// </summary>
    /// <param name="mode">The performance mode of the change that is disturbed.</param>
    /// <param name="fanMode">The fan mode that the other program writes.</param>
    /// <param name="againAfterwards">Whether it does so once more after the undoing.</param>
    internal void DisturbTheChangeTo(
        RazerPerformanceMode mode,
        RazerFanMode fanMode,
        bool fan1,
        bool fan2,
        bool againAfterwards = false)
    {
        Action<RazerPacket>? first = AfterRequest;
        int modeWrites = 0;
        AfterRequest = packet =>
        {
            first?.Invoke(packet);
            bool writesMode =
                packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId;
            if (writesMode && (modeWrites > 0 || packet.Arguments[2] == mode.Value))
            {
                modeWrites++;
            }

            // Two writes make the change, and the next two undo it.
            bool disturbs = modeWrites == 2 || (modeWrites == 1 && !writesMode) ||
                (againAfterwards && modeWrites == 4 && !writesMode);
            if (disturbs && fan1)
            {
                Zone1FanMode = fanMode;
            }

            // The second write of the change would put this one back at once.
            if (disturbs && fan2 && !writesMode)
            {
                Zone2FanMode = fanMode;
            }
        };
    }

    internal IReadOnlyList<RazerPacket> WriteRequests => Requests
        .Where(packet => packet.CommandId is
            RazerCommands.SetFanRpmCommandId or
            RazerCommands.WriteBackPerformanceAndFanModeCommandId or
            RazerCommands.WriteBackPerformanceLevelCommandId)
        .ToArray();

    internal int WriteCount => _writeCount;

    public RazerTransportResponse Exchange(RazerTransportRequest request)
    {
        RazerPacket packet = RazerPacketCodec.DecodeHidFeatureReport(
            request.FeatureReport.Span);
        if (packet.CommandId == RazerCommands.GetMeasuredFanSpeedCommandId)
        {
            FanSpeedRequests.Add(packet);
            return new RazerTransportResponse(
                AnswerFanSpeed?.Invoke(packet) ?? GoodFanSpeedAnswer(packet));
        }

        Requests.Add(packet);
        AfterRequest?.Invoke(packet);
        bool isWrite = packet.CommandId is
            RazerCommands.SetFanRpmCommandId or
            RazerCommands.WriteBackPerformanceAndFanModeCommandId or
            RazerCommands.WriteBackPerformanceLevelCommandId;
        if (isWrite)
        {
            _writeCount++;
        }

        bool fail = FailCallNumbers.Contains(Requests.Count) ||
            (isWrite && FailWriteNumbers.Contains(_writeCount));
        if (isWrite && !fail && !IgnoreWriteNumbers.Contains(_writeCount))
        {
            ApplyWrite(packet);
        }

        byte[] arguments = EmptyAnswerCallNumbers.Contains(Requests.Count)
            ? packet.Arguments.ToArray()
            : CreateResponseArguments(packet);
        if (isWrite && WrongEchoWriteNumbers.Contains(_writeCount))
        {
            arguments[2] ^= 0x01;
        }
        if (isWrite && WrongZoneWriteNumbers.Contains(_writeCount))
        {
            arguments[1] = arguments[1] == (byte)RazerZone.Zone1
                ? (byte)RazerZone.Zone2
                : (byte)RazerZone.Zone1;
        }
        if (ForeignAnswerCallNumbers.Contains(Requests.Count))
        {
            return new RazerTransportResponse(
                RazerPacketCodec.EncodeHidFeatureReport(CreateForeignResponse(packet)));
        }
        if (LateAnswer is { } late)
        {
            LateAnswer = null;
            return new RazerTransportResponse(late);
        }

        RazerPacket response = ScriptedRazerTransport.CreateResponse(
            packet,
            status: fail
                ? (byte)RazerResponseStatus.Failure
                : (byte)RazerResponseStatus.Success,
            transactionId: isWrite && WrongTransactionWriteNumbers.Contains(_writeCount)
                ? (byte)(packet.TransactionId + 1)
                : null,
            commandId: isWrite && WrongCommandWriteNumbers.Contains(_writeCount)
                ? (byte)(packet.CommandId + 1)
                : null,
            dataSize: isWrite && ShortWriteResponseNumbers.Contains(_writeCount)
                ? (byte)2
                : null,
            arguments: arguments);
        byte[] report = RazerPacketCodec.EncodeHidFeatureReport(response);
        if (isWrite && CorruptWriteResponseNumbers.Contains(_writeCount))
        {
            report[89] ^= 0xFF;
        }

        return new RazerTransportResponse(report);
    }

    public void Dispose()
    {
    }

    /// <summary>The right answer to a question for the real fan speed.</summary>
    internal byte[] GoodFanSpeedAnswer(RazerPacket request)
    {
        byte[] arguments = request.Arguments.ToArray();
        int rpm = arguments[1] == (byte)RazerZone.Zone1 ? MeasuredFan1Rpm : MeasuredFan2Rpm;
        arguments[2] = checked((byte)(rpm / 100));
        return RazerPacketCodec.EncodeHidFeatureReport(
            ScriptedRazerTransport.CreateResponse(request, arguments: arguments));
    }

    /// <summary>Another program asked for the speed of a third fan, and is still waiting.</summary>
    internal static RazerPacket CreateForeignResponse(RazerPacket request) =>
        ScriptedRazerTransport.CreateResponse(
            request,
            status: (byte)RazerResponseStatus.Busy,
            transactionId: request.TransactionId == 0x80
                ? (byte)0x7F
                : (byte)(request.TransactionId ^ 0x80),
            commandId: RazerCommands.GetFanRpmCommandId,
            arguments: [0x00, 0x03, 0x11]);

    private void ApplyWrite(RazerPacket packet)
    {
        if (packet.CommandId == RazerCommands.SetFanRpmCommandId)
        {
            int rpm = packet.Arguments[2] * 100;
            if (packet.Arguments[1] == (byte)RazerZone.Zone1)
            {
                Fan1Rpm = rpm;
            }
            else
            {
                Fan2Rpm = rpm;
            }
        }
        else if (packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId)
        {
            var mode = new RazerPerformanceMode(packet.Arguments[2]);
            var fanMode = new RazerFanMode(packet.Arguments[3]);
            if (packet.Arguments[1] == (byte)RazerZone.Zone1)
            {
                Zone1Mode = mode;
                Zone1FanMode = fanMode;
            }
            else
            {
                Zone2Mode = mode;
                Zone2FanMode = fanMode;
            }
        }
        else if (packet.Arguments[1] == (byte)RazerPerformanceCluster.Cpu)
        {
            CpuLevel = new RazerCpuPerformanceLevel(packet.Arguments[2]);
        }
        else
        {
            GpuLevel = new RazerGpuPerformanceLevel(packet.Arguments[2]);
        }
    }

    private byte[] CreateResponseArguments(RazerPacket request)
    {
        byte[] arguments = request.Arguments.ToArray();
        if (request.CommandId == RazerCommands.GetFanRpmCommandId)
        {
            bool zone1 = request.Arguments[1] == (byte)RazerZone.Zone1;
            int rpm = zone1
                ? Fan1ReadSequence.Count > 0
                    ? Fan1ReadSequence.Dequeue()
                    : Fan1Rpm
                : Fan2ReadSequence.Count > 0
                    ? Fan2ReadSequence.Dequeue()
                    : Fan2Rpm;
            arguments[2] = checked((byte)(rpm / 100));
        }
        else if (request.CommandId == RazerCommands.GetPerformanceAndFanModeCommandId)
        {
            bool zone1 = request.Arguments[1] == (byte)RazerZone.Zone1;
            arguments[2] = zone1 ? Zone1Mode.Value : Zone2Mode.Value;
            arguments[3] = zone1 ? Zone1FanMode.Value : Zone2FanMode.Value;
        }
        else if (request.CommandId == RazerCommands.GetPerformanceBoostLevelCommandId)
        {
            arguments[2] = request.Arguments[1] == (byte)RazerPerformanceCluster.Cpu
                ? CpuLevel.Value
                : GpuLevel.Value;
        }

        return arguments;
    }
}

internal sealed class RecordingFanObservationDelay : IFanObservationDelay
{
    internal List<TimeSpan> Waits { get; } = [];

    public void Wait(TimeSpan duration)
    {
        Waits.Add(duration);
    }
}
