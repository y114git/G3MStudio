using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.VisualTree;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Rendering;
#if MOBILE
using Avalonia.Input;
using Avalonia.Interactivity;
#endif

namespace G3MStudio.Theme;

internal static class OverlayPopups
{
    internal static bool CloseTop(Control owner)
    {
        var popup = owner.FindAncestorOfType<VisualLayerManager>()?.GetVisualChildren()
            .OfType<Panel>().SelectMany(layer => layer.Children).OfType<OverlayPopupHost>()
            .Select(host => (host.Content as Control)?.Parent).OfType<Popup>().LastOrDefault(p => p.IsOpen);
        if (popup is null) return false;
        popup.Close();
        return true;
    }

    /// <summary>Opens a list of the code editor under the line it is for, or above it where that has more room, so it never covers the line or goes under the on-screen keyboard.</summary>
    internal static void ShowAtLine(CompletionWindow list)
    {
        var view = list.TextArea.TextView;
        var position = new AvaloniaEdit.TextViewPosition(list.TextArea.Document.GetLocation(list.StartOffset));
        var top = view.GetVisualPosition(position, VisualYPosition.LineTop) - view.ScrollOffset;
        var line = new Rect(top, view.GetVisualPosition(position, VisualYPosition.LineBottom) - view.ScrollOffset + new Point(1, 0));
#if MOBILE
        // One tap inserts, a swipe scrolls, and the text keeps the focus: losing it would close the keyboard. By default a press alone accepts, before it selects anything.
        list.CompletionList.CompletionAcceptAction = CompletionAcceptAction.DoubleTapped;
        list.CompletionList.GettingFocus += (_, e) => e.TryCancel();
        list.CompletionList.AddHandler(InputElement.TappedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not ICompletionData entry) return;
            list.CompletionList.SelectedItem = entry;
            list.CompletionList.RequestInsertion(e);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        if (view.FindAncestorOfType<Mobile.Shell>() is { } shell) list.MaxHeight = Math.Clamp(shell.RoomBeside(view, line), list.MinHeight, list.MaxHeight);
#endif
        list.PlacementRect = line;
        list.Placement = PlacementMode.Custom;
        list.CustomPopupPlacementCallback = place =>
        {
            (place.Anchor, place.Gravity) = (PopupAnchor.BottomLeft, PopupGravity.BottomRight);
            place.Offset -= line.BottomLeft; // the list sets where its line is now, which differs from the opening once the text scrolls
        };
        list.Show();
    }
}
