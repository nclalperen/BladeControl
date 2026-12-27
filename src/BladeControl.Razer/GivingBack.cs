using BladeControl.Razer.Protocol;

namespace BladeControl.Razer;

/// <summary>
/// The two orders that give the fans back, one for each fan. They are the only orders that may be
/// sent a second time.
/// </summary>
/// <remarks>
/// <para>A foreign answer says nothing about the order it came for. So the other fan still gets its
/// order, and then BladeControl looks at the fan whose answer was foreign. If it is still in Manual
/// as before, the same order is sent once more. That can only give a fan back, never take one.</para>
/// <para>The same holds when <see cref="FinishHandOver"/> sends what was missing.</para>
/// <para>What was sent and answered here decides nothing. The caller reads the whole state
/// afterwards, and the fans count as given back only when both were read in Auto.</para>
/// </remarks>
public sealed partial class RazerClient
{
    private const string NoRetry = " No retry was attempted.";

    /// <summary>Gives both fans back, in the order of the plan.</summary>
    /// <param name="orders">One order with Auto for each fan.</param>
    /// <param name="eachOnItsOwn">
    /// Whether an order or a look that fails for one fan changes nothing for the other one.
    /// </param>
    private GivenBack GiveFansBack(
        IReadOnlyList<FanControlOperation> orders,
        bool eachOnItsOwn = false)
    {
        if (!eachOnItsOwn)
        {
            // It is a new handover.
            _firstAutoWasLost.Clear();
        }

        var results = new List<FanControlOperationResult>(capacity: 2 * orders.Count);
        var modesBefore = new int?[orders.Count];
        for (int index = 0; index < orders.Count; index++)
        {
            FanControlOperationResult result = TrySendAuto(orders[index]);
            results.Add(result);
            if (result.Succeeded)
            {
                continue;
            }

            if (!HadAForeignAnswer(result))
            {
                if (eachOnItsOwn)
                {
                    continue;
                }

                return new GivenBack(
                    results,
                    StoppedAtAFault: true,
                    index > 0 && !results[0].Succeeded
                        ? $"The answer to {orders[0].Description} belonged to another request."
                        : null);
            }

            modesBefore[index] = TakeOutLastKnownMode(orders[index]);
        }

        // Both orders come first, so that the second fan does not wait for a look at the first. One that
        // was refused before it was sent is still to come, and a look must not use up its time.
        bool nobodyWaits = orders.All(order =>
            _autoWasSentTo.Contains(ZoneOf(order)) || _firstAutoWasLost.Contains(ZoneOf(order)));
        string? stoppedBy = null;
        for (int index = 0; index < orders.Count; index++)
        {
            FanControlOperationResult first = results[index];
            if (first.Succeeded || !HadAForeignAnswer(first))
            {
                continue;
            }

            RazerZone zone = ZoneOf(first.Operation);
            if (eachOnItsOwn && _firstAutoWasLost.Contains(zone))
            {
                // This one was the second already. There is no third.
                continue;
            }

            LookAtAFan look;
            _transport.IsBeforeASecondAuto = nobodyWaits;
            try
            {
                look = LookWhetherAutoArrived(first.Operation, modesBefore[index], out stoppedBy);
            }
            finally
            {
                _transport.IsBeforeASecondAuto = false;
            }

            if (look == LookAtAFan.Failed && !eachOnItsOwn)
            {
                break;
            }

            if (look != LookAtAFan.StillInManual)
            {
                continue;
            }

            // The first one did not arrive. If the second one is refused before it is sent, the fan has
            // been sent none that counts, and FinishHandOver sends it.
            _ = _firstAutoWasLost.Add(zone);
            _ = _autoWasSentTo.Remove(zone);
            FanControlOperationResult second = TrySendAuto(first.Operation);
            if (_autoWasSentTo.Contains(zone))
            {
                results[index] = first with
                {
                    FailureReason = first.FailureReason?.Replace(
                        NoRetry,
                        " It was sent once more.",
                        StringComparison.Ordinal)
                };
            }

            second = second with
            {
                FailureReason = second.FailureReason?.Replace(
                    NoRetry,
                    string.Empty,
                    StringComparison.Ordinal)
            };
            results.Add(second);
            if (!second.Succeeded && !HadAForeignAnswer(second) && !eachOnItsOwn)
            {
                stoppedBy =
                    $"The second {second.Operation.Description} failed: {second.FailureReason}";
                break;
            }
        }

        return new GivenBack(results, StoppedAtAFault: false, stoppedBy);
    }

    /// <summary>Whether one of these orders was the second one for its fan, and was really sent.</summary>
    private bool WasRepeated(IEnumerable<FanControlOperation> orders) => orders.Any(order =>
        _firstAutoWasLost.Contains(ZoneOf(order)) && _autoWasSentTo.Contains(ZoneOf(order)));

    private FanControlOperationResult TrySendAuto(FanControlOperation order)
    {
        try
        {
            return new FanControlOperationResult(order, true, ExecuteFanOperation(order), null);
        }
        catch (Exception exception) when (IsOperationalFailure(exception))
        {
            return new FanControlOperationResult(
                order,
                false,
                LastExchange(exception),
                exception.Message);
        }
    }

