using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia.Android;

[assembly: UsesPermission(global::Android.Manifest.Permission.ManageExternalStorage)]
[assembly: UsesPermission(global::Android.Manifest.Permission.RecordAudio)]
[assembly: UsesPermission(global::Android.Manifest.Permission.ReadExternalStorage, MaxSdkVersion = 32)]
[assembly: UsesPermission(global::Android.Manifest.Permission.WriteExternalStorage, MaxSdkVersion = 29)]

namespace G3MStudio;

// Landscape until the settings are read: the dock layout of the desktop (explorer, editors, inspector side by side) fits a wide screen as it is.
[Activity(Label = "G3MStudio", Icon = "@mipmap/icon", MainLauncher = true, Exported = true, Theme = "@style/G3MStudio.Theme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize)]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        AndroidDevice.Use(this);
        base.OnCreate(savedInstanceState);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == AndroidCaptureSource.AskCode) AndroidCaptureSource.Answered();
    }

    // Android shows the system bars again after the app comes back from the background; a swipe still brings them in for a moment.
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (!hasFocus || Window is not { } window || AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars) return;
        bars.SystemBarsBehavior = AndroidX.Core.View.WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
        bars.Hide(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars());
    }
}

// Android 10 keeps plain file paths only with legacy storage; from 11 on the all-files permission gives them.
[Application(Icon = "@mipmap/icon", RequestLegacyExternalStorage = true)]
public sealed class StudioApplication(IntPtr javaReference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App>(javaReference, transfer);

[global::Android.Content.ContentProviderAttribute(["io.github.y114git.g3mstudio.audio"], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/audio_paths")]
public sealed class AudioFileProvider : AndroidX.Core.Content.FileProvider;
