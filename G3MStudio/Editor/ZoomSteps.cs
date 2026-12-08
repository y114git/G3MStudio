using System.Globalization;

namespace G3MStudio.Editor;

/// <summary>The zoom steps below whole size and the stepping along a list of levels, shared by the views that zoom a picture.</summary>
public static class ZoomSteps
{
    /// <summary>Views without a floor of their own zoom out to a tenth of the picture.</summary>
    public const double Floor = 0.1;

    /// <summary>The steps under 1x: the buttons and the wheel stop at each of them.</summary>
    public static readonly double[] Small = [Floor, 0.25, 0.5, 0.75];

    /// <summary>The steps under 1x followed by <paramref name="whole"/>.</summary>
    public static double[] Levels(params double[] whole) => [.. Small, .. whole];

    /// <summary>The next level above (<paramref name="by"/> positive) or below the current zoom, or the end of the list when there is none.</summary>
    public static double Step(IReadOnlyList<double> levels, double zoom, int by) =>
        by > 0 ? levels.FirstOrDefault(l => l > zoom * 1.001, levels[^1]) : levels.LastOrDefault(l => l < zoom / 1.001, levels[0]);

    /// <summary>The level closest to a zoom, for a saved value that is not on the list.</summary>
    public static double Nearest(IReadOnlyList<double> levels, double zoom) => levels.MinBy(l => Math.Abs(l - zoom));

    public static string Label(double zoom) => $"{zoom.ToString("0.##", CultureInfo.InvariantCulture)}x";
}
