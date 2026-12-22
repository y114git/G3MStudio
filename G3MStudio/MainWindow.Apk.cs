using G3MStudio.Core.Notifications;
using G3MStudio.Core.Packages;
using G3MStudio.Localization;

namespace G3MStudio;

public sealed partial class MainWindow
{
    /// <summary>Writes "name-modded.apk" next to the package the open data file was unpacked from, signed with the user's key (Settings > Files) or else Studio's own.</summary>
    internal async Task<bool> BuildApkAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var settings = Workspaces.Settings.Current;
            var own = settings.ApkKeyPath;
            string? password = null;
            if (own.Length > 0)
            {
                password = await ProjectDialogs.AskTextAsync(this, Loc.Current["apk.passwordTitle"], Loc.Current.Format("apk.passwordLabel", ("name", Path.GetFileName(own))), "", false, secret: true);
                if (password is null) return false; // cancelled: no build
            }

            var key = Workspaces.UserData.Combine("apk-signing.pem");
            var output = await Task.Run(() => ApkPackage.BuildAsync(folder, own.Length > 0 ? ApkPackage.KeyPem(own, password) : ApkPackage.SigningPem(key), settings.ApkPackageSuffix, cancellationToken), cancellationToken);
            var name = Path.GetFileName(output);
#if MOBILE
            // The package beside a cloud pick is in the private cache. Send the finished file straight to the chosen provider.
            if (Mobile.PickedCopies.InCache(output))
            {
                var destination = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { SuggestedFileName = name, DefaultExtension = "apk" });
                if (destination is null) return false;
                await Mobile.PickedCopies.CopyToAsync(output, destination);
                name = destination.Name;
            }
#endif
            var message = settings.ApkPackageSuffix.Length > 0 ? "apk.builtAlongside" : own.Length > 0 ? "apk.builtOwnKey" : "apk.built";
            Notify(NotificationLevel.Info, Loc.Current.Format(message, ("name", name)));
            return true;
        }
        catch (OperationCanceledException)
        {
            // Cancel on the progress overlay; the original package and the last build stay as they were.
        }
        catch (Exception e)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("apk.buildFailed", ("reason", e.Message)));
        }
        return false;
    }
}
