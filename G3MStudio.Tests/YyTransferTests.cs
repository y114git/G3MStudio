using G3MLib.DataFile;
using G3MLib.DataFile.Interop;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Tests;

public sealed class YyTransferTests
{
    private static ImportBuild BuildAll(GameMakerData data, ImportScan scan) =>
        ResourceImport.Build(data, scan.Items.Select(i => (i, ResourceImport.DefaultAction(data, i))), ImportParts.All, scan.Emitters);

    private static void MakeSource(TempDir dir)
    {
        using (var source = TestData.Create(0, true))
        {
            TestData.AddPage(source);
            for (var i = 0; i < 2; i++)
            {
                using var frame = new MagickImage(i == 0 ? MagickColors.Red : MagickColors.Blue, 24, 16);
                frame.Write(dir.File($"hero_{i}.png"), MagickFormat.Png);
            }

            File.WriteAllText(dir.File("scr_greet.gml"), "return 42;");
            new EditHistory(source).Execute(BuildAll(source, ResourceImport.Scan(source, [dir.File("hero_0.png"), dir.File("hero_1.png"), dir.File("scr_greet.gml")])).Command!);
            TestData.Write(dir.File("a.win"), source);
        }
    }

    [Theory]
    [InlineData(YyFormat.Lts2022)]
    [InlineData(YyFormat.Lts2026)]
    public async Task ASpriteAndAScriptSurviveAnExportAndAnImportIntoAnotherFile(YyFormat format)
    {
        using var dir = new TempDir();
        MakeSource(dir);

        var userData = new UserData(dir.File("user"));
        var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(dir.File("a.win"), cancellationToken: TestContext.Current.CancellationToken);
        var folder = dir.File("yy");
        var results = await YyExport.ExportAsync(workspace, folder, [("sprites", "hero"), ("scripts", "scr_greet")], format, null, TestContext.Current.CancellationToken);
        Assert.All(results, r => Assert.Equal(G3MLib.Modding.Resources.ResultKind.Written, r.Kind));
        Assert.True(File.Exists(Path.Combine(folder, "sprites", "hero", "hero.yy")));

        using var target = TestData.Create(0, true);
        TestData.AddPage(target);
        var scan = ResourceImport.Scan(target, [folder]);
        Assert.Equal(2, scan.Items.Count(i => i.Refusal is null));
        var history = new EditHistory(target);
        history.Execute(BuildAll(target, scan).Command!);

        var sprite = target.Sprites.ByName("hero")!;
        Assert.Equal((2, 24u, 16u), (sprite.Textures.Count, sprite.Width, sprite.Height));
        Assert.Contains("return 42", CodeText.Decompile(target, "gml_GlobalScript_scr_greet"), StringComparison.Ordinal);

        history.Undo();
        Assert.Null(target.Sprites.ByName("hero"));
        Assert.Null(target.Scripts.ByName("scr_greet"));
    }

    [Fact]
    public void ARoomLayerTheLibraryCannotReadIsReportedInThePreviewAndAfterTheImport()
    {
        using var dir = new TempDir();
        var room = dir.File("rm_x");
        Directory.CreateDirectory(room);
        File.WriteAllText(Path.Combine(room, "rm_x.yy"), """
            {"resourceType":"GMRoom","name":"rm_x","roomSettings":{"Width":320,"Height":240},
             "layers":[{"resourceType":"GMRInstanceLayer","name":"Instances","instances":[]},{"resourceType":"GMRFutureLayer","name":"Mystery"}]}
            """);
        using var data = TestData.Create(0);
        var scan = ResourceImport.Scan(data, [Path.Combine(room, "rm_x.yy")]);
        var item = Assert.Single(scan.Items);
        Assert.Null(item.Refusal);
        Assert.Contains("Mystery", item.Note, StringComparison.Ordinal);

        var build = BuildAll(data, scan);
        new EditHistory(data).Execute(build.Command!);
        Assert.NotNull(data.Rooms.ByName("rm_x"));
        Assert.Equal(["Mystery"], build.Yy!.Skipped);
    }
}
