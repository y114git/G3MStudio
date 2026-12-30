using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using G3MLib.Analyzer.Compiler;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;

/// <summary>What a name in code leads to: a place in this text, a resource tab, a declaration in another code entry, or a built-in name of the Function Reference.</summary>
public enum NavKind { Local, Resource, Code, Builtin, Choice }

/// <param name="Kind">What the name leads to.</param>
/// <param name="Key">The Explorer key of the resource or code entry; empty for a local place and a built-in name.</param>
/// <param name="Name">The name that was asked for.</param>
/// <param name="Offset">For <see cref="NavKind.Local"/>: the offset in this text. For <see cref="NavKind.Choice"/>: the index that resources of several types share.</param>
public readonly record struct NavTarget(NavKind Kind, string Key, string Name, int Offset = -1);

// Go to Definition for every kind of name: F12, Ctrl+click or a plain click (Settings > Code editor) and the underline of names that can be reached.
public sealed partial class CodeEditorTab
{
    /// <summary>A declaration in another code entry was asked for (a script function, macro, enum, global or instance variable): the entry key and the name to land on.</summary>
    public event Action<string, string>? DefinitionRequested;

    private (GmlDoc Doc, Dictionary<string, int> Locals, Dictionary<string, int> Globals)? _declarations;
    private (GmlDoc Doc, IReadOnlyList<AssetNumberEdit> Edits)? _assetNumbers;
    private int _clickOffset = -1;
    private LinkRenderer _link;

    private (Dictionary<string, int> Locals, Dictionary<string, int> Globals) DeclarationsOf(GmlDoc doc)
    {
        if (_declarations is not { } known || !ReferenceEquals(known.Doc, doc))
        {
            var (locals, globals) = GmlScopes.Declarations(doc.Text, doc.Tokens);
            _declarations = known = (doc, locals, globals);
        }

        return (known.Locals, known.Globals);
    }

    /// <summary>Where the name at an offset leads, or null when it leads nowhere. Reads the cached tables and the project symbol index only, so the underline can ask on every pointer move.</summary>
    /// <param name="offset">The offset of the name, number or string in the text.</param>
    /// <param name="plainClick">A plain click (Settings > Code editor > Click) takes only numbers where the code expects a resource, so a click can still put the caret in any other number.</param>
    public NavTarget? TargetAt(int offset, bool plainClick = false)
    {
        var doc = Doc;
        var token = doc.TokenAt(offset);
        if (token < 0) return null;
        if (doc.Tokens[token].Kind == GmlTokenKind.String) return EditorOptions.NavigateStrings ? NamedIn(doc, token) : null;
        if (doc.Tokens[token].Kind == GmlTokenKind.Number) return NumberTarget(doc, token, plainClick);
        if (doc.Tokens[token].Kind != GmlTokenKind.Identifier) return null;
        var word = doc.Slice(token);
        var member = token > 0 && doc.IsPunct(token - 1, '.');
        var owner = member && token > 1 && doc.Tokens[token - 2].Kind == GmlTokenKind.Identifier ? doc.Slice(token - 2) : "";
        if (member && owner is not ("global" or "self") && !IsObjectName(owner))
        {
            // Enum.member and the members of anything else: only an enum member is a declaration.
            if (GmlSymbols.EnumMemberOf(doc, word, owner) is { } enumMember) return new NavTarget(NavKind.Local, "", word, doc.Start(enumMember.Token));
            if (GmlProjectSymbols.Find(_workspace, owner, Target) is { Kind: "enum" } project) return new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", project.Entry), owner);
            return Builtin(word);
        }

        if (member && IsObjectName(owner)) return InstanceVariable(doc, owner, word) ?? Builtin(word);
        if (!member && DeclarationOffset(word, token) is { } declared) return new NavTarget(NavKind.Local, "", word, declared);
        if (member && owner == "global" && (DeclarationsOf(doc).Globals.TryGetValue(word, out var globalvar) ? globalvar : AssignmentOf(doc, word, global: true)) is { } here)
            return new NavTarget(NavKind.Local, "", word, doc.Start(here));
        if (!member && GmlNames.Definitions(_workspace)(word) is { } key)
            return key.StartsWith("code:", StringComparison.Ordinal) ? new NavTarget(NavKind.Code, key, word) : new NavTarget(NavKind.Resource, key, word);
        if (GmlProjectSymbols.Find(_workspace, word, Target, s => s.Kind switch { "global" => true, "global." => owner == "global", "variable" => !member || owner == "self", _ => !member }) is { } symbol)
            return new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", symbol.Entry), word);
        var instanceName = !member || owner == "self";
        if (instanceName && InstanceVariable(doc, GmlNames.OwnerObject(Entry, GmlNames.ObjectVariables(_workspace)) ?? "", word) is { } instance) return instance;
        if (Builtin(word) is { } builtin) return builtin;
        // Last, the first assignment in this text: a variable that nothing above declares (in a script, or an instance variable the Create code does not set).
        return instanceName && AssignmentOf(doc, word, global: false) is { } at ? new NavTarget(NavKind.Local, "", word, doc.Start(at)) : null;
    }

