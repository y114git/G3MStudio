using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using G3MStudio.Commands;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

// Window-level shortcut handling.
public sealed partial class MainWindow
{
    /// <summary>The floating window a key is being handled for; null for a key of this window.</summary>
    private Window? _keyWindow;

    /// <summary>The focus of the window the current key came from, so a command acts where the user is.</summary>
    private Avalonia.Input.IFocusManager? KeyFocus => (_keyWindow ?? this).FocusManager;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Settings.ShortcutsEditor.Capturing) return; // the Settings page is waiting for keys to assign
        if (_blocked)
        {
            // A script holds the data: no shortcut may touch it, and Escape stops the script.
            if (e.Key == Key.Escape) _exporting?.Cancel();
            e.Handled = true;
            return;
        }

        // With the focus inside the image editor its own keys come first (undo, redo, apply, copy and the rest act on the picture, not on the data file).
        if (e.Source is Avalonia.Visual inside && inside.FindAncestorOfType<G3MStudio.Editor.ImageEditorView>(true) is { } image && image.HandleKey(e))
        {
            e.Handled = true;
            return;
        }

        if (EditTextByCommand(e)) return;

        // A command that does not apply here (an image command on a room) leaves the key to the focused control, which may have its own use of it.
        if (Shortcuts.Match(Registry, e) is { } command && Registry.IsEnabled(command) && !TypesText(e.Source, e.Key, e.KeyModifiers) && !(command.Id.StartsWith("img.", StringComparison.Ordinal) && e.Source is TextBox or NumericUpDown))
        {
            // Typed changes in a code, shader or text file editor are saved first; with none the key saves the data file.
            var from = e.Source as Avalonia.Visual;
            // In an image editor the key does one thing: a picture waiting for Apply (this tab's was taken by the view above, another tab's here) is applied, and only with none the file is saved.
            if (command.Id == "file.save" && from?.FindAncestorOfType<G3MStudio.Editor.ImageEditorView>() is not null && _pictureSessions.Values.Any(p => p.Session.Dirty)) ApplyDirtyPicturesAsync().Forget();
            else if (command.Id == "file.save" && from?.FindAncestorOfType<G3MStudio.Editor.CodeEditorTab>() is { HasPending: true } code) code.Apply();
            else if (command.Id == "file.save" && from?.FindAncestorOfType<G3MStudio.Editor.ShaderSourceView>()?.SaveAll() == true) { }
            else if (command.Id == "file.save" && from?.FindAncestorOfType<G3MStudio.Editor.TextFileView>() is { HasPending: true } text) text.Apply();
            else Registry.Execute(command.Id);
            e.Handled = true;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // The pan button over a picture moves it; a command bound to the same button (back, forward) waits for a press elsewhere.
        if (Settings.ShortcutsEditor.Capturing || _blocked || G3MStudio.Editor.SheetNav.Takes(e)) return;
        if (MouseGestures.Match(Registry, e) is not { } command || !Registry.IsEnabled(command)) return;
        Registry.Execute(command.Id);
        // A left or middle click also has a job in the control under it (selecting, go to definition, panning): the command runs and the click goes on.
        if (MouseGestures.Describe(e) is { } gesture && !gesture.EndsWith("Mouse1", StringComparison.Ordinal) && !gesture.EndsWith("Mouse3", StringComparison.Ordinal)) e.Handled = true;
    }

    /// <summary>
    /// A plain letter, digit or punctuation key in a text box or the code editor is typing, not a shortcut: the single-key tool shortcuts of the image
    /// editor (B, E, M and the rest) must not swallow it. Function keys, Escape and anything with Ctrl, Alt or the Windows key stay shortcuts.
    /// </summary>
    internal static bool TypesText(object? source, Key key, KeyModifiers modifiers) =>
        source is TextBox or NumericUpDown or AvaloniaEdit.Editing.TextArea && (modifiers is KeyModifiers.None or KeyModifiers.Shift && key is not (>= Key.F1 and <= Key.F24 or Key.Escape) || EditsText(key, modifiers));

    /// <summary>Cut, copy and paste belong to the focused text (they have no command): the window must not turn them into file-wide commands.</summary>
    private static bool EditsText(Key key, KeyModifiers modifiers) =>
        modifiers == Shortcuts.Command && key is Key.X or Key.C or Key.V or Key.Insert
        || modifiers == KeyModifiers.Shift && key is Key.Insert or Key.Delete;

    /// <summary>The text chords that have a command, and what each does to the focused text.</summary>
    private static readonly (string Id, string[] Native)[] TextChords = [("edit.undo", ["Ctrl+Z"]), ("edit.redo", ["Ctrl+Y", "Ctrl+Shift+Z"]), ("edit.selectAll", ["Ctrl+A"])];

    /// <summary>
    /// Undo, redo and select all in a text box or the code editor act on that text, on the user's keys for those commands: a rebound key works there too,
    /// and the control's own default chord stops when the user took it away. True when the key was one of them.
    /// </summary>
    private bool EditTextByCommand(KeyEventArgs e)
    {
        if (e.Source is not (TextBox or AvaloniaEdit.Editing.TextArea)) return false;
        var bound = Shortcuts.Match(Registry, e)?.Id;
        if (bound is not null && TextChords.Any(c => c.Id == bound))
        {
            Act(e.Source, bound);
            e.Handled = true;
            return true;
        }

        // A default chord no longer bound to its command does nothing here, unless another command took it (that command runs as usual).
        if (bound is null && TextChords.Any(c => c.Native.Any(g => Shortcuts.Parse(g) is { } gesture && gesture.Matches(e))))
        {
            e.Handled = true;
            return true;
        }

        return false;

        static void Act(object? source, string id)
        {
            if (source is TextBox box)
            {
                if (id == "edit.undo") box.Undo();
                else if (id == "edit.redo") box.Redo();
                else box.SelectAll();
            }
            else if (source is Avalonia.Visual area && area.FindAncestorOfType<AvaloniaEdit.TextEditor>() is { } editor)
            {
                if (id == "edit.undo") editor.Undo();
                else if (id == "edit.redo") editor.Redo();
                else editor.SelectAll();
            }
        }
    }
}
