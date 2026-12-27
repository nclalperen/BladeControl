using BladeControl.Service;
using BladeControl.Stress;

namespace BladeControl.Cli;

internal static partial class Program
{
    /// <summary>For the programs of BladeControl only, so the help does not name it.</summary>
    private const string StressChildCommand = "stress-child";

    /// <summary>For so long the service may take to name the limits before the start.</summary>
    private static readonly TimeSpan MarksWithin = TimeSpan.FromSeconds(3);

    private static int RunStressCommand(string[] args)
    {
        // Ctrl+C only asks for the end here. Closing the window ends this process, and with it the
        // child: Windows closes the job it is in.
        bool isStopAsked = false;
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            Volatile.Write(ref isStopAsked, true);
        };
        Console.CancelKeyPress += handler;
        try
        {
            var command = new StressCommand(
                () => StressOwner.Start(
                    Path.Combine(AppContext.BaseDirectory, "BladeControl.Cli.exe"),
                    [StressChildCommand],
                    StressVersion.Own),
                ReadStressMarks,
                () => Volatile.Read(ref isStopAsked),
                TimeProvider.System,
                Thread.Sleep,
                Console.Out,
                Console.Error);
            return command.Run(args);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    /// <summary>
    /// The hidden half of <c>stress</c>: the process with the load. It listens to its owner on its
    /// input, and does nothing without a valid order.
    /// </summary>
    internal static int RunStressChild(string[] args, bool hasOwner, TextWriter error)
    {
        if (args.Length > 0 || !hasOwner)
        {
            error.WriteLine(
                "This command belongs to BladeControl itself and does nothing by hand. " +
                "To put load on the laptop: BladeControl.Cli stress --help");
            return 2;
        }

        StressChild.RunInThisProcess(new NamedPipeRuntimeIpcClient());
        return 0;
    }

    /// <summary>Null when the service does not say. The test itself then tells why.</summary>
    private static StressMarks? ReadStressMarks()
    {
        using var cancellation = new CancellationTokenSource(MarksWithin);
        try
        {
            var service = new StressService(new NamedPipeRuntimeIpcClient(), TimeProvider.System);
            return StressMarks.AskAsync(service, cancellation.Token)
                .WaitAsync(MarksWithin)
                .GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
