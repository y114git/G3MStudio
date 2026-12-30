using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia.Android;

[assembly: UsesPermission(global::Android.Manifest.Permission.ManageExternalStorage)]
[assembly: UsesPermission(global::Android.Manifest.Permission.RecordAudio)]
[assembly: UsesPermission(global::Android.Manifest.Permission.RequestInstallPackages)]
[assembly: UsesPermission(global::Android.Manifest.Permission.ReadExternalStorage, MaxSdkVersion = 32)]
[assembly: UsesPermission(global::Android.Manifest.Permission.WriteExternalStorage, MaxSdkVersion = 29)]

namespace G3MStudio;

// Landscape until the settings are read: the dock layout of the desktop (explorer, editors, inspector side by side) fits a wide screen as it is.
// A mouse or keyboard plugged in and a new text size or language must not restart the activity. A new density must: Avalonia reads it only for a new view.
[Activity(Label = "G3MStudio", Icon = "@mipmap/icon", MainLauncher = true, Exported = true, Theme = "@style/G3MStudio.Theme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Touchscreen | ConfigChanges.FontScale | ConfigChanges.Locale | ConfigChanges.LayoutDirection,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize)]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        AndroidDevice.Use(this);
        Core.Settings.UiSizing.TextScale = Resources?.Configuration?.FontScale ?? 1;
        base.OnCreate(savedInstanceState);
        Mobile.Shell.Current?.Rescale();
    }

    protected override void OnStart()
    {
        base.OnStart();
        Mobile.Device.Background = false;
        SplitInstall.AskWaiting(this);
    }

    protected override void OnStop()
    {
        Mobile.Device.Background = true;
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        AndroidDevice.Release(this);
        base.OnDestroy();
    }

    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        if (Math.Abs(Core.Settings.UiSizing.TextScale - newConfig.FontScale) < 0.01) return;
        Core.Settings.UiSizing.TextScale = newConfig.FontScale;
        Mobile.Shell.Current?.Rescale();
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
public sealed class StudioApplication(IntPtr javaReference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App>(javaReference, transfer)
{
    // Avalonia does not find the "monospace" family of the system, so code would be shown in the proportional font. A phone without this file keeps that.
    private const string MonoFile = "/system/fonts/DroidSansMono.ttf";
    private static readonly Uri MonoKey = new("fonts:system-mono");

    protected override Avalonia.AppBuilder CustomizeAppBuilder(Avalonia.AppBuilder builder)
    {
        builder = base.CustomizeAppBuilder(builder);
        if (!File.Exists(MonoFile)) return builder;
        var family = new Avalonia.Media.FontFamily(MonoKey.AbsoluteUri + "#Droid Sans Mono");
        return builder
            .With(new Avalonia.Media.FontManagerOptions { FontFamilyMappings = new Dictionary<string, Avalonia.Media.FontFamily> { ["monospace"] = family } })
            .ConfigureFonts(manager => manager.AddFontCollection(new Avalonia.Media.Fonts.EmbeddedFontCollection(MonoKey, new Uri("file://" + MonoFile))));
    }
}

[global::Android.Content.ContentProviderAttribute(["space.y114.g3mstudio.audio"], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/audio_paths")]
public sealed class AudioFileProvider : AndroidX.Core.Content.FileProvider;
