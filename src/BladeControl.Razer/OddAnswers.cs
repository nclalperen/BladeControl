using BladeControl.Razer.Protocol;

namespace BladeControl.Razer;

/// <summary>
/// What the client does with an odd answer to a question. An order is never sent twice, with one
/// exception: the order that gives a fan back, see <see cref="GiveFansBack"/>.
/// </summary>
/// <remarks>
/// <para>A <b>foreign</b> answer belongs to another request, normally of another program that talked
/// to the laptop at the same moment. It says nothing about our question, so that is asked again, a little
/// later and with a new number. Every other fault is refused at once.</para>
/// <para>An <b>empty</b> answer is our question itself, marked as a success, without values. It
/// passes every check and reads as Balanced and Auto, or as the level Low. Those can also be true,
/// so it is only asked about again when the laptop was last known to be in something else. The
/// second answer counts.</para>
/// </remarks>
public sealed partial class RazerClient
{
    /// <summary>How often one question may be asked again after a foreign answer.</summary>
    internal const int MoreTries = 2;

    /// <summary>The same for all questions of one fan write together.</summary>
    internal const int MoreTriesInOneFanWrite = 4;

    /// <summary>The same for one reading of the whole state.</summary>
    internal const int MoreTriesInOneLook = 4;

    /// <summary>The same for one handover, with the performance state that is put back.</summary>
    internal const int MoreTriesInOneHandover = 12;

    private static readonly TimeSpan[] WaitsBeforeAskingAgain =
    [
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(40)
    ];

    /// <summary>
    /// The values that the laptop last gave in an answer with values, or took from us. The key is
    /// the question and its zone or chip. <see cref="NotKnown"/> stands for none.
    /// </summary>
    private readonly Dictionary<(byte CommandId, byte Selector), int> _lastKnown = [];

    /// <summary>
    /// Not 0, so that an empty answer is asked about once more, and no value that the laptop can give.
    /// </summary>
    private const int NotKnown = -1;

    /// <summary>What is left for the operation that is going on, or null without a limit.</summary>
    private TriesLeft? _triesLeft;

    /// <summary>What the last handover has left for putting the performance state back.</summary>
    private TriesLeft? _triesLeftOfTheHandover;

    /// <summary>
    /// Gives the fans back. All questions in it, and those of the next <see cref="PutBack"/>, share
    /// one limit.
    /// </summary>
    public T HandOver<T>(Func<T> handOver)
    {
        ArgumentNullException.ThrowIfNull(handOver);
        ForgetTheOrdersOfAnEarlierHandover();
        _triesLeftOfTheHandover = new TriesLeft(MoreTriesInOneHandover, null);
        return NotingWhatIsHeldUp(() => Within(_triesLeftOfTheHandover, handOver));
    }

    /// <summary>
    /// Puts the performance state back after a <see cref="HandOver"/>, with what that has left.
    /// </summary>
    public T PutBack<T>(Func<T> putBack)
    {
        ArgumentNullException.ThrowIfNull(putBack);
        return NotingWhatIsHeldUp(() => Within(
            _triesLeftOfTheHandover ?? new TriesLeft(MoreTriesInOneHandover, null),
            putBack), endsAnEarlierOne: false);
    }

