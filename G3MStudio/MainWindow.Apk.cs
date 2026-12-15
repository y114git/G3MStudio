using G3MStudio.Core.Notifications;
using G3MStudio.Core.Packages;
using G3MStudio.Localization;

namespace G3MStudio;

public sealed partial class MainWindow
{
    /// <summary>Writes "name-modded.apk" next to the package the open data file was unpacked from, signed with Studio's own key.</summary>
    private async Task BuildApkAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var key = Workspaces.UserData.Combine("apk-signing.pem");
            var output = await Task.Run(() => ApkPackage.BuildAsync(folder, ApkPackage.SigningPem(key), cancellationToken), cancellationToken);
            Notify(NotificationLevel.Info, Loc.Current.Format("apk.built", ("name", Path.GetFileName(output))));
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
