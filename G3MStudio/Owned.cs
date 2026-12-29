namespace G3MStudio;

/// <summary>What static callbacks act on while it lives (the Android activity): they reach it through here, so nothing keeps it after it is gone.</summary>
internal sealed class Owned<T>
    where T : class
{
    public T? Current { get; private set; }

    public void Take(T owner) => Current = owner;

    // A newer owner can have taken over before the old one is destroyed.
    public void Release(T owner)
    {
        if (ReferenceEquals(Current, owner)) Current = null;
    }
}
