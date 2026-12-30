using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class CodeDraftTests
{
    [Fact]
    public async Task APhoneKeepsCodeNotAppliedUntilItIsAppliedOrReverted()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, withCode: true);
        await HeadlessApp.Run(async () =>
        {
            AppCommands.PretendMobile = true;
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                window.Docking.OpenTab("code", "code:gml_Script_probe", false);
                Dispatcher.UIThread.RunJobs();
                var tab = window.GetVisualDescendants().OfType<CodeEditorTab>().Single();
                await tab.Ready;
                var applied = tab.Text;
                tab.Editor.Text = "if (";
                window.KeepDrafts();

                // What a new run of the app opens.
                var drafts = Directory.GetDirectories(window.Workspaces.UserData.Combine("drafts")).Single();
                var again = new CodeEditorTab(window.Workspaces.Current!, "gml_Script_probe", drafts: drafts);
                await again.Ready;
                Assert.Equal("if (", again.Text);
                Assert.True(again.HasPending);

                again.Revert();
                await again.Ready;
                Assert.Equal(applied, again.Text);
                Assert.Empty(Directory.GetFiles(drafts));

                // Kept assembly text opens in the assembly view. A tab with pending text does not switch views, so this one drops its own first.
                tab.Revert();
                await tab.Ready;
                tab.ShowAssembly = true;
                await tab.Ready;
                tab.Editor.Text = "junk";
                window.KeepDrafts();
                var assembly = new CodeEditorTab(window.Workspaces.Current!, "gml_Script_probe", drafts: drafts);
                await assembly.Ready;
                Assert.Equal(CodeMode.Assembly, assembly.Mode);
                Assert.Equal("junk", assembly.Text);
                assembly.Revert();
                tab.Revert();
                tab.ShowAssembly = false;
                await tab.Ready;

                tab.Editor.Text = "global.total = 2;\n";
                window.KeepDrafts();
                Assert.True(tab.Apply());
                Assert.Empty(Directory.GetFiles(drafts));
            }
            finally
            {
                AppCommands.PretendMobile = false;
                window.Close();
            }
        });
    }
}
