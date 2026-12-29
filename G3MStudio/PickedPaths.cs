using System.Runtime.CompilerServices;

namespace G3MStudio;

/// <summary>The path of a picked item, found once: on Android finding it asks the app that holds the file, which can take seconds.</summary>
internal static class PickedPaths
{
    private static readonly ConditionalWeakTable<object, StrongBox<string?>> Found = [];

    public static string? Of(object item, Func<string?> find) => Found.GetValue(item, _ => new(find())).Value;
}
