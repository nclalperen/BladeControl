using System.IO;
using BladeControl.UI.Services;

namespace BladeControl.UI.Tests;

[TestClass]
public sealed class FullWindowPlacementTests
{
    private const double FirstWidth = 1400;
    private const double FirstHeight = 940;

    /// <summary>1920 x 1080 with a taskbar of 40, the main one of most tests.</summary>
    private static readonly ScreenArea Main = new(new PixelRect(0, 0, 1920, 1040), 1, true);

    private static readonly ScreenArea LeftOfMain = new(new PixelRect(-2560, 0, 2560, 1400), 1, false);

    private static readonly ScreenArea RightAtTwice =
        new(new PixelRect(1920, 0, 3840, 2080), 2, false);

    private static readonly ScreenArea[] Desk = [Main, LeftOfMain, RightAtTwice];

    /// <summary>1400 x 940 where there is room, and never more than the free part of the screen.</summary>
    [DataTestMethod]
    [DataRow(0, 0, 1920, 1040, 1.0, 260, 50, 1400, 940, DisplayName = "1920 x 1080")]
    [DataRow(0, 0, 1024, 728, 1.0, 0, 0, 1024, 728, DisplayName = "1024 x 768")]
    [DataRow(-2560, 0, 2560, 1400, 1.0, -1980, 230, 1400, 940, DisplayName = "left of the main screen")]
    [DataRow(0, 0, 3840, 2080, 2.0, 520, 100, 2800, 1880, DisplayName = "3840 x 2160 at 200 %")]
    [DataRow(0, 0, 1920, 984, 2.0, 0, 0, 1920, 984, DisplayName = "1920 x 1080 at 200 %")]
    [DataRow(0, 0, 2560, 1528, 1.5, 230, 59, 2100, 1410, DisplayName = "2560 x 1600 at 150 %")]
    [DataRow(0, 40, 1366, 728, 1.0, 0, 40, 1366, 728, DisplayName = "1366 x 768, taskbar at the top")]
    [DataRow(1920, -400, 1080, 1880, 1.0, 1920, 70, 1080, 940, DisplayName = "upright, right of the main one")]
    public void TheFirstStartIsAsLargeAsTheScreenAllows(
        int freeLeft,
        int freeTop,
        int freeWidth,
        int freeHeight,
        double scale,
        int left,
        int top,
        int width,
        int height)
    {
        var free = new PixelRect(freeLeft, freeTop, freeWidth, freeHeight);
        var screen = new ScreenArea(free, scale, IsMain: false);

        PixelRect place = FullWindowPlacement.Calculate(
            [Main, screen], screen, FirstWidth, FirstHeight, 1, null, null);

        Assert.AreEqual(new PixelRect(left, top, width, height), place);
        AssertInside(free, place);
    }

    [DataTestMethod]
    [DataRow(1920, 1040, 1.0, 1000, 692, DisplayName = "enough room")]
    [DataRow(1024, 560, 1.0, 1000, 560, DisplayName = "1024 x 600")]
    [DataRow(1920, 984, 2.0, 960, 492, DisplayName = "1920 x 1080 at 200 %")]
    [DataRow(1920, 1020, 1.5, 1000, 680, DisplayName = "1920 x 1080 at 150 %")]
    public void TheSmallestSizeIsNeverMoreThanTheScreenHas(
        int freeWidth,
        int freeHeight,
        double scale,
        double width,
        double height)
    {
        var screen = new ScreenArea(new PixelRect(0, 0, freeWidth, freeHeight), scale, true);

        Assert.AreEqual((width, height), FullWindowPlacement.SmallestOn(screen));

        PixelRect tiny = FullWindowPlacement.Calculate([screen], screen, 300, 200, scale, 10, 10);
        Assert.AreEqual((int)Math.Round(width * scale), tiny.Width);
        Assert.AreEqual((int)Math.Round(height * scale), tiny.Height);
    }

    /// <summary>The strip that nobody sees may stay outside, as Windows leaves it when snapping.</summary>
    [DataTestMethod]
    [DataRow(100, 50, 1200, 800, 1.0, DisplayName = "on the main screen")]
    [DataRow(-2300, 200, 1500, 1000, 1.0, DisplayName = "on the one to the left")]
    [DataRow(2500, 300, 1400, 800, 2.0, DisplayName = "on the one at 200 %")]
    [DataRow(-7, 0, 1000, 1047, 1.0, DisplayName = "snapped to the left edge")]
    [DataRow(927, 0, 1000, 1047, 1.0, DisplayName = "snapped to the right edge")]
    [DataRow(-1287, 0, 1294, 1407, 1.0, DisplayName = "snapped on the left screen, beside the main one")]
    public void ItComesBackExactlyWhereItWas(int left, int top, double width, double height, double scale) =>
        Assert.AreEqual(
            new PixelRect(left, top, (int)(width * scale), (int)(height * scale)),
            FullWindowPlacement.Calculate(Desk, Main, width, height, scale, left, top));