    /// <summary>Asks the laptop, and again after a foreign answer.</summary>
    /// <param name="createQuestion">Makes the question for one transaction ID.</param>
    /// <param name="moreTries">
    /// How often it may be asked again, from 0 to <see cref="MoreTries"/>. 0 is for readings that
    /// nothing depends on.
    /// </param>
    internal (RazerPacket Response, RazerExchangeTrace Exchange) Ask(
        Func<byte, RazerPacket> createQuestion,
        byte expectedSelector,
        string selectorName,
        byte minimumResponseDataSize,
        int moreTries = MoreTries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(moreTries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(moreTries, MoreTries);

        var foreign = new List<RazerExchangeTrace>();
        while (true)
        {
            RazerPacket question = createQuestion(_transactionIds.NextTransactionId());
            RazerPacket answer;
            RazerExchangeTrace exchange;
            try
            {
                (answer, exchange) = Exchange(question, expectedSelector, selectorName);
                if (!exchange.AnswersAnotherRequest)
                {
                    ValidateResponse(
                        question,
                        answer,
                        expectedSelector,
                        selectorName,
                        minimumResponseDataSize,
                        exchange);
                    return (answer, exchange);
                }
            }
            catch (RazerProtocolException exception) when (foreign.Count > 0)
            {
                throw new RazerProtocolException(
                    exception.Message,
                    [.. foreign, .. exception.Exchanges],
                    exception);
            }

            foreign.Add(exchange);
            if (foreign.Count > moreTries || _triesLeft?.TryTake() == false)
            {
                string times = foreign.Count == 1 ? "once" : $"{foreign.Count} times";
                throw new RazerProtocolException(
                    $"Response validation failed for command 0x{question.CombinedCommand:X4}: " +
                    $"answer to another request, asked {times}. Last transaction ID expected " +
                    $"0x{question.TransactionId:X2}, received 0x{answer.TransactionId:X2}.",
                    foreign);
            }

            _fanObservationDelay.Wait(WaitsBeforeAskingAgain[foreign.Count - 1]);
        }
    }

    /// <summary>
    /// Asks for values, and once more when the answer is empty although something else was known.
    /// </summary>
    /// <param name="believeEmpty">
    /// Whether an empty answer is given back as it is, for callers that ask again themselves.
    /// </param>
    private (RazerPacket Response, RazerExchangeTrace Exchange) AskForValues(
        Func<byte, RazerPacket> createQuestion,
        byte selector,
        string selectorName,
        byte minimumResponseDataSize,
        bool believeEmpty)
    {
        (RazerPacket answer, RazerExchangeTrace exchange) =
            Ask(createQuestion, selector, selectorName, minimumResponseDataSize);
        (byte CommandId, byte Selector) key = (answer.CommandId, selector);
        int values = ValuesOf(answer);
        if (values != 0)
        {
            _lastKnown[key] = values;
            return (answer, exchange);
        }

        if (believeEmpty || _lastKnown.GetValueOrDefault(key) == 0)
        {
            return (answer, exchange);
        }

        try
        {
            (answer, exchange) =
                Ask(createQuestion, selector, selectorName, minimumResponseDataSize);
        }
        catch (RazerProtocolException exception)
        {
            throw new RazerProtocolException(
                $"{exception.Message} The second question failed; the first answer had no values.",
                [exchange, .. exception.Exchanges],
                exception);
        }

        _lastKnown[key] = ValuesOf(answer);
        return (answer, exchange);
    }

    /// <summary>Remembers what an order has set, once the laptop has confirmed it.</summary>
    private void RememberOrder(RazerPacket order)
    {
        byte? question = order.CommandId switch
        {
            RazerCommands.WriteBackPerformanceAndFanModeCommandId =>
                RazerCommands.GetPerformanceAndFanModeCommandId,
            RazerCommands.WriteBackPerformanceLevelCommandId =>
                RazerCommands.GetPerformanceBoostLevelCommandId,
            _ => null
        };
        if (question is { } commandId)
        {
            _lastKnown[(commandId, order.Arguments[1])] = ValuesOf(order);
        }
    }

    /// <summary>The mode and the fan mode, or the level. 0 when there is nothing in them.</summary>
    private static int ValuesOf(RazerPacket packet) =>
        (packet.Arguments[2] << 8) | (packet.DataSize > 3 ? packet.Arguments[3] : 0);

    private T WithAtMost<T>(int moreTries, Func<T> questions) =>
        Within(new TriesLeft(moreTries, _triesLeft), questions);

    private T Within<T>(TriesLeft triesLeft, Func<T> questions)
    {
        TriesLeft? outer = _triesLeft;
        _triesLeft = triesLeft;
        try
        {
            return questions();
        }
        finally
        {
            _triesLeft = outer;
        }
    }

    /// <summary>
    /// Counts down the extra questions of one operation, and of the one it is a part of.
    /// </summary>
    private sealed class TriesLeft(int count, TriesLeft? outer)
    {
        private int _count = count;

        internal bool TryTake()
        {
            if (_count == 0 || outer?.TryTake() == false)
            {
                return false;
            }

            _count--;
            return true;
        }
    }
}
