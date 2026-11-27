namespace G3MStudio.Core.Commands;

public static partial class AppCommands
{
    /// <summary>Set while the room tab in front has one instance selected (Go to Object works).</summary>
    public const string InstanceSelected = "instanceSelected";

    /// <summary>Set while the thing in front (a selected instance, layer, object tab or object row) shows a sprite or tile set to go to.</summary>
    public const string SpriteLinked = "spriteLinked";

    private static void AddNavigation(CommandRegistry registry, IShell shell)
    {
        // Ctrl+F12 and Alt+Shift+F12 sit next to F12 (Go to Definition), Shift+F12 (Find Usages) and Alt+F12 (Peek) of the code editor.
        registry.Add(new Command("go.object", "Ctrl+F12", shell.GoToObject, InstanceSelected));
        registry.Add(new Command("go.sprite", "Alt+Shift+F12", shell.GoToSprite, SpriteLinked));
    }
}
