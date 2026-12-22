using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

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
}
