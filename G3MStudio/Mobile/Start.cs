using Avalonia.Controls;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Mobile;

/// <summary>Builds the one view of the app. Android can make the activity again (rotation, a resize, coming back from memory pressure): the same shell and main window are handed out each time.</summary>
public static class Start
{
    private static Shell? _shell;

    public static Control MainView()
    {
        if (_shell is not null)
        {
            (_shell.Parent as ContentControl)?.SetValue(ContentControl.ContentProperty, null);
            return _shell;
        }

#pragma warning disable CA2000 // the main window lives as long as the app
        var window = new MainWindow();
#pragma warning restore CA2000
        window.Opened += (_, _) =>
        {
            window.RunFirstLaunch();
            window.StartSessionAsync().Forget();
            AskFileAccessAsync(window).Forget();
        };
        _shell = new Shell(window);
        return _shell;
    }

    // Games, projects and mods are opened where they are, so the app asks for file access at start until it has it.
    private static async Task AskFileAccessAsync(MainWindow owner)
    {
        if (Device.HasFileAccess() || !owner.Workspaces.Settings.Current.AskFileAccess) return;
        var (allow, never) = await ProjectDialogs.AskConfirmRememberAsync(owner, Loc.Current["mobile.storageTitle"], Loc.Current["mobile.storageMessage"], okKey: "mobile.storageAllow", cancelKey: "mobile.storageLater");
        if (allow) Device.RequestFileAccess();
        else if (never) owner.Workspaces.Settings.Update(s => s with { AskFileAccess = false });
    }
}
