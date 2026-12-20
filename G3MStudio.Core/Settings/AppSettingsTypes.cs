
namespace G3MStudio.Core.Settings;

/// <summary>The explanatory text a page shows: hints say how to use something ("Drag on the waveform to select a region"), details tell about the current thing ("Storage: Regular, volume 1").</summary>
public enum HelpLevel
{
    All,
    Hints,
    Details,
    Off,
}

/// <summary>How a phone or tablet holds the window; a desktop ignores it.</summary>
public enum OrientationPolicy
{
    Landscape,
    Portrait,
    Auto,
}

public enum EditorTabsPlace
{
    Top,
    Left,
    Right,
}

public enum TabButtonsPlace
{
    MenuLeft,
    MenuRight,
    Hidden,
}

/// <summary>The start behaviour: reopen the last session, always show Home, or ask each time.</summary>
public enum StartupMode
{
    Restore,
    Home,
    Ask,
}

/// <summary>What to do with a data file whose hash differs from the one remembered: ask, use it and keep the saved layout, use it with a fresh layout, or refuse it.</summary>
public enum MismatchPolicy
{
    Ask,
    KeepLayout,
    FreshLayout,
    Refuse,
}

/// <summary>What Replace Frame does with a picture whose size differs from the frame: ask, stretch it into the frame's spot, keep its pixels 1:1 in that spot, or give the frame a spot of the picture's size.</summary>
public enum ReplaceSizePolicy
{
    Ask,
    Stretch,
    Keep,
    OwnSize,
}

/// <summary>What happens to a sprite's collision when its pictures change size: ask, keep the box and the masks where they are on the art, or fit them to the new pictures.</summary>
public enum SizeCollisionPolicy
{
    Ask,
    Keep,
    Fit,
}

/// <summary>Where the old art sits on a picture of another size, and with it the origin: bottom center suits characters that stand on their feet.</summary>
public enum SizeAnchor
{
    BottomCenter,
    Center,
    TopLeft,
}

public enum RunOptionsLocation
{
    StudioFolder,
    BesideDataFile,
}

/// <summary>How a Windows game is started on Linux and macOS. Native never uses a compatibility tool; Auto picks the best one found.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum CompatMode
{
    Auto,
    Native,
    Wine,
    Proton,
    Umu,
    PortProton,
    Custom,
}

public sealed record RunProfile(string Name, string Runner, string Arguments, bool DebugOutput, string WorkingDir = "", string Environment = "", CompatMode Compat = CompatMode.Auto, string CompatProgram = "", string WinePrefix = "", string CompatCommand = "");

/// <summary>Position and size of the main window in device pixels, and whether it was maximized; the numbers are those of the normal window.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>The size of a dialog window in device-independent units, remembered by window type.</summary>
public sealed record DialogSize(int Width, int Height);

/// <summary>What Studio does where it would refuse a risky action: refuse, warn and let the owner go on, or go on without asking.</summary>
public enum RiskChoice
{
    Refuse,
    Ask,
    Allow,
}

public static class RiskPolicy
{
    public static RiskChoice Of(AppSettings s) => s.AllowUnsafeSilently ? RiskChoice.Allow : s.AskRiskyActions ? RiskChoice.Ask : RiskChoice.Refuse;
}
