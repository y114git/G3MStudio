using Avalonia.Media.Imaging;

namespace G3MStudio.Rooms;

internal static class BitmapPressure
{
    // A bitmap holds its pixels outside the managed heap, which the collector does not see: the token tells it the size until the bitmap is gone.
    private sealed class Pressure
    {
        private readonly long _bytes;

        public Pressure(long bytes)
        {
            _bytes = bytes;
            GC.AddMemoryPressure(bytes);
        }

        ~Pressure() => GC.RemoveMemoryPressure(_bytes);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, Pressure> Pressures = [];

    public static void Track(Bitmap bitmap, long bytes) => Pressures.AddOrUpdate(bitmap, new Pressure(bytes));
}
