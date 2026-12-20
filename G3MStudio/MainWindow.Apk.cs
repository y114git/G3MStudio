using G3MStudio.Core.Notifications;
using G3MStudio.Core.Packages;
using G3MStudio.Localization;

namespace G3MStudio;

public sealed partial class MainWindow
{
    /// <summary>Writes "name-modded.apk" next to the package the open data file was unpacked from, signed with the user's key (Settings > Files) or else Studio's own.</summary>
    private async Task BuildApkAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var own = Workspaces.Settings.Current.ApkKeyPath;
            string? password = null;
            if (own.Length > 0)
            {
                password = await ProjectDialogs.AskTextAsync(this, Loc.Current["apk.passwordTitle"], Loc.Current.Format("apk.passwordLabel", ("name", Path.GetFileName(own))), "", false, secret: true);
                if (password is null) return; // cancelled: no build
            }

            var key = Workspaces.UserData.Combine("apk-signing.pem");
            var output = await Task.Run(() => ApkPackage.BuildAsync(folder, own.Length > 0 ? ApkPackage.KeyPem(own, password) : ApkPackage.SigningPem(key), Workspaces.Settings.Current.ApkPackageSuffix, cancellationToken), cancellationToken);
            Notify(NotificationLevel.Info, Loc.Current.Format(own.Length > 0 ? "apk.builtOwnKey" : "apk.built", ("name", Path.GetFileName(output))));
        }
        catch (OperationCanceledException)
        {
            // Cancel on the progress overlay; the original package and the last build stay as they were.
        }
        catch (Exception e)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("apk.buildFailed", ("reason", e.Message)));
        }
    }
}
