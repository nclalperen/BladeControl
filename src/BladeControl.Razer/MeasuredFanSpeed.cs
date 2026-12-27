using BladeControl.Razer.Protocol;

namespace BladeControl.Razer;

public sealed partial class RazerClient
{
    /// <summary>Asks how fast one fan really turns: one GET 0x0D88 exchange.</summary>
    /// <remarks>
    /// <para>Unlike <see cref="GetFanRpm"/>, which gives back the speed that was last asked for,
    /// this one moves with the fan. The laptop answers in steps of 100 RPM.</para>
    /// <para>For showing only. A wrong answer throws like that of any other read and is not asked
    /// for again: a lost number costs nothing, and a second exchange would take time from
    /// cooling.</para>
    /// </remarks>
    /// <returns>The speed in RPM.</returns>
    public int ReadMeasuredFanSpeed(RazerZone zone)
    {
        byte transactionId = _transactionIds.NextTransactionId();
        RazerPacket request = RazerCommands.CreateGetMeasuredFanSpeed(transactionId, zone);
        (RazerPacket response, _) = ExchangeAndValidate(
            request,
            expectedSelector: (byte)zone,
            selectorName: "zone",
            minimumResponseDataSize: 3);

        return response.Arguments[2] * 100;
    }
}
