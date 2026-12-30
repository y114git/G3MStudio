using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using G3MStudio.Core.Settings;
using G3MStudio.Theme;

namespace G3MStudio;

/// <summary>The theme resources the settings change: colors, sizes, paddings, the body font and user overrides.</summary>
public partial class MainWindow
{
    /// <summary>Puts the user's colors over the theme (and takes back the ones that were reset); controls that use the theme tokens follow at once.</summary>
    internal static void ApplyColors(IReadOnlyDictionary<string, string> chosen)
    {
        if (Application.Current?.Resources is not { } resources) return;
        var changes = new Dictionary<object, object?>();
        // The selected row, the hover and the pressed fill follow the accent until the user picks a color for them.
        var colors = ThemeColors.WithFollowers(chosen);
        foreach (var key in ThemeColors.Editable)
        {
            if (colors.TryGetValue(key, out var hex))
            {
                // Only a color that differs is put over the theme, so a settings change that leaves colors alone does not redraw every control.
                foreach (var (token, value) in ThemeColors.Expand(key, hex))
                {
                    var color = Color.Parse(value);
                    if (changes.ContainsKey(token) || !resources.TryGetValue(token, out var current) || current is not SolidColorBrush ours) changes[token] = new SolidColorBrush(color); // the first change puts our own brush over the theme's
                    else if (ours.Color != color) ours.Color = color; // later changes recolor it in place: a new brush would make every control that uses the token resolve and measure again
                }
                foreach (var (fluent, argb) in ThemeColors.FluentColors(key, hex)) changes[fluent] = Color.Parse(argb);
            }
            else
            {
                foreach (var token in ThemeColors.Tokens(key)) changes[token] = null;
                foreach (var fluent in ThemeColors.FluentKeys(key)) changes[fluent] = null;
            }
        }

        SetResources(changes);
        // A light window needs the light Fluent variant, or every control the tokens do not reach (lists, scroll bars, disabled text) stays dark.
        Application.Current.RequestedThemeVariant = colors.TryGetValue("Bg.Window", out var window) && ThemeColors.IsLight(window) ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        Editor.GmlColorizer.NotifyThemeChanged();
        G3MStudio.Theme.CanvasTheme.Redraw();
        Editor.EditorOptions.Refresh();
    }

    /// <summary>Puts the user's sizes over the theme: corner radii, the border width, the type scale and the padding.</summary>
    private static void ApplySizes(IReadOnlyDictionary<string, int> sizes, string density)
    {
        var changes = new Dictionary<object, object?>();
        ScalePadding(changes, ThemeSizes.Value(sizes, density, "Space.Scale"));
        foreach (var (key, _, _, _) in ThemeSizes.All.Where(a => a.Key != "Space.Scale"))
        {
            var ownSize = !ThemeSizes.IsDefault(sizes, density, key);
            foreach (var (token, size) in ThemeSizes.Expand(key, ThemeSizes.Value(sizes, density, key)))
            {
                changes[token] = !ownSize ? null : token switch
                {
                    "Border.Width" or "Panel.Padding" => new Thickness(size),
                    _ when ThemeSizes.BorderSides.TryGetValue(token, out var sides) => new Thickness(sides.Left * size, sides.Top * size, sides.Right * size, sides.Bottom * size),
                    _ when token.StartsWith("Radius.", StringComparison.Ordinal) => new CornerRadius(size),
                    _ => size,
                };
            }
        }

        SetResources(changes);
    }

    private static readonly string[] PaddingKeys = ["ButtonPadding", "TextControlThemePadding", "ComboBoxPadding", "MenuFlyoutItemThemePadding"];
    private static readonly Dictionary<string, Thickness> PaddingDefaults = [];

    /// <summary>The spacing size scales the padding Fluent gives buttons, boxes, combo boxes and menu items; without the size the theme's own padding is back.</summary>
    private static void ScalePadding(Dictionary<object, object?> changes, int percent)
    {
        if (Application.Current is not { } app) return;
        foreach (var key in PaddingKeys)
        {
            // The theme's value is read once, before any override of it exists.
            if (!PaddingDefaults.TryGetValue(key, out var d))
            {
                if (!app.TryGetResource(key, app.ActualThemeVariant, out var found) || found is not Thickness own) continue;
                PaddingDefaults[key] = d = own;
            }

            var f = percent / 100.0;
            changes[key] = percent == 100 ? null : new Thickness(d.Left * f, d.Top * f, d.Right * f, d.Bottom * f);
        }
    }

    /// <summary>
    /// Sets the theme resources that differ, and gives the ones without a value back to the theme, all at once: every single change makes all controls look up and
    /// measure again, so one density set key by key froze the window for seconds.
    /// </summary>
    internal static void SetResources(IReadOnlyDictionary<object, object?> changes)
    {
        if (Application.Current?.Resources is not ResourceDictionary resources) return;
        var next = resources.ToDictionary();
        foreach (var (key, value) in changes)
            if (value is null) next.Remove(key); else next[key] = value;
        var set = next.Where(r => !(resources.TryGetValue(r.Key, out var current) && Equals(current, r.Value))).ToList();
        if (next.Count < resources.Count + set.Count(r => !resources.ContainsKey(r.Key)))
        {
            resources.Clear(); // no call removes several keys at once
            set = [.. next];
        }

        if (set.Count > 0) resources.SetItems(set);
    }

    private HashSet<string> _overridden = [];

    /// <summary>Puts the advanced overrides of settings.json over the theme and takes back the ones that are gone (see ThemeOverrides).</summary>
    /// <summary>A CJK language gets its own body font unless the user overrides Font.Body; any other language gets the theme's again.</summary>
    private void ApplyBodyFont(AppSettings s)
    {
        if (Application.Current is not { } app) return;
        // The chosen font and weight go into the tokens too: popups, menus and tooltips read the tokens, as they do not inherit from this window.
        if (!s.Overrides.ContainsKey("Font.Body"))
        {
            if (s.FontFamily.Length > 0) SetResource(app, "Font.Body", Fonts.Resolve(s.FontFamily) ?? new FontFamily(s.FontFamily));
            else if (G3MStudio.Theme.BodyFont.For(s.Language) is { } stack) SetResource(app, "Font.Body", new FontFamily(stack));
            else app.Resources.Remove("Font.Body");
        }

        if (s.Overrides.ContainsKey("Font.Weight")) return;
        if (Enum.TryParse<FontWeight>(s.FontWeight, out var weight)) SetResource(app, "Font.Weight", weight); else app.Resources.Remove("Font.Weight");
    }

    /// <summary>Sets a theme resource only when its value differs: every set tells all controls that use it to measure and draw again, which froze the window on each settings change.</summary>
    private static void SetResource(Application app, string key, object value)
    {
        if (!(app.Resources.TryGetValue(key, out var current) && Equals(current, value))) app.Resources[key] = value;
    }

    private void ApplyOverrides(IReadOnlyDictionary<string, string> overrides)
    {
        if (Application.Current is not { } app) return;
        foreach (var gone in _overridden.Where(k => !overrides.ContainsKey(k))) app.Resources.Remove(gone);
        var applied = new HashSet<string>();
        foreach (var (key, text) in overrides)
        {
            if (!app.TryGetResource(key, app.ActualThemeVariant, out var current) || ThemeOverrides.Parse(current, text) is not { } value) continue;
            app.Resources[key] = value;
            applied.Add(key);
        }

        _overridden = applied;
    }
}
