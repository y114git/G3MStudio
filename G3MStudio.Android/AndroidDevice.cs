using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using G3MStudio.Audio;
using G3MStudio.Core.Settings;

namespace G3MStudio;

/// <summary>The Android side of <see cref="Mobile.Device"/>. Files stay in their own folders: the app asks once for access to all files (it is not sold through a store, so that is allowed).</summary>
internal static class AndroidDevice
{
    private const string ExternalStorage = "com.android.externalstorage.documents";
    private const string Downloads = "com.android.providers.downloads.documents";
    private const string Media = "com.android.providers.media.documents";

    private static readonly Owned<Activity> Shown = new();

    // The callbacks are static and outlive the activity: none of them holds it.
    public static void Use(Activity activity)
    {
        Shown.Take(activity);
        Mobile.Device.MemoryBytes = () => global::Android.OS.Debug.Pss * 1024;
        // Without all-files access a path cannot be opened: the pick then goes through a copy in the cache.
        Mobile.Device.LocalPath = uri => uri.IsFile || HasFileAccess() ? LocalPath(uri) : null;
        Mobile.Device.HasFileAccess = HasFileAccess;
        Mobile.Device.Index = path => global::Android.Media.MediaScannerConnection.ScanFile(Application.Context, [path], null, null);
        Mobile.Device.RequestFileAccess = () =>
        {
            if (Shown.Current is { } shown) RequestFileAccess(shown);
        };
        MainWindow.LeaveApp = () => Shown.Current?.MoveTaskToBack(true);
        Mobile.Device.Orient = policy =>
        {
            if (Shown.Current is not { } shown) return;
            var wanted = policy switch
            {
                OrientationPolicy.Portrait => ScreenOrientation.SensorPortrait,
                OrientationPolicy.Auto => ScreenOrientation.FullUser, // follows the system rotation lock
                _ => ScreenOrientation.SensorLandscape,
            };
            if (shown.RequestedOrientation != wanted) shown.RequestedOrientation = wanted; // asking again while the window opens can leave it hidden
        };
        AudioCaptureDevices.Source = new AndroidCaptureSource(() => Shown.Current);
        MainWindow.UrlOpener = target => Shown.Current is { } shown && OpenWeb(shown, target);
        Mobile.Device.OpenAudio = path => Shown.Current is { } shown && View(shown, path, "audio/*");
        MainWindow.PackageInstaller = path => Shown.Current is { } shown && View(shown, path, "application/vnd.android.package-archive");
        MainWindow.SplitInstaller = (apks, failed) => Shown.Current is { } shown ? SplitInstall.StartAsync(shown, apks, failed) : Task.FromResult(false);
    }

    public static void Release(Activity activity) => Shown.Release(activity);

    // Hands a file of the cache to another app through the provider (see audio_paths.xml).
    private static bool View(Activity activity, string path, string type)
    {
        try
        {
            using var file = new Java.IO.File(path);
            using var uri = FileProvider.GetUriForFile(activity, activity.PackageName + ".audio", file);
            using var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, type);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            activity.StartActivity(intent);
            return true;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.IllegalArgumentException or Java.Lang.SecurityException)
        {
            return false;
        }
    }

    // Web pages open in the browser. A folder cannot: Android has no common file manager to hand a path to.
    private static bool OpenWeb(Activity activity, string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        try
        {
            using var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri.AbsoluteUri));
            activity.StartActivity(intent);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
    }

    private static bool HasFileAccess() => OperatingSystem.IsAndroidVersionAtLeast(30)
        ? global::Android.OS.Environment.IsExternalStorageManager
        : ContextCompat.CheckSelfPermission(global::Android.App.Application.Context, Manifest.Permission.WriteExternalStorage) == Permission.Granted;

    private static void RequestFileAccess(Activity activity)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            using var app = global::Android.Net.Uri.Parse("package:" + activity.PackageName);
            using var intent = new Intent(global::Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, app);
            try
            {
                activity.StartActivity(intent);
            }
            catch (ActivityNotFoundException)
            {
                // Some builds (Android Go, TV) have no page for one app, only the list of all of them.
                using var list = new Intent(global::Android.Provider.Settings.ActionManageAllFilesAccessPermission);
                try { activity.StartActivity(list); }
                catch (ActivityNotFoundException) { Telemetry.Log(SentryLogLevel.Warning, "no all files access settings page"); }
            }
        }
        else
            ActivityCompat.RequestPermissions(activity, [Manifest.Permission.ReadExternalStorage, Manifest.Permission.WriteExternalStorage], 1);
    }

    /// <summary>The path of a document or folder of the device's own storage (internal or a memory card, and Downloads); null for cloud providers.</summary>
    internal static string? LocalPath(Uri uri)
    {
        if (uri.IsFile) return uri.LocalPath;
        if (uri.Scheme != "content") return null;
        var link = global::Android.Net.Uri.Parse(uri.OriginalString)!;
        var id = global::Android.Provider.DocumentsContract.IsTreeUri(link)
            ? uri.OriginalString.Contains("/document/", StringComparison.Ordinal) ? global::Android.Provider.DocumentsContract.GetDocumentId(link) : global::Android.Provider.DocumentsContract.GetTreeDocumentId(link)
            : global::Android.Provider.DocumentsContract.IsDocumentUri(global::Android.App.Application.Context, link) ? global::Android.Provider.DocumentsContract.GetDocumentId(link) : null;
        return link.Authority switch
        {
            ExternalStorage when id?.Split(':', 2) is [var volume, var rest] => Path.Combine(volume == "primary" ? global::Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath : "/storage/" + volume, rest),
            Downloads when id?.StartsWith("raw:", StringComparison.Ordinal) == true => id[4..],
            // A file just made in the Downloads root has a number of the download list, which is no MediaStore row.
            Downloads when long.TryParse(id, out _) => OpenedPath(link),
            // Picks from the Downloads, Images, Audio and Documents roots name a MediaStore row ("msf:12", "document:34").
            Downloads or Media when id?.Split(':', 2) is [_, var number] && long.TryParse(number, out _) => MediaPath(number),
            _ => null,
        };
    }

    // The provider gives a number and a name, which a file in another folder can have too: the opened file itself tells its path.
    private static string? OpenedPath(global::Android.Net.Uri link)
    {
        try
        {
            using var opened = global::Android.App.Application.Context.ContentResolver?.OpenFileDescriptor(link, "r");
            return opened is not null && File.ResolveLinkTarget("/proc/self/fd/" + opened.Fd, false)?.FullName is { } path && File.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            return null; // the pick goes through a copy instead
        }
    }

    private static string? MediaPath(string id)
    {
        try
        {
            if (global::Android.Provider.MediaStore.Files.GetContentUri("external") is not { } files) return null;
            using var cursor = global::Android.App.Application.Context.ContentResolver?.Query(files, ["_data"], "_id=?", [id], null);
            return cursor?.MoveToFirst() == true && cursor.GetString(0) is { Length: > 0 } path ? path : null;
        }
        catch (Java.Lang.Exception)
        {
            return null; // a provider that refuses the query: the pick goes through a copy instead
        }
    }
}
