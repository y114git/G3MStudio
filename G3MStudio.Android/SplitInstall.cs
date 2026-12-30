using Android.App;
using Android.Content;
using Android.Content.PM;

namespace G3MStudio;

/// <summary>Installs the parts of a split package in one session of Android's package installer, which then asks the user.</summary>
internal static class SplitInstall
{
    internal static Action? Refused;

    // The confirmations that arrived while Studio was in the background, where Android does not let an app open a screen.
    private static readonly System.Collections.Concurrent.ConcurrentQueue<Intent> Waiting = new();

    internal static void Ask(Context context, Intent confirm)
    {
        if (Mobile.Device.Background)
        {
            Waiting.Enqueue(confirm);
            return;
        }

        context.StartActivity(confirm);
    }

    internal static void AskWaiting(Activity activity)
    {
        while (Waiting.TryDequeue(out var confirm)) activity.StartActivity(confirm);
    }

    public static async Task<bool> StartAsync(Activity activity, IReadOnlyList<string> apks, Action refused)
    {
        Refused = refused;
        try
        {
            if (activity.PackageManager?.PackageInstaller is not { } installer) return false;
            using var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            var id = installer.CreateSession(parameters);
            var committed = false;
            try
            {
                using var session = installer.OpenSession(id);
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
                committed = true;
                return true;
            }
            finally
            {
                if (!committed) installer.AbandonSession(id);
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
            var ask = intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
            ask?.AddFlags(ActivityFlags.NewTask);
            if (ask is not null) SplitInstall.Ask(context, ask);
        }
        else if (state is not (PackageInstallStatus.Success or PackageInstallStatus.FailureAborted))
            SplitInstall.Refused?.Invoke();
    }
}
