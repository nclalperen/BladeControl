using System.Windows.Threading;

namespace BladeControl.UI.Stress;

/// <summary>Calls <see cref="StressTest.Beat"/> twice a second, for as long as the test needs it.</summary>
/// <remarks>
/// On the window's own thread and on no other: when the window hangs, nothing beats, and the child ends
/// the test by itself. A tick that comes late is one beat. The missed ones are not made up for.
/// </remarks>
public sealed class StressTimer : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly StressTest _test;
    private readonly DispatcherTimer _timer;

    /// <param name="test">The test to keep going.</param>
    /// <param name="dispatcher">The window's thread.</param>
    public StressTimer(StressTest test, Dispatcher dispatcher)
    {
        _test = test ?? throw new ArgumentNullException(nameof(test));
        ArgumentNullException.ThrowIfNull(dispatcher);
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = Interval };
        _timer.Tick += OnTick;
        _test.Changed += Follow;
        Follow();
    }

    public bool IsRunning => _timer.IsEnabled;

    public void Dispose()
    {
        _test.Changed -= Follow;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs args)
    {
        _test.Beat();
        Follow();
    }

    private void Follow()
    {
        if (_test.NeedsBeat == _timer.IsEnabled)
        {
            return;
        }

        if (_test.NeedsBeat)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
}
