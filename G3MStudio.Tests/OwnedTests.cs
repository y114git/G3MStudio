namespace G3MStudio.Tests;

public sealed class OwnedTests
{
    [Fact]
    public void ADestroyedOwnerIsLetGoAndTheNewerOneStays()
    {
        var owned = new Owned<object>();
        object old = new(), next = new();
        owned.Take(old);
        owned.Take(next);

        owned.Release(old);
        Assert.Same(next, owned.Current);

        owned.Release(next);
        Assert.Null(owned.Current);
    }
}
