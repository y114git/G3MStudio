using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using G3MStudio.Commands;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>The menu bar: one menu per group of the command registry, and the Open Recent submenu.</summary>
public sealed partial class MainWindow
{
    private static Binding Tr(string key) => LocBinding.To(key);

    internal MenuOverflow Bar => field ??= new MenuOverflow(MainMenu);

    // Only the label: a phone has no keys to press, and the column of shortcuts costs menu width. The bindings keep working with a hardware keyboard.
    private static Avalonia.Input.KeyGesture? MenuGesture(string? shortcut) => AppCommands.Mobile ? null : Shortcuts.Parse(shortcut);

    private void BuildMenu()
    {
        foreach (var (titleKey, ids) in AppCommands.Menus)
        {
            var menu = new MenuItem();
            if (AppCommands.MenuContexts.TryGetValue(titleKey, out var context)) _contextMenus[menu] = context;
            AutomationProperties.SetAutomationId(menu, titleKey);
            menu.Bind(MenuItem.HeaderProperty, Tr(titleKey));
            var submenus = new Dictionary<string, MenuItem>();
            if (titleKey == "menu.project") _projectMenu = menu;
            foreach (var id in ids)
            {
                if (id == "-")
                {
                    if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
                    continue;
                }

                if (Registry.Find(id) is not { } command) continue; // not on this system
                var item = new MenuItem { Command = new RegistryCommand(Registry, command), InputGesture = MenuGesture(command.Shortcut) };
                _menuItems[id] = item;
                AutomationProperties.SetAutomationId(item, id);
                item.Bind(MenuItem.HeaderProperty, Tr(AppCommands.TitleKey(id)));
                // view.panel.explorer goes into the submenu "menu.sub.view.panel"; AppCommands.Submenu says which entries stay flat.
                if (AppCommands.Submenu(titleKey, id) is not { } group)
                {
                    menu.Items.Add(item);
                    continue;
                }

                if (!submenus.TryGetValue(group, out var submenu))
                {
                    submenu = new MenuItem { Name = "Menu_" + group.Replace('.', '_') };
                    submenu.Bind(MenuItem.HeaderProperty, Tr("menu.sub." + group));
                    submenus[group] = submenu;
                    menu.Items.Add(submenu);
                }

                submenu.Items.Add(item);
            }

            if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
            if (menu.Items.Count > 0) Bar.Add(menu);
        }

        Registry.ContextChanged += ShowContextMenus;
        Registry.ContextChanged += RefreshNewTips;
        Registry.ContextChanged += RefreshProjectTips;
        Registry.ShortcutChanged += RefreshMenuTip;
        ShowContextMenus();
        RefreshMenuTips();
        RefreshProjectTips();

        // Recent projects follow Open Project in the Project menu; the list is read when the menu opens.
        _recentProjectsMenu.Bind(MenuItem.HeaderProperty, Tr("cmd.project.recent"));
        if (_projectMenu is { } projectMenu)
        {
            projectMenu.Items.Insert(1, _recentProjectsMenu);
            projectMenu.SubmenuOpened += (_, _) => RefreshRecentProjects();
        }

        RefreshRecentProjects();

        // Run Recent Script is a submenu too; it follows Run Script in the Tools menu.
        _recentScriptsMenu.Bind(MenuItem.HeaderProperty, Tr("cmd.tools.recentScripts"));
        if (_menuItems.TryGetValue("tools.runScript", out var runScript) && runScript.Parent is ItemsControl tools) tools.Items.Insert(tools.Items.IndexOf(runScript) + 1, _recentScriptsMenu);
        Workspaces.Scripts.Changed += RefreshRecentScripts;
        Registry.ContextChanged += RefreshRecentScripts;
        RefreshRecentScripts();

        // Open Recent is a submenu, not a command; it follows Open in the File menu.
        _recentMenu.Bind(MenuItem.HeaderProperty, Tr("cmd.file.openRecent"));
        if (Bar.Items[0] is { } file) file.Items.Insert(1, _recentMenu);
    }

    private readonly Dictionary<string, MenuItem> _menuItems = [];
    private MenuItem? _projectMenu;
    private readonly Dictionary<MenuItem, string> _contextMenus = [];

    /// <summary>The Room, Image, Code and Sprite menus show only while a tab of their kind is in front.</summary>
    private void ShowContextMenus()
    {
        foreach (var (menu, context) in _contextMenus) menu.IsVisible = Registry.HasContext(context);
    }

    private void RefreshMenuTips()
    {
        foreach (var id in _menuItems.Keys) RefreshMenuTip(id);
    }

    private void RefreshMenuTip(string id)
    {
        if (!_menuItems.TryGetValue(id, out var item)) return;
        ToolTip.SetTip(item, KeyTips.For(Registry, id, Loc.Current[AppCommands.TitleKey(id)]));
        ToolTip.SetShowOnDisabled(item, true);
    }

    // A New entry that is off while a file is open is off because the data file has no section for it: the tip says so.
    private void RefreshNewTips()
    {
        foreach (var type in ResourceListCommand.Creatable)
        {
            var id = "file.new." + type;
            if (!_menuItems.TryGetValue(id, out var item)) continue;
            if (Registry.HasContext(AppCommands.WorkspaceOpen) && !Registry.HasContext(AppCommands.CanNew(type)))
                ToolTip.SetTip(item, Loc.Current.Format("explorer.noSection", ("type", Loc.Current["explorer.typeOne." + type])));
            else RefreshMenuTip(id);
        }
    }
    private readonly MenuItem _recentMenu = new() { Name = "OpenRecent" };

    // Copies of one game share its name: the end of the path tells them apart, with as many folders as that takes.
    internal static string RecentName((string Name, string Path) entry, IEnumerable<(string Name, string Path)> all)
    {
        static string End(string path, int parts) => string.Join(Path.DirectorySeparatorChar, path.Split(Path.DirectorySeparatorChar).TakeLast(parts));
        var twins = all.Where(e => e.Name == entry.Name && e.Path != entry.Path).Select(e => e.Path).ToList();
        if (twins.Count == 0) return entry.Name;
        var parts = 2;
        while (End(entry.Path, parts) != entry.Path && twins.Exists(twin => string.Equals(End(twin, parts), End(entry.Path, parts), PathRules.Comparison))) parts++;
        return $"{entry.Name} ({End(entry.Path, parts)})";
    }

    private void RefreshRecentMenu()
    {
        _recentMenu.Items.Clear();
        var entries = Workspaces.Recent.Entries.Take(10).ToList();
        foreach (var entry in entries)
        {
            var item = new MenuItem { Header = RecentName((entry.Name, entry.Path), entries.Select(e => (e.Name, e.Path))), Tag = entry.Path };
            ToolTip.SetTip(item, entry.Path);
            item.Click += (_, _) => OpenRecentAsync(entry.Path).Forget();
            _recentMenu.Items.Add(item);
        }

        if (_recentMenu.Items.Count == 0)
        {
            var none = new MenuItem { IsEnabled = false };
            none.Bind(MenuItem.HeaderProperty, Tr("start.empty"));
            _recentMenu.Items.Add(none);
            return;
        }

        _recentMenu.Items.Add(new Separator());
        var clear = new MenuItem { Name = "ClearRecent" };
        clear.Bind(MenuItem.HeaderProperty, Tr("start.clear"));
        clear.Click += (_, _) => Workspaces.Recent.Clear();
        _recentMenu.Items.Add(clear);
    }
}
