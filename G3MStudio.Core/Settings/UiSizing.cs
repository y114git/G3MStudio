namespace G3MStudio.Core.Settings;

/// <summary>What the first-run scale is computed from: the primary screen in physical pixels, its OS scaling (1.0 = 100%) and optionally the window width in device-independent units (0 = unknown).</summary>
public readonly record struct ScreenInfo(int PixelWidth, int PixelHeight, double Scaling, double WindowWidth = 0);

/// <summary>The interface scale: automatic from the screen, or a percent the user chose; and the density presets.</summary>
public static class UiSizing
{
    public const int MinAuto = 80;
    public const int MaxScale = 200;
    public const int MinManual = 50;

    /// <summary>The scale the window aims for on this screen, percent. The OS scaling already makes a 1080p 100% screen and a 4K 150% screen alike,
    /// so the rest is the height in device-independent units against 1080, applied at half strength (a 4K screen at 100% gets 150%, a 1440p one 117%).</summary>
    public static int AutoScale(ScreenInfo screen)
    {
        // The units of a phone or tablet already fit its size and distance; what is left is the text size chosen in the system settings.
        if (Commands.AppCommands.Mobile) return Math.Clamp((int)Math.Round(100 * TextScale), 100, 130);
        if (screen.PixelHeight <= 0 || screen.Scaling <= 0) return 100;
        var ratio = screen.PixelHeight / screen.Scaling / 1080.0;
        var percent = 100 * (1 + (ratio - 1) * 0.5);
        // The window must keep room for the three docks: at least 960 units wide after the scale.
        if (screen.WindowWidth > 0) percent = Math.Min(percent, screen.WindowWidth / 960.0 * 100);
        return Math.Clamp((int)Math.Round(percent / 5) * 5, MinAuto, MaxScale);
    }

    /// <summary>The text size of the system settings of a phone or tablet, 1 being its default.</summary>
    public static double TextScale { get; set; } = 1;

    /// <summary>The percent in force: the chosen one, or the automatic one when the setting is 0.</summary>
    public static int Effective(int uiScale, ScreenInfo screen) => uiScale == 0 ? AutoScale(screen) : Math.Clamp(uiScale, MinManual, MaxScale);

    public const string Compact = "Compact";
    public const string Comfortable = "Comfortable";
    public const string Spacious = "Spacious";
    public const string Touch = "Touch";

    public static readonly string[] Densities = [Compact, Comfortable, Spacious, Touch];

    public static string NormalDensity(string? density) => Densities.FirstOrDefault(d => d == density) ?? Comfortable;

    /// <summary>True when at least half of the window lies on the screens' work areas (they do not overlap), so a window mostly off screen is not restored. An unknown size counts as 300 by 200.</summary>
    public static bool MostlyVisible(int x, int y, int width, int height, IEnumerable<(int X, int Y, int Width, int Height)> areas)
    {
        (width, height) = (Math.Max(width, 300), Math.Max(height, 200));
        long visible = 0;
        foreach (var (ax, ay, aw, ah) in areas)
            visible += Math.Max(0L, Math.Min(x + width, ax + aw) - Math.Max(x, ax)) * Math.Max(0L, Math.Min(y + height, ay + ah) - Math.Max(y, ay));
        return visible * 2 >= (long)width * height;
    }

    /// <summary>The window rectangle pulled into the work area it overlaps most (the first area when it overlaps none): no wider or taller than the area, and moved inside it. A saved size from a larger screen must not push the right dock off this one.</summary>
    public static (int X, int Y, int Width, int Height) FitToArea(int x, int y, int width, int height, IReadOnlyList<(int X, int Y, int Width, int Height)> areas)
    {
        if (areas.Count == 0) return (x, y, width, height);
        var best = areas[0];
        long bestOverlap = -1;
        foreach (var area in areas)
        {
            var overlap = Math.Max(0L, Math.Min(x + width, area.X + area.Width) - Math.Max(x, area.X)) * Math.Max(0L, Math.Min(y + height, area.Y + area.Height) - Math.Max(y, area.Y));
            if (overlap > bestOverlap) (best, bestOverlap) = (area, overlap);
        }

        width = Math.Min(width, best.Width);
        height = Math.Min(height, best.Height);
        return (Math.Clamp(x, best.X, best.X + best.Width - width), Math.Clamp(y, best.Y, best.Y + best.Height - height), width, height);
    }

