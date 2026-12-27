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
/// <para>What was sent and answered here decides nothing. The caller reads the whole state
/// afterwards, and the fans count as given back only when both were read in Auto.</para>
/// </remarks>
public sealed partial class RazerClient
{
    private const string NoRetry = " No retry was attempted.";

    /// <summary>Gives both fans back, in the order of the plan.</summary>
    /// <param name="orders">One order with Auto for each fan.</param>
    private GivenBack GiveFansBack(IReadOnlyList<FanControlOperation> orders)
    {
        var results = new List<FanControlOperationResult>(capacity: 2 * orders.Count);
        foreach (FanControlOperation order in orders)
        {
            FanControlOperationResult result = TrySendAuto(order);
            results.Add(result);
            if (!result.Succeeded && !HadAForeignAnswer(result))
            {
                return new GivenBack(results, StoppedAtAFault: true);
            }
        }

        // Both orders come first, so that the second fan does not wait for a look at the first.
        for (int index = 0; index < orders.Count; index++)
        {
            FanControlOperationResult first = results[index];
            if (first.Succeeded)
            {
                continue;
            }

            LookAtAFan look = LookWhetherAutoArrived(first.Operation);
            if (look == LookAtAFan.Failed)
            {
                break;
            }

            if (look != LookAtAFan.StillInManual)
            {
                continue;
            }

            results[index] = first with
            {
                FailureReason = first.FailureReason?.Replace(
                    NoRetry,
                    " It was sent once more.",
                    StringComparison.Ordinal)
            };
            FanControlOperationResult second = TrySendAuto(first.Operation);
            results.Add(second);
            if (!second.Succeeded && !HadAForeignAnswer(second))
            {
                break;
            }
        }

        return new GivenBack(results, StoppedAtAFault: false);
    }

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

    /// <summary>Asks one fan for its mode, after a foreign answer to its order with Auto.</summary>
    /// <remarks>
    /// "Given back in Balanced" and an answer without values read the same. So that is asked about
    /// once more, whatever was known before, and the second answer counts.
    /// </remarks>
    private LookAtAFan LookWhetherAutoArrived(FanControlOperation order)
    {
        RazerZone zone = order.Kind == FanControlOperationKind.SetAutoZone1
            ? RazerZone.Zone1
            : RazerZone.Zone2;
        (byte CommandId, byte Selector) key =
            (RazerCommands.GetPerformanceAndFanModeCommandId, (byte)zone);

        // Taken out first, because the look puts its own answer there.
        int? knownBefore = _lastKnown.TryGetValue(key, out int values) ? values >> 8 : null;
        RazerModeReading found;
        _fanObservationDelay.Wait(WaitsBeforeAskingAgain[0]);
        try
        {
            found = GetPerformanceAndFanMode(zone, believeEmpty: true);
            if (IsEmptyOrBalancedAuto(found))
            {
                found = GetPerformanceAndFanMode(zone, believeEmpty: true);
                if (IsEmptyOrBalancedAuto(found))
                {
                    _lastKnown[key] = 0;
                }
            }
        }
        catch (Exception exception) when (IsOperationalFailure(exception))
        {
            return LastExchange(exception)?.AnswersAnotherRequest == true
                ? LookAtAFan.NothingToSend
                : LookAtAFan.Failed;
        }

        // The order carries a mode. If somebody has chosen another one meanwhile, sending it again
        // would undo that, so the fan is left as it is. The mode from before the order is not
        // always the one in the order: after a failed fan write of Dynamic that one is Balanced.
        bool modeIsAsBefore = found.PerformanceMode.IsKnown &&
            (found.PerformanceMode == order.PerformanceMode ||
             found.PerformanceMode.Value == knownBefore);
        return found.FanMode == RazerFanMode.Manual && modeIsAsBefore
            ? LookAtAFan.StillInManual
            : LookAtAFan.NothingToSend;
    }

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
    private sealed record GivenBack(
        IReadOnlyList<FanControlOperationResult> Results,
        bool StoppedAtAFault)
    {
        internal FanControlOperationResult? FirstFailure =>
            Results.FirstOrDefault(result => !result.Succeeded);

        /// <summary>
        /// The same orders once both fans were read in Auto. None of them has failed then, whatever
        /// its answer was.
        /// </summary>
        internal IReadOnlyList<FanControlOperationResult> Confirmed() => Results
            .Select(result => result with { Succeeded = true, FailureReason = null })
            .ToArray();
    }
}
