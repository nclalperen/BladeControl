using System.Reflection;
using System.Windows.Threading;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// Closing the app cancels whatever it is still reading. That is no failure, so nothing may reach
/// the UI thread as an unhandled exception, which would end the app as a crash. Every real failure
/// still does.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CleanCloseTests
{
    /// <param name="command">What was pressed last.</param>
    /// <param name="held">The request that gets no answer before the app closes.</param>
    /// <param name="atOnce">
    /// True for the order of the real app, which shuts down as soon as the connection has ended.
    /// False to wait until the command has ended as well, so that nothing depends on who is faster.
    /// </param>
    [DataTestMethod]
    [DataRow("Refresh diagnostics", nameof(IRuntimeUiClient.GetDoctorAsync), true)]
    [DataRow("Refresh diagnostics", nameof(IRuntimeUiClient.GetDoctorAsync), false)]
    [DataRow("Refresh performance", nameof(IRuntimeUiClient.GetPerformanceStateAsync), true)]
    [DataRow("Refresh performance", nameof(IRuntimeUiClient.GetPerformanceStateAsync), false)]
    [DataRow("Fixed", nameof(IRuntimeUiClient.GetPerformanceStateAsync), true)]
    [DataRow("Fixed", nameof(IRuntimeUiClient.GetPerformanceStateAsync), false)]
    [DataRow("Fixed", nameof(IRuntimeUiClient.ApplyFanProfileAsync), true)]
    [DataRow("Fixed", nameof(IRuntimeUiClient.ApplyFanProfileAsync), false)]
    [DataRow("Try again", nameof(IRuntimeUiClient.SetRecordAsync), true)]
    [DataRow("Try again", nameof(IRuntimeUiClient.SetRecordAsync), false)]
    public void ClosingDuringAReadEndsQuietly(string command, string held, bool atOnce)
    {
        List<Exception> unhandled = OnUiThread(async () =>
        {
            IRuntimeUiClient client = DispatchProxy.Create<IRuntimeUiClient, HoldingClient>();
            var holding = (HoldingClient)client;
            holding.Service.Status = holding.Service.Status with
            {
                // Only then "Try again" is there.
                Record = new RecordStatus(true, false, WhyNot: RecordStatus.DiskFull)
            };
            var shell = new ShellViewModel(
                new RuntimeConnection(client, new WpfUiDispatcher(Dispatcher.CurrentDispatcher)),
                new UiSettings { MinimizeToTray = false },
                isDesignPreview: false);
            AsyncRelayCommand pressed = command switch
            {
                "Refresh diagnostics" => shell.Diagnostics.RefreshDiagnosticsCommand,
                "Refresh performance" => shell.Performance.RefreshCommand,
                "Try again" => shell.Settings.Record.TryAgainCommand,
                _ => shell.FansThermal.ApplyFixedCommand
            };
            shell.Start();

            // The report is the last thing the first poll reads.
            await UntilAsync(() => shell.Connection.Doctor is not null && pressed.CanExecute(null));

            holding.Held = held;
            pressed.Execute(null);
            await UntilAsync(() => holding.IsHolding);
            Assert.IsTrue(pressed.IsRunning);

            // From here on as App.RequestExit does it.
            await shell.DisposeAsync();
            if (!atOnce)
            {
                await UntilAsync(() => !pressed.IsRunning);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
        });

        Assert.AreEqual(0, unhandled.Count, string.Join(Environment.NewLine, unhandled));
    }

    [TestMethod]
    public void ARealFailureOfACommandIsStillSeen()
    {
        var failure = new InvalidOperationException("A real failure.");
        AssertIsSeen(failure);
    }

    /// <summary>Nobody asked for it, so it does not come from closing the app.</summary>
    [TestMethod]
    public void ACancellationNobodyAskedForIsStillSeen()
    {
        using var open = new CancellationTokenSource();
        AssertIsSeen(new OperationCanceledException());
        AssertIsSeen(new OperationCanceledException(open.Token));
    }

    /// <summary>
    /// A command that was under way reads the laptop again on the UI thread, while the connection
    /// is closed on another one. What it gets then is a cancelled read too.
    /// </summary>
    [TestMethod]
    public async Task ACancelledReadStaysOneAfterTheConnectionIsClosed()
    {
        using var closing = new CancellationTokenSource();
        var client = new NamedPipeRuntimeUiClient();
        closing.Cancel();
        client.Dispose();

        OperationCanceledException cancelled =
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(
                () => client.GetPerformanceStateAsync(closing.Token));
        Assert.AreEqual(closing.Token, cancelled.CancellationToken);

        // Without a cancellation it is still a mistake to use it.
        await Assert.ThrowsExceptionAsync<ObjectDisposedException>(
            () => client.GetPerformanceStateAsync(CancellationToken.None));
    }

    private static void AssertIsSeen(Exception failure)
    {
        List<Exception> unhandled = OnUiThread(async () =>
        {
            var command = new AsyncRelayCommand(async () =>
            {
                await Task.Yield();
                throw failure;
            });
            command.Execute(null);
            await UntilAsync(() => !command.IsRunning);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.IsTrue(command.CanExecute(null));
        });

        CollectionAssert.AreEqual(new[] { failure }, unhandled);
    }

    /// <summary>
    /// Runs a script on a UI thread of its own, shuts that thread's queue down the way
    /// <c>Application.Shutdown</c> does, and returns what would have ended the app as a crash.
    /// </summary>
    private static List<Exception> OnUiThread(Func<Task> script)
    {
        var unhandled = new List<Exception>();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, e) =>
            {
                unhandled.Add(e.Exception);
                e.Handled = true;
            };
            Action run = async () =>
            {
                try
                {
                    await script();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                _ = dispatcher.BeginInvoke(new Action(dispatcher.InvokeShutdown));
            };
            dispatcher.BeginInvoke(run);
            Dispatcher.Run();
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "The UI thread did not end.");
        Assert.IsNull(failure, failure?.ToString());
        return unhandled;
    }

    /// <summary>Waits without leaving the UI thread.</summary>
    private static async Task UntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.IsTrue(DateTime.UtcNow < deadline, "Timed out waiting on the UI thread.");
            await Task.Delay(10);
        }
    }

    /// <summary>The sample service, except that one kind of request is never answered.</summary>
    public class HoldingClient : DispatchProxy
    {
        private static readonly MethodInfo NeverAnswerMethod = typeof(HoldingClient).GetMethod(
            nameof(NeverAnswerAsync),
            BindingFlags.NonPublic | BindingFlags.Static)!;

        private volatile bool _isHolding;

        internal FakeRuntimeUiClient Service { get; } = new();

        /// <summary>The name of the request that gets no answer from now on.</summary>
        public string? Held { get; set; }

        public bool IsHolding => _isHolding;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name != Held)
            {
                return targetMethod.Invoke(
                    Service,
                    BindingFlags.DoNotWrapExceptions,
                    binder: null,
                    args,
                    culture: null);
            }

            _isHolding = true;
            return NeverAnswerMethod
                .MakeGenericMethod(targetMethod.ReturnType.GenericTypeArguments)
                .Invoke(null, [args![^1]]);
        }

        private static async Task<T> NeverAnswerAsync<T>(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("A wait without an end has ended.");
        }
    }
}