    /// <summary>The same size in units as before, on a screen set to another scale since.</summary>
    [TestMethod]
    public void ItKeepsItsSizeWhenTheScaleOfItsScreenChanged() => Assert.AreEqual(
        new PixelRect(2500, 300, 2400, 1600),
        FullWindowPlacement.Calculate(Desk, Main, 1200, 800, 1, 2500, 300));

    [DataTestMethod]
    [DataRow(1500, 700, 1200, 800, 728, 248, 1200, 800, DisplayName = "over the right and lower edge")]
    [DataRow(300, -500, 1200, 800, 300, 0, 1200, 800, DisplayName = "over the upper edge")]
    [DataRow(200, 100, 3000, 2000, -8, 0, 1936, 1048, DisplayName = "larger than the screen")]
    public void ItIsPulledBackWhole(
        int left,
        int top,
        double width,
        double height,
        int newLeft,
        int newTop,
        int newWidth,
        int newHeight)
    {
        PixelRect place = FullWindowPlacement.Calculate([Main], Main, width, height, 1, left, top);

        Assert.AreEqual(new PixelRect(newLeft, newTop, newWidth, newHeight), place);
    }

    [DataTestMethod]
    [DataRow(-2300, 200, DisplayName = "the left one is gone")]
    [DataRow(2500, 300, DisplayName = "the right one is gone")]
    [DataRow(1913, 0, DisplayName = "only the unseen strip is left on the main one")]
    [DataRow(100_000, -100_000, DisplayName = "far away")]
    public void OnAScreenThatIsGoneItOpensInTheMiddleOfTheMainOne(int left, int top)
    {
        var other = new ScreenArea(new PixelRect(0, 1080, 1280, 984), 1, false);
        ScreenArea[] remaining = [other, Main];

        PixelRect place = FullWindowPlacement.Calculate(remaining, other, 1200, 800, 1, left, top);

        Assert.AreEqual(new PixelRect(360, 120, 1200, 800), place);
        Assert.IsFalse(FullWindowPlacement.IsSeen(
            remaining,
            new PixelRect(left, top, 1200, 800)));
        Assert.IsTrue(FullWindowPlacement.IsSeen(remaining, place));
    }

    /// <summary>The file as version 0.1.x writes it, with every setting changed from its default.</summary>
    [TestMethod]
    public void AFileOfTheVersionBeforeGivesTheNewSizeOnceAndKeepsTheRest() => WithStore(store =>
    {
        File.WriteAllText(store.Path, """
            {
              "Version": 3,
              "WindowWidth": 1100,
              "WindowHeight": 720,
              "WindowMaximized": true,
              "SelectedPage": "Monitoring",
              "MinimizeToTray": false,
              "GraphWindowSeconds": 60,
              "LaunchMode": "Full",
              "CompactCloseBehavior": "Exit",
              "StartWithWindows": false
            }
            """);
        var expected = new UiSettings
        {
            Version = 4,
            WindowWidth = FirstWidth,
            WindowHeight = FirstHeight,
            WindowLeft = null,
            WindowTop = null,
            WindowMaximized = true,
            SelectedPage = "Monitoring",
            MinimizeToTray = false,
            GraphWindowSeconds = 60,
            LaunchMode = UiLaunchMode.Full,
            CompactCloseBehavior = CompactCloseBehavior.Exit,
            StartWithWindows = false
        };

        UiSettings first = store.Load();
        Assert.AreEqual(expected, first);

        // Only once: from then on the size is the owner's again, also today's old one.
        UiSettings chosen = first with
        {
            WindowWidth = 1100,
            WindowHeight = 720,
            WindowLeft = -1900,
            WindowTop = 30,
            WindowScale = 1.5
        };
        store.Save(chosen);
        Assert.AreEqual(chosen, store.Load());
    });

    [TestMethod]
    public void APlaceNoScreenCanHaveIsDropped() => WithStore(store =>
    {
        store.Save(new UiSettings { WindowLeft = int.MaxValue, WindowTop = 0 });
        Assert.AreEqual(new UiSettings(), store.Load());

        store.Save(new UiSettings { WindowLeft = 10, WindowScale = 2 });
        Assert.AreEqual(new UiSettings(), store.Load());
    });

    private static void WithStore(Action<UiSettingsStore> use)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "BladeControl.UI.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            use(new UiSettingsStore(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertInside(PixelRect outer, PixelRect inner) => Assert.IsTrue(
        inner.Left >= outer.Left && inner.Right <= outer.Right &&
        inner.Top >= outer.Top && inner.Bottom <= outer.Bottom,
        $"{inner} is not inside {outer}.");
}
