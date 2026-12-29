namespace G3MStudio.Tests;

public sealed class PickedPathTests
{
    [Fact]
    public void ThePathOfAPickedItemIsFoundOnce()
    {
        var (item, asked) = (new object(), 0);
        string? Find()
        {
            asked++;
            return null; // a cloud file has none, and that is remembered too
        }

        Assert.Null(PickedPaths.Of(item, Find));
        Assert.Null(PickedPaths.Of(item, Find));
        Assert.Equal(1, asked);
        Assert.Equal("a", PickedPaths.Of(new object(), () => "a"));
    }
}
