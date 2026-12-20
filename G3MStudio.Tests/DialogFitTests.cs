using G3MStudio.Theme;

namespace G3MStudio.Tests;

/// <summary>A dialog that grew after it opened must not keep its buttons under the taskbar.</summary>
public sealed class DialogFitTests
{
    [Theory]
    [InlineData(365, 831, 0, 1152, 321)] // the recorder after a take: 365 + 831 passes the work area, so it moves up
    [InlineData(100, 500, 0, 1152, 100)] // fits: stays
    [InlineData(300, 1300, 24, 1152, 24)] // taller than the area: its top meets the area top
    public void TheTopMovesUpOnlyWhenTheBottomLeavesTheWorkArea(int top, int height, int areaTop, int areaBottom, int expected) =>
        Assert.Equal(expected, DialogSizing.FitTop(top, height, areaTop, areaBottom));
}

public sealed class DialogFormTests
{
    [Fact]
    public Task ANarrowFormPutsEachLabelAboveItsFieldAndAWideOneBesideIt() => HeadlessApp.Run(() =>
    {
        var field = new Avalonia.Controls.TextBox { MinWidth = 200 };
        var form = Theme.DialogFrame.Form(("A label long enough to wrap", field));
        var window = new Avalonia.Controls.Window { Content = form, Width = 300, Height = 400 };
        window.Show();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((1, 0), (Avalonia.Controls.Grid.GetRow(field), Avalonia.Controls.Grid.GetColumn(field)));
            Assert.True(field.Bounds.Right <= form.Bounds.Width + 0.5, "the field fits the narrow form");

            window.Width = 800;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal((0, 1), (Avalonia.Controls.Grid.GetRow(field), Avalonia.Controls.Grid.GetColumn(field)));
        }
        finally
        {
            window.Close();
        }

        return Task.CompletedTask;
    });
}
