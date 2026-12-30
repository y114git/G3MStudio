namespace G3MStudio.Mobile;

/// <summary>What the shared code needs from the phone or tablet it runs on; each platform head fills these in at start.</summary>
public static class Device
{
    public static Func<long> MemoryBytes { get; set; } = Core.Workspace.ProcessUsage.MemoryBytes;
    public static bool Background { get; set; }

    /// <summary>The file path behind a picked item's link (Android gives content links); null when it has none.</summary>
    public static Func<Uri, string?> LocalPath { get; set; } = _ => null;

    public static Func<string, bool> OpenAudio { get; set; } = _ => false;

    /// <summary>Whether the app may read and write files in their own folders.</summary>
    public static Func<bool> HasFileAccess { get; set; } = () => true;

    /// <summary>Asks the system for that access (Android shows its own settings page).</summary>
    public static Action RequestFileAccess { get; set; } = () => { };

    /// <summary>Tells the system a file was written by its path, so its file pickers show it with the real size.</summary>
    public static Action<string> Index { get; set; } = _ => { };

    /// <summary>Lets the screen turn as the setting says.</summary>
    public static Action<Core.Settings.OrientationPolicy> Orient { get; set; } = _ => { };
}