    // A string that is the whole name of a resource or a script ("spr_player"), as asset_get_index and the like take it.
    private NavTarget? NamedIn(GmlDoc doc, int token)
    {
        var (start, end) = StringContent(doc, token);
        var name = doc.Text[start..end];
        if (name.Length == 0 || !name.All(c => char.IsLetterOrDigit(c) || c == '_') || GmlNames.Definitions(_workspace)(name) is not { } key) return null;
        return key.StartsWith("code:", StringComparison.Ordinal) ? new NavTarget(NavKind.Code, key, name) : new NavTarget(NavKind.Resource, key, name);
    }

    // The text between the quotes of a string token ("...", '...' or @"...").
    private static (int Start, int End) StringContent(GmlDoc doc, int token)
    {
        var (start, end) = (doc.Start(token), doc.End(token));
        if (start < end && doc.Text[start] == '@') start++;
        return end - start >= 2 ? (start + 1, end - 1) : (start, start);
    }

    // A number where the code expects a resource leads to it; any other number, when the settings allow, leads to the one resource with that index or to a menu of all of them.
    private NavTarget? NumberTarget(GmlDoc doc, int token, bool plainClick)
    {
        if (EditorOptions.NavigateNumbers == NumberNavigation.Off) return null;
        // -1 and the like are no index: no resource has a negative one. The minus of a - 1 is a subtraction, not a sign.
        var start = doc.Start(token);
        var sign = token > 0 && doc.IsPunct(token - 1, '-') && (token < 2 || doc.Tokens[token - 2].Kind is GmlTokenKind.Operator or GmlTokenKind.Separator or GmlTokenKind.Keyword && !doc.IsPunct(token - 2, ')') && !doc.IsPunct(token - 2, ']'));
        if (sign || NumberAssets.LiteralAt(doc.Text, start) is not { Hex: false, Value: <= int.MaxValue } literal) return null;
        var found = ResourcesNumbered((int)literal.Value);
        // The type is read from the cache and the name now, so a resource renamed since the text last changed is still found.
        if (AssetNumbersOf(doc).FirstOrDefault(e => e.Start == start) is { } edit)
            return found.FirstOrDefault(f => f.Type == edit.Type) is { Name: not null } typed ? new NavTarget(NavKind.Resource, ResourceTypes.KeyOf(typed.Type, typed.Name), typed.Name) : null;
        if (EditorOptions.NavigateNumbers != NumberNavigation.Any || plainClick) return null;
        return found.Count switch
        {
            0 => null,
            1 => new NavTarget(NavKind.Resource, ResourceTypes.KeyOf(found[0].Type, found[0].Name), found[0].Name),
            _ => new NavTarget(NavKind.Choice, "", doc.Slice(token), (int)literal.Value),
        };
    }

    private IReadOnlyList<(string Type, string Name)> ResourcesNumbered(int index)
    {
        using (_workspace.Lock.Read()) return NumberAssets.Find(_workspace.Data, index);
    }

