using Avalonia.Controls;
using Avalonia.Media;
using G3MStudio.Localization;

namespace G3MStudio;

internal static partial class ProjectDialogs
{
    public static async Task<(string Suffix, bool Remember)?> AskSignatureAsync(Window owner)
    {
        var window = Shell("apk.fileType");
        var suffix = new TextBox { Name = "ApkSuffix" };
        var remember = new CheckBox { Name = "DontAskAgain", Content = Loc.Current["prompts.dontAsk"] };
        var accepted = false;
        var ok = Btn(window, "common.ok", "Ok", () => { accepted = true; window.Close(); });
        var cancel = Btn(window, "common.cancel", "Cancel", window.Close);
        Frame(window, new StackPanel
        {
            Spacing = Mods.ModsUi.Space(4),
            Children =
            {
                new TextBlock { Text = Loc.Current["apk.differentKey"], TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Loc.Current["settings.apkSuffix"], TextWrapping = TextWrapping.Wrap },
                suffix, remember, Buttons(ok, cancel),
            },
        });
        await window.ShowDialog(owner);
        return accepted ? ((suffix.Text ?? "").Trim(), remember.IsChecked == true) : null;
    }
}
