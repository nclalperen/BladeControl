using BladeControl.Razer.Protocol;

namespace BladeControl.Razer;

public sealed partial class RazerClient
{
    /// <summary>Asks how fast one fan really turns: one GET 0x0D88 exchange.</summary>
    /// <remarks>
    /// <para>Unlike <see cref="GetFanRpm"/>, which gives back the speed that was last asked for,
    /// this one moves with the fan. The laptop answers in steps of 100 RPM.</para>
    /// <para>For showing only, so it is asked once, whatever comes back: a lost number costs
    /// nothing, and a second exchange would take time from cooling. A wrong answer throws, also one
    /// that belongs to another request. One without a value reads as 0.</para>
    /// </remarks>
    /// <returns>The speed in RPM.</returns>
    public int ReadMeasuredFanSpeed(RazerZone zone)
    {
        (RazerPacket response, _) = Ask(
            transactionId => RazerCommands.CreateGetMeasuredFanSpeed(transactionId, zone),
            expectedSelector: (byte)zone,
            selectorName: "zone",
            minimumResponseDataSize: 3,
            moreTries: 0);

        return response.Arguments[2] * 100;
    }
}
