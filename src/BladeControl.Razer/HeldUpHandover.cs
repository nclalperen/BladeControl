namespace BladeControl.Razer;

/// <summary>
/// A handover in which an exchange did not come back in time, or was not sent. So it may have ended
/// before a fan got its "Auto".
/// </summary>
/// <remarks>
/// <see cref="FinishHandOver"/> sends what is missing. An order that may have arrived is never sent
/// again for that, so each "Auto" that was sent since the handover began is remembered, also one that
/// got no answer.
/// </remarks>
public sealed partial class RazerClient
{
    private const string NoAutoWasRepeated = "No Auto SET was repeated.";
    private const string AutoWasRepeated = "An Auto SET was sent once more.";

    /// <summary>
    /// The fans whose "Auto" was sent since the handover began, with or without an answer. One that a
    /// look has proven not to have arrived does not count.
    /// </summary>
    private readonly HashSet<RazerZone> _autoWasSentTo = [];

    /// <summary>
    /// The fans for which a look has proven that since the handover began. The next "Auto" is their
    /// second one, and the last without a press.
    /// </summary>
    private readonly HashSet<RazerZone> _firstAutoWasLost = [];

    /// <summary>How many exchanges have not come back in time so far.</summary>
    private int _exchangesNotBack;

    /// <summary>True when an exchange of the handover that goes on was late or was not sent.</summary>
    private bool _handoverIsHeldUp;

    /// <summary>
    /// How many exchanges were late when a handover was held up, by <see cref="_exchangesNotBack"/>, or 0
    /// when none is to be finished.
    /// </summary>
    private volatile int _heldUpBy;

    /// <summary>Whether an exchange has not come back yet. Nothing is sent meanwhile.</summary>
    public bool AnExchangeIsOut => _transport.HasOneOut;

    /// <summary>
    /// Whether an exchange of the last handover did not come back in time, or was not sent. True until
    /// <see cref="FinishHandOver"/> or a new handover got through without that.
    /// </summary>
    public bool HandoverIsHeldUp => _heldUpBy != 0;

    /// <summary>The service ends: all exchanges from now on share one short limit.</summary>
    public void BeginTheEnd() => _transport.BeginTheEnd();

    /// <summary>
    /// Finishes a handover that was held up: looks who has the fans, and sends "Auto" to each that is
    /// not in Auto and was not sent one since the handover began.
    /// </summary>
    /// <remarks>
    /// If the look fails, the laptop has not said that it has the fans, so what was never sent is sent.
    /// One order that fails does not keep the other fan from getting its own: nobody may ask for a
    /// second time here. A foreign answer is looked into as in every handover.
    /// </remarks>
    internal FanAutoRecoveryResult FinishHandOver() => NotingWhatIsHeldUp(() =>
    {
        _triesLeftOfTheHandover = new TriesLeft(MoreTriesInOneHandover, null);
        return Within(_triesLeftOfTheHandover, SendAutoWhereNoneWasSent);
    });

    private FanAutoRecoveryResult SendAutoWhereNoneWasSent()
    {
        FanControlState? state = TryReadFanControlState();
        var orders = new List<FanControlOperation>(capacity: 2);

        // The order carries a mode. It keeps the one that is on. If the two halves differ, the half that
        // has its Auto already counts, because the laptop has the fans only when both agree.
        RazerPerformanceMode mode = state?.OwnershipPerformanceMode ??
            new[] { state?.Zone1Mode, state?.Zone2Mode }
                .FirstOrDefault(zone =>
                    zone is not null &&
                    zone.FanMode == RazerFanMode.Auto &&
                    zone.PerformanceMode.IsKnown)
                ?.PerformanceMode ??
            RazerPerformanceMode.Balanced;
        foreach (RazerZone zone in (RazerZone[])[RazerZone.Zone1, RazerZone.Zone2])
        {
            RazerModeReading? found = zone == RazerZone.Zone1 ? state?.Zone1Mode : state?.Zone2Mode;
            if (found?.FanMode == RazerFanMode.Auto || _autoWasSentTo.Contains(zone))
            {
                continue;
            }

            orders.Add(new FanControlOperation(
                zone == RazerZone.Zone1
                    ? FanControlOperationKind.SetAutoZone1
                    : FanControlOperationKind.SetAutoZone2,
                performanceMode: mode));
        }

        GivenBack given = GiveFansBack(orders, eachOnItsOwn: true);
        FanControlState? final = orders.Count == 0 ? state : TryReadFanControlState();
        bool succeeded = final?.IsKnownAuto == true;
        return new FanAutoRecoveryResult(
            succeeded,
            given.JudgedBy(final).Results,
            final,
            succeeded
                ? "The handover was finished, and both fans were read in Auto."
                : "FAN AUTO RESTORATION FAILED: the handover was finished, but both fans were not " +
                  $"read in Auto. {(WasRepeated(orders) ? AutoWasRepeated : NoAutoWasRepeated)}");
    }

    /// <summary>
    /// Forgets them, unless this is the same handover asked for again while the same exchange is still
    /// out.
    /// </summary>
    private void ForgetTheOrdersOfAnEarlierHandover()
    {
        if (_heldUpBy == 0 || _heldUpBy != _exchangesNotBack || !_transport.HasOneOut)
        {
            _autoWasSentTo.Clear();
            _firstAutoWasLost.Clear();
        }
    }

    /// <param name="endsAnEarlierOne">
    /// False for putting the performance state back. If that works, the fans may still be waiting.
    /// </param>
    private T NotingWhatIsHeldUp<T>(Func<T> handOver, bool endsAnEarlierOne = true)
    {
        bool wasForAHandover = _transport.IsForAHandover;
        _transport.IsForAHandover = true;
        _handoverIsHeldUp = false;
        try
        {
            return handOver();
        }
        finally
        {
            _transport.IsForAHandover = wasForAHandover;
            if (_handoverIsHeldUp || endsAnEarlierOne)
            {
                _heldUpBy = _handoverIsHeldUp ? _exchangesNotBack : 0;
            }
        }
    }
}
