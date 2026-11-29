using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaEdit.Search;
using G3MStudio.Core.Localization;
using G3MStudio.Localization;

namespace G3MStudio.Editor;

/// <summary>
/// A text file of the Included Files folder in the code editor control (colours, line numbers, find and replace, its own undo). Apply hands the text to
/// <see cref="ApplyRequested"/>, which writes it through one undoable command; Revert goes back to the text last applied.
/// </summary>
public sealed class TextFileView : DockPanel
{
    private readonly AvaloniaEdit.TextEditor _editor;
    private readonly Button _apply = new() { Name = "TextApply", Content = Loc.Current["code.save"] };
    private readonly Button _revert = new() { Name = "TextRevert", Content = Loc.Current["code.revert"] };
    private readonly SearchPanel _search;
    private string _applied;

    /// <summary>Opens the find panel of the text (Ctrl+F).</summary>
    public void ShowFind() => SearchPanelTexts.Show(_search, this);

    public TextFileView(string text)
    {
        _applied = text;
        Name = "TextFileView";
        _editor = GmlColorizer.CreateEditor(text, false, out var colorizer, true);
        _editor.Name = "TextFile";
        _search = SearchPanel.Install(_editor);
        _search.IsReplaceMode = true;
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => SearchPanelTexts.Apply(_search), DispatcherPriority.Loaded);
        void Relabel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Localizer.Language)) return;
            _apply.Content = Loc.Current["code.save"];
            _revert.Content = Loc.Current["code.revert"];
            SearchPanelTexts.Apply(_search);
        }

        LanguageWatch.Follow(this, Relabel);
        _editor.TextChanged += (_, _) =>
        {
            colorizer.Tokenize(_editor.Text, true);
            _editor.TextArea.TextView.Redraw();
            Changed?.Invoke();
        };
        _apply.Click += (_, _) => Apply();
        _revert.Click += (_, _) => _editor.Text = _applied;
        var bar = new WrapPanel { ItemSpacing = 8, Margin = new Thickness(8, 4), Children = { _apply, _revert } };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);
        Children.Add(_editor);
    }

    /// <summary>Hands the text in the editor to <see cref="ApplyRequested"/> (the Save button, or the window's save key).</summary>
    public void Apply() => ApplyRequested?.Invoke(_editor.Text);

    /// <summary>Apply was pressed with the text in the editor.</summary>
    public event Action<string>? ApplyRequested;

    public event Action? Changed;

    public string Text => _editor.Text;

    /// <summary>True while the text differs from what was last applied.</summary>
    public bool HasPending => _editor.Text != _applied;

    public void MarkApplied() => _applied = _editor.Text;

    /// <summary>Replaces the text (a test, or a change that came from elsewhere).</summary>
    public void SetText(string text) => _editor.Text = text;
}
