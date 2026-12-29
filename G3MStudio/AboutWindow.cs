using G3MStudio.Theme;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>About G3MStudio: version, the library it is built on, the platform and the licence. Copy Version Info puts the same lines on the clipboard.</summary>
public sealed class AboutWindow : Window
{
    public AboutWindow(string? installId = null, Action<string>? openLink = null)
    {
        Title = Loc.Current["about.title"];
        Width = 440;
        MinWidth = 340;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var open = openLink ?? (url => MainWindow.UrlOpener(url));
        var text = new TextBlock { Name = "AboutText", Text = VersionInfo(installId), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var links = new WrapPanel { Name = "AboutLinks", ItemSpacing = 8, LineSpacing = 8 };
        foreach (var (name, key, url) in new[]
        {
            ("AboutTelegram", "cmd.help.telegram", MainWindow.TelegramUrl),
            ("AboutDiscord", "cmd.help.discord", MainWindow.DiscordUrl),
            ("AboutBoosty", "cmd.help.boosty", MainWindow.BoostyUrl),
        })
        {
            var button = new Button { Name = name, Content = Loc.Current[key] };
            ToolTip.SetTip(button, url);
            button.Click += (_, _) => open(url);
            links.Children.Add(button);
        }

        var copy = new Button { Name = "CopyVersion", Content = Loc.Current["about.copy"] };
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(VersionInfo(installId));
        };
        DialogFrame.Show(this, new StackPanel
        {
            Spacing = 12,
            Children = { new TextBlock { Text = Loc.Current["app.title"] }.TextSize("FontSize.Display"), text, links },
        }, [copy, DialogFrame.Close(this, "CloseAbout")], scroll: DialogScroll.Vertical);
    }

    /// <summary>The lines of the dialog, one per fact, in English and the same for every language so a bug report reads the same.</summary>
    public static string VersionInfo(string? installId = null)
    {
        var app = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var library = typeof(G3MLib.DataFile.GameMakerData).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        List<string> lines =
        [
            $"G3MStudio {app.Split('+')[0]}",
            $"G3MLib {library}",
            $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
        ];
        if (installId is { Length: > 0 }) lines.Add($"Install ID: {installId}");
        lines.Add("GPL-3.0-only");
        return string.Join('\n', lines);
    }
}