    // The numbers of the text that stand where a resource goes, for every asset type; read once per text, since the underline asks on every pointer move.
    private IReadOnlyList<AssetNumberEdit> AssetNumbersOf(GmlDoc doc)
    {
        if (_assetNumbers is { } known && ReferenceEquals(known.Doc, doc)) return known.Edits;
        IReadOnlyList<AssetNumberEdit> edits;
        using (_workspace.Lock.Read()) edits = AssetNumberReplacer.Find(doc.Text, new AssetNames(_workspace.Data), AssetNumbersApply.ParametersFor(_workspace), _workspace.Gms2OrLater);
        _assetNumbers = (doc, edits);
        return edits;
    }

    private bool IsObjectName(string name) => name.Length > 0 && GmlNames.ObjectVariables(_workspace)(name) is not null;

    // An instance variable the Create code of the object assigns: in this text when it is that Create code, else the Create entry that assigns it.
    private NavTarget? InstanceVariable(GmlDoc doc, string objectName, string word)
    {
        if (objectName.Length == 0 || GmlNames.VariableEntry(_workspace, objectName, word) is not { } entry) return null;
        if (entry == Entry && AssignmentOf(doc, word, global: false) is { } at) return new NavTarget(NavKind.Local, "", word, doc.Start(at));
        return new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", entry), word);
    }

    private static NavTarget? Builtin(string word) => GmlNames.Reference.Find(word) is not null ? new NavTarget(NavKind.Builtin, "", word) : null;

    /// <summary>The first token of the name that is assigned, or null: name = ... and self.name = ... when <paramref name="global"/> is false, global.name = ... when it is true, any of them when it is null.</summary>
    private static int? AssignmentOf(GmlDoc doc, string name, bool? global = null)
    {
        foreach (var i in doc.Named(name))
        {
            if (i + 1 >= doc.Tokens.Count || !doc.IsPunct(i + 1, '=') || i + 2 < doc.Tokens.Count && doc.IsPunct(i + 2, '=')) continue;
            var owner = i > 0 && doc.IsPunct(i - 1, '.') ? (i > 1 ? doc.Slice(i - 2) : "") : null;
            if (owner is not (null or "self" or "global") || global == true && owner != "global" || global == false && owner == "global") continue;
            if (i > 0 && doc.Tokens[i - 1].Kind == GmlTokenKind.Keyword && doc.Slice(i - 1) == "var") continue;
            return i;
        }

        return null;
    }