    /// <summary>The main window's size as a share of the work area, and the dock shares (Explorer, Inspector, bottom panel).</summary>
    public const double WindowShare = 0.85;
    public const double ExplorerShare = 0.19;
    public const double InspectorShare = 0.19;
    public const double NarrowExplorerShare = 0.27;

    /// <summary>The thickness of a bar that is dragged to resize something: thin for a mouse, wide enough for a finger on a touch screen.</summary>
    public static double Grip => Commands.AppCommands.Mobile ? 16 : 5;

    /// <summary>The narrowest a side panel gets: whole words of checkboxes and captions, and with touch sizes the Explorer's button row on one line.</summary>
    public static double MinPanelWidth(string? density) => density == Touch ? 220 : 160;

    /// <summary>The share of the width a side panel takes when it opens over the editor of a phone in portrait.</summary>
    public const double DrawerShare = 0.85;

    /// <summary>The widest such a panel gets, so on a tablet it does not cover the editor.</summary>
    public const double DrawerWidth = 400;

    /// <summary>The minimum touch target size in device-independent pixels, used to expand hit areas around compact controls without inflating how they draw.</summary>
    public const double MinTouchTarget = 44;

    public const double EdgeGutter = 12;

    /// <summary>Squared distance from (<paramref name="x"/>, <paramref name="y"/>) to the rectangle, or null when the point lies outside the rectangle expanded to at least <see cref="MinTouchTarget"/> on each axis.</summary>
    public static double? TouchHitDistance(double x, double y, double left, double top, double width, double height)
    {
        var padX = Math.Max(0, (MinTouchTarget - width) / 2);
        var padY = Math.Max(0, (MinTouchTarget - height) / 2);
        if (x < left - padX || x > left + width + padX || y < top - padY || y > top + height + padY) return null;
        var dx = x < left ? left - x : x > left + width ? x - (left + width) : 0;
        var dy = y < top ? top - y : y > top + height ? y - (top + height) : 0;
        return dx * dx + dy * dy;
    }

    /// <summary>The widest a dialog's content can be on this screen: the phone or tablet's short side less the card around it, adjusted for UI scale. Unbounded on a desktop.</summary>
    public static double ScreenFit { get; set; } = double.PositiveInfinity;

    public static void FitScreen(double width, double height, double scale = 1)
    {
        var shortSide = Math.Min(width, height);
        if (shortSide > 80) ScreenFit = (shortSide - 80) / Math.Max(1, scale);
    }

    public const double BottomShare = 0.18;

    /// <summary>
    /// How far the page slides up so the typed field (<paramref name="top"/> to <paramref name="bottom"/> on the page) shows above a keyboard that leaves <paramref name="visible"/> of the height.
    /// It moves no more than needed from <paramref name="pan"/>, so the page stays still while the caret walks through what shows; a field taller than that shows its top.
    /// </summary>
    public static double KeyboardPan(double top, double bottom, double visible, double pan) => Math.Max(0, Math.Min(top, Math.Max(pan, bottom - visible)));

    /// <summary>A window narrower than this uses the portrait layout even when it is lower than wide: a phone in split screen, or one whose keyboard shrinks the window.</summary>
    public const double PortraitBelow = 560;

    /// <summary>On a touch screen an editor tab lower than this scrolls as one page instead of splitting its few rows between the header and the properties; the code editor and the settings give up the rows above their content.</summary>
    public const double OnePageBelow = 420;

    /// <summary>A window shorter than this (in layout px, after the interface scale) starts with the bottom dock folded; its panels open from the View menu.</summary>
    public const double FoldBottomBelow = 700;

    /// <summary>A touch screen narrower than this (in layout px, after the interface scale) starts with the Inspector folded: a phone in landscape, not a tablet.</summary>
    public const double FoldInspectorBelow = 1200;

    /// <summary>The window size in device-independent units for a work area given in physical pixels.</summary>
    public static (double Width, double Height) WindowSize(int workWidth, int workHeight, double scaling) =>
        (Math.Max(640, workWidth * WindowShare / scaling), Math.Max(480, workHeight * WindowShare / scaling));
}
