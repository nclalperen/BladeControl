namespace BladeControl.Razer;

/// <summary>
/// A handover that could not be finished, because an exchange did not come back and nothing more was
/// sent.
/// </summary>
/// <remarks>
/// Once that exchange is back, <see cref="FinishHandOver"/> sends what is missing. An order is never sent
/// twice for that, so each "Auto" that was sent since the handover began is remembered, also one that
/// got no answer.
/// </remarks>
public sealed partial class RazerClient
{
    /// <summary>The fans whose "Auto" was sent since the handover began, with or without an answer.</summary>
    private readonly HashSet<RazerZone> _autoWasSentTo = [];

    /// <summary>How many exchanges have not come back in time so far.</summary>
    private int _exchangesNotBack;

    /// <summary>True when something was not sent, or not finished, in the handover that goes on.</summary>
    private bool _handoverIsHeldUp;

    /// <summary>
    /// Which exchange holds up a handover, by <see cref="_exchangesNotBack"/>, or 0 when none is to be
    /// finished.
    /// </summary>
    private volatile int _heldUpBy;

    /// <summary>Whether an exchange has not come back yet. Nothing is sent meanwhile.</summary>
    public bool AnExchangeIsOut => _transport.HasOneOut;

    /// <summary>
    /// Whether the last handover was held up by an exchange that did not come back. True until
    /// <see cref="FinishHandOver"/> or a new handover got through.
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
    /// second time here.
    /// </remarks>
    internal FanAutoRecoveryResult FinishHandOver() => NotingWhatIsHeldUp(() =>
    {
        _triesLeftOfTheHandover = new TriesLeft(MoreTriesInOneHandover, null);
        return Within(_triesLeftOfTheHandover, SendAutoWhereNoneWasSent);
    });

    private FanAutoRecoveryResult SendAutoWhereNoneWasSent()
    {
        FanControlState? state = TryReadFanControlState();
        var operations = new List<FanControlOperationResult>(capacity: 2);
        RazerPerformanceMode mode =
            state?.OwnershipPerformanceMode ?? RazerPerformanceMode.Balanced;
        foreach (RazerZone zone in (RazerZone[])[RazerZone.Zone1, RazerZone.Zone2])
        {
            RazerModeReading? found = zone == RazerZone.Zone1 ? state?.Zone1Mode : state?.Zone2Mode;
            if (found?.FanMode == RazerFanMode.Auto || _autoWasSentTo.Contains(zone))
            {
                continue;
            }

            var operation = new FanControlOperation(
                zone == RazerZone.Zone1
                    ? FanControlOperationKind.SetAutoZone1
                    : FanControlOperationKind.SetAutoZone2,
                performanceMode: mode);
            try
            {
                operations.Add(new FanControlOperationResult(
                    operation,
                    true,
                    ExecuteFanOperation(operation),
                    null));
            }
            catch (Exception exception) when (IsOperationalFailure(exception))
            {
                operations.Add(new FanControlOperationResult(
                    operation,
                    false,
                    LastExchange(exception),
                    exception.Message));
            }
        }

        FanControlState? final = operations.Count == 0 ? state : TryReadFanControlState();
        bool succeeded = final?.IsKnownAuto == true;
        return new FanAutoRecoveryResult(
            succeeded,
            operations,
            final,
            succeeded
                ? "The exchange that was out is back, and both fans were read in Auto."
                : "FAN AUTO RESTORATION FAILED: the exchange that was out is back, but both fans " +
                  "were not read in Auto. No Auto SET was repeated.");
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
        }
    }

    /// <param name="endsAnEarlierOne">
    /// False for putting the performance state back. If that works, the fans may still be waiting.
    /// </param>
    private T NotingWhatIsHeldUp<T>(Func<T> handOver, bool endsAnEarlierOne = true)
    {
        _handoverIsHeldUp = false;
        try
        {
            return handOver();
        }
        finally
        {
            if (_handoverIsHeldUp || endsAnEarlierOne)
            {
                _heldUpBy = _handoverIsHeldUp ? _exchangesNotBack : 0;
            }
        }
    }
}
