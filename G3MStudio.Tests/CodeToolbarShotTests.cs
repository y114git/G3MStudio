using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

#pragma warning disable CA2000 // windows made for a check only

namespace G3MStudio.Tests;

/// <summary>The code tab toolbar and its find box: one look for every button, and pictures to check it by eye (G3MSTUDIO_SHOTS).</summary>
public sealed class CodeToolbarShotTests
{
    [Fact]
    public async Task TheToolbarAndTheFindBoxAreDrawn()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, withCode: true);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Corpus.Shots);
        await HeadlessApp.Run(async () =>
        {
            MainWindow.ApplyColors(new Dictionary<string, string>());
            G3MStudio.Theme.FluentForwards.Apply();
            var tab = new CodeEditorTab(workspace, "gml_Script_probe");
            var window = new Window { Content = tab, Width = 900, Height = 420 };
            window.Show();
            await tab.Ready;
            tab.Editor.Text = "var a = 1;\nreturn a + 1;\n";
            tab.Editor.IsReadOnly = false;
            tab.ShowFind();
            foreach (var name in (string[])["Apply", "Revert"]) window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name).IsEnabled = false;
            window.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single().SearchPattern = "zzz";
            window.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single().FindNext();
            window.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single().IsReplaceMode = true;
            for (var i = 0; i < 5; i++) { await Task.Delay(30); Dispatcher.UIThread.RunJobs(); }
            window.UpdateLayout();
            // The panel shows its counter only after typing in its box; the pictures put the line there by hand.
            window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "PART_MessageView").IsVisible = true;
            window.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "PART_MessageContent").Text = "No matches found";
            window.UpdateLayout();
            var dump = new System.Text.StringBuilder();
            foreach (var v in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0).Concat(window.GetVisualDescendants().OfType<Control>().Where(c => c.Name is "PART_MessageView" or "PART_MessageContent")))
                dump.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{v.GetType().Name}#{v.Name} {v.Bounds.X:0},{v.Bounds.Y:0} {v.Bounds.Width:0}x{v.Bounds.Height:0}");
            await File.WriteAllTextAsync(Path.Combine(Corpus.Shots, "code-toolbar-tree.txt"), dump.ToString());
            var bar = window.GetVisualDescendants().OfType<Button>().Where(b => b.Name is "Apply" or "Revert" or "AssemblyToggle" or "OutlineButton").ToList();
            Assert.Equal(4, bar.Count);
            Assert.Single(bar.Select(b => b.Bounds.Height).Distinct());
            var panel = window.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single();
            var field = panel.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "PART_searchTextBox");
            foreach (var toggle in field.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>())
            {
                Assert.True(toggle.Bounds.Height >= 24, "hit target " + toggle.Bounds.Height);
                Assert.True(toggle.Bounds.Height <= field.Bounds.Height - 6, "touches the field frame: " + toggle.Bounds.Height + " in " + field.Bounds.Height);
            }

            foreach (var button in panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)) Assert.True(button.Bounds.Width >= 24 && button.Bounds.Height >= 24, "hit target " + button.Bounds);
            using var target = new RenderTargetBitmap(new PixelSize(900, 420));
            target.Render(window);
            target.Save(Path.Combine(Corpus.Shots, "code-toolbar.png"), new PngBitmapEncoderOptions());
            window.Close();
        });
    }
}
