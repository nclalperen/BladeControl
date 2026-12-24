using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using BladeControl.UI.Ipc;
using Microsoft.Win32.SafeHandles;

namespace BladeControl.UI.Services;

/// <summary>
/// Sees to it that one app is open for each signed-in user. Whoever holds the named pipe is the open
/// app; a new start asks it to come to the front, and ends if that worked.
/// </summary>
/// <remarks>
/// The app has the Stop button, so when in doubt it opens: a name that is taken never ends a start,
/// only the answer "yes" does.
/// </remarks>
public sealed class OneApp : IDisposable
{
    private const byte Yes = 1;
    private const byte No = 0;

    /// <summary>Enough for an app that is just starting, and short enough after a click.</summary>
    private static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan DefaultRetry = TimeSpan.FromSeconds(5);

    /// <summary>Short, because .NET goes on trying for all of it when the pipe is gone.</summary>
    private static readonly TimeSpan OneConnection = TimeSpan.FromMilliseconds(100);

    private readonly string _name;
    private readonly Func<CancellationToken, Task<bool>> _comeToFront;
    private readonly TimeSpan _limit;
    private readonly TimeSpan _retry;
    private readonly CancellationTokenSource _closing = new();
    private readonly object _gate = new();

    /// <summary>Null while another app has the name.</summary>
    private NamedPipeServerStream? _pipe;
    private bool _isDisposed;

    private OneApp(
        string name,
        Func<CancellationToken, Task<bool>> comeToFront,
        TimeSpan limit,
        TimeSpan retry)
    {
        _name = name;
        _comeToFront = comeToFront;
        _limit = limit;
        _retry = retry;
    }

