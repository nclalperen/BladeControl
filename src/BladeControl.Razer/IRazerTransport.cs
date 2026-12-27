using BladeControl.Razer.Protocol;

namespace BladeControl.Razer;

internal interface IRazerTransport : IDisposable
{
    RazerDeviceInfo DeviceInfo { get; }

    RazerTransportResponse Exchange(RazerTransportRequest request);

    /// <summary>
    /// Whether an exchange that has failed for its caller has not come back yet. Nothing is sent then.
    /// </summary>
    bool HasOneOut => false;

    /// <summary>
    /// Whether the exchanges now are for giving the fans back. At the end of the service a part of the
    /// time is kept for those.
    /// </summary>
    bool IsForAHandover
    {
        get => false;
        set
        {
        }
    }

    /// <summary>
    /// Whether the questions now are the look before a second "Auto", and every fan has been sent its
    /// first one. At the end of the service nothing has to be kept for a first one then.
    /// </summary>
    bool IsBeforeASecondAuto
    {
        get => false;
        set
        {
        }
    }

    /// <summary>The service ends. From now on all exchanges together have only a short time.</summary>
    void BeginTheEnd()
    {
    }
}

internal sealed class RazerTransportRequest
{
    private readonly byte[] _featureReport;

    internal RazerTransportRequest(RazerPacket packet)
    {
        RazerCommands.EnsureAllowed(packet);
        _featureReport = RazerPacketCodec.EncodeHidFeatureReport(packet);
        IsAQuestion = packet.CommandId >= 0x80;
    }

    internal ReadOnlyMemory<byte> FeatureReport => _featureReport;

    /// <summary>It reads and changes nothing. The highest bit of the command says so.</summary>
    internal bool IsAQuestion { get; }
}

internal sealed class RazerTransportResponse
{
    private readonly byte[] _featureReport;

    internal RazerTransportResponse(ReadOnlySpan<byte> featureReport)
    {
        if (featureReport.Length != RazerPacketCodec.HidFeatureReportLength)
        {
            throw new ArgumentException(
                $"The transport response must be exactly " +
                $"{RazerPacketCodec.HidFeatureReportLength} bytes.",
                nameof(featureReport));
        }

        _featureReport = featureReport.ToArray();
    }

    internal ReadOnlyMemory<byte> FeatureReport => _featureReport;
}
