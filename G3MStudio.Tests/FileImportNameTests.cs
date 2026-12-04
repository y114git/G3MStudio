using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class FileImportNameTests
{
    [Fact]
    public void ANameUsedByAnotherResourceTypeOrItsCodeIsNotReused()
    {
        using var data = TestData.Create(2, true);
        Assert.Equal("obj_0_1", FileImport.NameFor(data, "obj_0.png"));
        Assert.Equal("scr_1_1", FileImport.NameFor(data, "scr_1.wav"));
        Assert.Equal("probe_1", FileImport.NameFor(data, "probe.gml"));
        Assert.Equal("spr_free", FileImport.NameFor(data, "spr_free.png"));
    }
}
