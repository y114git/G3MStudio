namespace G3MStudio.Core.Workspace;

/// <summary>A failure for lack of memory however it arrives: bare, gathered from the workers of a parallel loop, or wrapped by the reader or writer of G3MLib.</summary>
public static class OutOfMemory
{
    public static bool Is(Exception e) => e switch
    {
        OutOfMemoryException => true,
        AggregateException all => all.InnerExceptions.Count > 0 && all.InnerExceptions.All(Is), // another failure among them is still a fault to report
        _ => e.InnerException is { } inner && Is(inner),
    };
}
