using Avalonia.Platform.Storage;

namespace G3MStudio;

/// <summary>
/// Hides Avalonia's TryGetLocalPath inside the G3MStudio namespaces (an extension of the enclosing namespace is found first):
/// a picked item with a content link still gives its file path, so every path-based feature works as on the desktop.
/// </summary>
internal static class MobileStorage
{
    public static string? TryGetLocalPath(this IStorageItem item) => PickedPaths.Of(item, () => StorageProviderExtensions.TryGetLocalPath(item) ?? Mobile.Device.LocalPath(item.Path));
}