    /// <summary>F12 and the click: a name in this text moves the caret there, a resource opens its tab, a declaration in another entry opens that entry at the line, a built-in name shows the Function Reference.</summary>
    public void GoToDefinition(int offset, bool plainClick = false)
    {
        if (TargetAt(offset, plainClick) is not { } target) return;
        switch (target.Kind)
        {
            case NavKind.Local: MoveCaret(target.Offset); break;
            case NavKind.Resource: GoToRequested?.Invoke(target.Key); break;
            case NavKind.Code when target.Key == ResourceTypes.KeyOf("code", Target): GoToDeclaration(target.Name); break;
            case NavKind.Code: DefinitionRequested?.Invoke(target.Key, target.Name); break;
            case NavKind.Choice:
                Editor.CaretOffset = offset; // the menu opens under the number, for a click and for F12 alike
                new ContextMenu { ItemsSource = NumberResourceItems(target.Offset), Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft, PlacementRect = CaretRect() }.Open(Editor.TextArea.TextView);
                break;
            default: HelpRequested?.Invoke(target.Name); break;
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_link))]
    private void InstallGoTo()
    {
        _link = new LinkRenderer(() => Editor.Foreground);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_link);
        Editor.TextArea.KeyDown += (_, e) =>
        {
            if (e.Key != Key.F12 || e.KeyModifiers != KeyModifiers.None) return;
            GoToDefinition(Editor.CaretOffset);
            e.Handled = true;
        };
        // The tunnel keeps the editor from moving its caret before Ctrl+click goes; a plain click goes when the button is let go on the same name and nothing is selected.
        Editor.TextArea.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _clickOffset = -1;
            if (!e.GetCurrentPoint(Editor.TextArea).Properties.IsLeftButtonPressed || NameOffset(e.GetPosition(Editor)) is not { } offset) return;
            if (EditorOptions.Navigate == CodeNavigation.CtrlClick && e.KeyModifiers == KeyModifiers.Control)
            {
                GoToDefinition(offset);
                e.Handled = true;
            }
            else if (EditorOptions.Navigate == CodeNavigation.Click && e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1)
            {
                _clickOffset = offset;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            var started = _clickOffset;
            _clickOffset = -1;
            if (started >= 0 && Editor.SelectionLength == 0 && NameOffset(e.GetPosition(Editor)) is { } offset && offset == started) GoToDefinition(offset, plainClick: true);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        // The underline follows the pointer while a click would go: Ctrl held for Ctrl+click, always for a plain click.
        Editor.TextArea.PointerMoved += (_, e) => ShowLink(e.KeyModifiers, e.GetPosition(Editor));
        Editor.TextArea.PointerExited += (_, _) => ShowLink(KeyModifiers.None, null);
        Editor.TextArea.KeyDown += (_, e) => { if (e.Key is Key.LeftCtrl or Key.RightCtrl) ShowLink(KeyModifiers.Control, Editor.TextArea.TextView.IsPointerOver ? _hoverPoint : null); };
        Editor.TextArea.KeyUp += (_, e) => { if (e.Key is Key.LeftCtrl or Key.RightCtrl) ShowLink(KeyModifiers.None, null); };
    }

    // The offset of the name under the point, or null for a point past the end of a line or outside the text.
    private int? NameOffset(Point point) =>
        Editor.GetPositionFromPoint(point) is { IsAtEndOfLine: false } position ? Editor.Document.GetOffset(position.Location) : null;

    private void ShowLink(KeyModifiers modifiers, Point? point)
    {
        var wanted = EditorOptions.NavigateUnderline && (EditorOptions.Navigate == CodeNavigation.Click && modifiers == KeyModifiers.None || EditorOptions.Navigate == CodeNavigation.CtrlClick && modifiers == KeyModifiers.Control);
        var span = wanted && point is { } at ? NameSpan(at, EditorOptions.Navigate == CodeNavigation.Click) : null;
        if (_link.Span == span) return;
        _link.Span = span;
        // Cleared, not set to null: a local null would hide the I-beam the editor theme gives the text area.
        if (span is null) Editor.TextArea.ClearValue(InputElement.CursorProperty);
        else Editor.TextArea.Cursor = new Cursor(StandardCursorType.Hand);
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Text);
    }

    // The span of the name under the point when a click on it would go somewhere.
    private (int Start, int End)? NameSpan(Point point, bool plainClick)
    {
        if (NameOffset(point) is not { } offset || TargetAt(offset, plainClick) is null) return null;
        var doc = Doc;
        var token = doc.TokenAt(offset);
        return doc.Tokens[token].Kind == GmlTokenKind.String ? StringContent(doc, token) : (doc.Start(token), doc.End(token));
    }

    /// <summary>The span underlined now, for tests.</summary>
    public (int Start, int End)? LinkSpan => _link.Span;

    /// <summary>Tells the underline where the pointer is and which keys are down, for tests (the editor feeds it from the pointer and key events).</summary>
    internal void ShowLinkAt(KeyModifiers modifiers, Point? point) => ShowLink(modifiers, point);

    private sealed class LinkRenderer(Func<IBrush?> foreground) : IBackgroundRenderer
    {
        public (int Start, int End)? Span;

        public KnownLayer Layer => KnownLayer.Text;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Span is not { } span || span.End > (textView.Document?.TextLength ?? 0)) return;
            var brush = foreground() ?? Brushes.Gray;
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new AvaloniaEdit.Document.TextSegment { StartOffset = span.Start, Length = span.End - span.Start }))
                drawingContext.DrawLine(new Pen(brush, 1), new Point(rect.Left, rect.Bottom - 1), new Point(rect.Right, rect.Bottom - 1));
        }
    }
}
