using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class CodeOpenStallTests(ITestOutputHelper output)
{
    private static string BigCode(int lines)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < lines; i++) text.Append("if (obj_player.hp > ").Append(i).Append(") { var a_").Append(i).Append(" = irandom(10) + \"text\"; draw_text(10, 10, a_").Append(i).Append("); }\n");
        return text.ToString();
    }

    [Fact]
    public async Task OpeningABigEntryDoesNotHoldTheUiThreadForTheTokens()
    {
        using var dir = new TempDir();
        using var workspace = await CodeIntelUiTests.Open(dir);
        var code = BigCode(6000); // about 600,000 characters
        await HeadlessApp.Run(async () =>
        {
            // The first editor of the process compiles its code, which takes longer than any entry: a small one goes first.
            var warm = new CodeEditorTab(workspace, "gml_Script_probe", () => new CodeLoad(BigCode(10), CodeMode.Decompiled));
            var warmWindow = new Window { Content = warm, Width = 900, Height = 600 };
            warmWindow.Show();
            await warm.Ready;
            Dispatcher.UIThread.RunJobs();
            warmWindow.Close();

            var tab = new CodeEditorTab(workspace, "gml_Script_probe", () => new CodeLoad(code, CodeMode.Decompiled));
            var window = new Window { Content = tab, Width = 900, Height = 600 };
            window.Show();
            double worst = 0;
            while (!tab.Ready.IsCompleted)
            {
                var watch = Stopwatch.StartNew();
                Dispatcher.UIThread.RunJobs();
                worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
                await Task.Delay(2);
            }

            await tab.Ready;
            var last = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            worst = Math.Max(worst, last.Elapsed.TotalMilliseconds);
            output.WriteLine($"longest UI job while opening: {worst:F0} ms");
            Assert.Equal(code, tab.Editor.Text);
            Assert.True(tab.Doc.Tokens.Count > 100_000);
            Budget.AssertUnder(worst, 300, "longest UI job while a big code entry opens", output);
            window.Close();
        });
    }

    [Fact]
    public async Task TypingInABigEntryTokenizesOffTheUiThreadAndKeepsOnlyTheLastText()
    {
        using var dir = new TempDir();
        using var workspace = await CodeIntelUiTests.Open(dir);
        await HeadlessApp.Run(async () =>
        {
            var tab = new CodeEditorTab(workspace, "gml_Script_probe", () => new CodeLoad(BigCode(1500), CodeMode.Decompiled));
            var window = new Window { Content = tab, Width = 900, Height = 600 };
            window.Show();
            await tab.Ready;
            tab.Editor.Document.Insert(0, "x = 1;\n");
            tab.Editor.Document.Insert(0, "y = 2;\n");
            await Task.Delay(500); // the debounce timer fires
            Dispatcher.UIThread.RunJobs();
            await tab.Retokenized;
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("y = 2;", tab.Editor.Text, StringComparison.Ordinal);
            Assert.Contains(tab.Doc.Tokens, t => tab.Editor.Text[t.Span.StartOffset..t.Span.EndOffset] == "y");
            window.Close();
        });
    }
}
