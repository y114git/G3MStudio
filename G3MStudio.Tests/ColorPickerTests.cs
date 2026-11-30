using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace G3MStudio.Tests;

public sealed class ColorPickerTests
{
    [Fact]
    public async Task ThePickerHasATemplateSoItsFlyoutIsNotEmpty()
    {
        await HeadlessApp.Run(() =>
        {
            var view = new ColorView { IsAlphaEnabled = true, Color = Color.Parse("#80039D5B") };
            var window = new Window { Content = view, Width = 400, Height = 500 };
            window.Show();
            try
            {
                Assert.True(view.GetVisualDescendants().OfType<ColorSpectrum>().Any(), "no spectrum: the ColorView template is missing");
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ATypedColorCodeIsAppliedWithoutLeavingTheField()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = await PanelChromeTests.Shown(dir, TestData.WriteSample(dir), "en", 100, 1600, 900);
            try
            {
                window.Registry.Execute("settings.open");
                await PanelChromeTests.Settle(window);
                var box = window.GetLogicalDescendants().OfType<TextBox>().First(b => b.Name == "Color_Danger");
                box.Text = "#112233";
                await Task.Delay(900);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal("#112233", window.Workspaces.Settings.Current.Colors["Danger"]);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ABrightnessDragIsAppliedWhenTheButtonIsLetGo()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = await PanelChromeTests.Shown(dir, TestData.WriteSample(dir), "en", 100, 1600, 900);
            try
            {
                window.Registry.Execute("settings.open");
                await PanelChromeTests.Settle(window);
                var open = window.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ColorOpen_Accent");
                open.Flyout!.ShowAt(open);
                await PanelChromeTests.Settle(window);
                var view = (ColorView)((Flyout)open.Flyout).Content!;
                var slider = view.GetVisualDescendants().OfType<ColorSlider>().First(s => s.Name == "ColorSpectrumThirdComponentSlider");
                var hsv = view.HsvColor;
                var root = TopLevel.GetTopLevel(slider)!;
                Avalonia.Point At(double share) => Avalonia.VisualExtensions.TranslatePoint(slider, new Avalonia.Point(slider.Bounds.Width / 2, slider.Bounds.Height * share), root)!.Value;
                // A real drag down the brightness slider, with pauses long enough for the picker to store the color on the way.
                Avalonia.Headless.HeadlessWindowExtensions.MouseDown(root, At(0.1), Avalonia.Input.MouseButton.Left);
                for (var share = 0.3; share < 0.8; share += 0.2)
                {
                    Avalonia.Headless.HeadlessWindowExtensions.MouseMove(root, At(share));
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    await Task.Delay(700); // longer than both the picker pause and the typing pause
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }

                Assert.False(window.Workspaces.Settings.Current.Colors.ContainsKey("Accent"), "the app was recolored in the middle of the drag");
                Avalonia.Headless.HeadlessWindowExtensions.MouseUp(root, At(0.7), Avalonia.Input.MouseButton.Left);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var dragged = view.Color;
                Assert.True(Math.Abs(view.HsvColor.V - 0.3) < 0.08, $"the drag stopped on the way: {hsv} to {view.HsvColor}");
                await Task.Delay(900);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await PanelChromeTests.Settle(window);
                Assert.Equal(dragged, view.Color);
                Assert.Equal(dragged, Color.Parse(window.Workspaces.Settings.Current.Colors["Accent"]));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheOpenPickerIsNotCutOff()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = await PanelChromeTests.Shown(dir, TestData.WriteSample(dir), "en", 100, 1600, 900);
            try
            {
                window.Registry.Execute("settings.open");
                await PanelChromeTests.Settle(window);
                var open = window.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ColorOpen_Danger");
                open.Flyout!.ShowAt(open);
                await PanelChromeTests.Settle(window);
                var view = (ColorView)((Flyout)open.Flyout).Content!;
                Assert.True(view.Bounds.Width >= view.DesiredSize.Width - 0.5 && view.Bounds.Height >= view.DesiredSize.Height - 0.5, $"cut off: shown {view.Bounds.Size}, needs {view.DesiredSize}");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ThePickerPagesHaveTheSameWidthWhicheverIsChosen()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = await PanelChromeTests.Shown(dir, TestData.WriteSample(dir), "en", 100, 1600, 900);
            try
            {
                window.Registry.Execute("settings.open");
                await PanelChromeTests.Settle(window);
                var open = window.GetLogicalDescendants().OfType<Button>().First(b => b.Name == "ColorOpen_Danger");
                open.Flyout!.ShowAt(open);
                await PanelChromeTests.Settle(window);
                var view = (ColorView)((Flyout)open.Flyout).Content!;
                var tabs = view.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsVisible).ToList();
                Assert.Equal(2, tabs.Count);
                Assert.True(Math.Abs(tabs[0].Bounds.Width - tabs[1].Bounds.Width) < 0.5, $"page widths {tabs[0].Bounds.Width} and {tabs[1].Bounds.Width}");
                Assert.True(Math.Abs(tabs[0].Bounds.Height - tabs[1].Bounds.Height) < 0.5, $"page heights {tabs[0].Bounds.Height} and {tabs[1].Bounds.Height}");
                Assert.True(Math.Abs(Avalonia.VisualExtensions.TranslatePoint(tabs[0], default, view)!.Value.Y - Avalonia.VisualExtensions.TranslatePoint(tabs[1], default, view)!.Value.Y) < 0.5, "pages start at different heights");
            }
            finally { window.Close(); }
        });
    }
}
