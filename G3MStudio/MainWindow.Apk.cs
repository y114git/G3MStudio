using G3MStudio.Core.Notifications;
#if MOBILE
using Avalonia.Platform.Storage;
using Avalonia.Threading;
#endif
using G3MLib.Packages;
using ApkPackage = G3MStudio.Core.Packages.ApkPackage;
using Signing = G3MLib.Packages.ApkPackage;
using G3MStudio.Core.Settings;
using G3MStudio.Localization;

namespace G3MStudio;

public sealed partial class MainWindow
{
    // The passwords typed in this session, so a save does not ask each time. They are never written anywhere.
    private readonly Dictionary<(string File, string Alias), (string Password, string? KeyPassword)> _apkPasswords = [];

    /// <summary>The certificate and key a package is signed with; null when the user cancels the password.</summary>
    private async Task<string?> ApkKeyAsync(ApkOptions settings, CancellationToken cancellationToken)
    {
        var (own, alias) = (settings.Path, settings.Alias);
        if (own.Length == 0) return await Task.Run(() => Signing.SigningPem(Workspaces.UserData.Combine("apk-signing.pem")), cancellationToken);
        _apkPasswords.Remove((own, alias), out var known);
        var password = known.Password ?? await AskKeyPasswordAsync(Path.GetFileName(own));
        if (password is null) return null;
        var keyPassword = known.KeyPassword;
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

        _apkPasswords[(own, alias)] = (password, keyPassword);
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

#if MOBILE
    // The files go into the cache: a single apk is handed to Android's installer from there, the parts of a split package are read into a session.
    private async Task InstallAsync(string output, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(ApkFolder);
        bool started;
        if (output.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
        {
            var install = Path.Join(ApkFolder, $"{Guid.NewGuid():N}.apk");
            await Task.Run(() => File.Copy(output, install), cancellationToken);
            started = PackageInstaller(install);
        }
        else
        {
            var (apks, obb, unsure) = await Task.Run(() => ApkPackage.ExtractParts(output, ApkFolder), cancellationToken);
            try
            {
                if (obb) Notify(NotificationLevel.Warning, Loc.Current["apk.obbSkipped"]);
                if (unsure) Notify(NotificationLevel.Warning, Loc.Current["apk.partsUnsure"]);
                started = await SplitInstaller(apks, () => Dispatcher.UIThread.Post(() => Notify(NotificationLevel.Warning, Loc.Current["apk.installRefused"])));
            }
            finally
            {
                foreach (var apk in apks) File.Delete(apk); // the session holds its own copy
            }
        }

        if (!started) Notify(NotificationLevel.Warning, Loc.Current["apk.installFailed"]);
    }

#endif
    /// <summary>False when the package could not be written. Writes "name-modded.apk" next to the package the open data file was unpacked from, signed with the user's key (Settings > Files) or else Studio's own.</summary>
    internal async Task<bool> BuildApkAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var game = ApkPackage.GameId(folder);
            var settings = Workspaces.Settings.Current.SigningFor(game);
            if (await ApkKeyAsync(settings, cancellationToken) is not { } key) return NotBuilt();
            if (!settings.SkipWarning && settings.Suffix.Length == 0 && settings.Edits.Package.Length == 0 &&
                !await Task.Run(() => ApkPackage.SameSigner(folder, key), cancellationToken))
            {
                if (await ProjectDialogs.AskSignatureAsync(this) is not { } answer) return NotBuilt();
                settings = settings with { Suffix = answer.Suffix, SkipWarning = answer.Remember };
                Workspaces.Settings.Update(s => s.WithSigning(game, settings));
            }
            var edits = settings.Edits == new Core.Packages.ApkEdits() ? null : settings.Edits;
            var output = await Task.Run(() => ApkPackage.BuildAsync(folder, key, settings.Suffix, edits, cancellationToken), cancellationToken);
            var name = Path.GetFileName(output);
#if MOBILE
            Mobile.Device.Index(output);
            // The package beside a cloud pick is in the private cache. Send the finished file straight to the chosen provider.
            if (PickedCopies.InCache(output))
            {
                var destination = await Pick.SaveAsync(StorageProvider, new FilePickerSaveOptions { SuggestedFileName = name, DefaultExtension = Path.GetExtension(name).TrimStart('.') });
                if (destination?.TryGetLocalPath() is not { } target)
                {
                    NotBuilt();
                    return false; // the change is only in the private cache so far, so the file must stay open
                }

                if (!PickedCopies.SameFile(output, target)) await Task.Run(() => File.Copy(output, target, overwrite: true), cancellationToken);
                await Pick.DeliverAsync(target);
                PickedCopies.Settle(output);
                name = destination.Name;
            }
            if (await ProjectDialogs.AskConfirmAsync(this, Loc.Current["apk.fileType"], Loc.Current["apk.install"]))
            {
                // The package is built whatever becomes of its installation.
                try { await InstallAsync(output, cancellationToken); }
                catch (InvalidDataException e) { Notify(NotificationLevel.Warning, e.Message); }
                catch (Exception e) { Notify(NotificationLevel.Warning, $"{Loc.Current["apk.installFailed"]} {e.Message}"); } // out of memory too: the build did not fail
            }
#endif
            var message = settings.Suffix.Length > 0 || settings.Edits.Package.Length > 0 ? "apk.builtAlongside" : settings.Path.Length > 0 ? "apk.builtOwnKey" : "apk.built";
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
