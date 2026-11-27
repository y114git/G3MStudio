using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using G3MStudio.Theme;

namespace G3MStudio.Tests;

/// <summary>The middle cut of names and paths: the pure fitting, the control with the real font, and the progress strip of the main window.</summary>
public sealed class MiddleEllipsisTests
{
    private static Func<string, bool> Chars(int limit) => t => t.Length <= limit;

    [Theory]
    [InlineData("abcdef", 6, "abcdef")] // exact fit is left alone
    [InlineData("abc", 10, "abc")]
    [InlineData("abcdefgh", 5, "ab…gh")]
    [InlineData("abcdefgh", 6, "abc…gh")] // the head takes the odd one
    [InlineData("abcdefgh", 1, "…")]
    [InlineData("abcdefgh", 0, "…")] // nothing fits: the mark alone
    [InlineData("", 3, "")]
    public void TheLongestHeadAndTailThatFitAreKept(string text, int limit, string expected) => Assert.Equal(expected, MiddleEllipsis.Fit(text, Chars(limit)));

    [Fact]
    public void AnEmojiAndALetterWithItsAccentAreNeverSplit()
    {
        Assert.Equal("a…c", MiddleEllipsis.Fit("a\U0001F600b\U0001F600c", Chars(4)));
        foreach (var width in Enumerable.Range(1, 8))
        {
            var cut = MiddleEllipsis.Fit("a\U0001F600b\U0001F600c\U0001F600d", Chars(width));
            for (var i = 0; i < cut.Length; i++) Assert.True(!char.IsHighSurrogate(cut[i]) || i + 1 < cut.Length && char.IsLowSurrogate(cut[i + 1]), cut);
        }

        Assert.Equal("e\u0301…e\u0301", MiddleEllipsis.Fit("e\u0301e\u0301e\u0301e\u0301", Chars(5)));
    }

    [Fact]
    public void OnlyTheWordsWiderThanALineAreCut()
    {
        Assert.Equal("see C:\\v…ath now", MiddleEllipsis.FitWords("see C:\\very\\long\\path now", Chars(8)));
        Assert.Equal("a  b\tc", MiddleEllipsis.FitWords("a  b\tc", Chars(8)));
    }

    private static async Task<(Window Window, MiddleEllipsisTextBlock Block)> Host(string text, double width, Action<MiddleEllipsisTextBlock>? set = null)
    {
        var block = new MiddleEllipsisTextBlock { FullText = text, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        set?.Invoke(block);
        return (await LayoutAudit.Host(new Border { Child = block }, width, 300), block);
    }

    [Fact]
    public async Task ATextThatFitsIsShownWhole()
    {
        await HeadlessApp.Run(async () =>
        {
            var (window, block) = await Host("data.win", 400);
            Assert.Equal("data.win", block.Text);
            Assert.Null(ToolTip.GetTip(block));
            window.Close();
        });
    }

    [Fact]
    public async Task ALongPathKeepsBothEndsInTheRoomAndShowsItWholeOnHover()
    {
        const string path = "C:/Users/someone/Documents/G3MStudio projects/a very long project folder/level_final_v2.win";
        await HeadlessApp.Run(async () =>
        {
            var (window, block) = await Host(path, 220);
            Assert.Contains("…", block.Text, StringComparison.Ordinal);
            Assert.StartsWith("C:", block.Text, StringComparison.Ordinal);
            Assert.EndsWith(".win", block.Text, StringComparison.Ordinal);
            Assert.True(block.Bounds.Width <= 220.5, $"{block.Bounds.Width}");
            Assert.Equal(path, ToolTip.GetTip(block));
            Assert.Equal(path, Avalonia.Automation.AutomationProperties.GetName(block));
            // widening brings the text back
            window.Width = 1600;
            await LayoutAudit.Settle();
            Assert.Equal(path, block.Text);
            Assert.Null(ToolTip.GetTip(block));
            window.Close();
        });
    }

    [Fact]
    public async Task AWrappingTextBreaksAtWordsAndCutsOnlyAWordThatCannotFit()
    {
        var word = new string('x', 60);
        await HeadlessApp.Run(async () =>
        {
            var (window, block) = await Host($"Exporting resources to {word} now", 200, b => b.TextWrapping = TextWrapping.Wrap);
            Assert.Contains("…", block.Text, StringComparison.Ordinal);
            Assert.StartsWith("Exporting resources to ", block.Text, StringComparison.Ordinal);
            Assert.EndsWith(" now", block.Text, StringComparison.Ordinal);
            Assert.True(block.Bounds.Width <= 200.5 && block.Bounds.Height > block.FontSize * 2, $"{block.Bounds}");
            window.Close();
        });
    }

    [Fact]
    public async Task AHeightLimitCutsTheWholeTextInTheMiddle()
    {
        var text = string.Join(' ', Enumerable.Range(0, 60).Select(i => "word" + i));
        await HeadlessApp.Run(async () =>
        {
            var (window, block) = await Host(text, 200, b => (b.TextWrapping, b.MaxLines) = (TextWrapping.Wrap, 2));
            var line = new FormattedText("Ag", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(block.FontFamily), block.FontSize, null).Height;
            Assert.Contains("…", block.Text, StringComparison.Ordinal);
            Assert.StartsWith("word0", block.Text, StringComparison.Ordinal);
            Assert.EndsWith("word59", block.Text, StringComparison.Ordinal);
            Assert.True(block.Bounds.Height <= line * 2 + 1, $"{block.Bounds.Height}");
            window.Close();
        });
    }

    [Theory]
    [InlineData("en", 500)]
    [InlineData("ru", 300)]
    public async Task TheProgressLineWrapsOrCutsInsideItsStripAndIsCentred(string language, int width)
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                G3MStudio.Localization.Loc.Current.SetLanguage(language);
                window.Width = width;
                window.Height = 500;
                window.Show();
                var strip = window.FindControl<Border>("Progress")!;
                var text = window.FindControl<MiddleEllipsisTextBlock>("ProgressText")!;
                var bar = window.FindControl<ProgressBar>("ProgressBar")!;
                strip.IsVisible = true;
                text.FullText = "Exporting 1500 of 3000 resources to C:/Users/someone/Documents/G3MStudio projects/" + new string('a', 90) + "/sprites/spr_player_walk_left_001.png please wait";
                await LayoutAudit.Settle();
                var area = new Rect(default, strip.Bounds.Size);
                Rect Of(Control c) => new Rect(default, c.Bounds.Size).TransformToAABB(c.TransformToVisual(strip)!.Value);
                Assert.True(area.Contains(Of(text)), $"text {Of(text)} in {area}");
                Assert.True(area.Contains(Of(bar)), $"bar {Of(bar)} in {area}");
                Assert.True(Of(text).Height > text.FontSize * 1.5, "a long line wraps");
                Assert.Contains("…", text.Text, StringComparison.Ordinal);
                Assert.EndsWith("please wait", text.Text, StringComparison.Ordinal);
                Assert.True(Math.Abs(Of(text).Center.X - area.Center.X) <= 1 && Math.Abs(Of(bar).Center.X - area.Center.X) <= 1, "text and bar share the centre");
            }
            finally { window.Close(); }
        });
    }
}
