using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Says which letters this machine really draws with, because a missing one is replaced without a
/// word and the pictures would then show another letter than the laptop.
/// </summary>
internal static class FontCheck
{
    private static readonly string[] Wanted =
    [
        "Bahnschrift",
        "Segoe UI Variable Text",
        "Segoe UI Variable Display",
        "Segoe UI Variable",
        "Segoe UI"
    ];

    public static string WriteReport(string output)
    {
        var text = new StringBuilder();
        foreach (string name in Wanted)
        {
            bool installed = Fonts.SystemFontFamilies.Any(family => family.Source == name);
            text.AppendLine(CultureInfo.InvariantCulture, $"font    {name}: {(installed ? "here" : "MISSING")}");
            foreach (FontWeight weight in new[] { FontWeights.Normal, FontWeights.SemiBold })
            {
                var typeface = new Typeface(
                    new FontFamily(name),
                    FontStyles.Normal,
                    weight,
                    FontStretches.Normal);
                text.AppendLine(typeface.TryGetGlyphTypeface(out GlyphTypeface glyphs)
                    ? $"font      {weight}: {Path.GetFileName(glyphs.FontUri.LocalPath)}, " +
                        $"{string.Join(" ", glyphs.FaceNames.Values.Take(1))}, {glyphs.StyleSimulations}"
                    : $"font      {weight}: drawn with a replacement");
            }
        }

        string report = text.ToString();
        File.WriteAllText(Path.Combine(output, "fonts.txt"), report);
        return report;
    }
}
