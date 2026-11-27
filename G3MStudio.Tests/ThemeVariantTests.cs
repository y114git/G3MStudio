using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace G3MStudio.Tests;

public sealed class ThemeVariantTests
{
    [Fact]
    public async Task ALightWindowColorSwitchesToTheLightVariantAndMenusFollowIt()
    {
        await HeadlessApp.Run(() =>
        {
            try
            {
                MainWindow.ApplyColors(new Dictionary<string, string> { ["Bg.Window"] = "#EEEEEE" });
                Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
                Assert.True(Application.Current.TryGetResource("Bg.Overlay", null, out var overlay));
                Assert.Equal(Color.Parse("#EEEEEE"), ((ISolidColorBrush)overlay!).Color);

                MainWindow.ApplyColors(new Dictionary<string, string>());
                Assert.Equal(ThemeVariant.Dark, Application.Current.RequestedThemeVariant);
            }
            finally { MainWindow.ApplyColors(new Dictionary<string, string>()); }
            return Task.CompletedTask;
        });
    }
}
