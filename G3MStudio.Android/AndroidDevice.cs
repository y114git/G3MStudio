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

    public static void Use(Activity activity)
    {
        // Without all-files access a path cannot be opened: the pick then goes through a copy in the cache.
        Mobile.Device.LocalPath = uri => uri.IsFile || HasFileAccess(activity) ? LocalPath(uri) : null;
        Mobile.Device.HasFileAccess = () => HasFileAccess(activity);
        Mobile.Device.RequestFileAccess = () => RequestFileAccess(activity);
        Mobile.Device.Leave = () => activity.MoveTaskToBack(true);
        Mobile.Device.Orient = policy => activity.RequestedOrientation = policy switch
        {
            OrientationPolicy.Portrait => ScreenOrientation.SensorPortrait,
            OrientationPolicy.Auto => ScreenOrientation.FullUser, // follows the system rotation lock
            _ => ScreenOrientation.SensorLandscape,
        };
        AudioCaptureDevices.Source = new AndroidCaptureSource(activity);
        MainWindow.UrlOpener = target => OpenWeb(activity, target);
        Mobile.Device.OpenAudio = path => OpenAudio(activity, path);
    }

    private static bool OpenAudio(Activity activity, string path)
    {
        try
        {
            using var file = new Java.IO.File(path);
            using var uri = FileProvider.GetUriForFile(activity, activity.PackageName + ".audio", file);
            using var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "audio/*");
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

    private static bool HasFileAccess(Activity activity) => OperatingSystem.IsAndroidVersionAtLeast(30)
        ? global::Android.OS.Environment.IsExternalStorageManager
        : ContextCompat.CheckSelfPermission(activity, Manifest.Permission.WriteExternalStorage) == Permission.Granted;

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
            Downloads when long.TryParse(id, out _) => DownloadPath(link),
            // Picks from the Downloads, Images, Audio and Documents roots name a MediaStore row ("msf:12", "document:34").
            Downloads or Media when id?.Split(':', 2) is [_, var number] && long.TryParse(number, out _) => MediaPath(number),
            _ => null,
        };
    }

    private static string? DownloadPath(global::Android.Net.Uri link)
    {
        try
        {
            using var cursor = global::Android.App.Application.Context.ContentResolver?.Query(link, ["_display_name", "_size", "last_modified"], null, null, null);
            if (cursor?.MoveToFirst() != true || cursor.GetString(0) is not { Length: > 0 } name) return null;
            var folder = global::Android.OS.Environment.GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath;
            var file = new FileInfo(Path.Combine(folder, Path.GetFileName(name)));
            // The list does not tell the folder: a file of the same name must also have the same size or time to be the one picked.
            return file.Exists && ((file.Length > 0 && file.Length == cursor.GetLong(1)) || Math.Abs(new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds() - cursor.GetLong(2)) < 60_000) ? file.FullName : null;
        }
        catch (Java.Lang.Exception)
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
