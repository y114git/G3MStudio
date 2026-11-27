using System.Diagnostics;
using Avalonia.Threading;
using G3MStudio.Core.Navigation;

namespace G3MStudio.Tests;

public sealed class GoToAsyncTests(ITestOutputHelper output)
{
    private static List<GoToEntry> Entries(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new GoToEntry(i % 3 == 0 ? GoToKind.Text : GoToKind.Resource, (i % 3 == 0 ? "str_" : "obj_") + i, "k" + i, "objects"))];

    private static readonly string[] Keys = ["o", "ob", "obj", "obj_", "obj_7"];

    [Fact]
    public async Task KeysSearchOffTheUiThreadAndOnlyTheLastKeyIsShown()
    {
        var entries = Entries(140_000);
        var searched = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            var box = new GoToWindow(_ => [], _ => Task.FromResult(""))
            {
                SearchAsync = (text, cancel) =>
                {
                    lock (searched) searched.Add(text);
                    return Task.Run(() => GoToSearch.RunCancellable(entries, text, [], cancel), cancel);
                },
            };
            var watch = Stopwatch.StartNew();
            foreach (var text in Keys)
            {
                box.Text = text;
                Dispatcher.UIThread.RunJobs(); // a key must return at once; the scoring runs elsewhere
            }

            var typing = watch.Elapsed.TotalMilliseconds;
            await box.Searched;
            Dispatcher.UIThread.RunJobs();
            output.WriteLine($"five keys on the UI thread: {typing:F1} ms");
            Budget.AssertUnder(typing, 60, "UI thread time of five Go To keys", output);
            Assert.Equal(["obj_7"], searched.TakeLast(1));
            Assert.All(box.Items, e => Assert.Contains("obj_7", e.Name, StringComparison.Ordinal));
            Assert.NotEmpty(box.Items);
        });
    }

    [Theory]
    [InlineData("obj")]
    [InlineData("")]
    [InlineData("v:obj")]
    public void ACancelledSearchStopsScoring(string text)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => GoToSearch.RunCancellable(Entries(1000), text, [], cts.Token));
    }

    [Fact]
    public async Task ChoosingRightAfterTypingTakesTheEntryOfTheNewText()
    {
        var entries = Entries(30);
        await HeadlessApp.Run(async () =>
        {
            var box = new GoToWindow(_ => [], _ => Task.FromResult("")) { SearchAsync = (text, cancel) => Task.Run(() => GoToSearch.RunCancellable(entries, text, [], cancel), cancel) };
            GoToEntry? chosen = null;
            box.Chosen += (entry, _) => chosen = entry;
            box.Text = "obj_17";
            box.Choose(GoToMode.Open); // the list still shows the answer to the empty text
            await box.Searched;
            for (var i = 0; i < 100 && chosen is null; i++)
            {
                await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal("obj_17", chosen?.Name);
        });
    }
}
