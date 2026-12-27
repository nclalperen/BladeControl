using System.Windows.Threading;
using BladeControl.UI.Services;

namespace BladeControl.UI.Stress;

/// <summary>The one place that decides which program a stress test of this app has.</summary>
public static class StressTestFactory
{
    /// <summary>The one test of the app. It starts nothing before someone presses Start test.</summary>
    /// <param name="isDesignPreview">The preview has one that is made up and puts no load on anything.</param>
    /// <param name="dispatcher">The window's thread.</param>
    public static StressTest Create(bool isDesignPreview, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        // It never waits for the window, and an error on the way does not vanish.
        return new StressTest(
            () => CreateChild(
                isDesignPreview,
                action => dispatcher.BeginInvoke(DispatcherPriority.Normal, action)),
            AppVersion.Own.Whole);
    }

    /// <summary>Makes a child, and does not start it.</summary>
    /// <param name="isDesignPreview">The preview never starts a program.</param>
    /// <param name="post">Runs something later on the window's thread, and returns at once.</param>
    public static IStressTestChild CreateChild(bool isDesignPreview, Action<Action> post) =>
        isDesignPreview ? new MadeUpStressTest() : new StressChildProcess(post);
}
