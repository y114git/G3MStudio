using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia.Android;

namespace G3MStudio;

// Landscape only: the dock layout of the desktop (explorer, editors, inspector side by side) fits a wide screen as it is.
[Activity(Label = "G3MStudio", MainLauncher = true, Exported = true, Theme = "@style/G3MStudio.Theme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize)]
public sealed class MainActivity : AvaloniaMainActivity;

[Application]
public sealed class StudioApplication(IntPtr javaReference, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App>(javaReference, transfer);
