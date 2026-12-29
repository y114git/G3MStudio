using Android.App;
using Android.Content;
using Android.Content.PM;

namespace G3MStudio;

/// <summary>Installs the parts of a split package in one session of Android's package installer, which then asks the user.</summary>
internal static class SplitInstall
{
    internal static Action? Failed;

    public static async Task<bool> StartAsync(Activity activity, IReadOnlyList<string> apks, Action failed)
    {
        Failed = failed;
        try
        {
            if (activity.PackageManager?.PackageInstaller is not { } installer) return false;
            using var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            var id = installer.CreateSession(parameters);
            using var session = installer.OpenSession(id);
            try
            {
                await Task.Run(() =>
                {
                    foreach (var apk in apks)
                    {
                        using var from = File.OpenRead(apk);
                        using var to = session.OpenWrite(Path.GetFileName(apk), 0, from.Length);
                        from.CopyTo(to);
                        to.Flush();
                        session.Fsync(to);
                    }
                });
                using var status = new Intent(activity, typeof(SplitInstallReceiver));
                // The system adds the state of the installation to the intent, so it has to stay mutable.
                var flags = PendingIntentFlags.UpdateCurrent | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);
                using var pending = PendingIntent.GetBroadcast(activity, id, status, flags);
                if (pending is null) return false;
                session.Commit(pending.IntentSender);
                return true;
            }
            catch
            {
                session.Abandon();
                throw;
            }
        }
        catch (Exception e) when (e is IOException or Java.IO.IOException or Java.Lang.SecurityException or Java.Lang.IllegalStateException or Java.Lang.IllegalArgumentException)
        {
            return false;
        }
    }
}

[BroadcastReceiver(Exported = false)]
internal sealed class SplitInstallReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        var state = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        if (state == PackageInstallStatus.PendingUserAction)
        {
#pragma warning disable CA1422 // the typed overload exists from Android 13 on
            using var ask = intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
            ask?.AddFlags(ActivityFlags.NewTask);
            if (ask is not null) context.StartActivity(ask);
        }
        else if (state is not (PackageInstallStatus.Success or PackageInstallStatus.FailureAborted))
            SplitInstall.Failed?.Invoke();
    }
}
