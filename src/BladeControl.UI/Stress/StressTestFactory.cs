using BladeControl.UI.Services;

namespace BladeControl.UI.Stress;

/// <summary>The one place that decides whether this app has a stress test at all.</summary>
public static class StressTestFactory
{
    /// <returns>
    /// Null for the installed app: then nothing of the test is anywhere. The design preview has one that
    /// is made up and puts no load on anything.
    /// </returns>
    public static StressTest? Create(bool isDesignPreview) => isDesignPreview
        ? new StressTest(() => new MadeUpStressTest(), AppVersion.Own.Whole)
        : null;
}
