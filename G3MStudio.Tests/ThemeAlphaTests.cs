using G3MStudio.Core.Settings;

namespace G3MStudio.Tests;

public sealed class ThemeAlphaTests
{
    [Theory]
    [InlineData("#039D5B", true)]
    [InlineData("#80039D5B", true)]
    [InlineData("#039D5", false)]
    [InlineData("039D5B", false)]
    [InlineData("#1280039D5B", false)]
    [InlineData("#039D5B\n", false)]
    public void AColorIsSixOrEightHexDigits(string hex, bool valid) => Assert.Equal(valid, ThemeColors.IsValid(hex));

    [Fact]
    public void AnAccentWithAlphaDerivesItsColorsFromTheOpaquePart()
    {
        var opaque = ThemeColors.Expand(ThemeColors.Accent, "#039D5B").ToArray();
        Assert.True(opaque.SequenceEqual(ThemeColors.Expand(ThemeColors.Accent, "#80039D5B")));
        Assert.True(ThemeColors.FluentColors(ThemeColors.Accent, "#039D5B").SequenceEqual(ThemeColors.FluentColors(ThemeColors.Accent, "#80039D5B")));
    }

    [Fact]
    public void APlainTokenKeepsItsAlpha() => Assert.Contains(("Canvas.Line", "#80039D5B"), ThemeColors.Expand("Canvas.Line", "#80039D5B"));
}
