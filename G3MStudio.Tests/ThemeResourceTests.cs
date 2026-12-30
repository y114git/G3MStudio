using Avalonia;
using G3MStudio.Core.Settings;

namespace G3MStudio.Tests;

public sealed class ThemeResourceTests
{
    // Every change of a theme resource makes all controls look up and measure again; a density set size by size froze the window for seconds.
    [Fact]
    public Task ADensityOrAThemeOfManyColorsChangesTheResourcesAtMostTwiceAndGoesBackToTheTheme() => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        var window = CommandSweep.NewWindow(dir, true);
        try
        {
            await CommandSweep.Pump(2);
            var app = Application.Current!;
            var changes = 0;
            app.ResourcesChanged += Count;
            object? Read(string key) => app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
            string[] watched = ["Control.Height", "FontSize.Body", "FontSize.Display", "Panel.Padding", "ButtonPadding", "Border.Top", "ButtonBorderThemeThickness"];
            var before = watched.Select(Read).ToArray();
            int Changes(Func<AppSettings, AppSettings> change)
            {
                changes = 0;
                window.Workspaces.Settings.Update(change);
                return changes;
            }

            Assert.InRange(Changes(x => x with { Density = UiSizing.Spacious }), 1, 2);
            Assert.Equal(36.0, Read("Control.Height"));
            Assert.InRange(Changes(x => x with { Density = UiSizing.Compact, Sizes = new Dictionary<string, int> { ["Border.Width"] = 3 } }), 1, 4); // the theme's own widths follow the border width in a round of their own
            Assert.Equal(new Thickness(0, 3, 0, 0), Read("Border.Top"));
            Assert.Equal(new Thickness(3), Read("ButtonBorderThemeThickness"));
            Assert.InRange(Changes(x => x with { Density = UiSizing.Comfortable, Sizes = new AppSettings().Sizes }), 1, 4);
            Assert.Equal(before, watched.Select(Read));

            var colors = ThemeColors.Editable.ToDictionary(k => k, _ => "#335577");
            Assert.InRange(Changes(x => x with { Colors = colors }), 1, 6);
            Assert.InRange(Changes(x => x with { Colors = new AppSettings().Colors }), 1, 6);
            Assert.Equal(before, watched.Select(Read));
            app.ResourcesChanged -= Count;
            void Count(object? sender, Avalonia.Controls.ResourcesChangedEventArgs e) => changes++;
        }
        finally { window.Close(); }
    });
}
