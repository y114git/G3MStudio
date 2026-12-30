using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Settings;

public sealed partial class SettingsPage
{
    private static readonly int[] MemoryPresets = [0, 1024, 2048, 4096, 8192, 16384];

    private Control[] MemoryControls(AppSettings s)
    {
        var labels = MemoryPresets.Select(m => m == 0 ? Loc.Current["settings.memoryNone"] : m / 1024 + " GB").Append(Loc.Current["settings.memoryCustom"]).ToList();
        var index = Array.IndexOf(MemoryPresets, s.MemoryLimitMb);
        var preset = new ComboBox { Name = "MemoryLimit", ItemsSource = labels, SelectedIndex = index < 0 ? MemoryPresets.Length : index, MinWidth = 160 };
        var custom = Number("MemoryLimitMb", 0, 1_048_576, 256, s.MemoryLimitMb, (x, n) => x with { MemoryLimitMb = n });
        var unit = new TextBlock { Text = "MB", VerticalAlignment = VerticalAlignment.Center };
        // The number is only for a custom limit; a preset already says it.
        void ShowNumber() => custom.IsVisible = unit.IsVisible = preset.SelectedIndex == MemoryPresets.Length;
        ShowNumber();
        preset.SelectionChanged += (_, _) =>
        {
            ShowNumber();
            if (_building || preset.SelectedIndex < 0 || preset.SelectedIndex >= MemoryPresets.Length) return;
            var megabytes = MemoryPresets[preset.SelectedIndex];
            _building = true;
            custom.Value = megabytes;
            _building = false;
            _store.Update(x => x with { MemoryLimitMb = megabytes });
        };
        custom.ValueChanged += (_, e) =>
        {
            if (_building || e.NewValue is not { } n) return;
            _building = true;
            var at = Array.IndexOf(MemoryPresets, (int)n);
            preset.SelectedIndex = at < 0 ? MemoryPresets.Length : at;
            _building = false;
        };
        var usage = new CheckBox { Name = "ShowUsage", Content = Loc.Current["settings.showUsage"], Tag = Loc.Current["settings.showUsage"], IsChecked = s.ShowUsage };
        usage.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { ShowUsage = usage.IsChecked == true }); };
        return
        [
            usage,
            Row("settings.memoryLimit", preset, custom, unit),
            new TextBlock { Text = Loc.Current["settings.memoryNote"], Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail, TextWrapping = TextWrapping.Wrap },
        ];
    }
}
