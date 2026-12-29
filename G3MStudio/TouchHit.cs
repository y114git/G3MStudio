using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using G3MStudio.Core.Settings;

namespace G3MStudio;

/// <summary>
/// Expands the touch hit area of compact interactive controls to at least <see cref="UiSizing.MinTouchTarget"/> dp
/// without inflating how they draw: when a finger tap lands in nearby empty space, the nearest eligible control activates.
/// </summary>
internal static class TouchHit
{
    private const double DragSlop = 12;

    public static void Use(Panel shell)
    {
        Control? target = null;
        Point start = default;
        IPointer? finger = null;
        Visual? page = null;

        shell.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            target = null;
            if (e.Handled || e.Pointer.Type != PointerType.Touch) return;
            if (e.Source is Visual source && InsideDirectControl(source)) return;
            var root = ActiveRoot(shell);
            if (root is null) return;
            (finger, page) = (e.Pointer, root);
            start = e.GetPosition(root);
            target = FindNearest(root, start);
        }, RoutingStrategies.Bubble);

        shell.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != finger) return;
            var picked = target;
            target = null;
            if (picked is null || e.Handled || e.Pointer.Type != PointerType.Touch) return;
            var root = ActiveRoot(shell);
            if (root is null || root != page || !picked.IsEffectivelyVisible || !picked.IsEffectivelyEnabled || TopLevel.GetTopLevel(picked) is null) return;
            var end = e.GetPosition(root);
            if (Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) > DragSlop) return;
            Activate(picked);
            e.Handled = true;
        }, RoutingStrategies.Bubble);
    }

    private static Control? ActiveRoot(Panel shell)
    {
        for (var i = shell.Children.Count - 1; i >= 0; i--)
            if (shell.Children[i].IsVisible) return shell.Children[i];
        return null;
    }

    private static bool InsideDirectControl(Visual source) => source.GetSelfAndVisualAncestors().Any(v => v is Button or ToggleButton or CheckBox or RadioButton or ComboBox or TextBox or NumericUpDown or Slider or ScrollBar or ListBoxItem or TreeViewItem or MenuItem or TabItem or DocumentTabStripItem or ToolTabStripItem or AvaloniaEdit.TextEditor or Editor.ImageCanvas or Rooms.RoomView or Editor.SpriteCanvas or Editor.PathView);

    private static bool IsExpandable(Control control) => control is Button or ToggleButton or CheckBox or RadioButton or ComboBox or TextBox or NumericUpDown or DropDownButton or TabItem or DocumentTabStripItem or ToolTabStripItem;

    // Only what shows under the finger's side of it counts: a button scrolled out of view or under a notification is not pressed.
    internal static Control? FindNearest(Visual root, Point at)
    {
        Control? best = null;
        var bestDistance = double.PositiveInfinity;
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            if (!IsExpandable(control) || !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !control.IsHitTestVisible) continue;
            if (control.Bounds.Width < 1 || control.Bounds.Height < 1) continue;
            if (control.TransformToVisual(root) is not { } matrix) continue;
            var box = new Rect(default, control.Bounds.Size).TransformToAABB(matrix);
            if (UiSizing.TouchHitDistance(at.X, at.Y, box.X, box.Y, box.Width, box.Height) is not { } distance) continue;
            if (distance < bestDistance && OnTop(root, control, box, at)) (best, bestDistance) = (control, distance);
        }

        return best;
    }

    private static bool OnTop(Visual root, Control control, Rect box, Point at)
    {
        var (x, y) = (Math.Min(0.5, box.Width / 2), Math.Min(0.5, box.Height / 2));
        var near = new Point(Math.Clamp(at.X, box.Left + x, box.Right - x), Math.Clamp(at.Y, box.Top + y, box.Bottom - y));
        return root is InputElement input && input.InputHitTest(near) is Visual hit && (hit == control || control.IsVisualAncestorOf(hit));
    }

    private static void Activate(Control control)
    {
        switch (control)
        {
            case TextBox or NumericUpDown:
                control.Focus();
                return;
            case ComboBox combo:
                combo.Focus();
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                return;
            case DropDownButton drop:
                drop.Flyout?.ShowAt(drop);
                return;
        }

        var peer = ControlAutomationPeer.CreatePeerForElement(control);
        if (peer.GetProvider<IToggleProvider>() is { } toggle) toggle.Toggle();
        else if (peer.GetProvider<IInvokeProvider>() is { } invoke) invoke.Invoke();
        else if (peer.GetProvider<ISelectionItemProvider>() is { } select) select.Select();
        else control.Focus();
    }
}
