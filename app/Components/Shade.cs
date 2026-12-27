using System.Globalization;

namespace FractalStories.Components;

/// <summary>Works with colors written as "#4dd5d5".</summary>
public static class Shade
{
    /// <summary>How far text has to stand out from what is behind it (WCAG AA).</summary>
    public const double Enough = 4.5;

    /// <summary>The color as #rrggbb, or null if it isn't one. Everything that reaches the page's styles goes through here.</summary>
    public static string? Clean(string? text)
    {
        var hex = text?.Trim().TrimStart('#').ToLowerInvariant();
        if (hex is null || !hex.All(char.IsAsciiHexDigit)) return null;
        return hex.Length switch { 6 => $"#{hex}", 3 => $"#{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}", _ => null };
    }

    public static bool IsDark(string color) => Light(color) < .18;

    public static double Contrast(string a, string b)
    {
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    /// <summary>The lowest contrast a color has with any of these.</summary>
    public static double Worst(string color, IEnumerable<string> behind) => behind.Min(b => Contrast(color, b));

    /// <summary>The first color with this much of the second mixed in, from 0 to 1.</summary>
    public static string Mix(string color, string other, double much)
    {
        var (a, b) = (Parts(color), Parts(other));
        return "#" + string.Concat(a.Zip(b, (x, y) => ((int)Math.Round(x + (y - x) * much)).ToString("x2")));
    }

    /// <summary>The color itself if it can be read on all of these, or else the nearest lighter or darker one that can.</summary>
    public static string Readable(string color, IReadOnlyCollection<string> behind)
    {
        for (var much = 0.0; much < 1; much += .04)
        foreach (var end in new[] { "#ffffff", "#000000" })
            if (Mix(color, end, much) is var now && Worst(now, behind) >= Enough) return now;
        return Worst("#ffffff", behind) >= Worst("#000000", behind) ? "#ffffff" : "#000000";
    }

    /// <summary>Text to put on a solid patch of this color. Black or white can always be read.</summary>
    public static string On(string fill) => new[] { "#062324", "#ffffff" }.FirstOrDefault(c => Contrast(c, fill) >= Enough) ?? "#000000";

    private static double[] Parts(string color) =>
        [.. new[] { 1, 3, 5 }.Select(n => (double)int.Parse(color.AsSpan(n, 2), NumberStyles.HexNumber))];

    private static double Light(string color)
    {
        var p = Parts(color).Select(v => v / 255).Select(v => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4)).ToArray();
        return .2126 * p[0] + .7152 * p[1] + .0722 * p[2];
    }
}
