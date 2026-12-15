namespace G3MStudio.Core.Settings;

/// <summary>The click that takes the code editor from a name to its definition: Ctrl+click, a plain click, or none.</summary>
public enum CodeNavigation { CtrlClick, Click, Off }

/// <summary>Which numbers in code lead to a resource: none, those the code passes where a resource goes (draw_sprite(5, ...), sprite_index = 5), or any number, with a menu when resources of several types have that index.</summary>
public enum NumberNavigation { Off, Expected, Any }
