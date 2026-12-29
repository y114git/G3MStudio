using G3MStudio.Core.Notifications;
using G3MLib.Packages;
using ApkPackage = G3MStudio.Core.Packages.ApkPackage;
using Signing = G3MLib.Packages.ApkPackage;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;

namespace G3MStudio;

public sealed partial class MainWindow
{
    // The passwords typed in this session, so a save does not ask each time. They are never written anywhere.
    private (string File, string Alias, string Password, string? KeyPassword)? _apkPasswords;

    /// <summary>The certificate and key a package is signed with; null when the user cancels the password.</summary>
    private async Task<string?> ApkKeyAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var (own, alias) = (settings.ApkKeyPath, settings.ApkKeyAlias);
        if (own.Length == 0) return await Task.Run(() => Signing.SigningPem(Workspaces.UserData.Combine("apk-signing.pem")), cancellationToken);
        var known = _apkPasswords is { } typed && typed.File == own ? typed : default;
        _apkPasswords = null; // kept again only once they open the key
        var password = known.Password ?? await AskKeyPasswordAsync(Path.GetFileName(own));
        if (password is null) return null;
        var keyPassword = known.Alias == alias ? known.KeyPassword : null;
        string pem;
        try
        {
            pem = await Task.Run(() => Signing.KeyPem(own, password, alias, keyPassword), cancellationToken);
        }
        catch (KeyPasswordException e)
        {
            keyPassword = await AskKeyPasswordAsync(e.Alias);
            if (keyPassword is null) return null;
            pem = await Task.Run(() => Signing.KeyPem(own, password, alias, keyPassword), cancellationToken);
        }

        _apkPasswords = (own, alias, password, keyPassword);
        return pem;
    }

    private Task<string?> AskKeyPasswordAsync(string name) =>
        ProjectDialogs.AskTextAsync(this, Loc.Current["apk.passwordTitle"], Loc.Current.Format("apk.passwordLabel", ("name", name)), "", false, secret: true);

    // The user's own choice, and the data file is saved: no reason to stop what the save was for (closing, a run).
    private bool NotBuilt()
    {
        Notify(NotificationLevel.Warning, Loc.Current["apk.notBuilt"]);
        return true;
    }

    /// <summary>False when the package could not be written. Writes "name-modded.apk" next to the package the open data file was unpacked from, signed with the user's key (Settings > Files) or else Studio's own.</summary>
    internal async Task<bool> BuildApkAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var settings = Workspaces.Settings.Current;
            if (await ApkKeyAsync(settings, cancellationToken) is not { } key) return NotBuilt();
            var output = await Task.Run(() => ApkPackage.BuildAsync(folder, key, settings.ApkPackageSuffix, cancellationToken), cancellationToken);
            var name = Path.GetFileName(output);
#if MOBILE
            // The package beside a cloud pick is in the private cache. Send the finished file straight to the chosen provider.
            if (PickedCopies.InCache(output))
            {
                var destination = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { SuggestedFileName = name, DefaultExtension = "apk" });
                if (destination is null)
                {
                    NotBuilt();
                    return false; // the change is only in the private cache so far, so the file must stay open
                }

                await PickedCopies.CopyToAsync(output, destination.OpenWriteAsync);
                PickedCopies.Settle(output);
                name = destination.Name;
            }
#endif
            var message = settings.ApkPackageSuffix.Length > 0 ? "apk.builtAlongside" : settings.ApkKeyPath.Length > 0 ? "apk.builtOwnKey" : "apk.built";
            Notify(NotificationLevel.Info, Loc.Current.Format(message, ("name", name)));
            return true;
        }
        catch (OperationCanceledException)
        {
            return NotBuilt(); // Cancel on the progress overlay; the original package and the last build stay as they were.
        }
        catch (Exception e)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("apk.buildFailed", ("reason", e.Message)));
        }
        return false;
    }
}