    /// <summary>
    /// What was known of the mode of a fan before an order with a foreign answer, or null. From here
    /// on an empty answer about that fan is asked about once more, until an answer has shown where it
    /// is: the order may not have arrived.
    /// </summary>
    private int? TakeOutLastKnownMode(FanControlOperation order)
    {
        (byte CommandId, byte Selector) key =
            (RazerCommands.GetPerformanceAndFanModeCommandId, (byte)ZoneOf(order));
        int? modeBefore = _lastKnown.TryGetValue(key, out int values) && values != NotKnown
            ? values >> 8
            : null;
        if (values == 0)
        {
            _lastKnown[key] = NotKnown;
        }

        return modeBefore;
    }

    /// <summary>Asks one fan for its mode, after a foreign answer to its order with Auto.</summary>
    /// <remarks>
    /// "Given back in Balanced" and an answer without values read the same. So that is asked about
    /// once more, whatever was known before, and the second answer counts.
    /// </remarks>
    /// <param name="modeBefore">The mode that was last known there before the order, or null.</param>
    /// <param name="fault">What the look failed with, if not with a foreign answer.</param>
    private LookAtAFan LookWhetherAutoArrived(
        FanControlOperation order,
        int? modeBefore,
        out string? fault)
    {
        RazerZone zone = ZoneOf(order);
        RazerModeReading found;
        fault = null;
        _fanObservationDelay.Wait(WaitsBeforeAskingAgain[0]);
        try
        {
            found = GetPerformanceAndFanMode(zone, believeEmpty: true);
            if (IsEmptyOrBalancedAuto(found))
            {
                found = GetPerformanceAndFanMode(zone, believeEmpty: true);
                if (IsEmptyOrBalancedAuto(found))
                {
                    _lastKnown[(RazerCommands.GetPerformanceAndFanModeCommandId, (byte)zone)] = 0;
                }
            }
        }
        catch (Exception exception) when (IsOperationalFailure(exception))
        {
            if (LastExchange(exception)?.AnswersAnotherRequest == true)
            {
                return LookAtAFan.NothingToSend;
            }

            fault = $"The look at fan {(byte)zone} failed: {exception.Message}";
            return LookAtAFan.Failed;
        }

        // The order carries a mode. If somebody has chosen another one meanwhile, sending it again
        // would undo that, so the fan is left as it is. The mode from before the order is not
        // always the one in the order: after a failed fan write of Dynamic that one is Balanced.
        bool modeIsAsBefore = found.PerformanceMode.IsKnown &&
            (found.PerformanceMode == order.PerformanceMode ||
             found.PerformanceMode.Value == modeBefore);
        return found.FanMode == RazerFanMode.Manual && modeIsAsBefore
            ? LookAtAFan.StillInManual
            : LookAtAFan.NothingToSend;
    }

    private static RazerZone ZoneOf(FanControlOperation order) =>
        order.Kind == FanControlOperationKind.SetAutoZone1 ? RazerZone.Zone1 : RazerZone.Zone2;

    private static bool IsEmptyOrBalancedAuto(RazerModeReading reading) =>
        reading.PerformanceMode == RazerPerformanceMode.Balanced &&
        reading.FanMode == RazerFanMode.Auto;

    private static bool HadAForeignAnswer(FanControlOperationResult result) =>
        result.Exchange?.AnswersAnotherRequest == true;

    private enum LookAtAFan
    {
        /// <summary>The order did not arrive.</summary>
        StillInManual,

        /// <summary>The laptop has the fan, or the look cannot tell.</summary>
        NothingToSend,

        /// <summary>The look failed, and not because of a foreign answer.</summary>
        Failed
    }

    /// <summary>What was sent to give the fans back, before the whole state is read.</summary>
    /// <param name="Results">Every order, with a second one after both first ones.</param>
    /// <param name="StoppedAtAFault">
    /// Whether one of the first orders failed in another way than by a foreign answer. Then
    /// giving back has failed, whatever is read afterwards.
    /// </param>
    /// <param name="AlsoToSay">
    /// One more sentence for the reason, when more than one answer was odd. Otherwise null.
    /// </param>
    private sealed record GivenBack(
        IReadOnlyList<FanControlOperationResult> Results,
        bool StoppedAtAFault,
        string? AlsoToSay)
    {
        /// <summary>The order to name as the reason. A fault that ended it comes first.</summary>
        internal FanControlOperationResult? Failure => StoppedAtAFault
            ? Results[^1]
            : Results.FirstOrDefault(result => !result.Succeeded);

        internal string Explain(string reason) =>
            AlsoToSay is null ? reason : $"{reason.TrimEnd('.')}. {AlsoToSay}";

        /// <summary>
        /// The same after the full read. An order has not failed if its fan was read in Auto,
        /// whatever its answer was.
        /// </summary>
        internal GivenBack JudgedBy(FanControlState? state) => StoppedAtAFault || state is null
            ? this
            : this with
            {
                Results = Results
                    .Select(result => IsInAuto(state, result.Operation)
                        ? result with { Succeeded = true, FailureReason = null }
                        : result)
                    .ToArray()
            };

        private static bool IsInAuto(FanControlState state, FanControlOperation order) =>
            (ZoneOf(order) == RazerZone.Zone1 ? state.Zone1Mode : state.Zone2Mode).FanMode ==
            RazerFanMode.Auto;
    }
}