    /// <summary>
    /// The name of the open app that this start would meet, or null for one that neither asks nor
    /// answers.
    /// </summary>
    public static string? NameFor(IEnumerable<string> arguments)
    {
        if (RuntimeClientFactory.IsDesignPreview(arguments))
        {
            return null;
        }

        try
        {
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            using Process process = Process.GetCurrentProcess();
            return Name(
                AppVersion.Own.Whole,
                process.SessionId,
                user.User?.Value ?? user.Name,
                new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator));
        }
        catch (Exception)
        {
            // Without a name it opens, as when nobody answers.
            return null;
        }
    }

    /// <summary>
    /// Another build is another app, so that the new one opens after an update. An app with
    /// administrator rights and one without may not talk to each other, so each has its own name.
    /// </summary>
    public static string Name(string build, int session, string user, bool isAdministrator) =>
        $"BladeControl.UI.{build}.{session}.{user}.{(isAdministrator ? "admin" : "user")}";

    /// <summary>
    /// Asks the open app, for at most <paramref name="limit"/>. Null means that it came to the front,
    /// so this start has to end.
    /// </summary>
    /// <param name="name">Null for a start that neither asks nor answers.</param>
    /// <param name="comeToFront">
    /// Shows this app's window when a later start asks, and says whether that worked. The token takes
    /// it back when nobody waits for it any more.
    /// </param>
    /// <param name="retry">How often an app that opened without the name tries to get it.</param>
    public static OneApp? Start(
        string? name,
        Func<CancellationToken, Task<bool>> comeToFront,
        TimeSpan? limit = null,
        TimeSpan? retry = null)
    {
        ArgumentNullException.ThrowIfNull(comeToFront);
        var app = new OneApp(
            name ?? string.Empty,
            comeToFront,
            limit ?? DefaultLimit,
            retry ?? DefaultRetry);
        if (name is null)
        {
            return app;
        }

        Task<bool> asking = Task.Run(app.AskAsync);
        if (asking.Wait(app._limit) && asking.Result)
        {
            return null;
        }

        _ = Task.Run(() => app.AnswerAsync(asking));
        return app;
    }

    /// <summary>Gives the name up at once, and waits for nothing: the window thread calls this.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _pipe?.Dispose();
            _pipe = null;
        }

        // What waits for the token goes on elsewhere, not on this thread.
        _ = _closing.CancelAsync();
    }

    /// <summary>Whether the open app came to the front.</summary>
    private async Task<bool> AskAsync()
    {
        using var time = new CancellationTokenSource(_limit);
        try
        {
            while (!time.IsCancellationRequested)
            {
                if (TryTakeName())
                {
                    return false;
                }

                if (await AskOnceAsync(time.Token).ConfigureAwait(false) is { } answer)
                {
                    if (!answer)
                    {
                        await TakeNameOfClosedAppAsync(time.Token).ConfigureAwait(false);
                    }

                    return answer;
                }
            }
        }
        catch (Exception)
        {
            // No answer in time, or something nobody thought of. Both mean that it opens.
        }

        return false;
    }

    /// <summary>Null when nobody could be asked: the app is just talking to another start, or gone.</summary>
    private async Task<bool?> AskOnceAsync(CancellationToken cancellationToken)
    {
        // Closed again before the next try for the name: a pipe lives as long as one of its ends.
        using var pipe = new NamedPipeClientStream(
            ".",
            _name,
            PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(OneConnection, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            // Windows lets only a few programs come to the front. This start may, after a click in the
            // Start menu, and passes that on.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint openApp))
            {
                _ = AllowSetForegroundWindow(openApp);
            }

            await pipe.WriteAsync(new byte[1], cancellationToken).ConfigureAwait(false);
            var answer = new byte[1];
            int length = await pipe.ReadAsync(answer, cancellationToken).ConfigureAwait(false);
            return length == 1 && answer[0] == Yes;
        }
        catch (IOException)
        {
            // It has closed.
            return false;
        }
    }

    /// <summary>
    /// The other end sees that a pipe is broken a moment before Windows has the name free again.
    /// </summary>
    private async Task TakeNameOfClosedAppAsync(CancellationToken cancellationToken)
    {
        for (int time = 0; time < 5 && !TryTakeName(); time++)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool TryTakeName()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return false;
            }

            try
            {
                _pipe ??= new NamedPipeServerStream(
                    _name,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                return true;
            }
            catch (Exception)
            {
                // Another app has it.
                return false;
            }
        }
    }

    private async Task AnswerAsync(Task asking)
    {
        CancellationToken closing = _closing.Token;
        try
        {
            // Ends with its own limit, and may still have taken the name.
            await asking.ConfigureAwait(false);
            while (!closing.IsCancellationRequested)
            {
                if (!TryTakeName())
                {
                    await Task.Delay(_retry, closing).ConfigureAwait(false);
                    continue;
                }

                NamedPipeServerStream? pipe = _pipe;
                if (pipe is not null && !await TryAnswerOneAsync(pipe, closing).ConfigureAwait(false))
                {
                    ReplacePipe(pipe);
                    await Task.Delay(OneConnection, closing).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // This app closes.
        }
    }

    /// <summary>False when this pipe cannot be used for another question.</summary>
    private async Task<bool> TryAnswerOneAsync(NamedPipeServerStream pipe, CancellationToken closing)
    {
        try
        {
            await pipe.WaitForConnectionAsync(closing).ConfigureAwait(false);
            await AnswerOneAsync(pipe, closing).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Whoever asked is gone, or this app closes.
        }

        try
        {
            // Also after a broken connection, or the pipe would never take another one.
            pipe.Disconnect();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task AnswerOneAsync(NamedPipeServerStream pipe, CancellationToken closing)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(closing);
        time.CancelAfter(_limit);
        if (await pipe.ReadAsync(new byte[1], time.Token).ConfigureAwait(false) == 0)
        {
            return;
        }

        // Nothing more is sent, so this ends when the other end closes: before the answer because it
        // has given up, after it because it has read it.
        Task<int> gone = pipe.ReadAsync(new byte[1], time.Token).AsTask();
        bool isInFront = await ComeToFrontAsync(gone, time).ConfigureAwait(false);
        await pipe.WriteAsync(new[] { isInFront ? Yes : No }, time.Token).ConfigureAwait(false);
        _ = await gone.ConfigureAwait(false);
    }

    private async Task<bool> ComeToFrontAsync(Task gone, CancellationTokenSource time)
    {
        try
        {
            Task<bool> showing = _comeToFront(time.Token);
            if (await Task.WhenAny(showing, gone).ConfigureAwait(false) == gone)
            {
                // Takes back a showing that still waits for the window thread.
                await time.CancelAsync().ConfigureAwait(false);
            }

            return await showing.WaitAsync(time.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>At once, so that no other start takes the name in between.</summary>
    private void ReplacePipe(NamedPipeServerStream pipe)
    {
        lock (_gate)
        {
            pipe.Dispose();
            _pipe = null;
            _ = TryTakeName();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint process);
}
