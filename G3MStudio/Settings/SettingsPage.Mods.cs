using Avalonia.Controls;
using Avalonia.Layout;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;

namespace G3MStudio.Settings;

public sealed partial class SettingsPage
{
    /// <summary>How the Mods menu runs patch, merge, compare and xdelta: the analysis cache, the checks, the reports and the xdelta3 program.</summary>
    private Control[] ModsSection(AppSettings s)
    {
        var o = s.Mods;
        CheckBox Check(string name, string key, string tip, bool value, Func<ModsOptions, bool, ModsOptions> set)
        {
            var box = new CheckBox { Name = name, Tag = Loc.Current[key], Content = Loc.Current[key], IsChecked = value };
            ToolTip.SetTip(box, Loc.Current[tip]);
            box.IsCheckedChanged += (_, _) => { if (!_building) _store.Update(x => x with { Mods = set(x.Mods, box.IsChecked == true) }); };
            return box;
        }

        var cacheFolder = _store.UserData.Combine("g3mcache");
        var size = new TextBlock { Name = "ModsCacheSize", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        void ShowSize()
        {
            long bytes = 0;
            try
            {
                if (Directory.Exists(cacheFolder)) bytes = new DirectoryInfo(cacheFolder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a folder that cannot be read shows as empty
            }

            size.Text = Loc.Current.Format("settings.modsCacheSize", ("size", (bytes / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)));
        }

        ShowSize();
        var clear = new Button { Name = "ModsCacheClear", Content = Loc.Current["settings.modsCacheClear"] };
        ToolTip.SetTip(clear, Loc.Current["settings.modsCacheClearTip"]);
        clear.Click += (_, _) =>
        {
            try
            {
                if (Directory.Exists(cacheFolder)) Directory.Delete(cacheFolder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a file in use stays; the size shows what is left
            }

            ShowSize();
        };

        var xdelta = new TextBox { Name = "ModsXDeltaPath", Text = o.XDeltaPath, MinWidth = Wide(22.5) };
        ToolTip.SetTip(xdelta, Loc.Current["settings.modsXDeltaTip"]);
        xdelta.TextChanged += (_, _) => { if (!_building) _store.Update(x => x with { Mods = x.Mods with { XDeltaPath = (xdelta.Text ?? "").Trim() } }); };
        return
        [
            Heading("settings.mods"),
            Check("ModsUseCache", "settings.modsCache", "settings.modsCacheTip", o.UseCache, (m, v) => m with { UseCache = v }),
            new WrapPanel { ItemSpacing = Mods.ModsUi.Space(2), Tag = Loc.Current["settings.modsCacheClear"], Children = { size, clear } },
            Check("ModsVerifyResult", "settings.modsVerify", "settings.modsVerifyTip", o.VerifyResult, (m, v) => m with { VerifyResult = v }),
            Check("ModsMergeReport", "settings.modsMergeReport", "settings.modsMergeReportTip", o.MergeReport, (m, v) => m with { MergeReport = v }),
            Check("ModsFullDiffReport", "settings.modsDiffFull", "settings.modsDiffFullTip", o.FullDiffReport, (m, v) => m with { FullDiffReport = v }),
            .. Core.Commands.AppCommands.Mobile ? Array.Empty<Control>() : [Row("settings.modsXDelta", xdelta)], // no program to pick there
        ];
    }
}
